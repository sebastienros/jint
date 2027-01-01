#if NET8_0_OR_GREATER
#nullable enable

using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Jint.WebApi;
using Jint.WebApi.Fetch;

namespace Jint.Tests.Wpt;

/// <summary>
/// One test's outcome as the shim recorded it.
/// </summary>
internal readonly record struct WptTestResult(string Name, string Status, string? Message)
{
    internal bool Passed => string.Equals(Status, "PASS", StringComparison.Ordinal);
}

/// <summary>
/// Everything one <c>.any.js</c> file produced.
/// </summary>
/// <param name="Results">The tests it registered, in registration order.</param>
/// <param name="HarnessError">
/// Set when the file could not be run to the point of producing results at all — a throw out of the file's
/// top level, a missing vendored resource, or the harness never reporting itself complete. It is deliberately
/// nothing a per-test exclusion can cover, because there is no test to name.
/// </param>
/// <param name="TimerClockEvidence">The controlled lane's pump counts and independent timer/host elapsed time.</param>
internal sealed record WptRunOutcome(
    IReadOnlyList<WptTestResult> Results, string? HarnessError, string? TimerClockEvidence = null);

/// <summary>
/// The driver's <see cref="DiagnosticsSink"/>, and the reason every engine it builds has one.
/// </summary>
/// <remarks>
/// <para>
/// <b>Installing a sink is what gives an engine-invoked callback the browser's behaviour.</b> Jint reports an
/// exception escaping a timer handler, an event listener or a <c>queueMicrotask</c> callback — and carries on
/// — only where the host gave it somewhere to report to; with no sink the throw erupts from whatever is
/// pumping, which is the documented contract and the one an embedder that configured nothing keeps. A
/// conformance corpus is written against the other half of that contract: HTML invokes those callbacks with
/// WebIDL's <c>"report"</c> exception behaviour, so <c>html/webappapis/microtask-queuing/queue-microtask-exceptions.any.js</c>
/// registers an <c>error</c> listener and expects the failure to arrive there rather than to take the file
/// down. The shipped code already makes this exact choice one level in: <c>WorkerRequest.CreateDefaultOptions</c>
/// installs <see cref="DiagnosticsSink.Null"/> on every worker engine, for the same reason and in the same
/// words. So the driver's engines get a sink too — and the worker lane's engine gets <i>this</i> one rather
/// than the default null, so a file's environment does not depend on which lane ran it.
/// </para>
/// <para>
/// <b>What it must not do is make the report disappear.</b> Before there was a sink, an exception escaping a
/// callback erupted and the driver reported a harness error for the whole file — loudly, which is what
/// upstream's own harness does too: <c>testharness.js</c> installs a global <c>onerror</c> and fails the run
/// unless the file declared <c>setup({allow_uncaught_exception: true})</c>. Swallowing it instead would let a
/// file go green while a real defect hid inside a callback nobody was watching, which is the one thing a
/// corpus this size must not be able to do. So the reports are recorded, and
/// <see cref="WptHarness"/> turns any that the file did not declare itself ready for into the same harness
/// error the eruption used to be.
/// </para>
/// <para>
/// Only <see cref="DiagnosticEventKind.UncaughtCallbackError"/> is kept. The other kinds are not failures a
/// file has to declare: a promise rejection reaches the sink at <c>HostPromiseRejectionTracker</c>'s cadence
/// and every <c>promise_rejects_*</c> assertion in the corpus produces a pair of them, <c>reportError</c> is a
/// suite calling an API, and <c>WorkerError</c> is the worker lane's copy of an
/// <see cref="DiagnosticEventKind.UncaughtCallbackError"/> this sink has already been told about directly.
/// </para>
/// <para>
/// <b>And what it must not do is keep counting after the file is over.</b> A
/// <c>setup({single_test: true})</c> file is one test finished by <c>done()</c>, and three of the four in the
/// corpus arm a guard timer — <c>setTimeout(assert_unreached, 10)</c> — that a browser lets fire. Upstream's
/// own handler opens by ignoring it: <c>if (tests.file_is_test) { var test = tests.tests[0]; if (test.phase >=
/// test.phases.HAS_RESULT) return; }</c>, because the file's one test already has a result and there is
/// nothing left for a failure to be attributed to. Without that boundary the driver kept reaching the engine
/// after <c>done()</c> — <c>Engine.Execute</c> drains the event loop on its way out — and a guard timer that
/// came due inside that window became a harness error for a file that had passed. So
/// <see cref="Report"/> asks the same question upstream asks, at the same moment: see
/// <see cref="Watch"/>.
/// </para>
/// <para>
/// It needs no synchronization even though the worker lane shares one instance between two engines:
/// <see cref="WptWorkerProvider"/> is the cooperative provider, so the parent and every worker are pumped in
/// turn on the test's own thread and nothing here is ever reached from a second one.
/// </para>
/// </remarks>
internal sealed class WptDiagnosticsSink : DiagnosticsSink
{
    private readonly List<string> _uncaught = [];
    private readonly List<Engine> _watched = [];

    /// <summary>What escaped a callback the engine invoked, as text, in report order.</summary>
    internal IReadOnlyList<string> UncaughtCallbackErrors => _uncaught;

    /// <summary>
    /// Watches an engine for the shim's completion boundary, so that a report arriving after the file is over
    /// is ignored the way a browser ignores it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The engine rather than its <c>__wpt</c>, so that the question is asked when the answer is wanted.</b>
    /// A <see cref="DiagnosticEvent"/> says nothing about which engine raised it, and this sink is shared —
    /// the worker lane hands the same instance to the parent and to every worker. Holding one flag set from
    /// whichever shim published last would be a guess; holding the engines and reading each one's own
    /// <c>__wpt.fileTestComplete</c> at report time is upstream's guard, evaluated where upstream evaluates
    /// it. Registering the engine at the moment it is built also removes every ordering question: the worker
    /// lane's shim does not run until the worker's module evaluates, long after this.
    /// </para>
    /// <para>
    /// <b>At most one watched engine can ever answer yes</b>, so scanning them is exact rather than a
    /// widening. A run installs the shim in exactly one engine: the top-level lane's own, or — for a
    /// <c>// META: global=worker</c> file — the worker's, whose parent runs nothing but
    /// <c>new Worker(…)</c>. The one lane with several engines is
    /// <c>workers/modules/dedicated-worker-import.any.js</c>, whose workers run vendored corpus modules and
    /// never see this file at all.
    /// </para>
    /// </remarks>
    internal void Watch(Engine engine) => _watched.Add(engine);

    public override void Report(DiagnosticEvent report)
    {
        if (report.Kind == DiagnosticEventKind.UncaughtCallbackError && !FileTestComplete())
        {
            _uncaught.Add($"{report.CallbackSource}: {report.Exception?.Message}");
        }
    }

    /// <summary>
    /// Upstream's <c>tests.tests[0].phase &gt;= HAS_RESULT</c>, read off the shim. False for every file that
    /// did not declare <c>setup({single_test: true})</c>, which is what keeps this from becoming
    /// "<c>outstanding</c> is empty" — a file whose tests are all synchronous has an empty outstanding list
    /// from its first line, and a callback throwing there is still a harness error.
    /// </summary>
    private bool FileTestComplete()
    {
        foreach (var engine in _watched)
        {
            if (engine.GetValue("__wpt") is ObjectInstance wpt
                && TypeConverter.ToBoolean(wpt.Get("fileTestComplete")))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Runs one vendored <c>.any.js</c> file on a fresh engine and hands back what the shim recorded.
/// </summary>
/// <remarks>
/// <para>
/// <b>The engine under test supplies its own timers.</b> Unlike the test262 harness — which has no web APIs
/// to enable and therefore shims <c>setTimeout</c> onto the event loop itself — this driver enables
/// <see cref="WebApiFeatures.Timers"/> and installs no timer of its own, so a suite that schedules one
/// exercises the shipped <c>TimerQueue</c> and HTML's ordering rather than a second implementation written
/// for the harness. The streams corpus is what cashed that in: it reaches for <c>step_timeout</c> — the shim
/// forwards it straight onto the engine's <c>setTimeout</c> — at 45 sites, through <c>delay()</c> and
/// <c>flushAsyncEvents()</c> in <c>streams/resources/test-utils.js</c> and directly, so several hundred of
/// its assertions are decided by the queue's own ordering. The clock is <see cref="TimeProvider.System"/>,
/// except for the one source-pinned pure-timer file admitted by <see cref="WptTimerClock"/>. That file
/// advances timer time only between drained pumps; every lane still exercises the shipped queue.
/// </para>
/// <para>
/// <b>The engine also carries the fetch object model, and pointedly not <c>fetch</c>.</b>
/// <c>Headers</c>, <c>Request</c> and <c>Response</c> are not in <see cref="WebApiFeatures.Default"/> —
/// they ship with <see cref="WebApiFeatures.Fetch"/> — but a corpus reaches an algorithm through every
/// entry point the platform gives it, and two vendored suites need exactly that entry point.
/// <c>url/urlencoded-parser.any.js</c> runs each of its 35 inputs through <c>URLSearchParams</c>,
/// <c>Request.formData()</c> <i>and</i> <c>Response.formData()</c>, because a browser parses
/// <c>application/x-www-form-urlencoded</c> with one algorithm in all three places; and the two
/// <c>fetch/api/</c> suites are about the three interfaces and nothing else — every file in them builds its
/// own <c>Headers</c> or its own <c>Response</c> body, which is the property that let them be vendored while
/// the rest of that corpus, which talks to a server, could not. Withholding the three interfaces would not
/// test less of Jint, it would only turn a third of the url file into exclusions and leave the other 30
/// files unrunnable.
/// <c>WebApiRegistration.InstallFetchModel</c> is the same door <c>Engine.WebApi.SetFetchHandler</c>
/// opens for a host that must build a <c>Response</c> without being granted the network, and no shipped
/// feature flag names the model on its own — <see cref="WebApiFeatures.Fetch"/>,
/// <see cref="WebApiFeatures.CacheApi"/> and <see cref="WebApiFeatures.FetchEvents"/> each bring it with
/// something else. <b>Outbound network access is still what no suite gets</b>: the three interfaces
/// construct, parse and serialize, and nothing here can open a socket.
/// </para>
/// <para>
/// <b>Variants are not sharded.</b> A <c>// META: variant=?1-1000</c> line splits a suite across browser
/// runs, and the shard is chosen from <c>location.search</c>, which the shim leaves empty — so
/// <c>subsetTest</c> and <c>subsetTestByKey</c> run every case and one run of a file is the union of all of
/// its variants. That is what a single-process driver wants, and it is why there is one theory case per
/// file rather than one per variant.
/// </para>
/// </remarks>
internal static class WptHarness
{
    /// <summary>
    /// A real-time runaway guard, independent of the controlled timer clock. Reaching it is a harness
    /// failure, never a reason to retry or discard a result. Individual corpus watchdogs remain unchanged.
    /// </summary>
    private static readonly TimeSpan _harnessDeadline = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long the drive loop keeps pumping a server-backed file after the engine has run out of scheduled
    /// work and stopped making progress.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every other lane can treat "nothing queued and nothing scheduled" as proof that no amount of pumping
    /// will change the answer, because everything those files wait on is the engine's own clock or its own
    /// queue. A request in flight is neither: it is a completion on a thread pool thread that will
    /// <i>enqueue</i> when it lands, and until then there is no due time for
    /// <c>Tasks.TimeUntilNextScheduledWork</c> to report — which is exactly the case
    /// <c>Tasks.WaitForScheduledWork</c> documents as findable only by polling.
    /// </para>
    /// <para>
    /// So the server lane polls, and the idle timer is reset by <i>progress</i> — a test settling — rather
    /// than by the wall clock, so a file making 250 requests one after another never approaches it. It is
    /// deliberately longer than <c>Options.WebApi.Fetch.Timeout</c> below: a request the server never answers
    /// has to become a rejected promise and a failing test, and a drive loop that gave up first would report
    /// it as a stall for the whole file instead.
    /// </para>
    /// </remarks>
    private static readonly TimeSpan _offThreadGrace = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The bound on one <c>fetch()</c> against the driver's own loopback server — which is the whole call,
    /// <b>redirects included</b>, and not one hop.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The distinction is the whole reason this number is what it is. <c>Options.WebApi.Fetch.Timeout</c>
    /// bounds the call "from the call to the last byte of the body" (see <c>FetchOperation</c>), so
    /// <c>fetch/api/redirect/redirect-count.any.js</c> spends one budget on <b>twenty-one sequential
    /// round trips</b> plus every microtask checkpoint the engine pumps between them. This used to read ten
    /// seconds, justified by the observation that "a request to a server in this process is either answered
    /// at once or not at all" — true of one hop, and not true of the chain the option actually bounds. On a
    /// contended CI runner that chain outran ten seconds and the row failed with a <c>TimeoutError</c>, which
    /// then moved the corpus totals and reddened <c>WptCensusTests</c> alongside it (#3314).
    /// </para>
    /// <para>
    /// So the budget is the engine's own default rather than a lowered one: the harness had no reason to be
    /// stricter than the shipped configuration, and a lane whose slowest file makes twenty-one loopback round
    /// trips is the last place to be. It still has to sit well inside <see cref="_offThreadGrace"/> — see
    /// there — so that grace moves with it and a request the server never answers still becomes a failing
    /// test rather than a stalled file.
    /// </para>
    /// <para>
    /// Neither number costs a passing run anything. A timeout elapses only where a request is not answered
    /// and the grace only where a file stops making progress, so raising both changes how long a genuine
    /// failure takes to report and nothing else.
    /// </para>
    /// </remarks>
    private static readonly TimeSpan _fetchTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Every URL of this server-lane file names a port that the Fetch Standard blocks, and
    /// <see cref="WptServer.Owns"/> admits one port, so the filter would pass the file whatever the engine did.
    /// Its engine admits every loopback URL instead and answers it in process: only port blocking can fail a
    /// request, and no socket is opened either way.
    /// </summary>
    private const string RequestBadPort = "fetch/api/request/request-bad-port.any.js";

    private static readonly HttpClient _answersInProcess = new(new InProcessAnswer());

    private sealed class InProcessAnswer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }

    /// <summary>
    /// The files that run against <see cref="WptServer"/> — a real <c>fetch</c>, over a real socket, to the
    /// driver's own loopback origin — rather than against the shim's reader over the vendored tree.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It is a list rather than a rule, and deliberately so.</b> Giving the whole <c>fetch/api/</c> corpus
    /// the lane would turn thirty already-green rows into network-dependent ones for nothing: they build
    /// their own <c>Response</c> and never ask for a URL. Naming the files keeps the new failure surface to
    /// the rows that could not run at all before, and keeps the harness's oldest promise true for every other
    /// suite — no engine outside this list has <c>fetch</c> at all, so no suite outside it can open a socket.
    /// </para>
    /// <para>
    /// The lane's engine differs from every other one in exactly three ways, and each is forced by the files
    /// in it. <see cref="WebApiFeatures.Fetch"/> is on, because the whole point is to exercise the shipped
    /// <c>fetch</c> rather than a reader wearing its shape. <c>Options.WebApi.Fetch.UrlFilter</c> is
    /// <see cref="WptServer.Owns"/>, so the first hop and every redirect are checked against the driver's own
    /// port and a suite still cannot reach the network. And <c>location.href</c> is the file's own URL on that
    /// server, because <c>basic/stream-safe-creation.any.js</c> fetches it.
    /// </para>
    /// </remarks>
    private static readonly HashSet<string> _serverBackedFiles = new(StringComparer.Ordinal)
    {
        // The only vendored file of fetch/api/abort/: it builds its Requests from a relative url, and two of
        // its four groups hand one to fetch() to have the body consumed.
        "fetch/api/abort/request.any.js",

        "fetch/api/basic/accept-header.any.js",
        "fetch/api/basic/integrity.sub.any.js",
        "fetch/api/basic/request-head.any.js",
        "fetch/api/basic/request-headers-nonascii.any.js",
        "fetch/api/basic/request-referrer.any.js",
        "fetch/api/basic/response-null-body.any.js",
        "fetch/api/basic/scheme-about.any.js",
        "fetch/api/basic/stream-response.any.js",
        "fetch/api/basic/stream-safe-creation.any.js",
        "fetch/api/basic/text-utf8.any.js",
        "fetch/api/headers/header-values-normalize.any.js",
        "fetch/api/headers/header-values.any.js",
        "fetch/api/redirect/redirect-count.any.js",
        "fetch/api/redirect/redirect-empty-location.any.js",
        "fetch/api/redirect/redirect-location.any.js",
        "fetch/api/redirect/redirect-method.any.js",
        "fetch/api/response/json.any.js",
        "fetch/api/response/response-cancel-stream.any.js",
        "fetch/api/response/response-clone.any.js",
        "fetch/api/response/response-headers-guard.any.js",

        // The whole of fetch/api/request/ builds its Requests from relative urls, so every file in it needs
        // the API base URL the lane supplies — see BuildEngine.
        "fetch/api/request/forbidden-method.any.js",
        RequestBadPort,
        "fetch/api/request/request-clone-readable-stream-body.any.js",
        "fetch/api/request/request-constructor-init-body-override.any.js",
        "fetch/api/request/request-consume-empty.any.js",
        "fetch/api/request/request-consume.any.js",
        "fetch/api/request/request-disturbed.any.js",
        "fetch/api/request/request-error.any.js",
        "fetch/api/request/request-init-002.any.js",
        "fetch/api/request/request-init-contenttype.any.js",
        "fetch/api/request/request-init-stream.any.js",
        "fetch/api/request/request-structure.any.js",
    };

    /// <summary>
    /// The xhr corpus, which is the whole of the vendored <c>xhr/</c> directory: every file in it opens a
    /// URL, so a lane without a server could not run one of them. Added to the set above at first use rather
    /// than listed by hand, because the list would be the directory written out twice.
    /// </summary>
    private static readonly HashSet<string> _xhrFiles = new(WptCorpus.TestFiles("xhr"), StringComparer.Ordinal);

    /// <summary>Whether a file runs in the server lane. Read by the runner's inventory checks as well.</summary>
    internal static bool IsServerBacked(string testFilePath)
        => _serverBackedFiles.Contains(testFilePath) || _xhrFiles.Contains(testFilePath);

    /// <summary>Every file the server lane claims, so the inventory can hold the list to the corpus.</summary>
    internal static IEnumerable<string> ServerBackedFiles => _serverBackedFiles.Concat(_xhrFiles);

    /// <summary>
    /// The third lane: files that need the shipped <c>fetch</c> and <c>XMLHttpRequest</c> and no server at
    /// all, because the only URLs they open are <c>blob:</c> and <c>data:</c> ones — two of the Fetch
    /// Standard's local schemes, https://fetch.spec.whatwg.org/#local-scheme.
    /// </summary>
    /// <remarks>
    /// A blob URL names bytes the script itself created and a data URL carries its bytes in itself, so scheme
    /// fetch answers both without a transport and with no port to check them against. That is why these files
    /// cannot join the server lane — there is nothing for a server to serve — and why granting them the
    /// network features costs the driver's promise nothing: their <c>UrlFilter</c> refuses <b>every</b> URL,
    /// which is a stricter bound than the server lane's own, and both arms are reached before a filter is
    /// consulted at all.
    /// </remarks>
    private static readonly HashSet<string> _localSchemeFiles = new(StringComparer.Ordinal)
    {
        "FileAPI/url/url-with-fetch.any.js",
        "FileAPI/url/url-with-xhr.any.js",

        // Every request either makes is of a data: URL — scheme-data.any.js through fetch, and
        // unsupported-encodings.any.js through XMLHttpRequest with an overridden charset.
        "fetch/api/basic/scheme-data.any.js",
        "encoding/unsupported-encodings.any.js",
    };

    /// <summary>Whether a file runs in the local-scheme lane. Read by the runner's inventory checks as well.</summary>
    internal static bool IsLocalSchemeBacked(string testFilePath) => _localSchemeFiles.Contains(testFilePath);

    /// <summary>Every file the local-scheme lane claims, so the inventory can hold the list to the corpus.</summary>
    internal static IEnumerable<string> LocalSchemeBackedFiles => _localSchemeFiles;


    internal static WptRunOutcome Run(string testFilePath)
    {
        var directory = WptCorpus.DirectoryOf(testFilePath);
        var outcome = RunsInAWorker(testFilePath)
            ? RunInWorker(testFilePath, directory)
            : Execute(directory, MetaScripts(testFilePath, directory), Source(testFilePath), testFilePath);

        // The corpus inventory in Vendor/README.md is tallied from the run rather than maintained by hand, and
        // this is the one place every vendored file's outcome comes back through. Recording it here rather
        // than in the theory keeps the census out of the driver's own rules entirely — see WptCensus.
        WptCensus.Record(testFilePath, outcome);
        return outcome;
    }

    /// <summary>
    /// A file's own text, with what wptserve substitutes into a <c>.sub.</c> file before it serves it. There is
    /// one server and one port, so a second origin reads as the first.
    /// </summary>
    private static string Source(string testFilePath)
    {
        var source = WptCorpus.Read(testFilePath);
        return WptServerFiles.WantsSubstitution(testFilePath)
            ? WptServerFiles.Substitute(new WptSubstitutionContext(WptServer.Instance.Port, null), source, escapeAsHtml: false)
            : source;
    }

    /// <summary>
    /// Whether a file is run <b>inside a worker</b>: it is in the <c>workers/</c> corpus, and its own
    /// <c>// META: global=</c> line says it can be.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The directory decides the scope and the META key decides the suitability</b>, and neither half does
    /// the job alone. The directory alone would force a lane on a <c>workers/</c> file that is really about a
    /// <i>window</i> creating a worker — which is what most of upstream's <c>workers/</c> tree is, and what the
    /// not-vendored table is mostly full of. The META key alone would let a corpus bump move a settled suite
    /// into a worker by editing one comment, and would move exactly the wrong files: it is a list of the
    /// globals a file <i>supports</i>, so <c>global=window,worker</c> is true of both lanes and says nothing
    /// about which one is worth running.
    /// </para>
    /// <para>
    /// What the key genuinely rules out is a file that names no worker global at all: running such a file in a
    /// worker would be asserting window semantics against a global that is not one. And what the directory
    /// rules out is the opposite mistake — running <c>workers/Worker-custom-event.any.js</c> in the driver's
    /// top-level engine, where it would test that engine's own <c>addEventListener</c>, pass, and prove nothing
    /// about a worker. <c>WptTestRunner.EveryWorkerLaneFileIsAWorkersFile</c> pins both directions.
    /// </para>
    /// <para>
    /// Negated entries — upstream's <c>global=worker,!serviceworker</c> form — are subtractions from a group
    /// and can never add a global, so they are skipped rather than parsed.
    /// </para>
    /// </remarks>
    internal static bool RunsInAWorker(string testFilePath)
    {
        if (!testFilePath.StartsWith("workers/", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var value in MetaValues(WptCorpus.Read(testFilePath), "global="))
        {
            foreach (var entry in value.Split(','))
            {
                var name = entry.Trim();
                if (name.Length == 0 || name[0] == '!')
                {
                    continue;
                }

                if (name is "worker" or "dedicatedworker")
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The values of one <c>// META:</c> key, in declaration order.
    /// </summary>
    /// <remarks>
    /// The META block is a run of leading comment lines; the first line of code ends it. Both spellings
    /// upstream uses are accepted — <c>// META: global=worker</c> and the space-less <c>//META: global=worker</c>,
    /// which <c>workers/Worker-constructor-proto.any.js</c> is written with. Reading only the first spelling
    /// would drop a <c>script=</c> line silently, which presents as a suite failing on a missing helper rather
    /// than as a parsing bug.
    /// </remarks>
    /// <summary>
    /// The file's <c>// META: title=</c> line, which upstream's reporter substitutes for the name of a
    /// test registered without one.
    /// </summary>
    private static string? Title(string source)
    {
        foreach (var value in MetaValues(source, "title="))
        {
            return value;
        }

        return null;
    }

    private static IEnumerable<string> MetaValues(string source, string key)
    {
        foreach (var rawLine in source.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');

            var payload =
                line.StartsWith("// META:", StringComparison.Ordinal) ? line.Substring("// META:".Length)
                : line.StartsWith("//META:", StringComparison.Ordinal) ? line.Substring("//META:".Length)
                : null;

            if (payload is null)
            {
                if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                yield break;
            }

            payload = payload.TrimStart();
            if (payload.StartsWith(key, StringComparison.Ordinal))
            {
                yield return payload.Substring(key.Length).Trim();
            }
        }
    }

    /// <summary>
    /// Runs one worker-scoped file by making it the body of a real module worker, then pumping the parent and
    /// the worker cooperatively on this thread until the shim reports every test settled.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The results are read straight off the <b>worker</b> engine rather than posted back to the parent. That
    /// is not a shortcut past the message path: the driver holds <c>connection.Worker</c>, pumps it on its own
    /// thread and reads it between turns, so the values are as settled as the parent's would be — and routing
    /// them through <c>postMessage</c> would make every file's outcome depend on the serializer, so a defect in
    /// it would present as every worker suite reporting nothing rather than as a failing assertion.
    /// </para>
    /// <para>
    /// A worker whose module never evaluated ends as <c>StartupFailed</c> carrying the CLR reason, and that is
    /// reported as a harness error for the whole file — which is what it is: no test was registered, so there
    /// is nothing a per-test exclusion could name.
    /// </para>
    /// </remarks>
    private static WptRunOutcome RunInWorker(string testFilePath, string directory)
    {
        // The same three-step composition a top-level suite gets from three Execute calls: the shim, then the
        // file's META helpers, then the file. It is one module because a module worker has one entry script.
        var body = new StringBuilder(WptCorpus.Prelude).Append('\n');
        foreach (var script in MetaScripts(testFilePath, directory))
        {
            body.Append(WptCorpus.Read(script)).Append('\n');
        }

        body.Append(WptCorpus.Read(testFilePath));

        // One sink for both engines of the run: the worker's own callback errors are reported on the worker
        // engine and the relay to the parent is a WorkerError this ignores, so a single recorder sees each
        // failure exactly once whichever side it happened on.
        var sink = new WptDiagnosticsSink();
        var provider = new WptWorkerProvider(body.ToString(), directory, sink);
        var parent = BuildEngine(directory, sink, provider);

        Engine? worker = null;
        try
        {
            parent.SetValue("__wptWorkerSpecifier", testFilePath);
            parent.Execute("globalThis.__wptWorker = new Worker(__wptWorkerSpecifier, { type: 'module' });");

            var stalled = PumpWorker(parent, provider, out worker);

            // The shim — and therefore the flag that says whether the file declared itself ready for an
            // uncaught exception — lives on the worker engine, which is also where the results are read.
            return new WptRunOutcome(
                worker is null ? [] : ReadResults(worker),
                stalled ?? (worker is null ? null : UndeclaredCallbackErrors(worker, sink)));
        }
        catch (Exception ex)
        {
            List<WptTestResult> partial;
            try
            {
                partial = worker is null ? [] : ReadResults(worker);
            }
            catch
            {
                partial = [];
            }

            return new WptRunOutcome(partial, Describe(ex));
        }
    }

    /// <summary>
    /// Drives the parent and every live worker in turn until the worker's shim reports itself complete.
    /// </summary>
    /// <remarks>
    /// One thread, no waiting on another: <c>ProcessTasks</c> drains an engine's queue, and a message crossing
    /// between the two only <i>enqueues</i> on the receiver, so a round of the loop that changed anything is
    /// followed by another round that sees it. The idle rule is the top-level loop's, widened over both
    /// engines: when no engine has queued work and none has scheduled any, no amount of pumping can change the
    /// answer.
    /// </remarks>
    private static string? PumpWorker(Engine parent, WptWorkerProvider provider, out Engine? worker)
    {
        var started = Stopwatch.GetTimestamp();
        worker = provider.Started.Count > 0 ? provider.Started[0].Worker : null;

        while (true)
        {
            parent.Tasks.ProcessTasks();

            // A copy, because a worker that ends while being pumped removes itself from the live list.
            foreach (var connection in provider.Live.ToArray())
            {
                connection.Worker.Tasks.ProcessTasks();
            }

            worker ??= provider.Started.Count > 0 ? provider.Started[0].Worker : null;

            if (provider.Started.Count > 0 && provider.Started[0] is { IsFaulted: true } faulted)
            {
                return $"the worker did not start ({faulted.EndReason}): {Describe(faulted.Error!)}";
            }

            // Null until the worker's module has evaluated, which is what the first rounds are waiting for.
            var outstanding = worker is null ? null : Outstanding(worker);
            if (outstanding is not null && IsComplete(outstanding))
            {
                return null;
            }

            if (NextDue(parent, provider) is not { } untilDue)
            {
                return outstanding is null
                    ? "nothing is left to pump and the worker never installed the harness shim"
                    : Stalled(outstanding, "nothing is left to pump");
            }

            if (Stopwatch.GetElapsedTime(started) >= _harnessDeadline)
            {
                return outstanding is null
                    ? $"the worker did not install the harness shim within {_harnessDeadline}"
                    : Stalled(outstanding, $"the harness did not complete within {_harnessDeadline}");
            }

            if (untilDue > TimeSpan.Zero)
            {
                Thread.Sleep(untilDue < TimeSpan.FromMilliseconds(10) ? untilDue : TimeSpan.FromMilliseconds(10));
            }
        }
    }

    /// <summary>
    /// The soonest any of the engines has work, or <see langword="null"/> when none of them has any.
    /// </summary>
    /// <remarks>
    /// <c>Tasks.TimeUntilNextScheduledWork</c> rather than the internal
    /// <c>TimeUntilNextPumpScheduledWork()</c>, and the difference is what makes a two-engine loop terminate
    /// for the right reason: the internal one answers about <i>clocks</i> alone — timers and
    /// <c>Atomics.waitAsync</c> deadlines — and deliberately says nothing about a queue, because the engine's
    /// own wait loops clamp on it from inside a job where the queue is unrunnable. Here the queue is exactly
    /// the thing that matters: a message crossing from a worker to its parent enqueues on the parent with no
    /// due time at all, so a round that pumped the worker last would report "nothing is left to pump" while
    /// the answer sat in the parent's queue. The public property reports <c>TimeSpan.Zero</c> for anything
    /// already queued, which is the loop's cue to go round again. For a suite with no workers the two agree:
    /// <c>ProcessTasks</c> has just drained the one engine there is.
    /// </remarks>
    private static TimeSpan? NextDue(Engine parent, WptWorkerProvider? provider)
    {
        var soonest = parent.Tasks.TimeUntilNextScheduledWork;

        if (provider is null)
        {
            return soonest;
        }

        foreach (var connection in provider.Live.ToArray())
        {
            if (connection.Worker.Tasks.TimeUntilNextScheduledWork is not { } due)
            {
                continue;
            }

            soonest = soonest is { } best && best <= due ? best : due;
        }

        return soonest;
    }

    /// <summary>
    /// Runs a script written here rather than vendored, under the same shim and the same drive loop. This is
    /// what the shim's own tests use: a harness that reported everything as passing would make every suite
    /// green and say nothing, so the assertions and the completion rules need testing in their own right.
    /// </summary>
    /// <param name="source">The script, as if it were the body of a <c>.any.js</c> file.</param>
    /// <param name="directory">
    /// The directory the script's <c>fetch()</c> calls resolve against, so a test can reach a real vendored
    /// corpus file.
    /// </param>
    internal static WptRunOutcome RunInline(string source, string directory = "")
        => Execute(directory, [], source, "inline.any.js");

    private static WptRunOutcome Execute(string directory, List<string> metaScripts, string source, string sourceName)
    {
        var sink = new WptDiagnosticsSink();

        // A workers/ file that is not run *in* a worker is a file about creating one — which in the vendored
        // corpus is workers/modules/dedicated-worker-import.any.js and nothing else. It gets a provider whose
        // workers run vendored corpus modules; every other suite gets the engine it has always run on, with no
        // Worker global at all. The two halves of that rule are the two arguments to RunsInAWorker.
        var workers = directory.StartsWith("workers/", StringComparison.Ordinal) || directory == "workers"
            ? new WptWorkerProvider(moduleSource: null, directory, sink)
            : null;

        Engine? engine = null;
        WptTimerClock? timerClock = null;
        try
        {
            timerClock = WptTimerClock.ForFile(sourceName, source, WptCorpus.Prelude, metaScripts.Count != 0);
            engine = BuildEngine(directory, sink, workers, IsServerBacked(sourceName), sourceName,
                IsLocalSchemeBacked(sourceName), timerClock);

            // Before the shim, which reads it: `setup({single_test: true})` names its one test after the file.
            engine.SetValue("__wptTestFile", sourceName);

            // And the URL the file is served at, which the shim installs as `location.href`. A file outside
            // the server lane keeps the shim's `about:blank`, exactly as before.
            if (IsServerBacked(sourceName))
            {
                engine.SetValue("__wptLocationHref", WptServer.Instance.UrlFor(sourceName));
            }

            // And the document title, which upstream's reporter substitutes for the name of a test
            // registered without one; the shim does the same. A file with no `// META: title=` line
            // keeps the file path, which is what the shim falls back to anyway.
            if (Title(source) is { } title)
            {
                engine.SetValue("__wptTestTitle", title);
            }

            engine.Execute(WptCorpus.Prelude, source: "wpt-prelude/testharness-shim.js");

            foreach (var script in metaScripts)
            {
                engine.Execute(WptCorpus.Read(script), source: script);
            }

            engine.Execute(source, source: sourceName);

            // Pump to completion first and read afterwards: the shim records a test's outcome when it
            // finishes, so reading before the drive loop has run would report every async test as NOTRUN.
            var stalled = Outstanding(engine) is { } outstanding
                ? Pump(engine, outstanding, workers, IsServerBacked(sourceName), timerClock)
                : "the harness shim did not install __wpt";
            // A resumption after the real deadline is unsuccessful even if that last pump reported done().
            var error = stalled ?? UndeclaredCallbackErrors(engine, sink) ?? timerClock?.DeadlineError(_harnessDeadline);
            return new WptRunOutcome(ReadResults(engine), error, timerClock?.Evidence);
        }
        catch (Exception ex)
        {
            // Whatever ran before the throw is still worth reporting, but a second failure while reading it
            // must not replace the first: the harness error is the interesting one.
            List<WptTestResult> partial;
            try
            {
                partial = engine is null ? [] : ReadResults(engine);
            }
            catch
            {
                partial = [];
            }

            return new WptRunOutcome(partial, Describe(ex), timerClock?.Evidence);
        }
    }

    /// <summary>
    /// The <c>// META: script=</c> lines, in the order they are declared, resolved against the tree.
    /// </summary>
    /// <remarks>
    /// <c>global=</c> is the one other key that is acted on — see <see cref="RunsInAWorker"/>, which is what
    /// keeps a file about the worker global out of the driver's top-level engine. The rest are read and
    /// deliberately ignored: <c>title=</c> and <c>timeout=</c> are for the browser reporter, and
    /// <c>variant=</c> is sharding.
    /// </remarks>
    private static List<string> MetaScripts(string testFilePath, string directory)
    {
        var scripts = new List<string>();

        foreach (var reference in MetaValues(WptCorpus.Read(testFilePath), "script="))
        {
            scripts.Add(WptCorpus.ResolveReference(directory, reference));
        }

        return scripts;
    }

    /// <summary>
    /// Whether the run recorded an exception escaping an engine-invoked callback that the file never said it
    /// was expecting, described as a harness error for the whole file. <see langword="null"/> when there is
    /// nothing to report.
    /// </summary>
    /// <remarks>
    /// This is upstream's rule rather than an invention: <c>testharness.js</c> installs a global
    /// <c>onerror</c> and turns an uncaught exception into an error for the whole run unless the file declared
    /// <c>setup({allow_uncaught_exception: true})</c>. It is also exactly what the driver did before its
    /// engines had a sink, when such an exception erupted from the pump — see <see cref="WptDiagnosticsSink"/>
    /// for why that had to be kept.
    /// </remarks>
    private static string? UndeclaredCallbackErrors(Engine engine, WptDiagnosticsSink sink)
    {
        if (sink.UncaughtCallbackErrors.Count == 0 || AllowsUncaughtException(engine))
        {
            return null;
        }

        return "an exception escaped a callback the engine invoked and the file did not declare "
            + "setup({allow_uncaught_exception: true}): "
            + string.Join("; ", sink.UncaughtCallbackErrors);
    }

    /// <summary>The shim's record of <c>setup({allow_uncaught_exception: true})</c>.</summary>
    private static bool AllowsUncaughtException(Engine engine)
        => engine.GetValue("__wpt") is ObjectInstance wpt
            && TypeConverter.ToBoolean(wpt.Get("allowUncaughtException"));

    private static Engine BuildEngine(
        string directory,
        WptDiagnosticsSink sink,
        WptWorkerProvider? workers = null,
        bool serverBacked = false,
        string? sourceName = null,
        bool localSchemeBacked = false,
        WptTimerClock? timerClock = null)
    {
        Debug.Assert(!serverBacked || sourceName is not null, "the server lane needs the file's own URL");

        var engine = new Engine(options =>
        {
            // Everything except outbound network access, which is what a suite under test is allowed to see —
            // unless the file is in the server lane, where the point is the shipped `fetch` and the reach is
            // bounded by the filter below rather than by the feature being absent.
            //
            // The server lane also gets the shipped `XMLHttpRequest`, which is the whole of what the xhr
            // corpus is about and is also what retired the two fetch/api/headers rows that used to read the
            // shim's corpus reader instead. Every other engine still gets that reader, because a file with no
            // server has nothing for a real one to talk to — see the shim's own header.
            options.UseWebApis(serverBacked || localSchemeBacked
                ? WebApiFeatures.Default | WebApiFeatures.Fetch | WebApiFeatures.XmlHttpRequest
                : WebApiFeatures.Default);

            if (localSchemeBacked)
            {
                // The local-scheme lane: the shipped fetch and XMLHttpRequest, and a filter that refuses every
                // URL there is. Scheme fetch answers a `blob:` or `data:` URL before a filter is consulted, so
                // these files get exactly the reach they need and nothing else — see _localSchemeFiles.
                options.WebApi.Fetch.UrlFilter = static _ => false;
            }

            if (serverBacked)
            {
                // Re-run on every redirect hop, which is what a redirect suite needs it to be: a chain that
                // walked off this port would be refused rather than followed. Nothing here can reach the
                // network, which is the property the driver has always had and keeps.
                options.WebApi.Fetch.UrlFilter = WptServer.Instance.Owns;

                // Well inside the drive loop's own grace period, so a request the server never answers is
                // reported as a failing test rather than as a stalled file. See _fetchTimeout.
                options.WebApi.Fetch.Timeout = _fetchTimeout;

                // The engine's default is ten requests in flight, which is a host's bound on a script it does
                // not trust; a browser has no such cap, and xhr/responsetype.any.js opens twenty-eight at
                // once. Refusing the eleventh is correct behaviour and the wrong thing to measure a suite
                // against, so the driver lifts it — the reach is still bounded to this one port by the
                // filter above.
                options.WebApi.Fetch.MaxConcurrentRequests = int.MaxValue;

                // Everything a browsing environment supplies that the engine cannot invent for itself, all
                // taken from the URL the driver's own server really serves this file at. It is the harness
                // playing that part exactly as it does by supplying `location` and `GLOBAL` at all.
                //
                // The base URL is what lets `fetch("../resources/status.py")` and `new Request("")` mean
                // here what they mean upstream: the shim used to resolve the first of those and pointedly
                // not the second, which is why the whole of `fetch/api/request/` was unvendorable. The
                // referrer is what `fetch/api/basic/request-referrer.any.js` measures the engine's own
                // "determine request's referrer" against. And the jar is per engine, so a file's cookies are
                // its own and no suite sees the one before it.
                var documentUrl = new Uri(WptServer.Instance.UrlFor(sourceName!));
                options.WebApi.Fetch.BaseUrl = documentUrl;
                options.WebApi.Fetch.Referrer = documentUrl;
                options.WebApi.Fetch.Origin = WptServer.Instance.Origin;
                options.WebApi.Fetch.CookieJar = new CookieContainerCookieJar();

                if (string.Equals(sourceName, RequestBadPort, StringComparison.Ordinal))
                {
                    options.WebApi.Fetch.UrlFilter = static uri => uri.IsLoopback;
                    options.WebApi.Fetch.HttpClient = _answersInProcess;
                }
            }

            // What makes an exception escaping a timer callback, an event listener or a queueMicrotask
            // callback report-and-continue rather than erupt from the pump, which is the environment the
            // corpus was written for. See WptDiagnosticsSink for the whole rationale, including why the
            // reports are recorded rather than discarded.
            options.WebApi.Diagnostics.Sink = sink;
            if (timerClock is not null)
            {
                options.WebApi.Timers.TimeProvider = timerClock;
            }

            // Only for a file in the workers/ corpus — the worker lane's parent, and the one top-level file
            // that creates workers of its own. An engine that no vendored file asks to create a worker from is
            // byte-for-byte the engine every other suite has always run on: `Worker` is absent without both
            // the flag and a provider, which UseWorkers sets together.
            if (workers is not null)
            {
                options.UseWorkers(workers);
            }

            // A guard on a hung script rather than a budget anything is measured against; see the field.
            options.LimitExecutionTime(_harnessDeadline);
        });

        // Headers, Request and Response, which no feature flag names on their own — see the class remarks.
        WebApiRegistration.InstallFetchModel(engine);
        InstallResourceReader(engine, directory);

        // Before anything can report, so the sink never has to reason about when the shim arrived — see
        // WptDiagnosticsSink.Watch.
        sink.Watch(engine);

        return engine;
    }

    /// <summary>
    /// Installs the shim's <c>fetch</c> back-end: a reader over the vendored tree, so that a suite's
    /// <c>fetch("resources/urltestdata.json")</c> finds its corpus, and the askable form of the same question
    /// that its <c>XMLHttpRequest</c> needs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A path the corpus does not hold is a vendoring bug rather than a test failure, so it erupts as a CLR
    /// exception and is reported as a harness error for the whole file instead of becoming a rejected promise a
    /// test could mask. The worker lane installs the same reader on the worker engine, so a file's environment
    /// does not depend on which lane ran it.
    /// </para>
    /// <para>
    /// <c>__wptResourceExists</c> is that rule's one exception, and it is why the shim's <c>XMLHttpRequest</c>
    /// can exist at all. <c>fetch</c> deliberately has no failure path; XHR needs one, because the suites that
    /// reach for it ask for wptserve endpoints and "there is no server here" has to arrive as a failing test
    /// rather than as a dead file. So this answers <see langword="false"/> for a path that is not vendored
    /// <i>and</i> for one that would leave the tree, which <c>ResolveReference</c> refuses outright.
    /// </para>
    /// </remarks>
    internal static void InstallResourceReader(Engine engine, string directory)
    {
        engine.SetValue("__wptReadResource", new ClrFunction(engine, "__wptReadResource", (_, args) =>
        {
            var reference = TypeConverter.ToString(args.At(0));
            return WptCorpus.Read(WptCorpus.ResolveReference(directory, reference));
        }));

        engine.SetValue("__wptResourceExists", new ClrFunction(engine, "__wptResourceExists", (_, args) =>
        {
            var reference = TypeConverter.ToString(args.At(0));
            try
            {
                return WptCorpus.Contains(WptCorpus.ResolveReference(directory, reference));
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }));
    }

    /// <summary>
    /// Drives the engine until the shim reports every async test and promise test settled. Returns
    /// <see langword="null"/> on completion, or a description of what was still outstanding.
    /// </summary>
    /// <remarks>
    /// The outstanding set is read through the object model, never by evaluating a script:
    /// <c>engine.Evaluate</c> drains the event loop on its way out, so an answer it computed can be out of
    /// date by the time this loop acts on it. That is not theoretical — the window is exactly where a due
    /// timer settles, and it made the loop declare a run stalled whose last test had just finished, on a
    /// machine loaded enough for the timer to come due inside the check.
    /// </remarks>
    private static string? Pump(
        Engine engine,
        ObjectInstance outstanding,
        WptWorkerProvider? workers = null,
        bool offThreadWorkPossible = false,
        WptTimerClock? timerClock = null)
    {
        var started = Stopwatch.GetTimestamp();
        var lastProgress = started;
        var settled = TypeConverter.ToNumber(outstanding.Get("length"));

        while (!IsComplete(outstanding))
        {
            if (timerClock?.DeadlineError(_harnessDeadline) is { } deadlineError)
            {
                return Stalled(outstanding, deadlineError);
            }

            timerClock?.RecordPump();
            engine.Tasks.ProcessTasks();

            // The same cooperative rule the worker lane's loop uses, and for the same reason: a message
            // crossing between two engines only *enqueues* on the receiver, so a round that changed anything
            // is followed by another round that sees it. A copy, because a worker that ends while being
            // pumped removes itself from the live list.
            if (workers is not null)
            {
                foreach (var connection in workers.Live.ToArray())
                {
                    connection.Worker.Tasks.ProcessTasks();
                }
            }

            if (IsComplete(outstanding))
            {
                return null;
            }

            // A test settling is progress, and it is what resets the server lane's idle timer below.
            var remaining = TypeConverter.ToNumber(outstanding.Get("length"));
            if (remaining != settled)
            {
                settled = remaining;
                lastProgress = Stopwatch.GetTimestamp();
            }

            // Nothing is queued and the engine has scheduled nothing for itself, so no amount of pumping can
            // change the answer: a test is waiting on something that will never arrive. Reporting that at
            // once beats waiting out the deadline to say the same thing.
            //
            // Unless a request is in flight, which has no due time to report — see _offThreadGrace. Then the
            // loop keeps polling until the file stops making progress for that long.
            if (NextDue(engine, workers) is not { } untilDue)
            {
                if (!offThreadWorkPossible || Stopwatch.GetElapsedTime(lastProgress) >= _offThreadGrace)
                {
                    return Stalled(outstanding, offThreadWorkPossible
                        ? $"nothing is left to pump and no test settled for {_offThreadGrace}"
                        : "nothing is left to pump");
                }

                untilDue = TimeSpan.FromMilliseconds(1);
            }

            if (Stopwatch.GetElapsedTime(started) >= _harnessDeadline)
            {
                return Stalled(outstanding, $"the harness did not complete within {_harnessDeadline}");
            }

            if (untilDue > TimeSpan.Zero)
            {
                if (timerClock is not null)
                {
                    // ProcessTasks drained the real queue, including transitive microtasks, before time
                    // moves. This admitted file has no other clock or off-thread source of work.
                    timerClock.Advance(untilDue);
                }
                else
                {
                    // Sleep no longer than the engine's own next due time, and cap it so the deadline above
                    // stays responsive however far out that is.
                    Thread.Sleep(untilDue < TimeSpan.FromMilliseconds(10) ? untilDue : TimeSpan.FromMilliseconds(10));
                }
            }
        }

        return null;
    }

    /// <summary>The shim's live outstanding-test array, or <see langword="null"/> if the shim is not there.</summary>
    private static ObjectInstance? Outstanding(Engine engine)
        => engine.GetValue("__wpt") is ObjectInstance wpt ? wpt.Get("outstanding") as ObjectInstance : null;

    private static bool IsComplete(ObjectInstance outstanding)
        => TypeConverter.ToNumber(outstanding.Get("length")) == 0;

    private static string Stalled(ObjectInstance outstanding, string reason)
    {
        var names = new List<string>();
        var length = (long) TypeConverter.ToNumber(outstanding.Get("length"));
        for (var i = 0L; i < length; i++)
        {
            names.Add(TypeConverter.ToString(outstanding.Get(JsNumber.Create(i))));
        }

        return $"{reason}; still outstanding: {string.Join(", ", names)}";
    }

    /// <summary>
    /// Reads the recorded results back as data, through the object model rather than through
    /// <c>JSON.stringify</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// JSON is the obvious way to move a list of records across and it is the wrong one here: the URL corpus
    /// names tests after their input, several of those inputs are lone surrogates, and a well-formed
    /// <c>JSON.stringify</c> escapes those as <c>\udXXX</c> — which
    /// <see cref="System.Text.Json.JsonDocument"/> then refuses to unescape ("Cannot read incomplete UTF-16
    /// JSON text as string with missing low surrogate"). A .NET string holds an unpaired surrogate perfectly
    /// well, so reading the values straight off the objects loses nothing and needs no encoding both sides
    /// have to agree on.
    /// </para>
    /// <para>
    /// <b>Through the object model, never by evaluating a script</b>, which is the same rule
    /// <see cref="Pump"/> is written to and for the same reason: <c>Engine.Evaluate</c> ends in
    /// <c>ScriptEvaluation</c>, which drains the event loop on its way out and promotes a further due timer
    /// while doing it. This used to read <c>engine.Evaluate("typeof __wpt === 'object' ? __wpt.results :
    /// null")</c>, and that one line was the widest of the windows in which a finished
    /// <c>setup({single_test: true})</c> file's guard timer could still fire — parsing and running a script,
    /// after the run was already over. The completion boundary above makes the late timer harmless; this
    /// stops the driver opening the window in the first place.
    /// </para>
    /// </remarks>
    private static List<WptTestResult> ReadResults(Engine engine)
    {
        var results = new List<WptTestResult>();

        if (engine.GetValue("__wpt") is not ObjectInstance wpt || wpt.Get("results") is not ObjectInstance array)
        {
            return results;
        }

        var length = (long) TypeConverter.ToNumber(array.Get("length"));
        for (var i = 0L; i < length; i++)
        {
            if (array.Get(JsNumber.Create(i)) is not ObjectInstance entry)
            {
                continue;
            }

            var message = entry.Get("message");
            results.Add(new WptTestResult(
                TypeConverter.ToString(entry.Get("name")),
                TypeConverter.ToString(entry.Get("status")),
                message.IsNull() || message.IsUndefined() ? null : TypeConverter.ToString(message)));
        }

        return results;
    }

    private static string Describe(Exception ex) => ex switch
    {
        JavaScriptException js => $"{js.GetType().Name}: {js.Message}{Environment.NewLine}{js.JavaScriptStackTrace}",
        _ => $"{ex.GetType().Name}: {ex.Message}",
    };
}
#endif
