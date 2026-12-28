using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Native.Error;

/// <summary>
/// Host-only facts about the CLR origin of an <see cref="ErrorInstance"/>, held behind a single reference
/// rather than as one field per fact. Errors that came out of CLR interop are a small minority of the errors
/// an engine builds, so a field per fact would have every error object carrying the ones it never fills.
/// </summary>
internal sealed record ClrErrorContext(
    Type? ResolutionType,
    string? ResolutionMemberName,
    Exception? ClrException,
    object? ModuleErrorPolicyToken,
    int Interruption)
{
    internal static readonly ClrErrorContext None = new(null, null, null, null, 0);
}

/// <summary>
/// Marks an object that carries the specification's <c>[[ErrorData]]</c> internal slot, which is the brand
/// <c>Error.isError</c> tests — https://tc39.es/ecma262/#sec-error.iserror.
/// </summary>
/// <remarks>
/// <para>
/// The slot is <b>not</b> a property of <see cref="ErrorInstance"/>: <c>%Error.prototype%</c> and every
/// <c>%NativeError.prototype%</c> derive from it and must answer <see langword="false"/>, because
/// https://tc39.es/ecma262/#sec-properties-of-the-error-prototype-object says such a prototype "is an
/// ordinary object" and "is not an Error instance and does not have an [[ErrorData]] internal slot". So the
/// slot is asserted by exactly the types that have it, one of which — <see cref="JsError"/> — is sealed and
/// cannot simply be widened to cover the other.
/// </para>
/// <para>
/// A marker interface rather than an <c>InternalTypes</c> bit: <c>InternalTypes</c> says of itself that "no
/// int flag bits remain" — <c>FastCallGuard</c> already borrows the two above its top — and the only consumer
/// is <c>Error.isError</c>, which is on no hot path and would not repay a bit even if one were free. The
/// check keeps <see cref="JsError"/>'s sealed exact-type test first, so the interface-map scan is reached
/// only by the rare error object that is not a <see cref="JsError"/>.
/// </para>
/// </remarks>
internal interface IErrorData;

/// <summary>
/// An error object that carries its <c>name</c> and <c>message</c> in internal slots, because the interface
/// that defines it exposes them as <i>accessors</i> on its prototype rather than as own data properties.
/// </summary>
/// <remarks>
/// <para>
/// It exists for one reader: <c>Jint.Diagnostics.ValueSlotReader.ErrorText</c>, which may call nothing. A
/// renderer that refuses every accessor is right about a script-defined one and wrong about
/// <c>DOMException</c>, whose <c>name</c> and <c>message</c> are WebIDL prototype accessors by design
/// (https://webidl.spec.whatwg.org/#idl-DOMException) — so without this, <c>console.log(e)</c> turns
/// <c>AbortError: x</c> into <c>Error</c>. Answering from the slot is what the accessor itself does.
/// </para>
/// <para>
/// An interface rather than a type test, because the type is in <c>Jint/WebApi/</c> and gated to
/// <c>net8.0</c> while the reader is not: a <c>#if</c> in a shared reader is exactly what
/// <c>Jint/Extensions/AGENTS.md</c> argues against. It is also what makes the answer un-spoofable — a script
/// cannot construct an implementation, so nothing script installs can be mistaken for a slot.
/// </para>
/// </remarks>
internal interface IErrorTextSlots
{
    /// <summary>The <c>name</c> the instance carries, or <see langword="null"/> when it carries none.</summary>
    JsString? ErrorNameSlot { get; }

    /// <summary>The <c>message</c> the instance carries, or <see langword="null"/> when it carries none.</summary>
    JsString? ErrorMessageSlot { get; }
}

public class ErrorInstance : ObjectInstance
{
    private protected ErrorInstance(Engine engine, ObjectClass objectClass)
        : base(engine, objectClass)
    {
    }

    /// <summary>
    /// Host-only facts about the CLR origin of this error, or null for an error that has none. This is plain
    /// CLR state and not JavaScript properties, so a running script cannot observe it; the host reads it
    /// through the <see cref="JintException"/> accessors.
    /// </summary>
    private ClrErrorContext? _clrContext;

    /// <summary>
    /// When this error was produced by a failed CLR interop method or constructor resolution, the
    /// originating CLR type. Read host-side via <see cref="JintException.TryGetClrType"/>.
    /// </summary>
    internal Type? ClrResolutionType => _clrContext?.ResolutionType;

    internal string? ClrResolutionMemberName => _clrContext?.ResolutionMemberName;

    /// <summary>
    /// When this error stands in for a CLR exception thrown out of host code — a delegate, a reflected member,
    /// a proxy trap — or by the conversion of a value script writes, the exception itself. Read host-side via <see cref="JintException.TryGetClrException"/>.
    /// </summary>
    internal Exception? ClrException => _clrContext?.ClrException;

    internal bool HasModuleErrorPolicyToken(object token)
        => ReferenceEquals(_clrContext?.ModuleErrorPolicyToken, token);

    /// <summary>
    /// Records where a failed CLR resolution came from, keeping any exception already recorded.
    /// </summary>
    /// <remarks>
    /// The facts behind <see cref="ClrErrorContext"/> are independent, and each setter owns only its own.
    /// The error of a write that does not convert has both: the member, and the exception of the conversion.
    /// </remarks>
    internal void SetClrResolutionInfo(Type clrType, string? memberName)
    {
        _clrContext = (_clrContext ?? ClrErrorContext.None) with { ResolutionType = clrType, ResolutionMemberName = memberName };
    }

    /// <summary>
    /// Records the CLR exception this error stands in for, keeping any resolution origin already recorded.
    /// See <see cref="SetClrResolutionInfo"/> for why the two must not clobber each other.
    /// </summary>
    internal void SetClrException(Exception clrException)
    {
        _clrContext = (_clrContext ?? ClrErrorContext.None) with { ClrException = clrException };
    }

    /// <summary>
    /// The number of the interruption this error stands for (<see cref="CreateInterruption"/>), or 0. It names nothing that
    /// was interrupted, so script that keeps the error keeps only the exception.
    /// </summary>
    internal int Interruption => _clrContext?.Interruption ?? 0;

    /// <summary>
    /// The error for whoever waits for something that an exception ended which is no throw completion: a limit, a
    /// cancellation, or an exception of a host function that script may not catch.
    /// </summary>
    /// <remarks>
    /// The specification has no such end. The exception goes on to the host, and what it ended is settled as after a
    /// <c>throw</c>, because otherwise the next one to wait for it would wait for ever. Script can catch this error only in a
    /// later job. Such a job runs with or without it, and with new limits when it belongs to a new call.
    /// </remarks>
    internal static ErrorInstance CreateInterruption(Realm realm, string message, Exception exception)
    {
        var constructor = realm.Intrinsics.Error;
        var engine = constructor.Engine;

        // Not Throw.CreateClrError: it runs the decorator of the host, whose own exception would replace this one.
        var error = (ErrorInstance) constructor.Construct(
            engine.Options.Interop.ExposeDetailedExceptionMessages ? $"{message} {exception.Message}" : message);
        error._clrContext = ClrErrorContext.None with { ClrException = exception, Interruption = ++engine._interruptions };
        return error;
    }

    internal void SetModuleErrorPolicyToken(object token)
    {
        _clrContext = (_clrContext ?? ClrErrorContext.None) with { ModuleErrorPolicyToken = token };
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-installerrorcause
    /// </summary>
    internal void InstallErrorCause(JsValue options)
    {
        if (options is ObjectInstance oi && oi.HasProperty(CommonProperties.Cause))
        {
            var cause = oi.Get(CommonProperties.Cause);
            CreateNonEnumerableDataPropertyOrThrow(CommonProperties.Cause, cause);
        }
    }

    public override string ToString()
    {
        return ErrorPrototype.ToErrorString(this);
    }
}
