using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Jint.Extensions;
using Jint.Native;

namespace Jint.Runtime.Interop;

internal sealed class InteropHelper
{
    /// <summary>
    /// What every public entry point that hands a CLR type to the engine promises to preserve:
    /// <see cref="Engine.SetValue{T}(string, T)"/> and <c>SetValue(string, Type)</c> on both
    /// <see cref="Engine"/> and <c>ShadowRealm</c>, <see cref="TypeReference.CreateTypeReference(Engine, Type)"/>,
    /// and <c>ModuleBuilder.ExportType</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is one constant because it is one promise, and it has to cover everything member resolution reads
    /// off the exposed type rather than only the members a script names.
    /// <see cref="DynamicallyAccessedMemberTypes.Interfaces"/> is the entry that is not about a named
    /// member: <c>TypeResolver</c> walks <see cref="Type.GetInterfaces"/> for a property or method the class
    /// implements only through an interface, and <c>TypeDescriptor</c> walks them to decide whether a target
    /// is array-like, dictionary-shaped or enumerable. A trimmer may remove an interface implementation
    /// nothing uses, and Jint would then answer <c>undefined</c> for a member that is there — the failure
    /// mode with no diagnostic anywhere.
    /// </para>
    /// <para>
    /// Two things about that entry are measured rather than assumed, and both are needed before anyone
    /// touches it (<see href="https://github.com/sebastienros/jint/issues/3479">#3479</see>). Removing it
    /// changes <b>no</b> answer a published native binary gives, because ILC keeps the interface
    /// implementations of a type whose MethodTable it emits whenever the interface is used anywhere in the
    /// closed program — so no probe can be written that discriminates it at run time. What removing it does
    /// change is the analysis: the published inventory goes 67 to 75, all in the embedder's build. And it
    /// does not stretch to a member behind an <em>explicit</em> implementation, because it asks for the
    /// interfaces and not for their members, so <c>iface.GetProperties()</c> has nothing to read — an
    /// unrooted host type's explicit member reads <c>undefined</c> with this constant exactly as it stands,
    /// which <c>Jint.AotExample</c> pins as a <c>KnownTrimmedAway</c>. Neither fact is a reason to widen it;
    /// the second is the embedder's to close by rooting their own assembly.
    /// </para>
    /// <para>
    /// <see cref="DynamicallyAccessedMemberTypes.PublicNestedTypes"/> is deliberately <b>not</b> here, and
    /// that is a measured decision rather than an oversight. Member resolution really does call
    /// <see cref="Type.GetNestedType(string, System.Reflection.BindingFlags)"/> — a nested type is a member a
    /// script can name — so the requirement is stated where it is read, on
    /// <c>TypeResolver.TryFindMemberAccessor</c>, and the two diagnostics it raises on the way to
    /// <see cref="TypeReference.ReferenceType"/> are left standing. Carrying it here instead costs the
    /// embedder: the attribute marks each nested type with <c>All</c>, so every public nested <b>enum</b> of
    /// every exposed type produces an <c>IL3050</c> in the host's own build through the inherited
    /// <c>[RequiresDynamicCode]</c> <c>Enum.GetValues(Type)</c> — two of them for a single
    /// <c>SetValue("Env", typeof(Environment))</c>, measured on a published native binary. It buys nothing
    /// there in exchange: ILC keeps the nested types of a type whose metadata it emits either way, which the
    /// same measurement confirmed for six candidates.
    /// </para>
    /// <para>
    /// Widening this constant is a real cost to every AOT consumer, including the ones that never reach the
    /// member, so add to it only for something resolution genuinely reads <em>and</em> a trimmer genuinely
    /// removes.
    /// </para>
    /// </remarks>
    internal const DynamicallyAccessedMemberTypes DefaultDynamicallyAccessedMemberTypes = DynamicallyAccessedMemberTypes.PublicConstructors
                                                                                          | DynamicallyAccessedMemberTypes.PublicProperties
                                                                                          | DynamicallyAccessedMemberTypes.PublicMethods
                                                                                          | DynamicallyAccessedMemberTypes.PublicFields
                                                                                          | DynamicallyAccessedMemberTypes.PublicEvents
                                                                                          | DynamicallyAccessedMemberTypes.Interfaces;

    internal readonly record struct AssignableResult(int Score, Type MatchingGivenType)
    {
        public bool IsAssignable => Score >= 0;
    }

    /// <summary>
    /// resources:
    /// https://docs.microsoft.com/en-us/dotnet/framework/reflection-and-codedom/how-to-examine-and-instantiate-generic-types-with-reflection
    /// https://stackoverflow.com/questions/74616/how-to-detect-if-type-is-another-generic-type/1075059#1075059
    /// https://docs.microsoft.com/en-us/dotnet/api/system.type.isconstructedgenerictype?view=net-6.0
    /// This can be improved upon - specifically as mentioned in the above MS document:
    /// GetGenericParameterConstraints()
    /// and array handling - i.e.
    /// GetElementType()
    /// </summary>
    /// <remarks>
    /// <para>
    /// The two parameters are annotated asymmetrically on purpose, and the asymmetry is what each one
    /// actually reads. <paramref name="givenType"/> is asked for its interfaces, so it declares
    /// <see cref="DynamicallyAccessedMemberTypes.Interfaces"/> and nothing else. <paramref name="genericType"/>
    /// is only ever compared - <c>IsConstructedGenericType</c>, <c>IsGenericType</c>,
    /// <c>GetGenericTypeDefinition</c> - none of which reads a member, so it declares nothing at all. The
    /// pair used to demand every public member of both, which no caller could satisfy: the types arrive as
    /// a parameter's type or a value's <c>GetType()</c>, so the excess propagated outwards as a trim
    /// diagnostic at every call site rather than preserving anything.
    /// </para>
    /// <para>
    /// The base-type walk is a loop rather than the recursion it used to be for the same reason.
    /// <see cref="Type.GetInterfaces"/> already returns the transitive closure, so a base type's interfaces
    /// were re-scanned having already been scanned here, and the recursive call demanded
    /// <c>Interfaces</c> of a <see cref="Type.BaseType"/> that cannot carry it. What is left in the loop -
    /// the constructed-generic-definition test - reads no members, so it needs no annotation. Same answer,
    /// including which type a miss reports (the last one in the chain).
    /// </para>
    /// </remarks>
    internal static AssignableResult IsAssignableToGenericType(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)]
        Type givenType,
        Type genericType)
    {
        if (givenType is null)
        {
            return new AssignableResult(-1, typeof(void));
        }

        if (!genericType.IsConstructedGenericType)
        {
            // as mentioned here:
            // https://docs.microsoft.com/en-us/dotnet/api/system.type.isconstructedgenerictype?view=net-6.0
            // this effectively means this generic type is open (i.e. not closed) - so any type is "possible" - without looking at the code in the method we don't know
            // whether any operations are being applied that "don't work"
            return new AssignableResult(2, givenType);
        }

        var interfaceTypes = givenType.GetInterfaces();
        foreach (var it in interfaceTypes)
        {
            if (it.IsGenericType)
            {
                var givenTypeGenericDef = it.GetGenericTypeDefinition();
                if (givenTypeGenericDef == genericType)
                {
                    return new AssignableResult(0, it);
                }
                else if (genericType.IsGenericType && (givenTypeGenericDef == genericType.GetGenericTypeDefinition()))
                {
                    return new AssignableResult(0, it);
                }
                // TPC: we could also add a loop to recurse and iterate thru the iterfaces of generic type - because of covariance/contravariance
            }
        }

        var current = givenType;
        while (true)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == genericType)
            {
                return new AssignableResult(0, current);
            }

            var baseType = current.BaseType;
            if (baseType is null)
            {
                return new AssignableResult(-1, current);
            }

            current = baseType;
        }
    }

    /// <summary>
    /// Whether a target typed as <see cref="JsValue"/> or as one kind of it can hold <paramref name="value"/>. Such a
    /// target takes the value as it is, so another kind is refused where it is bound: the invocation would report it as
    /// a CLR exception, which script cannot catch.
    /// </summary>
    internal static bool AcceptsJsValue(Type jsValueType, JsValue value)
        => jsValueType == typeof(JsValue) || jsValueType.IsInstanceOfType(value);

    /// <summary>
    /// Converts a value script writes to a member or an element of a host object. One that does not convert is refused
    /// with <see cref="Throw.UnconvertibleWrite"/>, because script could not catch the CLR exception of the conversion.
    /// </summary>
    /// <remarks>
    /// <see cref="ClrTypeConverter.Convert"/> is asked and not <see cref="ClrTypeConverter.TryConvert"/>: it gives
    /// <paramref name="refusal"/>, and it is what lets <see cref="Options.InteropOptions.ExceptionHandler"/> tell the
    /// script the reason. An exception that ends the run is no refusal, and neither is a
    /// <see cref="NotSupportedException"/>: a trimmed or Native AOT publication lacks the conversion, which is for the
    /// host to know.
    /// </remarks>
    internal static bool TryConvertForWrite(Engine engine, Type type, JsValue value, out object? converted, out Exception? refusal)
    {
        refusal = null;

        if (type == typeof(JsValue))
        {
            converted = value;
            return true;
        }

        if (ReflectionExtensions.TryConvertViaTypeCoercion(type, engine.Options.Interop.ValueCoercion, value, out converted))
        {
            return true;
        }

        if (type.IsInstanceOfType(value) && typeof(JsValue).IsAssignableFrom(type))
        {
            // one kind of JsValue takes that kind as it is, as a parameter does
            converted = value;
            return true;
        }

        converted = value.ToObject();
        if (converted is null || converted.GetType() == type)
        {
            return true;
        }

        try
        {
            converted = engine._typeConverter.Convert(converted, type, CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception exception) when (exception is not (JintException or NotSupportedException)
            && !Throw.MustPropagateHostException(exception))
        {
            engine.CheckAmortizedConstraintsAtHostBoundary();
            refusal = exception;
            return false;
        }
    }

    /// <summary>
    /// Determines how well parameter type matches target method's type.
    /// </summary>
    private static int CalculateMethodParameterScore(Engine engine, ParameterInfo parameter, JsValue parameterValue)
        => CalculateParameterTypeScore(engine, parameter.ParameterType, parameter.IsOptional, parameterValue);

    /// <summary>
    /// The same question asked of a bare <see cref="Type"/>, so that a value with no <see cref="ParameterInfo"/>
    /// of its own - an element of a JavaScript array being rated against an array or collection parameter -
    /// is scored by the very rules its parameter would be. Only the parameter's type and its optionality were
    /// ever read, and an element is never optional.
    /// </summary>
    private static int CalculateParameterTypeScore(Engine engine, Type paramType, bool isOptional, JsValue parameterValue)
    {
        // Special case: if parameter expects a JsValue-derived type (e.g., TypeReference),
        // check if the argument is of that exact type before calling ToObject().
        // This is important because ToObject() unwraps TypeReference to System.Type,
        // losing the original wrapper type information needed for overload resolution.
        if (typeof(JsValue).IsAssignableFrom(paramType))
        {
            var jsValueType = parameterValue.GetType();
            if (jsValueType == paramType)
            {
                return 0; // Exact match
            }

            if (paramType.IsAssignableFrom(jsValueType))
            {
                return 1; // Is-a relationship
            }
        }

        var objectValue = parameterValue.ToObject();
        var objectValueType = objectValue?.GetType();

        if (objectValueType == paramType)
        {
            return 0;
        }

        if (objectValue is null)
        {
            if (!isOptional && !TypeIsNullable(paramType))
            {
                // this is bad
                return -1;
            }

            return 0;
        }

        if (paramType == typeof(JsValue))
        {
            // JsValue is convertible to. But it is still not a perfect match
            return 1;
        }

        if (paramType == typeof(object))
        {
            // a catch-all, prefer others over it
            return 5;
        }

        const int ScoreForDifferentTypeButFittingNumberRange = 2;
        if (parameterValue.IsNumber())
        {
            var num = (JsNumber) parameterValue;
            var numValue = num._value;

            if (paramType == typeof(double))
            {
                return 0;
            }

            if (paramType == typeof(float) && numValue is <= float.MaxValue and >= float.MinValue)
            {
                return ScoreForDifferentTypeButFittingNumberRange;
            }

            var isInteger = num.IsInteger() || TypeConverter.IsIntegralNumber(num._value);

            // if value is integral number and within allowed range for the parameter type, we consider this perfect match.
            // Every one of these gates on the range, int and long included: a score says the parameter can hold the
            // value, and saying so when the conversion cannot is worse than merely preferring the wrong candidate.
            // A perfect score also ends the search, so the wider overload beside it is never scored at all and the
            // OverflowException leaves through the host's Evaluate rather than through resolution.
            if (isInteger)
            {
                if (paramType == typeof(int) && FitsInt32(numValue))
                {
                    return 0;
                }

                if (paramType == typeof(long) && FitsInt64(numValue))
                {
                    return ScoreForDifferentTypeButFittingNumberRange;
                }

                if (paramType == typeof(IntPtr) && FitsIntPtr(numValue))
                {
                    return ScoreForDifferentTypeButFittingNumberRange;
                }

                if (paramType == typeof(UIntPtr) && FitsUIntPtr(numValue))
                {
                    return ScoreForDifferentTypeButFittingNumberRange;
                }

                // check if we can narrow without exception throwing versions (CanChangeType). The comparisons read
                // the double itself rather than a (int) cast of it, which for an out-of-range value produces a
                // framework-dependent number - .NET saturates the conversion, .NET Framework does not - and the
                // comparisons would then be reading whatever that happened to be.
                if (paramType == typeof(short) && numValue is <= short.MaxValue and >= short.MinValue)
                {
                    return ScoreForDifferentTypeButFittingNumberRange;
                }

                if (paramType == typeof(ushort) && numValue is <= ushort.MaxValue and >= ushort.MinValue)
                {
                    return ScoreForDifferentTypeButFittingNumberRange;
                }

                if (paramType == typeof(byte) && numValue is <= byte.MaxValue and >= byte.MinValue)
                {
                    return ScoreForDifferentTypeButFittingNumberRange;
                }

                if (paramType == typeof(sbyte) && numValue is <= sbyte.MaxValue and >= sbyte.MinValue)
                {
                    return ScoreForDifferentTypeButFittingNumberRange;
                }
            }
        }

        if (paramType.IsEnum &&
            parameterValue is JsNumber jsNumber
            && jsNumber.IsInteger()
            && paramType.GetEnumUnderlyingType() == typeof(int)
            && Enum.IsDefined(paramType, jsNumber.AsInteger()))
        {
            // we can do conversion from int value to enum
            return 0;
        }

        if (paramType.IsAssignableFrom(objectValueType))
        {
            // is-a-relation
            return 1;
        }

        if (parameterValue.IsSpecArray() && TryGetCollectionElementType(paramType, out var elementType))
        {
            return CalculateArrayParameterScore(engine, elementType, parameterValue);
        }

        // not sure the best point to start generic type tests
        if (paramType.IsGenericParameter)
        {
            var genericTypeAssignmentScore = IsAssignableToGenericType(objectValueType!, paramType);
            if (genericTypeAssignmentScore.Score != -1)
            {
                return genericTypeAssignmentScore.Score;
            }
        }

        if (CanChangeType(objectValue, paramType))
        {
            // forcing conversion isn't ideal, but works, especially for int -> double for example
            return 3;
        }

        if (objectValue is double doubleValue && TryConvertNumberToNativeInt(doubleValue, paramType, out _))
        {
            return 3;
        }

        foreach (var m in objectValueType!.GetOperatorOverloadMethods())
        {
            if (paramType.IsAssignableFrom(m.ReturnType) && m.Name is "op_Implicit" or "op_Explicit")
            {
                // implicit/explicit operator conversion is OK, but not ideal
                return 3;
            }
        }

        if (ReflectionExtensions.TryConvertViaTypeCoercion(paramType, engine.Options.Interop.ValueCoercion, parameterValue, out _))
        {
            // gray JS zone where we start to do odd things
            return 10;
        }

        // Nothing above recognizes the pair, and that is not the same as the conversion being impossible.
        // The installed converter still reaches a JS function -> delegate, a JS object -> POCO or target
        // dictionary, a string -> enum, a JS array -> T[]/List<T>, and a cast operator declared on the
        // *target* type - none of which any rule above can see, which is what "rarely succeeds" was for.
        // Only the converter can tell the two apart, and it has to, because FindBestMatch discards a
        // negative score and accepts every other: a hopeless candidate scored 100 is the best match
        // whenever it is the only one. Ask the very converter MethodDescriptor.TryCall would use, so the
        // score cannot claim a conversion the call then fails to perform.
        //
        // A parameter type still carrying open type parameters (T, Func<T, bool>) is the one case that
        // cannot be asked: the type the argument will actually be converted to does not exist yet -
        // MethodInfoFunction.ResolveMethod closes the method first - and handing an open type to the
        // converter is an ArgumentException, not an answer. Those keep the undecided score.
        if (paramType.ContainsGenericParameters
            || engine._typeConverter.TryConvert(objectValue, paramType, CultureInfo.InvariantCulture, out _))
        {
            // will rarely succeed
            return 100;
        }

        // this is bad
        return -1;
    }

    /// <summary>What an array or collection parameter is worth before its elements are read.</summary>
    private const int ArrayParameterBaseScore = 2;

    /// <summary>How many of a JavaScript array's elements are rated against the parameter's element type.</summary>
    private const int MaxScoredArrayElements = 8;

    /// <summary>
    /// Rates a JavaScript array against an array or generic-collection parameter by the elements it actually
    /// holds, so that overloads differing only in element type are told apart rather than tied.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The score is the base plus the <em>worst</em> element, never their sum, so an array parameter's
    /// contribution stays the same magnitude as a scalar's and a long array cannot outweigh the parameters
    /// beside it. Exact elements therefore still answer 2, which is what every array parameter answered
    /// before. It also never answers 0: a perfect score ends <see cref="FindBestMatch{TState}"/> outright
    /// with a one-element candidate set, and an array argument has never been a perfect match.
    /// </para>
    /// <para>
    /// Only the first <see cref="MaxScoredArrayElements"/> elements are read, and the cap is safe in both
    /// directions. A tail that would have scored worse only reorders the candidates - the conversion still
    /// validates every element, and since the composite branches of <c>DefaultTypeConverter.TryConvert</c>
    /// now decline instead of throwing, a wrong order costs a decline and a move to the next candidate rather
    /// than a failed call. A tail that would have scored better cannot promote a candidate past a rival the
    /// prefix already ruled out, because a <c>-1</c> is returned on the first element that cannot bind at all.
    /// </para>
    /// <para>
    /// That <c>-1</c> is the converter's own answer, reached through the same ladder
    /// <c>MethodDescriptor.TryCall</c> will use to perform the conversion - the
    /// <see href="https://github.com/sebastienros/jint/issues/3407">#3407</see> invariant applied one level
    /// down, so the score cannot claim an element conversion the call then fails to perform. The recursion
    /// terminates because each level strips one array rank off the <em>parameter</em> type, which is finite.
    /// </para>
    /// </remarks>
    private static int CalculateArrayParameterScore(Engine engine, Type elementType, JsValue parameterValue)
    {
        // CARVE-OUT: an element type any JsValue is already assignable to - object, JsValue itself, or a base
        // of it - answers for every element there could be, so reading them buys nothing and costs the
        // candidate its place. params object[] and params JsValue[] are what a host writes for "anything",
        // and rating their elements (5 for the catch-all object, 1 for an is-a JsValue) would hand the call
        // to whatever scalar overload sits beside them.
        if (elementType.IsAssignableFrom(typeof(JsValue)))
        {
            return ArrayParameterBaseScore;
        }

        // A Proxy reports itself as a spec array; reading its elements here would run its traps - user
        // JavaScript - during overload scoring, so it keeps the base score the way it always had.
        if (parameterValue is not Jint.Native.Array.ArrayInstance array)
        {
            return ArrayParameterBaseScore;
        }

        var length = array.GetLength();
        if (length == 0)
        {
            // nothing to read: the candidates are genuinely indistinguishable and the base score is all there is
            return ArrayParameterBaseScore;
        }

        var scoredElements = length < MaxScoredArrayElements ? length : (uint) MaxScoredArrayElements;
        var worstElementScore = 0;
        for (uint i = 0; i < scoredElements; i++)
        {
            var element = array.GetElement(i);
            var elementScore = CalculateParameterTypeScore(engine, elementType, isOptional: false, element);
            if (elementScore < 0)
            {
                // an element this parameter cannot hold makes the whole array unbindable to it
                return -1;
            }

            if (elementScore > worstElementScore)
            {
                worstElementScore = elementScore;
            }
        }

        return ArrayParameterBaseScore + worstElementScore;
    }

    /// <summary>
    /// Method's match score tells how far away it's from ideal candidate. 0 = ideal, bigger the the number,
    /// the farther away the candidate is from ideal match. Negative signals impossible match.
    /// </summary>
    private static int CalculateMethodScore(Engine engine, MethodDescriptor method, JsCallArguments arguments)
    {
        if (method.Parameters.Length == 0 && arguments.Length == 0)
        {
            // perfect
            return 0;
        }

        var score = 0;
        for (var i = 0; i < arguments.Length; i++)
        {
            var jsValue = arguments[i];

            if (jsValue is null)
            {
                // an optional parameter that was left out, see TypeReference.Construct
                continue;
            }

            if (!method.AcceptsJsValue(i, jsValue))
            {
                // nothing converts for such a parameter, null included, so the rules below do not apply
                return -1;
            }

            var parameterScore = CalculateMethodParameterScore(engine, method.Parameters[i], jsValue);
            if (parameterScore < 0)
            {
                return parameterScore;
            }

            score += parameterScore;
        }

        return score;
    }

    private static bool CanChangeType(object value, Type targetType)
    {
        if (value is null && !targetType.IsValueType)
        {
            return true;
        }

        if (value is not IConvertible || ChangeTypeMustFail(value, targetType, CultureInfo.InvariantCulture))
        {
            return false;
        }

        try
        {
            Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception e) when (!Throw.MustPropagateHostException(e))
        {
            // nope
            return false;
        }
    }

    /// <summary>
    /// Whether <see cref="Convert.ChangeType(object, Type, IFormatProvider)"/> is certain to throw for this value and
    /// target type, so that a probe can decline without throwing and catching.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Overload scoring probes every candidate it has no structural rule for, on every call, and a first-chance
    /// exception per probe made such calls several times slower - and unusable under a debugger
    /// (<see href="https://github.com/sebastienros/jint/issues/4337">#4337</see>). This answers
    /// <see langword="true"/> only where the outcome is already fixed and leaves the rest to the call.
    /// </para>
    /// <para>
    /// A value that is not <see cref="IConvertible"/> converts to nothing but its own type. A BCL convertible - a
    /// primitive, <see cref="string"/>, <see cref="decimal"/>, <see cref="DateTime"/>, <see cref="DBNull"/> or an
    /// enum - is converted by <c>ChangeType</c> itself to the <see cref="TypeCode"/> types, <see cref="object"/>
    /// and <see cref="Enum"/>, and handed to its own <c>ToType</c> for anything else, which is
    /// <c>Convert.DefaultToType</c> and refuses every such type. Between two <see cref="TypeCode"/> types the
    /// refusals are the fixed cells of the <see cref="IConvertible"/> matrix, and a string is the target's own
    /// <c>Parse</c>, asked here through the matching <c>TryParse</c>.
    /// </para>
    /// <para>
    /// A host type implementing <see cref="IConvertible"/> answers <c>ToType</c> itself, so it is never refused.
    /// <c>InteropOverloadProbeExceptionTests</c> holds every refusal to the call itself, on each target framework.
    /// </para>
    /// </remarks>
    internal static bool ChangeTypeMustFail(object value, Type targetType, IFormatProvider? provider)
    {
        var valueType = value.GetType();
        if (valueType == targetType)
        {
            return false;
        }

        if (value is not IConvertible)
        {
            return true;
        }

        var valueCode = Type.GetTypeCode(valueType);
        if (valueCode == TypeCode.Object)
        {
            return false;
        }

        // an enum reports its underlying type's code, but ChangeType converts to the TypeCode types themselves only
        var targetCode = targetType.IsEnum ? TypeCode.Object : Type.GetTypeCode(targetType);
        if (targetCode is TypeCode.Object or TypeCode.DBNull or TypeCode.Empty)
        {
            return targetType != typeof(object) && targetType != typeof(Enum);
        }

        if (valueCode == TypeCode.String)
        {
            return !CanParse((string) value, targetCode, provider);
        }

        return IsFixedRefusal(valueCode, targetCode);
    }

    /// <summary>
    /// The fixed refusals of the <see cref="IConvertible"/> matrix: <see cref="DateTime"/> converts only to and from
    /// <see cref="string"/>, and <see cref="char"/> refuses <see cref="bool"/>, the floating-point types and
    /// <see cref="decimal"/> in both directions.
    /// </summary>
    private static bool IsFixedRefusal(TypeCode from, TypeCode to)
    {
        if (from == to)
        {
            return false;
        }

        if (from == TypeCode.DateTime || to == TypeCode.DateTime)
        {
            return from != TypeCode.String && to != TypeCode.String;
        }

        if (from == TypeCode.Char)
        {
            return to is TypeCode.Boolean or TypeCode.Single or TypeCode.Double or TypeCode.Decimal;
        }

        if (to == TypeCode.Char)
        {
            return from is TypeCode.Boolean or TypeCode.Single or TypeCode.Double or TypeCode.Decimal;
        }

        return false;
    }

    /// <summary>
    /// Whether <c>Convert.ChangeType</c> parses <paramref name="value"/> as the target: the styles are the ones
    /// <c>Convert.ToInt32(string, IFormatProvider)</c> and its siblings pass to <c>Parse</c>.
    /// </summary>
    private static bool CanParse(string value, TypeCode targetCode, IFormatProvider? provider) => targetCode switch
    {
        TypeCode.Boolean => bool.TryParse(value, out _),
        TypeCode.Char => value.Length == 1,
        TypeCode.SByte => sbyte.TryParse(value, NumberStyles.Integer, provider, out _),
        TypeCode.Byte => byte.TryParse(value, NumberStyles.Integer, provider, out _),
        TypeCode.Int16 => short.TryParse(value, NumberStyles.Integer, provider, out _),
        TypeCode.UInt16 => ushort.TryParse(value, NumberStyles.Integer, provider, out _),
        TypeCode.Int32 => int.TryParse(value, NumberStyles.Integer, provider, out _),
        TypeCode.UInt32 => uint.TryParse(value, NumberStyles.Integer, provider, out _),
        TypeCode.Int64 => long.TryParse(value, NumberStyles.Integer, provider, out _),
        TypeCode.UInt64 => ulong.TryParse(value, NumberStyles.Integer, provider, out _),
        TypeCode.Single => float.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands, provider, out _),
        TypeCode.Double => double.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands, provider, out _),
        TypeCode.Decimal => decimal.TryParse(value, NumberStyles.Number, provider, out _),
        TypeCode.DateTime => DateTime.TryParse(value, provider, DateTimeStyles.None, out _),
        _ => true,
    };

    internal static readonly HashSet<Type> GenericCollectionTypeDefinitions =
    [
        typeof(List<>),
        typeof(IList<>),
        typeof(ICollection<>),
        typeof(IEnumerable<>),
        typeof(IReadOnlyList<>),
        typeof(IReadOnlyCollection<>),
        typeof(System.Collections.ObjectModel.Collection<>),
    ];

    internal static bool IsGenericCollectionType(Type type)
    {
        return type.IsGenericType
               && type.GetGenericArguments().Length == 1
               && GenericCollectionTypeDefinitions.Contains(type.GetGenericTypeDefinition());
    }

    /// <summary>
    /// The element type an array or single-argument generic collection parameter holds, which is what
    /// <see cref="CalculateArrayParameterScore"/> rates a JavaScript array's elements against.
    /// </summary>
    private static bool TryGetCollectionElementType(Type type, [NotNullWhen(true)] out Type? elementType)
    {
        if (type.IsArray)
        {
            elementType = type.GetElementType();
            return elementType is not null;
        }

        if (IsGenericCollectionType(type))
        {
            elementType = type.GetGenericArguments()[0];
            return true;
        }

        elementType = null;
        return false;
    }

    internal static bool TypeIsNullable(Type type)
    {
        return !type.IsValueType || Nullable.GetUnderlyingType(type) != null;
    }

    // (double) long.MaxValue rounds up to 2^63 which overflows long, the bound must be exclusive
    private const double LongMaxValueExclusiveUpperBound = 9223372036854775808d;

    // (double) ulong.MaxValue rounds up to 2^64 which overflows ulong, the bound must be exclusive
    private const double ULongMaxValueExclusiveUpperBound = 18446744073709551616d;

    /// <summary>
    /// Whether an <see cref="int"/> can hold this value. Asked by overload scoring and by the conversion it
    /// scores for, so the two cannot disagree about what fits.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool FitsInt32(double value) => value is >= int.MinValue and <= int.MaxValue;

    /// <summary>
    /// Whether a <see cref="long"/> can hold this value, asked by the same two callers as
    /// <see cref="FitsInt32"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool FitsInt64(double value) => value is >= long.MinValue and < LongMaxValueExclusiveUpperBound;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool FitsUInt32(double value) => value is >= uint.MinValue and <= uint.MaxValue;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool FitsUInt64(double value) => value is >= ulong.MinValue and < ULongMaxValueExclusiveUpperBound;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool FitsIntPtr(double value) => IntPtr.Size == 8 ? FitsInt64(value) : FitsInt32(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool FitsUIntPtr(double value) => UIntPtr.Size == 8 ? FitsUInt64(value) : FitsUInt32(value);

    /// <summary>
    /// Converts a JavaScript number (<see cref="double"/>) to <see cref="IntPtr"/> or <see cref="UIntPtr"/>
    /// using the same banker's rounding and range check that <see cref="Convert.ChangeType(object, Type, IFormatProvider)"/>
    /// applies to <see cref="long"/> and <see cref="ulong"/>, bounded to the platform's pointer width.
    /// </summary>
    internal static bool TryConvertNumberToNativeInt(double value, Type targetType, [NotNullWhen(true)] out object? converted)
    {
        if (targetType == typeof(IntPtr))
        {
            var rounded = Math.Round(value, MidpointRounding.ToEven);
            if (IntPtr.Size == 8)
            {
                if (FitsInt64(rounded))
                {
                    converted = new IntPtr((long) rounded);
                    return true;
                }
            }
            else if (FitsInt32(rounded))
            {
                converted = new IntPtr((int) rounded);
                return true;
            }
        }
        else if (targetType == typeof(UIntPtr))
        {
            var rounded = Math.Round(value, MidpointRounding.ToEven);
            if (UIntPtr.Size == 8)
            {
                if (FitsUInt64(rounded))
                {
                    converted = new UIntPtr((ulong) rounded);
                    return true;
                }
            }
            else if (FitsUInt32(rounded))
            {
                converted = new UIntPtr((uint) rounded);
                return true;
            }
        }

        converted = null;
        return false;
    }

    /// <summary>
    /// Fast conversion for the dominant numeric argument shapes, avoiding the generic
    /// converter and Convert.ChangeType. Only converts when the result is bit-exact with
    /// the general conversion path; otherwise declines and the caller falls back.
    /// </summary>
    internal static bool TryConvertNumberFast(double value, Type parameterType, out object? converted)
    {
        if (parameterType == typeof(double))
        {
            converted = value;
            return true;
        }

        if (TypeConverter.IsIntegralNumber(value))
        {
            if (parameterType == typeof(int))
            {
                if (FitsInt32(value))
                {
                    converted = (int) value;
                    return true;
                }
            }
            else if (parameterType == typeof(long))
            {
                if (FitsInt64(value))
                {
                    converted = (long) value;
                    return true;
                }
            }
        }

        converted = null;
        return false;
    }


    internal readonly record struct MethodMatch(MethodDescriptor Method, JsCallArguments Arguments, int Score = 0) : IComparable<MethodMatch>
    {
        public int CompareTo(MethodMatch other) => Score.CompareTo(other.Score);
    }

    /// <summary>
    /// Match candidates in preference order: either a single perfect match or a score-sorted
    /// candidate list. A struct with a struct enumerator so the common single-match case does
    /// not allocate; only the ambiguous multi-candidate case carries a list.
    /// </summary>
    internal readonly struct MethodMatches
    {
        private readonly MethodMatch _single;
        private readonly List<MethodMatch>? _list;
        private readonly bool _hasSingle;

        private MethodMatches(in MethodMatch single, List<MethodMatch>? list, bool hasSingle)
        {
            _single = single;
            _list = list;
            _hasSingle = hasSingle;
        }

        public static MethodMatches Empty => default;

        public static MethodMatches Single(in MethodMatch match) => new(in match, list: null, hasSingle: true);

        public static MethodMatches Sorted(List<MethodMatch> list) => new(default, list, hasSingle: false);

        public Enumerator GetEnumerator() => new(in this);

        internal struct Enumerator
        {
            private readonly MethodMatches _matches;
            private int _index;

            internal Enumerator(in MethodMatches matches)
            {
                _matches = matches;
                _index = -1;
            }

            public readonly MethodMatch Current => _matches._list is not null ? _matches._list[_index] : _matches._single;

            public bool MoveNext()
            {
                var count = _matches._list?.Count ?? (_matches._hasSingle ? 1 : 0);
                return ++_index < count;
            }
        }
    }

    internal static MethodMatches FindBestMatch<TState>(
        Engine engine,
        MethodDescriptor[] methods,
        Func<MethodDescriptor, TState, JsValue[]> argumentProvider,
        TState state)
    {
        // The first surviving candidate is held here rather than in a list, because there is nothing to sort
        // until a second one survives — and one survivor is the usual outcome, not an edge case. It matters
        // most on the operator lane, where scoring runs on every evaluation (JintBinaryExpression's candidate
        // set is cached; which of them applies is not, since the argument values decide it).
        MethodMatch survivor = default;
        var haveSurvivor = false;
        List<MethodMatch>? matchingByParameterCount = null;

        foreach (var method in methods)
        {
            var parameterInfos = method.Parameters;
            var arguments = argumentProvider(method, state);
            if (arguments.Length <= parameterInfos.Length
                && arguments.Length >= parameterInfos.Length - method.ParameterDefaultValuesCount)
            {
                var score = CalculateMethodScore(engine, method, arguments);
                if (score == 0)
                {
                    // perfect match, earlier non-perfect candidates are discarded
                    return MethodMatches.Single(new MethodMatch(method, arguments));
                }

                if (score < 0)
                {
                    // discard
                    continue;
                }

                var match = new MethodMatch(method, arguments, score);
                if (!haveSurvivor)
                {
                    survivor = match;
                    haveSurvivor = true;
                    continue;
                }

                matchingByParameterCount ??= [survivor];
                matchingByParameterCount.Add(match);
            }
        }

        if (!haveSurvivor)
        {
            return MethodMatches.Empty;
        }

        if (matchingByParameterCount is null)
        {
            return MethodMatches.Single(in survivor);
        }

        matchingByParameterCount.Sort();
        return MethodMatches.Sorted(matchingByParameterCount);
    }
}
