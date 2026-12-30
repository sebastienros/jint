using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Jint.Runtime.Interop;

/// <summary>
/// An exception that a member of the host throws while script calls it.
/// </summary>
/// <remarks>
/// Script can call the host, which calls script again, as deep as it likes. A <c>catch</c> that throws keeps the frames of
/// every level below on the stack. So a boundary to the host catches only what <see cref="MayReachScript"/> says, and
/// anything else passes it untouched.
/// </remarks>
internal static class HostException
{
    /// <summary>
    /// Whether <paramref name="exception"/> can become an error of the script, so that
    /// <see cref="Throw.MeaningfulException"/> has to see it. This is the exception filter of a boundary to the host.
    /// </summary>
    /// <remarks>
    /// It is <see langword="false"/> for what ends the run, and for what <see cref="Options.InteropOptions.ExceptionHandler"/>
    /// leaves to the host. The filter does not ask a handler that the host has set, because it runs before any
    /// <c>finally</c> below has. A boundary asks once, and the engine remembers the answer for those further out.
    /// </remarks>
    internal static bool MayReachScript(Engine engine, Exception exception)
    {
        if (exception is TargetInvocationException || ThrowCompletion.Is(exception))
        {
            return true;
        }

        return !Throw.MustPropagateHostException(exception)
               && HasHandler(engine)
               && !ReferenceEquals(engine._exceptionLeftToHost, exception);
    }

    /// <summary>
    /// <see cref="MayReachScript"/> for a boundary where only a handler of the host changes anything: without one every
    /// exception passes it untouched, and an error of the script (<see cref="ThrowCompletion"/>) always does.
    /// </summary>
    internal static bool AsksHandler(Engine engine, Exception exception)
        => HasHandler(engine) && !ThrowCompletion.Is(exception) && MayReachScript(engine, exception);

    /// <summary>Whether the host has set an <see cref="Options.InteropOptions.ExceptionHandler"/>.</summary>
    internal static bool HasHandler(Engine engine)
        => engine.Options.Interop.ExceptionHandler != Options.InteropOptions._defaultExceptionHandler;

    /// <summary>
    /// Ends a call whose exception <see cref="MayReachScript"/> let in: with an error of the script, or with the exception.
    /// </summary>
    /// <remarks>
    /// Such a call never gets to the check of the constraints after it, so the check is made here. A loop of calls that
    /// throw would otherwise run past a limit.
    /// </remarks>
    [DoesNotReturn]
    internal static void EndCall(Engine engine, Exception exception)
    {
        engine.CheckAmortizedConstraintsAtHostBoundary();
        Throw.MeaningfulException(engine, exception);
    }

    /// <summary>
    /// The exception filter of a lane that calls a member directly and wraps what it throws, as reflection does, for a
    /// caller that catches <see cref="TargetInvocationException"/>.
    /// </summary>
    internal static bool NeedsWrapper(Engine engine, Exception exception)
        => exception is not TargetInvocationException && MayReachScript(engine, exception);

    /// <summary>
    /// <see cref="NeedsWrapper(Engine, Exception)"/> for the members of a dictionary or a collection. Their caller reads an
    /// answer from some exceptions, such as a key that is not there, so only what ends the run stays as it is. A
    /// <see cref="PlatformNotSupportedException"/> is wrapped, because hosts get it from a dictionary that way.
    /// </summary>
    internal static bool NeedsWrapper(Exception exception)
        => exception is PlatformNotSupportedException
           || (exception is not TargetInvocationException && !Throw.MustPropagateHostException(exception));

    /// <summary>
    /// <see cref="MethodBase.Invoke(object, object[])"/>, which wraps only what <see cref="NeedsWrapper(Engine, Exception)"/> says and an
    /// <see cref="ArgumentException"/> of the method. One that is not wrapped says that the arguments do not fit
    /// (<see cref="IsRefusal"/>).
    /// </summary>
    /// <remarks>
    /// On the .NET Framework reflection wraps every exception itself, at every level.
    /// </remarks>
    internal static object? Invoke(Engine engine, MethodBase method, object? target, object?[] arguments)
        => InvokeCore(engine, method, target, arguments);

    /// <summary>
    /// The object that a constructor of the host makes. What the constructor throws ends the call, see <see cref="EndCall"/>.
    /// </summary>
    internal static object Create(Engine engine, ConstructorInfo constructor, object?[] arguments)
    {
        try
        {
            return Invoke(engine, constructor, target: null, arguments)!;
        }
        catch (TargetInvocationException exception)
        {
            EndCall(engine, exception);
            return null!;
        }
    }

    /// <summary>
    /// The value of a struct that is made without arguments: from its own constructor without parameters, which is code of
    /// the host, or else its default.
    /// </summary>
    internal static object CreateStruct(
        Engine engine,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type)
        => type.GetConstructor([]) is { } constructor
            ? Create(engine, constructor, [])
            : Activator.CreateInstance(type)!;

    /// <summary>
    /// <see cref="Invoke"/> for a member of a dictionary or a collection, with the filter
    /// <see cref="NeedsWrapper(Exception)"/>.
    /// </summary>
    internal static object? InvokeEntryMember(MethodInfo method, object target, params object?[] arguments)
        => InvokeCore(engine: null, method, target, arguments);

    /// <summary>
    /// <see cref="PropertyInfo.GetValue(object, object[])"/> with the filter of <see cref="Invoke"/>, or without an engine with
    /// the one of <see cref="InvokeEntryMember"/>. Reflection says itself that a property has no getter.
    /// </summary>
    internal static object? GetValue(Engine? engine, PropertyInfo property, object target, params object?[] index)
        => property.GetMethod is { } getter ? InvokeCore(engine, getter, target, index) : property.GetValue(target, index);

    /// <summary><see cref="GetValue"/> for <see cref="PropertyInfo.SetValue(object, object)"/>.</summary>
    internal static void SetValue(Engine? engine, PropertyInfo property, object target, object? value)
    {
        if (property.SetMethod is { } setter)
        {
            InvokeCore(engine, setter, target, [value]);
        }
        else
        {
            property.SetValue(target, value);
        }
    }

    /// <summary>
    /// Whether an <see cref="ArgumentException"/> out of <see cref="Invoke"/> says that the arguments do not fit. Otherwise the
    /// handler has left it to the host already, further in.
    /// </summary>
    internal static bool IsRefusal(Engine engine, ArgumentException exception)
        => !ReferenceEquals(engine._exceptionLeftToHost, exception);

    private static object? InvokeCore(Engine? engine, MethodBase method, object? target, object?[] arguments)
    {
#if NET8_0_OR_GREATER
        Exception? thrown = null;
        try
        {
            return method is ConstructorInfo constructor
                ? constructor.Invoke(BindingFlags.DoNotWrapExceptions, binder: null, arguments, culture: null)
                : method.Invoke(target, BindingFlags.DoNotWrapExceptions, binder: null, arguments, culture: null);
        }
        catch (Exception e) when (IsWrappedByReflection(engine, e) && Accepts(method, target, arguments) && ExceptionFilter.Keep(e, ref thrown))
        {
            throw new TargetInvocationException(thrown);
        }
#else
        return method is ConstructorInfo constructor ? constructor.Invoke(arguments) : method.Invoke(target, arguments);
#endif
    }

    /// <summary>
    /// <see cref="Invoke"/> for a member whose failure only means that it has no value to give. What ends the run
    /// (<see cref="Throw.MustPropagateHostException"/>) is no such failure: the member may have called script, which reached a
    /// limit.
    /// </summary>
    internal static object? InvokeOrNull(Engine engine, MethodBase method, object? target, object?[] arguments)
    {
        try
        {
            return Invoke(engine, method, target, arguments);
        }
        catch (Exception e) when (e is TargetInvocationException || !Throw.MustPropagateHostException(e))
        {
            if (e is TargetInvocationException { InnerException: { } inner } && Throw.MustPropagateHostException(inner))
            {
                // Only on the .NET Framework, whose reflection wraps this too.
                Throw.MeaningfulException(engine, e);
            }

            return null;
        }
    }

#if NET8_0_OR_GREATER
    /// <summary>The filter of <see cref="InvokeCore"/> for an exception of the member.</summary>
    /// <remarks>
    /// Reflection wraps also a <see cref="TargetInvocationException"/> that the member throws, and the caller of
    /// <see cref="Invoke"/> takes one wrapper off. Nobody takes it off for <see cref="InvokeEntryMember"/>, so there it stays
    /// the only one: another at each level of a recursion would keep every level on the stack.
    /// </remarks>
    private static bool IsWrappedByReflection(Engine? engine, Exception exception)
    {
        if (engine is null)
        {
            return NeedsWrapper(exception);
        }

        return exception is TargetInvocationException
               || NeedsWrapper(engine, exception)
               || (exception is ArgumentException refusal && IsRefusal(engine, refusal));
    }

    /// <summary>Whether reflection calls the method with these arguments, and so did not refuse the call itself.</summary>
    /// <remarks>
    /// It says no for a pointer, which reflection takes from an <see cref="IntPtr"/> or a <see cref="Pointer"/>. Only a
    /// converter of the host could make one, and then its <see cref="ArgumentException"/> counts as a refusal.
    /// </remarks>
    private static bool Accepts(MethodBase method, object? target, object?[] arguments)
    {
        var type = method.DeclaringType!;
        if (method.ContainsGenericParameters
            || (method is MethodInfo called
                ? called.ReturnType.IsByRefLike || !(called.IsStatic || type.IsInstanceOfType(target))
                : type.IsAbstract || type.IsByRefLike))
        {
            return false;
        }

        var parameters = method.GetParameters();
        if (parameters.Length != arguments.Length)
        {
            // an indexer that is read as a property
            return false;
        }

        for (var i = 0; i < parameters.Length; i++)
        {
            if (!Accepts(parameters[i], arguments[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Accepts(ParameterInfo parameter, object? argument)
    {
        if (argument is null)
        {
            // the default value of a value type
            return true;
        }

        if (ReferenceEquals(argument, Type.Missing))
        {
            return parameter.HasDefaultValue;
        }

        // a value by reference is not widened
        var type = parameter.ParameterType;
        return type.IsByRef
            ? type.GetElementType()!.IsInstanceOfType(argument)
            : type.IsInstanceOfType(argument) || Widens(argument.GetType(), type);
    }

    /// <summary>
    /// Whether reflection passes a value of one primitive type or enum for a parameter of another, which it does when the
    /// number fits without a loss of range. An enum counts as its underlying type.
    /// </summary>
    private static bool Widens(Type from, Type to)
    {
        if (!(from.IsPrimitive || from.IsEnum) || !(to.IsPrimitive || to.IsEnum))
        {
            return false;
        }

        var target = Type.GetTypeCode(to);
        return Type.GetTypeCode(from) switch
        {
            TypeCode.Boolean => target is TypeCode.Boolean,
            TypeCode.Char or TypeCode.UInt16 => target is TypeCode.Char or (>= TypeCode.UInt16 and <= TypeCode.Double),
            TypeCode.Byte => target is TypeCode.Char or (>= TypeCode.Byte and <= TypeCode.Double),
            TypeCode.UInt32 => target is >= TypeCode.UInt32 and <= TypeCode.Double,
            TypeCode.UInt64 => target is >= TypeCode.UInt64 and <= TypeCode.Double,
            TypeCode.SByte => target is TypeCode.SByte or TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64 or TypeCode.Single or TypeCode.Double,
            TypeCode.Int16 => target is TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64 or TypeCode.Single or TypeCode.Double,
            TypeCode.Int32 => target is TypeCode.Int32 or TypeCode.Int64 or TypeCode.Single or TypeCode.Double,
            TypeCode.Int64 => target is TypeCode.Int64 or TypeCode.Single or TypeCode.Double,
            TypeCode.Single => target is TypeCode.Single or TypeCode.Double,
            TypeCode.Double => target is TypeCode.Double,
            // IntPtr and UIntPtr are primitive, and fit only themselves.
            _ => false,
        };
    }
#endif
}
