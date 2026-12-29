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
/// <para>
/// <b>The exception, where the table would cost too much.</b> A page reads <c>childNodes</c>, <c>children</c>,
/// <c>attributes</c> and <c>classList</c> on most of the nodes it touches, and every table entry is a GC
/// dependent handle. Those views live on their node (<see cref="DomNodeViews"/>), and when
/// <see cref="CanUseNodeHostSlots"/> says this engine owns its nodes the wrapper lives on the view
/// (<see cref="IDomWrapperSlot"/>), exactly as a node's own wrapper lives on the node. Identity is the same
/// either way; only where the single answer is kept differs.
/// </para>
/// </remarks>
internal sealed class DomRealm
{
    private readonly ObjectInstance?[] _prototypes;
    private readonly DomInterfaceObject?[] _interfaceObjects;
    private readonly ObjectInstance?[] _pristineLengthGetters;
    private ConditionalWeakTable<object, ObjectInstance>? _wrappers;
    private readonly DomRealm _principal;
    private ConditionalWeakTable<object, DomRealm>? _creationRealms;
    private ConditionalWeakTable<object, DomRealm>.CreateValueCallback? _creationRealmFactory;
    private ConditionalWeakTable<DomBrowsingContext, DomRealm>? _contexts;
    private ConditionalWeakTable<Document, Views.CssCascade.Traversal>? _cssTraversals;
    private ConditionalWeakTable<Element, AriaElementReflection.Cache>? _ariaCaches;
    private ConditionalWeakTable<HtmlParser.Css.Model.CssLayerStatementRule, ObjectInstance>? _cssLayerNames;
    private Dictionary<string, JsString>? _htmlUppercasedTagNames;
    private int _nodes;
    private DomHostHooks _hooks = DomHostHooks.Default;
    private int _maxNodes;
    private bool _scriptingEnabled = true;
    private bool _canUseNodeHostSlots;

    private ConditionalWeakTable<object, ObjectInstance> Wrappers => _principal._wrappers ??= new();
    private ConditionalWeakTable<object, DomRealm> CreationRealms => _principal._creationRealms ??= new();
    private ConditionalWeakTable<DomBrowsingContext, DomRealm> Contexts => _principal._contexts ??= new();
    internal ConditionalWeakTable<Document, Views.CssCascade.Traversal> CssTraversals => _principal._cssTraversals ??= new();
    private ConditionalWeakTable<object, DomRealm>.CreateValueCallback CreationRealmFactory => _creationRealmFactory ??= EstablishCreationRealm;

    private DomRealm(Engine engine, Realm? realm = null, DomRealm? principal = null)
    {
        Engine = engine;
        OwningRealm = realm ?? engine._mainRealm;
        _principal = principal ?? this;
        if (principal is null)
        {
            engine.Disposed += OnEngineDisposed;
        }
        // The manual interfaces continue the generated ones' indices, so the two together stay one dense
        // array; DomManualInterfaces says why there are any.
        var interfaceCount = DomInterfaces.All.Length + DomManualInterfaces.All.Length;
        _prototypes = new ObjectInstance?[interfaceCount];
        _interfaceObjects = new DomInterfaceObject?[interfaceCount];
        _pristineLengthGetters = new ObjectInstance?[interfaceCount];
    }

    private void OnEngineDisposed(object? sender, EventArgs e) => Release();

    private void Release()
    {
        _wrappers?.Clear();
        _creationRealms?.Clear();
        _contexts?.Clear();
        _cssTraversals?.Clear();
        if (Document is { } document)
        {
            if (ReferenceEquals(document._browserCreationRealm, this))
            {
                document._browserCreationRealm = null;
            }
            if (document._browserWrapper is DomNodeObject wrapper && ReferenceEquals(wrapper.DomRealm._principal, _principal))
            {
                document._browserWrapper = null;
            }
            if (DomNodeViews.Existing(document) is { } views)
            {
                // The views hold no engine, but the wrappers a page runtime stored on them do.
                ReleaseViewWrapper(views.ChildNodes);
                ReleaseViewWrapper(views.Children);
            }
            document._browserCssTraversal = null;
        }
        Document = null;
        Engine._browserDomRealm = null;
        Engine._browserPageRuntime = null;
    }

    private void ReleaseViewWrapper(IDomWrapperSlot? view)
    {
        if (view?.Wrapper is IDomWrapper wrapper && ReferenceEquals(wrapper.DomRealm._principal, _principal))
        {
            view.Wrapper = null;
        }
    }

    /// <summary>The engine every object in this realm belongs to.</summary>
    internal Engine Engine { get; }

    /// <summary>
    /// Whether this engine exclusively owns its native DOM nodes (true for <see cref="Page"/> runtimes, false
    /// for standalone <see cref="DomBindings"/> where a host may retain a <see cref="Document"/> past engine
    /// disposal). When false, node-to-wrapper/realm associations stay in <see cref="ConditionalWeakTable{TKey,TValue}"/>s
    /// owned by this realm so a retained native node can never keep a disposed engine alive.
    /// </summary>
    internal bool CanUseNodeHostSlots { get => _principal._canUseNodeHostSlots; set => _principal._canUseNodeHostSlots = value; }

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
    internal AriaElementReflection.Cache AriaCacheFor(Element element) => (_ariaCaches ??= new()).GetOrCreateValue(element);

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
    internal static DomRealm Of(Engine engine)
    {
        if (engine._browserDomRealm is DomRealm realm)
        {
            return realm;
        }
        realm = new DomRealm(engine);
        engine._browserDomRealm = realm;
        return realm;
    }

    /// <summary>Constructor/prototype state in a fully initialized same-engine realm.</summary>
    internal static DomRealm Of(Engine engine, Realm realm)
    {
        Validate(engine, realm);
        if (ReferenceEquals(realm, engine._mainRealm))
        {
            return Of(engine);
        }
        if (realm._browserDomRealm is DomRealm secondary)
        {
            return secondary;
        }
        secondary = new DomRealm(engine, realm, Of(engine));
        realm._browserDomRealm = secondary;
        return secondary;
    }

    /// <summary>The binding state <paramref name="realm"/> already has, or null; unlike <see cref="Of(Engine, Realm)"/> it creates none.</summary>
    internal DomRealm? Find(Realm realm)
        => ReferenceEquals(realm, Engine._mainRealm) ? _principal
            : realm._browserDomRealm is DomRealm dom && ReferenceEquals(dom._principal, _principal) ? dom : null;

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
        if (_principal._contexts is { } contexts && contexts.TryGetValue(context, out var existing) && !ReferenceEquals(existing, this))
        {
            throw new ArgumentException("The browsing context already belongs to another realm.", nameof(context));
        }
        Contexts.GetValue(context, _ => this);
    }

    internal void AssociateDocument(Document document, bool associatedGlobal = false)
    {
        var associated = TryGetNodeCreationRealm(document, out var existing);
        if (associated && !ReferenceEquals(existing, this))
        {
            throw new ArgumentException("The document already belongs to another realm.", nameof(document));
        }
        if (DomBrowsingContext.Of(document) is { } context)
        {
            AssociateContext(context);
        }
        RecordNodeCreationRealm(document, this);
        // The document belongs to this realm from here on, so the realm names it before the walk below: a limit can stop
        // the walk, and a node that it did not reach has the realm of its document.
        if (associatedGlobal)
        {
            if (Document is null)
            {
                CreationUrl = DomDocumentState.Of(document).Url;
            }
            Document = document;
        }
        if (!associated)
        {
            RecordSubtree(document);
        }
    }

    /// <summary>Associates a newly opened window document while retaining old documents' creation brands.</summary>
    internal void AssociateWindowDocument(Document document)
    {
        if (DomBrowsingContext.Of(document) is { } context)
        {
            _principal._contexts?.Remove(context);
        }
        AssociateDocument(document, associatedGlobal: true);
    }

    /// <summary>Gives the window of a frame's first <c>about:blank</c> to the document that replaces it.</summary>
    internal void ReplaceWindowDocument(Document document)
    {
        // Without a document the creation URL is taken again. HTML keeps about:blank there, but the cookie store reads its host
        // from it, and the one of a window must not depend on whether a script saw the window before its document came.
        Document = null;
        ReadyState = DomDocumentState.Of(document).ReadyState;
        LoadCompleted = false;
        DomContentLoaded = false;
        CurrentScript = null;
        AssociateWindowDocument(document);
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
        if (document.ExistingTemplateContentsOwnerDocument is { } inert && !TryGetNodeCreationRealm(inert, out _))
            RecordNodeCreationRealm(inert, RealmOfDocument(document));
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryGetNodeCreationRealm(Node node, out DomRealm? realm)
    {
        if (_principal._canUseNodeHostSlots && node._browserCreationRealm is DomRealm cached && ReferenceEquals(cached._principal, _principal))
        {
            realm = cached;
            return true;
        }
        if (_principal._creationRealms is { } realms)
        {
            return realms.TryGetValue(node, out realm);
        }
        realm = null;
        return false;
    }

    private DomRealm RecordNodeCreationRealm(Node node, DomRealm target)
    {
        if (_principal._canUseNodeHostSlots)
        {
            if (node._browserCreationRealm is DomRealm existing && ReferenceEquals(existing._principal, _principal))
            {
                return existing;
            }
            if (node._browserCreationRealm is null)
            {
                target.EstablishCreationRealm(node);
                node._browserCreationRealm = target;
                return target;
            }
        }
        return CreationRealms.GetValue(node, target.CreationRealmFactory);
    }

    internal bool TryGetDocumentRealm(Document document, out DomRealm? realm)
        => TryGetNodeCreationRealm(document, out realm);

    internal DomRealm RealmOfDocument(Document document)
    {
        if (TryGetNodeCreationRealm(document, out var realm))
        {
            return realm!;
        }
        realm = DomBrowsingContext.Of(document) is { } context && _principal._contexts is { } contexts && contexts.TryGetValue(context, out var contextRealm) ? contextRealm : this;
        return RecordNodeCreationRealm(document, realm);
    }

    // https://dom.spec.whatwg.org/#concept-create-node: a node retains its creation realm through
    // adoption. The owner is consulted only at the creation/adoption boundary, never for a known node.
    internal DomRealm CreationRealmOf(Node node)
    {
        if (TryGetNodeCreationRealm(node, out var known))
        {
            return known!;
        }
        if (node is Document document)
        {
            var documentRealm = DomBrowsingContext.Of(document) is { } context && _principal._contexts is { } contexts && contexts.TryGetValue(context, out var contextRealm) ? contextRealm : this;
            return RecordNodeCreationRealm(document, documentRealm);
        }
        var realm = node.OwnerDocument is { } owner ? RealmOfDocument(owner) : this;
        return RecordNodeCreationRealm(node, realm);
    }

    internal DomRealm CreationRealmOf(Attr attribute)
    {
        if (_principal._creationRealms is { } realms && realms.TryGetValue(attribute, out var known))
        {
            return known;
        }
        var realm = RealmOfDocument(attribute.OwnerDocument);
        return CreationRealms.GetValue(attribute, _ => realm);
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
                    if (_principal._creationRealms is null || !_principal._creationRealms.TryGetValue(attribute, out _))
                    {
                        // A new attribute uses the current document, even when its element was adopted
                        // from another realm. Previously recorded attributes keep their original brand.
                        var realm = node.OwnerDocument is { } owner ? RealmOfDocument(owner) : this;
                        CreationRealms.GetValue(attribute, realm.CreationRealmFactory);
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

        _pristineLengthGetters[definition.Index] = LengthGetterOf(prototype);
    }

    /// <summary>
    /// The <c>length</c> getter that <paramref name="prototype"/> has now, or <see langword="null"/>. Asked when the
    /// prototype has just been created, because a page can replace it afterwards.
    /// </summary>
    internal static ObjectInstance? LengthGetterOf(ObjectInstance prototype)
        => prototype.GetOwnProperty("length").Get as ObjectInstance;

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

        if (value is Node fastNode)
        {
            if (_principal._canUseNodeHostSlots && fastNode._browserWrapper is DomNodeObject fastCached && ReferenceEquals(fastCached.DomRealm._principal, _principal))
            {
                return fastCached;
            }
            if (_principal._wrappers is { } nodeWrappers && nodeWrappers.TryGetValue(fastNode, out var nodeCached))
            {
                return nodeCached;
            }
            definition ??= DomTypeMap.For(fastNode);
            return Cache(fastNode, CreationRealmOf(fastNode).Create(definition!, fastNode));
        }

        if (_principal._canUseNodeHostSlots && value is IDomWrapperSlot view && TryGetViewWrapper(view, out var viewWrapper))
        {
            return viewWrapper;
        }

        if (_principal._wrappers is { } wrappers && wrappers.TryGetValue(value, out var cached))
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
    // exact constraints on every poll, the observation-only ones (a clock read, a token) amortized.
    internal Action<int> NativeReadCheckpoint => _nativeReadCheckpoint ??= CreateNativeReadCheckpoint();

    private Action<int> CreateNativeReadCheckpoint()
    {
        var css = CssCheckpoint;
        var token = CancellationToken;
        var cancellation = _cancellation;
        if (cancellation is null)
        {
            return _ => css();
        }

        return _ =>
        {
            css();
            if (token.IsCancellationRequested)
            {
                cancellation.Check();
            }
        };
    }

    private Action? _nativeCheckpoint;

    /// <summary>Zero-argument form of <see cref="NativeReadCheckpoint"/> for native selector matching.</summary>
    internal Action NativeCheckpoint => _nativeCheckpoint ??= CreateNativeCheckpoint();

    private Action CreateNativeCheckpoint()
    {
        var css = CssCheckpoint;
        var token = CancellationToken;
        var cancellation = _cancellation;
        if (cancellation is null)
        {
            return css;
        }

        return () =>
        {
            css();
            if (token.IsCancellationRequested)
            {
                cancellation.Check();
            }
        };
    }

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
    internal Action CssCheckpoint => _cssCheckpoint ??= CreateCssCheckpoint();

    private Action CreateCssCheckpoint()
    {
        var constraints = Engine.Constraints;
        var exact = Engine._exactConstraints;
        if (exact.Length == 0)
        {
            return () =>
            {
                if ((_cssChecks++ & 255) == 0)
                {
                    constraints.Check();
                }
            };
        }

        return () =>
        {
            if ((_cssChecks++ & 63) == 0)
            {
                constraints.Check();
                return;
            }

            foreach (var constraint in exact)
            {
                constraint.Check();
            }
        };
    }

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
        if (_principal._canUseNodeHostSlots && node._browserWrapper is DomNodeObject fastCached && ReferenceEquals(fastCached.DomRealm._principal, _principal))
        {
            return fastCached;
        }

        if (_principal._wrappers is { } wrappers && wrappers.TryGetValue(node, out var cached))
        {
            return (DomNodeObject) cached;
        }

        var definition = DomTypeMap.For(node);
        return (DomNodeObject) Cache(node, CreationRealmOf(node).NewNode(definition, node));
    }

    /// <summary>
    /// The node wrapper an interface asks for: a plain one, or one carrying the interface's indexed and named
    /// property projection (<c>form[0]</c>, <c>form.username</c>, <c>select[0]</c>, <c>document.login</c>). Both are node
    /// wrappers, because a node's wrapper is what the engine's tree-dispatch lane keys on.
    /// </summary>
    private DomNodeObject NewNode(DomInterfaceDefinition definition, Node node)
    {
        if (definition.WrapperKind != DomWrapperKind.IndexedNode || definition.CollectionAccessor is not { } accessor)
        {
            return new DomNodeObject(this, definition, node);
        }

        var wrapper = new DomIndexedNodeObject(this, definition, node, accessor);
        if (node is Document) DomDocumentMembers.DefineLocation(this, wrapper);
        return wrapper;
    }

    /// <summary>The <c>location</c> of this realm's documents, made with the first of them.</summary>
    internal PropertyDescriptor? DocumentLocation;

    /// <summary>
    /// Projects an <c>IHtmlCollection&lt;T&gt;</c>, whose element type the calling generated member knows.
    /// </summary>
    internal JsValue WrapCollection<T>(DomHtmlCollection<T>? collection) where T : Node
    {
        if (collection is null)
        {
            return JsValue.Null;
        }

        // Cast through object: the generic argument is open here, and only the one sealed class can be a slot.
        if (_principal._canUseNodeHostSlots && (object) collection is DomChildHtmlCollection children && TryGetViewWrapper(children, out var childrenWrapper))
        {
            return childrenWrapper;
        }

        if (_principal._wrappers is { } wrappers && wrappers.TryGetValue(collection, out var cached))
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
    private ConditionalWeakTable<Element, DomStringMapAdapter>? _datasets;
    private ConditionalWeakTable<Element, DomStringMapAdapter>.CreateValueCallback? _datasetFactory;

    internal JsValue WrapStringMap(Element element)
    {
        var map = (_datasets ??= new()).GetValue(element, _datasetFactory ??= (owner => new DomStringMapAdapter(this, owner)));
        if (map.Wrapper is { } cached)
        {
            return cached;
        }

        var wrapper = new DomNamedMapObject(this, DomInterfaces.DOMStringMap, map, DomAccessorDOMStringMap.Instance);
        map.Wrapper = wrapper;
        return Cache(map, wrapper);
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

    /// <summary>
    /// The wrapper a view carries on itself, when it is this engine's. A wrapper another engine stored is never
    /// returned, as for <c>Node._browserWrapper</c>: that engine owns the node, and this one falls back to its
    /// own table.
    /// </summary>
    private bool TryGetViewWrapper(IDomWrapperSlot view, out ObjectInstance wrapper)
    {
        if (view.Wrapper is { } stored && stored is IDomWrapper dom && ReferenceEquals(dom.DomRealm._principal, _principal))
        {
            wrapper = stored;
            return true;
        }

        wrapper = null!;
        return false;
    }

    private ObjectInstance Cache(object key, ObjectInstance wrapper)
    {
        ObjectInstance cached;
        if (_principal._canUseNodeHostSlots && key is Node node && wrapper is DomNodeObject nodeWrapper && node._browserWrapper is null)
        {
            node._browserWrapper = nodeWrapper;
            cached = nodeWrapper;
        }
        else if (_principal._canUseNodeHostSlots && key is IDomWrapperSlot view && view.Wrapper is null)
        {
            // A node's own view keeps its wrapper the same way a node does, and for the same reason: no table
            // entry, and the wrapper dies with the node that owns the view.
            view.Wrapper = wrapper;
            cached = wrapper;
        }
        else
        {
            // GetValue rather than Add: two wrappers for one object can only be built by a re-entrant member, and
            // the table is what decides which one wins, so identity is never split.
            cached = Wrappers.GetValue(key, _ => wrapper);

            // Only the wrapper that won the race is decorated, and only once, because the table is what decides
            // which one exists at all.
            if (!ReferenceEquals(cached, wrapper))
            {
                return cached;
            }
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
