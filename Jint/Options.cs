using System.Dynamic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Intl;
using Jint.Native.Object;
using Jint.Native.Temporal;
using Jint.Runtime;
using Jint.Runtime.CallStack;
using Jint.Runtime.Debugger;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;
using Jint.Runtime.Modules;

namespace Jint;

public class Options
{
    private static readonly CultureInfo _defaultCulture = CultureInfo.CurrentCulture;
    private static readonly TimeZoneInfo _defaultTimeZone = TimeZoneInfo.Local;

    /// <summary>The machine's zone as this process first read it, which <see cref="TimeZone"/> defaults to.</summary>
    internal static TimeZoneInfo DefaultTimeZone => _defaultTimeZone;

    private ITimeSystem? _timeSystem;
    private ITimeSystem? _createdTimeSystem;
    internal List<Action<Engine>> _configurations { get; } = new();

    public delegate JsValue? MemberAccessorDelegate(Engine engine, object target, string member);

    public delegate ObjectInstance? WrapObjectDelegate(Engine engine, object target, Type? type);

    public delegate bool ExceptionHandlerDelegate(Exception exception);

    public delegate void ClrExceptionErrorDecoratorDelegate(Engine engine, ObjectInstance error, Exception exception);

    public delegate void ClrResolutionErrorDecoratorDelegate(Engine engine, ObjectInstance error, ClrResolutionErrorInfo info);

    public delegate string? BuildCallStackDelegate(string shortDescription, SourceLocation location, string[]? arguments);

    public delegate string SerializeToJsonDelegate(object? target, string space, string? currentIndent);

    public delegate IEnumerable<JsValue>? ReportedPropertyKeysDelegate(Engine engine, object target);

    /// <summary>
    /// Execution constraints for the engine.
    /// </summary>
    public ConstraintOptions Constraints { get; } = new();

    /// <summary>
    /// CLR interop related options.
    /// </summary>
    public InteropOptions Interop { get; } = new();

    /// <summary>
    /// Debugger configuration.
    /// </summary>
    public DebuggerOptions Debugger { get; } = new();

    /// <summary>
    /// Host options.
    /// </summary>
    public HostOptions Host { get; } = new();

    /// <summary>
    /// Module options
    /// </summary>
    public ModuleOptions Modules { get; } = new();

    /// <summary>
    /// Internationalization (Intl) options.
    /// </summary>
    public IntlOptions Intl { get; } = new();

    /// <summary>
    /// Temporal API options.
    /// </summary>
    public TemporalOptions Temporal { get; } = new();

    /// <summary>
    /// Whether the code should be always considered to be in strict mode. Can improve performance.
    /// </summary>
    public bool Strict { get; set; }

    /// <summary>
    /// Whether the engine's default parser retains the full source text of parsed functions so that
    /// <see cref="Native.Function.Function.ToString"><c>Function.prototype.toString()</c></see> can return
    /// the original source. Defaults to <see langword="false"/>, in which case <c>toString()</c> returns a
    /// <c>function name() { [native code] }</c> placeholder and the script source is not kept in memory.
    /// </summary>
    /// <remarks>
    /// This only affects scripts/modules parsed by the engine itself (e.g. <see cref="Engine"/>'s <c>Execute(string)</c>).
    /// When parsing via an explicit <see cref="ScriptParsingOptions"/>/<see cref="ModuleParsingOptions"/> or a
    /// prepared script/module, the corresponding <see cref="IParsingOptions.RetainFunctionSourceText"/> setting applies.
    /// </remarks>
    public bool RetainFunctionSourceText { get; set; }

    /// <summary>
    /// The culture the engine runs on, defaults to current culture.
    /// </summary>
    public CultureInfo Culture { get; set; } = _defaultCulture;

    /// <summary>
    /// Configures a time system to use. Defaults to DefaultTimeSystem using local time.
    /// </summary>
    public ITimeSystem TimeSystem
    {
        get => _timeSystem ?? (_createdTimeSystem ??= TimeSystemFactory?.Invoke(TimeZone, Culture) ?? new DefaultTimeSystem(TimeZone, Culture));
        set => _timeSystem = value;
    }

    /// <summary>
    /// What makes the default <see cref="TimeSystem"/> in the place of Jint's own, for <c>Jint.Localization</c>. It runs when the
    /// default is first read, so <see cref="TimeZone"/> and <see cref="Culture"/> can be set after it, and never when the host has
    /// set a time system.
    /// </summary>
    internal Func<TimeZoneInfo, CultureInfo, ITimeSystem>? TimeSystemFactory
    {
        get;
        set
        {
            field = value;
            _createdTimeSystem = null;
        }
    }

    /// <summary>
    /// The time zone the engine runs on, defaults to local. Same as setting DefaultTimeSystem with the time zone.
    /// </summary>
    public TimeZoneInfo TimeZone { get; set; } = _defaultTimeZone;

    /// <summary>
    /// Reference resolver allows customizing behavior for reference resolving. This can be useful in cases where
    /// you want to ignore long chain of property accesses that might throw if anything is null or undefined.
    /// An example of such is <code>var a = obj.field.subField.value</code>. Custom resolver could accept chain to return
    /// null/undefined on first occurrence.
    /// </summary>
    /// <remarks>
    /// Assigning a resolver resets <see cref="ReferenceResolverInterests"/> to
    /// <see cref="ReferenceResolverInterests.All"/>: interests describe one particular resolver, so a
    /// replacement never inherits the set narrowed for its predecessor. Assign the interests after the
    /// resolver — which is what
    /// <see cref="OptionsExtensions.SetReferencesResolver(Options, IReferenceResolver, ReferenceResolverInterests)"/>
    /// does — to register a resolver with a narrower set.
    /// </remarks>
    public IReferenceResolver ReferenceResolver
    {
        get => _referenceResolver;
        set
        {
            _referenceResolver = value;
            ReferenceResolverInterests = ReferenceResolverInterests.All;
        }
    }

    private IReferenceResolver _referenceResolver = DefaultReferenceResolver.Instance;

    /// <summary>
    /// The situations <see cref="ReferenceResolver"/> is consulted for. Defaults to
    /// <see cref="ReferenceResolverInterests.All"/>, which is how every resolver behaved before this filter
    /// existed. Narrowing it keeps interpreter fast paths armed for the situations the resolver opts out of;
    /// see <see cref="ReferenceResolverInterests"/> for what each flag costs. Ignored while
    /// <see cref="ReferenceResolver"/> is the built-in default.
    /// </summary>
    /// <remarks>
    /// Assigning <see cref="ReferenceResolver"/> — directly or through
    /// <see cref="OptionsExtensions.SetReferencesResolver(Options, IReferenceResolver)"/> — resets this to
    /// <see cref="ReferenceResolverInterests.All"/>, so a second resolver never silently inherits a narrower
    /// set from the first. Narrow it after registering the resolver it describes.
    /// </remarks>
    public ReferenceResolverInterests ReferenceResolverInterests { get; set; } = ReferenceResolverInterests.All;

    /// <summary>
    /// Whether calling 'eval' with custom code and function constructors taking function code as string is allowed.
    /// Defaults to true.
    /// </summary>
    /// <remarks>
    /// https://tc39.es/ecma262/#sec-hostensurecancompilestrings
    /// </remarks>
    [Obsolete("Use Options.Host.StringCompilationAllowed")]
    public bool StringCompilationAllowed
    {
        get => Host.StringCompilationAllowed;
        set => Host.StringCompilationAllowed = value;
    }

    /// <summary>
    /// Options for the built-in JSON (de)serializer which
    /// gets used using <c>JSON.parse</c> or <c>JSON.stringify</c>
    /// </summary>
    public JsonOptions Json { get; set; } = new();

    /// <summary>
    /// What experimental features are allowed, functionality may lacking or even plain wrong. Defaults to having none.
    /// </summary>
    public ExperimentalFeature ExperimentalFeatures { get; set; }

    /// <summary>
    /// Whether the agent can suspend (block) via Atomics.wait().
    /// Defaults to true. Set to false for main-thread-like environments where blocking is not allowed.
    /// </summary>
    /// <remarks>
    /// https://tc39.es/ecma262/#sec-agentcansuspend
    /// </remarks>
    public bool AgentCanSuspend { get; set; } = true;

    /// <summary>
    /// Called by the <see cref="Engine"/> instance that loads this <see cref="Options" />
    /// once it is loaded.
    /// </summary>
    internal void Apply(Engine engine)
    {
        // Modules must exist before the configuration callbacks run: a host's
        // options.Configure(e => e.Modules.Add(...)) is the documented way to
        // register programmatic modules at construction time.
        engine.Modules = new Engine.ModuleOperations(engine, Modules.ModuleLoader);

        foreach (var configuration in _configurations)
        {
            configuration(engine);
        }

        // add missing bits if needed
        if (Interop.Enabled)
        {
#pragma warning disable IL2026

            engine.Realm.GlobalObject.SetProperty("System", new PropertyDescriptor(new NamespaceReference(engine, "System"), PropertyFlag.AllForbidden));

            engine.Realm.GlobalObject.SetProperty("importNamespace", new PropertyDescriptor(new ClrFunction(
                    engine,
                    "importNamespace",
                    (_, arguments) => new NamespaceReference(engine, arguments.At(0).IsNullOrUndefined() ? null : TypeConverter.ToString(arguments.At(0)))),
                PropertyFlag.AllForbidden));

            engine.Realm.GlobalObject.SetProperty("clrHelper", new PropertyDescriptor(ObjectWrapper.Create(engine, new ClrHelper(Interop)), PropertyFlag.AllForbidden));

#pragma warning restore IL2026
        }

        if (Interop.ExtensionMethodTypes.Count > 0)
        {
            AttachExtensionMethodsToPrototypes(engine);
        }

        if (Modules.RegisterRequire)
        {
            // Node js like loading of modules
            engine.Realm.GlobalObject.SetProperty("require", new PropertyDescriptor(new ClrFunction(
                    engine,
                    "require",
                    (thisObj, arguments) =>
                    {
                        var specifier = TypeConverter.ToString(arguments.At(0));
                        return engine.Modules.Import(specifier);
                    }),
                PropertyFlag.AllForbidden));
        }
    }

    private static void AttachExtensionMethodsToPrototypes(Engine engine)
    {
        AttachExtensionMethodsToPrototype(engine, engine.Realm.Intrinsics.Array.PrototypeObject, typeof(Array));
        AttachExtensionMethodsToPrototype(engine, engine.Realm.Intrinsics.Boolean.PrototypeObject, typeof(bool));
        AttachExtensionMethodsToPrototype(engine, engine.Realm.Intrinsics.Date.PrototypeObject, typeof(DateTime));
        AttachExtensionMethodsToPrototype(engine, engine.Realm.Intrinsics.Number.PrototypeObject, typeof(double));
        AttachExtensionMethodsToPrototype(engine, engine.Realm.Intrinsics.Object.PrototypeObject, typeof(ExpandoObject));
        AttachExtensionMethodsToPrototype(engine, engine.Realm.Intrinsics.RegExp.PrototypeObject, typeof(System.Text.RegularExpressions.Regex));
        AttachExtensionMethodsToPrototype(engine, engine.Realm.Intrinsics.String.PrototypeObject, typeof(string));
    }

    private static void AttachExtensionMethodsToPrototype(Engine engine, ObjectInstance prototype, Type objectType)
    {
        if (!engine._extensionMethods.TryGetExtensionMethods(objectType, out var methods))
        {
            return;
        }

        foreach (var overloads in methods.GroupBy(x => x.Name, StringComparer.Ordinal))
        {
            PropertyDescriptor CreateMethodInstancePropertyDescriptor(Function? function)
            {
                var instance = new MethodInfoFunction(
                    engine,
                    objectType,
                    target: null,
                    overloads.Key,
                    methods: MethodDescriptor.Build(overloads.ToList()),
                    function);

                return new PropertyDescriptor(instance, PropertyFlag.AllForbidden);
            }

            JsValue key = overloads.Key;
            PropertyDescriptor? descriptorWithFallback = null;
            PropertyDescriptor? descriptorWithoutFallback = null;

            if (prototype.HasOwnProperty(key) &&
                prototype.GetOwnProperty(key).Value is Function functionInstance)
            {
                descriptorWithFallback = CreateMethodInstancePropertyDescriptor(functionInstance);
                prototype.SetOwnProperty(key, descriptorWithFallback);
            }
            else
            {
                descriptorWithoutFallback = CreateMethodInstancePropertyDescriptor(null);
                prototype.SetOwnProperty(key, descriptorWithoutFallback);
            }

            // make sure we register both lower case and upper case
            if (char.IsUpper(overloads.Key[0]))
            {
                key = char.ToLower(overloads.Key[0], CultureInfo.InvariantCulture) + overloads.Key.Substring(1);

                if (prototype.HasOwnProperty(key) &&
                    prototype.GetOwnProperty(key).Value is Function lowerFunctionInstance)
                {
                    descriptorWithFallback ??= CreateMethodInstancePropertyDescriptor(lowerFunctionInstance);
                    prototype.SetOwnProperty(key, descriptorWithFallback);
                }
                else
                {
                    descriptorWithoutFallback ??= CreateMethodInstancePropertyDescriptor(null);
                    prototype.SetOwnProperty(key, descriptorWithoutFallback);
                }
            }
        }
    }


    public class DebuggerOptions
    {
        /// <summary>
        /// Whether debugger functionality is enabled, defaults to false.
        /// </summary>
        public bool Enabled { get; set; }

        /// <summary>
        /// Configures the statement handling strategy, defaults to Ignore.
        /// </summary>
        public DebuggerStatementHandling StatementHandling { get; set; } = DebuggerStatementHandling.Ignore;

        /// <summary>
        /// Configures the step mode used when entering the script.
        /// </summary>
        public StepMode InitialStepMode { get; set; } = StepMode.None;
    }

    public class InteropOptions
    {
        /// <summary>
        /// Whether accessing CLR and it's types and methods is allowed from JS code, defaults to false.
        /// </summary>
        public bool Enabled { get; set; }

        /// <summary>
        /// Whether to expose <see cref="object.GetType"></see> which can allow bypassing allow lists and open a way to reflection.
        /// Defaults to false.
        /// </summary>
        /// <remarks>
        /// Read once, while the engine is being constructed. Changing it afterwards has no effect on an
        /// engine that already exists: resolved members are cached under the value captured then, so a later
        /// change could only be honoured by some reads and not others.
        /// </remarks>
        public bool AllowGetType { get; set; }

        /// <summary>
        /// Whether Jint should allow wrapping objects from System.Reflection namespace, and the runtime handles
        /// (<see cref="RuntimeTypeHandle"/>, <see cref="RuntimeMethodHandle"/>, <see cref="RuntimeFieldHandle"/>,
        /// <see cref="ModuleHandle"/>) that resolve to them. Defaults to false, and then a projected <see cref="Type"/>
        /// also hides the members that invoke through reflection or hand out a handle, and a refused value is a
        /// <c>TypeError</c> script can catch.
        /// </summary>
        public bool AllowSystemReflection { get; set; }

        /// <summary>
        /// Whether writing to CLR objects is allowed (set properties), defaults to true.
        /// </summary>
        public bool AllowWrite { get; set; } = true;

        /// <summary>
        /// Whether operator overloading resolution is allowed, defaults to false.
        /// </summary>
        /// <remarks>
        /// <para>
        /// An operator expression selects a CLR operator only when at least one operand is a host object, a CLR
        /// object projected into script; the other operand may be any value, so a host <c>operator +(T, double)</c>
        /// answers <c>v + 1</c>. Values the engine creates - a BigInt, a number, a string, a symbol, a Date, a
        /// String object - keep their ECMAScript meaning even though their CLR form declares operators of its own.
        /// </para>
        /// <para>
        /// Read once per engine, at the end of construction and so after any callback registered with
        /// <c>Options.Configure</c> has run. Setting it on an <see cref="Options"/> instance an engine
        /// has already been built from does not reach that engine — only engines built afterwards.
        /// </para>
        /// </remarks>
        public bool AllowOperatorOverloading { get; set; }

        /// <summary>
        /// Types holding extension methods that should be considered when resolving methods.
        /// </summary>
        public List<Type> ExtensionMethodTypes { get; } = new();

        /// <summary>
        /// Object converters to try when build-in conversions.
        /// </summary>
        public List<IObjectConverter> ObjectConverters { get; } = new();

        /// <summary>
        /// CLR types whose instances the host promises are immutable while they are exposed to the engine —
        /// their member and key set, and the values behind them, do not change. In exchange the engine may
        /// cache what it reads through them: memoized member results and stable child wrappers, so a walk
        /// such as <c>record.value.customer.country</c> wraps each node once per wrapper lifetime instead of
        /// once per access. Register through <see cref="OptionsExtensions.AddImmutableCrossing"/>, which
        /// validates the declaration; assignability is the rule, so an interface or base type covers a whole
        /// family. Empty by default, in which case nothing is memoized and behaviour is unchanged.
        /// </summary>
        /// <remarks>
        /// A host that breaks the promise gets stale reads — the same class of consequence
        /// <see cref="TrackObjectWrapperIdentity"/> and a shared <see cref="TypeResolver"/> already describe,
        /// and owned by the host in exactly the same way. Read once, while the engine is being constructed.
        /// </remarks>
        public List<Type> ImmutableCrossingTypes { get; } = new();

        /// <summary>
        /// Whether identity map is persisted for object wrappers in order to maintain object identity. This can cause
        /// memory usage to grow when targeting large set and freeing of memory can be delayed due to ConditionalWeakTable semantics.
        /// Also covers CLR arrays: repeated conversions of the same array instance return the same result — the live
        /// wrapper view under <see cref="ArrayConversionMode.LiveView"/> (the default), or the same JsArray snapshot
        /// under <see cref="ArrayConversionMode.Copy"/> (script-side mutations persist across reads; CLR-side mutations
        /// after the first conversion are not re-copied) — instead of re-converting on every read.
        /// Defaults to false.
        /// </summary>
        public bool TrackObjectWrapperIdentity { get; set; }

        /// <summary>
        /// Whether a small bounded cache of most recently wrapped CLR objects is kept so that the same
        /// object crossing into script repeatedly reuses its wrapper (by reference identity). A lighter
        /// alternative to <see cref="TrackObjectWrapperIdentity"/> that cannot grow memory unbounded;
        /// identity is only preserved for objects still present in the cache. Covers CLR arrays the same
        /// way <see cref="TrackObjectWrapperIdentity"/> does.
        /// Defaults to true since 4.14: repeated crossings of a recently seen object return the same
        /// wrapper instance, so script-attached state (freeze/defineProperty/expandos) stays stable and
        /// the per-crossing wrapper allocation disappears. Note that under <see cref="ArrayConversionMode.Copy"/>
        /// this also means repeated reads of the same CLR array reuse the first JsArray snapshot while it
        /// stays cached (CLR-side mutations are not re-copied); set this to false for a fresh snapshot per
        /// crossing (the pre-4.14 behavior).
        /// </summary>
        public bool CacheRecentObjectWrappers { get; set; } = true;

        /// <summary>
        /// How CLR arrays (<c>T[]</c>) are exposed to script code, defaults to <see cref="Jint.ArrayConversionMode.LiveView"/>
        /// (changed from <see cref="Jint.ArrayConversionMode.Copy"/> in 4.14), which exposes single-rank arrays as live,
        /// fixed-size wrapper views over the underlying array — the same way wrapped <see cref="System.Collections.Generic.List{T}"/>
        /// already behaves. <see cref="Jint.ArrayConversionMode.Copy"/> instead copies the array contents into a new
        /// JavaScript array on each conversion; select it to preserve the pre-4.14 behavior. See the enum members for
        /// the exact semantic differences (write-through, identity, <c>Array.isArray</c>, resizing).
        /// </summary>
        public ArrayConversionMode ArrayConversion { get; set; } = ArrayConversionMode.LiveView;

        /// <summary>
        /// How a CLR sequence that is <em>only</em> an <see cref="System.Collections.Generic.IEnumerable{T}"/> — a LINQ
        /// iterator, a generator method's result, any lazily computed sequence with no <c>Count</c> and no indexer — is
        /// exposed to script code. Defaults to <see cref="Jint.EnumerableConversionMode.Lazy"/>, which changes nothing.
        /// Collections that already have a count (<see cref="System.Collections.Generic.ICollection{T}"/>,
        /// <see cref="System.Collections.Generic.IList{T}"/>, <c>T[]</c>) and dictionaries are unaffected by this
        /// option; they are exposed exactly as before. See the enum members.
        /// </summary>
        public EnumerableConversionMode EnumerableConversion { get; set; } = EnumerableConversionMode.Lazy;

        /// <summary>
        /// If no known type could be guessed, objects are by default wrapped as an
        /// ObjectInstance using class ObjectWrapper. This function can be used to
        /// change the behavior.
        /// </summary>
        public WrapObjectDelegate WrapObjectHandler { get; set; } = static (engine, target, type) => ObjectWrapper.Create(engine, target, type);

        /// <summary>
        /// The handler used to build stack traces. Changing this enables mapping
        /// stack traces to code different from the code being executed, eg. when
        /// executing code transpiled from TypeScript.
        /// </summary>
        public BuildCallStackDelegate? BuildCallStackHandler { get; set; }

        /// <summary>
        /// Named default so the interop member inline cache (see JintMemberExpression's wrapper lane) can
        /// detect by reference when a custom accessor has been configured and stay out of the way.
        /// </summary>
        internal static readonly MemberAccessorDelegate _defaultMemberAccessor = static (engine, target, member) => null;

        /// <summary>
        ///
        /// </summary>
        public MemberAccessorDelegate MemberAccessor { get; set; } = _defaultMemberAccessor;

        /// <summary>
        /// Exceptions that thrown from CLR code are converted to JavaScript errors and
        /// can be used in at try/catch statement. By default these exceptions are bubbled
        /// to the CLR host and interrupt the script execution. If handler returns true these exceptions are converted
        /// to JS errors that can be caught by the script.
        /// </summary>
        /// <remarks>
        /// An exception that the handler leaves to the host passes every host function further out as it is, without asking
        /// the handler again.
        /// </remarks>
        public ExceptionHandlerDelegate ExceptionHandler { get; set; } = _defaultExceptionHandler;

        /// <summary>
        /// Whether the CLR exception behind a caught interop error is also chained into the
        /// <see cref="Exception.InnerException"/> of the <see cref="JavaScriptException"/> the host catches, so
        /// that logging which walks the inner-exception chain surfaces it. Defaults to false, which leaves
        /// <see cref="object.ToString"/> on that exception rendering exactly the JavaScript error and stack it
        /// renders today.
        /// <para>
        /// Turning this on puts the host's own .NET stack traces into whatever consumes that string, so treat it
        /// the way an ASP.NET application treats developer exception details. It changes only how the exception
        /// presents itself to the host; the originating exception is recorded either way and can always be read
        /// with <see cref="JintException.TryGetClrException"/>, and a running script sees neither.
        /// </para>
        /// <para>
        /// <see cref="JavaScriptException.GetJavaScriptErrorString"/> is exempt and renders the same string
        /// either way. It is the accessor a host uses to show a <em>script author</em> what went wrong, so the
        /// chain would put the host's .NET frames in front of the JavaScript ones there.
        /// </para>
        /// </summary>
        public bool ChainClrExceptionAsInnerException { get; set; }

        /// <summary>
        /// Called after a JavaScript error object is created from a CLR exception (when <see cref="ExceptionHandler"/> returns true).
        /// Allows decorating the error object with additional properties or modifying its state.
        /// The decorator receives the engine instance, the created error object, and the original CLR exception.
        /// </summary>
        public ClrExceptionErrorDecoratorDelegate? ClrExceptionErrorDecorator { get; set; }

        /// <summary>
        /// Called after the JavaScript error object for a failed CLR method or constructor resolution has been
        /// created, just before it is thrown into the script. The decorator may overwrite the script-visible
        /// <c>message</c> and add custom properties (e.g. an error code). It receives the full structured
        /// resolution information via <see cref="ClrResolutionErrorInfo"/> regardless of
        /// <see cref="ExposeDetailedResolutionErrors"/>, which only selects the default message.
        /// </summary>
        public ClrResolutionErrorDecoratorDelegate? ClrResolutionErrorDecorator { get; set; }

        /// <summary>
        /// Assemblies to allow scripts to call CLR types directly like <example>System.IO.File</example>.
        /// </summary>
        public List<Assembly> AllowedAssemblies { get; set; } = new();

        /// <summary>
        /// Type and member resolving strategy, which allows filtering allowed members and configuring member
        /// name matching comparison.
        /// </summary>
        /// <remarks>
        /// As this object holds caching state same instance should be shared between engines, if possible.
        /// </remarks>
        public TypeResolver TypeResolver { get; set; } = TypeResolver.Default;

        /// <summary>
        /// When writing values to CLR objects, how should JS values be coerced to CLR types.
        /// Defaults to only coercing to string values when writing to string targets.
        /// </summary>
        public ValueCoercionType ValueCoercion { get; set; } = ValueCoercionType.String;

        /// <summary>
        /// How CLR enum values are exposed to script code when they cross into JavaScript, defaults to
        /// <see cref="Jint.EnumConversionMode.Number"/> (the underlying numeric value). This is the read direction;
        /// the write direction is governed by <see cref="ValueCoercion"/> and always accepts both the member name
        /// and the numeric value.
        /// </summary>
        public EnumConversionMode EnumConversion { get; set; } = EnumConversionMode.Number;

        /// <summary>
        /// Strategy to create a CLR object to hold converted <see cref="ObjectInstance"/>.
        /// </summary>
        public Func<ObjectInstance, IDictionary<string, object?>>? CreateClrObject { get; set; } = _ => new ExpandoObject();

        /// <summary>
        /// Strategy to create a CLR object from TypeReference.
        /// Defaults to retuning null which makes TypeReference attempt to find suitable constructor.
        /// </summary>
        public Func<Engine, Type, JsValue[], object?> CreateTypeReferenceObject { get; set; } = (_, _, _) => null;

        internal static readonly ExceptionHandlerDelegate _defaultExceptionHandler = static exception => false;

        /// <summary>
        /// When not null, is used to serialize any CLR object in an
        /// <see cref="IObjectWrapper"/> passing through 'JSON.stringify'.
        /// </summary>
        public SerializeToJsonDelegate? SerializeToJson { get; set; }

        /// <summary>
        /// What kind of date time should be produced when JavaScript date is converted to DateTime. If Local, uses <see cref="Options.TimeZone"/>.
        /// Defaults to <see cref="System.DateTimeKind.Utc"/>.
        /// </summary>
        public DateTimeKind DateTimeKind { get; set; } = DateTimeKind.Utc;

        /// <summary>
        /// Should the Array prototype be attached instead of Object prototype to the wrapped interop objects when type looks suitable. Defaults to true.
        /// </summary>
        public bool AttachArrayPrototype { get; set; } = true;

        /// <summary>
        /// When true, JavaScript prototype methods take precedence over CLR methods of the same name on wrapped CLR objects
        /// whose prototype is not the default Object prototype (e.g. <c>Array.prototype</c> attached to wrapped <see cref="System.Collections.Generic.IList{T}"/>).
        /// Avoids semantic mismatches such as <c>List&lt;T&gt;.Reverse()</c> returning <c>void</c> while
        /// <c>Array.prototype.reverse</c> returns the array. Has no effect when no JS prototype is attached
        /// (i.e. <see cref="AttachArrayPrototype"/> is false or the wrapped type is not array-like). Defaults to false for backward compatibility.
        /// </summary>
        /// <remarks>
        /// A member that resolves purely to registered extension methods (see <see cref="OptionsExtensions.AddExtensionMethods"/>)
        /// already defers to a same-named <c>Array.prototype</c> method on indexed array-like wrappers by default;
        /// this option additionally makes real CLR instance methods defer.
        /// </remarks>
        public bool PreferJsPrototypeMethods { get; set; }

        /// <summary>
        /// Whether the engine should throw an error when a member is not found on a CLR object. Defaults to false.
        /// </summary>
        public bool ThrowOnUnresolvedMember { get; set; }

        /// <summary>
        /// When <c>true</c>, the <see cref="Jint.Runtime.JavaScriptException"/> thrown when a CLR method or
        /// constructor call cannot be resolved gets a detailed message naming the target CLR type, the provided
        /// argument types, and the candidate signatures. When <c>false</c> (the default) a terse message is used
        /// instead, so that untrusted scripts cannot enumerate the host's CLR surface through the error text.
        /// <para>
        /// This only controls the script-visible message. The originating CLR <see cref="System.Type"/> is always
        /// attached to the exception regardless of this setting and can be read host-side via
        /// <see cref="JintException.TryGetClrType"/> (it is not exposed to the running script). To customize
        /// what the script sees (rewrite the message, attach an error code), use <see cref="ClrResolutionErrorDecorator"/>.
        /// </para>
        /// </summary>
        public bool ExposeDetailedResolutionErrors { get; set; }

        /// <summary>
        /// Types of CLR members reported by <see cref="ObjectWrapper"/> when enumerating properties/serializing <see cref="ObjectWrapper.ToObject"/>.
        /// Supported values are: <see cref="MemberTypes.Field"/>, <see cref="MemberTypes.Property"/>, <see cref="MemberTypes.Method"/>.
        /// All other values are ignored.
        /// </summary>
        public MemberTypes ObjectWrapperReportedMemberTypes { get; set; } = MemberTypes.Field | MemberTypes.Property | MemberTypes.Method;

        /// <summary>
        /// Reported member binding flags when reflecting, defaults to <see cref="BindingFlags.Instance" /> | <see cref="BindingFlags.Public" />.
        /// </summary>
        /// <inheritdoc cref="AllowGetType" path="/remarks"/>
        public BindingFlags ObjectWrapperReportedFieldBindingFlags { get; set; } = BindingFlags.Instance | BindingFlags.Public;

        /// <summary>
        /// Reported member binding flags when reflecting, defaults to <see cref="BindingFlags.Instance" /> | <see cref="BindingFlags.Public" />.
        /// </summary>
        /// <inheritdoc cref="AllowGetType" path="/remarks"/>
        public BindingFlags ObjectWrapperReportedPropertyBindingFlags { get; set; } = BindingFlags.Instance | BindingFlags.Public;

        /// <summary>
        /// Reported member binding flags when reflecting, defaults to <see cref="BindingFlags.Instance" /> | <see cref="BindingFlags.Public" /> | <see cref="BindingFlags.Static" />.
        /// </summary>
        /// <inheritdoc cref="AllowGetType" path="/remarks"/>
        public BindingFlags ObjectWrapperReportedMethodBindingFlags { get; set; } = BindingFlags.Instance | BindingFlags.Public | BindingFlags.Static;

        /// <summary>
        /// Customizes the property keys reported by <see cref="ObjectWrapper"/> when a wrapped CLR object is
        /// enumerated (JavaScript <c>for..in</c>, <c>Object.keys</c>, object spread, <c>JSON.stringify</c>).
        /// When the delegate returns a non-null sequence, those keys replace the default reflected/dictionary
        /// keys for the given target; returning <c>null</c> keeps the default behavior. Reported keys must be
        /// resolvable through the wrapper's normal member/indexer access for their values to be readable.
        /// Defaults to returning <c>null</c>.
        /// </summary>
        public ReportedPropertyKeysDelegate ObjectWrapperReportedPropertyKeys { get; set; } = static (_, _) => null;
    }

    public class ConstraintOptions
    {
        /// <summary>
        /// Registered constraint instances.
        /// </summary>
        /// <remarks>
        /// Every engine built from these options observes these exact instances. Constraints normally
        /// carry per-execution state (a statement counter, a deadline), so a shared instance is only
        /// safe when a single engine is built from the options and it is never used concurrently.
        /// To share one <see cref="Options"/> across several engines, register a factory instead
        /// (<see cref="OptionsExtensions.Constraint(Options, Func{Constraint})"/>) so each engine gets
        /// its own instance; the built-in constraint extension methods already do that.
        /// </remarks>
        public List<Constraint> Constraints { get; } = new();

        /// <summary>
        /// Registered constraint factories. Each engine built from these options invokes every factory
        /// exactly once while constructing, so the constraints — and the per-execution state they carry —
        /// belong to that engine alone.
        /// </summary>
        internal List<Func<Constraint>> ConstraintFactories { get; } = new();

        /// <summary>
        /// Maximum recursion depth allowed, defaults to -1 (no checks).
        /// </summary>
        /// <remarks>
        /// Read once, while the engine is being constructed. Changing it afterwards has no effect on an
        /// engine that already exists — the call stack decides from the same value whether to track depth at
        /// all, so the limit could not be raised later even if every check re-read it.
        /// </remarks>
        public int MaxRecursionDepth { get; set; } = -1;

        /// <summary>
        /// Maximum recursion stack count, defaults to -1 (as-is dotnet stacktrace).
        /// </summary>
        /// <remarks>
        /// Chrome and V8 based engines (ClearScript) that can handle 13955.
        /// When set to a different value except -1, it can reduce slight performance/stack trace readability drawback. (after hitting the engine's own limit),
        /// When max stack size to be exceeded, Engine throws an exception <see cref="JavaScriptException" />.
        /// Read once, while the engine is being constructed; changing it afterwards has no effect on an
        /// engine that already exists.
        /// This lane is probed at the call expression only, so a recursion that reaches a function body by
        /// another route — <c>new</c>, an accessor, a coercion, a Proxy trap — still overflows the native
        /// stack; <see cref="StackOverflowGuard"/> is the one that covers those, and setting this property
        /// takes precedence over it. A direct <c>eval</c> counts as a call, as an indirect one always has.
        /// Native code that a call reaches cannot move to another thread, so a built-in that itself recurses, such as
        /// <c>JSON.stringify</c> of a deeply nested value, still ends in the <c>RangeError</c> of
        /// <see cref="StackOverflowGuard"/> when the stack runs low.
        /// </remarks>
        public int MaxExecutionStackCount { get; set; } = StackGuard.Disabled;

        /// <summary>
        /// Whether the engine probes the remaining native stack — on every entry into an interpreted
        /// function or into <c>eval</c> source, and on every module of a graph being linked or evaluated —
        /// and throws a catchable <c>RangeError: Maximum call stack size exceeded</c> when it is nearly gone.
        /// Defaults to <see langword="false"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Turn this on when the engine runs script you did not write. Without it, an unbounded recursion
        /// ends the host process with a native stack overflow: no <c>catch</c> sees it, no exception is
        /// raised, nothing is logged, and the process is simply gone. With it, the same script raises an
        /// ordinary JavaScript error that the script itself can catch and the engine survives to be used
        /// again. That is the whole trade — a process kill converted into an error value.
        /// </para>
        /// <para>
        /// It measures the stack rather than counting calls, so it covers every route into a function body
        /// rather than only a call expression: <c>new</c>, a getter or setter, a <c>valueOf</c>/<c>toString</c>
        /// coercion, a Proxy trap, a callback a built-in invokes, and a host delegate that re-enters the
        /// engine. Eighteen distinct routes reproduce the overflow, and the engine's older probe sat in the
        /// call expression, so it saw one of them. Measuring also means the depth follows the stack of the
        /// thread the engine runs on, instead of a frame count the host had to guess.
        /// </para>
        /// <para>
        /// A proper tail call in a strict function is exempt, and needs to be: it replaces the caller's
        /// frame rather than stacking one on top, so the recursion runs on a trampoline and consumes no
        /// native stack at all. The probe sits on the entry points that add a frame, never on the loop the
        /// trampoline re-enters, so a strict tail recursion neither pays for it nor is stopped by it. What
        /// remains in scope is everything the trampoline does not carry: sloppy-mode recursion, a call out
        /// of tail position, and the non-call routes above.
        /// </para>
        /// <para>
        /// It is off by default because it is not free. The probe runs at every entry into an interpreted
        /// function, and the benchmark gate measured the recursion rows (<c>Fib</c>, <c>DeepSum</c>,
        /// <c>Tak</c>) 1.7–2.3% slower with it on, agreeing across two order-rotated pairs, with hot shallow
        /// calls unaffected. The rule fixed before that run was that shipping it on by default needed no
        /// call row worse than about 1%, so it ships opt-in. A host whose scripts are all its own can bound
        /// them with <see cref="MaxRecursionDepth"/> and pay nothing; a host sandboxing untrusted input
        /// generally cannot, and a couple of percent on deep recursion is the price of staying alive.
        /// </para>
        /// <para>
        /// It also covers recursion nobody wrote: <c>InnerModuleLinking</c> and <c>InnerModuleEvaluation</c>
        /// descend once per module, so how deep a graph an engine can link and evaluate is otherwise decided
        /// by the calling thread's stack — and exceeding it ends the process (sebastienros/jint#3401). With
        /// this on, a graph too deep to link raises a <c>RangeError</c> naming the module the walk gave up
        /// on, and leaves the engine usable. That half of the guard is <em>not</em> displaced by
        /// <see cref="MaxExecutionStackCount"/>: that limit's own probe sits at the call expression, which no
        /// part of the module pipeline reaches, so there would be nothing in its place. It is a catchable
        /// failure rather than a raised ceiling — the load phase recurses per module as well and is not
        /// probed, so a host serving genuinely deep graphs should still import them on a thread sized for it.
        /// </para>
        /// <para>
        /// It is a backstop, not a policy. <see cref="MaxRecursionDepth"/> counts frames and is checked
        /// before the callee is entered, so where both are configured the recursion limit is what fires;
        /// the probe answers when no limit was set, when the limit was set higher than the thread's stack
        /// can actually hold, and when the limit structurally cannot see the recursion — it counts
        /// occurrences of one function <em>definition</em>, so a recursion whose every level is a function
        /// created for that level (<c>eval</c>, <c>new Function</c>, a host re-running a script) repeats
        /// no definition and never reaches it. <see cref="MaxExecutionStackCount"/> selects the older
        /// continue-on-a-fresh-thread lane instead, and takes precedence over this flag for function entry
        /// when both are set: the probes of native code stay, and a call moves before it reaches one of them.
        /// </para>
        /// <para>
        /// Read once, while the engine is being constructed; changing it afterwards has no effect on an
        /// engine that already exists.
        /// </para>
        /// </remarks>
        public bool StackOverflowGuard { get; set; }

        /// <summary>
        /// Maximum time a Regex is allowed to run, defaults to 10 seconds.
        /// </summary>
        public TimeSpan RegexTimeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>
        /// The largest interval .NET's <see cref="System.Text.RegularExpressions.Regex"/> accepts as a match
        /// timeout: <see cref="int.MaxValue"/> milliseconds, about 24.8 days.
        /// </summary>
        private static readonly TimeSpan _maximumEnforceableRegexTimeout = TimeSpan.FromMilliseconds(int.MaxValue);

        /// <summary>
        /// Reduces a configured regex timeout to the two states a regex engine can be in: an enforceable
        /// interval, or <see cref="System.Text.RegularExpressions.Regex.InfiniteMatchTimeout"/> for untimed.
        /// </summary>
        internal static TimeSpan NormalizeRegexTimeout(TimeSpan timeout)
            => timeout <= TimeSpan.Zero || timeout >= _maximumEnforceableRegexTimeout
                ? System.Text.RegularExpressions.Regex.InfiniteMatchTimeout
                : timeout;

        /// <summary>
        /// Maximum time allowed for unwrapping a Promise and getting its resolved/rejected value.
        /// Defaults to 10 seconds.
        /// </summary>
        public TimeSpan PromiseTimeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>
        /// The maximum size for JavaScript array, defaults to <see cref="uint.MaxValue"/>.
        /// </summary>
        public uint MaxArraySize { get; set; } = uint.MaxValue;

        /// <summary>
        /// How many iterations is Atomics.pause allowed to instruct to wait using <see cref="System.Threading.Thread.SpinWait"/>, defaults to 10 000.
        /// </summary>
        public int MaxAtomicsPauseIterations { get; set; } = 10_000;
    }

    /// <summary>
    /// Host related customization, still work in progress.
    /// </summary>
    public class HostOptions
    {
        internal Func<Engine, Host> Factory { get; set; } = _ => new Host();

        /// <summary>
        /// Whether calling 'eval' with custom code and function constructors taking function code as string is allowed.
        /// Defaults to true.
        /// </summary>
        /// <remarks>
        /// https://tc39.es/ecma262/#sec-hostensurecancompilestrings
        /// </remarks>
        public bool StringCompilationAllowed { get; set; } = true;

        /// <summary>
        /// Possibility to override Jint's default <c>Function.prototype.toString()</c> implementation.
        /// If the callback returns <see langword="null"/>, Jint will use its own default logic.
        /// </summary>
        /// <remarks>
        /// In most cases, the AST node passed to the callback is of type <see cref="IFunction" />.
        /// However, there are some special cases:<br/>
        /// - For class constructors, a node of type <see cref="IClass"/> is passed
        ///   since <c>toString()</c> should return the code of the entire class as per specification.<br/>
        /// - For class methods and getters/setters, a node of type <see cref="MethodDefinition"/> is passed
        ///   since <c>toString()</c> should include the <c>get</c> or <c>set</c> tokens for getters/setters and the member name as per specification.<br/>
        /// - For object methods and getters/setters, a node of type <see cref="ObjectProperty"/> is passed
        ///   since <c>toString()</c> should include the <c>get</c> or <c>set</c> tokens for getters/setters and the member name as per specification.
        /// </remarks>
        public Func<Function, Node, string?> FunctionToStringHandler { get; set; } = (_, _) => null;

        /// <summary>
        /// Gets or sets the hooks that carry host state from where a callback is registered to where it runs. Defaults to <see langword="null"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is how a host tells which logical flow a host call belongs to after an <c>await</c> resumes; see
        /// <see cref="JobCallbackHooks"/>. Left <see langword="null"/>, promise reactions cost nothing extra.
        /// </para>
        /// <para>
        /// Read once, when an engine is constructed. One instance may serve every engine built from these options,
        /// so keep per-engine state keyed by the <see cref="Engine"/> each member receives.
        /// </para>
        /// </remarks>
        public JobCallbackHooks? JobCallbacks { get; set; }
    }

    /// <summary>
    /// Module related customization
    /// </summary>
    public class ModuleOptions
    {
        /// <summary>
        /// Whether to register require function to engine which will delegate to module loader, defaults to false.
        /// </summary>
        public bool RegisterRequire { get; set; }

        /// <summary>
        /// Module loader implementation, by default exception will be thrown if module loading is not enabled.
        /// </summary>
        public IModuleLoader ModuleLoader { get; set; } = FailFastModuleLoader.Instance;
    }

    /// <summary>
    /// JSON.parse / JSON.stringify related customization
    /// </summary>
    public class JsonOptions
    {
        /// <summary>
        /// The maximum depth allowed when parsing JSON files using "JSON.parse",
        /// defaults to 64.
        /// </summary>
        public int MaxParseDepth { get; set; } = 64;
    }

    /// <summary>
    /// Internationalization (Intl) API related customization.
    /// </summary>
    public class IntlOptions
    {
        /// <summary>
        /// Gets or sets the locale data <c>Intl</c> and <c>toLocaleString</c> write with. Defaults to
        /// <see cref="DefaultCldrProvider.Instance"/>, which has the texts of English alone.
        /// </summary>
        /// <remarks>
        /// <c>UseLocalization</c> of the package <c>Jint.Localization</c> sets this to the data of every language CLDR has. To
        /// change single answers, derive from <see cref="DefaultCldrProvider"/>, which can keep the texts of the provider that is
        /// set here. A provider that does not derive from it has the texts of the one it replaces for what its members do not answer, so
        /// set it after calling <c>UseLocalization</c>.
        /// </remarks>
        public ICldrProvider CldrProvider
        {
            get;
            set
            {
                field = value;
                // A provider that a host compiled against an earlier 4.x has no texts to hand over. It keeps those below it, so that
                // one set after UseLocalization is asked for every language, as it was before.
                LocaleData = (value as DefaultCldrProvider)?.LocaleData ?? LocaleData;
            }
        } = DefaultCldrProvider.Instance;

        /// <summary>
        /// The texts that belong to <see cref="CldrProvider"/>, kept beside it so that a formatter reads a field.
        /// </summary>
        internal Native.Intl.Data.CldrDataSet LocaleData { get; private set; } = DefaultCldrProvider.Instance.LocaleData;
    }

    /// <summary>
    /// Temporal API related customization.
    /// </summary>
    public class TemporalOptions
    {
        /// <summary>
        /// Gets or sets the time zones of <c>Temporal</c> and <c>Intl.DateTimeFormat</c>. Defaults to
        /// <see cref="DefaultTimeZoneProvider.Instance"/>, which reads .NET's <see cref="TimeZoneInfo"/>.
        /// </summary>
        /// <remarks>
        /// .NET's zones leave out much of their history on Windows. <c>UseLocalization</c> of the package <c>Jint.Localization</c>
        /// sets this to the tz database's zones, and gives <c>Date</c> the same offsets.
        /// </remarks>
        public ITimeZoneProvider TimeZoneProvider { get; set; } = DefaultTimeZoneProvider.Instance;

        /// <summary>
        /// Calendar provider for non-ISO calendar arithmetic and field conversion.
        /// Defaults to <see cref="DefaultCalendarProvider"/>, the engine's own calendars, some of which use .NET
        /// <see cref="System.Globalization.Calendar"/> subclasses.
        /// </summary>
        /// <remarks>
        /// Set this to a custom <see cref="ICalendarProvider"/> implementation to add a calendar that the
        /// engine does not have, or to answer for one of its calendars with other data.
        /// </remarks>
        public ICalendarProvider CalendarProvider { get; set; } = DefaultCalendarProvider.Instance;
    }
}

/// <summary>
/// Rules for writing values to CLR fields.
/// </summary>
[Flags]
public enum ValueCoercionType
{
    /// <summary>
    /// No coercion will be done. If there's no type converter, and error will be thrown.
    /// </summary>
    None = 0,

    /// <summary>
    /// JS coercion using boolean rules "dog" == true, "" == false, 1 == true, 3 == true, 0 == false, { "prop": 1 } == true etc.
    /// </summary>
    Boolean = 1,

    /// <summary>
    /// JS coercion to numbers, false == 0, true == 1. valueOf functions will be used when available for object instances.
    /// Valid against targets of type: Decimal, Double, Int32, Int64.
    /// </summary>
    Number = 2,

    /// <summary>
    /// JS coercion to strings, toString function will be used when available for objects.
    /// </summary>
    String = 4,

    /// <summary>
    /// All coercion rules enabled.
    /// </summary>
    All = Boolean | Number | String
}

/// <summary>
/// Features that only work partially, if all.
/// </summary>
[Flags]
public enum ExperimentalFeature
{
    /// <summary>
    /// No experimental features enabled.
    /// </summary>
    None = 0,

    /// <summary>
    /// Generator support
    /// </summary>
    [Obsolete("This flag is no longer necessary as generators are fully supported.", error: true)]
    Generators = 1,

    /// <summary>
    /// Wrapping tasks to promises
    /// </summary>
    TaskInterop = 2,

    /// <summary>
    /// All coercion rules enabled.
    /// </summary>
    All = TaskInterop,
}

/// <summary>
/// Strategy for exposing CLR enum values to script code, see <see cref="Options.InteropOptions.EnumConversion"/>.
/// </summary>
public enum EnumConversionMode
{
    /// <summary>
    /// The enum's underlying numeric value is exposed. This is the default.
    /// </summary>
    Number,

    /// <summary>
    /// The enum member name is exposed as a string, as produced by <see cref="object.ToString"/> — a combination
    /// of names for a matching <see cref="FlagsAttribute"/> value, and the numeric value rendered as a string for
    /// a value that has no name. Values converted back to the CLR keep accepting both the name and the number.
    /// </summary>
    String,
}

/// <summary>
/// Strategy for exposing CLR arrays (<c>T[]</c>) to script code, see <see cref="Options.InteropOptions.ArrayConversion"/>.
/// </summary>
public enum ArrayConversionMode
{
    /// <summary>
    /// Each conversion copies the array contents into a new JavaScript array (<c>Array.isArray</c> returns <c>true</c>).
    /// Script-side mutations affect only the copy and CLR-side mutations after the conversion are not visible
    /// through it. Each crossing produces a new independent snapshot unless
    /// <see cref="Options.InteropOptions.TrackObjectWrapperIdentity"/> or
    /// <see cref="Options.InteropOptions.CacheRecentObjectWrappers"/> reuses the earlier one.
    /// </summary>
    Copy,

    /// <summary>
    /// Single-rank arrays are exposed as live wrapper views over the underlying CLR array, the same way wrapped
    /// <see cref="System.Collections.Generic.List{T}"/> instances already behave: element reads and writes go
    /// straight to the array in both directions, and wrapper identity across repeated crossings follows the same
    /// caches as other wrapped objects (<see cref="Options.InteropOptions.TrackObjectWrapperIdentity"/> /
    /// <see cref="Options.InteropOptions.CacheRecentObjectWrappers"/>). An array crossing under a non-array
    /// declared type keeps honoring that contract (for example a member typed <c>IReadOnlyList&lt;T&gt;</c>
    /// produces a read-only view).
    /// <para>
    /// The view is array-like — iteration, <c>Array.prototype</c> methods, index-key enumeration
    /// (<c>Object.keys</c> / <c>for-in</c>), out-of-range reads yielding <c>undefined</c> and JSON
    /// serialization as an array all work — but it is not a JavaScript array: <c>Array.isArray</c> returns
    /// <c>false</c> (while <c>instanceof Array</c> is <c>true</c> through the attached prototype), and because
    /// CLR arrays are fixed-size the view behaves like an integer-indexed exotic object: resizing attempts
    /// (growing writes, <c>push</c>/<c>pop</c>, <c>length</c> writes) throw a <c>TypeError</c>, and like for
    /// typed arrays, <c>shift</c>/<c>splice</c> may move elements before their length change throws.
    /// Multi-dimensional arrays are not supported by the view and behave as under <see cref="Copy"/>.
    /// </para>
    /// </summary>
    LiveView,
}

/// <summary>
/// Strategy for exposing a CLR sequence that is only an <see cref="System.Collections.Generic.IEnumerable{T}"/> to
/// script code, see <see cref="Options.InteropOptions.EnumerableConversion"/>.
/// </summary>
public enum EnumerableConversionMode
{
    /// <summary>
    /// The sequence is exposed as an opaque wrapper carrying <c>Symbol.iterator</c>. It is enumerated only when
    /// script asks it to be — <c>for-of</c>, spread, <c>Array.from</c> — and each of those enumerates it again,
    /// exactly as enumerating the sequence from CLR code would. It is not array-like: it has no <c>length</c>, no
    /// index access, and no <c>Array.prototype</c>, so the natives every JavaScript author expects on a list are
    /// absent unless a registered extension method supplies them. This is the default.
    /// </summary>
    Lazy,

    /// <summary>
    /// The sequence is enumerated once, when it crosses into script, and exposed as a fixed-size array-like view
    /// over that snapshot — <c>length</c>, index reads, <c>Array.prototype</c> and JSON serialization as an array
    /// all work, while <c>Array.isArray</c> stays <c>false</c> just as for a wrapped <c>T[]</c>.
    /// <para>
    /// Two consequences follow from enumerating eagerly, and they are the reason this is not the default. The
    /// sequence's side effects happen at the crossing rather than when script first looks, and a sequence that
    /// never ends never returns. Later CLR-side changes are not observed either: the view is a snapshot, and
    /// writes through it reach only the snapshot. Sequences that already have a count
    /// (<see cref="System.Collections.Generic.ICollection{T}"/>, <see cref="System.Collections.Generic.IList{T}"/>,
    /// <c>T[]</c>) and dictionaries are never snapshotted; they keep their existing, live exposure.
    /// </para>
    /// </summary>
    Snapshot,
}
