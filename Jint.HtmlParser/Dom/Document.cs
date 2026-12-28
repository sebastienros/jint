namespace Jint.HtmlParser;

/// <summary>The parsing mode of a document.</summary>
public enum DocumentKind
{
    Html,
    Xml
}

/// <summary>The HTML parser's persisted document mode.</summary>
internal enum DocumentMode
{
    NoQuirks,
    Quirks,
    LimitedQuirks
}

/// <summary>The owner and root of a native document tree.</summary>
public sealed partial class Document : Node
{
    private static readonly IReadOnlyList<XmlSkippedEntity> EmptySkippedXmlEntities =
        Array.AsReadOnly(Array.Empty<XmlSkippedEntity>());
    private static readonly IReadOnlyList<XmlNotationDeclaration> EmptyXmlNotations =
        Array.AsReadOnly(Array.Empty<XmlNotationDeclaration>());
    private static readonly IReadOnlyList<XmlDtdProcessingInstruction> EmptyXmlDtdProcessingInstructions =
        Array.AsReadOnly(Array.Empty<XmlDtdProcessingInstruction>());

    private IReadOnlyList<XmlSkippedEntity>? _skippedXmlEntities;
    private IReadOnlyList<XmlNotationDeclaration>? _xmlNotations;
    private IReadOnlyList<XmlDtdProcessingInstruction>? _xmlDtdProcessingInstructions;
    private Document? _templateContentsOwnerDocument;
    private readonly bool _isTemplateContentsOwnerDocument;
    private readonly CustomElementRegistryIdentity? _creationDefaultCustomElementRegistry;
    internal List<WeakReference<EndpointBucket>>? RangeBuckets;
    internal int RangeSweepCursor;
    internal List<WeakReference<DomNodeIterator>>? IteratorSlots;
    internal int IteratorSweepCursor;
    internal int RangeOperationDepth;
    internal HashSet<DomRange>? ChangedRanges;
    // The top layer, which holds only showing popovers here, in the order they were shown (HtmlPopoverState), and
    // a revision every show and hide advances, which a host's retained styles and boxes can witness.
    internal List<Element>? PopoverTopLayer;
    internal ulong PopoverRevision;
    // Trusted scheduling only: no script, endpoint reads or mutation at this sink.
    internal Action? PendingRangeChanges { get; set; }
    private ulong _mutationStamp;
    internal object? _browserDomState;
    internal object? _browserBrowsingContext;
    internal object? _browserCssResources;
    internal object? _browserCssHost;
    internal object? _browserCssTraversal;
    internal object? _browserRulePlan;
    internal ulong _browserSemanticRevision;
    internal object? _browserFocusStore;
    // Trusted scheduling/cache invalidation only: no script or tree mutation at this sink.
    internal Action<Node>? TreeMutationSignal { get; set; }
    internal ulong IdIndexRevision { get; private set; }
    internal void MarkIdMutation()
    {
        if (IdIndexRevision != ulong.MaxValue) IdIndexRevision++;
    }
    internal void MarkIdAttributeMutation(string? namespaceUri, string localName)
    {
        if (namespaceUri is null && localName == "id") MarkIdMutation();
    }
    internal void MarkTreeMutation(Node node)
    {
        MarkIdMutation();
        TreeMutationSignal?.Invoke(node);
    }
    private bool _mayHaveMutationRegistrations;
    // Browser installs an agent-level collector. Native mutations notify at the
    // algorithm's signal points; an absent sink retains no pending slot queue.
    internal Action<Element>? SlotChangeSignal { get; set; }
    internal CustomElementRegistryIdentity? CustomElementRegistry { get; private set; }

    internal void SetCustomElementRegistry(CustomElementRegistryIdentity? registry)
    {
        if (!ReferenceEquals(CustomElementRegistry, registry))
        {
            CustomElementRegistry = registry;
            MarkMutation();
        }
    }

    internal void InitializeCustomElementRegistry(CustomElementRegistryIdentity? registry) => CustomElementRegistry = registry;

    public Document(DocumentKind kind) : this(kind, kind == DocumentKind.Html ? "text/html" : "application/xml") { }

    internal Document(DocumentKind kind, string contentType) : this(kind, contentType, false, null) { }

    // Browser supplies its realm's actual global identity when creating a
    // document. Standalone factories and inert template owners supply null.
    internal Document(DocumentKind kind, string contentType,
        CustomElementRegistryIdentity? creationDefaultCustomElementRegistry)
        : this(kind, contentType, false, creationDefaultCustomElementRegistry) { }

    private Document(DocumentKind kind, string contentType, bool isTemplateContentsOwnerDocument,
        CustomElementRegistryIdentity? creationDefaultCustomElementRegistry) : base(null)
    {
        if (creationDefaultCustomElementRegistry is { IsScoped: true })
        {
            throw new ArgumentException("A document creation default must be a global registry.",
                nameof(creationDefaultCustomElementRegistry));
        }

        Kind = kind;
        ContentType = contentType;
        _isTemplateContentsOwnerDocument = isTemplateContentsOwnerDocument;
        _creationDefaultCustomElementRegistry = creationDefaultCustomElementRegistry;
        CustomElementRegistry = creationDefaultCustomElementRegistry;
    }

    internal CustomElementRegistryIdentity? CreationDefaultCustomElementRegistry => _creationDefaultCustomElementRegistry;

    internal Document? ExistingTemplateContentsOwnerDocument => _templateContentsOwnerDocument;

    internal Document GetTemplateContentsOwnerDocument()
        => _isTemplateContentsOwnerDocument
            ? this
            : _templateContentsOwnerDocument ??= new Document(Kind, "application/xml", true, null);

    public static Document CreateHtml() => new(DocumentKind.Html);
    public static Document CreateXml() => new(DocumentKind.Xml);
    public static Document CreateXml(string contentType)
    {
        ArgumentNullException.ThrowIfNull(contentType);
        if (!IsCanonicalXmlContentType(contentType))
        {
            throw new ArgumentException("A canonical XML MIME essence is required.", nameof(contentType));
        }

        return new Document(DocumentKind.Xml, contentType);
    }

    public override NodeType NodeType => NodeType.Document;
    public DocumentKind Kind { get; }
    internal DocumentMode Mode { get; private set; }
    internal void SetParserMode(DocumentMode mode)
    {
        if (Mode != mode)
        {
            Mode = mode;
            MarkMutation();
        }
    }
    internal ulong MutationStamp => _mutationStamp;
    internal bool HasFormIndex { get; set; }
    // HTML elements whose mere presence triggers a document-wide search. A kind is recorded when
    // such an element is created in, or adopted into, this document and never cleared, so a false
    // answer is exact and lets tree changes and base-URL reads skip the walk entirely.
    internal DocumentElementKinds CreatedElementKinds { get; private set; }
    internal bool MayHaveSelectedContent => (CreatedElementKinds & DocumentElementKinds.SelectedContent) != 0;
    internal bool MayHaveBaseElement => (CreatedElementKinds & DocumentElementKinds.Base) != 0;
    internal bool MayHaveLabelElement => (CreatedElementKinds & DocumentElementKinds.Label) != 0;
    internal void RecordCreatedElementKinds(DocumentElementKinds kinds) => CreatedElementKinds |= kinds;
    /// <summary>Host notification raised before a node or attribute leaves this document for another one.</summary>
    /// <remarks>Lets a host keep per-node state lazily and capture it only at the adoption boundary.</remarks>
    internal INodeAdoptionObserver? AdoptionObserver { get; set; }
    // Raised when an element may give this document a name that it did not have (HtmlSupportedNames), in the middle of the
    // change: a host only notes it. Nothing is raised before the host has asked for a name.
    internal Action? NameSignal { get; set; }
    internal HtmlSelectWorkProbe? SelectWorkProbe { get; set; }
    internal HtmlCheckedWorkProbe? CheckedWorkProbe { get; set; }
    internal bool MayHaveMutationRegistrations => _mayHaveMutationRegistrations;
    // One weak negative ancestry witness per document, never a per-node parser cache.
    // Only fresh parser links preserve it; all other mutations retire it conservatively.
    private WeakReference<Node>? _unobservedMutationAncestor;
    internal Node? UnobservedMutationAncestor
        => _unobservedMutationAncestor is not null && _unobservedMutationAncestor.TryGetTarget(out var node) ? node : null;
    // Test-only charged visit hook; callbacks must not mutate or reenter.
    internal Action? MutationAncestorVisited { get; set; }
    internal void RememberUnobservedMutationAncestor(Node node)
    {
        if (_unobservedMutationAncestor is null) _unobservedMutationAncestor = new WeakReference<Node>(node);
        else _unobservedMutationAncestor.SetTarget(node);
    }
    internal void MarkMutationRegistrationsPresent()
    {
        _mayHaveMutationRegistrations = true;
        _unobservedMutationAncestor?.SetTarget(null!);
    }
    // Demand-installed, trusted cache invalidation only: no script or native reads at this sink.
    // Unknown writes invalidate globally. A null attributes target changes only a detached Attr.
    internal Action<Node?, NativeMutationKind, string?, Node?>? MutationSignal { get; set; }

    internal void MarkMutation(bool preserveUnobservedAncestry = false)
    {
        AdvanceMutation(preserveUnobservedAncestry);
        MutationSignal?.Invoke(null, NativeMutationKind.Unknown, null, null);
    }

    internal void MarkMutation(Node? target, NativeMutationKind kind, string? attributeName = null, Node? changedChild = null,
        bool preserveUnobservedAncestry = false)
    {
        AdvanceMutation(preserveUnobservedAncestry);
        MutationSignal?.Invoke(target, kind, attributeName, changedChild);
    }

    private void AdvanceMutation(bool preserveUnobservedAncestry)
    {
        if (!preserveUnobservedAncestry) _unobservedMutationAncestor?.SetTarget(null!);
        if (_mutationStamp != ulong.MaxValue)
        {
            _mutationStamp++;
        }
    }

    /// <summary>Observes native mutations on a target, including one from another document.</summary>
#pragma warning disable CA1822 // The instance method is the document's convenience factory.
    public MutationSubscription ObserveMutations(Node target, MutationObserverOptions options)
    {
        var subscription = new MutationSubscription();
        subscription.Observe(target, options);
        return subscription;
    }
#pragma warning restore CA1822
    public string ContentType { get; }
    public string CharacterSet { get; } = "UTF-8";

    /// <summary>Immutable records of XML entities or external subsets omitted during parsing.</summary>
    public IReadOnlyList<XmlSkippedEntity> SkippedXmlEntities => _skippedXmlEntities ?? EmptySkippedXmlEntities;

    /// <summary>Immutable, ordered XML notation declarations read during parsing.</summary>
    public IReadOnlyList<XmlNotationDeclaration> XmlNotations => _xmlNotations ?? EmptyXmlNotations;

    /// <summary>Immutable, ordered processing instructions read in the XML DTD, separate from DOM children.</summary>
    public IReadOnlyList<XmlDtdProcessingInstruction> XmlDtdProcessingInstructions =>
        _xmlDtdProcessingInstructions ?? EmptyXmlDtdProcessingInstructions;

    // Parsing owns the mutable builder. Copying into a read-only view leaves no mutable
    // reference in the document and no source or resolver attached to a record.
    internal void PublishSkippedXmlEntities(List<XmlSkippedEntity> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (_skippedXmlEntities is not null)
        {
            throw new InvalidOperationException("Skipped XML entities have already been published.");
        }

        if (records.Count != 0)
        {
            _skippedXmlEntities = Array.AsReadOnly(records.ToArray());
        }
    }

    internal void CopySkippedXmlEntitiesFrom(Document source) => _skippedXmlEntities = source._skippedXmlEntities;

    // XML parsing owns the builder. Prepare an independent snapshot, including its
    // read-only wrapper, before one atomic field assignment exposes the result.
    internal void PublishXmlNotations(List<XmlNotationDeclaration> records, CancellationToken cancellationToken)
        => PublishXmlNotations(records, null, cancellationToken);

    // Per-invocation checkpoint permits deterministic cancellation during copying in tests.
    // Production parsing passes none; the callback is never retained by the document.
    internal void PublishXmlNotations(List<XmlNotationDeclaration> records, Action<int>? copyCheckpoint,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (_xmlNotations is not null)
        {
            throw new InvalidOperationException("XML notations have already been published.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<XmlNotationDeclaration> snapshot = EmptyXmlNotations;
        if (records.Count != 0)
        {
            var copy = new XmlNotationDeclaration[records.Count];
            cancellationToken.ThrowIfCancellationRequested();
            for (var i = 0; i < copy.Length; i++)
            {
                copy[i] = records[i];
                if ((i & 255) == 255)
                {
                    copyCheckpoint?.Invoke(i + 1);
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            snapshot = Array.AsReadOnly(copy);
        }

        cancellationToken.ThrowIfCancellationRequested();
        _xmlNotations = snapshot;
    }

    internal void CopyXmlNotationsFrom(Document source) => _xmlNotations = source._xmlNotations;

    internal void PublishXmlDtdProcessingInstructions(List<XmlDtdProcessingInstruction> records,
        CancellationToken cancellationToken, Action<int>? copyCheckpoint = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (_xmlDtdProcessingInstructions is not null)
        {
            throw new InvalidOperationException("XML DTD processing instructions have already been published.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<XmlDtdProcessingInstruction> snapshot = EmptyXmlDtdProcessingInstructions;
        if (records.Count != 0)
        {
            var copy = new XmlDtdProcessingInstruction[records.Count];
            cancellationToken.ThrowIfCancellationRequested();
            for (var i = 0; i < copy.Length; i++)
            {
                copy[i] = records[i];
                if ((i & 255) == 255)
                {
                    copyCheckpoint?.Invoke(i + 1);
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            snapshot = Array.AsReadOnly(copy);
        }
        cancellationToken.ThrowIfCancellationRequested();
        _xmlDtdProcessingInstructions = snapshot;
    }

    internal void CopyXmlDtdProcessingInstructionsFrom(Document source) =>
        _xmlDtdProcessingInstructions = source._xmlDtdProcessingInstructions;

    public Element? DocumentElement
    {
        get
        {
            for (var child = FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is Element element)
                {
                    return element;
                }
            }

            return null;
        }
    }

    public DocumentType? Doctype
    {
        get
        {
            for (var child = FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is DocumentType doctype)
                {
                    return doctype;
                }
            }

            return null;
        }
    }

    public Element CreateElement(string localName) => CreateElement(localName, null);

    internal Element CreateElement(string localName, string? isValue)
    {
        ArgumentNullException.ThrowIfNull(localName);
        var normalized = Kind == DocumentKind.Html ? QualifiedName.AsciiLower(localName) : localName;
        QualifiedName.ValidateElementLocalName(normalized);
        return new Element(this, Kind == DocumentKind.Html || ContentType == "application/xhtml+xml" ? Namespaces.Html : null, normalized, null, isValue);
    }

    public Element CreateElementNS(string? namespaceUri, string qualifiedName)
        => CreateElementNS(namespaceUri, qualifiedName, null);

    internal Element CreateElementNS(string? namespaceUri, string qualifiedName, string? isValue)
    {
        var name = QualifiedName.Parse(namespaceUri, qualifiedName, attribute: false);
        return new Element(this, name.NamespaceUri, name.LocalName, name.Prefix, isValue);
    }

    // The parser has already validated and resolved all three name components.
    // In particular, legal XML <xmlns/> must not pass through CreateElementNS.
    internal Element CreateParsedElement(string? namespaceUri, string localName, string? prefix, string? isValue = null)
        => new(this, namespaceUri, localName, prefix, isValue);

    public Attr CreateAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var normalized = Kind == DocumentKind.Html ? QualifiedName.AsciiLower(name) : name;
        QualifiedName.ValidateAttributeLocalName(normalized);
        return new Attr(this, null, normalized, null, "");
    }

    public Attr CreateAttributeNS(string? namespaceUri, string qualifiedName)
    {
        var name = QualifiedName.Parse(namespaceUri, qualifiedName, attribute: true);
        return new Attr(this, name.NamespaceUri, name.LocalName, name.Prefix, "");
    }

    /// <summary>Creates a live range with both endpoints at this document's zero boundary.</summary>
    public DomRange CreateRange() => new(this);

    public Text CreateTextNode(string data) => new(this, data);
    internal Text CreateParsedTextNode(StringSlice data) => new(this, data);
    public Comment CreateComment(string data) => new(this, data);
    public CDataSection CreateCDataSection(string data)
    {
        if (Kind == DocumentKind.Html)
        {
            throw DomException.NotSupported();
        }

        return new CDataSection(this, data);
    }
    internal CDataSection CreateParsedCDataSection(string data) => new(this, data);
    public ProcessingInstruction CreateProcessingInstruction(string target, string data) => new(this, target, data);
    internal ProcessingInstruction CreateParsedProcessingInstruction(string target, string data)
        => ProcessingInstruction.FromParsed(this, target, data);
    public DocumentType CreateDocumentType(string name, string publicId = "", string systemId = "") => new(this, name, publicId, systemId);
    public DocumentFragment CreateDocumentFragment() => new(this);

    /// <summary>Creates a detached copy of a node owned by this document.</summary>
    public Node ImportNode(Node source, bool deep = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source is Document or ShadowRoot)
        {
            throw DomException.NotSupported();
        }

        return NodeCloner.Clone(source, this, deep, CustomElementRegistry);
    }

    /// <summary>Removes a node from its parent and gives this document its identity and subtree.</summary>
    public Node AdoptNode(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is ShadowRoot)
        {
            throw DomException.Hierarchy();
        }

        if (node is Document)
        {
            throw DomException.NotSupported();
        }

        node.AdoptInto(this);
        return node;
    }

    /// <summary>Creates a detached copy of an attribute owned by this document.</summary>
    public Attr ImportAttribute(Attr source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return NodeCloner.CloneAttribute(source, this);
    }

    // RFC 9110 token grammar, limited to a canonical lowercase MIME essence.
    private static bool IsCanonicalXmlContentType(string contentType)
    {
        var slash = contentType.IndexOf('/');
        if (slash <= 0 || slash == contentType.Length - 1 || contentType.IndexOf('/', slash + 1) >= 0)
        {
            return false;
        }

        for (var i = 0; i < contentType.Length; i++)
        {
            var ch = contentType[i];
            if (ch == '/')
            {
                continue;
            }

            if (ch is >= 'a' and <= 'z' or >= '0' and <= '9' or '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or '^' or '_' or '`' or '|' or '~')
            {
                continue;
            }

            return false;
        }

        return contentType is "text/xml" or "application/xml" ||
            contentType.AsSpan(slash + 1).EndsWith("+xml", StringComparison.Ordinal);
    }
}

/// <summary>Common namespace names used by markup documents.</summary>
public static class Namespaces
{
    public const string Html = "http://www.w3.org/1999/xhtml";
    public const string Svg = "http://www.w3.org/2000/svg";
    public const string MathMl = "http://www.w3.org/1998/Math/MathML";
    public const string Xml = "http://www.w3.org/XML/1998/namespace";
    public const string Xmlns = "http://www.w3.org/2000/xmlns/";
}
