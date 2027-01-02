using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Jint.Collections;
using Jint.Native;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter.Expressions;
using Jint.Runtime.Interpreter.Statements;

namespace Jint.Runtime.Interpreter;

internal enum CompletionValueObservability : byte
{
    /// <summary>Keep the caller's observability (script top-level lists, nested blocks, switch consequents).</summary>
    Inherit = 0,

    /// <summary>Completion values are kept whoever the caller is (eval, module and debugger-evaluate lists).</summary>
    Observable = 1,

    /// <summary>Function bodies: only Return/Throw completions surface, Normal values may be elided.</summary>
    NotObservable = 2,
}

internal sealed class JintStatementList
{
    private readonly record struct Pair(JintStatement Statement, JsValue? Value, bool NormalValueDead);

    private readonly Statement? _statement;
    private readonly CompletionValueObservability _observability;

    // Whether a throw that only passes this list may go on as the exception it is; see OnlyPasses.
    private readonly bool _letsThrowsPass;

    // Whether the list runs in an environment of its block, which it has to leave when an exception passes.
    private readonly bool _leavesScopeOnThrow;

    // Whether the list is a function body that ExecuteDirect can run.
    private readonly bool _isDirectBody;

    // This class must stay immutable after construction: instances are cached on shared
    // interpreter handlers (function definitions, blocks, switch cases) and executed by
    // multiple live generator / async function instances concurrently. Per-execution
    // resume positions live on the suspendable (SuspendDataDictionary), not here.
    private readonly Pair[] _jintStatements;

    // What starts a generator or an async function makes something of the throw completion of its body.
    public JintStatementList(IFunction function)
        : this((FunctionBody) function.Body, ((FunctionBody) function.Body).Body, letsThrowsPass: !function.Generator && !function.Async)
    {
    }

    public JintStatementList(Program program)
        : this(null, program.Body, CompletionValueObservability.Observable)
    {
    }

    // blockLevel: true for the StatementList of a Block, a CaseClause or a DefaultClause - the
    // syntactic position Annex B B.3.2 gives a function declaration its var-scope alias in. See
    // JintFunctionDeclarationStatement.
    // hasOwnScope: the block of the list has made a new environment current.
    // letsThrowsPass: nothing that runs the list needs a throw as a completion, and the list cannot suspend.
    public JintStatementList(
        Statement? statement,
        in NodeList<Statement> statements,
        CompletionValueObservability? observability = null,
        bool blockLevel = false,
        bool letsThrowsPass = false,
        bool hasOwnScope = false)
    {
        _statement = statement;
        _letsThrowsPass = letsThrowsPass && !DeclaresResource(in statements);
        _leavesScopeOnThrow = _letsThrowsPass && hasOwnScope;
        _observability = observability
            ?? (statement is FunctionBody
                ? CompletionValueObservability.NotObservable
                : statement is null
                    ? CompletionValueObservability.Observable
                    : CompletionValueObservability.Inherit);
        var jintStatements = new Pair[statements.Count];
        for (var i = 0; i < jintStatements.Length; i++)
        {
            var esprimaStatement = statements[i];
            var stmt = blockLevel
                ? JintStatement.BuildBlockLevel(esprimaStatement)
                : JintStatement.Build(esprimaStatement);
            (stmt as JintExpressionStatement)?.MarkStatementPosition(YieldStatementPosition.StatementList);
            // FastResolve pre-evaluates literal return values.
            // Debug mode check moved to Execute loop to preserve stepping behavior.
            var value = JintStatement.FastResolve(esprimaStatement);
            jintStatements[i] = new Pair(stmt, value, NormalValueDead: false);
        }

        // Dead completion-value analysis, top-level lists only (script, eval, module — never
        // block-level lists such as switch cases): a statement's Normal completion value can
        // never become the list value when a LATER sibling always produces one (an expression
        // statement), because nothing at script/eval/module top level can jump over later
        // siblings — break/continue cannot target past them and throw abandons the value
        // entirely. NOT sound for nested (block-level) lists: a labeled break out of a block
        // skips the block's remaining statements, so an earlier value may still surface through
        // UpdateEmpty.
        if (statement is null && !blockLevel)
        {
            var laterAlwaysValued = false;
            for (var i = jintStatements.Length - 1; i >= 0; i--)
            {
                if (laterAlwaysValued)
                {
                    jintStatements[i] = jintStatements[i] with { NormalValueDead = true };
                }

                if (statements[i] is ExpressionStatement)
                {
                    laterAlwaysValued = true;
                }
            }
        }

        _jintStatements = jintStatements;
        _isDirectBody = letsThrowsPass && statement is FunctionBody && JintStatement.CanExecuteDirect(in statements, insideLoop: false);
    }

    internal int Count => _jintStatements.Length;

    /// <summary>
    /// Whether <see cref="ExecuteDirect"/> can run this list as the body of a function. A debugger has to stop at the
    /// statements, and coverage has to count them.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool CanExecuteDirect(EvaluationContext context) => _isDirectBody && !context.BypassStatementFastPaths;

    /// <summary>
    /// <see cref="Execute"/> for the body of a function that is neither async nor a generator, where the caller needs its
    /// completion: a constructor, or a function with an arguments object.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Completion ExecuteFunctionBody(EvaluationContext context)
        => CanExecuteDirect(context) ? ExecuteDirectBody(context) : Execute(context);

    private Completion ExecuteDirectBody(EvaluationContext context)
    {
        Node? position = null;
        Exception? abrupt = null;
        JsValue? end = null;
        try
        {
            end = ExecuteDirect(context, ref position);
        }
        catch (Exception e) when (position is not null && LeavesDirectBody(context, e, ref abrupt))
        {
        }

        if (abrupt is not null)
        {
            if (ThrowCompletion.Is(abrupt))
            {
                return HandleException(context, abrupt, position!);
            }

            RaiseAt(context, abrupt, position!);
        }

        return end is null
            ? new Completion(CompletionType.Normal, JsValue.Undefined, _statement!)
            : ThrownValue.ToCompletion(end, _statement!);
    }

    /// <summary>
    /// Runs the statements until one returns or throws, without a <see cref="Completion"/> for each: see
    /// <see cref="JintStatement.ExecuteDirect"/>, also for the result. The list cannot suspend, and nothing can observe the
    /// completion values of its statements.
    /// </summary>
    /// <param name="context">The context of the engine.</param>
    /// <param name="position">
    /// Receives the statement that runs. The caller has the exception handler, and a throw that does not say where it was
    /// raised is located there (<see cref="RaiseAt"/>).
    /// </param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal JsValue? ExecuteDirect(EvaluationContext context, ref Node? position)
    {
        context.PrepareFor(_statement!);
        context.RunBeforeExecuteStatementChecks(_statement!);

        foreach (ref readonly var pair in _jintStatements.AsSpan())
        {
            if (pair.Value is not null)
            {
                // A literal is returned without running the statement, and no limit counts it, as in Execute.
                return pair.Value;
            }

            var statement = pair.Statement;
            position = statement._statement;
            context.PrepareFor(statement._statement);
            context.RunAmortizedConstraintChecks();

            if (statement.ExecuteDirect(context) is { } end)
            {
                return end;
            }
        }

        return null;
    }

    /// <summary>
    /// <see cref="ExecuteDirect"/> for one pass of a loop over its body, which has made the checks for the list and the
    /// amortized ones, once for the whole pass.
    /// </summary>
    /// <param name="context">The context of the engine.</param>
    /// <param name="position">
    /// Receives the index of the statement that runs (<see cref="NodeAt"/>). A number, because a node written through a
    /// reference costs a write barrier, here for each statement of each pass.
    /// </param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal JsValue? ExecuteDirectPass(EvaluationContext context, ref int position)
    {
        var statements = _jintStatements;
        for (var i = 0; i < statements.Length; i++)
        {
            ref readonly var pair = ref statements[i];
            if (pair.Value is not null)
            {
                // Not charged, by the rule in ExecuteDirect: keep the two in step.
                return pair.Value;
            }

            position = i;
            if (pair.Statement.ExecuteDirect(context) is { } end)
            {
                return end;
            }
        }

        return null;
    }

    internal Node NodeAt(int index) => _jintStatements[index].Statement._statement;

    [MethodImpl(MethodImplOptions.AggressiveInlining | (MethodImplOptions) 512)]
    public Completion Execute(EvaluationContext context)
    {

        if (_statement is not null)
        {
            context.LastSyntaxElement = _statement;
            context.RunBeforeExecuteStatementChecks(_statement);
        }

        Completion c = Completion.Empty();
        Completion sl = c;

        // Completion-value elision: inside function bodies Normal-completion values are
        // spec-unobservable (only Return/Throw matter), so expression statements may skip
        // materializing their value. Eval, module and debugger-evaluate lists surface real
        // values; script lists inherit what Engine.ScriptEvaluation set (true for Evaluate,
        // false for Execute); nested lists (blocks, switch consequents) inherit the enclosing
        // frame's observability.
        var oldCompletionValuesObservable = context.CompletionValuesObservable;
        if (_observability != CompletionValueObservability.Inherit)
        {
            context.CompletionValuesObservable = _observability == CompletionValueObservability.Observable;
        }

        // The resume position is stored per suspendable instance: this list is shared by
        // every live generator / async function created from the same declaration, and the
        // frame's suspendable is fixed for the duration of this call.
        var suspendable = context.Engine.ExecutionContext.Suspendable;

        // The value of a StatementList is the value of the last value-producing item in the StatementList
        var lastValue = JsEmpty.Instance;
        var i = suspendable is not null ? suspendable.Data.GetStatementListPosition(this) : 0;
        var temp = _jintStatements!;
        Exception? abrupt = null;
        var unwinding = true;
        try
        {
            for (; i < (uint) temp.Length; i++)
            {
                ref readonly var pair = ref temp[i];

                // BypassStatementFastPaths is the frozen `debug mode or coverage` snapshot: both need the
                // statement to actually execute - the debugger to step onto it, coverage to count it -
                // rather than have its pre-resolved value handed over.
                if (pair.Value is null || context.BypassStatementFastPaths)
                {
                    if (pair.NormalValueDead && context.CompletionValuesObservable)
                    {
                        // a later sibling always overwrites this statement's Normal value, so it may
                        // run with elision on (unlocking the loop/statement fast paths); the flag is
                        // true for this top-level list, restore it for the next statement
                        context.CompletionValuesObservable = false;
                        c = pair.Statement.Execute(context);
                        context.CompletionValuesObservable = true;
                    }
                    else
                    {
                        c = pair.Statement.Execute(context);
                    }
                }
                else
                {
                    c = new Completion(CompletionType.Return, pair.Value, pair.Statement._statement);
                }

                // Check for suspension (generator yield or async await). The frame's suspendable
                // reference is fixed for this call (captured above); only its state changes, so
                // probing the captured reference avoids re-reading the execution context per statement.
                if (suspendable is not null && suspendable.IsSuspended)
                {
                    // Save position for resume - we'll re-execute this statement on resume
                    // The yield/await tracking handles knowing which suspension point to resume from
                    suspendable!.Data.SetStatementListPosition(this, i);
                    // Use the suspended value, as the statement's completion value
                    // might be different (e.g., variable declarations return Empty, not the yielded value)
                    unwinding = false;
                    var suspendedValue = suspendable.SuspendedValue ?? c.Value;
                    return new Completion(CompletionType.Return, suspendedValue, pair.Statement._statement);
                }

                // Check for return request (from generator.return() call)
                if (suspendable?.ReturnRequested == true)
                {
                    suspendable.Data.ClearStatementListPosition(this);
                    unwinding = false;
                    var returnValue = suspendable.SuspendedValue ?? c.Value;
                    return new Completion(CompletionType.Return, returnValue, pair.Statement._statement);
                }

                if (c.Type != CompletionType.Normal)
                {
                    if (suspendable is null || !suspendable.IsSuspended)
                    {
                        var asyncFunction = context.Engine.ExecutionContext.AsyncFunction;
                        if (asyncFunction?._body != this)
                        {
                            suspendable?.Data.ClearStatementListPosition(this);
                        }
                    }

                    unwinding = false;
                    return c.UpdateEmpty(sl.Value);
                }

                sl = c;
                if (!c.Value.IsEmpty)
                {
                    lastValue = c.Value;
                }
            }

            // Clear the saved position after normal loop completion for potential re-execution
            // (e.g., this block is a for-of body that will execute again on next iteration)
            // But don't clear for async function/module bodies - if pending promise reactions
            // call AsyncFunctionResume after completion, we shouldn't re-execute from start.
            // Async bodies should complete exactly once.
            var currentAsyncFn = context.Engine.ExecutionContext.AsyncFunction;
            if (currentAsyncFn?._body != this)
            {
                suspendable?.Data.ClearStatementListPosition(this);
            }

            unwinding = false;
        }
        catch (Exception ex) when (LeavingOnException(context, suspendable, ex, ref abrupt))
        {
            c = HandleException(context, abrupt, temp[i].Statement._statement);
            unwinding = false;
        }
        catch (Exception ex) when (LacksLocation(ex))
        {
            AttachLocation(context.Engine, ex, temp[i].Statement._statement);
            throw;
        }
        finally
        {
            context.CompletionValuesObservable = oldCompletionValuesObservable;
            if (unwinding && _leavesScopeOnThrow)
            {
                LeaveScope(context.Engine);
            }
        }

        // Only apply the final UpdateEmpty(Undefined) at program/script level or function body level.
        // Nested block statements should return empty completion to not override the previous statement's value.
        // _statement is null for Program/Script, or is a FunctionBody for function bodies.
        var result = c.UpdateEmpty(lastValue);
        if (_statement is null or FunctionBody)
        {
            result = result.UpdateEmpty(JsValue.Undefined);
        }
        return result;
    }

    /// <summary>
    /// Leaves the environment of the block, where the block itself does not get to do it: what takes the exception may be in
    /// the same function, and goes on in the environment that is current then. Every statement in the list has left its own.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LeaveScope(Engine engine)
        => engine.UpdateLexicalEnvironment(engine.ExecutionContext.LexicalEnvironment._outerEnv!);

    /// <summary>
    /// Runs the only statement of a script, an expression statement, without the loop of <see cref="Execute"/>. An exception
    /// the statement raised is handled as the catch in <see cref="Execute"/> handles it. The list inherits
    /// <see cref="EvaluationContext.CompletionValuesObservable"/>, so the caller must have set it. The completion is never
    /// empty, so nothing is left to update.
    /// </summary>
    internal Completion ExecuteOnlyStatement(EvaluationContext context)
    {
        Debug.Assert(_statement is null && _jintStatements.Length == 1 && _jintStatements[0].Statement is JintExpressionStatement);

        var statement = _jintStatements[0].Statement;
        Exception? abrupt = null;
        try
        {
            return statement.Execute(context);
        }
        // Keep in step with the catches in Execute above. Nothing here can suspend, so LeavingOnException would have no
        // resume position to clear.
        catch (Exception ex) when (TakesAbruptCompletion(context, _letsThrowsPass, ex, ref abrupt))
        {
            return HandleException(context, abrupt, statement._statement);
        }
        catch (Exception ex) when (LacksLocation(ex))
        {
            AttachLocation(context.Engine, ex, statement._statement);
            throw;
        }
    }

    /// <summary>
    /// Exception filter for <see cref="Execute"/>. It does the bookkeeping every exception leaving this
    /// list owes — clearing the resume position, which the old catch-everything handler did — and then
    /// answers <see cref="IsAbruptCompletion"/>, or declines a throw that <see cref="OnlyPasses"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool LeavingOnException(EvaluationContext context, ISuspendable? suspendable, Exception exception, [NotNullWhen(true)] ref Exception? abrupt)
    {
        // A suspended frame's resume position outlives an exception in flight through it. The premise this
        // guard replaces was that the suspension path above and an unwind cannot be live at once; they can,
        // because `await`/`yield` suspend by returning plain undefined and whatever the enclosing
        // expression then does with that sentinel runs *inside* the suspended frame — so a throw from it
        // unwinds through here while the position it just saved is the only record of where to resume.
        // Clearing it sent the resume back to statement 0 and replayed the whole body: every un-awaited
        // side effect again, and a re-entrancy guard silently truncating the rest (sebastienros/jint#4086).
        // Nothing consumes the position but a resume of this same suspended frame, which is exactly the
        // case being kept, so keeping it cannot mis-resume some other shape — the normal-completion and
        // return-requested paths above already clear it under the same condition.
        //
        // Still safe to do from the first pass: nothing between the throw point and this frame reads or
        // writes this list's saved position.
        if (suspendable is not null && !suspendable.IsSuspended)
        {
            suspendable.Data.ClearStatementListPosition(this);
        }

        return TakesAbruptCompletion(context, _letsThrowsPass, exception, ref abrupt);
    }

    /// <summary>
    /// <see cref="IsAbruptCompletion"/> for a function body or a block, which declines a throw that <see cref="OnlyPasses"/>
    /// when <paramref name="letsThrowsPass"/> is set.
    /// </summary>
    /// <remarks>
    /// Not inlined, because a filter keeps its temporaries in the frame of its method, where each level of a recursion pays
    /// for them.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool TakesAbruptCompletion(
        EvaluationContext context,
        bool letsThrowsPass,
        Exception exception,
        [NotNullWhen(true)] ref Exception? abrupt)
        => !(letsThrowsPass && OnlyPasses(context, exception, ref abrupt)) && IsAbruptCompletion(exception, ref abrupt);

    /// <summary>
    /// Whether a function body or a block that does nothing with a throw can let <paramref name="exception"/> go on, in place
    /// of making a completion of it that the end of the function raises again as a new exception. Asked from exception
    /// filters.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The throw has left a function body before, so its exception has all that a completion would carry: the location and
    /// the call stack of where it was thrown. With a debugger every frame takes it, as <see cref="HandleException"/> reports it.
    /// </para>
    /// <para>
    /// The frames that an exception leaves stay on the stack until something takes it, and a <c>finally</c> on the way, such as
    /// the one that closes an iterator, runs script below them. So it does not pass far from where it was raised
    /// (<see cref="CallStack.StackGuard.MayUnwindFurther"/>). The frame that takes it then gives the stack back and raises it again.
    /// </para>
    /// </remarks>
    /// <param name="context">The context of the engine.</param>
    /// <param name="exception">The exception that the filter is asked about.</param>
    /// <param name="frame">A local of the method with the filter.</param>
    private static bool OnlyPasses(EvaluationContext context, Exception exception, ref Exception? frame)
        => exception is JavaScriptException { _reRaisedAtBodyBoundary: true } thrown
           && !context.DebugMode
           && thrown.Location != default
           && CallStack.StackGuard.MayUnwindFurther(ref frame);

    /// <summary>
    /// Whether one of <paramref name="statements"/> is a <c>using</c> or <c>await using</c> declaration, whose resources are
    /// disposed with the completion of the list.
    /// </summary>
    internal static bool DeclaresResource(in NodeList<Statement> statements)
    {
        foreach (var statement in statements.AsSpan())
        {
            if (statement.DeclaresResource())
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The exception filter of code that ends with a completion where one arrives as an exception: a throw completion, or
    /// the return completion that a <see cref="GeneratorReturnException"/> carries. <see cref="HandleException"/> makes the
    /// completion of <paramref name="abrupt"/>, which is the exception that the filter took.
    /// </summary>
    /// <remarks>
    /// What the filter declines leaves this frame out of the unwind. That is the point of a filter here: a statement list
    /// wraps every function body and every block, and a handler that only throws again costs about 10 KB of stack in each,
    /// which the runtime cannot reclaim while the exception is on its way. A <see cref="RecursionDepthOverflowException"/>,
    /// raised at the depth that <c>Options.LimitRecursion</c> asks for, used to overflow the stack on its way out.
    /// </remarks>
    internal static bool IsAbruptCompletion(Exception exception, [NotNullWhen(true)] ref Exception? abrupt)
        => (exception is GeneratorReturnException || ThrowCompletion.Is(exception)) && ExceptionFilter.Keep(exception, ref abrupt);

    /// <summary>
    /// The exception filter of code that has no statement list around it and only has to say where a throw was: the
    /// initializer of a class element, or the expression that is the body of an arrow function. It takes a throw that has no
    /// location yet. One that has a location passes, because rethrowing it at each level would cost a nested dispatch (see
    /// <see cref="IsAbruptCompletion"/>).
    /// </summary>
    internal static bool IsThrowWithoutLocation(Exception exception, [NotNullWhen(true)] ref Exception? abrupt)
        => (exception is not JavaScriptException error || error.Location == default)
           && ThrowCompletion.Is(exception)
           && ExceptionFilter.Keep(exception, ref abrupt);

    /// <summary>
    /// Whether <paramref name="exception"/> is one of .NET that has no JavaScript location yet. Only the innermost statement
    /// list or block attaches it and throws again; for those further out <see cref="IsAbruptCompletion"/> says why that
    /// matters.
    /// </summary>
    internal static bool LacksLocation(Exception exception)
        => exception is not JintException && !ExceptionDataHelper.HasJavaScriptLocation(exception);

    /// <summary>
    /// The exception filter of code that has no <see cref="Completion"/> for a throw and only has to say where it was: it
    /// takes what <see cref="IsThrowWithoutLocation"/> or <see cref="LacksLocation"/> accepts, for <see cref="RaiseAt"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool NeedsLocation(Exception exception, [NotNullWhen(true)] ref Exception? abrupt)
        => IsThrowWithoutLocation(exception, ref abrupt) || LacksLocation(exception) && ExceptionFilter.Keep(exception, ref abrupt);

    /// <summary>
    /// The exception filter of a function body that <see cref="ExecuteDirect"/> runs. It takes what the filters of
    /// <see cref="Execute"/> take for a body, for <see cref="RaiseAt"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool LeavesDirectBody(EvaluationContext context, Exception exception, [NotNullWhen(true)] ref Exception? abrupt)
        => TakesAbruptCompletion(context, letsThrowsPass: true, exception, ref abrupt)
           || LacksLocation(exception) && ExceptionFilter.Keep(exception, ref abrupt);

    /// <summary>
    /// Raises again what one of these filters took: a throw as the end of a function body raises it, and an exception of
    /// .NET as it is, both located at <paramref name="node"/> unless they say where they were raised.
    /// </summary>
    /// <remarks>
    /// Called behind the catch and not in it. Only leaving the catch gives back the stack that the exception unwound, and a
    /// catch that does something makes the frame of every call larger, which costs recursion depth.
    /// </remarks>
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void RaiseAt(EvaluationContext context, Exception exception, Node node)
    {
        if (!ThrowCompletion.Is(exception))
        {
            AttachLocation(context.Engine, exception, node);
            ExceptionDispatchInfo.Capture(exception).Throw();
        }

        var completion = HandleException(context, exception, node);
        Throw.JavaScriptException(context.Engine, completion.Value, in completion);
    }

    /// <summary>
    /// Tells a CLR exception that leaves script where the script was: at the last node that ran, or else at
    /// <paramref name="statement"/>.
    /// </summary>
    internal static void AttachLocation(Engine engine, Exception exception, Node statement)
        => ExceptionDataHelper.TryAttachJavaScriptLocation(exception, engine, engine._lastSyntaxElement ?? statement);

    internal static Completion HandleException(EvaluationContext context, Exception exception, Node node)
    {
        // A return() resumption that a yield inside this statement received: the statement ends with that return
        // completion, exactly as it would had the yield been the whole statement (the ReturnRequested test in
        // Execute). It is not an exception as far as the script or the debugger is concerned.
        if (exception is GeneratorReturnException generatorReturn)
        {
            return new Completion(CompletionType.Return, generatorReturn.Value, node);
        }

        var completion = CreateThrowCompletion(context.Engine, exception, node);

        // A throw raised while a return() resumption is on its way out - an iterator's return() failing as the loop
        // or pattern it belongs to is closed (https://tc39.es/ecma262/#sec-iteratorclose) - replaces that return
        // completion, so nothing requests a return any more. Left set, the request turned the throw back into the
        // return in the very next test of it, and a catch clause never saw the throw.
        ClearReturnRequest(context.Engine);

        if (context.DebugMode)
        {
            // A throw that unwinds through several frames arrives here once per frame, as a fresh
            // JavaScriptException each time (OnlyPasses lets none go by in debug mode). Only the first of them is
            // the throw; the rest are the same throw leaving a body, and the debugger must not stop again for them.
            var reRaised = exception is JavaScriptException { _reRaisedAtBodyBoundary: true };
            context.Engine.Debugger.OnExceptionThrown(completion.Value, completion.Location, reRaised);
        }

        return completion;
    }

    /// <summary>
    /// Drops the request a generator's return() resumption raised, once something has taken over from the return
    /// completion it stands for: a throw that replaced it, or the <c>catch</c> or <c>finally</c> block that runs next.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void ClearReturnRequest(Engine engine)
    {
        var generator = engine.ExecutionContext.Generator;
        if (generator is not null)
        {
            generator._returnRequested = false;
        }

        var asyncGenerator = engine.ExecutionContext.AsyncGenerator;
        if (asyncGenerator is not null)
        {
            asyncGenerator._returnRequested = false;
        }
    }

    /// <summary>
    /// The Throw completion of an exception that <see cref="ThrowCompletion.Is(Exception)"/> accepts. It is located where
    /// the exception says, or else at <paramref name="statement"/>.
    /// </summary>
    internal static Completion CreateThrowCompletion(Engine engine, Exception exception, Node statement)
    {
        if (exception is not JavaScriptException v)
        {
            return new Completion(CompletionType.Throw, ThrowCompletion.ValueOf(exception, engine.Realm), (exception as TypeErrorException)?.Node ?? statement);
        }

        var source = statement;
        if (v.Location != default)
        {
            // A thrown primitive has nowhere else to keep its call stack, so the completion carries it to the
            // next function body boundary, which re-raises the same throw (issue #4461).
            source = !v.Error.IsObject() && v.RecordedCallStack is { } callStack
                ? AstExtensions.CreateThrowLocationNode(v.Location, callStack)
                : AstExtensions.CreateLocationNode(v.Location);
        }

        return new Completion(CompletionType.Throw, v.Error, source);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-blockdeclarationinstantiation
    /// </summary>
    internal static void BlockDeclarationInstantiation(DeclarativeEnvironment env, DeclarationCache declarations)
    {
        var list = declarations.Declarations;
        var dictionary = env._dictionary ??= new HybridDictionary<Binding>(list.Count, checkExistingKeys: !declarations.AllLexicalScoped);
        dictionary.EnsureCapacity(list.Count);

        for (var i = 0; i < list.Count; i++)
        {
            var declaration = list[i];
            foreach (var bn in declaration.BoundNames)
            {
                if (declaration.IsConstantDeclaration)
                {
                    dictionary.CreateImmutableBinding(bn, strict: true);
                }
                else
                {
                    dictionary.CreateMutableBinding(bn, canBeDeleted: false);
                }
            }
        }

        dictionary.CheckExistingKeys = true;

        if (!declarations.AllLexicalScoped)
        {
            InstantiateBlockFunctions(env, declarations);
        }
    }

    /// <summary>
    /// Step 3.b of https://tc39.es/ecma262/#sec-blockdeclarationinstantiation for an environment that has its bindings: the
    /// functions of the block are initialized before its first statement runs.
    /// </summary>
    internal static void InstantiateBlockFunctions(DeclarativeEnvironment env, DeclarationCache declarations)
    {
        var privateEnv = env._engine.ExecutionContext.PrivateEnvironment;
        foreach (var declaration in declarations.Declarations)
        {
            if (declaration.Declaration is FunctionDeclaration functionDeclaration)
            {
                var definition = env._engine.GetOrCreateFunctionDefinition(functionDeclaration);
                var fn = definition.Name!;
                var fo = env._engine.Realm.Intrinsics.Function.InstantiateFunctionObject(definition, env, privateEnv);
                env.InitializeBinding(fn, fo, DisposeHint.Normal);

                // NOTE: Annex B's var-scope alias for a sloppy-mode block-level function declaration is
                // written when the declaration is EVALUATED, not here - see
                // JintFunctionDeclarationStatement.ExecuteAnnexBVarScopeAssignment.
            }
        }
    }
}
