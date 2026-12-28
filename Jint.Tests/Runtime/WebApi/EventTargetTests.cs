#if NET8_0_OR_GREATER
#nullable enable

using Jint.Native;
using Jint.Runtime;
using Jint.WebApi.Events;

namespace Jint.Tests.Runtime.WebApi;

/// <summary>
/// <c>EventTarget</c> — registration, removal and the flat dispatch algorithm —
/// https://dom.spec.whatwg.org/#interface-eventtarget.
/// </summary>
/// <remarks>
/// Jint has no node tree, so the specification's event path is always the single item «target». Both passes
/// of the dispatch algorithm still run over it, which is what these tests pin: the capture flag decides
/// <i>which</i> pass a listener runs in rather than being ignored, and <c>stopPropagation</c> is what ends the
/// second pass.
/// </remarks>
public class EventTargetTests
{
    private static Engine WebEngine()
    {
        var engine = new Engine(options => options.UseWebApis(WebApiFeatures.Events));
        engine.Execute("var log = []; var target = new EventTarget();");
        return engine;
    }

    private static string Log(Engine engine) => engine.Evaluate("log.join(',')").AsString();

    [Test]
    public void InvokesAListenerWithTheEventAndTheTargetAsThis()
    {
        var engine = WebEngine();

        engine.Execute("""
            target.addEventListener('ping', function (e) {
                log.push(e.type, e.target === target, e.currentTarget === target, this === target, e.eventPhase);
            });
            target.dispatchEvent(new Event('ping'));
            """);

        // eventPhase is AT_TARGET (2) throughout a flat dispatch.
        Log(engine).Should().Be("ping,true,true,true,2");
    }

    [Test]
    public void ClearsTheDispatchStateWhenTheDispatchEnds()
    {
        var engine = WebEngine();

        engine.Execute("""
            var e = new Event('ping');
            target.addEventListener('ping', function () {});
            target.dispatchEvent(e);
            """);

        // The target survives the dispatch (only a shadow tree clears it); everything else is unwound.
        engine.Evaluate("e.target === target").AsBoolean().Should().BeTrue();
        engine.Evaluate("e.currentTarget").IsNull().Should().BeTrue();
        engine.Evaluate("e.eventPhase").AsNumber().Should().Be(0);
    }

    [Test]
    public void OnlyInvokesListenersOfTheMatchingType()
    {
        var engine = WebEngine();

        engine.Execute("""
            target.addEventListener('a', function () { log.push('a'); });
            target.addEventListener('b', function () { log.push('b'); });
            target.dispatchEvent(new Event('b'));
            """);

        Log(engine).Should().Be("b");
    }

    [Test]
    public void AcceptsAnObjectWithHandleEvent()
    {
        var engine = WebEngine();

        engine.Execute("""
            var handler = { handleEvent: function (e) { log.push('handled', this === handler); } };
            target.addEventListener('ping', handler);
            target.dispatchEvent(new Event('ping'));
            """);

        // "Call a user object's operation" uses the callback object itself as the this value in this case.
        Log(engine).Should().Be("handled,true");
    }

    [Test]
    public void LooksUpHandleEventOnEveryInvocation()
    {
        var engine = WebEngine();

        engine.Execute("""
            var handler = { handleEvent: function () { log.push('first'); } };
            target.addEventListener('ping', handler);
            target.dispatchEvent(new Event('ping'));
            handler.handleEvent = function () { log.push('second'); };
            target.dispatchEvent(new Event('ping'));
            """);

        Log(engine).Should().Be("first,second");
    }

    [Test]
    public void RaisesATypeErrorForAnObjectWhoseHandleEventIsNotCallable()
    {
        var engine = WebEngine();

        engine.Execute("target.addEventListener('ping', {});");

        Assert.Throws<JavaScriptException>(() => engine.Evaluate("target.dispatchEvent(new Event('ping'))"))!
            .Message.Should().Contain("handleEvent");
    }

    [Test]
    public void IgnoresADuplicateRegistration()
    {
        var engine = WebEngine();

        engine.Execute("""
            function once() { log.push('x'); }
            target.addEventListener('ping', once);
            target.addEventListener('ping', once);
            target.addEventListener('ping', once, { capture: false });
            target.dispatchEvent(new Event('ping'));
            """);

        Log(engine).Should().Be("x");
    }

    [Test]
    public void TreatsADifferentCaptureFlagAsADifferentListener()
    {
        var engine = WebEngine();

        engine.Execute("""
            function both() { log.push('x'); }
            target.addEventListener('ping', both);
            target.addEventListener('ping', both, true);
            target.dispatchEvent(new Event('ping'));
            """);

        Log(engine).Should().Be("x,x");
    }

    [Test]
    public void RunsCapturingListenersBeforeNonCapturingOnes()
    {
        var engine = WebEngine();

        engine.Execute("""
            target.addEventListener('ping', function () { log.push('bubble'); });
            target.addEventListener('ping', function () { log.push('capture'); }, true);
            target.dispatchEvent(new Event('ping'));
            """);

        // The dispatch algorithm runs the capturing pass over the whole path first, so on a single-target
        // dispatch a capturing listener wins whatever order the two were registered in.
        Log(engine).Should().Be("capture,bubble");
    }

    [Test]
    public void RemovesAListenerByIdentityAndCaptureFlag()
    {
        var engine = WebEngine();

        engine.Execute("""
            function handler() { log.push('x'); }
            target.addEventListener('ping', handler, true);

            target.removeEventListener('ping', handler);              // wrong capture flag
            target.removeEventListener('ping', function () {});        // a different function object
            target.removeEventListener('other', handler, true);        // a different type
            target.dispatchEvent(new Event('ping'));

            target.removeEventListener('ping', handler, true);
            target.dispatchEvent(new Event('ping'));
            """);

        Log(engine).Should().Be("x");
    }

    [Test]
    public void RemovesAOnceListenerBeforeItRuns()
    {
        var engine = WebEngine();

        engine.Execute("""
            var e = new Event('ping');
            target.addEventListener('ping', function () { log.push('once'); }, { once: true });
            target.dispatchEvent(e);
            target.dispatchEvent(new Event('ping'));
            """);

        Log(engine).Should().Be("once");
    }

    [Test]
    public void RemovesAOnceListenerEvenWhenItThrows()
    {
        var engine = WebEngine();

        engine.Execute("target.addEventListener('ping', function () { log.push('once'); throw new Error('boom'); }, { once: true });");

        Assert.Throws<JavaScriptException>(() => engine.Evaluate("target.dispatchEvent(new Event('ping'))"));
        engine.Execute("target.dispatchEvent(new Event('ping'));");

        Log(engine).Should().Be("once");
    }

    [Test]
    public void StopImmediatePropagationSkipsTheRemainingListeners()
    {
        var engine = WebEngine();

        engine.Execute("""
            target.addEventListener('ping', function (e) { log.push('first'); e.stopImmediatePropagation(); });
            target.addEventListener('ping', function () { log.push('second'); });
            target.dispatchEvent(new Event('ping'));
            """);

        Log(engine).Should().Be("first");
    }

    [Test]
    public void StopPropagationEndsTheDispatchAfterTheCurrentPass()
    {
        var engine = WebEngine();

        engine.Execute("""
            target.addEventListener('ping', function (e) { log.push('capture'); e.stopPropagation(); }, true);
            target.addEventListener('ping', function () { log.push('capture2'); }, true);
            target.addEventListener('ping', function () { log.push('bubble'); });
            target.dispatchEvent(new Event('ping'));
            """);

        // stopPropagation does not stop the pass it was called in — only the next one.
        Log(engine).Should().Be("capture,capture2");
    }

    [Test]
    public void IgnoresAListenerAddedDuringTheDispatchAndHonoursOneRemoved()
    {
        var engine = WebEngine();

        engine.Execute("""
            function late() { log.push('late'); }
            function third() { log.push('third'); }
            target.addEventListener('ping', function () {
                log.push('first');
                target.addEventListener('ping', late);
                target.removeEventListener('ping', third);
            });
            target.addEventListener('ping', third);
            target.dispatchEvent(new Event('ping'));
            """);

        // The pass runs over a clone, so `late` is not in it; `third` is, but its removed flag is checked.
        Log(engine).Should().Be("first");

        engine.Execute("target.dispatchEvent(new Event('ping'));");
        Log(engine).Should().Be("first,first,late");
    }

    [Test]
    public void ReturnsFalseOnlyWhenTheEventWasCanceled()
    {
        var engine = WebEngine();

        engine.Evaluate("target.dispatchEvent(new Event('ping'))").AsBoolean().Should().BeTrue();

        engine.Execute("target.addEventListener('ping', function (e) { e.preventDefault(); });");

        // A non-cancelable event cannot be canceled, so dispatchEvent still answers true.
        engine.Evaluate("target.dispatchEvent(new Event('ping'))").AsBoolean().Should().BeTrue();
        engine.Evaluate("target.dispatchEvent(new Event('ping', { cancelable: true }))").AsBoolean().Should().BeFalse();
    }

    [Test]
    public void APassiveListenerCannotCancelTheEvent()
    {
        var engine = WebEngine();

        engine.Execute("""
            var e = new Event('ping', { cancelable: true });
            target.addEventListener('ping', function (ev) { ev.preventDefault(); }, { passive: true });
            var result = target.dispatchEvent(e);
            """);

        engine.Evaluate("result").AsBoolean().Should().BeTrue();
        engine.Evaluate("e.defaultPrevented").AsBoolean().Should().BeFalse();

        // The flag is unset again once the passive listener returns.
        engine.Execute("""
            var e2 = new Event('ping', { cancelable: true });
            target.addEventListener('ping', function (ev) { ev.preventDefault(); });
            target.dispatchEvent(e2);
            """);
        engine.Evaluate("e2.defaultPrevented").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void RefusesToDispatchAnEventThatIsAlreadyBeingDispatched()
    {
        var engine = WebEngine();

        engine.Execute("""
            var caught = null;
            target.addEventListener('ping', function (e) {
                try { target.dispatchEvent(e); } catch (err) { caught = err; }
            });
            target.dispatchEvent(new Event('ping'));
            """);

        engine.Evaluate("caught.name").AsString().Should().Be("InvalidStateError");
        engine.Evaluate("caught instanceof DOMException").AsBoolean().Should().BeTrue();

        // And the event is usable again afterwards.
        engine.Evaluate("target.dispatchEvent(new Event('ping'))").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void RefusesADispatchArgumentThatIsNotAnEvent()
    {
        var engine = WebEngine();

        Assert.Throws<JavaScriptException>(() => engine.Evaluate("target.dispatchEvent({})"))!
            .Message.Should().Contain("Event");
        Assert.Throws<JavaScriptException>(() => engine.Evaluate("target.dispatchEvent()"));
    }

    [Test]
    public void EnforcesTheWebIdlArityAndCallbackType()
    {
        var engine = WebEngine();

        Assert.Throws<JavaScriptException>(() => engine.Evaluate("target.addEventListener('ping')"))!
            .Message.Should().Contain("2 arguments required");
        Assert.Throws<JavaScriptException>(() => engine.Evaluate("target.addEventListener('ping', 42)"))!
            .Message.Should().Contain("EventListener");

        // null and undefined are the null callback, which is not an error — it is simply nothing to add.
        engine.Execute("target.addEventListener('ping', null); target.addEventListener('ping', undefined);");
        engine.Evaluate("target.dispatchEvent(new Event('ping'))").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void FlattensABooleanOrANonObjectAsTheCaptureFlag()
    {
        var engine = WebEngine();

        engine.Execute("""
            target.addEventListener('ping', function () { log.push('capture'); }, 1);
            target.addEventListener('ping', function () { log.push('bubble'); }, 0);
            target.dispatchEvent(new Event('ping'));
            """);

        Log(engine).Should().Be("capture,bubble");
    }

    [Test]
    public void AListenerThatThrowsEruptsFromDispatchEvent()
    {
        // The specification says to report the exception and carry on, which needs somewhere to report to.
        // This engine has no DiagnosticsSink, so the exception propagates instead — the same choice the timer
        // callbacks make, and documented on JsEventTarget. The report-and-continue half is
        // DiagnosticsTests.AThrowingListenerIsReportedAndTheDispatchContinues.
        var engine = WebEngine();

        engine.Execute("""
            target.addEventListener('ping', function () { log.push('first'); throw new Error('boom'); });
            target.addEventListener('ping', function () { log.push('second'); });
            var e = new Event('ping');
            """);

        Assert.Throws<JavaScriptException>(() => engine.Evaluate("target.dispatchEvent(e)"))!
            .Message.Should().Be("boom");

        Log(engine).Should().Be("first");

        // The dispatch state is still unwound, so neither the event nor the target is left broken.
        engine.Evaluate("e.currentTarget").IsNull().Should().BeTrue();
        engine.Evaluate("e.eventPhase").AsNumber().Should().Be(0);
    }

    [Test]
    public void IsConstructibleAndSubclassable()
    {
        var engine = WebEngine();

        engine.Execute("""
            class Bus extends EventTarget {
                constructor() { super(); this.name = 'bus'; }
            }
            var bus = new Bus();
            bus.addEventListener('ping', function () { log.push(this.name); });
            bus.dispatchEvent(new Event('ping'));
            """);

        Log(engine).Should().Be("bus");
        engine.Evaluate("bus instanceof EventTarget").AsBoolean().Should().BeTrue();
        engine.Evaluate("EventTarget.length").AsNumber().Should().Be(0);
        engine.Evaluate("Object.prototype.toString.call(new EventTarget())").AsString().Should().Be("[object EventTarget]");
    }

    [Test]
    public void HasTheIdlArities()
    {
        var engine = WebEngine();

        engine.Evaluate("EventTarget.prototype.addEventListener.length").AsNumber().Should().Be(2);
        engine.Evaluate("EventTarget.prototype.removeEventListener.length").AsNumber().Should().Be(2);
        engine.Evaluate("EventTarget.prototype.dispatchEvent.length").AsNumber().Should().Be(1);
    }

    [Test]
    public void RefusesAReceiverThatIsNotAnEventTarget()
    {
        var engine = WebEngine();

        Assert.Throws<JavaScriptException>(() => engine.Evaluate("EventTarget.prototype.dispatchEvent.call({}, new Event('x'))"))!
            .Message.Should().Contain("EventTarget");
    }

    // https://dom.spec.whatwg.org/#default-passive-value

    /// <summary>
    /// The engine's answer to DOM's <i>default passive value</i> is false for every type and every target it
    /// ships, because the rule names a <c>Window</c>, a document, a document element and a body element and
    /// an engine with no DOM has none of them.
    /// </summary>
    /// <remarks>
    /// Both spellings of "the member is absent" are checked, because WebIDL treats an explicit
    /// <c>undefined</c> as absent and it would be easy to make one of the two take a different path.
    /// </remarks>
    [TestCase("touchstart")]
    [TestCase("touchmove")]
    [TestCase("wheel")]
    [TestCase("mousewheel")]
    [TestCase("touchend")]
    public void TheDefaultPassiveValueIsFalseWithoutADocument(string type)
    {
        var engine = WebEngine();
        engine.SetValue("type", type);

        foreach (var options in new[] { "", ", undefined", ", {}", ", { passive: undefined }", ", { capture: false }" })
        {
            engine.Execute($$"""
                var e = new Event(type, { cancelable: true });
                var handler = function (ev) { ev.preventDefault(); };
                target.addEventListener(type, handler{{options}});
                var result = target.dispatchEvent(e);
                target.removeEventListener(type, handler);
                """);

            engine.Evaluate("e.defaultPrevented").AsBoolean().Should().BeTrue($"a listener added with \"{options}\" is not passive");
            engine.Evaluate("result").AsBoolean().Should().BeFalse();
        }
    }

    /// <summary>
    /// A host that installs a document says which targets DOM's rule names, and the engine then answers true
    /// for the four types and false for every other. The global scope's half of that is
    /// <c>GlobalEventTarget.IsWindow</c>.
    /// </summary>
    /// <remarks>
    /// A test rather than a page, because the point is that the engine holds the type list and the host holds
    /// nothing but the classification: <c>Jint.Browser</c>'s window installer is the only caller that sets
    /// this, and its own half is pinned by the browser package's tests and by the web-platform-tests document
    /// <c>dom/events/passive-by-default.html</c>.
    /// </remarks>
    [TestCase("touchstart", true)]
    [TestCase("touchmove", true)]
    [TestCase("wheel", true)]
    [TestCase("mousewheel", true)]
    [TestCase("touchend", false)]
    [TestCase("click", false)]
    public void AGlobalScopeAHostCallsAWindowTakesTheDefaultPassiveValue(string type, bool passive)
    {
        var engine = new Engine(options => options.UseWebApis(WebApiFeatures.Events | WebApiFeatures.GlobalEvents));
        engine._webApi!.GlobalEventTarget.IsWindow = true;
        engine.SetValue("type", type);

        engine.Execute("""
            var e = new Event(type, { cancelable: true });
            addEventListener(type, function (ev) { ev.preventDefault(); });
            var result = dispatchEvent(e);
            """);

        engine.Evaluate("e.defaultPrevented").AsBoolean().Should().Be(!passive);
        engine.Evaluate("result").AsBoolean().Should().Be(passive);

        // The explicit spellings are unaffected by the rule, which is what makes it a *default*.
        engine.Execute("""
            var forced = new Event(type, { cancelable: true });
            addEventListener(type, function (ev) { ev.preventDefault(); }, { passive: false });
            var forcedResult = dispatchEvent(forced);
            """);

        engine.Evaluate("forced.defaultPrevented").AsBoolean().Should().BeTrue();
        engine.Evaluate("forcedResult").AsBoolean().Should().BeFalse();
    }

    // https://dom.spec.whatwg.org/#initialized-flag

    /// <summary>
    /// An event whose initialized flag is unset cannot be dispatched, and <c>initEvent()</c> is what makes it
    /// dispatchable — DOM's <c>dispatchEvent</c> step 1.
    /// </summary>
    /// <remarks>
    /// The only algorithm that unsets the flag is <c>document.createEvent()</c>, which a host with a document
    /// supplies, so the test stands in for that host. Every event the engine constructs has the flag set,
    /// which the first assertion is there to keep true.
    /// </remarks>
    [Test]
    public void AnEventWhoseInitializedFlagIsUnsetCannotBeDispatched()
    {
        var engine = WebEngine();
        var ev = (JsEvent) engine.Evaluate("var e = new Event(''); e");

        ev.InitializedFlag.Should().BeTrue("a constructed event is initialized");

        ev.InitializedFlag = false;
        var caught = Assert.Throws<JavaScriptException>(() => engine.Evaluate("target.dispatchEvent(e)"))!;
        caught.Error.Get("name").AsString().Should().Be("InvalidStateError");

        // initEvent is the whole of "initialize an event", step 1 included.
        engine.Execute("""
            target.addEventListener('ping', function () { log.push('ran'); });
            e.initEvent('ping', false, false);
            """);

        ev.InitializedFlag.Should().BeTrue();
        engine.Evaluate("target.dispatchEvent(e)").AsBoolean().Should().BeTrue();
        Log(engine).Should().Be("ran");
    }

    // https://dom.spec.whatwg.org/#window-current-event

    /// <summary>
    /// An engine whose global object is not a <c>Window</c> does not maintain DOM's <i>current event</i> at
    /// all — the slot stays undefined right through a dispatch.
    /// </summary>
    /// <remarks>
    /// The point of the negative test is the cost: the read is one field on a target that already exists, and
    /// an engine that installs no document never writes it, so nothing about a dispatch changed for the
    /// engines that ship.
    /// </remarks>
    [Test]
    public void TheCurrentEventIsNotMaintainedForAGlobalThatIsNotAWindow()
    {
        var engine = new Engine(options => options.UseWebApis(WebApiFeatures.Events | WebApiFeatures.GlobalEvents));
        var scope = engine._webApi!.GlobalEventTarget;
        engine.SetValue("readEvent", new Func<JsValue>(() => scope.CurrentEvent));

        engine.Execute("""
            var during = 'unset';
            addEventListener('ping', function () { during = readEvent(); });
            dispatchEvent(new Event('ping'));
            """);

        engine.Evaluate("during === undefined").AsBoolean().Should().BeTrue();
        scope.CurrentEvent.Should().Be(JsValue.Undefined);
    }

    /// <summary>
    /// Once a host says the global object is a <c>Window</c>, the current event is the event whose listener is
    /// running and is restored when it returns — after a nested dispatch, and after a listener that threw.
    /// </summary>
    [Test]
    public void TheCurrentEventOfAWindowIsSetPerInvocationAndAlwaysRestored()
    {
        var engine = new Engine(options => options.UseWebApis(WebApiFeatures.Events | WebApiFeatures.GlobalEvents));
        var scope = engine._webApi!.GlobalEventTarget;
        scope.IsWindow = true;
        engine.SetValue("readEvent", new Func<JsValue>(() => scope.CurrentEvent));

        engine.Execute("""
            var outer = new Event('outer');
            var inner = new Event('inner');
            var seen = [];
            var nested = new EventTarget();

            nested.addEventListener('inner', function () { seen.push('inner:' + (readEvent() === inner)); });
            addEventListener('outer', function () {
                seen.push('outer:' + (readEvent() === outer));
                nested.dispatchEvent(inner);
                seen.push('after:' + (readEvent() === outer));
            });

            dispatchEvent(outer);
            seen.push('done:' + (readEvent() === undefined));
            """);

        engine.Evaluate("seen.join(',')").AsString().Should().Be("outer:true,inner:true,after:true,done:true");

        // A listener that throws erupts on an engine with no diagnostics sink, and the slot is still restored.
        engine.Execute("addEventListener('boom', function () { throw new Error('x'); });");
        Assert.Throws<JavaScriptException>(() => engine.Evaluate("dispatchEvent(new Event('boom'))"));
        scope.CurrentEvent.Should().Be(JsValue.Undefined);
    }

    /// <summary>
    /// <c>[Global]</c> interfaces inherit from <c>EventTarget</c>, so the prototype of <c>EventTarget.prototype</c> cannot be
    /// replaced: https://webidl.spec.whatwg.org/#interface-prototype-object. That is no rule for the interfaces beside it, for
    /// an instance, or for the global object of an engine that is neither a page nor a worker.
    /// </summary>
    [Test]
    public void ThePrototypeOfTheInterfacePrototypeObjectCannotBeReplaced()
    {
        var engine = WebEngine();

        engine.Evaluate("""
            const attempt = object => { try { Object.setPrototypeOf(object, {}); return 'replaced'; } catch (e) { return e.name; } };
            class Derived extends EventTarget {}
            [
                attempt(EventTarget.prototype), Reflect.setPrototypeOf(EventTarget.prototype, null),
                Reflect.setPrototypeOf(EventTarget.prototype, Object.prototype),
                Object.getPrototypeOf(EventTarget.prototype) === Object.prototype, Object.isExtensible(EventTarget.prototype),
                attempt(Event.prototype), attempt(Derived.prototype), attempt(target), attempt(globalThis),
            ].join()
            """).AsString().Should().Be("TypeError,false,true,true,true,replaced,replaced,replaced,replaced");
    }
}
#endif
