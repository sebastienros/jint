using Jint.Browser;
using Jint.Browser.Runtime;
using Jint.Constraints;
using Jint.Runtime;
using Jint.Tests.Browser.DevTools;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Runtime;

public sealed class PageTaskBudgetTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    [TestCase(false)]
    [TestCase(true)]
    public async Task NativeMailboxReadsReceiveFreshEntryBudgetsAfterIdle(bool hardened)
    {
        var clock = new BudgetClock();
        var options = new BrowserOptions().ConfigureEngine(o =>
        {
            o.Constraints.TimeProvider = clock;
            o.LimitExecutionTime(TimeSpan.FromSeconds(1));
        });
        if (hardened) options.ForUntrustedContent();
        await using var browser = new global::Jint.Browser.Browser(options);
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<p id='ready'>done</p>");
        await page.EvaluateAsync("1");

        // Expire the previous engine entry without spending any of the next mailbox turn.
        clock.Advance();
        (await page.WaitForSelectorAsync("#ready", Bound)).Should().BeTrue();
        clock.Advance();
        (await page.WaitForTextAsync("done", Bound)).Should().BeTrue();
        page.Errors.Should().BeEmpty();

        // A native request must still fail if its own work spends that same entry allowance.
        var failure = await Caught.ExceptionAsync(() => page.RunOnLoopAsync(engine =>
        {
            clock.Advance();
            engine.Constraints.Check();
            return true;
        }));
        failure.Should().BeOfType<TimeoutException>();
    }

    [Test]
    public async Task AnIdlePageDoesNotUseUpTheTimeLimit()
    {
        var clock = new BudgetClock();
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions().ConfigureEngine(o =>
        {
            o.Constraints.TimeProvider = clock;
            o.LimitExecutionTime(TimeSpan.FromSeconds(1));
        }));
        var page = await browser.NewPageAsync();
        var (engine, pending) = await page.RunOnLoopAsync(engine =>
        {
            var promise = engine.Tasks.RegisterPromise();
            engine.Invoke(
                engine.Evaluate("(function (p) { p.then(() => { for (let i = 0; i < 200; i++) { } globalThis.ran = true; }); })"),
                promise.Promise);
            return (engine, promise);
        });

        // This turn runs no script, so nothing but its own end stops the clock it started.
        await page.RunOnLoopAsync(static _ => true);
        clock.Advance();
        engine.Tasks.Post(() => pending.Resolve(1));

        (await page.WaitForIdleAsync(Bound)).Should().BeTrue();
        page.Errors.Should().BeEmpty();
        (await page.EvaluateAsync<bool>("ran")).Should().BeTrue();
    }

    [Test]
    public async Task SeparateQueuedTasksReceiveSeparateBudgets()
    {
        var clock = new BudgetClock();
        await using var browser = new global::Jint.Browser.Browser(Options(clock));
        var page = await browser.NewPageAsync();
        var completed = 0;

        await page.RunOnLoopAsync(engine =>
        {
            for (var i = 0; i < 3; i++)
            {
                engine.Tasks.Post(() =>
                {
                    clock.Advance();
                    engine.Constraints.Check();
                    completed++;
                });
            }

            return true;
        });

        (await page.WaitForIdleAsync(Bound)).Should().BeTrue();
        completed.Should().Be(3);
        page.Errors.Should().BeEmpty();
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task SeparateQueuedCommandsReceiveSeparateBudgets(bool precedingTask, bool firstCommandOverruns)
    {
        var clock = new BudgetClock();
        await using var session = await PageSession.CreateAsync(options: Options(clock));
        var page = await session.NewPageAsync();
        var sessionId = await session.AttachAsync(await session.TargetForAsync(page));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var held = page.RunOnLoopAsync(engine =>
        {
            if (precedingTask)
            {
                engine.Tasks.Post(() =>
                {
                    clock.Advance();
                    engine.Constraints.Check();
                });
            }

            entered.SetResult();
            release.Wait(Bound).Should().BeTrue();
            return true;
        });

        Task<System.Text.Json.JsonElement>[] commands;
        try
        {
            await entered.Task.WaitAsync(Bound);
            commands = Enumerable.Range(0, 3)
                .Select(i => session.SendAsync("Runtime.evaluate",
                    firstCommandOverruns && i == 0
                        ? """{"expression":"spend(); spend(); 42","returnByValue":true}"""
                        : """{"expression":"spend(); 42","returnByValue":true}""", sessionId))
                .ToArray();
        }
        finally
        {
            release.Set();
        }

        await held.WaitAsync(Bound);
        var replies = await Task.WhenAll(commands).WaitAsync(Bound);
        for (var i = 0; i < replies.Length; i++)
        {
            var reply = replies[i];
            if (firstCommandOverruns && i == 0)
            {
                // The overrun is the evaluation's thrown error, never the mailbox's own timeout (#4619). This
                // test's clock is its own, which is the clock the turn's deadline is asked about.
                reply.TryGetProperty("error", out var overrun).Should().BeFalse("a stop is the evaluation's answer: {0}", overrun);
                reply.GetProperty("result").GetProperty("exceptionDetails").GetProperty("exception")
                    .GetProperty("description").GetString().Should().StartWith("Error: Task exceeded MaxTaskDuration");
                continue;
            }

            reply.TryGetProperty("error", out var error).Should().BeFalse("command failed: {0}", error);
            reply.GetProperty("result").GetProperty("result").GetProperty("value").GetInt32().Should().Be(42);
        }

        page.Errors.Should().BeEmpty();
    }

    [TestCase("Promise.resolve().then")]
    [TestCase("queueMicrotask")]
    public async Task ATaskAndItsMicrotaskCheckpointShareOneBudget(string enqueue)
    {
        var clock = new BudgetClock();
        await using var browser = new global::Jint.Browser.Browser(Options(clock));
        var page = await browser.NewPageAsync();
        await page.RunOnLoopAsync(engine =>
        {
            engine.Tasks.Post(() => engine.Execute(
                $$"""spend(); {{enqueue}}(() => { spend(); globalThis.escaped = true; });"""));
            // Already queued before the first task creates its reaction. It must not split the checkpoint.
            engine.Tasks.Post(() => engine.SetValue("later", true));
            return true;
        });

        (await page.WaitForIdleAsync(Bound)).Should().BeTrue();
        page.Errors.Should().ContainSingle().Which.Kind.Should().Be(PageErrorKind.BudgetExceeded);
        (await page.EvaluateAsync<bool>("typeof escaped === 'undefined' && later")).Should().BeTrue();
    }

    [TestCase("Promise.resolve().then")]
    [TestCase("queueMicrotask")]
    public async Task RecursiveMicrotasksCannotRenewTheirBudget(string enqueue)
    {
        var clock = new BudgetClock();
        await using var browser = new global::Jint.Browser.Browser(Options(clock));
        var page = await browser.NewPageAsync();
        await page.RunOnLoopAsync(engine =>
        {
            engine.Tasks.Post(() => engine.Execute(
                $$"""
                  globalThis.calls = 0;
                  function spin() { spend(); calls++; {{enqueue}}(spin); }
                  {{enqueue}}(spin);
                  """));
            return true;
        });

        (await page.WaitForIdleAsync(Bound)).Should().BeTrue();
        page.Errors.Should().ContainSingle().Which.Kind.Should().Be(PageErrorKind.BudgetExceeded);
        (await page.EvaluateAsync<int>("calls")).Should().Be(1);
    }

    [Test]
    public async Task AMailboxRequestKeepsItsBudgetThroughItsMicrotasks()
    {
        var clock = new BudgetClock();
        await using var browser = new global::Jint.Browser.Browser(Options(clock));
        var page = await browser.NewPageAsync();

        var act = () => page.EvaluateAsync("spend(); Promise.resolve().then(() => spend());");
        await act.Should().ThrowAsync<TimeoutException>();
        page.Errors.Should().BeEmpty();
        (await page.EvaluateAsync<int>("42")).Should().Be(42);
    }

    [Test]
    public async Task SeparateTasksReceiveSeparateAllocationBudgets()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { MemoryLimit = 4_000_000 });
        var page = await browser.NewPageAsync();
        var completed = 0;
        await page.RunOnLoopAsync(engine =>
        {
            for (var i = 0; i < 3; i++)
            {
                engine.Tasks.Post(() =>
                {
                    GC.KeepAlive(new byte[3_000_000]);
                    engine.Constraints.Check();
                    completed++;
                });
            }

            return true;
        });

        (await page.WaitForIdleAsync(Bound)).Should().BeTrue();
        completed.Should().Be(3);
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ATaskAndItsMicrotasksShareTheirAllocationBudget()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { MemoryLimit = 4_000_000 });
        var page = await browser.NewPageAsync();
        await page.RunOnLoopAsync(engine =>
        {
            engine.SetValue("allocate", () =>
            {
                GC.KeepAlive(new byte[3_000_000]);
                engine.Constraints.Check();
            });
            engine.Tasks.Post(() => engine.Execute(
                "allocate(); Promise.resolve().then(() => { allocate(); globalThis.escaped = true; });"));
            return true;
        });

        (await page.WaitForIdleAsync(Bound)).Should().BeTrue();
        page.Errors.Should().ContainSingle().Which.Kind.Should().Be(PageErrorKind.BudgetExceeded);
        (await page.EvaluateAsync<bool>("typeof escaped === 'undefined'")).Should().BeTrue();
    }

    /// <summary>
    /// The limit ends everything the page had pending, also the reaction an earlier call waits on. That call fails
    /// with the limit instead of waiting until it is cancelled.
    /// </summary>
    [TestCase("new Promise(resolve => { window.settle = resolve; })")]
    [TestCase("new Promise(resolve => { window.settle = () => {}; setTimeout(() => resolve('done'), 600000); })")]
    public async Task AnAwaitedEvaluationFailsWhenAnotherTaskExceedsTheMemoryLimit(string script)
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions { MemoryLimit = 4_000_000 });
        var page = await browser.NewPageAsync();
        await page.EvaluateAsync("0");
        var wait = page.EvaluateAndAwaitAsync<string>(script);

        var overrun = await Caught.ExceptionAsync(() => page.EvaluateAsync(
            "var kept = []; for (var i = 0; i < 100000; i++) { kept.push(new Array(4096).fill(i)); }"));
        overrun.Should().BeOfType<MemoryLimitExceededException>();
        await page.EvaluateAsync("settle('done')");

        var failure = await Caught.ExceptionAsync(() => wait.WaitAsync(TestBudgets.WedgeCeiling));
        failure.Should().BeOfType<MemoryLimitExceededException>()
            .Which.Message.Should().EndWith("This ended all pending work of the engine, so this call stopped waiting.");
        (await page.EvaluateAndAwaitAsync<int>("Promise.resolve(42)")).Should().Be(42);
    }

    [Test]
    public async Task AnAwaitedEvaluationFailsWhenTheHostRestoresASnapshot()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.EvaluateAsync("window.kept = {}");
        var snapshot = await page.RunOnLoopAsync(engine => engine.Advanced.CaptureGlobalSnapshot());
        var wait = page.EvaluateAndAwaitAsync<string>("new Promise(resolve => { kept.settle = resolve; })");

        await page.RunOnLoopAsync(engine =>
        {
            engine.Advanced.RestoreGlobalSnapshot(snapshot);
            return true;
        });
        await page.EvaluateAsync("kept.settle('done')");

        var failure = await Caught.ExceptionAsync(() => wait.WaitAsync(TestBudgets.WedgeCeiling));
        failure.Should().BeOfType<InvalidOperationException>()
            .Which.Message.Should().StartWith("Engine.Advanced.RestoreGlobalSnapshot ended the evaluation cycle");
        (await page.EvaluateAndAwaitAsync<int>("Promise.resolve(42)")).Should().Be(42);
    }

    /// <summary>
    /// A page can stay on one document for as long as its host runs, so a call that was cancelled must not stay
    /// registered with it. The one call that still waits shows that the count sees a registration.
    /// </summary>
    [Test]
    public async Task ACancelledEvaluationIsNoLongerRegisteredWithThePage()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        for (var i = 0; i < 5; i++)
        {
            using var cancellation = new CancellationTokenSource();
            var cancelled = page.EvaluateAndAwaitAsync<string>("new Promise(() => {})", cancellation.Token);
            await page.EvaluateAsync("0");
            await cancellation.CancelAsync();
            (await Caught.ExceptionAsync(() => cancelled.WaitAsync(TestBudgets.WedgeCeiling)))
                .Should().BeAssignableTo<OperationCanceledException>();
        }

        var waiting = page.EvaluateAndAwaitAsync<string>("new Promise(() => {})");

        (await page.EndCycleAndCountWaitsAsync()).Should().Be(1);
        (await Caught.ExceptionAsync(() => waiting.WaitAsync(TestBudgets.WedgeCeiling)))
            .Should().BeOfType<InvalidOperationException>();
    }

    [Test]
    public async Task ATasksMicrotasksRunBeforeTheNextQueuedTask()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.RunOnLoopAsync(engine =>
        {
            engine.Tasks.Post(() => engine.Execute(
                "globalThis.order = ['task']; Promise.resolve().then(() => order.push('microtask'));"));
            engine.Tasks.Post(() => engine.Execute("order.push('next task')"));
            return true;
        });

        (await page.WaitForIdleAsync(Bound)).Should().BeTrue();
        (await page.EvaluateAsync<string>("order.join(',')")).Should().Be("task,microtask,next task");
        page.Errors.Should().BeEmpty();
    }

    [TestCase("setTimeout")]
    [TestCase("requestIdleCallback")]
    public async Task ScheduledCallbacksReceiveSeparateBudgets(string schedule)
    {
        var clock = new BudgetClock();
        await using var browser = new global::Jint.Browser.Browser(Options(clock));
        var page = await browser.NewPageAsync();
        await page.RunOnLoopAsync(engine =>
        {
            engine.Tasks.Post(() => engine.Execute(
                $$"""
                  globalThis.completed = 0;
                  for (let i = 0; i < 3; i++) {
                    {{schedule}}(() => { spend(); completed++; });
                  }
                  """));
            return true;
        });

        (await page.WaitForIdleAsync(Bound)).Should().BeTrue();
        (await page.EvaluateAsync<int>("completed")).Should().Be(3);
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AnIdleCallbackAndItsMicrotasksAreBounded()
    {
        var clock = new BudgetClock();
        await using var browser = new global::Jint.Browser.Browser(Options(clock));
        var page = await browser.NewPageAsync();
        await page.RunOnLoopAsync(engine =>
        {
            engine.Tasks.Post(() => engine.Execute(
                "requestIdleCallback(() => { spend(); queueMicrotask(() => { spend(); globalThis.escaped = true; }); });"));
            return true;
        });

        (await page.WaitForIdleAsync(Bound)).Should().BeTrue();
        page.Errors.Should().ContainSingle().Which.Kind.Should().Be(PageErrorKind.BudgetExceeded);
        (await page.EvaluateAsync<bool>("typeof escaped === 'undefined'")).Should().BeTrue();
    }

    /// <summary>
    /// A task is no entry into the engine, but it gets what an entry gets of <c>LimitStatements</c> and
    /// <c>LimitExecutionTime</c>: a page's timers must not fail for what the timers before them did.
    /// </summary>
    [TestCase("statements")]
    [TestCase("time")]
    [TestCase("profile")]
    public async Task EveryTaskHasTheEntryLimitsToItself(string limit)
    {
        await using var browser = new global::Jint.Browser.Browser(EntryLimits(limit));
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            $$"""
              <script>
                globalThis.completed = 0;
                for (let i = 0; i < 4; i++) setTimeout(() => { {{Work(limit)}}; completed++; });
              </script>
              """);

        (await page.WaitForIdleAsync(Bound)).Should().BeTrue();
        page.Errors.Should().BeEmpty();
        (await page.EvaluateAsync<int>("completed")).Should().Be(4);
    }

    [TestCase("statements")]
    [TestCase("time")]
    [TestCase("profile")]
    public async Task ATaskAndItsMicrotasksShareTheEntryLimits(string limit)
    {
        await using var browser = new global::Jint.Browser.Browser(EntryLimits(limit));
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            $$"""
              <script>
                setTimeout(() => {
                  {{Work(limit)}};
                  queueMicrotask(() => { {{Work(limit)}}; globalThis.escaped = true; });
                });
              </script>
              """);

        (await page.WaitForIdleAsync(Bound)).Should().BeTrue();
        page.Errors.Should().ContainSingle();
        (await page.EvaluateAsync<bool>("typeof escaped === 'undefined'")).Should().BeTrue();
    }

    /// <summary>
    /// The wait is queued before the request that schedules the tasks has ended, so it is the wait that runs them.
    /// A task it runs is stopped, recorded and followed by the next one, as in the page's own loop.
    /// </summary>
    [TestCase("statements")]
    [TestCase("time")]
    [TestCase("profile")]
    public async Task ATaskStoppedAtItsEntryLimitsDoesNotEndTheWaitThatRunsIt(string limit)
    {
        using var waitIsQueued = new ManualResetEventSlim();
        await using var browser = new global::Jint.Browser.Browser(EntryLimits(limit));
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<p>ready</p>");

        var scheduling = page.RunOnLoopAsync(engine =>
        {
            // Posted, because Execute would run the timers itself before it returned.
            engine.Tasks.Post(() => engine.Execute(
                $$"""
                  setTimeout(() => { {{Work(limit)}}; {{Work(limit)}}; globalThis.escaped = true; });
                  setTimeout(() => { globalThis.next = true; });
                  """));
            return waitIsQueued.Wait(Bound);
        });
        var idle = page.WaitForIdleAsync(Bound);
        waitIsQueued.Set();

        (await scheduling).Should().BeTrue();
        (await idle).Should().BeTrue();
        page.Errors.Should().ContainSingle();
        (await page.EvaluateAsync<bool>("next && typeof escaped === 'undefined'")).Should().BeTrue();
    }

    /// <summary>
    /// <c>document.write</c> runs the script it writes as a turn inside the one that calls it. A script that
    /// got its limits back that way would have none.
    /// </summary>
    [TestCase("statements")]
    [TestCase("time")]
    [TestCase("profile")]
    public async Task AScriptCannotRenewItsEntryLimitsWithATurnOfItsOwnMaking(string limit)
    {
        await using var browser = new global::Jint.Browser.Browser(EntryLimits(limit));
        var page = await browser.NewPageAsync();

        await page.SetContentAsync(
            $$"""
              <script>
                {{Work(limit)}};
                document.write('<script>globalThis.written = true;</scr' + 'ipt>');
                {{Work(limit)}};
                globalThis.escaped = true;
              </script>
              """);

        (await page.WaitForIdleAsync(Bound)).Should().BeTrue();
        page.Errors.Should().ContainSingle();
        (await page.EvaluateAsync<bool>("written && typeof escaped === 'undefined'")).Should().BeTrue();
    }

    /// <summary>
    /// While the parser waits for a script it runs the page's tasks inside the turn that is loading the
    /// document, and each of them is a task all the same. Together they take longer than that turn may.
    /// </summary>
    [TestCase("statements")]
    [TestCase("time")]
    [TestCase("profile")]
    [TestCase("turn")]
    public async Task TasksThatRunWhileTheParserWaitsHaveTheEntryLimitsToThemselves(string limit)
    {
        using var ran = new ManualResetEventSlim();
        await using var fixture = await LoopbackPage.CreateAsync(
            server => server
                .Map("/slow.js", _ =>
                {
                    ran.Wait(TimeSpan.FromSeconds(10));
                    return LoopbackResponse.Bytes("globalThis.completedBeforeTheScript = completed;", "text/javascript");
                })
                .MapHtml(
                    "/index.html",
                    $$"""
                      <script>
                        globalThis.completed = 0;
                        for (let i = 0; i < 4; i++) setTimeout(() => { {{Work(limit)}}; completed++; });
                        setTimeout(allRan);
                      </script>
                      <script src="/slow.js"></script>
                      """),
            configureContext: static context => context.BlockPrivateNetwork = false,
            configureBrowser: options => EntryLimits(limit, options)
                .ConfigureEngine(o => o.Configure(engine => engine.SetValue("allRan", new Action(ran.Set)))));

        await fixture.Page.NavigateAsync(fixture.Url("/index.html"));

        fixture.Page.Errors.Should().BeEmpty();
        (await fixture.Page.EvaluateAsync<int>("completedBeforeTheScript")).Should().Be(4);
        (await fixture.Page.EvaluateAsync<string>("document.readyState")).Should().Be("complete");
    }

    /// <summary>A worker inherits the page's constraints, and its pump the page's turns.</summary>
    [TestCase("statements")]
    [TestCase("profile")]
    public async Task EveryTaskOfAWorkerHasTheEntryLimitsToItself(string limit)
    {
        await using var fixture = await LoopbackPage.CreateAsync(
            server => server
                .Map("/worker.js", _ => LoopbackResponse.Bytes(
                    $$"""
                      for (let i = 0; i < 4; i++) setTimeout(() => { {{Work(limit)}}; postMessage(i); });
                      """,
                    "text/javascript"))
                .MapHtml(
                    "/index.html",
                    """
                    <script>
                      globalThis.completed = 0;
                      new Worker('/worker.js', { type: 'module' }).onmessage = () => completed++;
                    </script>
                    """),
            configureContext: static context => context.BlockPrivateNetwork = false,
            configureBrowser: options => EntryLimits(limit, options));

        await fixture.Page.NavigateAsync(fixture.Url("/index.html"));

        var deadline = DateTime.UtcNow + Bound;
        while (await fixture.Page.EvaluateAsync<int>("completed") < 4
               && fixture.Page.Errors.Count == 0
               && DateTime.UtcNow < deadline)
        {
            await fixture.Page.WaitForIdleAsync(TimeSpan.FromMilliseconds(25));
        }

        fixture.Page.Errors.Should().BeEmpty();
        (await fixture.Page.EvaluateAsync<int>("completed")).Should().Be(4);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void BothLanesDiscardWorkFromAnEndedEvaluationCycle(bool microtask)
    {
        using var engine = new Engine();
        PageBudget.For(engine, new BrowserOptions());
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        var registration = engine.CaptureEventLoopRegistration();
        var kind = microtask ? EventLoopJobKind.Microtask : EventLoopJobKind.Task;
        var calls = new List<string>();
        engine.AddToEventLoop(() => calls.Add("queued before restore"), registration, kind);

        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        engine.AddToEventLoop(() => calls.Add("arrived after restore"), registration, kind);
        engine.AddToEventLoop(() => calls.Add("fresh"), kind);
        engine.Tasks.ProcessTasks();

        calls.Should().Equal("fresh");
    }

    /// <summary>
    /// Every turn is numbered, a nested one too, and a stop is attributed to the page's budget only when that
    /// turn's own deadline — on its own clock — has passed (#4619).
    /// </summary>
    [Test]
    public void TurnsAreNumberedAndAStopIsAttributedByItsOwnDeadline()
    {
        var clock = new BudgetClock();
        var engine = new Engine(options => options.AddConstraint(() => new OperationDeadlineConstraint(clock)));
        var budget = global::Jint.Browser.Runtime.PageBudget.For(engine, new BrowserOptions { MaxTaskDuration = TimeSpan.FromSeconds(5) });
        var timeout = new TimeoutException("whichever constraint threw it");

        budget.Turn.Should().Be(0);
        long outer, inner;
        using (budget.BeginTurn())
        {
            outer = budget.Turn;
            budget.Describe(timeout).Should().BeNull("the turn's deadline has not passed, so another limit threw this");

            using (budget.BeginTurn())
            {
                inner = budget.Turn;
                inner.Should().NotBe(outer);
                clock.Advance();
                clock.Advance();
                budget.Describe(timeout).Should().StartWith("Task exceeded MaxTaskDuration (5s)");
            }

            budget.LastEndedTurn.Should().Be(inner, "the nested turn is the one that ended");
            budget.Turn.Should().Be(outer, "and the enclosing one is current again");
            budget.Describe(timeout, ended: true).Should().StartWith("Task exceeded MaxTaskDuration", "as it stood when the nested turn ended");
            budget.Describe(timeout).Should().BeNull("the enclosing turn was handed a full budget back");
        }

        budget.LastEndedTurn.Should().Be(outer);
        budget.Turn.Should().Be(0);
        budget.Describe(timeout, ended: true).Should().BeNull();
        budget.Describe(new MemoryLimitExceededException("MaxArraySize's, not the budget's")).Should().BeNull();
    }

    /// <summary>
    /// Options under which one entry, and so one task, has enough for <see cref="Work"/> once but not twice.
    /// </summary>
    private static BrowserOptions EntryLimits(string limit, BrowserOptions? options = null)
    {
        options ??= new BrowserOptions();
        switch (limit)
        {
            case "statements":
                return options.ConfigureEngine(static o => o.LimitStatements(10_000));
            case "profile":
                // The profile's statement limit is what stops something here. Its time limits only end a hang.
                return options.ForUntrustedContent(UntrustedCodeLimits.Default with
                {
                    TimeoutInterval = Bound,
                    MaxOperationDuration = Bound,
                });
            case "turn":
                return Options(new BudgetClock(), options);
            default:
                // The turn's own deadline reads the same clock and must not be what stops anything here.
                options.MaxTaskDuration = TimeSpan.Zero;
                var clock = new BudgetClock();
                return options.ConfigureEngine(o =>
                {
                    o.Constraints.TimeProvider = clock;
                    o.LimitExecutionTime(TimeSpan.FromSeconds(5));
                    o.Configure(engine => engine.SetValue("spend", () =>
                    {
                        clock.Advance();
                        engine.Constraints.Check();
                    }));
                });
        }
    }

    private static string Work(string limit) => limit switch
    {
        "statements" => "for (let n = 0, i = 0; i < 6_000; i++) n++",
        "profile" => "for (let n = 0, i = 0; i < 30_000; i++) n++",
        _ => "spend()",
    };

    private static BrowserOptions Options(BudgetClock clock, BrowserOptions? browserOptions = null)
    {
        return (browserOptions ?? new BrowserOptions()).ConfigureEngine(options =>
        {
            options.RemoveConstraints(static constraint => constraint is OperationDeadlineConstraint);
            options.AddConstraint(() => new OperationDeadlineConstraint(clock));
            options.Configure(engine => engine.SetValue("spend", () =>
            {
                clock.Advance();
                engine.Constraints.Check();
            }));
        });
    }

    private sealed class BudgetClock : TimeProvider
    {
        private long _ticks = 1;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;

        internal void Advance() => _ticks += TimeSpan.FromSeconds(4).Ticks;
    }
}
