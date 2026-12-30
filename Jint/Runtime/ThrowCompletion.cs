using System.Diagnostics.CodeAnalysis;
using Jint.Native;
using Jint.Native.Error;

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
        ScriptPreparationException tooDeep => SyntaxNesting.IsTooDeep(tooDeep),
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
        ScriptPreparationException tooDeep when SyntaxNesting.IsTooDeep(tooDeep) => SyntaxNesting.CreateRangeError(realm),
        // The throw is unreachable through the callers, whose filters decline anything this switch cannot map;
        // kept so the switch stays total and so a future caller without a filter still behaves.
        _ => (EngineLessErrorConstructor(exception, realm) ?? throw exception).Construct(exception.Message)
    };

    /// <summary>
    /// The constructor in <paramref name="realm"/> of the error an exception raised without an engine stands for, or
    /// <see langword="null"/> for any other exception.
    /// </summary>
    internal static ErrorConstructor? EngineLessErrorConstructor(Exception exception, Realm realm) => exception switch
    {
        TypeErrorException => realm.Intrinsics.TypeError,
        RangeErrorException => realm.Intrinsics.RangeError,
        SyntaxErrorException => realm.Intrinsics.SyntaxError,
        _ => null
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
#if NET8_0_OR_GREATER

    /// <summary>
    /// <paramref name="exception"/> as the exception a host is told about, for a site that reports it.
    /// </summary>
    internal static JavaScriptException ToJavaScriptException(Exception exception, Realm realm)
        => exception as JavaScriptException ?? new JavaScriptException(ValueOf(exception, realm));
#endif
}
