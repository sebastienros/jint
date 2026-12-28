using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Browser.Dom;

/// <summary>
/// The WebIDL conversion table, as the generated members call it: one method per direction per IDL type.
/// </summary>
internal static class DomConvert
{
    private static readonly JsString _empty = JsString.Create("");

    /// <summary>A non-nullable <c>DOMString</c> return: <see langword="null"/> becomes <c>""</c>.</summary>
    internal static JsValue Text(string? value) => value is null ? _empty : JsString.Create(value);

    /// <summary>A <c>DOMString?</c> return: <see langword="null"/> becomes <c>null</c>.</summary>
    internal static JsValue NullableText(string? value) => value is null ? JsValue.Null : JsString.Create(value);

    /// <summary>A <c>long</c>, <c>unsigned long</c> or <c>double</c> return.</summary>
    internal static JsValue Number(int value) => JsNumber.Create(value);

    /// <inheritdoc cref="Number(int)" />
    internal static JsValue Number(uint value) => JsNumber.Create(value);

    /// <inheritdoc cref="Number(int)" />
    internal static JsValue Number(long value) => JsNumber.Create(value);

    /// <inheritdoc cref="Number(int)" />
    internal static JsValue Number(double value) => JsNumber.Create(value);

    /// <inheritdoc cref="Number(int)" />
    internal static JsValue Number(float value) => JsNumber.Create(value);

    /// <summary>A <c>boolean</c> return.</summary>
    internal static JsValue Bool(bool value) => value ? JsBoolean.True : JsBoolean.False;

    /// <summary>
    /// Converts a native DateTime return to DOMTimeStamp milliseconds since the epoch.
    /// </summary>
    internal static JsValue Timestamp(DateTime value)
        => JsNumber.Create(new DateTimeOffset(value.ToUniversalTime(), TimeSpan.Zero).ToUnixTimeMilliseconds());

    /// <inheritdoc cref="Timestamp(DateTime)" />
    internal static JsValue Timestamp(DateTime? value)
        => value is null ? JsValue.Null : Timestamp(value.Value);

    /// <summary>A nullable numeric return.</summary>
    internal static JsValue Number(int? value) => value is null ? JsValue.Null : JsNumber.Create(value.Value);

    /// <summary>
    /// A <c>WindowProxy</c> return — <c>document.defaultView</c>, <c>iframe.contentWindow</c>. The binding has
    /// no wrapper for a window and must not invent one: the global object of an engine already <em>is</em> the
    /// window, and a second object claiming to be one would be a second window. So the answer comes from the
    /// host, which is the only thing that knows which browsing context this engine stands for.
    /// </summary>
    /// <remarks>
    /// <c>null</c> is the answer for a window that is not this engine's, and it is what a browser answers for
    /// a frame with no browsing context yet. It is <c>null</c> rather than <c>undefined</c> because that is
    /// what Web IDL's <c>WindowProxy?</c> is, and a page tests it (<c>if (iframe.contentWindow)</c>).
    /// </remarks>

    /// <summary>
    /// Converts a WebIDL any return using Jint's ordinary CLR conversion.
    /// </summary>
    internal static JsValue Any(DomRealm realm, object? value)
        => value is null ? JsValue.Null : JsValue.FromObject(realm.Engine, value);

    /// <summary>
    /// Wraps a native node sequence as the snapshot required by WebIDL sequence&lt;Node&gt;.
    /// </summary>
    internal static JsValue NodeSequence(DomRealm realm, System.Collections.Generic.IEnumerable<Jint.HtmlParser.Node>? nodes)
    {
        if (nodes is null)
        {
            return JsValue.Null;
        }

        var values = new List<JsValue>();
        foreach (var node in nodes)
        {
            values.Add(realm.WrapNode(node));
        }

        return realm.OwningRealm.Intrinsics.Array.Construct([.. values]);
    }

    /// <summary>
    /// Opens a <c>sequence&lt;T&gt;</c> argument or member as WebIDL converts one
    /// (https://webidl.spec.whatwg.org/#es-sequence): step 1 refuses a value that is not an Object, so a string
    /// primitive is never iterated by code point; step 2 reads <c>@@iterator</c> once with
    /// <a href="https://tc39.es/ecma262/#sec-getmethod">GetMethod</a>, which throws for a value that is neither
    /// callable nor nullish; step 3 refuses an object without one; and step 4 creates the sequence from the method that
    /// read found (https://webidl.spec.whatwg.org/#create-sequence-from-iterable), without reading it again.
    /// </summary>
    /// <remarks>
    /// Both refusals are <c>TypeError</c>s with Chromium's text. <paramref name="operation"/> is its prefix (<c>Failed
    /// to construct 'TouchEvent'</c>); a dictionary member also names <paramref name="member"/> and
    /// <paramref name="dictionary"/>. The caller converts each element as it steps with
    /// <see cref="Native.Iterator.IteratorInstance.TryIteratorStepValue"/>, and closes with
    /// <see cref="Native.Iterator.IteratorInstance.CloseIfNotDone(CompletionType)"/> in a <c>catch</c> around the loop, so that only an
    /// element that fails to convert closes the iterator (sebastienros/jint#4431; the rule is in
    /// <c>Jint/WebApi/AGENTS.md</c>, "When a sequence conversion closes its iterator").
    /// </remarks>
    internal static Native.Iterator.IteratorInstance SequenceIterator(
        Realm realm,
        JsValue value,
        string operation,
        string? member = null,
        string? dictionary = null)
    {
        if (value is not ObjectInstance instance)
        {
            NotASequence(realm, operation, member, dictionary, "The provided value cannot be converted to a sequence.");
            return null!;
        }

        if (instance.GetMethod(Native.Symbol.GlobalSymbolRegistry.Iterator) is not { } method)
        {
            NotASequence(realm, operation, member, dictionary, "The object must have a callable @@iterator property.");
            return null!;
        }

        return value.GetIterator(realm, method: method);
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void NotASequence(Realm realm, string operation, string? member, string? dictionary, string reason)
    {
        var where = member is null ? "" : "Failed to read the '" + member + "' property from '" + dictionary + "': ";
        Throw.TypeError(realm, operation + ": " + where + reason);
    }

    /// <summary>
    /// https://webidl.spec.whatwg.org/#es-enumeration — a value the enumeration does not carry is a
    /// <c>TypeError</c>. Generic so that the generated <c>DomEnums</c> switch can end in an expression.
    /// </summary>
    internal static T BadEnumValue<T>(JsValue value, string member)
        => BadEnumValue<T>(value, TypeConverter.ToString(value), member);

    internal static T BadEnumValue<T>(JsValue value, string text, string member)
    {
        var message = "Failed to execute '" + member + "': the provided value '" + text + "' is not a valid enum value.";

        if (value is ObjectInstance instance)
        {
            Throw.TypeError(instance.Engine.Realm, message);
        }

        Throw.TypeErrorNoEngine(message);
        return default!;
    }

    /// <summary>The raw argument at <paramref name="index"/>, or <c>undefined</c> when absent.</summary>
    internal static JsValue At(JsValue[] arguments, int index)
        => index < arguments.Length ? arguments[index] : JsValue.Undefined;

    /// <summary>A required <c>DOMString</c> parameter.</summary>
    internal static string RequiredText(JsValue[] arguments, int index, string member)
    {
        Require(arguments, index, member);
        return TypeConverter.ToString(arguments[index]);
    }

    /// <summary>An optional <c>DOMString</c> parameter with an IDL default.</summary>
    internal static string? OptionalText(JsValue[] arguments, int index, string? fallback)
        => index < arguments.Length && !arguments[index].IsUndefined()
            ? TypeConverter.ToString(arguments[index])
            : fallback;

    /// <summary>
    /// A <c>DOMString</c> parameter carrying
    /// <a href="https://webidl.spec.whatwg.org/#LegacyNullToEmptyString">[LegacyNullToEmptyString]</a>:
    /// JavaScript <c>null</c> becomes the empty string, and everything else converts as usual.
    /// </summary>
    /// <remarks>
    /// <c>undefined</c> deliberately still converts to the string <c>"undefined"</c> — the extended attribute
    /// names <c>null</c> alone, and <c>dom/nodes/CharacterData-data.html</c> asserts both halves.
    /// </remarks>
    internal static string NullToEmptyText(JsValue[] arguments, int index, string member)
    {
        Require(arguments, index, member);
        var value = arguments[index];
        return value.IsNull() ? string.Empty : TypeConverter.ToString(value);
    }

    /// <summary>A <c>DOMString?</c> parameter: <c>null</c> and <c>undefined</c> stay null.</summary>
    internal static string? NullableText(JsValue[] arguments, int index)
        => index < arguments.Length && !arguments[index].IsNullOrUndefined()
            ? TypeConverter.ToString(arguments[index])
            : null;

    /// <summary>A required <c>long</c> parameter — WebIDL's <c>ToInt32</c>.</summary>
    internal static int RequiredInt32(JsValue[] arguments, int index, string member)
    {
        Require(arguments, index, member);
        return TypeConverter.ToInt32(arguments[index]);
    }

    /// <summary>An optional <c>long</c> parameter.</summary>
    internal static int OptionalInt32(JsValue[] arguments, int index, int fallback)
        => index < arguments.Length && !arguments[index].IsUndefined()
            ? TypeConverter.ToInt32(arguments[index])
            : fallback;

    /// <summary>A required <c>unsigned long</c> parameter — WebIDL's <c>ToUint32</c>.</summary>
    internal static uint RequiredUInt32(JsValue[] arguments, int index, string member)
    {
        Require(arguments, index, member);
        return TypeConverter.ToUint32(arguments[index]);
    }

    /// <summary>An optional <c>unsigned long</c> parameter.</summary>
    internal static uint OptionalUInt32(JsValue[] arguments, int index, uint fallback)
        => index < arguments.Length && !arguments[index].IsUndefined()
            ? TypeConverter.ToUint32(arguments[index])
            : fallback;

    /// <summary>A required <c>double</c> parameter.</summary>
    internal static double RequiredDouble(JsValue[] arguments, int index, string member)
    {
        Require(arguments, index, member);
        return TypeConverter.ToNumber(arguments[index]);
    }

    /// <summary>An optional <c>double</c> parameter.</summary>
    internal static double OptionalDouble(JsValue[] arguments, int index, double fallback)
        => index < arguments.Length && !arguments[index].IsUndefined()
            ? TypeConverter.ToNumber(arguments[index])
            : fallback;

    /// <summary>A <c>boolean</c> parameter — never required in practice, always defaulted in IDL.</summary>
    internal static bool OptionalBool(JsValue[] arguments, int index, bool fallback)
        => index < arguments.Length && !arguments[index].IsUndefined()
            ? TypeConverter.ToBoolean(arguments[index])
            : fallback;

    /// <summary>A <c>long?</c> parameter: <c>null</c> and <c>undefined</c> stay null.</summary>
    internal static int? NullableInt32(JsValue[] arguments, int index)
        => index < arguments.Length && !arguments[index].IsNullOrUndefined()
            ? TypeConverter.ToInt32(arguments[index])
            : null;

    /// <summary>
    /// A <c>DOMTimeStamp?</c> parameter — milliseconds since the epoch, or null. <c>input.valueAsDate</c> is
    /// the one that has it, and its IDL type is <c>object?</c> holding a <c>Date</c>; both a number and a
    /// <c>Date</c> arrive as a number here, since <c>ToNumber</c> on a <c>Date</c> is its time value.
    /// </summary>
    internal static DateTime? NullableTimestamp(JsValue[] arguments, int index)
    {
        if (index >= arguments.Length || arguments[index].IsNullOrUndefined())
        {
            return null;
        }

        var milliseconds = TypeConverter.ToNumber(arguments[index]);
        return double.IsNaN(milliseconds) || double.IsInfinity(milliseconds)
            ? null
            : DateTimeOffset.FromUnixTimeMilliseconds((long) milliseconds).UtcDateTime;
    }

    /// <summary>A variadic <c>DOMString...</c> parameter.</summary>
    internal static string[] TextRest(JsValue[] arguments, int from)
    {
        if (arguments.Length <= from)
        {
            return [];
        }

        var values = new string[arguments.Length - from];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = TypeConverter.ToString(arguments[from + i]);
        }

        return values;
    }

    /// <summary>
    /// https://dom.spec.whatwg.org/#converting-nodes-into-a-node — the <c>(Node or DOMString)...</c> of
    /// <c>append</c>, <c>prepend</c>, <c>before</c>, <c>after</c> and <c>replaceWith</c>: an argument that is
    /// not a node is stringified and becomes a <c>Text</c> node in <paramref name="owner"/>'s node document.
    /// </summary>
    internal static Jint.HtmlParser.DomNodeIdentity[] NodeOrTextRest(DomRealm realm, Jint.HtmlParser.Node owner, JsValue[] arguments, int from, string member)
    {
        if (arguments.Length <= from)
        {
            return [];
        }

        var document = owner as Jint.HtmlParser.Document ?? owner.OwnerDocument;
        var values = new Jint.HtmlParser.DomNodeIdentity[arguments.Length - from];

        for (var i = 0; i < values.Length; i++)
        {
            var value = arguments[from + i];

            if (value is IDomWrapper wrapper && wrapper.DomTarget is Jint.HtmlParser.Node node)
            {
                values[i] = new(node);
                continue;
            }

            if (value is DomNodeObject { Attribute: { } attribute })
            {
                values[i] = new(attribute);
                continue;
            }

            if (document is null)
            {
                // A node with no node document cannot make a text node, and inventing a document to make one
                // in would put the result in a tree nothing else can reach. Only a detached DocumentType gets
                // here, which is why this is a TypeError rather than a silent drop.
                values[i] = DomBindings.IdentityArgument(arguments, from + i, member);
                continue;
            }

            var text = document.CreateTextNode(TypeConverter.ToString(value));
            realm.CreationRealmOf(text);
            values[i] = new(text);
        }

        // A string conversion may run script that changes a node argument's descendants. Record
        // after every conversion and before the native variadic operation can adopt those nodes.
        foreach (var identity in values)
        {
            if (identity.Node is { } node && !ReferenceEquals(node.OwnerDocument, document))
            {
                realm.RecordSubtree(node);
            }
        }

        return values;
    }

    /// <summary>
    /// A variadic interface-typed parameter whose element type is <em>not</em> a node, and so has no string
    /// half to convert.
    /// </summary>
    internal static T[] ObjectRest<T>(JsValue[] arguments, int from, string member) where T : class
    {
        if (arguments.Length <= from)
        {
            return [];
        }

        var values = new T[arguments.Length - from];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = DomBindings.Argument<T>(arguments, from + i, member);
        }

        return values;
    }

    /// <summary>
    /// Reads a WebIDL dictionary member from the declared argument offset.
    /// </summary>
    internal static JsValue DictionaryMember(JsValue[] arguments, int offset, string name)
    {
        var dictionary = At(arguments, offset);
        return dictionary is ObjectInstance instance ? instance.Get(name) : JsValue.Undefined;
    }

    /// <summary>Checks a required argument exists without running its conversion.</summary>
    internal static void Require(JsValue[] arguments, int index, string member)
    {
        if (index < arguments.Length)
        {
            return;
        }

        var message = "Failed to execute '" + member + "': " + (index + 1) + " argument required, but only " + arguments.Length + " present.";

        for (var i = 0; i < arguments.Length; i++)
        {
            if (arguments[i] is ObjectInstance instance)
            {
                Throw.TypeError(instance.Engine.Realm, message);
            }
        }

        Throw.TypeErrorNoEngine(message);
    }
}
