using System.Diagnostics.CodeAnalysis;
using Jint.Native;
using Jint.Native.Iterator;
using Jint.Native.Object;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter.Expressions;

namespace Jint.Runtime;

/// <summary>
/// Base class for generator suspension state.
/// Used to track iterator state when a generator yields inside constructs like for-of loops
/// or destructuring patterns.
/// </summary>
internal abstract class SuspendData
{
    /// <summary>
    /// The iterator instance that was in progress when the generator suspended.
    /// Null for constructs that don't use iterators (e.g., regular for loops).
    /// </summary>
    public IteratorInstance? Iterator { get; set; }
}

/// <summary>
/// Where a destructuring pattern was when its frame suspended inside it, so that the resume continues at the
/// element or property that suspended instead of starting the pattern over (sebastienros/jint#4313).
/// </summary>
/// <remarks>
/// <para>
/// Keyed by the pattern's AST node, which is the only identity a nested pattern has: the patterns are walked by
/// static code with no handler of their own. That is safe because the dictionary belongs to one suspendable, and
/// one frame cannot be inside the same pattern twice at once. Only the resumable lane of
/// <see cref="Interpreter.Expressions.DestructuringPatternAssignmentExpression"/> parks one, at the moment the
/// pattern suspends, and it takes one back only while the frame is resuming.
/// </para>
/// <para>
/// <see cref="SuspendData.Iterator"/> is an array pattern's iterator record.
/// </para>
/// </remarks>
internal sealed class DestructuringSuspendData : SuspendData
{
    /// <summary>
    /// The value being destructured. The construct that evaluated it (an assignment, a declaration, a <c>catch</c>
    /// clause) takes it from here on the resume instead of evaluating its right-hand side again.
    /// </summary>
    public JsValue Argument { get; set; } = JsValue.Undefined;

    /// <summary>
    /// Whether an array pattern's iterator has reported done, or failed, so it is neither stepped nor closed again.
    /// </summary>
    public bool Done { get; set; }

    /// <summary>
    /// An object pattern's <c>ToObject</c> of <see cref="Argument"/>.
    /// </summary>
    public ObjectInstance? Source { get; set; }

    /// <summary>
    /// The property keys an object pattern has read so far, which its rest element leaves out.
    /// </summary>
    public HashSet<JsValue>? ProcessedProperties { get; set; }

    /// <summary>
    /// The index of the element or property that suspended.
    /// </summary>
    public int Index { get; set; }

    /// <summary>
    /// The property key of an object pattern's suspended property, once it has been evaluated; null when the
    /// computed key itself suspended.
    /// </summary>
    public JsValue? PendingKey { get; set; }

    /// <summary>
    /// The value already produced for the suspended element: the step of an array pattern's iterator, the read of
    /// an object pattern's property, or a rest element's array. Null when the suspension came before it.
    /// </summary>
    public JsValue? PendingValue { get; set; }

    /// <summary>
    /// Whether <see cref="PendingValue"/> already went through the element's default, so it is what the nested
    /// pattern destructures; false while the default itself is what suspended.
    /// </summary>
    public bool PendingValueIsFinal { get; set; }

    /// <summary>
    /// The suspended element's target, resolved before the step or the read, when it is no nested pattern. The resume
    /// writes through it.
    /// </summary>
    public Reference? PendingTarget { get; set; }
}

/// <summary>
/// Stores the state of a for-of/for-in loop when a generator yields inside it.
/// </summary>
internal sealed class ForOfSuspendData : SuspendData
{
    /// <summary>
    /// The current value being processed (from TryIteratorStep).
    /// Needed when yield happens during destructuring or body execution.
    /// </summary>
    public JsValue? CurrentValue { get; set; }

    /// <summary>
    /// The accumulated result value (v) from previous iterations.
    /// </summary>
    public JsValue AccumulatedValue { get; set; } = JsValue.Undefined;

    /// <summary>
    /// The iteration environment for lexical bindings (let/const in for-of).
    /// </summary>
    public DeclarativeEnvironment? IterationEnv { get; set; }

    /// <summary>
    /// The outer environment of the for-of loop body evaluation.
    /// Needed because the saved execution context on async resume may have a
    /// block-scoped environment from let declarations inside the loop body.
    /// </summary>
    public Environments.Environment? OuterEnv { get; set; }

    /// <summary>
    /// True when the iteration's lhs setup (iteration env creation, BindingInstantiation,
    /// destructuring/simple-binding initialization) had already completed for the current
    /// value before suspension occurred (i.e. suspension happened inside the loop body, not
    /// inside destructuring). On resume, the lhs setup must be skipped to avoid re-running
    /// destructuring against a one-shot iterator that has already been consumed.
    /// </summary>
    public bool LhsBindingComplete { get; set; }

    /// <summary>
    /// True while the iteration's async-dispose chain is in flight. On resume, the
    /// for-of statement must read <see cref="DisposeResult"/> and act on it instead
    /// of resuming the body.
    /// </summary>
    public bool DisposeInProgress { get; set; }

    /// <summary>
    /// The final completion of the dispose chain (body+dispose), set by the dispose
    /// chain's continueWith callback just before the async function is resumed.
    /// </summary>
    public Completion DisposeResult { get; set; }
}

/// <summary>
/// Stores the state of a regular for loop when a generator yields inside it.
/// Saves loop variable values so they can be restored when resuming.
/// </summary>
internal sealed class ForLoopSuspendData : SuspendData
{
    /// <summary>
    /// The accumulated completion value from previous iterations.
    /// </summary>
    public JsValue AccumulatedValue { get; set; } = JsValue.Undefined;

    /// <summary>
    /// The environment that was current when the loop was entered — the one the loop must
    /// restore on exit.
    /// <para>
    /// It cannot be re-read from the execution context on resume. An async function captures
    /// <c>_savedContext</c> afresh at <em>every</em> await
    /// (<see cref="Interpreter.Expressions.JintAwaitExpression"/>), so the environment current at
    /// the top of a replayed body is the one that was live at the await, never the loop's outer
    /// environment. Which wrong environment that is depends on where the loop is resumed:
    /// </para>
    /// <para>
    /// Resuming into the <em>body</em> it is the body block's environment when the body declares
    /// let/const. Restoring that would leave a block environment current after the loop, which both
    /// leaks the block's bindings past it and — once the block parks and detaches that environment
    /// — leaves the chain no longer terminating in the global environment.
    /// </para>
    /// <para>
    /// Resuming into the <em>init</em> it is the first-attempt loop environment, which the resume
    /// goes on using (see <see cref="IterationEnv"/>) but whose suspended header binding is still in
    /// TDZ. Restoring that leaves a loop environment current after the loop, so reading an outer binding
    /// the header shadows throws ReferenceError — including through <c>typeof</c>, which must never
    /// throw for an out-of-scope name. It is also self-compounding: the value restored on exit is
    /// the same one written back here, so each further suspension chains another dead loop
    /// environment onto the next one's outer link.
    /// </para>
    /// <para>
    /// <see cref="ForOfSuspendData.OuterEnv"/> exists for exactly this reason and is the direct
    /// precedent. A generator does not need <em>this</em> field — it captures its context once at
    /// GeneratorStart and re-enters that same function-level context on every resume, so the
    /// environment it resumes with really is the loop's outer one. That argument is about the outer
    /// environment only, and emphatically does not extend to <see cref="IterationEnv"/>, which a
    /// generator needs exactly as much as an async function does; see the note there.
    /// </para>
    /// </summary>
    public Environments.Environment? OuterEnv { get; set; }

    /// <summary>
    /// The loop's live iteration environment at the moment of suspension, resumed into rather
    /// than rebuilt.
    /// <para>
    /// Rebuilding it and copying the binding values across is not equivalent. A closure created
    /// before the await has already captured the original environment, so a rebuild strands
    /// <em>the closure</em>, and only it: the loop's own test and update run in the environment the
    /// loop just installed — the new one — and go on agreeing with each other, while the closure
    /// alone keeps reading the abandoned one. So the loop appears to work and the captured
    /// function silently reports a stale value.
    /// </para>
    /// <para>
    /// This is needed for a generator just as much as for an async function, which is easy to miss
    /// because the argument on <see cref="OuterEnv"/> above ("a generator re-enters one
    /// function-level context") does not carry over. That context is the function's, not the
    /// loop's; the per-iteration environment is rebuilt on a generator's replay exactly as on an
    /// async function's, and
    /// <c>function* g() { let get; for (let i = 0; i &lt; 1; i++) { get = () =&gt; i; yield i; i = 42; } return get(); }</c>
    /// returns 42 with this field — the write after the yield lands in the environment the closure
    /// captured, as the spec requires — and 0 without it, the closure left reading an abandoned
    /// environment that never saw the write. Do not guard the save on the suspendable being an
    /// async function.
    /// </para>
    /// <para>
    /// <see cref="ForOfSuspendData.IterationEnv"/> is the direct precedent.
    /// </para>
    /// <para>
    /// A resume into the <em>init</em> reuses it too, for a different reason: the declaration
    /// resumes at the declarator that suspended (<see cref="VariableDeclarationSuspendData"/>), so the
    /// declarators before it, already initialized in this environment, are not run again.
    /// </para>
    /// <para>
    /// For a <c>using</c> or <c>await using</c> header it is also the environment holding the resources the
    /// declarations registered, which the loop disposes only once it has ended.
    /// </para>
    /// </summary>
    public DeclarativeEnvironment? IterationEnv { get; set; }

    /// <summary>
    /// True while a <c>using</c> or <c>await using</c> header's dispose is suspended on an await. On resume, the loop
    /// does not run again: it advances the dispose with the settled value (<see cref="BlockSuspendData.DisposeInProgress"/>).
    /// </summary>
    public bool DisposeInProgress { get; set; }
}

internal sealed class SwitchBlockSuspendData : SuspendData
{
    public JsValue Input { get; set; } = JsValue.Undefined;

    public int DefaultCaseIndex { get; set; } = -1;

    public JsValue AccumulatedValue { get; set; } = JsValue.Undefined;

    public DeclarativeEnvironment? BlockEnvironment { get; set; }

    public Environments.Environment? OuterEnvironment { get; set; }
}

/// <summary>
/// Stores the already-evaluated left operand of a binary, logical, or conditional
/// expression when evaluation suspends inside the right operand / branch. Reused
/// on resume so the left side (which may have observable side effects) is not
/// re-evaluated.
/// </summary>
internal sealed class LeftOperandSuspendData : SuspendData
{
    public JsValue LeftValue { get; set; } = JsValue.Undefined;
}

/// <summary>
/// Stores what one try statement has to remember across a suspension: the environments of a catch
/// clause suspended inside its body, and the completion a finalizer suspended inside <em>its</em>
/// body interrupted.
/// </summary>
internal sealed class TrySuspendData : SuspendData
{
    public DeclarativeEnvironment? CatchEnvironment { get; set; }

    public Environments.Environment? OuterEnvironment { get; set; }

    /// <summary>
    /// The <c>blockResult</c> of https://tc39.es/ecma262/#sec-try-statement-runtime-semantics-evaluation,
    /// parked while the finalizer is suspended and reinstated by step 3 when it resumes and completes
    /// normally.
    /// <para>
    /// The whole record is parked rather than a type and a value, because a Break or Continue keeps
    /// its [[Target]] in <see cref="Completion.Target"/>, which reads the label back out of the jump
    /// statement the record carries as its source. A type-and-value pair can neither express that
    /// target nor be turned back into such a completion at all — the constructor requires the
    /// matching jump statement.
    /// </para>
    /// <para>
    /// It lives here, per try statement, and not in one slot on the suspendable, because a finalizer
    /// may contain another try statement that parks a completion of its own before suspending; a
    /// single slot let the inner one consume the outer's.
    /// </para>
    /// </summary>
    public Completion? PendingCompletion { get; set; }
}

/// <summary>
/// Stores the resolved LHS Reference of an assignment (e.g. <c>obj[++i] = await y</c>) and, for a
/// compound one (<c>obj[++i] += await y</c>), its pre-mutation value, when evaluation suspends
/// inside the right-hand side. Reused on resume so the LHS — which may have observable side effects
/// in its base or its computed key — is not re-evaluated.
/// <para>
/// A compound assignment parks every left-hand side, a plain identifier included (<c>n += await y</c>):
/// its value is read once, before the right-hand side, so a write made while the frame is suspended
/// must not reach the result (sebastienros/jint#4268).
/// </para>
/// <para>
/// The parked Reference is owned by the suspendable until the resume consumes it, so the
/// suspension site deliberately does <em>not</em> return it to <c>Engine._referencePool</c>; the
/// completing resume does, alongside clearing this entry.
/// </para>
/// </summary>
internal sealed class AssignmentSuspendData : SuspendData
{
    public Reference Lref { get; set; } = null!;

    /// <summary>
    /// Unused by the simple assignment form, which reads no value from its target.
    /// </summary>
    public JsValue OriginalLeftValue { get; set; } = JsValue.Undefined;
}

/// <summary>
/// Stores an in-progress JsValue buffer and the next index to resume at when
/// evaluation of a sequence of sibling expressions (call/new arguments, array
/// literal elements) suspends. Reused on resume so already-evaluated entries
/// — which may have observable side effects — are not re-evaluated.
/// </summary>
internal sealed class ExpressionBufferSuspendData : SuspendData
{
    public JsValue[] Buffer { get; set; } = [];

    public int NextIndex { get; set; }
}

/// <summary>
/// Stores the in-progress operand buffer of a flattened <c>+</c> chain together with the two
/// cursors that reproduce ApplyStringOrNumericBinaryOperator's evaluate/ToPrimitive interleaving.
/// Reused on resume so a suspension inside any operand (e.g. <c>a + await x + b</c>) neither
/// re-evaluates nor re-coerces the operands that already ran — either of which may have
/// observable side effects.
/// </summary>
internal sealed class AdditionChainSuspendData : SuspendData
{
    public JsValue[] Buffer { get; set; } = [];

    /// <summary>Index of the next operand to evaluate.</summary>
    public int NextEvaluate { get; set; }

    /// <summary>Index of the next buffered operand to convert with ToPrimitive.</summary>
    public int NextPrimitive { get; set; }

    /// <summary>
    /// Index of the next coerced operand to fold into the result: 0 while the opening pair is still
    /// being produced, 2 or more once the chain's kind is known. Folding keeps pace with the
    /// coercions so a fold's TypeError precedes the next operand's side effects.
    /// </summary>
    public int NextFold { get; set; }

    /// <summary>
    /// The running value of a numeric chain, or <see langword="null"/> before the opening pair has
    /// been folded and for a string chain (whose partial result lives in
    /// <see cref="Buffer"/> as the already-coerced text of each operand).
    /// </summary>
    public JsValue? Accumulator { get; set; }
}

/// <summary>
/// Stores the partial target list and next expression index for an argument
/// list that contains spread elements (call/new/array-literal). Without
/// preservation, one-shot iterators (e.g. generators) would be re-iterated
/// on resume and yield empty — producing the wrong result.
/// </summary>
internal sealed class SpreadArgumentsSuspendData : SuspendData
{
    public SpreadListBuilder Target { get; set; } = null!;

    public int NextExpressionIndex { get; set; }
}

/// <summary>
/// Stores the resolved object-side state of a member expression (e.g.
/// <c>getObj()[await x]</c>) so that, when the property side suspends, the
/// object expression — which may have observable side effects — is not
/// re-evaluated on resume.
/// </summary>
internal sealed class MemberExpressionSuspendData : SuspendData
{
    public JsValue BaseValue { get; set; } = JsValue.Undefined;

    public object? BaseReferenceName { get; set; }

    public JsValue? ActualThis { get; set; }
}

/// <summary>
/// Stores the partially-built object and resume index for an object literal
/// (e.g. <c>{ a: ++i, b: await x, c: ++j }</c>) when evaluation suspends.
/// Without preservation, the leading properties would re-evaluate on resume,
/// doubling their side effects.
/// </summary>
internal sealed class ObjectExpressionSuspendData : SuspendData
{
    public ObjectInstance? Target { get; set; }

    /// <summary>
    /// Used by the fast-path builder, which accumulates into a separate
    /// PropertyDictionary that's installed on Target at the end.
    /// </summary>
    public PropertyDictionary? FastProperties { get; set; }

    public int NextIndex { get; set; }

    /// <summary>
    /// The already-converted property key of the property at <see cref="NextIndex"/>, parked when
    /// that property's <em>value</em> suspended (<c>{ [f()]: await x }</c>). Without it the resume
    /// re-runs the computed key expression, doubling its side effects and — when the key differs
    /// between calls — binding the value under the second call's name.
    /// <para>
    /// Null whenever the key of the property being resumed into has not been resolved yet: a static
    /// key (re-derived for free from the node), or a computed key whose own expression is what
    /// suspended.
    /// </para>
    /// </summary>
    public JsValue? PendingKey { get; set; }
}

/// <summary>
/// Stores the partially-built template literal accumulator and next interpolation
/// index. The accumulator includes the quasi text up to and including the one at
/// <see cref="NextExpressionIndex"/> (which was appended just before the
/// interpolation that suspended). <see cref="Deferred"/> is the part of the result before the accumulator,
/// when a long string substitution has already been joined without copying it.
/// </summary>
internal sealed class TemplateLiteralSuspendData : SuspendData
{
    public Jint.Native.JsString? Deferred { get; set; }

    public System.Text.StringBuilder Accumulator { get; set; } = new();

    public int NextExpressionIndex { get; set; }
}

/// <summary>
/// Stores the resolved tag callable (null for a tag that is not callable, a TypeError once the
/// interpolations are evaluated), this binding, and partially-evaluated
/// arguments array for a tagged template expression. <c>Args[0]</c> is the
/// template object; <c>Args[1..]</c> are the already-evaluated interpolation
/// values up to (but not including) <see cref="NextExpressionIndex"/>.
/// </summary>
internal sealed class TaggedTemplateSuspendData : SuspendData
{
    public ICallable? Tagger { get; set; }

    public JsValue ThisObject { get; set; } = JsValue.Undefined;

    public JsValue[] Args { get; set; } = [];

    public int NextExpressionIndex { get; set; }
}

/// <summary>
/// Stores the state of a for-await-of loop when an async function awaits inside it.
/// </summary>
internal sealed class ForAwaitSuspendData : SuspendData
{
    /// <summary>
    /// What the Await of the loop's step fulfilled with, a primitive included; <c>null</c> only while no step is in
    /// flight, so a primitive reaches step 8.c's <c>TypeError</c> rather than another step (sebastienros/jint#4489).
    /// </summary>
    public JsValue? SettledNextResult { get; set; }

    /// <summary>
    /// The rejected value if the iterator's next() Promise was rejected.
    /// When non-null, the for-await-of loop will throw this value on resume.
    /// </summary>
    public JsValue? RejectedValue { get; set; }

    /// <summary>
    /// The accumulated result value (v) from previous iterations.
    /// </summary>
    public JsValue AccumulatedValue { get; set; } = JsValue.Undefined;

    /// <summary>
    /// The current value being processed when a yield/await suspended mid-iteration
    /// (inside destructuring or inside the loop body).
    /// When set, the resume should skip the iterator step and use this value.
    /// </summary>
    public JsValue? CurrentValue { get; set; }

    /// <summary>
    /// The iteration environment for the current iteration, retained across an
    /// async-dispose suspension so the dispose state machine can advance on resume.
    /// </summary>
    public DeclarativeEnvironment? IterationEnv { get; set; }

    /// <summary>
    /// True when the iteration's lhs setup (iteration env creation, BindingInstantiation,
    /// destructuring/simple-binding initialization) had already completed for the current
    /// value before suspension occurred (i.e. suspension happened inside the loop body, not
    /// inside destructuring). On resume, the lhs setup must be skipped to avoid re-running
    /// destructuring against a one-shot iterator that has already been consumed.
    /// </summary>
    public bool LhsBindingComplete { get; set; }

    /// <summary>
    /// The outer environment of the for-of loop body evaluation, restored on
    /// resume from an async-dispose suspension.
    /// </summary>
    public Environments.Environment? OuterEnv { get; set; }

    /// <summary>
    /// True while the iteration's async-dispose chain is in flight. On resume,
    /// the for-of statement must read <see cref="DisposeResult"/> and act on it
    /// instead of awaiting the next iterator result.
    /// </summary>
    public bool DisposeInProgress { get; set; }

    /// <summary>
    /// The final completion of the dispose chain (body+dispose), set by the
    /// dispose chain's continueWith callback just before the async function
    /// is resumed.
    /// </summary>
    public Completion DisposeResult { get; set; }

    /// <summary>
    /// True while AsyncIteratorClose's Await — step 4.d of
    /// https://tc39.es/ecma262/#sec-asynciteratorclose — is in flight. On resume, the for-await-of
    /// statement finishes steps 5-8 from <see cref="CloseCompletion"/> and the settled value below
    /// instead of resuming the loop.
    /// </summary>
    public bool CloseInProgress { get; set; }

    /// <summary>
    /// The completion AsyncIteratorClose was called with: the loop's own completion, which steps 5
    /// and 8 hand back when the close produces none of its own.
    /// <para>
    /// Parked whole rather than as a type and a value, for the reason
    /// <see cref="TrySuspendData.PendingCompletion"/> documents: a Break or Continue keeps its
    /// [[Target]] in the jump statement the record carries, so a type-and-value pair could not
    /// express it.
    /// </para>
    /// </summary>
    public Completion CloseCompletion { get; set; }

    /// <summary>
    /// The value AsyncIteratorClose's Await settled with, recorded by the close continuation.
    /// </summary>
    public JsValue? CloseSettledValue { get; set; }

    /// <summary>
    /// Whether <see cref="CloseSettledValue"/> arrived as a rejection — step 6's "If innerResult is
    /// a throw completion". It is deliberately not carried in the suspendable's own
    /// <c>_resumeWithThrow</c>: a rejected close is not always a throw, since step 5 discards it
    /// when the loop already has a throw completion of its own.
    /// </summary>
    public bool CloseSettledRejected { get; set; }
}

/// <summary>
/// Stores the state of a block with lexical bindings when execution suspends within it.
/// </summary>
internal sealed class BlockSuspendData : SuspendData
{
    /// <summary>
    /// The block environment to reuse when resuming.
    /// </summary>
    public DeclarativeEnvironment? BlockEnvironment { get; set; }

    /// <summary>
    /// The outer environment to restore after the block completes.
    /// </summary>
    public Jint.Runtime.Environments.Environment? OuterEnvironment { get; set; }

    /// <summary>
    /// True while this block is suspended mid-dispose. On resume, the block
    /// must not re-execute its body — it must call ContinueDisposeResources
    /// to advance the dispose state machine.
    /// </summary>
    public bool DisposeInProgress { get; set; }
}

/// <summary>
/// Stores the object environment of a <c>with</c> statement when execution suspends inside its
/// body, so a replay resumes into that same environment instead of building a fresh one.
/// <para>
/// Unlike a block's, this environment is not merely an optimization to preserve: any statement
/// inside the body that saves its own outer environment across a suspension — every loop, block,
/// switch and catch clause does — saves <em>this</em> object environment, and restores it when it
/// exits. Rebuilding it on replay left those saves pointing at an environment no longer on the
/// chain, so restoring one detached the lexical chain from the global environment and the next
/// identifier walk failed its <c>GlobalEnvironment</c> cast with an
/// <see cref="InvalidCastException"/> — a .NET exception, so neither a script <c>try</c>/<c>catch</c>
/// nor an embedder catching <see cref="JavaScriptException"/> could see it.
/// </para>
/// </summary>
internal sealed class WithSuspendData : SuspendData
{
    /// <summary>
    /// The object environment created for the <c>with</c> body.
    /// </summary>
    public ObjectEnvironment? WithEnvironment { get; set; }

    /// <summary>
    /// The environment to restore once the body completes.
    /// </summary>
    public Environments.Environment? OuterEnvironment { get; set; }
}

/// <summary>
/// Stores the state of a sequence expression when a generator yields inside it.
/// Tracks which sub-expression was being evaluated when the generator suspended,
/// so on resume we skip already-evaluated sub-expressions (avoiding duplicate side effects).
/// </summary>
internal sealed class SequenceSuspendData : SuspendData
{
    /// <summary>
    /// The index of the sub-expression that was being evaluated when the generator suspended.
    /// </summary>
    public int ExpressionIndex { get; set; }
}

/// <summary>
/// Stores where a declaration list (<c>let a = …, b = …</c>) was when its frame suspended, so the resume
/// continues at that declarator instead of re-running the ones before it.
/// </summary>
/// <remarks>
/// Only a list with more than one declarator, one of which can suspend the enclosing frame, ever parks
/// one; the handler decides that at build time, so the ordinary declaration statement never touches the
/// dictionary.
/// </remarks>
internal sealed class VariableDeclarationSuspendData : SuspendData
{
    /// <summary>
    /// The index of the declarator whose initializer was being evaluated when the frame suspended.
    /// </summary>
    public int DeclarationIndex { get; set; }
}

/// <summary>
/// Parked when the expression of a <c>for</c>-<c>in</c> or <c>for</c>-<c>of</c> head suspends. It also says that
/// <c>for (var a = init in obj)</c> has run its initializer, so that the resume does not run it again. It shares the
/// key of the loop with the data of the body, which starts later.
/// </summary>
internal sealed class LoopHeadSuspendData : SuspendData
{
    /// <summary>
    /// The environment the loop runs in. An async function resumes in the environment its <c>await</c> suspended in,
    /// which is the one that holds the uninitialized names of the head.
    /// </summary>
    public Environments.Environment? OuterEnvironment { get; set; }
}

/// <summary>
/// Stores where an assignment, a <c>var</c> declarator or the initializer of a <c>for</c>-<c>in</c> puts its value when
/// that value suspends (<c>x = await y</c>) and a second lookup of the name could give another answer.
/// </summary>
/// <remarks>
/// The key is the handler of the name.
/// </remarks>
internal sealed class AssignmentTargetSuspendData : SuspendData
{
    /// <summary>
    /// The environment that binds the name, or <see langword="null"/> when none does.
    /// </summary>
    public Environments.Environment? Target { get; set; }
}

/// <summary>
/// Stores what a call (<c>f(…)</c>, <c>o.m(…)</c>, <c>super(…)</c>) or a <c>new</c> had resolved when its
/// argument list suspended, so the resume goes back into the arguments instead of evaluating the callee, and
/// every call and member read inside it, a second time.
/// </summary>
/// <remarks>
/// The handler parks it keyed by itself. Only a handler whose arguments may suspend, which is decided at build time,
/// ever parks one.
/// </remarks>
internal sealed class CallSuspendData : SuspendData
{
    /// <summary>
    /// The function the call invokes; for <c>new</c> and <c>super(…)</c>, the constructor.
    /// </summary>
    public JsValue Function { get; set; } = JsValue.Undefined;

    /// <summary>
    /// The this value the call passes. Unused by <c>new</c> and <c>super(…)</c>.
    /// </summary>
    public JsValue ThisValue { get; set; } = JsValue.Undefined;

    /// <summary>
    /// What the callee evaluated to, for the not-a-function message and a reference resolver's
    /// <c>TryGetCallable</c>: the value itself, or a <see cref="Reference"/> that stays rented while it is
    /// parked and goes back to the pool only when the call completes.
    /// </summary>
    public object? Callee { get; set; }

    /// <summary>
    /// Whether the callee is <c>%eval%</c> named by an identifier <c>eval</c>, which makes the call a direct
    /// eval.
    /// </summary>
    public bool DirectEval { get; set; }
}

/// <summary>
/// Stores the specifier a dynamic <c>import()</c> had evaluated when its options suspended, so the resume goes back
/// into the options instead of evaluating the specifier, and every call and getter inside it, a second time.
/// </summary>
/// <remarks>
/// Parked as <see cref="CallSuspendData"/> is: keyed by the handler, and only by one whose operands may suspend, which
/// is decided at build time.
/// </remarks>
internal sealed class ImportCallSuspendData : SuspendData
{
    /// <summary>
    /// The specifier's value, not yet converted: EvaluateImportCall calls <c>ToString</c> on it only once the
    /// options are in hand.
    /// </summary>
    public JsValue Specifier { get; set; } = JsValue.Undefined;
}

/// <summary>
/// The handler of a computed key, or of a default or member target of a pattern, that its frame suspended in. What the
/// operands inside it parked has their handlers as the keys, so the resume has to go through the same tree.
/// </summary>
/// <remarks>
/// Keyed by the expression's syntax node, since such an expression has no handler in the tree around it.
/// <see cref="Engine.EvaluatePropertyKeyExpression"/> parks it and takes it back.
/// </remarks>
internal sealed class KeyHandlerSuspendData : SuspendData
{
    public JintExpression Handler { get; set; } = null!;
}

internal sealed class SuspendDataDictionary
{
    /// <summary>
    /// Suspend data of every construct that has some parked (for-of loops, destructuring patterns, etc.).
    /// Most suspendables only ever park one at a time, so a single inline slot fronts the dictionary;
    /// a key never moves between slot and dictionary.
    /// </summary>
    private object? _dataKey;
    private SuspendData? _data;
    private Dictionary<object, SuspendData>? _moreData;

    /// <summary>
    /// Saved resume positions of statement lists, keyed by the JintStatementList instance.
    /// Statement lists are cached on shared interpreter handlers (function definitions,
    /// blocks, switch cases), so their resume position must live on the suspendable —
    /// two live generators from the same declaration would otherwise corrupt each other.
    /// Most suspendables track the function body and at most one block in it, so two inline slots
    /// front the dictionary; a key never moves between a slot and the dictionary.
    /// </summary>
    private object? _positionKey;
    private object? _secondPositionKey;
    private uint _position;
    private uint _secondPosition;
    private Dictionary<object, uint>? _morePositions;

    public uint GetStatementListPosition(object key)
    {
        if (ReferenceEquals(_positionKey, key))
        {
            return _position;
        }

        if (ReferenceEquals(_secondPositionKey, key))
        {
            return _secondPosition;
        }

        return _morePositions?.TryGetValue(key, out var index) == true ? index : 0;
    }

    public void SetStatementListPosition(object key, uint index)
    {
        if (ReferenceEquals(_positionKey, key))
        {
            _position = index;
            return;
        }

        if (ReferenceEquals(_secondPositionKey, key))
        {
            _secondPosition = index;
            return;
        }

        if ((_positionKey is null || _secondPositionKey is null) && _morePositions?.ContainsKey(key) != true)
        {
            if (_positionKey is null)
            {
                _positionKey = key;
                _position = index;
            }
            else
            {
                _secondPositionKey = key;
                _secondPosition = index;
            }

            return;
        }

        _morePositions ??= [];
        _morePositions[key] = index;
    }

    public void ClearStatementListPosition(object key)
    {
        if (ReferenceEquals(_positionKey, key))
        {
            _positionKey = null;
            _position = 0;
            return;
        }

        if (ReferenceEquals(_secondPositionKey, key))
        {
            _secondPositionKey = null;
            _secondPosition = 0;
            return;
        }

        _morePositions?.Remove(key);
    }

    /// <summary>
    /// Gets or creates suspend data of the specified type (for constructs without iterators).
    /// </summary>
    /// <remarks>
    /// One key holds one entry, so creating a second type under a key silently evicts the first. A handler
    /// that parks state of its own must therefore keep it off a key a helper already uses:
    /// <c>ExpressionCache</c> parks its argument buffer under the key it is handed, which is the handler itself on
    /// the hot lanes, and that is why <c>JintCallExpression.EvaluateSuspendable</c> hands it the argument list
    /// and keeps the handler's own key for <see cref="CallSuspendData"/> (sebastienros/jint#4314).
    /// </remarks>
    public T GetOrCreate<T>(object key, IteratorInstance? iteratorInstance = null) where T : SuspendData, new()
    {
        // An entry of another type under this key belongs to a construct that no longer owns it, so
        // it is treated as absent rather than cast: a handler that can evaluate a construct through
        // two lanes must keep the same lane across a suspension, but this backstop keeps a lapse from
        // escaping as an InvalidCastException.
        if (TryGet<T>(key, out var existing))
        {
            return existing;
        }

        var created = new T
        {
            Iterator = iteratorInstance,
        };
        Store(key, created);
        return created;
    }

    private void Store(object key, SuspendData data)
    {
        if (ReferenceEquals(_dataKey, key) || (_dataKey is null && _moreData?.ContainsKey(key) != true))
        {
            _dataKey = key;
            _data = data;
            return;
        }

        _moreData ??= [];
        _moreData[key] = data;
    }

    /// <summary>
    /// Tries to get existing suspend data of the specified type.
    /// </summary>
    public bool TryGet<T>(object key, [NotNullWhen(true)] out T? data) where T : SuspendData
    {
        SuspendData? entry = null;
        if (ReferenceEquals(_dataKey, key))
        {
            entry = _data;
        }
        else
        {
            _moreData?.TryGetValue(key, out entry);
        }

        data = entry as T;
        return data is not null;
    }

    /// <summary>
    /// Takes the suspend data of the specified type back, so it is read and removed in one step.
    /// </summary>
    /// <remarks>
    /// What an expression uses when it resumes. Its entry then lives only from a suspension to the next resume through
    /// it, and an error that leaves the expression has nothing to clean up. An entry that outlives the error is
    /// taken for the state of the next evaluation, in the next round of a loop that catches the error.
    /// </remarks>
    public bool TryTake<T>(object key, [NotNullWhen(true)] out T? data) where T : SuspendData
    {
        if (!TryGet(key, out data))
        {
            return false;
        }

        Clear(key);
        return true;
    }

    /// <summary>
    /// Clears suspend data for the given key when the construct completes.
    /// </summary>
    public void Clear(object key)
    {
        if (ReferenceEquals(_dataKey, key))
        {
            _dataKey = null;
            _data = null;
            return;
        }

        _moreData?.Remove(key);
    }

    /// <summary>
    /// How many constructs have suspend data parked, for tests proving that an entry does not outlive its construct.
    /// </summary>
    internal int Count => (_dataKey is null ? 0 : 1) + (_moreData?.Count ?? 0);
}
