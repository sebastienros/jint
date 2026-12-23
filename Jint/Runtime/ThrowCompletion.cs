using Jint.Native;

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
/// <c>catch (Exception e) when (ThrowCompletion.Is(e))</c>, never as a <see cref="JavaScriptException"/>.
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
    /// The completion's value: what was thrown, or a new error of <paramref name="realm"/> with the exception's message. Call
    /// it from a <c>catch</c> block, never a filter: it runs engine code, which must see the stack already unwound.
    /// </summary>
    internal static JsValue ValueOf(Exception exception, Realm realm) => exception switch
    {
        JavaScriptException javaScriptException => javaScriptException.Error,
        TypeErrorException => realm.Intrinsics.TypeError.Construct(exception.Message),
        RangeErrorException => realm.Intrinsics.RangeError.Construct(exception.Message),
        SyntaxErrorException => realm.Intrinsics.SyntaxError.Construct(exception.Message),
        ScriptPreparationException tooDeep when SyntaxNesting.IsTooDeep(tooDeep) => SyntaxNesting.CreateRangeError(realm),
        // Unreachable through the callers, whose filters decline anything this switch cannot map;
        // kept so the switch stays total and so a future caller without a filter still behaves.
        _ => throw exception
    };
#if NET8_0_OR_GREATER

    /// <summary>
    /// <paramref name="exception"/> as the exception a host is told about, for a site that reports it.
    /// </summary>
    internal static JavaScriptException ToJavaScriptException(Exception exception, Realm realm)
        => exception as JavaScriptException ?? new JavaScriptException(ValueOf(exception, realm));
#endif
}
