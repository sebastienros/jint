#nullable enable

using Jint.Native;

namespace Jint.Tests.Runtime;

/// <summary>
/// Every write that lands on an accessor property funnels through <c>ObjectInstance.OrdinarySetWithOwnDescriptor</c>,
/// whose step 7 is "If setter is undefined, return false. Perform ? Call(setter, Receiver, « V »)"
/// (https://tc39.es/ecma262/#sec-ordinarysetwithowndescriptor). Any callable setter is called — not only a
/// <c>Function</c>: a callable <c>Proxy</c> (https://tc39.es/ecma262/#sec-proxycreate), Annex B's
/// <c>[[IsHTMLDDA]]</c> bearer and interop's namespace reference are <c>ICallable</c>s that are not functions (#4794).
/// Expected values are what Node prints for the same script.
/// </summary>
/// <remarks>
/// The write-side twin of the accessor read lane tests: the <c>Function</c> setter keeps a flag test and an
/// <c>Unsafe.As</c>, and every other shape takes the out-of-line arm these tests pin from script.
/// </remarks>
public class AccessorWriteLaneTests
{
    private readonly Engine _engine = new();

    [Fact]
    public void ASetterThatIsAProxyOverAFunctionIsCalledByReflectSetAndAStrictAssignment()
    {
        // the repro of #4794, through https://tc39.es/ecma262/#sec-reflect.set and a strict PutValue
        // (https://tc39.es/ecma262/#sec-putvalue), whose false from [[Set]] is a TypeError
        _engine.Evaluate("""
            var out = [];
            var log = [];
            var setter = new Proxy(function (v) { log.push("setter " + v); }, {});
            var o = Object.defineProperty({}, "p", { set: setter, configurable: true });
            out.push(Reflect.set(o, "p", 2) + " " + JSON.stringify(log));
            try { (function () { "use strict"; o.p = 3; })(); out.push("strict assignment ok " + JSON.stringify(log)); }
            catch (e) { out.push("strict assignment: " + e.name); }
            out.join("\n");
            """).Should().Be("true [\"setter 2\"]\nstrict assignment ok [\"setter 2\",\"setter 3\"]");
    }

    [Fact]
    public void AnInheritedProxySetterRunsItsApplyTrapWithTheReceiverAndTheValue()
    {
        // https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-call-thisargument-argumentslist:
        // the trap sees Receiver (the child, not the prototype holding the accessor) and « V »
        _engine.Evaluate("""
            var calls = [];
            var setter = new Proxy(function (v) { this.stored = v; }, {
                apply(t, thisArg, args) { calls.push(thisArg.tag + ":" + args.join()); return Reflect.apply(t, thisArg, args); }
            });
            var proto = Object.defineProperty({}, "p", { set: setter });
            var child = Object.create(proto);
            child.tag = "child";
            child.p = 5;
            [calls.join(), child.stored, Object.hasOwn(proto, "stored")].join(" ");
            """).Should().Be("child:5 5 false");
    }

    [Fact]
    public void SuperPropertyReadsAndWritesCallProxyAccessorsWithThisAsReceiver()
    {
        // https://tc39.es/ecma262/#sec-super-keyword-runtime-semantics-evaluation: super.x = v is [[Set]] on the home
        // object's prototype with the current this as Receiver, in a class method and in an object literal method
        _engine.Evaluate("""
            var log = [];
            class A {}
            Object.defineProperty(A.prototype, "x", {
                set: new Proxy(function (v) { log.push(this.name + "=" + v); }, {}),
                get: new Proxy(function () { return "got " + this.name; }, {})
            });
            class B extends A { constructor() { super(); this.name = "b"; } run() { super.x = 7; return super.x; } }
            var r = new B().run();
            var obj = { __proto__: A.prototype, name: "lit", m() { "use strict"; super.x = 8; return super.x; } };
            [r, obj.m(), log.join()].join(" | ");
            """).Should().Be("got b | got lit | b=7,lit=8");
    }

    [Fact]
    public void AnObjectLiteralSetterWrappedInAProxyAndDefinedThroughDefinePropertyIsCalled()
    {
        // https://tc39.es/ecma262/#sec-object.defineproperty: the descriptor's set is any callable
        _engine.Evaluate("""
            var src = { set p(v) { this.v = v * 2; } };
            var o = Object.defineProperty({}, "p", {
                set: new Proxy(Object.getOwnPropertyDescriptor(src, "p").set, {}),
                configurable: true
            });
            o.p = 4;
            var first = o.v;
            [first, Reflect.set(o, "p", 5), o.v].join(" ");
            """).Should().Be("8 true 10");
    }

    [Fact]
    public void ASetterThatIsARevokedProxyThrowsATypeErrorOnEveryKindOfWrite()
    {
        // revocation keeps [[Call]], and calling it is the TypeError
        // (https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-call-thisargument-argumentslist
        // step 1, ValidateNonRevokedProxy) — a sloppy write and Reflect.set throw it too, rather than answering false
        _engine.Evaluate("""
            var r = Proxy.revocable(function () {}, {});
            var o = Object.defineProperty({}, "p", { set: r.proxy });
            r.revoke();
            var res = [];
            try { o.p = 1; res.push("no throw"); } catch (e) { res.push(e.name); }
            try { Reflect.set(o, "p", 1); res.push("no throw"); } catch (e) { res.push(e.name); }
            try { (function () { "use strict"; o.p = 1; })(); res.push("no throw"); } catch (e) { res.push(e.name); }
            res.join();
            """).Should().Be("TypeError,TypeError,TypeError");
    }

    [Fact]
    public void AnAbruptCompletionFromAProxySetterPropagates()
    {
        _engine.Evaluate("""
            var o = Object.defineProperty({}, "p", { set: new Proxy(function () {}, { apply() { throw new RangeError("boom"); } }) });
            try { o.p = 1; "no throw"; } catch (e) { e.name + " " + e.message; }
            """).Should().Be("RangeError boom");
    }

    [Fact]
    public void CompoundUpdateLogicalAndDestructuringWritesCallAProxySetter()
    {
        _engine.Evaluate("""
            var log = [];
            var val = 1;
            var o = Object.defineProperty({}, "p", {
                get: new Proxy(function () { return val; }, {}),
                set: new Proxy(function (v) { log.push(v); val = v; }, {})
            });
            o.p += 2; o.p++; o.p ||= 9; o.p &&= 20;
            [o.p] = [30];
            ({ q: o.p } = { q: 40 });
            log.join() + " " + val;
            """).Should().Be("3,4,20,30,40 40");
    }

    [Fact]
    public void AProxySetterIsCalledFromAnAsyncFunctionAndFromAGenerator()
    {
        // the write after a resumption takes the same lane as the write before it
        _engine.Evaluate("""
            var log = [];
            var o = Object.defineProperty({}, "p", { set: new Proxy(function (v) { log.push(v); }, {}) });
            async function af() { "use strict"; o.p = "a1"; await null; o.p = "a2"; }
            function* gf() { "use strict"; o.p = "g1"; yield; o.p = "g2"; }
            var it = gf();
            it.next();
            af();
            it.next();
            """);
        _engine.Evaluate("log.join()").Should().Be("g1,a1,g2,a2");
    }

    [Fact]
    public void AnObjectWithTheHtmlDdaSlotIsCallableAsASetter()
    {
        // Annex B's [[IsHTMLDDA]] bearer is an ICallable that is not a Function; calling it succeeds, so the write does
        var engine = new Engine();
        engine.SetValue("dda", (JsValue) new IsHTMLDDA(engine, engine.Realm));

        engine.Evaluate("""
            var o = Object.defineProperty({}, "p", { set: dda });
            var r = Reflect.set(o, "p", 1);
            (function () { "use strict"; o.p = 2; })();
            r;
            """).Should().Be(true);
    }

    [Fact]
    public void ANamespaceReferenceIsCallableAsASetter()
    {
        // interop's namespace reference is the last in-box ICallable that is not a Function; called with a value
        // that is not a CLR type it throws, which is how the call is observed (before #4794 the write answered false)
        var engine = new Engine(options => options.AllowClr());

        engine.Evaluate("""
            var o = Object.defineProperty({}, "p", { set: importNamespace("System") });
            try { Reflect.set(o, "p", 1); "no throw"; } catch (e) { e.name + ": " + e.message; }
            """).Should().Be("TypeError: Invalid generic type parameter on System, if this is not a generic type / method, are you missing a lookup assembly?");
    }

    [Fact]
    public void ABoundFunctionIsCalledAsASetter()
    {
        // a bound function exotic object is a Function here; the 4.x line keeps it as an ICallable of its own
        _engine.Evaluate("""
            var target = { log: [] };
            var o = Object.defineProperty({}, "p", { set: function (v) { this.log.push(v); }.bind(target) });
            o.p = 1;
            [Reflect.set(o, "p", 2), target.log.join()].join(" ");
            """).Should().Be("true 1,2");
    }

    [Fact]
    public void AnOrdinarySetterAndAMissingSetterKeepTheirResults()
    {
        _engine.Evaluate("""
            var r = [];
            var o = Object.defineProperty({}, "p", { set: function (v) { this.v = v; }, get: function () { return 1; } });
            r.push(Reflect.set(o, "p", 2), o.v);
            var g = Object.defineProperty({}, "p", { get: function () { return 1; } });
            r.push(Reflect.set(g, "p", 2));
            try { (function () { "use strict"; g.p = 1; })(); r.push("no throw"); } catch (e) { r.push(e.name); }
            r.join();
            """).Should().Be("true,2,false,TypeError");
    }
}
