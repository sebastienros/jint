namespace Jint.Browser.BindingGenerator;

/// <summary>How an interface's instances are wrapped. Mirrors <c>Jint.Browser.Dom.DomWrapperKind</c>.</summary>
internal enum WrapperKind
{
    Object,
    Node,
    IndexedNode,
    Collection,
    NamedMap,
    HtmlCollection,
    HtmlAllCollection,
}

/// <summary>What a generated member is, in WebIDL's vocabulary.</summary>
internal enum MemberKind
{
    Operation,
    Attribute,
}

/// <summary>One JavaScript-visible member of one interface.</summary>
internal sealed class MemberModel
{
    internal required string DomName { get; init; }

    internal required MemberKind Kind { get; init; }

    /// <summary>The C# expression body of the getter / the operation, given <c>thisObj</c> and <c>args</c>.</summary>
    internal required string Body { get; init; }

    /// <summary>The C# statements of the setter, or <see langword="null"/> for a read-only attribute.</summary>
    internal string? SetterBody { get; init; }

    /// <summary>An operation's declared parameter count — its <c>length</c>.</summary>
    internal int Length { get; init; }
}

/// <summary>A WebIDL constant — <c>Node.ELEMENT_NODE</c>.</summary>
internal sealed record ConstantModel(string Name, long Value, string Origin);

/// <summary>One interface the generator emits.</summary>
internal sealed class InterfaceModel
{
    internal required string DomName { get; init; }

    /// <summary>The contract's source type name, retained for review and generated documentation.</summary>
    internal required string ClrTypeName { get; init; }

    /// <summary>The C# receiver type written to the generated registry.</summary>
    internal required string ReceiverType { get; init; }

    /// <summary>Whether CLR assignability selects this interface for an untyped native object.</summary>
    internal bool TypeMapCandidate { get; init; } = true;

    internal InterfaceModel? Parent { get; set; }

    internal bool RootsAtEventTarget { get; set; }

    internal bool HasInterfaceObject { get; set; } = true;

    internal WrapperKind Kind { get; set; } = WrapperKind.Object;

    internal List<MemberModel> Members { get; } = [];

    internal List<ConstantModel> Constants { get; } = [];

    /// <summary>
    /// The interface's <c>[Unscopable]</c> member names, sorted, or empty. A non-empty list is what puts an
    /// <c>@@unscopables</c> object on the interface prototype object.
    /// </summary>
    internal List<string> Unscopables { get; } = [];

    /// <summary>The generated <c>DomCollectionAccessor</c> class body, or <see langword="null"/>.</summary>
    internal string? AccessorClass { get; set; }

    /// <summary>
    /// Whether this interface is where an indexed property getter is <em>declared</em>, which is what
    /// https://webidl.spec.whatwg.org/#js-iterable hangs <c>@@iterator</c> off. The getter is the
    /// <c>TryGetIndex</c> of the interface's own accessor class, whatever wraps the instances: a form and a
    /// select are nodes. An interface that merely inherits the getter has no accessor class of its own and
    /// inherits the iterator too — a browser answers <c>false</c> for
    /// <c>HTMLFormControlsCollection.prototype.hasOwnProperty(Symbol.iterator)</c>.
    /// </summary>
    internal bool DeclaresIndexedGetter
        => AccessorClass?.Contains(" override bool TryGetIndex(", StringComparison.Ordinal) == true;

    /// <summary>The C# expression naming this interface's accessor singleton, or <see langword="null"/>.</summary>
    internal string? AccessorReference { get; set; }

    /// <summary>The field name this interface gets on <c>DomInterfaces</c>.</summary>
    internal required string FieldName { get; init; }

    /// <summary>Which generated file the shape builder lands in.</summary>
    internal required string Group { get; init; }

    /// <summary>
    /// The hand-written method group that builds this interface's shape, for an interface the generator
    /// cannot express. The registry still carries the interface, so its place in the prototype chain, its
    /// interface object and its type-map entry are generated exactly like everyone else's.
    /// </summary>
    internal string? ManualShape { get; set; }

    /// <summary>
    /// The hand-written method the emitter hands the half-built builder to, for an interface that carries
    /// members the contract does not describe — an event handler IDL attribute, an activation behaviour, a
    /// member the runtime rather than the DOM answers. Unlike <see cref="ManualShape"/> this adds to the
    /// generated members instead of replacing them, so the shape stays one shape.
    /// </summary>
    internal string? ShapeAdditions { get; set; }

    public override string ToString() => DomName;
}

/// <summary>Everything the emitter needs, plus what the report prints.</summary>
internal sealed class BindingModel
{
    internal List<InterfaceModel> Interfaces { get; } = [];

    /// <summary>Enums whose values cross as strings, keyed by CLR full name.</summary>
    internal Dictionary<string, EnumModel> StringEnums { get; } = new(StringComparer.Ordinal);

    /// <summary>Closed <c>IHtmlCollection&lt;T&gt;</c> constructions seen in a member signature.</summary>
    internal SortedSet<string> HtmlCollectionElements { get; } = new(StringComparer.Ordinal);

    /// <summary>The collection receiver family named by the explicit contract.</summary>
    internal string HtmlCollectionOpenType { get; set; } = "global::Jint.Browser.Dom.Collections.DomHtmlCollection";

    /// <summary>The least-specific element receiver, emitted after specialized cases.</summary>
    internal string HtmlCollectionDefaultElement { get; set; } = "global::Jint.HtmlParser.Element";

    /// <summary>Members left out, and why. Every entry is reported.</summary>
    internal List<SkipRecord> Skipped { get; } = [];

    /// <summary>
    /// The reflected content attributes, in the order they were built: one static readonly descriptor each in
    /// <c>DomReflected.g.cs</c>, which the shape members name.
    /// </summary>
    internal List<ReflectedModel> Reflected { get; } = [];
}

/// <summary>A skipped member and the reason.</summary>
internal sealed record SkipRecord(string Interface, string Member, string Reason);

/// <summary>
/// One reflected content attribute's descriptor, as <c>DomReflected.g.cs</c> declares it.
/// </summary>
/// <param name="Field">The descriptor's field name — <c>HTMLElementDir</c>.</param>
/// <param name="Qualified">The qualified member name — <c>HTMLElement.dir</c>.</param>
/// <param name="Attribute">The content attribute reflected.</param>
/// <param name="Type">The reflection type, in HTML's vocabulary.</param>
/// <param name="Factory">The C# expression that builds the descriptor.</param>
internal sealed record ReflectedModel(
    string Field,
    string Qualified,
    string Attribute,
    string Type,
    string Factory);

/// <summary>A WebIDL string enumeration projected from a CLR enum.</summary>
internal sealed class EnumModel
{
    internal required string ClrFullName { get; init; }

    internal required string HelperName { get; init; }

    internal required List<(string FieldName, string Literal)> Values { get; init; }
}
