using System.Runtime.CompilerServices;
using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Browser.Runtime;
using Jint.Native;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.WebApi.DomException;

namespace Jint.Browser.CustomElements;

/// <summary>
/// <a href="https://html.spec.whatwg.org/multipage/custom-elements.html#customelementregistry">The
/// <c>CustomElementRegistry</c></a> a document reaches as <c>window.customElements</c>: the definitions, the
/// <c>whenDefined</c> promises, and the reaction lane that runs a definition's callbacks.
/// </summary>
/// <remarks>
/// <para>
/// <b>One registry per document, which here is one per engine</b>, because a navigation builds a new engine:
/// a definition does not survive a navigation, which is what a browser does too.
/// </para>
/// <para>
/// Native elements carry HTML custom-element state and registry identity. Browser's weak side table
/// holds script definitions, callbacks and reaction records without retaining otherwise unreachable nodes.
/// </para>
/// </remarks>
internal sealed partial class CustomElementRegistry : ObjectInstance
{
    private readonly PageRuntime _runtime;
    private readonly Dictionary<string, CustomElementDefinition> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<ObjectInstance, CustomElementDefinition> _byConstructor = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, PromiseCapability> _whenDefined = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<Element, CustomElementRecord> _records = new();
    private bool _definitionIsRunning;

    internal CustomElementRegistry(PageRuntime runtime, ObjectInstance prototype, HostInterfaceObject interfaceObject)
        : base(runtime.Engine)
    {
        _runtime = runtime;
        Identity = runtime.Document?.CustomElementRegistry ?? new CustomElementRegistryIdentity(isScoped: false);
        runtime.Document?.SetCustomElementRegistry(Identity);
        runtime.Engine.Disposed += (_, _) => ReleaseNativeSubscriptions();
        InterfaceObject = interfaceObject;
        _checkpoint = RunCheckpoint;
        _constraintCheckpoint = _ => _runtime.Engine.Constraints.Check();
        _connectedVisit = Connected;
        _disconnectedVisit = Disconnected;
        _tryUpgradeVisit = TryUpgrade;
        Prototype = prototype;
    }

    /// <summary>The global <c>CustomElementRegistry</c>, built together with this object's prototype.</summary>
    internal HostInterfaceObject InterfaceObject { get; }

    internal CustomElementRegistryIdentity Identity { get; }

    /// <summary>Whether any definition exists, which is what every hot path tests before doing anything.</summary>
    internal bool HasDefinitions => _byName.Count > 0;

    /// <inheritdoc />
    public override string ToString() => "[object CustomElementRegistry]";

    /// <summary>The registry of the engine <paramref name="engine"/> is, if it has ever been asked for.</summary>
    /// <remarks>
    /// Deliberately not the lazy accessor: a page that never mentions <c>customElements</c> must not build a
    /// registry merely because something wrapped a node or wrote an attribute.
    /// </remarks>
    internal static CustomElementRegistry? Of(Engine engine) => PageRuntime.Find(engine)?.CustomElementsIfCreated;

    /// <summary>The receiver check every member of the interface starts with.</summary>
    internal static CustomElementRegistry Brand(JsValue thisObject, string member)
    {
        if (thisObject is CustomElementRegistry registry)
        {
            return registry;
        }

        var message = "Failed to execute '" + member + "' on 'CustomElementRegistry': Illegal invocation";

        if (thisObject is ObjectInstance instance)
        {
            Throw.TypeError(instance.Engine.Realm, message);
        }

        Throw.TypeErrorNoEngine(message);
        return null!;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/custom-elements.html#dom-customelementregistry-define.
    /// </summary>
    internal JsValue Define(JsValue[] arguments)
    {
        var realm = _runtime.Engine._mainRealm;
        var name = TypeConverter.ToString(arguments.At(0));
        var constructorValue = arguments.At(1);

        if (constructorValue is not ObjectInstance constructor || !constructorValue.IsConstructor)
        {
            Throw.TypeError(realm, "Failed to execute 'define' on 'CustomElementRegistry': parameter 2 is not a constructor.");
            return JsValue.Undefined;
        }

        if (!CustomElementNames.IsValid(name))
        {
            ThrowDomException("define", DomExceptionNames.Syntax, "'" + name + "' is not a valid custom element name.");
        }

        if (_byName.ContainsKey(name))
        {
            ThrowDomException("define", DomExceptionNames.NotSupported, "the name '" + name + "' has already been used with this registry.");
        }

        if (_byConstructor.ContainsKey(constructor))
        {
            ThrowDomException("define", DomExceptionNames.NotSupported, "this constructor has already been used with this registry.");
        }

        var localName = name;
        var interfaceDefinition = DomInterfaces.HTMLElement;

        if (arguments.At(2) is ObjectInstance options && options.Get("extends") is { } extendsValue && !extendsValue.IsUndefined() && !extendsValue.IsNull())
        {
            localName = TypeConverter.ToString(extendsValue);

            if (CustomElementNames.IsValid(localName))
            {
                ThrowDomException("define", DomExceptionNames.NotSupported, "'" + localName + "' is a custom element name, so it cannot be extended.");
            }

            interfaceDefinition = BuiltInInterface(localName)
                ?? ThrowDomExceptionAndReturn<DomInterfaceDefinition>(
                    "'" + localName + "' is not the name of an element this browser has an interface for.");
        }

        if (_definitionIsRunning)
        {
            ThrowDomException("define", DomExceptionNames.NotSupported, "a definition is already being processed.");
        }

        _definitionIsRunning = true;
        CustomElementDefinition definition;

        try
        {
            definition = Read(name, localName, constructor, interfaceDefinition);
        }
        finally
        {
            _definitionIsRunning = false;
        }

        _byName[name] = definition;
        _byConstructor[constructor] = definition;

        // https://html.spec.whatwg.org/multipage/custom-elements.html#upgrade-candidates: every element of
        // the document that now matches, in tree order. A detached element is deliberately not a candidate —
        // it becomes custom when it enters the document, which is DOM's own insertion step.
        if (_runtime.Document is { } document)
        {
            EnsureWatching(document);
            Walk(document, element =>
            {
                if (Matches(element, definition))
                {
                    EnqueueUpgrade(element, definition);
                }
            });
        }

        if (_whenDefined.TryGetValue(name, out var capability))
        {
            _whenDefined.Remove(name);
            capability.Resolve(constructor);
        }

        // `define` is a [CEReactions] operation, so its upgrades run before it returns to the script.
        Drain();
        return JsValue.Undefined;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/custom-elements.html#dom-customelementregistry-get.</summary>
    internal JsValue Get(JsValue[] arguments)
        => _byName.TryGetValue(TypeConverter.ToString(arguments.At(0)), out var definition)
            ? definition.Constructor
            : JsValue.Undefined;

    /// <summary>https://html.spec.whatwg.org/multipage/custom-elements.html#dom-customelementregistry-getname.</summary>
    /// <remarks>
    /// The argument is WebIDL's <c>CustomElementConstructor</c> — <c>callback CustomElementConstructor =
    /// HTMLElement ();</c> — so anything that is not callable is refused by the <i>conversion</i>, before the
    /// member runs at all, and never answered as a lookup that found nothing. A callable no definition names
    /// still answers <see langword="null"/>, which is the member's own "no such entry".
    /// </remarks>
    internal JsValue GetName(JsValue[] arguments)
    {
        var argument = arguments.At(0);

        if (argument is not ObjectInstance constructor || constructor is not ICallable)
        {
            Throw.TypeError(
                _runtime.Engine._mainRealm,
                "Failed to execute 'getName' on 'CustomElementRegistry': parameter 1 is not of type 'Function'.");
            return JsValue.Undefined;
        }

        return _byConstructor.TryGetValue(constructor, out var definition)
            ? JsString.Create(definition.Name)
            : JsValue.Null;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/custom-elements.html#dom-customelementregistry-whendefined.
    /// </summary>
    /// <remarks>
    /// A promise per name, kept until the definition arrives, so several callers waiting on one name share
    /// it — which is what makes the resolution one call rather than a list to walk.
    /// </remarks>
    internal JsValue WhenDefined(JsValue[] arguments)
    {
        var engine = _runtime.Engine;
        var realm = engine._mainRealm;
        var name = TypeConverter.ToString(arguments.At(0));

        if (!CustomElementNames.IsValid(name))
        {
            var capability = PromiseConstructor.NewPromiseCapability(engine, realm.Intrinsics.Promise);
            capability.Reject(realm.Intrinsics.DomException.CreateException(
                DomExceptionNames.Syntax,
                "Failed to execute 'whenDefined' on 'CustomElementRegistry': '" + name + "' is not a valid custom element name."));
            return capability.PromiseInstance;
        }

        if (_byName.TryGetValue(name, out var definition))
        {
            var settled = PromiseConstructor.NewPromiseCapability(engine, realm.Intrinsics.Promise);
            settled.Resolve(definition.Constructor);
            return settled.PromiseInstance;
        }

        if (!_whenDefined.TryGetValue(name, out var pending))
        {
            pending = PromiseConstructor.NewPromiseCapability(engine, realm.Intrinsics.Promise);
            _whenDefined[name] = pending;
        }

        return pending.PromiseInstance;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/custom-elements.html#dom-customelementregistry-upgrade — the
    /// shadow-including inclusive descendants of <paramref name="arguments"/>'s node, in tree order.
    /// </summary>
    internal JsValue Upgrade(JsValue[] arguments)
    {
        if (arguments.At(0) is not IDomWrapper { DomTarget: Node node })
        {
            Throw.TypeError(
                _runtime.Engine._mainRealm,
                "Failed to execute 'upgrade' on 'CustomElementRegistry': parameter 1 is not of type 'Node'.");
            return JsValue.Undefined;
        }

        UpgradeSubtree(node);
        Drain();
        return JsValue.Undefined;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/custom-elements.html#look-up-a-custom-element-definition.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Step 1 is "if document's browsing context is null, then return null", and it is here rather than at
    /// each caller because that is where the standard puts it.</b> The document is DOM's create-an-element
    /// argument where there is one, and the element's node document everywhere else. A document made by
    /// <c>DOMParser</c>, <c>new Document()</c>, <c>DOMImplementation.createDocument</c> or
    /// <c>createHTMLDocument</c> is the active document of nothing, so nothing it creates, clones, parses or
    /// upgrades may consult a definition — <c>otherDocument.createElement('x-thing')</c> ran the page's
    /// constructor and <c>otherDocument</c>'s own clone came back custom. Every path that consults one comes
    /// through here: the two creation members, the customized-built-in upgrade, <c>cloneNode</c> and
    /// <c>importNode</c>, the subtree creations (<c>innerHTML</c> and its siblings), insertion, and
    /// <c>customElements.upgrade</c>. What is deliberately not gated is the <c>HTMLElement</c> constructor,
    /// which HTML gives no document argument at all: it creates in "the current global object's associated
    /// <c>Document</c>", which is the page's and always has a browsing context.
    /// </para>
    /// <para>
    /// The autonomous clause is tried first and the customized-built-in clause second, which is the order the
    /// standard gives: a name that is both a definition's name and a definition's local name cannot happen,
    /// since a valid custom element name may not be extended.
    /// </para>
    /// </remarks>
    internal CustomElementDefinition? Lookup(Document? document, string? namespaceUri, string localName, string? isValue)
    {
        if (_byName.Count == 0)
        {
            return null;
        }

        // Step 1, asked after the "nothing is defined" test above because neither is observable and that one
        // is a field read: a page with no definitions never asks a document anything.
        if (DomBrowsingContext.Of(document) is null)
        {
            return null;
        }

        if (!string.Equals(namespaceUri, HtmlNamespace, StringComparison.Ordinal))
        {
            return null;
        }

        if (_byName.TryGetValue(localName, out var autonomous) && autonomous.IsAutonomous)
        {
            return autonomous;
        }

        if (isValue is not null
            && _byName.TryGetValue(isValue, out var customized)
            && string.Equals(customized.LocalName, localName, StringComparison.Ordinal))
        {
            return customized;
        }

        return null;
    }

    /// <summary>The definition <paramref name="constructor"/> was registered with, if it was.</summary>
    internal CustomElementDefinition? DefinitionOf(ObjectInstance constructor)
        => _byConstructor.TryGetValue(constructor, out var definition) ? definition : null;

    /// <summary>The HTML namespace, which is the only one a custom element lives in.</summary>
    internal const string HtmlNamespace = "http://www.w3.org/1999/xhtml";

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/custom-elements.html#element-definition, steps 11.1 to 11.13:
    /// everything read off the constructor, in the order the standard reads it.
    /// </summary>
    private CustomElementDefinition Read(
        string name,
        string localName,
        ObjectInstance constructor,
        DomInterfaceDefinition interfaceDefinition)
    {
        var realm = _runtime.Engine._mainRealm;
        var prototypeValue = constructor.Get("prototype");

        if (prototypeValue is not ObjectInstance prototype)
        {
            Throw.TypeError(realm, "Failed to execute 'define' on 'CustomElementRegistry': constructor prototype is not an object.");
            return null!;
        }

        var definition = new CustomElementDefinition(name, localName, constructor, prototype, interfaceDefinition)
        {
            ConnectedCallback = Callback(prototype, "connectedCallback"),
            DisconnectedCallback = Callback(prototype, "disconnectedCallback"),
            AdoptedCallback = Callback(prototype, "adoptedCallback"),
            AttributeChangedCallback = Callback(prototype, "attributeChangedCallback"),
        };

        if (definition.AttributeChangedCallback is not null)
        {
            definition.ObservedAttributes = Sequence(constructor.Get("observedAttributes"));
        }

        foreach (var feature in Sequence(constructor.Get("disabledFeatures")))
        {
            definition.DisableInternals |= string.Equals(feature, "internals", StringComparison.Ordinal);
            definition.DisableShadow |= string.Equals(feature, "shadow", StringComparison.Ordinal);
        }

        definition.FormAssociated = TypeConverter.ToBoolean(constructor.Get("formAssociated"));
        return definition;
    }

    /// <summary>One lifecycle callback, which WebIDL converts to a <c>Function</c> or refuses.</summary>
    private ICallable? Callback(ObjectInstance prototype, string name)
    {
        var value = prototype.Get(name);

        if (value.IsUndefined())
        {
            return null;
        }

        if (value is ICallable callable)
        {
            return callable;
        }

        Throw.TypeError(
            _runtime.Engine._mainRealm,
            "Failed to execute 'define' on 'CustomElementRegistry': " + name + " is not a function.");
        return null;
    }

    /// <summary>
    /// A WebIDL <c>sequence&lt;DOMString&gt;</c> (https://webidl.spec.whatwg.org/#es-sequence), or an empty one when the
    /// member was absent. A value that is not an Object, a string included, is a <c>TypeError</c> rather than being
    /// iterated by code point, so <c>observedAttributes</c> of <c>'abc'</c> fails <c>define</c>.
    /// </summary>
    private string[] Sequence(JsValue value)
    {
        if (value.IsUndefined())
        {
            return [];
        }

        var names = new List<string>();
        var iterator = DomConvert.SequenceIterator(_runtime.Engine._mainRealm, value, "Failed to execute 'define' on 'CustomElementRegistry'");

        Exception? interruption = null;
        try
        {
            while (iterator.TryIteratorStepValue(out var element))
            {
                names.Add(TypeConverter.ToString(element));
            }
        }
        catch (Exception e) when (Interruption.Note(e, out interruption))
        {
            throw;
        }
        finally
        {
            iterator.CloseIfNotDone(CompletionType.Throw, interruption);
        }

        return [.. names];
    }

    /// <summary>
    /// The interface an element of <paramref name="localName"/> would get, or <see langword="null"/> when
    /// HTML has none — which is what makes <c>{ extends: 'bogus' }</c> a <c>NotSupportedError</c>.
    /// </summary>
    private DomInterfaceDefinition? BuiltInInterface(string localName)
    {
        if (_runtime.Document is not { } document)
        {
            return null;
        }

        Element probe;

        try
        {
            probe = document.CreateElement(localName);
        }
        catch (Jint.HtmlParser.DomException)
        {
            return null;
        }

        if (ReferenceEquals(DomTypeMap.For(probe), DomInterfaces.HTMLUnknownElement))
        {
            return null;
        }

        return DomTypeMap.For(probe);
    }

    private void ThrowDomException(string member, string name, string detail)
    {
        var engine = _runtime.Engine;
        var exception = engine._mainRealm.Intrinsics.DomException.CreateException(
            name,
            "Failed to execute '" + member + "' on 'CustomElementRegistry': " + detail);

        var location = engine._lastSyntaxElement?.Location ?? default;
        Throw.JavaScriptException(engine, exception, in location);
    }

    private T ThrowDomExceptionAndReturn<T>(string detail)
    {
        ThrowDomException("define", DomExceptionNames.NotSupported, detail);
        return default!;
    }
}
