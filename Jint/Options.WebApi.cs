#if NET8_0_OR_GREATER
using System.Diagnostics.CodeAnalysis;
using Jint.Native;
using Jint.Runtime;
using Jint.WebApi;
using Jint.WebApi.Fetch;

namespace Jint;

public sealed partial class Options
{
    /// <summary>
    /// Opt-in WHATWG web platform APIs (<c>console</c>, <c>DOMException</c>, …). Nothing here is installed
    /// unless <see cref="WebApiOptions.Features"/> names it, so a default engine is byte-for-byte the engine
    /// it was before these existed.
    /// <para>
    /// <b>Requires .NET 8 or higher.</b> The whole surface is compiled only for <c>net8.0</c> and later; on
    /// <c>net472</c>, <c>netstandard2.0</c> and <c>netstandard2.1</c> the property does not exist at all.
    /// </para>
    /// </summary>
    /// <remarks>
    /// <para>
    /// Reachable through <see cref="WebApiOptionsExtensions.UseWebApis(Options)"/> and friends, which is the
    /// spelling most hosts want. The group is here for the settings those extensions do not name.
    /// </para>
    /// <para>
    /// Like every option group it is allocated on first touch, so a host that never asks for a web API pays
    /// nothing for the group existing — <see cref="Apply"/> reads the backing field and never forces it.
    /// Touching the property is therefore a host-thread act like any other option mutation; an engine build
    /// never does it.
    /// </para>
    /// </remarks>
    public WebApiOptions WebApi => Materialize(ref _webApi, ref _readOnly);

    private WebApiOptions? _webApi;

    /// <summary>
    /// Returns a copy of these options whose web-API subtree is shared with nothing, so that a host callback
    /// writing to it reaches the one engine that asked for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>Engine.WebApi.Enable</c> is the only caller, and it takes this copy before it runs the
    /// host's configuration callback. Every other group stays shared by reference: they are frozen, nothing
    /// this door can reach writes to them, and copying them would cost an engine build's worth of allocations
    /// to change nothing.
    /// </para>
    /// <para>
    /// A null <see cref="_webApi"/> is left null rather than materialized — the copy's own accessor will
    /// create it, born frozen, exactly as any other post-freeze group access does.
    /// </para>
    /// </remarks>
    internal Options CloneWithPrivateWebApiOptions()
    {
        var clone = (Options) MemberwiseClone();

        // TimeSystem memoizes inside its own getter, so a null field here would let the copy and the
        // original each build one and hand two engines two different clocks. Freezing resolves it and this
        // only ever runs on an engine's own frozen options, so the read is a read; it stays because the
        // invariant is the copy's, not the freeze's.
        clone._createdTimeSystem = TimeSystem;

        // Every part of the copy carries the source's frozen state on its own: the groups through
        // MemberwiseClone, and the registries through OptionsList<T>.Clone. That is what keeps the live door
        // to setting a value rather than growing a registry.
        clone._webApi = _webApi?.Clone();

        return clone;
    }

    /// <summary>
    /// Configuration for the opt-in web platform APIs. Requires .NET 8 or higher.
    /// </summary>
    /// <remarks>
    /// Like every other <see cref="Options"/> group this may be shared by any number of engines, including
    /// concurrent ones: nothing on it is engine-affine. The one obligation that carries is on
    /// <see cref="ConsoleOptions.Sink"/> — see its documentation.
    /// </remarks>
    public sealed partial class WebApiOptions
    {
        /// <summary>
        /// Which web APIs this engine exposes. Defaults to <see cref="WebApiFeatures.None"/>, which installs
        /// nothing at all — not even <c>DOMException</c>.
        /// </summary>
        /// <remarks>
        /// Read once, when an engine is built, so this is the set an engine <i>starts</i> with rather than the
        /// set it has: it always reads back exactly what the host asked for, while the engine additionally
        /// carries the feature closure, and a host may turn further features on afterwards with
        /// <c>Engine.WebApi.Enable</c>. What a given engine actually has is
        /// <c>engine.WebApi.Features</c>.
        /// </remarks>
        public WebApiFeatures Features
        {
            get;
            set
            {
                ThrowIfReadOnly();
                field = value;
                _registration = Jint.WebApi.WebApiRegistration.Apply;
            }
        }

        private Action<Options, Engine>? _registration;

        /// <summary>
        /// What installs the web APIs on an engine, or null when the host set neither <see cref="Features"/> nor
        /// <see cref="DiagnosticsOptions.Sink"/>.
        /// </summary>
        /// <remarks>
        /// Only those two setters name <c>WebApiRegistration</c>. It reaches every web API and .NET's HTTP and
        /// cryptography with them, so a direct call from <c>Options.Apply</c> would keep all of it in a trimmed or
        /// Native AOT application that enables none (<c>Jint.TrimmedExample</c> checks this).
        /// </remarks>
        internal Action<Options, Engine>? Registration => _registration ?? _diagnostics?._registration;

        /// <summary>
        /// Settings for the <c>console</c> object, installed when <see cref="Features"/> contains
        /// <see cref="WebApiFeatures.Console"/>.
        /// </summary>
        public ConsoleOptions Console => Materialize(ref _console, ref _readOnly);

        private ConsoleOptions? _console;

        /// <summary>
        /// Settings for the timer functions, installed when <see cref="Features"/> contains
        /// <see cref="WebApiFeatures.Timers"/>.
        /// </summary>
        public TimerOptions Timers => Materialize(ref _timers, ref _readOnly);

        private TimerOptions? _timers;

        /// <summary>
        /// Settings for <c>fetch</c>, installed when <see cref="Features"/> contains
        /// <see cref="WebApiFeatures.Fetch"/> — which <see cref="WebApiFeatures.Default"/> never does.
        /// </summary>
        public FetchOptions Fetch => Materialize(ref _fetch, ref _readOnly);

        private FetchOptions? _fetch;

        /// <summary>
        /// Settings for <c>XMLHttpRequest</c>, installed when <see cref="Features"/> contains
        /// <see cref="WebApiFeatures.XmlHttpRequest"/> — which <see cref="WebApiFeatures.Default"/> never does.
        /// </summary>
        public XhrOptions Xhr => Materialize(ref _xhr, ref _readOnly);

        private XhrOptions? _xhr;

        /// <summary>
        /// Settings for the <c>navigator</c> object, installed when <see cref="Features"/> contains
        /// <see cref="WebApiFeatures.Navigator"/>.
        /// </summary>
        public NavigatorOptions Navigator => Materialize(ref _navigator, ref _readOnly);

        private NavigatorOptions? _navigator;

        /// <summary>
        /// Where the engine reports script errors nobody caught. Unlike everything else in this group it is
        /// not tied to a feature flag: setting <see cref="DiagnosticsOptions.Sink"/> arms the channel by
        /// itself, and <see cref="WebApiFeatures.Reporting"/> additionally gives script the
        /// <c>reportError</c> function that feeds it.
        /// </summary>
        public DiagnosticsOptions Diagnostics => Materialize(ref _diagnostics, ref _readOnly);

        private DiagnosticsOptions? _diagnostics;

        /// <summary>
        /// Settings for <c>localStorage</c> and <c>sessionStorage</c>, installed when <see cref="Features"/>
        /// contains <see cref="WebApiFeatures.Storage"/>.
        /// </summary>
        public StorageOptions Storage => Materialize(ref _storage, ref _readOnly);

        private StorageOptions? _storage;

        /// <summary>
        /// Settings for private IndexedDB storage, used when <see cref="Features"/> contains <see cref="WebApiFeatures.IndexedDb"/>.
        /// </summary>
        public IndexedDbOptions IndexedDb => Materialize(ref _indexedDb, ref _readOnly);

        private IndexedDbOptions? _indexedDb;

        /// <summary>
        /// Settings for the <c>caches</c> object, installed when <see cref="Features"/> contains
        /// <see cref="WebApiFeatures.CacheApi"/> — which <see cref="WebApiFeatures.Default"/> never does.
        /// </summary>
        public CacheOptions Cache => Materialize(ref _cache, ref _readOnly);

        private CacheOptions? _cache;

        /// <summary>
        /// Settings for channel messaging, installed when <see cref="Features"/> contains
        /// <see cref="WebApiFeatures.Messaging"/>.
        /// </summary>
        public MessagingOptions Messaging => Materialize(ref _messaging, ref _readOnly);

        private MessagingOptions? _messaging;

        /// <summary>
        /// Settings for <c>Worker</c>, installed when <see cref="Features"/> contains
        /// <see cref="WebApiFeatures.Workers"/> — which <see cref="WebApiFeatures.Default"/> never does — and
        /// <see cref="Options.WorkerOptions.Provider"/> names a provider.
        /// </summary>
        public WorkerOptions Workers => Materialize(ref _workers, ref _readOnly);

        private WorkerOptions? _workers;

        /// <summary>
        /// Settings for the Web Locks API, installed when <see cref="Features"/> contains
        /// <see cref="WebApiFeatures.WebLocks"/>.
        /// </summary>
        public WebLocksOptions Locks => Materialize(ref _locks, ref _readOnly);

        private WebLocksOptions? _locks;

        internal WebApiOptions Clone()
        {
            // MemberwiseClone would share the sub-groups with the original, which is exactly what the
            // untrusted-code profile's private snapshot must not do. A sub-group nobody materialized stays
            // unmaterialized in the copy.
            var clone = (WebApiOptions) MemberwiseClone();
            clone._console = _console?.Clone();
            clone._timers = _timers?.Clone();
            clone._fetch = _fetch?.Clone();
            clone._xhr = _xhr?.Clone();
            clone._navigator = _navigator?.Clone();
            clone._diagnostics = _diagnostics?.Clone();
            clone._storage = _storage?.Clone();
            clone._indexedDb = _indexedDb?.Clone();
            clone._cache = _cache?.Clone();
            clone._messaging = _messaging?.Clone();
            clone._workers = _workers?.Clone();
            clone._locks = _locks?.Clone();
            return clone;
        }
    }

    /// <summary>
    /// Settings for the <c>Messaging</c> feature — today, which <c>BroadcastChannel</c> objects can hear each
    /// other. Requires .NET 8 or higher.
    /// </summary>
    /// <remarks>
    /// Nothing here is needed for <c>MessageChannel</c>, <c>MessagePort</c> or <c>MessageEvent</c>: a port pair
    /// is entangled by construction, and the cross-engine form of one is
    /// <c>Engine.WebApi.CreateMessagePortPair</c> rather than an option. A <c>BroadcastChannel</c> has no
    /// pair to be entangled with — it addresses a <i>name</i> — so which channels are in earshot of each other
    /// is the one thing about it a host has to be able to say.
    /// </remarks>
    public sealed partial class MessagingOptions
    {
        /// <summary>
        /// Which <c>BroadcastChannel</c> objects can hear each other: one broker is one agent cluster and one
        /// origin. <see langword="null"/> — the default — gives each engine a private broker of its own, so
        /// channels created on one engine hear each other and nothing crosses an engine boundary.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Assign one instance to an <see cref="Options"/> object several engines are built from — or the same
        /// instance to several <see cref="Options"/> objects — and those engines broadcast to each other. A
        /// broker is thread-safe, so the engines may run concurrently; what crosses between them is a
        /// serialization record and never a <c>JsValue</c>, and delivery still happens on the receiving
        /// engine's own pump. See <see cref="BroadcastChannelBroker"/>, including what it keeps alive.
        /// </para>
        /// <para>
        /// Read once, when the engine is built.
        /// </para>
        /// </remarks>
        public BroadcastChannelBroker? Broker { get; set { ThrowIfReadOnly(); field = value; } }

        internal MessagingOptions Clone() => (MessagingOptions) MemberwiseClone();
    }

    /// <summary>
    /// Settings for the <c>WebLocks</c> feature — which engines coordinate through one lock space.
    /// Requires .NET 8 or higher.
    /// </summary>
    /// <remarks>
    /// There is one setting, for the same reason <see cref="MessagingOptions"/> has one: a lock addresses a
    /// <i>name</i> rather than a peer, so which engines are in earshot of each other is the one thing about
    /// it a host has to be able to say.
    /// </remarks>
    public sealed partial class WebLocksOptions
    {
        /// <summary>
        /// Creates the group with its defaults, which is what an engine that names none of them gets.
        /// </summary>
        /// <remarks>
        /// Declared rather than left implicit because <c>Jint.Tests.PublicInterface</c>'s allowlist of
        /// undocumented public declarations may only ever shrink, and every other option group's constructor
        /// is already on it.
        /// </remarks>
        public WebLocksOptions()
        {
        }

        /// <summary>
        /// Which engines share one lock space: one manager is one agent cluster and one origin.
        /// <see langword="null"/> — the default — gives each engine a private manager of its own, so a
        /// script still serializes against itself and nothing crosses an engine boundary.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Assign one instance to an <see cref="Options"/> object several engines are built from — or the
        /// same instance to several <see cref="Options"/> objects — and those engines queue behind each
        /// other's locks. A manager is thread-safe, so the engines may run concurrently; what crosses
        /// between them is a resource name, a mode and a client id and never a <c>JsValue</c>, and a grant
        /// still arrives on the receiving engine's own pump. See <see cref="LockManager"/>, including what
        /// it keeps alive and what a never-pumped engine does to everyone sharing it.
        /// </para>
        /// <para>
        /// <b>A worker does not inherit it.</b> <see cref="WorkerRequest.CreateDefaultOptions"/> leaves this
        /// unset exactly as it leaves <see cref="MessagingOptions.Broker"/> unset, so a provider that wants
        /// a window and its workers to be one agent cluster — which is what a browser gives them — assigns
        /// this manager to the options it builds the worker from.
        /// </para>
        /// <para>
        /// Read once, when the engine is built.
        /// </para>
        /// </remarks>
        public LockManager? Manager { get; set { ThrowIfReadOnly(); field = value; } }

        internal WebLocksOptions Clone() => (WebLocksOptions) MemberwiseClone();
    }

    /// <summary>
    /// Settings for the <c>navigator</c> object. Requires .NET 8 or higher.
    /// </summary>
    /// <remarks>
    /// Like every other option group this may be shared by any number of engines, including concurrent ones:
    /// nothing on it is engine-affine.
    /// </remarks>
    public sealed partial class NavigatorOptions
    {
        /// <summary>
        /// Creates the group with its defaults, which is what an engine that names none of them gets.
        /// </summary>
        /// <remarks>
        /// Declared rather than left implicit because <c>Jint.Tests.PublicInterface</c>'s allowlist of
        /// undocumented public declarations may only ever shrink, and every other option group's constructor
        /// is already on it.
        /// </remarks>
        public NavigatorOptions()
        {
        }

        /// <summary>
        /// What <c>navigator.userAgent</c> answers. <see langword="null"/> or the empty string — the default —
        /// is the engine's own product token, <c>Jint/&lt;version&gt;</c>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The default is deliberately the truth</b>: a script that
        /// branches on the runtime it is on should get the runtime it is on, and an embedded interpreter
        /// claiming to be a browser is a lie a page cannot check. The host that this is wrong for is a
        /// <i>browser</i> — a page's scripts sniff <c>navigator.userAgent</c>, and CDP's
        /// <c>Emulation.setUserAgentOverride</c> exists to set it — so naming one is the host's decision to
        /// make explicitly rather than a default anybody inherits.
        /// </para>
        /// <para>
        /// Read once, when the engine is built; <see cref="Engine.WebApiOperations.UserAgent"/> is the same
        /// value afterwards and may be moved on a live engine, which is what an override a client sets
        /// between navigations needs.
        /// </para>
        /// <para>
        /// It names <i>script's</i> answer alone. What a request carries is
        /// <see cref="FetchOptions.UserAgent"/>, which defaults to the same token — an engine that says one
        /// thing to script and another on the wire is a defect, so a host naming one usually names both.
        /// </para>
        /// </remarks>
        public string? UserAgent { get; set { ThrowIfReadOnly(); field = value; } }

        internal NavigatorOptions Clone() => (NavigatorOptions) MemberwiseClone();
    }

    /// <summary>
    /// Settings for <c>Worker</c>: who builds the engine a worker runs on, and the two per-engine backstops
    /// that keep a script from manufacturing engines and queues without bound. Requires .NET 8 or higher.
    /// </summary>
    /// <remarks>
    /// Like every other option group this may be shared by any number of engines, including concurrent ones.
    /// Sharing one <see cref="Provider"/> between them is the normal case — see <see cref="WorkerProvider"/>
    /// for how a provider serving a pool reaches per-request policy.
    /// </remarks>
    public sealed partial class WorkerOptions
    {
        /// <summary>
        /// The host's answer to <c>new Worker(...)</c>. <see langword="null"/> — the default — leaves the
        /// <c>Worker</c> global uninstalled even when <see cref="WebApiFeatures.Workers"/> is on, so
        /// <c>typeof Worker === 'undefined'</c>: the family's absent-rather-than-throwing convention.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A worker needs a thread and a pump, and Jint never starts either, so there is no default provider
        /// and there cannot be one. See <see cref="WorkerProvider"/> for what a provider owes and for how a
        /// pooled host reaches per-request policy from one.
        /// </para>
        /// <para>
        /// Read once, when the engine is built.
        /// </para>
        /// </remarks>
        public WorkerProvider? Provider { get; set { ThrowIfReadOnly(); field = value; } }

        /// <summary>
        /// How many live worker connections one engine may have at once. Defaults to 16. A
        /// <c>new Worker(...)</c> beyond it throws a <c>QuotaExceededError</c>
        /// (https://webidl.spec.whatwg.org/#quotaexceedederror) whose <c>quota</c> is this value and whose
        /// <c>requested</c> is the count the refused creation would have reached — the script sees a normal
        /// exception it can catch, and the engine stays usable.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>A per-engine backstop, not the policy.</b> The policy is the provider, which can refuse anything
        /// by returning <see langword="null"/>; a process-wide or per-tenant budget is the provider's own
        /// counter, which <see cref="WorkerRequest.Depth"/> and <see cref="WorkerRequest.LiveWorkerCount"/>
        /// exist to feed. This value bounds one engine's list of children and, on its own, nothing about a
        /// tree — which is a second reason nesting is off by default.
        /// </para>
        /// <para>
        /// Sixteen is where the browsers converged (Chrome allowed 16 per tab, Firefox 20, Opera refused the
        /// seventeenth), and the standard explicitly permits refusing on resource grounds. Read once, when the
        /// engine is built. There is no "unlimited" sentinel: <see cref="int.MaxValue"/> is the way to spell
        /// effectively unbounded, and a value of zero or less refuses every worker.
        /// </para>
        /// </remarks>
        public int MaxWorkers { get; set { ThrowIfReadOnly(); field = value; } } = 16;

        /// <summary>
        /// How many messages may sit undelivered in one direction of one worker connection. Defaults to
        /// 16384. A <c>postMessage</c> that would exceed it throws a <c>QuotaExceededError</c>
        /// (https://webidl.spec.whatwg.org/#quotaexceedederror).
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>A generous backstop against a never-pumped worker, not flow control.</b> Nothing else bounds a
        /// port's queue, and a worker whose host stops pumping — or whose module is stuck on a load that never
        /// settles — otherwise grows the sender's live set by one serialization record per message,
        /// indefinitely, with the whole receiving engine reachable from it. The number is deliberately far
        /// above any working queue depth: a program that reaches it has a stuck receiver, not a fast sender,
        /// and a host that wants back-pressure builds it out of messages of its own rather than out of this
        /// cap.
        /// </para>
        /// <para>
        /// Read once, when the engine is built. <see cref="int.MaxValue"/> spells effectively unbounded, and a
        /// value of zero or less refuses every message.
        /// </para>
        /// </remarks>
        public int MaxQueuedMessages { get; set { ThrowIfReadOnly(); field = value; } } = 16384;

        internal WorkerOptions Clone() => (WorkerOptions) MemberwiseClone();
    }

    /// <summary>
    /// Configures private in-memory IndexedDB storage on .NET 8 or later.
    /// </summary>
    public sealed partial class IndexedDbOptions
    {
        /// <summary>
        /// Creates IndexedDB settings with a 50 MiB retained-data quota.
        /// </summary>
        public IndexedDbOptions()
        {
        }

        /// <summary>
        /// Gets or sets the retained-data quota across this engine's IndexedDB databases, in bytes; defaults to 50 MiB.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Captured when the engine first uses IndexedDB. Configure before first use, including through
        /// <c>Engine.WebApi.Enable</c>. Browser-managed stores use their own quota instead.
        /// </para>
        /// <para>
        /// Nonnegative; zero refuses database creation, and <see cref="long.MaxValue"/> explicitly removes
        /// the practical quota. A commit exceeding it aborts with <c>QuotaExceededError</c>.
        /// </para>
        /// <para>
        /// Counts committed serialized values, keys, indexes and metadata, not peak CLR allocations.
        /// Data and its charge survive global snapshot restores; deleting data releases its charge.
        /// </para>
        /// </remarks>
        public long MaxBytes
        {
            get;
            set
            {
                ThrowIfReadOnly();
                if (value < 0) Throw.ArgumentOutOfRangeException(nameof(value), "IndexedDB quota must be nonnegative.");
                field = value;
            }
        } = 50 * 1024 * 1024;

        internal IndexedDbOptions Clone() => (IndexedDbOptions) MemberwiseClone();
    }

    /// <summary>
    /// Settings for the <c>localStorage</c> and <c>sessionStorage</c> globals. Requires .NET 8 or higher.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Storage is not in <see cref="WebApiFeatures.Default"/>.</b> Like <c>fetch</c> it has to be asked
    /// for by name — <see cref="WebApiOptionsExtensions.UseStorage(Options)"/> — because it is the one web
    /// API that hands a script somewhere to <i>keep</i> things. A host that says "give me the web APIs"
    /// expects globals, not a place where the script it ran last week left data for the script it runs now;
    /// with a host-supplied provider that is exactly what this is, and even the in-box default gives a
    /// script state that outlives an evaluation. Everything in <see cref="WebApiFeatures.Default"/> is
    /// surprise-free in that sense, and this is how it stays that way.
    /// </para>
    /// <para>
    /// The two providers are read once, when the engine is built. Assigning the same instance to both makes
    /// <c>localStorage</c> and <c>sessionStorage</c> one store, which is a thing a browser can never do and
    /// is occasionally what a host wants.
    /// </para>
    /// </remarks>
    public sealed partial class StorageOptions
    {
        /// <summary>
        /// Five mebibytes: the quota browsers converged on, and what a defaulted
        /// <see cref="InMemoryStorageProvider"/> is built with.
        /// </summary>
        internal const long DefaultMaxTotalBytes = 5 * 1024 * 1024;

        /// <summary>
        /// The map behind <c>localStorage</c>. <see langword="null"/> — the default — gives each engine its
        /// own <see cref="InMemoryStorageProvider"/>, which stores nothing anywhere and dies with the engine.
        /// </summary>
        /// <remarks>
        /// <b>Persistence and cross-engine sharing are entirely the provider's business.</b> Assign an
        /// instance of your own to put storage on disk, in a database or in a per-tenant cache; assign one
        /// instance to an <see cref="Options"/> object several engines share to give them one store, and
        /// remember that a provider reached from concurrently running engines must be thread-safe.
        /// </remarks>
        public StorageProvider? LocalStorageProvider { get; set { ThrowIfReadOnly(); field = value; } }

        /// <summary>
        /// The map behind <c>sessionStorage</c>. <see langword="null"/> — the default — gives each engine its
        /// own <see cref="InMemoryStorageProvider"/>, separate from <c>localStorage</c>'s.
        /// </summary>
        /// <remarks>
        /// With the in-box provider the two globals differ only in that they are two stores: the lifetime
        /// difference the names carry in a browser is something only a host-supplied provider can express.
        /// </remarks>
        public StorageProvider? SessionStorageProvider { get; set { ThrowIfReadOnly(); field = value; } }

        /// <summary>
        /// The quota a defaulted <see cref="InMemoryStorageProvider"/> enforces, in the UTF-16 bytes its
        /// documentation describes. Defaults to five mebibytes. A <c>setItem</c> that would exceed it throws
        /// a <c>QuotaExceededError</c> (https://webidl.spec.whatwg.org/#quotaexceedederror) the script can
        /// catch, whose <c>quota</c> is this value and whose <c>requested</c> is the size the refused write
        /// would have taken the store to.
        /// </summary>
        /// <remarks>
        /// Read once, when the engine is built, and only for a provider this engine defaulted: a
        /// host-supplied provider enforces whatever limit it likes and this value never reaches it. There is
        /// no "unlimited" sentinel — <see cref="long.MaxValue"/> is how that is spelled.
        /// </remarks>
        public long MaxTotalBytes { get; set { ThrowIfReadOnly(); field = value; } } = DefaultMaxTotalBytes;

        internal StorageOptions Clone() => (StorageOptions) MemberwiseClone();
    }

    /// <summary>
    /// Settings for the Cache API: where a script's cached request/response pairs are kept. Requires .NET 8
    /// or higher.
    /// </summary>
    /// <remarks>
    /// Like every other option group this may be shared by any number of engines, including concurrent ones.
    /// Sharing one <see cref="Provider"/> between them is what makes them share a cache, and such a provider
    /// must be thread-safe — see <see cref="CacheStorageProvider"/>.
    /// </remarks>
    public sealed partial class CacheOptions
    {
        /// <summary>
        /// Where the caches live, or <see langword="null"/> to give each engine a private
        /// <see cref="InMemoryCacheStorageProvider"/> of its own.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The default is deliberately per engine rather than one instance on this options object: two
        /// engines built from one shared <see cref="Options"/> would otherwise see each other's cached data,
        /// which is not something a host asking for a web API should inherit. Sharing is what assigning a
        /// provider here is <i>for</i>, and it is then an explicit act.
        /// </para>
        /// <para>
        /// <b>The default has no quota</b>, so a script can go on caching until the process runs out of
        /// memory; a host running untrusted script implements <see cref="CacheStorageProvider"/> and throws
        /// <see cref="CacheQuotaExceededException"/> to impose one. Cached data also survives
        /// <c>Engine.Advanced.RestoreGlobalSnapshot</c>, which reverts the engine's global bindings and not
        /// host storage.
        /// </para>
        /// <para>
        /// Read once, when the engine is built.
        /// </para>
        /// </remarks>
        public CacheStorageProvider? Provider { get; set { ThrowIfReadOnly(); field = value; } }

        internal CacheOptions Clone() => (CacheOptions) MemberwiseClone();
    }

    /// <summary>
    /// Settings for <c>fetch</c>: which requests it may make, how large an answer it will read and how long it
    /// will wait. Requires .NET 8 or higher.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Enabling <c>fetch</c> gives the script the host's network position.</b> Anything the host process can
    /// reach — an internal service, a cloud metadata endpoint, a database admin port — a script can reach too
    /// unless something here says otherwise. The defaults bound the obvious resource questions (size, time,
    /// concurrency) and restrict the scheme, but they cannot know which <i>hosts</i> are legitimate: that is
    /// what <see cref="UrlFilter"/> is for, and a deployment exposed to untrusted script wants one.
    /// </para>
    /// <para>
    /// <b><see cref="WebApiFeatures.WebSocket"/> reads this group too</b>, because a socket is outbound
    /// access to the same hosts from the same process. <see cref="AllowedSchemes"/> admits <c>ws</c> wherever
    /// it admits <c>http</c> and <c>wss</c> wherever it admits <c>https</c> (naming <c>ws</c> or <c>wss</c>
    /// outright works too); <see cref="UrlFilter"/> is shown the <c>ws:</c> URL itself;
    /// <see cref="MaxResponseBytes"/> is the ceiling on one incoming message and on the bytes <c>send()</c>
    /// may have unwritten; <see cref="MaxConcurrentRequests"/> is how many sockets one engine may have open,
    /// counted separately from the requests in flight; <see cref="Timeout"/> bounds the opening and
    /// closing handshakes rather than the connection, which is meant to be long-lived; and
    /// <see cref="UserAgent"/> is carried by the opening handshake, which is an HTTP request like any other.
    /// The other three members are about HTTP alone and a socket ignores them: <see cref="HttpClient"/>,
    /// <see cref="HttpClientFactory"/> and <see cref="MaxRedirects"/> — the WebSocket handshake is not
    /// allowed to be redirected at all.
    /// </para>
    /// <para>
    /// Like every other option group this may be shared by any number of engines, including concurrent ones:
    /// nothing on it is engine-affine. Two members carry a thread-safety obligation, because they are called
    /// from whichever thread the HTTP stack happens to be on — see <see cref="UrlFilter"/> and
    /// <see cref="HttpClientFactory"/>.
    /// </para>
    /// <para>
    /// <b>Not only <c>fetch</c> reads this.</b> <see cref="WebApiFeatures.EventSource"/> is a second, separate
    /// grant of outbound network access and takes its transport and its policy from here too; three members
    /// mean something different for a stream than for a document, and that flag's documentation says which.
    /// </para>
    /// </remarks>
    public sealed partial class FetchOptions
    {
        /// <summary>
        /// The <see cref="System.Net.Http.HttpClient"/> every request goes through, or <see langword="null"/>
        /// to use a lazily-created client Jint shares process-wide.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Supplying one is how a host takes control of the transport: a <c>DelegatingHandler</c> is the seam
        /// for authentication, per-tenant headers, logging and test doubles, and owning the client is how a
        /// host controls its lifetime — the shared default is deliberately never disposed.
        /// </para>
        /// <para>
        /// Jint drives redirects itself so that every hop is re-checked against <see cref="AllowedSchemes"/>
        /// and <see cref="UrlFilter"/>; a client whose handler has <c>AllowAutoRedirect</c> left on would
        /// follow them underneath that check, so set it to <see langword="false"/> on a handler you supply.
        /// </para>
        /// </remarks>
        public System.Net.Http.HttpClient? HttpClient { get; set { ThrowIfReadOnly(); field = value; } }

        /// <summary>
        /// A per-request source of <see cref="System.Net.Http.HttpClient"/>s, which wins over
        /// <see cref="HttpClient"/> when both are set.
        /// </summary>
        /// <remarks>
        /// Called on the engine's thread, once per <c>fetch</c> call, before anything is sent — so it may read
        /// per-request host state through <c>engine.HostDefined</c>, which is how a multi-tenant host
        /// hands each tenant its own <c>IHttpClientFactory</c>-managed client. It must not return
        /// <see langword="null"/>, and it must not block: it runs while the calling script is suspended.
        /// </remarks>
        public Func<Engine, System.Net.Http.HttpClient>? HttpClientFactory { get; set { ThrowIfReadOnly(); field = value; } }

        /// <summary>
        /// The URL schemes a request may use. Defaults to <c>https</c> and <c>http</c>; a request to anything
        /// else is refused with a <c>TypeError</c> before a socket is opened.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Compared ASCII-case-insensitively against the scheme the WHATWG URL parser produced, which is
        /// already lowercased. Emptying the list refuses every request. Read once per request, so a host may
        /// change it between evaluations; it is not read on a background thread.
        /// </para>
        /// <para>
        /// <b><c>blob:</c> and <c>data:</c> URLs are answered by the engine itself, not the transport</b> —
        /// by <c>fetch</c>, <c>XMLHttpRequest</c> and <c>EventSource</c> — so this list,
        /// <see cref="UrlFilter"/> and <see cref="Observer"/> never see them, and they work with the list
        /// narrowed or emptied. <see cref="MaxResponseBytes"/> still bounds a <c>data:</c> body, and an
        /// <c>EventSource</c>'s <c>blob:</c> one, and a redirect to either scheme is always refused.
        /// </para>
        /// </remarks>
        public OptionsList<string> AllowedSchemes { get; private set; } = new("Options.WebApi.Fetch.AllowedSchemes") { "https", "http" };

        /// <summary>
        /// The last word on whether a request may be made. Defaults to allowing everything the scheme list
        /// already admitted.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Re-run on every redirect hop</b>, which is the point: a filter that only saw the first URL would
        /// be defeated by a server answering <c>302 Location: http://169.254.169.254/</c>. The <see cref="Uri"/>
        /// passed is the absolute URL about to be requested. A <c>blob:</c> or <c>data:</c> URL is never passed,
        /// because the engine answers it without a request; see <see cref="AllowedSchemes"/>.
        /// </para>
        /// <para>
        /// <b>Must be thread-safe and must not block.</b> The first call is on the engine's thread; the
        /// redirect calls are on whichever thread the HTTP stack completed the previous hop on. It must not
        /// touch the <see cref="Engine"/> — the engine is not thread-safe, and the script that started the
        /// fetch may be running.
        /// </para>
        /// <para>
        /// Refusing is a <c>TypeError</c> rejection carrying no detail about why, which is deliberate: a
        /// message naming the rule would let a script map the host's internal network by probing it.
        /// </para>
        /// </remarks>
        public Func<Uri, bool> UrlFilter { get; set { ThrowIfReadOnly(); field = value; } } = static _ => true;

        /// <summary>
        /// Whether a request to a port that the Fetch Standard blocks is refused. Defaults to
        /// <see langword="true"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// https://fetch.spec.whatwg.org/#port-blocking lists the ports of other protocols, such as 22 (ssh),
        /// 25 (smtp) and 6000 (x11), so that a script cannot make an HTTP request talk to one of their servers.
        /// The default ports 80 and 443 are not on the list. It is checked for every hop of a <c>fetch</c>, an
        /// <c>XMLHttpRequest</c> and an <c>EventSource</c>, and for the handshake of a <c>WebSocket</c>, before
        /// <see cref="UrlFilter"/> and before the <see cref="Observer"/> is asked.
        /// </para>
        /// <para>
        /// Script sees the network error of any other refused request. The port and this setting are named in
        /// what the host can see: the exception behind a <c>fetch</c> rejection, and the reason the observers are
        /// given. A host whose own server listens on such a port sets this to <see langword="false"/>.
        /// </para>
        /// </remarks>
        public bool BlockBadPorts { get; set { ThrowIfReadOnly(); field = value; } } = true;

        /// <summary>
        /// The most bytes a response body may decompress to. Defaults to 32 MiB; a body that exceeds it is
        /// abandoned and reported as a <c>TypeError</c>.
        /// </summary>
        /// <remarks>
        /// Counted after decompression, so a compression bomb is bounded by the number a host actually chose
        /// rather than by its compressed size, and enforced on the running total as the body streams — the
        /// connection is dropped at the chunk that crosses the line. A <c>data:</c> URL's body is held to it
        /// too, once decoded, and over it the <c>fetch</c> promise rejects.
        /// <para>
        /// <b>Where the failure surfaces depends on when it is known.</b> A <c>Content-Length</c> that already
        /// exceeds the cap is refused while the headers are being read, so the <c>fetch</c> promise itself
        /// rejects. A body that only breaks the cap later cannot reject that promise, because it has already
        /// resolved with the response — as the standard prescribes and as a browser does — so it <i>errors the
        /// response's body stream</i> instead, and every consumer of that body reports it. A request with
        /// <c>integrity</c> is the exception: its body is read and checked before the promise settles, so the promise
        /// rejects.
        /// </para>
        /// <para>
        /// <b>A response with no body to read is never refused for its length</b> — a <c>HEAD</c>, or one of
        /// the null body statuses. There the <c>Content-Length</c> describes a representation the response is
        /// not transferring, and asking with <c>HEAD</c> precisely so as not to transfer it is the point.
        /// </para>
        /// <para>
        /// <b><see cref="long.MaxValue"/> means unlimited</b>, and zero or less refuses every body. This is
        /// deliberately unlike the execution constraints' saturated sentinels, where
        /// <c>LimitMemory(long.MaxValue)</c> removes the constraint: there is no constraint to remove here, and
        /// a cap that quietly meant "no cap" would be the more dangerous reading of the two.
        /// </para>
        /// </remarks>
        public long MaxResponseBytes { get; set { ThrowIfReadOnly(); field = value; } } = 32 * 1024 * 1024;

        /// <summary>
        /// How many redirects one request may follow before the promise rejects with a <c>TypeError</c>.
        /// Defaults to 20, which is what browsers use.
        /// </summary>
        public int MaxRedirects { get; set { ThrowIfReadOnly(); field = value; } } = 20;

        /// <summary>
        /// How long one <c>fetch</c> may take, from the call to the last byte of the body. Defaults to 30
        /// seconds; exceeding it rejects with a <c>TimeoutError</c> <c>DOMException</c>, the same failure
        /// <c>AbortSignal.timeout()</c> produces.
        /// </summary>
        /// <remarks>
        /// Enforced CLR-side, on the request's cancellation token, deliberately: it must fire even for an
        /// engine nobody is pumping, so that an abandoned request cannot hold a socket open forever.
        /// <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> and any non-positive value mean no timeout, which leaves the
        /// underlying <see cref="System.Net.Http.HttpClient"/>'s own timeout as the only bound.
        /// </remarks>
        public TimeSpan Timeout { get; set { ThrowIfReadOnly(); field = value; } } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// How many requests one engine may have in flight at once. Defaults to 10; a <c>fetch</c> call that
        /// would exceed it rejects with a <c>TypeError</c> rather than queueing.
        /// </summary>
        /// <remarks>
        /// Rejecting rather than queueing is the honest answer: a queue would turn a script's burst into an
        /// unbounded backlog of held sockets, and a script that wants to throttle itself can already do so with
        /// the promise it gets back. Counted per engine, and a request stops counting when its promise settles
        /// or when the engine's globals are restored. <see cref="int.MaxValue"/> is the way to spell
        /// effectively unbounded; zero or less refuses every request.
        /// </remarks>
        public int MaxConcurrentRequests { get; set { ThrowIfReadOnly(); field = value; } } = 10;

        /// <summary>
        /// The <c>User-Agent</c> every request carries. Defaults to <c>Jint/&lt;version&gt;</c>, the same
        /// string <c>navigator.userAgent</c> answers; <see langword="null"/> or the empty string sends no
        /// such header at all.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is the <i>default <c>User-Agent</c> value</i> of
        /// https://fetch.spec.whatwg.org/#default-user-agent-value, appended by HTTP-network-or-cache fetch
        /// (https://fetch.spec.whatwg.org/#concept-http-network-or-cache-fetch) only when the request's own
        /// header list does not already contain one — so a script that sets <c>User-Agent</c> in a
        /// <c>fetch</c> init or through <c>setRequestHeader</c> still decides for that request.
        /// </para>
        /// <para>
        /// <b>Every lane reads it</b>, not only <c>fetch</c>: <c>XMLHttpRequest</c>, an <c>EventSource</c>
        /// stream and a <c>WebSocket</c>'s opening handshake carry the same value, and a host embedding Jint
        /// behind a browsing context sets it once so that what a page reports and what it sends cannot
        /// disagree.
        /// </para>
        /// <para>
        /// Read once, when the engine is built.
        /// </para>
        /// </remarks>
        public string? UserAgent { get; set { ThrowIfReadOnly(); field = value; } } = ProductToken.UserAgent;

        /// <summary>
        /// The API base URL a relative URL is resolved against. Defaults to <see langword="null"/>, which
        /// leaves a relative URL unparsable.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>It is what a document's URL is to a browser.</b> Without one <c>fetch("/api")</c> and
        /// <c>new Request("./x")</c> raise a <c>TypeError</c>, which is what an engine with no document has
        /// always done; with one they resolve exactly as https://url.spec.whatwg.org/#concept-basic-url-parser
        /// says, so <c>new URL(relative, base).href</c> is no longer the caller's job.
        /// <c>XMLHttpRequest.open()</c> and <c>new WebSocket()</c> read it too — it is one browsing position,
        /// not one per interface — and a <c>WebSocket</c> with no base still raises the <c>SyntaxError</c>
        /// https://websockets.spec.whatwg.org/#dom-websocket-websocket step 3 asks for.
        /// </para>
        /// <para>
        /// Redirects are unaffected: a <c>Location</c> is resolved against the URL that answered it, which is
        /// always absolute already.
        /// </para>
        /// <para>
        /// Must be an absolute URI. Read once, when the engine is built.
        /// </para>
        /// </remarks>
        public Uri? BaseUrl
        {
            get;
            set
            {
                ThrowIfReadOnly();
                if (value is { IsAbsoluteUri: false })
                {
                    Throw.ArgumentException("Options.WebApi.Fetch.BaseUrl must be an absolute URI.", nameof(value));
                }

                field = value;
            }
        }

        /// <summary>
        /// The referrer a request inherits when it names none of its own. Defaults to <see langword="null"/>,
        /// which sends no <c>Referer</c> header at all.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is the environment's referrer of
        /// https://fetch.spec.whatwg.org/#determine-requests-referrer — what a request whose <c>referrer</c>
        /// is <c>"about:client"</c>, which is every request by default, resolves to.
        /// </para>
        /// <para>
        /// How much of it travels is <see cref="ReferrerPolicy"/>'s business, and a request that names its own
        /// <c>referrer</c> or <c>referrerPolicy</c> overrides both. Credentials and the fragment are stripped
        /// before anything is sent.
        /// </para>
        /// <para>
        /// Must be an absolute URI. Read once, when the engine is built.
        /// </para>
        /// </remarks>
        public Uri? Referrer
        {
            get;
            set
            {
                ThrowIfReadOnly();
                if (value is { IsAbsoluteUri: false })
                {
                    Throw.ArgumentException("Options.WebApi.Fetch.Referrer must be an absolute URI.", nameof(value));
                }

                field = value;
            }
        }

        /// <summary>
        /// How much of <see cref="Referrer"/> a request discloses. Defaults to
        /// <see cref="WebApi.Fetch.ReferrerPolicy.StrictOriginWhenCrossOrigin"/>, which is the standard's own
        /// default.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Applied per redirect hop against that hop's URL, so a chain that leaves the referrer's origin — or
        /// downgrades from <c>https</c> to <c>http</c> — narrows or drops the header from that hop on.
        /// </para>
        /// <para>
        /// It also decides whether the <see cref="Origin"/> header is serialized or sent as <c>null</c>, which
        /// is https://fetch.spec.whatwg.org/#append-a-request-origin-header step 3.1.
        /// </para>
        /// <para>
        /// A request's own <c>referrerPolicy</c> member wins over this. Read once, when the engine is built.
        /// </para>
        /// </remarks>
        public ReferrerPolicy ReferrerPolicy { get; set { ThrowIfReadOnly(); field = value; } } = ReferrerPolicy.StrictOriginWhenCrossOrigin;

        /// <summary>
        /// The origin an <c>Origin</c> header names. Defaults to <see langword="null"/>, which sends no such
        /// header.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Parsed as a URL and reduced to its origin, so <c>"https://example.org/anything"</c> and
        /// <c>"https://example.org"</c> mean the same thing. A value that does not parse is ignored.
        /// </para>
        /// <para>
        /// The header is appended to every request whose method is neither <c>GET</c> nor <c>HEAD</c> —
        /// https://fetch.spec.whatwg.org/#append-a-request-origin-header, whose CORS arms an engine with no
        /// origin model never reaches — and becomes <c>null</c> where <see cref="ReferrerPolicy"/> says it
        /// must.
        /// </para>
        /// <para>
        /// It is also what <c>credentials: "same-origin"</c> compares a request against; with no origin set,
        /// <see cref="BaseUrl"/>'s origin stands in, and with neither, a same-origin request sends no cookies.
        /// Read once, when the engine is built.
        /// </para>
        /// </remarks>
        public string? Origin { get; set { ThrowIfReadOnly(); field = value; } }

        /// <summary>
        /// The cookie store requests read a <c>Cookie</c> header from and write <c>Set-Cookie</c> back to.
        /// Defaults to <see langword="null"/>, which is no cookies at all.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>A jar is an explicit grant.</b> The <c>HttpClientHandler</c> Jint uses still has
        /// <c>UseCookies</c> off, because a jar shared by every engine in the process would be a cross-tenant
        /// channel; this one belongs to whatever the host gave it to.
        /// </para>
        /// <para>
        /// Consulted per redirect hop rather than per fetch, and only as far as the request's
        /// <c>credentials</c> mode allows. <see cref="WebApi.Fetch.CookieContainerCookieJar"/> is the
        /// in-box implementation.
        /// </para>
        /// <para>
        /// Called from transport threads, so it must be thread-safe and must not touch the
        /// <see cref="Engine"/>. Read once, when the engine is built.
        /// </para>
        /// </remarks>
        public CookieJar? CookieJar { get; set { ThrowIfReadOnly(); field = value; } }

        internal HttpResponseCache? HttpCache { get; set { ThrowIfReadOnly(); field = value; } }

        /// <summary>
        /// Whether script is held to the standard's forbidden header lists — the browser half of
        /// <c>HeadersGuard</c>, which an engine running server-side deliberately does without.
        /// </summary>
        /// <remarks>
        /// Off by default, and internal: <c>Jint.Browser</c> turns it on for every page and worker engine, where
        /// a page's script is not the user and must not set <c>Host</c>, <c>Cookie</c> or <c>Origin</c> on a
        /// request, nor read a <c>Set-Cookie</c> — HttpOnly or not — off a response.
        /// https://fetch.spec.whatwg.org/#forbidden-request-header and
        /// https://fetch.spec.whatwg.org/#forbidden-response-header-name. Read once, when the engine is built.
        /// </remarks>
        internal bool EnforceForbiddenHeaders { get; set { ThrowIfReadOnly(); field = value; } }

        /// <summary>
        /// Whether a request that leaves <see cref="Origin"/> is held to the CORS protocol — a preflight, the
        /// CORS check, and the CORS or opaque filter on what script reads.
        /// </summary>
        /// <remarks>
        /// Off by default, and internal: an engine running server-side has no origin a response could cross,
        /// so it reads every response whole. <c>Jint.Browser</c> turns it on for every page and worker engine,
        /// whose origin is the document's; with no <see cref="Origin"/> (an opaque one) every request is
        /// cross-origin. Only <c>fetch</c>, <c>XMLHttpRequest</c> and <c>EventSource</c> are held to it.
        /// https://fetch.spec.whatwg.org/#http-cors-protocol. Read once, when the engine is built.
        /// </remarks>
        internal bool EnforceCors { get; set { ThrowIfReadOnly(); field = value; } }

        /// <summary>
        /// Watches every request, response and body chunk, and may answer a request itself. Defaults to
        /// <see langword="null"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Its callbacks run on transport threads and must never touch the <see cref="Engine"/>.</b> See
        /// <see cref="WebApi.Fetch.FetchObserver"/> for the callback order and for what an observer may do
        /// with what it is handed. A <c>blob:</c> or <c>data:</c> URL is answered without a request, so it is
        /// never observed.
        /// </para>
        /// <para>
        /// The shape of this seam is a preview: it exists for a protocol layer above Jint that is still being
        /// written, so it is declared to the compiler as <c>JINT0002</c> and may be reshaped. Setting it is
        /// safe; acknowledge the diagnostic with <c>#pragma warning disable JINT0002</c>.
        /// </para>
        /// <para>
        /// Read once, when the engine is built.
        /// </para>
        /// </remarks>
        [Experimental(JintDiagnosticIds.PreviewDiagnostic)]
        public FetchObserver? Observer { get; set { ThrowIfReadOnly(); field = value; } }

        /// <summary>
        /// Watches the opening and closing handshakes of the <c>WebSocket</c>s this engine opens.
        /// <see langword="null"/> — the default — observes nothing and costs nothing.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>It lives here rather than in a group of its own</b>, for the reason <c>WebSocketPolicy</c>
        /// gives: a socket is outbound network access from the same process reaching the same hosts, so it
        /// answers to these settings and not to a second set.
        /// </para>
        /// <para>
        /// <b>It is a separate observer from <see cref="Observer"/>, not a callback on it.</b> A socket's
        /// handshake never reaches the fetch transport and its frames are not a body, so there is no hop to
        /// intercept and nothing to substitute; and a socket counted as an outstanding request would leave a
        /// host waiting for a network that never goes quiet.
        /// <see cref="WebApi.WebSockets.WebSocketObserver"/> says the rest.
        /// </para>
        /// <para>
        /// Every callback runs on a transport thread and must never touch the engine. The shape is a preview,
        /// declared to the compiler as <c>JINT0002</c>.
        /// </para>
        /// <para>
        /// Read once, when the engine is built.
        /// </para>
        /// </remarks>
        [Experimental(JintDiagnosticIds.PreviewDiagnostic)]
        public WebApi.WebSockets.WebSocketObserver? WebSocketObserver { get; set { ThrowIfReadOnly(); field = value; } }

        internal FetchOptions Clone()
        {
            var clone = (FetchOptions) MemberwiseClone();
            clone.AllowedSchemes = AllowedSchemes.Clone();
            return clone;
        }
    }

    /// <summary>
    /// Settings for <c>XMLHttpRequest</c>. Requires .NET 8 or higher.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The transport, the destination policy and every resource bound an <c>XMLHttpRequest</c> answers to are
    /// <see cref="FetchOptions"/>'s, because a request is a request whichever interface started it. This
    /// group holds only what has no counterpart in <c>fetch</c>.
    /// </para>
    /// <para>
    /// Like every other option group it may be shared by any number of engines, including concurrent ones.
    /// <see cref="DocumentParser"/> carries the one obligation that follows from that — see its own
    /// documentation.
    /// </para>
    /// </remarks>
    public sealed partial class XhrOptions
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="XhrOptions"/> class with every setting at its default.
        /// </summary>
        public XhrOptions()
        {
        }

        /// <summary>
        /// Builds the value <c>responseXML</c> and <c>responseType = "document"</c> answer with. Defaults to
        /// <see langword="null"/>, which makes both answer <c>null</c>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Jint parses no markup, so a host that wants a document supplies one. The delegate receives the
        /// engine the request belongs to, the response body decoded as text, and the essence of the final MIME
        /// type (<c>text/html</c>, <c>application/xml</c>, …) — never the parameters.
        /// </para>
        /// <para>
        /// It is called only for an HTML or XML MIME type, and for HTML only under <c>responseType = "document"</c>;
        /// any other response answers <c>null</c> without a call. Returning <see langword="null"/> is the
        /// specification's <i>document response</i> failure and answers <c>null</c> too.
        /// </para>
        /// <para>
        /// Called on the engine's thread, once per response, and only when script actually reads
        /// <c>responseXML</c> or a <c>document</c> <c>response</c>. It may build JavaScript values against the
        /// engine it is handed and must not touch any other; a delegate on an <see cref="Options"/> instance
        /// shared by concurrently running engines is called from each of their threads.
        /// </para>
        /// <para>
        /// A delegate that throws fails the read rather than the request: the exception propagates out of the
        /// property access the script made. Read once, when the engine is built.
        /// </para>
        /// </remarks>
        public Func<Engine, string, string, JsValue?>? DocumentParser { get; set { ThrowIfReadOnly(); field = value; } }

        internal XhrOptions Clone() => (XhrOptions) MemberwiseClone();
    }

    /// <summary>
    /// Settings for the <c>console</c> object. Requires .NET 8 or higher.
    /// </summary>
    public sealed partial class ConsoleOptions
    {
        /// <summary>
        /// Where <c>console</c> output goes. Defaults to <see cref="ConsoleSink.Null"/>, which discards
        /// everything — enabling the feature never starts writing to the host's standard output by surprise.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The sink is read afresh on every emit, but this property is not the place to swap it: like every
        /// other setting it is read-only once an engine has been built from these options. A host that wants
        /// to redirect output between evaluations gives the engine a sink of its own that forwards to a
        /// target it holds, which is also the only form that cannot reach a second engine sharing the same
        /// options by accident.
        /// </para>
        /// <para>
        /// A sink assigned to an <see cref="Options"/> instance shared by concurrently running engines is
        /// called from each of their threads and must be thread-safe; one belonging to a single engine is
        /// only ever called on that engine's thread. Assigning <see langword="null"/> is read back as
        /// <see cref="ConsoleSink.Null"/>.
        /// </para>
        /// </remarks>
        public ConsoleSink Sink { get; set { ThrowIfReadOnly(); field = value; } } = ConsoleSink.Null;

        internal ConsoleOptions Clone() => (ConsoleOptions) MemberwiseClone();
    }

    /// <summary>
    /// Settings for <c>setTimeout</c>, <c>setInterval</c> and their <c>clear</c> counterparts. Requires
    /// .NET 8 or higher.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Timers fire only while the engine is being pumped, and Jint never starts a thread to pump it.</b>
    /// A callback runs on the first drain of the event loop at or after its due time — a blocking
    /// <c>UnwrapIfPromise</c>, an <c>await</c> of <c>EvaluateAsync</c>, or the host's own
    /// <c>engine.Tasks.ProcessTasks()</c> loop. An engine nobody pumps never fires a timer, which is what
    /// makes this safe in a request handler that returns as soon as the script does.
    /// </para>
    /// </remarks>
    public sealed partial class TimerOptions
    {
        /// <summary>
        /// The clock the timers are scheduled against. Defaults to <see cref="TimeProvider.System"/>; a fake
        /// one makes a suite that exercises timers deterministic and instant.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <c>performance.now()</c> and <c>performance.timeOrigin</c> read this same clock, so a fake one
        /// drives the timers and the high-resolution readings coherently. It is deliberately not the engine's
        /// <see cref="Options.TimeSystem"/>, which is what <c>Date</c> is built on: one is a monotonic clock
        /// for measuring durations, the other a wall clock for naming instants.
        /// </para>
        /// Read once, when the engine is built. Only <see cref="TimeProvider.GetTimestamp"/>,
        /// <see cref="TimeProvider.GetUtcNow"/> (once, for the time origin) and
        /// <see cref="TimeProvider.GetElapsedTime(long, long)"/> are ever called:
        /// <see cref="TimeProvider.CreateTimer"/> is deliberately not, because a background timer would run
        /// script off the engine's thread. Assigning <see langword="null"/> is read back as
        /// <see cref="TimeProvider.System"/>.
        /// </remarks>
        public TimeProvider TimeProvider { get; set { ThrowIfReadOnly(); field = value; } } = TimeProvider.System;

        /// <summary>
        /// The most timers one engine may have registered at once. Defaults to 1000. A
        /// <c>setTimeout</c> or <c>setInterval</c> call that would exceed it throws a
        /// <c>QuotaExceededError</c> (https://webidl.spec.whatwg.org/#quotaexceedederror) whose <c>quota</c>
        /// is this value and whose <c>requested</c> is the count the refused registration would have reached —
        /// the script sees a normal exception it can catch, and the engine stays usable.
        /// </summary>
        /// <remarks>
        /// Counts timers that are <i>registered</i>, so a <c>setInterval</c> occupies one slot for as long as
        /// it runs and a fired <c>setTimeout</c> frees its slot before its callback runs. Read once, when the
        /// engine is built. There is no "unlimited" sentinel: <see cref="int.MaxValue"/> is the way to spell
        /// effectively unbounded, and a value of zero or less refuses every timer.
        /// </remarks>
        public int MaxActiveTimers { get; set { ThrowIfReadOnly(); field = value; } } = 1000;

        /// <summary>
        /// How much of a pump an engine may spend running <c>requestIdleCallback</c> callbacks. Defaults to
        /// 50 milliseconds, which is the ceiling the standard itself recommends for an idle deadline.
        /// </summary>
        /// <remarks>
        /// <para>
        /// It lives beside the timer settings because it is measured on the same
        /// <see cref="TimeProvider"/>, and because the <c>timeout</c> option of an idle callback rides the
        /// same queue and counts against the same <see cref="MaxActiveTimers"/> cap.
        /// </para>
        /// <para>
        /// An idle period begins when a pump has run out of everything else — every queued job, every
        /// scheduler task, every due timer — and ends when this budget elapses or the callbacks run out,
        /// whichever comes first; whatever is left waits for the next pump. It is what
        /// <c>IdleDeadline.timeRemaining()</c> counts down from, so a callback that chunks its work against
        /// that value is really being told how much of this budget is left.
        /// </para>
        /// <para>
        /// <b>Zero or less means the host has no idle time</b>, and then an idle callback runs only if it was
        /// requested with a <c>timeout</c> — which is the honest setting for a host that pumps the engine on a
        /// hard deadline it does not want script to eat into. Read once, when the engine is built.
        /// </para>
        /// </remarks>
        public TimeSpan IdleBudget { get; set { ThrowIfReadOnly(); field = value; } } = TimeSpan.FromMilliseconds(50);

        internal TimerOptions Clone() => (TimerOptions) MemberwiseClone();
    }

    /// <summary>
    /// Settings for the engine's diagnostics channel — the script errors nobody caught. Requires .NET 8 or
    /// higher.
    /// </summary>
    public sealed partial class DiagnosticsOptions
    {
        /// <summary>
        /// Where an unhandled promise rejection, a value handed to <c>reportError</c>, and an exception that
        /// escaped a timer callback, a <c>queueMicrotask</c> callback or an event listener are reported.
        /// Defaults to <see langword="null"/>,
        /// which is not a sink that discards but the absence of a channel: nothing is reported, and an
        /// exception escaping a callback the engine invoked erupts as it always did.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Setting this changes behaviour, which is why it has no default.</b> With a sink, a
        /// <c>JavaScriptException</c> from a timer handler, a <c>queueMicrotask</c> callback or an event
        /// listener is reported and the engine
        /// carries on — the exception behaviour HTML and DOM specify for those callbacks. Errors that bound
        /// execution (a timeout, a cancellation, the statement, memory and recursion budgets) are never
        /// reported and always erupt. <see cref="DiagnosticsSink.Null"/> is the way to say "report and
        /// continue, and discard the report".
        /// </para>
        /// <para>
        /// Read once, when the engine is built — unlike <see cref="ConsoleOptions.Sink"/>, which is read on
        /// every emit, because this one also decides whether a
        /// callback's exception erupts, and that contract has to hold still for an engine's lifetime. A sink
        /// on an <see cref="Options"/> instance shared by concurrently running engines is called from each of
        /// their threads and must be thread-safe; see <see cref="DiagnosticsSink"/> for that and for what may
        /// be done with the values a report carries.
        /// </para>
        /// </remarks>
        public DiagnosticsSink? Sink
        {
            get;
            set
            {
                ThrowIfReadOnly();
                field = value;
                _registration = Jint.WebApi.WebApiRegistration.Apply;
            }
        }

        /// <inheritdoc cref="WebApiOptions.Registration"/>
        internal Action<Options, Engine>? _registration;

        internal DiagnosticsOptions Clone() => (DiagnosticsOptions) MemberwiseClone();
    }
}

/// <summary>
/// The web platform APIs an engine can be asked to expose. Requires .NET 8 or higher.
/// </summary>
/// <remarks>
/// <para>
/// Unlike TC39 built-ins, which Jint registers unconditionally, WHATWG web APIs are host APIs: an engine
/// embedded in a workflow runner or a template renderer has no business carrying them, so they are installed
/// only when named here.
/// </para>
/// <para>
/// The bit layout is fixed ahead of the implementations so that a value persisted by a host keeps its meaning
/// as the surface grows. A flag is declared here only once the feature behind it actually exists, so that
/// naming one can never compile into an engine that silently does not have it.
/// </para>
/// <para>
/// <see cref="Default"/> grows as each non-network feature lands, and <b>will never include the fetch
/// flag</b>: outbound network access from script is a decision a host has to make explicitly, never one it
/// inherits from asking for "the web APIs".
/// </para>
/// </remarks>
[Flags]
public enum WebApiFeatures
{
    /// <summary>
    /// No web API is installed. This is the default, and the engine is then indistinguishable from one built
    /// by a Jint that never had this feature.
    /// </summary>
    None = 0,

    /// <summary>
    /// The <c>console</c> object (<c>log</c>, <c>warn</c>, <c>group</c>, <c>count</c>, <c>time</c>, …). Output
    /// goes to <see cref="Options.ConsoleOptions.Sink"/>, which discards it unless the host sets one.
    /// </summary>
    Console = 1 << 0,

    /// <summary>
    /// <c>setTimeout</c>, <c>setInterval</c>, <c>clearTimeout</c>, <c>clearInterval</c> and
    /// <c>queueMicrotask</c>. Timers fire only while the engine is being pumped and no thread is ever started
    /// to pump it — see <see cref="Options.TimerOptions"/>.
    /// </summary>
    Timers = 1 << 1,

    /// <summary>
    /// <c>TextEncoder</c> and <c>TextDecoder</c> — https://encoding.spec.whatwg.org/#api. The encoder is
    /// UTF-8 only, as the standard requires; the decoder reads UTF-8, UTF-16LE and UTF-16BE.
    /// <para>
    /// Their streaming counterparts, <c>TextEncoderStream</c> and <c>TextDecoderStream</c>, need
    /// <see cref="Streams"/> as well and are installed only when both flags are present.
    /// </para>
    /// </summary>
    Encoding = 1 << 2,

    /// <summary>
    /// The <c>atob</c> and <c>btoa</c> functions —
    /// https://html.spec.whatwg.org/multipage/webappapis.html#atob.
    /// </summary>
    Base64 = 1 << 3,

    /// <summary>
    /// The global <c>structuredClone</c> function, which deep-clones a value through the HTML Standard's
    /// structured-clone algorithm and can transfer <c>ArrayBuffer</c>s into the clone.
    /// </summary>
    StructuredClone = 1 << 4,

    /// <summary>
    /// The <c>crypto</c> object: <c>getRandomValues</c> and <c>randomUUID</c>, both backed by the BCL's
    /// cryptographically secure generator, plus <c>crypto.subtle</c> and the <c>CryptoKey</c> interface
    /// object. <c>subtle</c> carries all twelve operations — <c>digest</c> (SHA-1, SHA-256, SHA-384,
    /// SHA-512), <c>sign</c>, <c>verify</c>, <c>encrypt</c>, <c>decrypt</c>, <c>generateKey</c>,
    /// <c>importKey</c>, <c>exportKey</c>, <c>deriveBits</c>, <c>deriveKey</c>, <c>wrapKey</c> and
    /// <c>unwrapKey</c> — over HMAC, AES-CTR, AES-CBC, AES-GCM, AES-KW, RSASSA-PKCS1-v1_5, RSA-PSS,
    /// RSA-OAEP, ECDSA, ECDH, HKDF and PBKDF2 — the AES family at 128, 192 and 256 bits and the
    /// elliptic-curve pair over P-256, P-384 and P-521 — with the <c>raw</c>, <c>spki</c>, <c>pkcs8</c> and
    /// <c>jwk</c> key formats. The registries are per operation and asymmetric: AES-KW wraps and unwraps and
    /// never encrypts, where AES-CTR, AES-CBC, AES-GCM and RSA-OAEP encrypt and are reached for wrapping
    /// through the specification's own fallback. HKDF and PBKDF2 keys are <c>importKey</c>-only and never
    /// extractable, which is what their own registrations say; and PBKDF2's iteration count is capped at
    /// 2^22 by this engine, because the loop is one uninterruptible call that no execution constraint can
    /// bound. Neither <c>subtle</c> nor <c>CryptoKey</c> has a flag of its own: <c>subtle</c> is a readonly
    /// attribute of the very same <c>Crypto</c> interface and <c>CryptoKey</c> is the type of what it hands
    /// out, so asking for one is asking for all three.
    /// </summary>
    Crypto = 1 << 5,

    /// <summary>
    /// The performance clock, timeline, entry interfaces, and observers, including resource timing when Fetch or XMLHttpRequest is enabled.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Included in <see cref="Default"/>. Installs <c>PerformanceResourceTiming</c> even without network features.
    /// Completed Fetch and XMLHttpRequest requests each queue an additional task to record a resource entry;
    /// pump the engine to publish entries and deliver observer callbacks.
    /// </para>
    /// <para>
    /// Fetch bodies are read on demand, so their entries wait for consumption or cancellation.
    /// Resource entries have a separate 250-entry buffer; marks and measures retain at most 10,000 entries.
    /// All readings use <see cref="Options.TimerOptions.TimeProvider"/>.
    /// </para>
    /// <para>
    /// Omit this flag at construction to avoid resource recording and its tasks; this also removes the
    /// performance clock, user timing, and observers. Features cannot be disabled after enabling them.
    /// </para>
    /// </remarks>
    Performance = 1 << 6,

    /// <summary>
    /// <c>Event</c>, <c>CustomEvent</c>, <c>EventTarget</c>, <c>AbortController</c> and <c>AbortSignal</c> —
    /// the DOM event and cancellation model, without the node tree a browser dispatches events through.
    /// <c>AbortSignal.timeout()</c> schedules on the same queue the timers use, so it too fires only while the
    /// engine is being pumped.
    /// </summary>
    Events = 1 << 7,

    /// <summary>
    /// The <c>URL</c> and <c>URLSearchParams</c> interfaces — the whole of the WHATWG URL Standard's API,
    /// on the specification's own parser rather than on <see cref="Uri"/>.
    /// </summary>
    Url = 1 << 8,

    /// <summary>
    /// <c>Blob</c>, <c>File</c> and <c>FormData</c> — in-memory byte sequences and the ordered entry list a
    /// form submission is made of. Serializing a <c>FormData</c> as <c>multipart/form-data</c> is a body's
    /// business, so it arrives with <see cref="Fetch"/>.
    /// </summary>
    /// <remarks>
    /// <c>Blob.stream()</c> answers a real <c>ReadableStream</c> whether or not <see cref="Streams"/> is also
    /// enabled — the interface is always there, and the flag only decides whether <c>ReadableStream</c> is a
    /// global a script can name. The same goes for <c>Blob.textStream()</c>, which is that byte stream piped
    /// through a UTF-8 <c>TextDecoderStream</c> and so needs neither <see cref="Streams"/> nor
    /// <see cref="Encoding"/> to work. <see cref="Default"/> has all three.
    /// </remarks>
    Files = 1 << 9,

    /// <summary>
    /// <c>fetch</c>, <c>Headers</c>, <c>Request</c> and <c>Response</c> — outbound HTTP from script.
    /// <b>Never part of <see cref="Default"/>:</b> a host asking for "the web APIs" must not inherit the
    /// ability to make network requests, so this flag is only ever set by naming it or by calling
    /// <c>options.UseFetch()</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Implies <see cref="Events"/>, <see cref="Url"/> and <see cref="Files"/>, whose interfaces are part of
    /// fetch's own surface rather than optional extras: a <c>Request</c> always has an <c>AbortSignal</c>, its
    /// URL is a WHATWG URL, and <c>response.blob()</c> answers with a <c>Blob</c>. The closure is computed
    /// when the engine is built, so <c>options.WebApi.Features</c> still reads back exactly what the host
    /// asked for — <c>Features == WebApiFeatures.Fetch</c> stays true — while the engine carries all four.
    /// </para>
    /// <para>
    /// Read <see cref="Options.FetchOptions"/> before enabling this: what a script can reach is the host
    /// process's network position, and the defaults bound resources rather than destinations.
    /// </para>
    /// </remarks>
    Fetch = 1 << 10,

    /// <summary>
    /// The <c>navigator</c> object, whose single member is <c>userAgent</c> — the one thing WinterTC's
    /// Minimum Common API (https://min-common-api.proposal.wintertc.org/) requires of it and the one a script
    /// identifies a runtime by. Everything else a browser's <c>Navigator</c> carries describes a user agent
    /// with a user, a document and a network stack, so it is absent rather than faked. The <c>Navigator</c>
    /// interface object comes with it — <c>userAgent</c> is its prototype's, which is where a browser and
    /// Node keep it, so <c>Reflect.ownKeys(navigator)</c> is the empty array.
    /// </summary>
    Navigator = 1 << 11,

    /// <summary>
    /// <c>ReadableStream</c>, <c>WritableStream</c>, <c>TransformStream</c> and the two queuing strategies
    /// — the WHATWG Streams Standard, including <c>tee()</c>, <c>pipeTo()</c>/<c>pipeThrough()</c> with
    /// <c>AbortSignal</c> support, asynchronous iteration of a readable stream, and readable byte streams:
    /// <c>new ReadableStream({ type: "bytes" })</c>, <c>ReadableByteStreamController</c> with
    /// <c>autoAllocateChunkSize</c> and <c>byobRequest</c>, and BYOB reading through
    /// <c>getReader({ mode: "byob" })</c>. Transferring a stream through <c>postMessage()</c> is the one
    /// part that is absent, there being nothing to transfer it to.
    /// </summary>
    Streams = 1 << 12,

    /// <summary>
    /// The <c>scheduler</c> object — <c>postTask()</c> and <c>yield()</c> — with the <c>Scheduler</c>,
    /// <c>TaskController</c>, <c>TaskSignal</c> and <c>TaskPriorityChangeEvent</c> interface objects:
    /// prioritized tasks, from https://wicg.github.io/scheduling-apis/. The two operations are
    /// <c>Scheduler.prototype</c>'s, which is where the draft puts them, so
    /// <c>Reflect.ownKeys(scheduler)</c> is the empty array. Tasks run only while the engine is being pumped,
    /// exactly as the timers do, and a <c>delay</c> rides the same timer queue.
    /// </summary>
    Scheduler = 1 << 13,

    /// <summary>
    /// <c>MessageChannel</c>, <c>MessagePort</c>, <c>MessageEvent</c> and <c>BroadcastChannel</c> — the HTML
    /// Standard's web messaging, https://html.spec.whatwg.org/multipage/web-messaging.html. A message is
    /// structured-cloned when it is posted and delivered as an event-loop task, so nothing fires except while
    /// the engine is being pumped. The same ports can span <b>two</b> engines through
    /// <c>Engine.WebApi.CreateMessagePortPair</c>, which needs this flag on both of them; a
    /// <c>BroadcastChannel</c> spans as many engines as share a
    /// <see cref="Options.MessagingOptions.Broker"/>, and reaches every other channel of its name rather than
    /// one peer. A <c>MessagePort</c> is itself transferable, so a port can be handed over another port — or
    /// relayed through an engine that never looks at it — and arrives as <c>event.ports</c>; a broadcast has
    /// no transfer list at all.
    /// </summary>
    Messaging = 1 << 14,

    /// <summary>
    /// The <c>reportError</c> function, which hands a value to the engine's diagnostics channel as though it
    /// were an uncaught exception —
    /// https://html.spec.whatwg.org/multipage/webappapis.html#dom-reporterror. Where the report goes is
    /// <see cref="Options.DiagnosticsOptions.Sink"/>; with no sink the call is a no-op, and it never throws.
    /// The flag governs only whether script can <i>call</i> it: the sink itself is armed by being set, and
    /// reports unhandled promise rejections and callback failures whether or not this is enabled.
    /// </summary>
    Reporting = 1 << 15,

    /// <summary>
    /// <c>localStorage</c>, <c>sessionStorage</c> and the <c>Storage</c> interface —
    /// https://html.spec.whatwg.org/multipage/webstorage.html. <b>Deliberately not part of
    /// <see cref="Default"/>:</b> like fetch it has to be named, because it is the one web API that gives a
    /// script somewhere to keep things, and where that somewhere is — memory, a file, a tenant's row in a
    /// database — is <see cref="Options.StorageOptions.LocalStorageProvider"/>'s business.
    /// </summary>
    Storage = 1 << 16,

    /// <summary>
    /// <c>EventSource</c> and <c>MessageEvent</c> — server-sent events,
    /// https://html.spec.whatwg.org/multipage/server-sent-events.html. <b>Never part of
    /// <see cref="Default"/>:</b> like <see cref="Fetch"/> it is outbound network access, and it is a
    /// <i>separate</i> decision — enabling fetch does not enable this, and enabling this does not enable
    /// fetch.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Implies <see cref="Events"/>, whose <c>EventTarget</c> an <c>EventSource</c> is and on whose timer
    /// queue the reconnect delay rides.
    /// </para>
    /// <para>
    /// <b>It reads its transport and its policy from <see cref="Options.FetchOptions"/></b>, the same group
    /// <c>fetch</c> uses — <see cref="Options.FetchOptions.HttpClient"/> or
    /// <see cref="Options.FetchOptions.HttpClientFactory"/>, <see cref="Options.FetchOptions.AllowedSchemes"/>,
    /// <see cref="Options.FetchOptions.UrlFilter"/> (re-run on every redirect hop <i>and</i> on every
    /// reconnection) and <see cref="Options.FetchOptions.MaxRedirects"/>. So a host that has written a policy
    /// for fetch has already written this one, and a host that enables only this still configures it through
    /// <c>options.WebApi.Fetch</c>. Two members mean something different here, because a connection is a
    /// stream rather than a document:
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// <see cref="Options.FetchOptions.Timeout"/> is <b>not</b> applied. A connection that is idle for an
    /// hour is what an event stream is for, so a deadline on the whole exchange would end every one of them.
    /// </description></item>
    /// <item><description>
    /// <see cref="Options.FetchOptions.MaxResponseBytes"/> does <b>not</b> bound the stream, which is
    /// unbounded by nature. It bounds <i>one event</i>: the data a single event accumulates before its blank
    /// line, which is what actually has to be held in memory. Exceeding it fails the connection, and — like
    /// every other failure the host's own limits produce — that failure does not reconnect.
    /// </description></item>
    /// <item><description>
    /// <see cref="Options.FetchOptions.MaxConcurrentRequests"/> bounds the streams one engine may have open,
    /// counted separately from the fetches in flight. A stream holds its socket for as long as it lives, so
    /// this is the setting that stops a script from opening them without end.
    /// </description></item>
    /// </list>
    /// <para>
    /// <b>A <c>data:</c> or <c>blob:</c> URL is answered by the engine itself</b>, as <c>fetch</c> answers
    /// one: no request is made, so the scheme list, the filter, the concurrency cap, the client and
    /// <see cref="Options.FetchOptions.Observer"/> never see it. Its body — a <c>data:</c> URL's decoded one, or
    /// the blob's bytes — is bounded whole by <see cref="Options.FetchOptions.MaxResponseBytes"/>; a
    /// <c>text/event-stream</c> one is announced and parsed, any other type fails the connection, and the end of
    /// the body reestablishes it, so the URL is replayed every reconnection time. A <c>blob:</c> URL is looked
    /// up in the engine's blob URL store on every connection, the first one inside the constructor, so revoking
    /// it ends the replay: the next reconnection fails the connection.
    /// </para>
    /// </remarks>
    EventSource = 1 << 17,

    /// <summary>
    /// <c>WebSocket</c>, and the <c>CloseEvent</c> and <c>MessageEvent</c> interfaces its events are —
    /// a long-lived two-way connection from script.
    /// <b>Never part of <see cref="Default"/>:</b> like <see cref="Fetch"/> this is outbound network access,
    /// so it is only ever set by naming it or by calling <c>options.UseWebSocket()</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Implies <see cref="Events"/> — a <c>WebSocket</c> <i>is</i> an <c>EventTarget</c> — and
    /// <see cref="Files"/>, because <c>binaryType = "blob"</c> answers a binary message with a <c>Blob</c>.
    /// </para>
    /// <para>
    /// The policy is <see cref="Options.FetchOptions"/>, the same group <see cref="Fetch"/> reads: a socket
    /// reaches the same hosts from the same process. Read it before enabling this — in particular
    /// <see cref="Options.FetchOptions.UrlFilter"/>, which is shown the <c>ws:</c> or <c>wss:</c> URL, and
    /// <see cref="Options.FetchOptions.AllowedSchemes"/>, where <c>http</c> admits <c>ws</c> and
    /// <c>https</c> admits <c>wss</c>.
    /// </para>
    /// </remarks>
    WebSocket = 1 << 18,

    /// <summary>
    /// The <c>caches</c> object and the <c>Cache</c> and <c>CacheStorage</c> interfaces —
    /// https://w3c.github.io/ServiceWorker/#cache-interface. <b>Never part of
    /// <see cref="Default"/>:</b> a cache outlives the evaluation that filled it, so where the data goes and
    /// what bounds it are decisions a host makes rather than inherits — see
    /// <see cref="Options.CacheOptions"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Implies <see cref="Events"/>, <see cref="Url"/> and <see cref="Files"/> for the same reason
    /// <see cref="Fetch"/> does, and additionally installs <c>Headers</c>, <c>Request</c> and
    /// <c>Response</c>: a cache <i>is</i> a list of request/response pairs, so a script that cannot build one
    /// has nothing to put in it. What this flag does not bring is the network — <c>fetch</c> itself stays
    /// behind <see cref="Fetch"/>, and the two <c>Cache</c> methods that reach the network,
    /// <c>add</c> and <c>addAll</c>, reject with a <c>TypeError</c> naming the flag until it is enabled.
    /// Everything else works: a host can populate a cache from its own data and a script can read it back.
    /// </para>
    /// <para>
    /// Storage is delegated to <see cref="Options.CacheOptions.Provider"/>, which defaults to an in-memory
    /// store per engine with no quota at all.
    /// </para>
    /// </remarks>
    CacheApi = 1 << 19,

    /// <summary>
    /// <c>CompressionStream</c> and <c>DecompressionStream</c> — https://compression.spec.whatwg.org/ — for
    /// all four formats the standard's <c>CompressionFormat</c> names: <c>gzip</c> (RFC 1952),
    /// <c>deflate</c> (the ZLIB wrapper of RFC 1950, as the standard defines that name), <c>deflate-raw</c>
    /// (RFC 1951) and <c>brotli</c> (RFC 7932). A value outside the enumeration is a <c>TypeError</c>.
    /// </summary>
    /// <remarks>
    /// <b>Requires <see cref="Streams"/> as well</b>: both are transform streams, so naming this flag on
    /// its own installs nothing. The bit is 1 &lt;&lt; 20 rather than the next numerically free one — the
    /// bits below it are spoken for by features landing alongside this one, and the layout is fixed ahead
    /// of the implementations so that a value a host persisted keeps its meaning as the surface grows.
    /// </remarks>
    Compression = 1 << 20,

    /// <summary>
    /// <c>requestIdleCallback</c> and <c>cancelIdleCallback</c>, with <c>IdleDeadline</c> —
    /// https://w3c.github.io/requestidlecallback/. An engine has no frames, so an idle period is a pump that
    /// has run out of everything else and its deadline is
    /// <see cref="Options.TimerOptions.IdleBudget"/>; the <c>timeout</c> option rides the timer queue and
    /// counts against <see cref="Options.TimerOptions.MaxActiveTimers"/>.
    /// </summary>
    IdleCallback = 1 << 21,

    /// <summary>
    /// <c>addEventListener</c>, <c>removeEventListener</c>, <c>dispatchEvent</c> and <c>self</c> on the global
    /// scope, with the <c>ErrorEvent</c> and <c>PromiseRejectionEvent</c> interfaces and the
    /// <c>error</c>, <c>unhandledrejection</c> and <c>rejectionhandled</c> events the engine fires at it —
    /// https://html.spec.whatwg.org/multipage/webappapis.html#the-errorevent-interface.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Implies <see cref="Events"/>: what these three operations register listeners on is an
    /// <c>EventTarget</c>, and what they dispatch is an <c>Event</c>, so installing them without that
    /// feature's machinery would ship operations with no types to use them on.
    /// </para>
    /// <para>
    /// The <b>global object itself is untouched</b> — it does not become an <c>EventTarget</c> and gains no
    /// prototype it did not have. The listener list lives on a synthetic target the engine keeps beside its
    /// timers, and the three operations are ordinary global functions bound to it; <c>event.target</c> and a
    /// listener's <c>this</c> are still the global object, which is what a browser reports.
    /// </para>
    /// <para>
    /// <b>The events feed <see cref="Options.DiagnosticsOptions.Sink"/>, they never replace it.</b> A listener
    /// calling <c>preventDefault()</c> suppresses a browser's console report; here the sink is still told,
    /// because a host's log is not something script may switch off. A listener can therefore observe an
    /// uncaught failure, and cannot hide one.
    /// </para>
    /// </remarks>
    GlobalEvents = 1 << 22,

    /// <summary>
    /// The <c>FetchEvent</c> interface and the script-facing registration form the service-worker and
    /// edge-worker world writes — <c>addEventListener('fetch', event =&gt; event.respondWith(…))</c> —
    /// https://w3c.github.io/ServiceWorker/#fetchevent-interface. With it enabled,
    /// <c>Engine.WebApi.InvokeFetchHandler</c> dispatches the inbound request at the global scope as a
    /// trusted <c>fetch</c> event whenever the host registered no handler of its own, so an unmodified
    /// Workers-shaped script runs without the host adapting it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Never part of <see cref="Default"/>, and deliberately unrelated to <see cref="Fetch"/> in both
    /// directions:</b> naming this does not enable fetch and naming fetch does not enable this. The two are
    /// separate grants — <see cref="Fetch"/> lets the script reach <i>out</i> to the network, while this one
    /// routes requests the host already has <i>in</i> to the script — and coupling them would contradict the
    /// refusal <c>Engine.WebApi.SetFetchHandler</c> already makes, which installs the object model and
    /// pointedly not <c>fetch</c>. It is nevertheless a capability worth naming on its own: a script that can
    /// register a <c>fetch</c> listener can take over every request the host routes into the engine, including
    /// ones a host handler would otherwise have answered.
    /// </para>
    /// <para>
    /// Implies <see cref="GlobalEvents"/> — which is where <c>addEventListener</c> and the listener list it
    /// registers on come from, and which brings <see cref="Events"/> with it — plus <see cref="Url"/> and
    /// <see cref="Files"/>, so that the closure is exactly the set fetch-handler hosting already requires.
    /// Enabling it also installs <c>Headers</c>, <c>Request</c> and <c>Response</c>, for the reason
    /// <see cref="CacheApi"/> does: a listener that cannot build a <c>Response</c> has nothing to respond
    /// with. Unlike the <c>SetFetchHandler</c> door, that install happens while the engine is being built, so
    /// a module may construct a <c>Response</c> at top level.
    /// </para>
    /// <para>
    /// <b>A handler registered with <c>SetFetchHandler</c> always wins.</b> The listeners are the fallback for
    /// an engine that has none, never an override of one the host chose.
    /// </para>
    /// </remarks>
    FetchEvents = 1 << 23,

    /// <summary>
    /// The <c>Worker</c> interface object and constructor — https://html.spec.whatwg.org/multipage/workers.html.
    /// A worker is a second <see cref="Engine"/> with its own global, entangled with this one by a
    /// <c>MessagePort</c> pair neither side ever sees: <c>worker.postMessage</c> and the worker global's own
    /// <c>postMessage</c> are the two ends.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Never part of <see cref="Default"/>, and inert without a provider.</b> A worker needs a thread and a
    /// pump, and Jint never starts either, so the host supplies the execution resource:
    /// <c>Options.WebApi.Workers.Provider</c> builds the worker's engine and decides which thread pumps it.
    /// With this flag on and no provider the <c>Worker</c> global is not installed at all, so
    /// <c>typeof Worker === 'undefined'</c> — <see cref="WebApiOptionsExtensions.UseWorkers"/> sets the flag
    /// and the provider together so the two cannot get out of step.
    /// </para>
    /// <para>
    /// Implies <see cref="Messaging"/> and <see cref="GlobalEvents"/> on both engines: the two façades are
    /// ports, and the worker global's <c>self</c>, <c>addEventListener</c> and <c>error</c> events are what
    /// <see cref="GlobalEvents"/> installs.
    /// </para>
    /// <para>
    /// <b>A worker gets strictly fewer capabilities than its creator.</b> The default options a provider is
    /// handed subtract every grant that is only ever given by name — outbound network, storage, the cache API,
    /// inbound request routing — and this flag itself, so <b>nesting is off by default</b>: a worker that can
    /// spawn workers is, by implication, a grant of the capability that manufactures engines. A provider that
    /// wants nesting names this flag and a provider for the child, which is one visible line and the point at
    /// which it accepts the accounting.
    /// </para>
    /// </remarks>
    Workers = 1 << 24,

    /// <summary>
    /// <c>XMLHttpRequest</c>, together with <c>XMLHttpRequestUpload</c>,
    /// <c>XMLHttpRequestEventTarget</c> and <c>ProgressEvent</c> — https://xhr.spec.whatwg.org/.
    /// <b>The flag on its own sends nothing:</b> it is the interface, and the network grant is still
    /// <see cref="Fetch"/>'s or an <see cref="Options.FetchOptions.HttpClient"/> the host named.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Implies <see cref="Events"/>, <see cref="Url"/>, <see cref="Files"/> and <see cref="Streams"/>, and
    /// installs <c>Headers</c>, <c>Request</c> and <c>Response</c> beside them: an <c>XMLHttpRequest</c> is an
    /// <c>EventTarget</c>, its URL is a WHATWG URL, <c>responseType = "blob"</c> answers with a <c>Blob</c>,
    /// and a <c>FormData</c> or <c>URLSearchParams</c> body is extracted by the fetch object model's own
    /// algorithm. Pointedly <b>not</b> <see cref="Fetch"/> — installing the model is not granting the network,
    /// the same split <c>Engine.WebApi.SetFetchHandler</c> and <see cref="CacheApi"/> already make.
    /// </para>
    /// <para>
    /// <b>Without a network grant <c>send()</c> fails the way a blocked <c>fetch</c> does</b> — a network
    /// error, which for an asynchronous request is an <c>error</c> event and for a synchronous one is a
    /// <c>NetworkError</c> <c>DOMException</c> — except for a <c>blob:</c> or <c>data:</c> URL, which the
    /// engine answers without the network. The grant is <see cref="Fetch"/>, or an
    /// <see cref="Options.FetchOptions.HttpClient"/> or <see cref="Options.FetchOptions.HttpClientFactory"/>
    /// the host supplied, which is the same decision said a different way.
    /// </para>
    /// <para>
    /// <b>A synchronous request blocks the calling thread</b>, which is what <c>open(…, false)</c> means and
    /// what a library like jQuery's <c>async: false</c> needs. It never requires the engine to be pumped, so it
    /// cannot deadlock with a host's own loop; see <see cref="WebApiOptionsExtensions.UseXmlHttpRequest"/>.
    /// </para>
    /// <para>
    /// <c>responseXML</c> and <c>responseType = "document"</c> answer <c>null</c> unless the host set
    /// <see cref="Options.XhrOptions.DocumentParser"/>: Jint parses no markup.
    /// </para>
    /// </remarks>
    XmlHttpRequest = 1 << 25,

    /// <summary>
    /// <c>navigator.locks</c> — the Web Locks API, https://w3c.github.io/web-locks/ — with the
    /// <c>LockManager</c> and <c>Lock</c> interface objects. A script asks for a named resource, runs a
    /// callback while it holds it, and the promise <c>request()</c> answered settles when the lock is
    /// released; <c>"shared"</c> and <c>"exclusive"</c> modes model the readers-writer pattern, and
    /// <c>query()</c> reports what is held and what is waiting.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Implies <see cref="Navigator"/>, which is where <c>locks</c> lives, and <see cref="Events"/>, whose
    /// <c>AbortController</c> is what the <c>signal</c> option is given — the same argument
    /// <see cref="Fetch"/> makes for both.
    /// </para>
    /// <para>
    /// <b>Part of <see cref="Default"/>.</b> It grants a script no reach and no persistence: a lock dies
    /// with the manager holding it, and the default manager is private to one engine, so
    /// <c>navigator.locks</c> on a default engine is a script serializing against itself. What makes it
    /// worth having at all is the other arrangement — <see cref="Options.WebLocksOptions.Manager"/>, which
    /// puts several engines in one agent cluster the way a browser puts a window and its workers in one.
    /// </para>
    /// <para>
    /// <b>The interface is <c>[SecureContext]</c> in the IDL and that decides nothing here</b>, for the
    /// reason <c>LockManagerConstructor</c> gives: an embedded engine has no context to be secure and no
    /// origin to be one of. Nothing is faked either way — the feature is on when the flag names it.
    /// </para>
    /// <para>
    /// A lock is only ever granted while the engine is being pumped, exactly as a timer only fires then. So
    /// <b>an engine nobody pumps holds its locks forever</b>, which is a real way for one engine to stall
    /// every other engine sharing its manager, and is what the <c>steal</c> option exists to recover from.
    /// </para>
    /// </remarks>
    WebLocks = 1 << 26,

    /// <summary>
    /// IndexedDB databases, transactions, indexes and cursors, backed by private in-memory storage.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Opt-in, and not part of <see cref="Default"/>. Also enables <see cref="Events"/> and
    /// <see cref="StructuredClone"/>. Requests complete as tasks on the owning engine's event loop;
    /// hosts must pump it. Data survives a global snapshot restore but not engine disposal.
    /// Private storage defaults to 50 MiB; configure <see cref="Options.IndexedDbOptions.MaxBytes"/> before first use.
    /// </para>
    /// <para>
    /// Enabling this flag separates tasks from microtasks immediately, including through live enablement.
    /// Microtasks run before queued tasks and at the end of every top-level host Invoke or Call.
    /// See https://w3c.github.io/IndexedDB/#transaction-lifetime.
    /// </para>
    /// </remarks>
    IndexedDb = 1 << 27,

    /// <summary>
    /// The web APIs a host normally wants: everything except outbound network access and persistent state.
    /// Today that is
    /// <see cref="Console"/>, <see cref="Timers"/>, <see cref="Encoding"/>, <see cref="Base64"/>,
    /// <see cref="StructuredClone"/>, <see cref="Crypto"/>, <see cref="Performance"/>, <see cref="Events"/>,
    /// <see cref="Url"/>, <see cref="Files"/>, <see cref="Navigator"/>, <see cref="Streams"/>,
    /// <see cref="Scheduler"/>, <see cref="Messaging"/>, <see cref="Reporting"/>, <see cref="Compression"/>,
    /// <see cref="IdleCallback"/>, <see cref="GlobalEvents"/> and <see cref="WebLocks"/>; it grows as further
    /// features land, and never comes to include fetch, <see cref="Storage"/>, <see cref="FetchEvents"/>,
    /// <see cref="Workers"/> or <see cref="XmlHttpRequest"/>.
    /// </summary>
    Default = Console | Timers | Encoding | Base64 | StructuredClone | Crypto | Performance | Events | Url | Files | Navigator | Streams | Scheduler | Messaging | Reporting | Compression | IdleCallback | GlobalEvents | WebLocks,
}
#endif
