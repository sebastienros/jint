#if NET8_0_OR_GREATER
using Jint.WebApi.Abort;
using Jint.WebApi.Base64;
using Jint.WebApi.Compression;
using Jint.WebApi.Caches;
using Jint.WebApi.Console;
using Jint.WebApi.Crypto;
using Jint.WebApi.DomException;
using Jint.WebApi.Encoding;
using Jint.WebApi.Events;
using Jint.WebApi.Fetch;
using Jint.WebApi.FetchEvents;
using Jint.WebApi.Files;
using Jint.WebApi.GlobalEvents;
using Jint.WebApi.Idle;
using Jint.WebApi.IndexedDb;
using Jint.WebApi.Locks;
using Jint.WebApi.Messaging;
using Jint.WebApi.Navigator;
using Jint.WebApi.ServerSentEvents;
using Jint.WebApi.StructuredClone;
using Jint.WebApi.Performance;
using Jint.WebApi.Reporting;
using Jint.WebApi.Scheduling;
using Jint.WebApi.Storage;
using Jint.WebApi.Streams;
using Jint.WebApi.Timers;
using Jint.WebApi.Url;
using Jint.WebApi.Url.Pattern;
using Jint.WebApi.WebSockets;
using Jint.WebApi.Xhr;
using Jint.WebApi.Workers;

namespace Jint.Runtime;

// The opt-in web platform APIs, lazily created per realm exactly like the ECMAScript intrinsics beside them.
//
// This part is gated on net8.0, so its documentation cannot be the type's: a doc comment here is absent from
// the netstandard and net472 assemblies, which is what PublicApiDocumentationTest's cross-target-framework
// check exists to notice. The type's summary is on the ungated part in Intrinsics.cs.
//
// Reaching one of these accessors is what creates it, and nothing but the global installed by
// Jint.WebApi.WebApiRegistration reaches them - which is itself a lazy property descriptor. So an engine that
// enabled a feature whose global the script never mentions has still built nothing, and a ShadowRealm's
// intrinsics are simply never asked.
public sealed partial class Intrinsics
{
    private WebIntrinsics? _web;

    /// <summary>
    /// What the accessors below have created, in an object of its own: most engines enable no web API, and about a hundred
    /// empty fields would double the size of the intrinsics of each of them.
    /// </summary>
    private WebIntrinsics Web => _web ??= new WebIntrinsics();

    private sealed class WebIntrinsics
    {
        internal DomExceptionConstructor? DomException;
        internal QuotaExceededErrorConstructor? QuotaExceededError;
        internal ConsoleInstance? Console;
        internal TimerFunctions? Timers;
        internal TextEncoderConstructor? TextEncoder;
        internal TextDecoderConstructor? TextDecoder;
        internal Base64Function? Atob;
        internal Base64Function? Btoa;
        internal StructuredCloneFunction? StructuredClone;
        internal UrlConstructor? WebApiUrl;
        internal UrlSearchParamsConstructor? WebApiUrlSearchParams;
        internal UrlPatternConstructor? WebApiUrlPattern;
        internal CryptoConstructor? Crypto;
        internal JsCrypto? CryptoObject;
        internal SubtleCryptoConstructor? SubtleCrypto;
        internal JsSubtleCrypto? SubtleCryptoObject;
        internal CryptoKeyConstructor? CryptoKey;
        internal PerformanceConstructor? Performance;
        internal JsPerformance? PerformanceObject;
        internal PerformanceEntryConstructor? PerformanceEntry;
        internal PerformanceResourceTimingConstructor? PerformanceResourceTiming;
        internal PerformanceNavigationTimingConstructor? PerformanceNavigationTiming;
        internal PerformanceMarkConstructor? PerformanceMark;
        internal PerformanceMeasureConstructor? PerformanceMeasure;
        internal PerformanceObserverConstructor? PerformanceObserver;
        internal PerformanceObserverEntryListConstructor? PerformanceObserverEntryList;
        internal NavigatorConstructor? Navigator;
        internal JsNavigator? NavigatorObject;
        internal BlobConstructor? Blob;
        internal FileConstructor? File;
        internal FormDataConstructor? FormData;
        internal FormDataIteratorPrototype? FormDataIteratorPrototype;
        internal FileReaderConstructor? FileReader;
        internal EventConstructor? Event;
        internal CustomEventConstructor? CustomEvent;
        internal EventTargetConstructor? EventTarget;
        internal AbortSignalConstructor? AbortSignal;
        internal AbortControllerConstructor? AbortController;
        internal ProgressEventConstructor? ProgressEvent;
        internal XmlHttpRequestEventTargetConstructor? XmlHttpRequestEventTarget;
        internal XmlHttpRequestUploadConstructor? XmlHttpRequestUpload;
        internal XmlHttpRequestConstructor? XmlHttpRequest;
        internal EventSourceConstructor? EventSource;
        internal WebSocketConstructor? WebSocket;
        internal CloseEventConstructor? CloseEvent;
        internal HeadersConstructor? Headers;
        internal RequestConstructor? Request;
        internal ResponseConstructor? Response;
        internal FetchFunction? Fetch;
        internal MessagePortConstructor? MessagePort;
        internal MessageChannelConstructor? MessageChannel;
        internal MessageEventConstructor? MessageEvent;
        internal BroadcastChannelConstructor? BroadcastChannel;
        internal CacheConstructor? Cache;
        internal CacheStorageConstructor? CacheStorage;
        internal JsCacheStorage? Caches;
        internal IndexedDbInterfaces? IndexedDb;
        internal DomStringListConstructor? DomStringList;
        internal LockManagerConstructor? LockManager;
        internal JsLockManager? LockManagerObject;
        internal LockConstructor? Lock;
        internal ReadableStreamConstructor? ReadableStream;
        internal ReadableStreamDefaultReaderConstructor? ReadableStreamDefaultReader;
        internal ReadableStreamDefaultControllerConstructor? ReadableStreamDefaultController;
        internal ReadableStreamBYOBReaderConstructor? ReadableStreamBYOBReader;
        internal ReadableByteStreamControllerConstructor? ReadableByteStreamController;
        internal ReadableStreamBYOBRequestConstructor? ReadableStreamBYOBRequest;
        internal ReadableStreamAsyncIteratorPrototype? ReadableStreamAsyncIteratorPrototype;
        internal WritableStreamConstructor? WritableStream;
        internal WritableStreamDefaultWriterConstructor? WritableStreamDefaultWriter;
        internal WritableStreamDefaultControllerConstructor? WritableStreamDefaultController;
        internal TransformStreamConstructor? TransformStream;
        internal TransformStreamDefaultControllerConstructor? TransformStreamDefaultController;
        internal CountQueuingStrategyConstructor? CountQueuingStrategy;
        internal ByteLengthQueuingStrategyConstructor? ByteLengthQueuingStrategy;
        internal SchedulerConstructor? Scheduler;
        internal JsScheduler? SchedulerObject;
        internal TaskSignalConstructor? TaskSignal;
        internal TaskControllerConstructor? TaskController;
        internal TaskPriorityChangeEventConstructor? TaskPriorityChangeEvent;
        internal ReportErrorFunction? ReportError;
        internal ErrorEventConstructor? ErrorEvent;
        internal PromiseRejectionEventConstructor? PromiseRejectionEvent;
        internal GlobalEventFunctions? GlobalEventFunctions;
        internal WorkerConstructor? Worker;
        internal WorkerGlobalScopeConstructor? WorkerGlobalScope;
        internal DedicatedWorkerGlobalScopeConstructor? DedicatedWorkerGlobalScope;
        internal FetchEventConstructor? FetchEvent;
        internal StorageConstructor? Storage;
        internal JsStorage? LocalStorage;
        internal JsStorage? SessionStorage;
        internal TextEncoderStreamConstructor? TextEncoderStream;
        internal TextDecoderStreamConstructor? TextDecoderStream;
        internal CompressionStreamConstructor? CompressionStream;
        internal DecompressionStreamConstructor? DecompressionStream;
        internal IdleCallbackFunctions? IdleCallbacks;
        internal IdleDeadlineConstructor? IdleDeadline;
    }

    internal DomExceptionConstructor DomException =>
        Web.DomException ??= new DomExceptionConstructor(_engine, _realm, Function.PrototypeObject, Error.PrototypeObject);

    /// <summary>
    /// <c>QuotaExceededError</c> inherits from <c>DOMException</c>, so reaching it builds <c>DOMException</c>
    /// too — which is what makes <c>Object.getPrototypeOf(QuotaExceededError) === DOMException</c> hold however
    /// the two were first touched, and what lets an engine-thrown quota error reach this one object whether the
    /// script has ever named it or not.
    /// </summary>
    internal QuotaExceededErrorConstructor QuotaExceededError =>
        Web.QuotaExceededError ??= new QuotaExceededErrorConstructor(_engine, _realm, DomException);

    internal ConsoleInstance Console =>
        Web.Console ??= new ConsoleInstance(_engine, _realm, Object.PrototypeObject);

    /// <summary>
    /// The timer globals, which are five ordinary functions rather than one object — this holder exists only
    /// so that a realm builds one of each, and each of the five is itself built on first access.
    /// </summary>
    internal TimerFunctions Timers =>
        Web.Timers ??= TimerFunctions.Create(_engine, _realm);

    internal TextEncoderConstructor TextEncoder =>
        Web.TextEncoder ??= new TextEncoderConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal TextDecoderConstructor TextDecoder =>
        Web.TextDecoder ??= new TextDecoderConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal Base64Function Atob =>
        Web.Atob ??= new Base64Function(_engine, _realm, Function.PrototypeObject, isAtob: true);

    internal Base64Function Btoa =>
        Web.Btoa ??= new Base64Function(_engine, _realm, Function.PrototypeObject, isAtob: false);

    internal StructuredCloneFunction StructuredClone =>
        Web.StructuredClone ??= new StructuredCloneFunction(_engine, _realm, Function.PrototypeObject);

    internal BlobConstructor Blob =>
        Web.Blob ??= new BlobConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal FileConstructor File =>
        Web.File ??= new FileConstructor(_engine, _realm, Blob);

    internal FormDataConstructor FormData =>
        Web.FormData ??= new FormDataConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal FormDataIteratorPrototype FormDataIteratorPrototype =>
        Web.FormDataIteratorPrototype ??= new FormDataIteratorPrototype(_engine, _realm, IteratorPrototype);

    /// <summary>
    /// The <c>FileReader</c> interface object. It inherits from <c>EventTarget</c>, so reaching it builds
    /// that too — which is what makes <c>reader instanceof EventTarget</c> hold however the two were first
    /// touched.
    /// </summary>
    internal FileReaderConstructor FileReader =>
        Web.FileReader ??= new FileReaderConstructor(_engine, _realm, EventTarget);

    internal UrlConstructor WebApiUrl =>
        Web.WebApiUrl ??= new UrlConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal UrlSearchParamsConstructor WebApiUrlSearchParams =>
        Web.WebApiUrlSearchParams ??= new UrlSearchParamsConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal UrlPatternConstructor WebApiUrlPattern =>
        Web.WebApiUrlPattern ??= new UrlPatternConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal EventConstructor Event =>
        Web.Event ??= new EventConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// <c>CustomEvent</c> inherits from <c>Event</c>, so reaching it builds <c>Event</c> too — which is what
    /// makes <c>Object.getPrototypeOf(CustomEvent) === Event</c> hold however the two were first touched.
    /// </summary>
    internal CustomEventConstructor CustomEvent =>
        Web.CustomEvent ??= new CustomEventConstructor(_engine, _realm, Event);

    internal EventTargetConstructor EventTarget =>
        Web.EventTarget ??= new EventTargetConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary><c>AbortSignal</c> inherits from <c>EventTarget</c>.</summary>
    internal AbortSignalConstructor AbortSignal =>
        Web.AbortSignal ??= new AbortSignalConstructor(_engine, _realm, EventTarget);

    internal AbortControllerConstructor AbortController =>
        Web.AbortController ??= new AbortControllerConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject, AbortSignal);

    /// <summary><c>ProgressEvent</c> inherits from <c>Event</c>.</summary>
    internal ProgressEventConstructor ProgressEvent =>
        Web.ProgressEvent ??= new ProgressEventConstructor(_engine, _realm, Event);

    /// <summary><c>XMLHttpRequestEventTarget</c> inherits from <c>EventTarget</c>.</summary>
    internal XmlHttpRequestEventTargetConstructor XmlHttpRequestEventTarget =>
        Web.XmlHttpRequestEventTarget ??= new XmlHttpRequestEventTargetConstructor(_engine, _realm, EventTarget);

    /// <summary><c>XMLHttpRequestUpload</c> inherits from <c>XMLHttpRequestEventTarget</c>.</summary>
    internal XmlHttpRequestUploadConstructor XmlHttpRequestUpload =>
        Web.XmlHttpRequestUpload ??= new XmlHttpRequestUploadConstructor(_engine, _realm, XmlHttpRequestEventTarget);

    /// <summary><c>XMLHttpRequest</c> inherits from <c>XMLHttpRequestEventTarget</c>.</summary>
    internal XmlHttpRequestConstructor XmlHttpRequest =>
        Web.XmlHttpRequest ??= new XmlHttpRequestConstructor(_engine, _realm, XmlHttpRequestEventTarget);

    /// <summary><c>EventSource</c> inherits from <c>EventTarget</c>.</summary>
    internal EventSourceConstructor EventSource =>
        Web.EventSource ??= new EventSourceConstructor(_engine, _realm, EventTarget);

    /// <summary><c>CloseEvent</c> inherits from <c>Event</c>.</summary>
    internal CloseEventConstructor CloseEvent =>
        Web.CloseEvent ??= new CloseEventConstructor(_engine, _realm, Event);

    /// <summary><c>WebSocket</c> inherits from <c>EventTarget</c>.</summary>
    internal WebSocketConstructor WebSocket =>
        Web.WebSocket ??= new WebSocketConstructor(_engine, _realm, EventTarget);

    /// <summary>
    /// The global <c>fetch</c> function — one per realm, built on first access like every intrinsic beside it.
    /// </summary>
    internal FetchFunction Fetch =>
        Web.Fetch ??= FetchFunction.Create(_engine, _realm, Function.PrototypeObject);

    internal HeadersConstructor Headers =>
        Web.Headers ??= new HeadersConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal RequestConstructor Request =>
        Web.Request ??= new RequestConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal ResponseConstructor Response =>
        Web.Response ??= new ResponseConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary><c>MessagePort</c> inherits from <c>EventTarget</c>.</summary>
    internal MessagePortConstructor MessagePort =>
        Web.MessagePort ??= new MessagePortConstructor(_engine, _realm, EventTarget);

    internal MessageChannelConstructor MessageChannel =>
        Web.MessageChannel ??= new MessageChannelConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary><c>MessageEvent</c> inherits from <c>Event</c>.</summary>
    internal MessageEventConstructor MessageEvent =>
        Web.MessageEvent ??= new MessageEventConstructor(_engine, _realm, Event);

    /// <summary><c>BroadcastChannel</c> inherits from <c>EventTarget</c>.</summary>
    internal BroadcastChannelConstructor BroadcastChannel =>
        Web.BroadcastChannel ??= new BroadcastChannelConstructor(_engine, _realm, EventTarget);

    internal IndexedDbInterfaces IndexedDb => Web.IndexedDb ??= new IndexedDbInterfaces(_engine, _realm);
    internal DomStringListConstructor DomStringList => Web.DomStringList ??= new DomStringListConstructor(_engine, _realm);

    internal CacheConstructor Cache =>
        Web.Cache ??= new CacheConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal CacheStorageConstructor CacheStorage =>
        Web.CacheStorage ??= new CacheStorageConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// The <c>caches</c> object, which reads the engine's cache storage provider and therefore needs the
    /// web-API state <c>WebApiRegistration</c> created alongside the global.
    /// </summary>
    internal JsCacheStorage Caches =>
        Web.Caches ??= JsCacheStorage.Create(_engine, _realm);

    /// <summary>
    /// The <c>Crypto</c> interface object. Reaching it builds <c>Crypto.prototype</c>, which is what the
    /// <c>crypto</c> object inherits from — so <c>crypto instanceof Crypto</c> holds however the two were
    /// first touched.
    /// </summary>
    internal CryptoConstructor Crypto =>
        Web.Crypto ??= new CryptoConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>The <c>crypto</c> global — one per realm, and the brand every member of the interface checks.</summary>
    internal JsCrypto CryptoObject => Web.CryptoObject ??= JsCrypto.Create(_engine, _realm);

    /// <summary>
    /// The <c>SubtleCrypto</c> interface object. A browser exposes it only in a secure context, which an
    /// embedded engine has no way to be; see <c>SubtleCryptoConstructor</c>.
    /// </summary>
    internal SubtleCryptoConstructor SubtleCrypto =>
        Web.SubtleCrypto ??= new SubtleCryptoConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// The object <c>crypto.subtle</c> answers with. It has no global of its own — the only way to reach it
    /// is through the <c>crypto</c> object, whose accessor returns this one every time, which is what makes
    /// <c>crypto.subtle === crypto.subtle</c> hold.
    /// </summary>
    internal JsSubtleCrypto SubtleCryptoObject =>
        Web.SubtleCryptoObject ??= JsSubtleCrypto.Create(_engine, _realm);

    /// <summary>
    /// The <c>CryptoKey</c> interface object. It is reached both from the global of an engine with the crypto
    /// feature and from the operations that build keys, so a key made before the script ever mentions
    /// <c>CryptoKey</c> still has that very object's <c>prototype</c> as its <c>[[Prototype]]</c>.
    /// </summary>
    internal CryptoKeyConstructor CryptoKey =>
        Web.CryptoKey ??= new CryptoKeyConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// The <c>Performance</c> interface object. Reaching it builds <c>Performance.prototype</c>, which is what
    /// the <c>performance</c> object inherits from.
    /// </summary>
    /// <remarks>
    /// <c>Performance</c> inherits from <c>EventTarget</c>, so reaching it builds that too — which is what
    /// makes <c>performance instanceof EventTarget</c> hold however the two were first touched.
    /// </remarks>
    internal PerformanceConstructor Performance =>
        Web.Performance ??= new PerformanceConstructor(_engine, _realm, EventTarget);

    /// <summary>
    /// The <c>performance</c> object, which reads the engine's time origin and therefore needs the web-API
    /// state <c>WebApiRegistration</c> created alongside the global.
    /// </summary>
    internal JsPerformance PerformanceObject =>
        Web.PerformanceObject ??= JsPerformance.Create(_engine, _realm);

    internal PerformanceEntryConstructor PerformanceEntry =>
        Web.PerformanceEntry ??= new PerformanceEntryConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal PerformanceResourceTimingConstructor PerformanceResourceTiming =>
        Web.PerformanceResourceTiming ??= new PerformanceResourceTimingConstructor(_engine, _realm, PerformanceEntry);

    internal PerformanceNavigationTimingConstructor PerformanceNavigationTiming =>
        Web.PerformanceNavigationTiming ??= new PerformanceNavigationTimingConstructor(_engine, _realm, PerformanceResourceTiming);

    /// <summary>
    /// <c>PerformanceMark</c> inherits from <c>PerformanceEntry</c>, so reaching it builds
    /// <c>PerformanceEntry</c> too — which is what makes
    /// <c>Object.getPrototypeOf(PerformanceMark) === PerformanceEntry</c> hold however the two were first
    /// touched.
    /// </summary>
    internal PerformanceMarkConstructor PerformanceMark =>
        Web.PerformanceMark ??= new PerformanceMarkConstructor(_engine, _realm, PerformanceEntry);

    /// <summary><c>PerformanceMeasure</c> inherits from <c>PerformanceEntry</c>.</summary>
    internal PerformanceMeasureConstructor PerformanceMeasure =>
        Web.PerformanceMeasure ??= new PerformanceMeasureConstructor(_engine, _realm, PerformanceEntry);

    /// <summary>The <c>PerformanceObserver</c> interface object, and the holder of its one static member.</summary>
    internal PerformanceObserverConstructor PerformanceObserver =>
        Web.PerformanceObserver ??= new PerformanceObserverConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>The <c>PerformanceObserverEntryList</c> interface object, of what a callback is handed.</summary>
    internal PerformanceObserverEntryListConstructor PerformanceObserverEntryList =>
        Web.PerformanceObserverEntryList ??= new PerformanceObserverEntryListConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// The <c>Navigator</c> interface object. Reaching it builds <c>Navigator.prototype</c>, which is what the
    /// <c>navigator</c> object inherits from and where its one member lives.
    /// </summary>
    internal NavigatorConstructor Navigator =>
        Web.Navigator ??= new NavigatorConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// The <c>navigator</c> object — the realm's one instance, carrying no state and no own properties.
    /// </summary>
    internal JsNavigator NavigatorObject =>
        Web.NavigatorObject ??= JsNavigator.Create(_engine, _realm);

    /// <summary>
    /// The <c>LockManager</c> interface object. Reaching it builds <c>LockManager.prototype</c>, which is
    /// what <c>navigator.locks</c> inherits from and where both of its operations live.
    /// </summary>
    internal LockManagerConstructor LockManager =>
        Web.LockManager ??= new LockManagerConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// The <c>navigator.locks</c> object. <c>locks</c> is a <c>[SameObject]</c> attribute, so this memo is
    /// what makes two reads answer with one object.
    /// </summary>
    internal JsLockManager LockManagerObject =>
        Web.LockManagerObject ??= JsLockManager.Create(_engine, _realm);

    /// <summary>The <c>Lock</c> interface object, of what a granted callback is handed.</summary>
    internal LockConstructor Lock =>
        Web.Lock ??= new LockConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal ReadableStreamConstructor ReadableStream =>
        Web.ReadableStream ??= new ReadableStreamConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// <c>ReadableStreamDefaultReader</c>, <c>ReadableStreamDefaultController</c> and the writable and
    /// transform interfaces beside them are globals like the five a script constructs by name: every
    /// interface the Streams Standard declares is <c>[Exposed=*]</c>, and <c>WebApiRegistration</c> installs
    /// all thirteen. Each is also the object its instances inherit from, so
    /// <c>Object.getPrototypeOf(reader) === ReadableStreamDefaultReader.prototype</c> holds and an
    /// <c>instanceof</c> is answered by the prototype chain rather than by a brand shim.
    /// </summary>
    internal ReadableStreamDefaultReaderConstructor ReadableStreamDefaultReader =>
        Web.ReadableStreamDefaultReader ??= new ReadableStreamDefaultReaderConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal ReadableStreamDefaultControllerConstructor ReadableStreamDefaultController =>
        Web.ReadableStreamDefaultController ??= new ReadableStreamDefaultControllerConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// The three byte-stream interfaces, which follow the same rule: globals, and the objects their instances
    /// inherit from. A byte stream is still asked for with <c>new ReadableStream({ type: "bytes" })</c> and a
    /// BYOB reader with <c>stream.getReader({ mode: "byob" })</c> — what naming the interface is for is an
    /// <c>instanceof</c>, a prototype patch, and the feature detection a library performing stream work opens
    /// with.
    /// </summary>
    internal ReadableStreamBYOBReaderConstructor ReadableStreamBYOBReader =>
        Web.ReadableStreamBYOBReader ??= new ReadableStreamBYOBReaderConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal ReadableByteStreamControllerConstructor ReadableByteStreamController =>
        Web.ReadableByteStreamController ??= new ReadableByteStreamControllerConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal ReadableStreamBYOBRequestConstructor ReadableStreamBYOBRequest =>
        Web.ReadableStreamBYOBRequest ??= new ReadableStreamBYOBRequestConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// <c>%ReadableStreamAsyncIteratorPrototype%</c>, whose <c>[[Prototype]]</c> is
    /// <c>%AsyncIteratorPrototype%</c> — which is what gives an iterator obtained from a stream the async
    /// iterator helpers.
    /// </summary>
    internal ReadableStreamAsyncIteratorPrototype ReadableStreamAsyncIteratorPrototype =>
        Web.ReadableStreamAsyncIteratorPrototype ??= new ReadableStreamAsyncIteratorPrototype(_engine, _realm, AsyncIteratorPrototype);

    internal WritableStreamConstructor WritableStream =>
        Web.WritableStream ??= new WritableStreamConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal WritableStreamDefaultWriterConstructor WritableStreamDefaultWriter =>
        Web.WritableStreamDefaultWriter ??= new WritableStreamDefaultWriterConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal WritableStreamDefaultControllerConstructor WritableStreamDefaultController =>
        Web.WritableStreamDefaultController ??= new WritableStreamDefaultControllerConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal TransformStreamConstructor TransformStream =>
        Web.TransformStream ??= new TransformStreamConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal TransformStreamDefaultControllerConstructor TransformStreamDefaultController =>
        Web.TransformStreamDefaultController ??= new TransformStreamDefaultControllerConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal CountQueuingStrategyConstructor CountQueuingStrategy =>
        Web.CountQueuingStrategy ??= new CountQueuingStrategyConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal ByteLengthQueuingStrategyConstructor ByteLengthQueuingStrategy =>
        Web.ByteLengthQueuingStrategy ??= new ByteLengthQueuingStrategyConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// The <c>Scheduler</c> interface object. Reaching it builds <c>Scheduler.prototype</c>, which is what the
    /// <c>scheduler</c> object inherits from and where both of its operations live.
    /// </summary>
    internal SchedulerConstructor Scheduler =>
        Web.Scheduler ??= new SchedulerConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// The <c>scheduler</c> object, which reaches the engine's prioritized task queues and the timer queue a
    /// delayed <c>postTask</c> waits on — both created by <c>WebApiRegistration</c> alongside the global.
    /// </summary>
    internal JsScheduler SchedulerObject =>
        Web.SchedulerObject ??= JsScheduler.Create(_engine, _realm);

    /// <summary>
    /// <c>TaskSignal</c> inherits from <c>AbortSignal</c>, so reaching it builds <c>AbortSignal</c> — and
    /// therefore <c>EventTarget</c> — too, whether or not the events feature installed their globals.
    /// </summary>
    internal TaskSignalConstructor TaskSignal =>
        Web.TaskSignal ??= new TaskSignalConstructor(_engine, _realm, AbortSignal);

    /// <summary><c>TaskController</c> inherits from <c>AbortController</c>.</summary>
    internal TaskControllerConstructor TaskController =>
        Web.TaskController ??= new TaskControllerConstructor(_engine, _realm, AbortController, TaskSignal);

    /// <summary><c>TaskPriorityChangeEvent</c> inherits from <c>Event</c>.</summary>
    internal TaskPriorityChangeEventConstructor TaskPriorityChangeEvent =>
        Web.TaskPriorityChangeEvent ??= new TaskPriorityChangeEventConstructor(_engine, _realm, Event);

    internal ReportErrorFunction ReportError =>
        Web.ReportError ??= new ReportErrorFunction(_engine, _realm, Function.PrototypeObject);

    /// <summary><c>ErrorEvent</c> inherits from <c>Event</c>.</summary>
    internal ErrorEventConstructor ErrorEvent =>
        Web.ErrorEvent ??= new ErrorEventConstructor(_engine, _realm, Event);

    /// <summary><c>PromiseRejectionEvent</c> inherits from <c>Event</c>.</summary>
    internal PromiseRejectionEventConstructor PromiseRejectionEvent =>
        Web.PromiseRejectionEvent ??= new PromiseRejectionEventConstructor(_engine, _realm, Event);

    /// <summary>
    /// The three global event-target operations, which are ordinary functions rather than one object — this
    /// holder exists only so that a realm builds one of each, and each of the three is itself built on first
    /// access.
    /// </summary>
    internal GlobalEventFunctions GlobalEventFunctions =>
        Web.GlobalEventFunctions ??= Jint.WebApi.GlobalEvents.GlobalEventFunctions.Create(_engine, _realm);

    /// <summary><c>Worker</c> inherits from <c>EventTarget</c>.</summary>
    internal WorkerConstructor Worker =>
        Web.Worker ??= new WorkerConstructor(_engine, _realm, EventTarget);

    /// <summary>
    /// The <c>WorkerGlobalScope</c> interface object. Reached only from <c>WorkerGlobalScope.Install</c>, on a
    /// worker engine, because the interface is <c>[Exposed=Worker]</c> — an engine that <i>creates</i> workers
    /// is not one.
    /// </summary>
    internal WorkerGlobalScopeConstructor WorkerGlobalScope =>
        Web.WorkerGlobalScope ??= new WorkerGlobalScopeConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// The <c>DedicatedWorkerGlobalScope</c> interface object, which inherits from the one above — so reaching
    /// it builds both, and <c>Object.getPrototypeOf(DedicatedWorkerGlobalScope) === WorkerGlobalScope</c> holds
    /// however the two were first touched.
    /// </summary>
    internal DedicatedWorkerGlobalScopeConstructor DedicatedWorkerGlobalScope =>
        Web.DedicatedWorkerGlobalScope ??= new DedicatedWorkerGlobalScopeConstructor(_engine, _realm, WorkerGlobalScope);

    /// <summary>
    /// <c>FetchEvent</c> inherits from <c>ExtendableEvent</c> in the IDL and from <c>Event</c> here, which is
    /// the whole of the flat-shape reduction — <c>Jint.WebApi.FetchEvents.JsFetchEvent</c> argues it.
    /// </summary>
    internal FetchEventConstructor FetchEvent =>
        Web.FetchEvent ??= new FetchEventConstructor(_engine, _realm, Event);

    internal StorageConstructor Storage =>
        Web.Storage ??= new StorageConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// The one <c>localStorage</c> object of this realm. Built on first access and then kept, so
    /// <c>localStorage === localStorage</c> holds — the HTML Standard achieves the same by remembering the
    /// object in the document's "local storage holder".
    /// </summary>
    internal JsStorage LocalStorage =>
        Web.LocalStorage ??= JsStorage.Create(_engine, _realm, Storage, StorageKind.Local);

    /// <inheritdoc cref="LocalStorage" />
    internal JsStorage SessionStorage =>
        Web.SessionStorage ??= JsStorage.Create(_engine, _realm, Storage, StorageKind.Session);

    /// <summary>
    /// The four transform streams other standards define. Each is an interface of its own rather than a
    /// <c>TransformStream</c> subclass, so none of them shares a prototype with <see cref="TransformStream"/>
    /// — but each owns one, which is why reaching any of these builds the streams intrinsics too.
    /// </summary>
    internal TextEncoderStreamConstructor TextEncoderStream =>
        Web.TextEncoderStream ??= new TextEncoderStreamConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal TextDecoderStreamConstructor TextDecoderStream =>
        Web.TextDecoderStream ??= new TextDecoderStreamConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal CompressionStreamConstructor CompressionStream =>
        Web.CompressionStream ??= new CompressionStreamConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    internal DecompressionStreamConstructor DecompressionStream =>
        Web.DecompressionStream ??= new DecompressionStreamConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);

    /// <summary>
    /// The two idle-callback globals, which are ordinary functions rather than one object — this holder exists
    /// only so that a realm builds one of each, and each of the two is itself built on first access.
    /// </summary>
    internal IdleCallbackFunctions IdleCallbacks =>
        Web.IdleCallbacks ??= IdleCallbackFunctions.Create(_engine, _realm);

    internal IdleDeadlineConstructor IdleDeadline =>
        Web.IdleDeadline ??= new IdleDeadlineConstructor(_engine, _realm, Function.PrototypeObject, Object.PrototypeObject);
}
#endif
