using System.Diagnostics.CodeAnalysis;
using Jint.Native;
using Jint.Native.Function;

namespace Jint.Runtime;

/// <summary>
/// The exceptions that are a JavaScript throw completion (https://tc39.es/ecma262/#sec-completion-record-specification-type):
/// a <see cref="JavaScriptException"/>, and the ones raised where no engine is at hand
/// (<see cref="Throw.TypeErrorNoEngine(string, Node)"/> and the like), which still have to become an error of some realm.
/// </summary>
/// <remarks>
/// A script's <c>catch</c> sees them because <see cref="Interpreter.JintStatementList"/> converts them. A built-in that
/// makes something of an abrupt completion itself (IfAbruptRejectPromise and its kin) has to as well, because no statement
/// need be in between: the callback, the getter or the conversion that threw may be a built-in's too. Catch them as
/// <c>catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))</c>, never as a <see cref="JavaScriptException"/>, and
/// read <c>thrown</c>, not <c>e</c>: <see cref="ExceptionFilter.Keep"/> says why.
/// What ends the run, a constraint or a cancellation (<see cref="Throw.MustPropagateHostException"/>), is none of them.
/// </remarks>
internal static class ThrowCompletion
{
    /// <summary>
    /// Whether <paramref name="exception"/> is one. Asked from exception filters, so it neither allocates nor throws.
    /// </summary>
    internal static bool Is(Exception exception) => exception switch
    {
        // Keep in lock-step with ValueOf's switch below.
        JavaScriptException or TypeErrorException or RangeErrorException or SyntaxErrorException => true,
        // A syntax tree too deep for the stack, built while script runs: see SyntaxNesting.
        ScriptPreparationException => SyntaxNesting.IsTooDeep(exception),
        _ => false,
    };

    /// <summary>
    /// <see cref="Is(Exception)"/> with <see cref="ExceptionFilter.Keep"/>, for a handler that reads the exception, which it
    /// takes from <paramref name="thrown"/>.
    /// </summary>
    internal static bool Is(Exception exception, [NotNullWhen(true)] ref Exception? thrown)
        => Is(exception) && ExceptionFilter.Keep(exception, ref thrown);

    /// <summary>
    /// <see cref="Is(Exception)"/> for a <c>try</c> whose <c>finally</c> has to know of an
    /// <see cref="Native.Promise.Interruption"/>: it also does what <see cref="Native.Promise.Interruption.Note"/> and
    /// <see cref="ExceptionFilter.Keep"/> do. The handler reads the exception from <paramref name="thrown"/>, and sets
    /// <paramref name="interruption"/> to <see langword="null"/>, because the filter can be asked again after it has taken one.
    /// </summary>
    internal static bool Is(Exception exception, out Exception? interruption, [NotNullWhen(true)] ref Exception? thrown)
    {
        Native.Promise.Interruption.Note(exception, out interruption);
        return interruption is null && ExceptionFilter.Keep(exception, ref thrown);
    }

    /// <summary>
    /// The completion's value: what was thrown, or a new error of <paramref name="realm"/> with the exception's message. Call
    /// it from a <c>catch</c> block, never a filter: it runs engine code, which must see the stack already unwound.
    /// </summary>
    internal static JsValue ValueOf(Exception exception, Realm realm) => exception switch
    {
        JavaScriptException javaScriptException => javaScriptException.Error,
        TypeErrorException => realm.Intrinsics.TypeError.Construct(exception.Message),
        RangeErrorException => realm.Intrinsics.RangeError.Construct(exception.Message),
        SyntaxErrorException => realm.Intrinsics.SyntaxError.Construct(exception.Message),
        ScriptPreparationException when SyntaxNesting.IsTooDeep(exception) => SyntaxNesting.CreateRangeError(realm),
        // Unreachable through the callers, whose filters decline anything this switch cannot map;
        // kept so the switch stays total and so a future caller without a filter still behaves.
        _ => throw exception
    };

    /// <summary>
    /// Whether <paramref name="exception"/> leaves an entry of the host as another one, which <see cref="ForHost"/>
    /// answers. Asked from exception filters, so it neither allocates nor throws.
    /// </summary>
    internal static bool ChangesForHost(Exception exception)
        => exception is TypeErrorException or RangeErrorException or SyntaxErrorException || SyntaxNesting.IsTooDeep(exception);

    /// <summary>
    /// What the host gets for an exception that no statement list has seen, because the host called a built-in itself: the
    /// JavaScript error it stands for. A tree too deep for the stack is the host's failure and stays what it is, not a
    /// RangeError for a script that called the host: see <see cref="SyntaxNesting"/>.
    /// </summary>
    internal static Exception ForHost(Exception exception, Engine engine)
    {
        if (exception is ScriptPreparationException tooDeep)
        {
            return SyntaxNesting.RethrowForHost(tooDeep);
        }

        var node = (exception as TypeErrorException)?.Node ?? engine._lastSyntaxElement;
        return new JavaScriptException(ValueOf(exception, engine.Realm)).SetJavaScriptLocation(node?.Location ?? default);
    }

    /// <summary>
    /// The realm of the error when <paramref name="callback"/>, called from a promise job, threw it: a job runs with no
    /// script on the stack, so the running realm is not the callback's. As https://tc39.es/ecma262/#sec-newpromisereactionjob
    /// step 3 has it, GetFunctionRealm(callback), or the current realm where that throws, for a revoked proxy.
    /// It does not call GetFunctionRealm itself, which would throw for that proxy while a job's exception is being handled.
    /// </summary>
    internal static Realm RealmOf(Engine engine, ICallable callback)
    {
        var target = (JsValue) callback;
        while (true)
        {
            switch (target)
            {
                case Function { _realm: { } realm }:
                    return realm;
                case BindFunction bound:
                    target = bound.BoundTargetFunction;
                    break;
                case JsProxy { IsRevoked: false } proxy:
                    target = proxy._target;
                    break;
                default:
                    return engine.Realm;
            }
        }
    }
}
