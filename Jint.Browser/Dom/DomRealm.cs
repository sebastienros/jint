using System.Runtime.CompilerServices;
using Jint.HtmlParser;
using Jint.Browser.Dom.Collections;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.WebApi.Events;

namespace Jint.Browser.Dom;

/// <summary>
/// Realm-bound DOM constructors and prototypes, backed by the engine's single native-object wrapper cache.
/// </summary>
/// <remarks>
/// <para>
/// <b>Where it is stored.</b> In a <see cref="ConditionalWeakTable{TKey,TValue}"/> keyed on the engine, not
/// in <c>Engine.HostDefined</c>. That slot belongs to the embedder — a host putting its request context there
/// is the documented use — and a library that takes it takes it from whoever else wanted it. The table costs
/// one lookup on the paths that need the realm and nothing at all on the paths that already hold a wrapper,
/// which is every generated member.
/// </para>
/// <para>
/// <b>Wrapper identity.</b> One <see cref="ConditionalWeakTable{TKey,TValue}"/> keyed on the native DOM
/// object serves every kind of wrapper, and that single choice buys the browsers' wrapper-preservation rule:
/// a node still in the tree keeps its wrapper and therefore its expandos alive (React and Vue rely on that);
/// a node dropped by both the tree and script collects together with its wrapper. Keying on the native DOM
/// object rather than on an identity of our own is what extends the same treatment to a short-lived view — a
/// <c>DOMTokenList</c>, a <c>CSSStyleDeclaration</c> — which keeps one wrapper for exactly as long as
/// native DOM keeps handing back one object.
/// </para>
/// </remarks>
internal sealed class DomRealm
{
    private static readonly ConditionalWeakTable<Engine, DomRealm> _realms = new();

    private readonly ObjectInstance?[] _prototypes;
    private readonly DomInterfaceObject?[] _interfaceObjects;
    private readonly ObjectInstance?[] _pristineLengthGetters;
    private readonly ConditionalWeakTable<object, ObjectInstance> _wrappers;
    private readonly DomRealm _principal;
    private readonly ConditionalWeakTable<Realm, DomRealm> _secondaryRealms = new();
    private readonly ConditionalWeakTable<object, DomRealm> _creationRealms;
    private readonly ConditionalWeakTable<object, DomRealm>.CreateValueCallback _creationRealmFactory;
    private readonly ConditionalWeakTable<DomBrowsingContext, DomRealm> _contexts;
    private readonly ConditionalWeakTable<Element, AriaElementReflection.Cache> _ariaCaches = new();
    private ConditionalWeakTable<HtmlParser.Css.Model.CssLayerStatementRule, ObjectInstance>? _cssLayerNames;
    private Dictionary<string, JsString>? _htmlUppercasedTagNames;
    private int _nodes;
    private DomHostHooks _hooks = DomHostHooks.Default;
    private int _maxNodes;
    private bool _scriptingEnabled = true;

    private DomRealm(Engine engine, Realm? realm = null, DomRealm? principal = null)
    {
        Engine = engine;
        OwningRealm = realm ?? engine._mainRealm;
        _principal = principal ?? this;
        _wrappers = principal?._wrappers ?? new();
        _creationRealms = principal?._creationRealms ?? new();
        // Creation associations are weak and permanent (DOM's create-node/adoption rules). Reuse one
        // callback per realm rather than allocating a closure for every node visited, including hits.
        _creationRealmFactory = EstablishCreationRealm;
        _contexts = principal?._contexts ?? new();
        if (principal is null)
        {
            engine.Disposed += (_, _) => Release();
        }
        // The manual interfaces continue the generated ones' indices, so the two together stay one dense
        // array; DomManualInterfaces says why there are any.
        var interfaceCount = DomInterfaces.All.Length + DomManualInterfaces.All.Length;
        _prototypes = new ObjectInstance?[interfaceCount];
        _interfaceObjects = new DomInterfaceObject?[interfaceCount];
        _pristineLengthGetters = new ObjectInstance?[interfaceCount];
    }

    private void Release()
    {
        _wrappers.Clear();
        _creationRealms.Clear();
        _contexts.Clear();
        _secondaryRealms.Clear();
        Document = null;
        _realms.Remove(Engine);
    }

    /// <summary>The engine every object in this realm belongs to.</summary>
    internal Engine Engine { get; }

    /// <summary>Brackets a Browser-owned native mutation, including reentrant script and failures.</summary>
    internal Layout.PageLayout.MutationScope MutateLayout()
        => Runtime.PageRuntime.Find(Engine)?.Layout.BeginMutation() ?? default;

    /// <summary>
    /// The realm owning these constructors and prototypes, captured independently of the currently
    /// running realm. Node identity and creation associations are shared across the engine.
    /// </summary>
    internal Realm OwningRealm { get; }

    /// <summary>
    /// Routes markup insertion through native DOM defaults or the current page parser driver.
    /// </summary>
    internal DomHostHooks Hooks { get => _principal._hooks; set => _principal._hooks = value; }

    /// <summary>
    /// How many nodes this engine may project into script, or zero for no limit
    /// (<see cref="BrowserOptions.MaxDomNodes"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// It counts <b>wrappers</b>, which is deliberately not the same quantity the parse bounds. The wrapper
    /// table is what a script's DOM growth actually costs an engine, and it is the one place every projection
    /// passes through — so this bounds what one document hands to script, while the parse bounds what the
    /// document itself holds. Seeding this from the parsed size instead would make merely <i>walking</i> a
    /// document of the permitted size a refusal, which is a limit no page could live with.
    /// </para>
    /// <para>
    /// Set by the page runtime. A binding used without one — <c>DomBindings.Install</c> alone — counts
    /// nothing, which is what a host embedding the projection on its own asked for.
    /// </para>
    /// </remarks>
    internal int MaxNodes { get => _principal._maxNodes; set => _principal._maxNodes = value; }

    /// <summary>
    /// Whether the document's own markup may run script, which is what HTML calls <i>scripting enabled</i>.
    /// </summary>
    /// <remarks>
    /// <c>Emulation.setScriptExecutionDisabled</c> turns it off for the next document, and what it decides
    /// here is one thing: an <c>onclick=</c> and its kind are not compiled, so a handler content attribute is
    /// text on an element and nothing else. It is a field on the realm rather than a lookup because
    /// <c>WrapperCreated</c> asks it once per wrapper. A host embedding the projection on its own gets the
    /// default, which is that markup handlers work.
    /// </remarks>
    internal bool ScriptingEnabled { get => _principal._scriptingEnabled; set => _principal._scriptingEnabled = value; }

    /// <summary>How many node wrappers this engine has made, for a diagnostic and for the tests.</summary>
    internal int NodeCount => _principal._nodes;

    /// <summary>
    /// The window an event path continues into above the document, or <see langword="null"/> when the engine
    /// has no window.
    /// </summary>
    /// <remarks>
    /// https://dom.spec.whatwg.org/#get-the-parent — a document's parent is its browsing context's window for
    /// every event but <c>load</c>. The binding does not know what a window is and must not: the runtime that
    /// installs one publishes it here, and a binding used without a runtime keeps answering the document as
    /// the root of every path, which is exactly what a document with no browsing context is.
    /// </remarks>
    internal JsEventTarget? WindowTarget { get; set; }

    /// <summary>
    /// The frozen arrays this engine last answered for one element's ARIA element-reflecting members,
    /// created on first use.
    /// </summary>
    /// <remarks>
    /// <b>Only the cache is here.</b> The relationships themselves are engine-free and live in
    /// <see cref="AriaElementReferences"/>, which says why; what belongs to a realm is the array object a
    /// getter handed to script, because WebIDL's <c>FrozenArray</c> identity is per engine. A table of its own
    /// rather than a field on the wrapper: the members that need it are eight of the two thousand a document's
    /// elements carry, so an element that never has an ARIA relationship must not pay a reference for one.
    /// Keyed on the native element and never on the wrapper, so it dies with the element rather than with
    /// whichever wrapper happened to reach it first.
    /// </remarks>
    internal AriaElementReflection.Cache AriaCacheFor(Element element) => _ariaCaches.GetOrCreateValue(element);

    internal ConditionalWeakTable<HtmlParser.Css.Model.CssLayerStatementRule, ObjectInstance> CssLayerNames =>
        _cssLayerNames ??= new();

    /// <summary>
    /// The maximum number of distinct <a
    /// href="https://dom.spec.whatwg.org/#concept-element-qualified-name">qualified names</a> this engine
    /// will memoize an <see cref="HtmlUppercasedTagName"/> answer for.
    /// </summary>
    /// <remarks>
    /// A real document's distinct tag-name set is nowhere near this: HTML, SVG and MathML together define a
    /// few hundred element names, and even a component-heavy page's custom elements number in the tens to
    /// low hundreds. The cap exists for the page that is not a real document — a script that manufactures a
    /// fresh <c>document.createElement('x-' + i)</c> name on every iteration purely to read
    /// <c>tagName</c> — which would otherwise grow this table by one entry per call for the life of the
    /// engine. Past the cap the answer is still correct, computed the way it always was; it is only the memo
    /// that stops growing.
    /// </remarks>
    private const int MaxCachedUppercasedTagNames = 1024;

    /// <summary>
    /// The finished <see cref="JsString"/> for <c>tagName</c>/<c>nodeName</c>'s
    /// <a href="https://dom.spec.whatwg.org/#element-html-uppercased-qualified-name">HTML-uppercased
    /// qualified name</a>, memoized by the element's (not-yet-uppercased) qualified name so a repeated read
    /// of the same element interface allocates nothing after the first.
    /// </summary>
    /// <remarks>
    /// Sound because the uppercasing is a pure function of the qualified name alone: <see cref="DomHostHooks.TagName"/>
    /// only ever calls this once it has already decided the element is in the HTML namespace and its owner is
    /// an <see cref="Document"/>, so every qualified name reaching this cache needs the same answer
    /// regardless of which element asked — an SVG element sharing a local name with an HTML one never reaches
    /// here at all, because that decision is made by the caller before the qualified name is looked up.
    /// </remarks>
    internal JsString HtmlUppercasedTagName(string qualifiedName)
    {
        var cache = _htmlUppercasedTagNames ??= new Dictionary<string, JsString>(StringComparer.Ordinal);
        if (cache.TryGetValue(qualifiedName, out var cached))
        {
            return cached;
        }

        // JsString.CachedCreate is a process-wide cache keyed by value, not per-realm state — sound here
        // because a JsString carries no engine affinity — so it also reuses the wrapper object itself across
        // engines for the common (<= 10 character) tag names, on top of this memo's saving of the uppercase
        // computation.
        var uppercased = JsString.CachedCreate(DomHostHooks.AsciiUppercase(qualifiedName));
        if (cache.Count < MaxCachedUppercasedTagNames)
        {
            cache[qualifiedName] = uppercased;
        }

        return uppercased;
    }

    /// <summary>The binding state of <paramref name="engine"/>, created on first use.</summary>
    internal static DomRealm Of(Engine engine) => _realms.GetValue(engine, static e => new DomRealm(e));

    /// <summary>Constructor/prototype state in a fully initialized same-engine realm.</summary>
    internal static DomRealm Of(Engine engine, Realm realm)
    {
        Validate(engine, realm);
        var principal = Of(engine);
        return ReferenceEquals(realm, engine._mainRealm)
            ? principal
            : principal._secondaryRealms.GetValue(realm, r => new DomRealm(engine, r, principal));
    }

    /// <summary>The binding state <paramref name="realm"/> already has, or null; unlike <see cref="Of(Engine, Realm)"/> it creates none.</summary>
    internal DomRealm? Find(Realm realm)
        => ReferenceEquals(realm, Engine._mainRealm) ? _principal
            : _principal._secondaryRealms.TryGetValue(realm, out var dom) ? dom : null;

    internal static void Validate(Engine engine, Realm realm)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(realm);
        if (realm.Intrinsics is null || realm.GlobalObject is null || realm.GlobalEnv is null)
        {
            throw new ArgumentException("The realm is not fully initialized.", nameof(realm));
        }
        if (!ReferenceEquals(realm.GlobalObject.Engine, engine))
        {
            throw new ArgumentException("The realm belongs to a different engine.", nameof(realm));
        }
    }

    /// <summary>The document associated with this realm's global, if any.</summary>
    internal Document? Document { get; private set; }

    /// <summary>https://html.spec.whatwg.org/multipage/webappapis.html#concept-environment-creation-url - unaffected by history changes.</summary>
    internal string CreationUrl { get; private set; } = "about:blank";

    internal Element? CurrentScript { get; set; }

    internal string? ReadyState { get; set; }

    internal bool LoadCompleted { get; set; }

    internal bool DomContentLoaded { get; set; }

    internal void AssociateContext(DomBrowsingContext context)
    {
        if (_contexts.TryGetValue(context, out var existing) && !ReferenceEquals(existing, this))
        {
            throw new ArgumentException("The browsing context already belongs to another realm.", nameof(context));
        }
        _contexts.GetValue(context, _ => this);
    }

    internal void AssociateDocument(Document document, bool associatedGlobal = false)
    {
        var associated = _creationRealms.TryGetValue(document, out var existing);
        if (associated && !ReferenceEquals(existing, this))
        {
            throw new ArgumentException("The document already belongs to another realm.", nameof(document));
        }
        if (DomBrowsingContext.Of(document) is { } context)
        {
            AssociateContext(context);
        }
        _creationRealms.GetValue(document, _creationRealmFactory);
        if (!associated)
        {
            RecordSubtree(document);
        }
        if (associatedGlobal)
        {
            if (Document is null)
            {
                CreationUrl = DomDocumentState.Of(document).Url;
            }
            Document = document;
        }
    }

    /// <summary>Associates a newly opened window document while retaining old documents' creation brands.</summary>
    internal void AssociateWindowDocument(Document document)
    {
        if (DomBrowsingContext.Of(document) is { } context)
        {
            _contexts.Remove(context);
        }
        AssociateDocument(document, associatedGlobal: true);
    }

    private DomRealm EstablishCreationRealm(object value)
    {
        if (value is Document document)
        {
            global::Jint.Browser.Styling.NativeCssStyleSheets.Associate(this, document);
            document.AdoptionObserver ??= new AdoptionCapture(this);
        }
        return this;
    }

    /// <summary>Records the document's template contents owner under the document's own realm.</summary>
    internal void AssociateTemplateContents(Document document)
    {
        if (document.ExistingTemplateContentsOwnerDocument is { } inert && !_creationRealms.TryGetValue(inert, out _))
            _creationRealms.GetValue(inert, RealmOfDocument(document)._creationRealmFactory);
    }

    // A node that was never asked about takes its owner document's realm, which is what a walk at
    // creation would have recorded. The one moment that answer can change is adoption, so the brand
    // is captured there, while the node still reports its old owner, instead of eagerly per node.
    // Weak: a host retaining a document must not retain a disposed engine through its observer.
    private sealed class AdoptionCapture(DomRealm realm) : INodeAdoptionObserver
    {
        private readonly WeakReference<DomRealm> _realm = new(realm);

        public void Adopting(Node node)
        {
            if (_realm.TryGetTarget(out var target)) target.CreationRealmOf(node);
        }

        public void Adopting(Attr attribute)
        {
            if (_realm.TryGetTarget(out var target)) target.CreationRealmOf(attribute);
        }
    }

    internal bool TryGetDocumentRealm(Document document, out DomRealm? realm)
        => _creationRealms.TryGetValue(document, out realm);

    internal DomRealm RealmOfDocument(Document document)
    {
        if (_creationRealms.TryGetValue(document, out var realm))
        {
            return realm;
        }
        realm = DomBrowsingContext.Of(document) is { } context && _contexts.TryGetValue(context, out var contextRealm) ? contextRealm : this;
        _creationRealms.GetValue(document, realm._creationRealmFactory);
        return realm;
    }

    // https://dom.spec.whatwg.org/#concept-create-node: a node retains its creation realm through
    // adoption. The owner is consulted only at the creation/adoption boundary, never for a known node.
    internal DomRealm CreationRealmOf(Node node)
    {
        if (_creationRealms.TryGetValue(node, out var known))
        {
            return known;
        }
        if (node is Document document)
        {
            var documentRealm = DomBrowsingContext.Of(document) is { } context && _contexts.TryGetValue(context, out var contextRealm) ? contextRealm : this;
            _creationRealms.GetValue(document, documentRealm._creationRealmFactory);
            return documentRealm;
        }
        var realm = node.OwnerDocument is { } owner ? RealmOfDocument(owner) : this;
        return _creationRealms.GetValue(node, realm._creationRealmFactory);
    }

    internal DomRealm CreationRealmOf(Attr attribute)
    {
        if (_creationRealms.TryGetValue(attribute, out var known))
        {
            return known;
        }
        var realm = RealmOfDocument(attribute.OwnerDocument);
        return _creationRealms.GetValue(attribute, _ => realm);
    }

    /// <summary>Records a new or about-to-be-adopted subtree, including non-light-tree descendants.</summary>
    internal void RecordSubtree(Node root)
        => RecordSubtree(root, NativeReadCheckpoint, CancellationToken);

    internal void RecordSubtree(Node root, Action<int>? checkpoint, CancellationToken cancellationToken)
    {
        var work = new DomReadWork(checkpoint, cancellationToken);
        work.Check();
        var pending = new Stack<Node>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            work.Step();
            CreationRealmOf(node);
            for (var child = node.FirstChild; child is not null; child = child.NextSibling)
            {
                work.Step();
                pending.Push(child);
            }
            if (node is Element element)
            {
                for (uint i = 0; i < (uint) element.AttributeCount; i++)
                {
                    work.Step();
                    var attribute = element.GetAttributeAt(i)!;
                    if (!_creationRealms.TryGetValue(attribute, out _))
                    {
                        // A new attribute uses the current document, even when its element was adopted
                        // from another realm. Previously recorded attributes keep their original brand.
                        var realm = node.OwnerDocument is { } owner ? RealmOfDocument(owner) : this;
                        _creationRealms.GetValue(attribute, realm._creationRealmFactory);
                    }
                }
                if (element.AttachedShadowRoot is { } shadow)
                {
                    pending.Push(shadow);
                }
            }
            if (node is Element { TemplateContent: { } content })
            {
                pending.Push(content);
            }
        }
        work.Check();
    }

    /// <summary>
    /// The interface's prototype object in this engine, created on first use along with every prototype above
    /// it — which is what makes <c>Object.getPrototypeOf(HTMLDivElement.prototype) === HTMLElement.prototype</c>
    /// hold however the two were first reached.
    /// </summary>
    internal ObjectInstance PrototypeOf(DomInterfaceDefinition definition)
    {
        var existing = _prototypes[definition.Index];
        if (existing is not null)
        {
            return existing;
        }
        if (ReferenceEquals(definition, DomInterfaces.DOMStringList))
        {
            var shared = OwningRealm.Intrinsics.DomStringList.PrototypeObject;
            shared.EnsureInitialized();
            CaptureLengthAccessor(definition, shared);
            return _prototypes[definition.Index] = shared;
        }

        var parent = definition.Parent is { } p
            ? PrototypeOf(p)
            : definition.RootsAtEventTarget
                ? OwningRealm.Intrinsics.EventTarget.PrototypeObject
                : OwningRealm.Intrinsics.Object.PrototypeObject;

        using var scope = new RealmScope(Engine, OwningRealm);
        var prototype = definition.Shape.Instantiate(Engine, parent);
        JsObjectShape.SetHostState(prototype, this);

        // Published before the interface object is built, because that object's own constructor asks for this
        // prototype: the two are mutually referential — `C.prototype.constructor === C` — and one of the two
        // has to be visible half-built. The prototype is the safe half, since nothing reads a member of it
        // during the interface object's construction.
        _prototypes[definition.Index] = prototype;

        var interfaceObject = _interfaceObjects[definition.Index];
        if (interfaceObject is null)
        {
            interfaceObject = new DomInterfaceObject(this, definition);
            _interfaceObjects[definition.Index] = interfaceObject;
        }

        // The per-realm `constructor` slot, filled with the sanctioned in-place slot replacement: the name is
        // declared by the shape, so a shaped object never falls back to a dictionary for it and the prototype
        // stays in shared-layout mode. Anything else here — Set, or DefineOwnProperty with a fresh descriptor
        // under a name the shape did not declare — would cost the shape, and with it the inline caching the
        // whole design exists for.
        prototype.DefineOwnPropertyUnchecked(
            "constructor",
            new PropertyDescriptor(interfaceObject, PropertyFlag.NonEnumerable));

        CaptureLengthAccessor(definition, prototype);

        return prototype;
    }

    /// <summary>
    /// Records the <c>length</c> getter a collection interface's prototype was created with, which is what
    /// <see cref="DomCollectionBase.PristineLengthGetter"/> answers and the engine's length lane compares
    /// against.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It has to be taken <b>here</b>, while the prototype is exactly what the shape declared. Reading it
    /// later would capture whatever a page had already put there, and the lane would then treat a tampered
    /// accessor as the pristine one. Materializing the accessor pair costs one <c>ClrFunction</c> per
    /// collection prototype per engine and does not move <c>_propertiesVersion</c>, which is what the lane's
    /// guard is measured against.
    /// </para>
    /// <para>
    /// Only the two collection wrapper kinds are asked, because only those are <c>ArrayLikeObject</c>s. A
    /// node that merely carries an indexed getter — <c>form</c>, <c>select</c> — is a
    /// <c>DomIndexedNodeObject</c> and reads its <c>length</c> the ordinary way.
    /// </para>
    /// </remarks>
    private void CaptureLengthAccessor(DomInterfaceDefinition definition, ObjectInstance prototype)
    {
        if (definition.WrapperKind is not (DomWrapperKind.Collection or DomWrapperKind.HtmlCollection))
        {
            return;
        }

        _pristineLengthGetters[definition.Index] = prototype.GetOwnProperty("length").Get as ObjectInstance;
    }

    /// <summary>
    /// The <c>length</c> getter <paramref name="definition"/>'s prototype was created with in this engine, or
    /// <see langword="null"/> when the interface declares none.
    /// </summary>
    internal ObjectInstance? PristineLengthGetterOf(DomInterfaceDefinition definition)
        => _pristineLengthGetters[definition.Index];

    /// <summary>
    /// The interface prototype when it has already been created, without making a page that never reached
    /// the interface pay for it. Conditional installers use this when taking a member away again.
    /// </summary>
    internal ObjectInstance? ExistingPrototypeOf(DomInterfaceDefinition definition)
        => _prototypes[definition.Index];

    /// <summary>
    /// The interface object — the global <c>HTMLDivElement</c> — in this engine, created on first use.
    /// </summary>
    /// <remarks>
    /// Routed through <see cref="PrototypeOf"/> rather than creating one here, because the two are built
    /// together and creating one from each side would produce two.
    /// </remarks>
    internal ObjectInstance InterfaceObjectOf(DomInterfaceDefinition definition)
    {
        PrototypeOf(definition);
        if (ReferenceEquals(definition, DomInterfaces.DOMStringList)) return OwningRealm.Intrinsics.DomStringList;
        return _interfaceObjects[definition.Index]!;
    }

    /// <summary>
    /// Projects a native DOM object into script, giving back the wrapper it already has when it has one.
    /// </summary>
    /// <remarks>
    /// This is the general entry, reached when a value arrives from outside a generated member — a host
    /// handing over a document, or a member whose declared type is a base of what it returned. A generated
    /// member whose declared return type is already precise calls a typed overload instead. An explicit
    /// definition selects a <c>DomReturnType</c> projection when the object implements multiple IDL interfaces.
    /// </remarks>
    internal JsValue Wrap(object? value, DomInterfaceDefinition? definition = null)
    {
        if (value is null)
        {
            return JsValue.Null;
        }

        if (_wrappers.TryGetValue(value, out var cached))
        {
            return cached;
        }

        if (value is Styling.NativeCssStyleSetList sets)
        {
            return Cache(sets, new WebApi.IndexedDb.JsDomStringList(Engine, OwningRealm,
                () => sets.Read(Styling.NativeCssBindings.Work(this))));
        }

        if (value is Attr attribute)
        {
            var attributeRealm = CreationRealmOf(attribute);
            return Cache(attribute, new DomNodeObject(attributeRealm, DomInterfaces.Attr, attribute));
        }

        definition ??= value is Node node
            ? DomTypeMap.For(node)
            : DomTypeMap.For(value.GetType());
        if (definition is null)
        {
            Throw.TypeError(
                OwningRealm,
                "'" + value.GetType().FullName + "' implements no interface the DOM bindings were generated from.");
        }

        var realm = value is Node createdNode ? CreationRealmOf(createdNode) : this;
        return Cache(value, realm.Create(definition!, value));
    }

    /// <summary>Projects a node, which is what most generated members return.</summary>
    internal JsValue WrapNodeValue(Node? node) => node is null ? JsValue.Null : WrapNode(node);

    private Action<int>? _nativeReadCheckpoint;
    // Trusted host-only checks. Native read work owns polling and never retains this callback. It is polled as
    // often as the cascade's checkpoint — at every element a selector visits — so it shares that cadence: the
    // exact constraints on every poll, the observation-only ones (a clock read, a token) every 64 polls.
    internal Action<int> NativeReadCheckpoint => _nativeReadCheckpoint ??= units =>
    {
        CssCheckpoint();

        // Cancellation is the one observation a native read reports at once, as the engine's own exception, even
        // when a host's constraint cancelled during this very poll: the token is cheap to read, the clock is not.
        _ = CancellationToken;
        _cancellation?.Check();
    };

    /// <summary>
    /// The selectors <c>matches</c>, <c>closest</c> and the query methods compiled, by their text; see
    /// <see cref="DomSelectors.Compile"/>.
    /// </summary>
    internal Dictionary<string, Jint.HtmlParser.Css.Selectors.CompiledSelector>? CompiledSelectors;

    private Action? _cssCheckpoint;
    private int _cssChecks;

    /// <summary>
    /// The engine's constraints as the native cascade's host checkpoint, on the interpreter's own partition.
    /// </summary>
    /// <remarks>
    /// The native cascade polls its host at every rule, sheet and name it visits, around a hundred thousand
    /// times for one automation click. Constraints whose call frequency is observable (the engine's exact
    /// partition: a host's own, a memory limit) are checked on every poll, as the interpreter checks them on
    /// every statement. The observation-only ones (the turn's deadline, whose check is a clock read, and
    /// cancellation) ride a cadence of 64 polls shared by every query of the realm, as they ride the
    /// interpreter's amortized cadence.
    /// </remarks>
    internal Action CssCheckpoint => _cssCheckpoint ??= () =>
    {
        if ((_cssChecks++ & 63) == 0)
        {
            Engine.Constraints.Check();
            return;
        }

        foreach (var constraint in Engine._exactConstraints)
        {
            constraint.Check();
        }
    };

    private Jint.Constraints.CancellationConstraint? _cancellation;
    private bool _cancellationFound;

    // An engine's constraints are fixed when it is built, so the lookup is made once.
    internal CancellationToken CancellationToken
    {
        get
        {
            if (!_cancellationFound)
            {
                _cancellation = Engine.Constraints.Find<Jint.Constraints.CancellationConstraint>();
                _cancellationFound = true;
            }

            return _cancellation?.Token ?? default;
        }
    }

    private Jint.Browser.Geometry.GeometryRealm? _geometry;

    /// <summary>This realm's Geometry Interfaces, built the first time anything reaches one.</summary>
    internal Jint.Browser.Geometry.GeometryRealm Geometry => _geometry ??= new Jint.Browser.Geometry.GeometryRealm(this);

    private Canvas.CanvasRealm? _canvas;
    internal Canvas.CanvasRealm Canvas => _canvas ??= new Canvas.CanvasRealm(this);

    private Svg.SvgRealm? _svg;
    internal Svg.SvgRealm Svg => _svg ??= new Svg.SvgRealm(this);

    private Jint.Browser.Fonts.FontRealm? _fonts;

    /// <summary>This realm's CSS Font Loading interfaces and document font sets, built the first time anything reaches one.</summary>
    internal Jint.Browser.Fonts.FontRealm Fonts => _fonts ??= new Jint.Browser.Fonts.FontRealm(this);

    private Cookies.CookieRealm? _cookies;

    internal Cookies.CookieRealm Cookies => _cookies ??= new Cookies.CookieRealm(this);

    private Jint.Browser.Navigation.NavigationRealm? _navigation;
    internal Jint.Browser.Navigation.NavigationRealm Navigation => _navigation ??= new Jint.Browser.Navigation.NavigationRealm(this);
    internal Jint.Browser.Navigation.JsNavigation? ExistingNavigation => _navigation?.ExistingWindow;

    private Jint.Browser.Animations.AnimationRealm? _animations;

    /// <summary>This realm's Web Animations interfaces and document timelines, created only on demand.</summary>
    internal Jint.Browser.Animations.AnimationRealm Animations => _animations ??= new Jint.Browser.Animations.AnimationRealm(this);

    internal JsValue WrapIdentity(DomNodeIdentity? identity)
        => identity is not { } value ? JsValue.Null
            : value.Attribute is { } attribute ? Wrap(attribute) : WrapNodeValue(value.Node);

    /// <summary>Projects a node, giving back the one wrapper it has for the life of this engine.</summary>
    internal DomNodeObject WrapNode(Node node)
    {
        if (_wrappers.TryGetValue(node, out var cached))
        {
            return (DomNodeObject) cached;
        }

        var definition = DomTypeMap.For(node);
        return (DomNodeObject) Cache(node, CreationRealmOf(node).NewNode(definition, node));
    }

    /// <summary>
    /// The node wrapper an interface asks for: a plain one, or one carrying the interface's indexed and named
    /// property projection (<c>form[0]</c>, <c>form.username</c>, <c>select[0]</c>). Both are node wrappers,
    /// because a node's wrapper is what the engine's tree-dispatch lane keys on.
    /// </summary>
    private DomNodeObject NewNode(DomInterfaceDefinition definition, Node node)
        => definition.WrapperKind == DomWrapperKind.IndexedNode && definition.CollectionAccessor is { } accessor
            ? new DomIndexedNodeObject(this, definition, node, accessor)
            : new DomNodeObject(this, definition, node);

    /// <summary>
    /// Projects an <c>IHtmlCollection&lt;T&gt;</c>, whose element type the calling generated member knows.
    /// </summary>
    internal JsValue WrapCollection<T>(DomHtmlCollection<T>? collection) where T : Node
    {
        if (collection is null)
        {
            return JsValue.Null;
        }

        if (_wrappers.TryGetValue(collection, out var cached))
        {
            return cached;
        }

        var definition = DomTypeMap.For(collection.GetType());

        // document.all is the one collection whose own interface decides the wrapper: HTML gives it a named
        // lookup, an item(), a legacy caller and an internal slot no HTMLCollection has, and it arrives here
        // because the generated Document.all getter's declared return type is IHtmlCollection<Element>.
        if (definition?.WrapperKind == DomWrapperKind.HtmlAllCollection && collection is DomHtmlCollection<Element> all)
        {
            return Cache(collection, new DomHtmlAllCollectionObject(this, definition, all));
        }

        if (definition?.WrapperKind != DomWrapperKind.HtmlCollection)
        {
            definition = DomInterfaces.HTMLCollection;
        }

        return Cache(collection, new DomHtmlCollectionObject<T>(this, definition, collection));
    }

    /// <summary>
    /// Projects the <b>static</b> <c>NodeList</c> a selector match produced, as
    /// <a href="https://dom.spec.whatwg.org/#dom-parentnode-queryselectorall">DOM §4.2.6</a> defines it:
    /// "the static result of running scope-match a selectors string".
    /// </summary>
    /// <remarks>
    /// <para>
    /// The snapshot is the binding's own (<see cref="DomStaticNodeList"/>) and preserves its native node identities, because
    /// nothing about an <c>NodeList</c> says whether it is live and the wrapper keeps one element
    /// wrapper per index. It is cached like every other wrapper, so <c>Hooks.WrapperCreated</c> fires once
    /// for it; the snapshot is new on every call, which keeps
    /// <c>el.querySelectorAll('x') !== el.querySelectorAll('x')</c> — DOM's answer, and the one the binding
    /// already gave.
    /// </para>
    /// <para>
    /// The wrapper is the ordinary <see cref="DomCollectionObject"/> every other <c>NodeList</c> gets, and
    /// deliberately so: the memo is a branch inside that one class rather than a second
    /// <c>ArrayLikeObject</c> beside it, so the live <c>NodeList</c>s and this one go on sharing the class
    /// the interpreter's array-like read lane devirtualizes. <see cref="DomCollectionObject"/> records why
    /// that is a contract rather than a preference.
    /// </para>
    /// </remarks>
    internal JsValue WrapStaticNodeList(Element[] matches)
    {
        var snapshot = new DomStaticNodeList(matches);
        return Cache(snapshot, new DomCollectionObject(this, DomInterfaces.NodeList, snapshot, DomAccessorNodeList.Instance));
    }

    /// <summary>Projects the live <c>NodeList</c> of labels associated with a labelable element.</summary>
    internal JsValue WrapLabels(Element control)
        => Wrap(DomLabelNodeList.Of(control), DomInterfaces.NodeList);

    /// <summary>Projects an element's <c>dataset</c> through HTML's name conversion algorithms.</summary>
    private readonly ConditionalWeakTable<Element, DomStringMapAdapter> _datasets = new();

    internal JsValue WrapStringMap(Element element)
    {
        var map = _datasets.GetValue(element, owner => new DomStringMapAdapter(this, owner));
        if (_wrappers.TryGetValue(map, out var cached))
        {
            return cached;
        }
        return Cache(map, new DomNamedMapObject(this, DomInterfaces.DOMStringMap, map, DomAccessorDOMStringMap.Instance));
    }

    private ObjectInstance Create(DomInterfaceDefinition definition, object value)
    {
        if (definition.WrapperKind is DomWrapperKind.Node or DomWrapperKind.IndexedNode)
        {
            return NewNode(definition, (Node) value);
        }

        if (definition.WrapperKind == DomWrapperKind.HtmlAllCollection)
        {
            return value is DomHtmlCollection<Element> all
                ? new DomHtmlAllCollectionObject(this, definition, all)
                : Unsupported(value, "is projected as HTMLAllCollection but is not an IHtmlAllCollection");
        }

        if (definition.WrapperKind == DomWrapperKind.HtmlCollection)
        {
            return DomTypeMap.WrapHtmlCollection(this, definition, value)
                ?? Unsupported(value, "is an HTMLCollection over an element type the bindings never saw in a member signature");
        }

        var accessor = definition.CollectionAccessor;
        if (accessor is null)
        {
            return new DomObject(this, definition, value);
        }

        return definition.WrapperKind == DomWrapperKind.NamedMap
            ? new DomNamedMapObject(this, definition, value, accessor)
            : new DomCollectionObject(this, definition, value, accessor);
    }

    private ObjectInstance Unsupported(object value, string what)
    {
        Throw.TypeError(OwningRealm, "'" + value.GetType().FullName + "' " + what + ".");
        return null!;
    }

    private ObjectInstance Cache(object key, ObjectInstance wrapper)
    {
        // GetValue rather than Add: two wrappers for one object can only be built by a re-entrant member, and
        // the table is what decides which one wins, so identity is never split.
        var cached = _wrappers.GetValue(key, _ => wrapper);

        // Only the wrapper that won the race is decorated, and only once, because the table is what decides
        // which one exists at all.
        if (!ReferenceEquals(cached, wrapper))
        {
            return cached;
        }

        Hooks.WrapperCreated((wrapper as IDomWrapper)?.DomRealm ?? this, key, wrapper);

        if (wrapper is DomNodeObject)
        {
            // Counted after the table took it, and the throw is after the count, so a script catching the
            // RangeError and asking again is refused again rather than charged again — and the node it asked
            // for keeps the one wrapper it now has.
            _principal._nodes++;

            if (MaxNodes > 0 && NodeCount > MaxNodes)
            {
                Throw.RangeError(
                    OwningRealm,
                    "The document has reached the " + MaxNodes.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + "-node limit this browser was configured with.");
            }
        }

        return cached;
    }
}
