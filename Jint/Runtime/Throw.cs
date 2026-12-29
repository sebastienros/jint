using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using Jint.Native;
using Jint.Native.Error;
using Jint.Runtime.CallStack;
using Jint.Runtime.Interop;
using Jint.Runtime.Modules;

namespace Jint.Runtime;

/// <summary>
/// Wraps known runtime type error information.
/// </summary>
internal sealed record ErrorDispatchInfo(ErrorConstructor ErrorConstructor, string? Message = null);

internal static class Throw
{
    internal static bool IsEngineAbortException(Exception exception)
        => EngineAbortRegistry.Exceptions.TryGetValue(exception, out _);

    /// <summary>
    /// The exceptions that end the run rather than complete it: each exists to bound or abort execution, so no
    /// JavaScript completion may discard it. IteratorClose step 5 lets a throw completion win over what <c>return</c>
    /// raises, but not over one of these. Jint's own <see cref="System.TimeoutException"/> and
    /// <see cref="System.OperationCanceledException"/> are on it through the engine-abort registry rather than by type, so that
    /// a host's own one, raised from a CLR <c>return</c>, is still a host failure the closing throw wins over.
    /// </summary>
    internal static bool MustPropagateHostException(Exception exception) => exception
        is System.Text.RegularExpressions.RegexMatchTimeoutException
        or System.PlatformNotSupportedException
        or System.OutOfMemoryException
        || IsEngineLimit(exception);

    /// <summary>
    /// The ones of <see cref="MustPropagateHostException"/> that only the engine raises. A member of the host can throw the
    /// others itself, and the ways into the host treat those as any other exception of the host.
    /// </summary>
    internal static bool IsEngineLimit(Exception exception) => exception
        is global::Jint.Runtime.ExecutionCanceledException
        or global::Jint.Runtime.MemoryLimitExceededException
        or global::Jint.Runtime.StatementsCountOverflowException
        or global::Jint.Runtime.RecursionDepthOverflowException
        || IsEngineAbortException(exception);

    private static void MarkEngineAbort(Exception exception)
        => EngineAbortRegistry.Exceptions.Add(exception, EngineAbortRegistry.Marker);

    private static class EngineAbortRegistry
    {
        internal static readonly ConditionalWeakTable<Exception, object> Exceptions = new();
        internal static readonly object Marker = new();
    }

    /// <summary>
    /// Renders <paramref name="value"/> for an error message without ever running user JavaScript.
    /// <para>
    /// This is the sanctioned way to put a <see cref="JsValue"/> into a <c>Throw.*</c> message. Writing
    /// <c>$"{value} is not a function"</c> instead is a bug: the message argument is evaluated eagerly, and
    /// <see cref="Native.Object.ObjectInstance.ToString"/> is <see cref="TypeConverter.ToString(JsValue)"/>
    /// — the full JavaScript ToString algorithm, which reads <c>@@toPrimitive</c>, reads <c>toString</c>,
    /// <b>calls it</b>, and reads <c>@@toStringTag</c>. That makes building the error observable (the extra
    /// <c>[[Get]]</c>s show up in a Proxy log) and lets a user <c>toString</c> that throws replace the error
    /// with its own exception.
    /// </para>
    /// <para>
    /// Every non-object <see cref="JsValue"/> renders from its own state and is therefore safe:
    /// <see cref="JsString"/> (and its concatenated/sliced forms) hands back its characters,
    /// <see cref="JsNumber"/>, <see cref="JsBigInt"/>, <see cref="JsBoolean"/>, <see cref="JsNull"/> and
    /// <see cref="JsUndefined"/> are pure conversions, and <see cref="JsSymbol"/> renders
    /// SymbolDescriptiveString over an own field, so a symbol keeps its description. An object has no safe
    /// value rendering at all, so it is reported as its shape rather than its contents.
    /// </para>
    /// <para>
    /// Prefer this wherever the offending <i>value</i> is what the reader needs. Where the reader needs the
    /// <i>kind</i> of thing that was passed rather than which one, <c>value.Type</c> is the better answer and
    /// is equally safe; and where a guard already proves the value is a primitive, interpolating it directly
    /// is fine — say so in a comment, because the next sweep for this bug class will look at that line again.
    /// </para>
    /// </summary>
    public static string SafeToDisplayString(JsValue value)
    {
        return value.IsObject() ? "[object]" : value.ToString();
    }

    [DoesNotReturn]
    public static void SyntaxError(Realm realm, string? message = null)
    {
        throw CreateSyntaxError(realm, message);
    }

    [DoesNotReturn]
    public static void SyntaxError(Realm realm, string message, in SourceLocation location)
    {
        throw CreateSyntaxError(realm, message).SetJavaScriptLocation(in location);
    }

    public static JavaScriptException CreateSyntaxError(Realm realm, string? message)
    {
        return new JavaScriptException(realm.Intrinsics.SyntaxError, message);
    }

    [DoesNotReturn]
    public static void ArgumentException(string? message = null)
    {
        ArgumentException(message, paramName: null);
    }

    [DoesNotReturn]
    public static void ArgumentException(string? message, string? paramName)
    {
        throw new ArgumentException(message, paramName);
    }

    [DoesNotReturn]
    public static void ReferenceError(Realm realm, Reference reference)
    {
        ReferenceNameError(realm, reference?.ReferencedName?.ToString());
    }

    [DoesNotReturn]
    public static void ReferenceNameError(Realm realm, string? name)
    {
        var message = name != null ? name + " is not defined" : null;
        ReferenceError(realm, message);
    }

    [DoesNotReturn]
    public static void ReferenceError(Realm realm, string? message)
    {
        var location = realm.GlobalObject.Engine.GetLastSyntaxElement()?.Location ?? default;
        throw new JavaScriptException(realm.Intrinsics.ReferenceError, message).SetJavaScriptLocation(in location);
    }

    [DoesNotReturn]
    public static void SyntaxErrorNoEngine(string? message = null)
    {
        throw new SyntaxErrorException(message);
    }

    [DoesNotReturn]
    public static void TypeErrorNoEngine(string? message = null, Node? source = null)
    {
        throw new TypeErrorException(message, source);
    }

    [DoesNotReturn]
    public static void TypeError(Realm realm, string? message = null)
    {
        var location = realm.GlobalObject.Engine.GetLastSyntaxElement()?.Location ?? default;
        throw new JavaScriptException(realm.Intrinsics.TypeError, message).SetJavaScriptLocation(in location);
    }

    /// <summary>
    /// Throws the TypeError used when an interop method or constructor call cannot be resolved.
    /// The originating CLR <paramref name="clrType"/> (and optional <paramref name="memberName"/>) are
    /// recorded on the error object so the host can read them via <see cref="JintException.TryGetClrType"/>
    /// without parsing the message. They are CLR fields, not JavaScript properties, so the running script
    /// cannot observe them; this is independent of <see cref="Options.InteropOptions.ExposeDetailedResolutionErrors"/>.
    /// A configured <see cref="Options.InteropOptions.ClrResolutionErrorDecorator"/> runs against the error
    /// object before the exception is created, so a rewritten <c>message</c> also becomes <see cref="Exception.Message"/>.
    /// </summary>
    [DoesNotReturn]
    public static void InteropResolutionError(
        Realm realm,
        string message,
        Type clrType,
        string? memberName,
        JsCallArguments arguments,
        MethodDescriptor[]? candidates)
    {
        var engine = realm.GlobalObject.Engine;
        var location = engine.GetLastSyntaxElement()?.Location ?? default;

        var error = realm.Intrinsics.TypeError.Construct(message);

        // The error value survives the interpreter's throw-completion reconstruction (the .NET exception
        // instance does not), so record the CLR origin on the error object rather than on Exception.Data.
        if (error is ErrorInstance errorInstance)
        {
            errorInstance.SetClrResolutionInfo(clrType, memberName);
        }

        var decorator = engine.Options.Interop.ClrResolutionErrorDecorator;
        if (decorator is not null)
        {
            // the info object (and its argument copy) is only built when a decorator is configured - cold path
            decorator(engine, error, new ClrResolutionErrorInfo(clrType, memberName, arguments, candidates));
        }

        throw new JavaScriptException(error).SetJavaScriptLocation(in location);
    }

    /// <summary>
    /// Throws the TypeError of a call whose arguments no CLR signature binds: the one answer a method and a delegate
    /// give.
    /// </summary>
    [DoesNotReturn]
    public static void NoMatchingMethod(
        Engine engine,
        Type clrType,
        string memberName,
        JsCallArguments arguments,
        MethodDescriptor[] candidates)
    {
        var message = engine.Options.Interop.ExposeDetailedResolutionErrors
            ? InteropErrorHelper.CreateNoMatchingMethodMessage(clrType, memberName, arguments, candidates)
            : "No public methods with the specified arguments were found.";

        InteropResolutionError(engine.Realm, message, clrType, memberName, arguments, candidates);
    }

    [DoesNotReturn]
    public static void RangeError(Realm realm, string? message = null)
    {
        var location = realm.GlobalObject.Engine.GetLastSyntaxElement()?.Location ?? default;
        throw new JavaScriptException(realm.Intrinsics.RangeError, message).SetJavaScriptLocation(in location);
    }

    public static ErrorDispatchInfo CreateUriError(Realm realm, string message)
    {
        return new ErrorDispatchInfo(realm.Intrinsics.UriError, message);
    }

    public static ErrorDispatchInfo CreateRangeError(Realm realm, string message)
    {
        return new ErrorDispatchInfo(realm.Intrinsics.RangeError, message);
    }

    [DoesNotReturn]
    public static void NotImplementedException(string? message = null)
    {
        throw new NotImplementedException(message);
    }

    [DoesNotReturn]
    public static void ArgumentOutOfRangeException(string paramName, string message)
    {
        throw new ArgumentOutOfRangeException(paramName, message);
    }

    [DoesNotReturn]
    public static void OverflowException(string message)
    {
        throw new OverflowException(message);
    }

    [DoesNotReturn]
    public static void TimeoutException()
    {
        var exception = new TimeoutException();
        MarkEngineAbort(exception);
        throw exception;
    }

    [DoesNotReturn]
    public static void TimeoutException(string message)
    {
        var exception = new TimeoutException(message);
        MarkEngineAbort(exception);
        throw exception;
    }

    [DoesNotReturn]
    public static void OperationCanceledException(CancellationToken cancellationToken)
    {
        var exception = new OperationCanceledException(cancellationToken);
        MarkEngineAbort(exception);
        throw exception;
    }

    [DoesNotReturn]
    public static void StatementsCountOverflowException()
    {
        throw new StatementsCountOverflowException();
    }

    [DoesNotReturn]
    public static void ArgumentOutOfRangeException()
    {
#pragma warning disable MA0015
        throw new ArgumentOutOfRangeException();
#pragma warning restore MA0015
    }

    [DoesNotReturn]
    public static void NotSupportedException(string? message = null)
    {
        throw new NotSupportedException(message);
    }

    [DoesNotReturn]
    public static void InvalidOperationException(string? message = null, Exception? exception = null)
    {
        throw new InvalidOperationException(message, exception);
    }

    [DoesNotReturn]
    public static void PromiseRejectedException(JsValue error)
    {
        throw new PromiseRejectedException(error);
    }

    [DoesNotReturn]
    public static void JavaScriptException(Engine engine, JsValue value, in Completion result)
    {
        throw new JavaScriptException(value).SetJavaScriptCallstack(engine, result.Location);
    }

    [DoesNotReturn]
    public static void JavaScriptException(Engine engine, JsValue value, in SourceLocation location)
    {
        throw new JavaScriptException(value).SetJavaScriptCallstack(engine, in location);
    }

    [DoesNotReturn]
    public static void JavaScriptException(ErrorConstructor errorConstructor, string message)
    {
        throw new JavaScriptException(errorConstructor, message);
    }

    /// <summary>
    /// Creates and throws a JavaScript exception from a CLR exception, applying any configured decorator.
    /// When the engine has an active syntax element, the resulting <see cref="Jint.Runtime.JavaScriptException"/>
    /// is annotated with the current JavaScript source location and call-stack string.
    /// </summary>
    [DoesNotReturn]
    public static void FromClrException(Engine engine, Exception clrException)
    {
        var error = engine.Realm.Intrinsics.Error.Construct(clrException.Message);

        // The error value survives the interpreter's throw-completion reconstruction (the .NET exception
        // instance does not), so the only place the originating exception can be recorded and still reach
        // the host is the error object itself. Attached before the decorator runs, so a decorator can read it.
        if (error is ErrorInstance errorInstance)
        {
            errorInstance.SetClrException(clrException);
        }

        engine.Options.Interop.ClrExceptionErrorDecorator?.Invoke(engine, error, clrException);

        var jsException = new JavaScriptException(error);
        var location = engine._lastSyntaxElement?.Location ?? default;
        if (location != default)
        {
            // overwriteExisting:false preserves a "stack" property a decorator may have written
            // (e.g. copying clrException.StackTrace onto the JS Error).
            jsException.SetJavaScriptCallstack(engine, in location, overwriteExisting: false);
        }
        throw jsException;
    }

    [DoesNotReturn]
    public static void RecursionDepthOverflowException(JintCallStack currentStack, bool preserveTop = false)
    {
        var current = currentStack.Pop();
        var exception = new RecursionDepthOverflowException(currentStack, current.ToString());
        if (preserveTop)
        {
            currentStack.RestoreTop(in current);
        }
        throw exception;
    }

    [DoesNotReturn]
    public static void ArgumentNullException(string paramName)
    {
        throw new ArgumentNullException(paramName);
    }

    [DoesNotReturn]
    public static void MeaningfulException(Engine engine, Exception exception)
        => FromHost(engine, exception is TargetInvocationException { InnerException: { } inner } ? inner : exception);

    /// <summary>
    /// Throws <paramref name="exception"/>, which came out of code of the host, as an error of the script if
    /// <see cref="Options.InteropOptions.ExceptionHandler"/> says so, and as it is if not. The handler is not asked again about
    /// one that it left to the host.
    /// </summary>
    [DoesNotReturn]
    internal static void FromHost(Engine engine, Exception exception)
    {
        if (!ReferenceEquals(engine._exceptionLeftToHost, exception))
        {
            if (engine.Options.Interop.ExceptionHandler(exception))
            {
                FromClrException(engine, exception);
            }

            engine.LeaveToHost(exception);
        }

        ExceptionDispatchInfo.Capture(exception).Throw();
#pragma warning disable CS8763
    }
#pragma warning restore CS8763

    [DoesNotReturn]
    internal static void Error(Engine engine, string message)
    {
        throw new JavaScriptException(engine.Realm.Intrinsics.Error, message);
    }

    [DoesNotReturn]
    public static void PlatformNotSupportedException(string message)
    {
        throw new PlatformNotSupportedException(message);
    }

    [DoesNotReturn]
    public static void MemoryLimitExceededException(string message)
    {
        throw new MemoryLimitExceededException(message);
    }

    [DoesNotReturn]
    public static void ExecutionCanceledException()
    {
        throw new ExecutionCanceledException();
    }

    [DoesNotReturn]
    public static void ModuleResolutionException(string message, string specifier, string? parent, string? filePath = null)
    {
        throw new ModuleResolutionException(message, specifier, parent, filePath);
    }

    [DoesNotReturn]
    public static void InvalidPreparedScriptArgumentException(string paramName)
    {
        throw new ArgumentException($"Instances of {typeof(Prepared<Script>)} returned by {nameof(Engine.PrepareScript)} are allowed only.", paramName);
    }

    [DoesNotReturn]
    public static void InvalidPreparedModuleArgumentException(string paramName)
    {
        throw new ArgumentException($"Instances of {typeof(Prepared<AstModule>)} returned by {nameof(Engine.PrepareModule)} are allowed only.", paramName);
    }
}
