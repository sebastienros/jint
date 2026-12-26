using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// Invariants of the built-in fast-call lane (<c>Function.GetFastCallShape</c> / <c>CallFast</c>).
///
/// The lane caches a callee per call site and may skip the pooled argument array and, for calls it
/// can prove reach no user code, the call-stack frame. Every test here asserts behaviour that must
/// hold whether or not the lane engages, so they are a live regression baseline as built-ins are
/// progressively annotated: none of them should ever need to change.
/// </summary>
public class FastCallLaneTests
{
    /// <summary>
    /// Re-assigning a built-in swaps the value inside the existing PropertyDescriptor without
    /// bumping any version counter, so nothing weaker than a callee identity check notices. The
    /// site must also recover when the original is restored — a one-way deopt would be a silent
    /// permanent slowdown.
    /// </summary>
    [Test]
    public void ReassigningABuiltinDeoptimizesTheCallSiteAndRestoringItReoptimizes()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            function f(x) { return Math.abs(x); }
            const original = Math.abs;
            const before = f(-5);
            Math.abs = function () { return 999; };
            const patched = f(-5);
            Math.abs = original;
            const restored = f(-5);
            before + "," + patched + "," + restored;
            """);

        result.AsString().Should().Be("5,999,5");
    }

    [Test]
    public void DeletingABuiltinIsObservedByAWarmedCallSite()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            function f(x) { return Math.abs(x); }
            f(-1); f(-1); f(-1);
            delete Math.abs;
            let threw = false;
            try { f(-1); } catch (e) { threw = e instanceof TypeError; }
            threw;
            """);

        result.AsBoolean().Should().BeTrue();
    }

    [Test]
    public void ReplacingTheWholeNamespaceIsObservedByAWarmedCallSite()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            function f(x) { return Math.abs(x); }
            f(-1); f(-1);
            globalThis.Math = { abs: function () { return 42; } };
            f(-7);
            """);

        result.AsNumber().Should().Be(42);
    }

    /// <summary>
    /// A lexical binding shadows the global, so a warmed site must resolve to the shadowing value.
    /// </summary>
    [Test]
    public void AShadowingLocalBindingWins()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            function f(x) { return Math.abs(x); }
            const warm = f(-3);
            function shadowed(x) {
                const Math = { abs: function () { return -1; } };
                return Math.abs(x);
            }
            warm + "," + shadowed(-3);
            """);

        result.AsString().Should().Be("3,-1");
    }

    /// <summary>
    /// The single most important invariant: a built-in's own frame is observable in error.stack.
    /// An object argument coerces through user <c>valueOf</c>, so the frame must NOT be elided —
    /// the fast lane's argument-shape guard exists precisely to keep this case on the framed path.
    /// </summary>
    [Test]
    public void TheBuiltinsOwnFrameStaysInErrorStackWhenAnArgumentCoercesThroughUserCode()
    {
        var engine = new Engine();
        var stack = engine.Evaluate("""
            function boom() {
                return Math.floor({ valueOf: function () { throw new Error("x"); } });
            }
            let captured = "";
            try { boom(); } catch (e) { captured = e.stack; }
            captured;
            """).AsString();

        stack.Should().Contain("at floor", "the built-in frame must survive; user valueOf can read it");
    }

    /// <summary>
    /// Same guard from the receiver side: a non-primitive receiver coerces via ToJsString/ToObject,
    /// which can run user code, so such calls must keep their frame and their exact semantics.
    /// </summary>
    [Test]
    public void ABoxedReceiverProducesTheSameResultAsAPrimitiveOne()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            function take(s) { return s.charCodeAt(1) + "|" + s.charAt(1) + "|" + s.substring(0, 2); }
            take("abc") === take(new String("abc"));
            """);

        result.AsBoolean().Should().BeTrue();
    }

    [Test]
    public void NonNumericArgumentsStillCoerceExactlyOnce()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            let calls = 0;
            const pos = { valueOf: function () { calls++; return 1; } };
            const c = "abc".charCodeAt(pos);
            c + "," + calls;
            """);

        result.AsString().Should().Be("98,1");
    }

    /// <summary>
    /// The frame invariant again, but at a <em>warmed</em> site — the state the lane's leaf branch is
    /// only ever reached from. <see cref="NonNumericArgumentsStillCoerceExactlyOnce"/> calls each
    /// built-in once, so the site never warms and the leaf branch is never taken. These four
    /// String.prototype methods take their arguments as plain <c>JsValue</c> and coerce them in the
    /// body; they claim Leaf under declared per-argument guards, and an object is exactly what those
    /// guards exist to turn away — it must keep the frame the user <c>valueOf</c> can observe.
    /// </summary>
    [TestCase("\"abc\".charCodeAt(p)", "charCodeAt")]
    [TestCase("\"abc\".charAt(p)", "charAt")]
    [TestCase("\"abc\".substring(p)", "substring")]
    [TestCase("\"abc\".substring(0, p)", "substring")]
    [TestCase("\"abc\".slice(p)", "slice")]
    [TestCase("\"abc\".slice(0, p)", "slice")]
    [TestCase("\"abc\".at(p)", "at")]
    [TestCase("\"abc\".substr(p)", "substr")]
    [TestCase("\"abc\".substr(0, p)", "substr")]
    [TestCase("\"abc\".indexOf(\"b\", p)", "indexOf")]
    [TestCase("\"abc\".startsWith(\"b\", p)", "startsWith")]
    [TestCase("\"abc\".endsWith(\"b\", p)", "endsWith")]
    [TestCase("\"abc\".includes(\"b\", p)", "includes")]
    [TestCase("isNaN(p)", "isNaN")]
    [TestCase("isFinite(p)", "isFinite")]
    [TestCase("parseInt(\"10\", p)", "parseInt")]
    [TestCase("Math.sqrt(p)", "sqrt")]
    [TestCase("Math.tan(p)", "tan")]
    [TestCase("Math.tanh(p)", "tanh")]
    [TestCase("Math.pow(p, 2)", "pow")]
    [TestCase("Math.pow(2, p)", "pow")]
    public void AWarmedSiteKeepsTheBuiltinFrameWhenAnArgumentCoercesThroughUserCode(string call, string builtin)
    {
        var engine = new Engine();
        var stack = engine.Evaluate($$"""
            function f(p) { return {{call}}; }
            f(1); f(1);
            let captured = "";
            try { f({ valueOf: function () { throw new Error("x"); } }); } catch (e) { captured = e.stack; }
            captured;
            """).AsString();

        stack.Should().Contain("at " + builtin, "the built-in frame must survive at a warmed site too");
    }

    /// <summary>
    /// The same invariant for the arguments these coerce with <c>ToString</c> rather than
    /// <c>ToNumber</c>, which the theory above cannot express: an object carrying only a throwing
    /// <c>valueOf</c> is coerced through <c>Object.prototype.toString</c> and never throws, so the
    /// thrower has to be the <c>toString</c>. Their first argument's guard is String, and a warmed
    /// site handed anything else must keep the frame the user code can read off <c>error.stack</c>.
    /// The warm-up value conforms, so each of these sites takes the frameless branch twice before the
    /// call that has to decline it.
    /// </summary>
    [TestCase("parseInt(p)", "parseInt")]
    [TestCase("parseInt(p, 16)", "parseInt")]
    [TestCase("parseFloat(p)", "parseFloat")]
    [TestCase("\"abc\".indexOf(p)", "indexOf")]
    [TestCase("\"abc\".indexOf(p, 0)", "indexOf")]
    [TestCase("\"abc\".startsWith(p)", "startsWith")]
    [TestCase("\"abc\".endsWith(p)", "endsWith")]
    [TestCase("\"abc\".includes(p)", "includes")]
    public void AWarmedSiteKeepsTheBuiltinFrameWhenTheStringArgumentCoercesThroughUserCode(string call, string builtin)
    {
        var engine = new Engine();
        var stack = engine.Evaluate($$"""
            function f(p) { return {{call}}; }
            f("1"); f("1");
            let captured = "";
            try { f({ toString: function () { throw new Error("x"); } }); } catch (e) { captured = e.stack; }
            captured;
            """).AsString();

        stack.Should().Contain("at " + builtin, "the built-in frame must survive at a warmed site too");
    }

    /// <summary>
    /// The other half of the elided frame: the frame push is also where <c>LimitRecursion</c> is
    /// charged. The recursion cycle here contains no interpreted frame at all — a user
    /// <c>valueOf</c> reached through a coercion is invoked directly, without one — so the built-in's
    /// own frame is the only thing bounding it. The two priming calls matter: a call site caches its
    /// callee only after a dispatch <em>returns</em>, so a site that first recurses into itself is
    /// still cold all the way down and never reaches the leaf branch.
    /// </summary>
    [Test]
    public void ARecursionThatOnlyPassesThroughABuiltinIsStillChargedTheRecursionLimit()
    {
        var engine = new Engine(options => options.Constraints.MaxRecursionDepth = 24);
        engine.Execute("""
            var depth = 0;
            var arg = 0;
            var o = { valueOf: function () { depth++; if (depth > 200) return 0; return "abc".charCodeAt(arg); } };
            o.valueOf(); o.valueOf();
            depth = 0; arg = o;
            """);

        try
        {
            engine.Execute("\"abc\".charCodeAt(o);");
        }
        catch (RecursionDepthOverflowException)
        {
            // expected: the recursion limit is what must stop this, not the 200-deep escape hatch
        }

        engine.Evaluate("depth").AsNumber().Should().BeLessThan(100,
            "the frame the leaf lane elides is also what charges LimitRecursion");
    }

    /// <summary>
    /// Absent-argument semantics for the four String.prototype methods whose numeric parameters the
    /// fast-call lane touches. An absent <c>end</c> means "to the end of the string", which is
    /// deliberately NOT the same as an explicit NaN — a difference that survives only while the
    /// undefined-ness of the argument is still observable in the body.
    /// </summary>
    [TestCase("\"abcdef\".substring(2)", "cdef")]
    [TestCase("\"abcdef\".substring(2, undefined)", "cdef")]
    [TestCase("\"abcdef\".substring(2, NaN)", "ab")]
    [TestCase("\"abcdef\".substring(undefined, 2)", "ab")]
    [TestCase("\"abcdef\".slice(2)", "cdef")]
    [TestCase("\"abcdef\".slice(2, undefined)", "cdef")]
    [TestCase("\"abcdef\".slice(2, NaN)", "")]
    [TestCase("\"abcdef\".slice(undefined, 2)", "ab")]
    [TestCase("String(\"abc\".charCodeAt())", "97")]
    [TestCase("String(\"abc\".charCodeAt(undefined))", "97")]
    [TestCase("String(\"abc\".charCodeAt(NaN))", "97")]
    [TestCase("\"abc\".charAt()", "a")]
    [TestCase("\"abc\".charAt(undefined)", "a")]
    [TestCase("\"abc\".charAt(NaN)", "a")]
    [TestCase("String(parseInt(\"0x10\"))", "16")]
    [TestCase("String(parseInt(\"0x10\", undefined))", "16")]
    [TestCase("String(parseInt(\"0x10\", NaN))", "16")]
    [TestCase("String(parseInt(\"10\", 2))", "2")]
    [TestCase("String(parseInt(\"10\", 1))", "NaN")]
    [TestCase("String(parseFloat(\"1.5e2x\"))", "150")]
    [TestCase("String(parseFloat(\"1.5\", 16))", "1.5")]
    public void AbsentNumericArgumentsKeepTheirSpecDefinedMeaning(string expression, string expected)
    {
        var engine = new Engine();

        // Once cold, once warm — the lane must not change the answer.
        engine.Evaluate($"function f() {{ return {expression}; }} f();").AsString().Should().Be(expected);
        engine.Evaluate($"function g() {{ return {expression}; }} g(); g();").AsString().Should().Be(expected);
    }

    /// <summary>
    /// Coercion order: the receiver's ToString runs before an argument's valueOf, per steps 2→3 of
    /// each of these methods. Only observable when both are objects.
    /// </summary>
    [TestCase("charCodeAt")]
    [TestCase("charAt")]
    [TestCase("substring")]
    public void TheReceiverIsCoercedBeforeTheArguments(string method)
    {
        var engine = new Engine();
        var order = engine.Evaluate($$"""
            const log = [];
            const receiver = { toString: function () { log.push("this"); return "abc"; } };
            const pos = { valueOf: function () { log.push("arg"); return 1; } };
            function f(r, p) { return String.prototype.{{method}}.call(r, p); }
            f("abc", 1); f("abc", 1);
            f(receiver, pos);
            log.join(",");
            """).AsString();

        order.Should().Be("this,arg");
    }

    /// <summary>
    /// The receiver-only String.prototype methods claim Leaf under a String receiver guard. A
    /// receiver that is anything else — a boxed String, an object with a user <c>toString</c> —
    /// must fail the guard and keep both its frame and its exact semantics, at a warmed site.
    /// </summary>
    [TestCase("trim")]
    [TestCase("trimStart")]
    [TestCase("trimEnd")]
    [TestCase("toUpperCase")]
    [TestCase("toLowerCase")]
    public void AReceiverGuardedLeafBuiltinStillFramesEveryOtherReceiver(string method)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            function f(r) { return r.{{method}}(); }
            const primitive = f("  aB  ");
            f("  aB  ");
            const boxed = f(new String("  aB  "));
            let stack = "";
            const host = { toString: function () { stack = new Error().stack; return "  aB  "; } };
            host.{{method}} = String.prototype.{{method}};
            const hosted = f(host);
            [primitive === boxed, primitive === hosted, stack.indexOf("at {{method}}") >= 0].join(",");
            """).AsString();

        result.Should().Be("true,true,true");
    }

    /// <summary>
    /// <c>FastCallGuard</c> spells every kind but <c>Date</c> as the <c>InternalTypes</c> bits that
    /// answer it, which is what lets a composed guard be decided by a single mask test. Nothing in
    /// the type system holds the two enums together, and a silent drift would not fail a guard — it
    /// would answer the wrong question — so the correspondence is pinned here.
    /// </summary>
    [Test]
    public void FastCallGuardValuesMatchInternalTypes()
    {
        ((InternalTypes) FastCallGuard.Number).Should().Be(InternalTypes.Number | InternalTypes.Integer);
        ((InternalTypes) FastCallGuard.String).Should().Be(InternalTypes.String);
        ((InternalTypes) FastCallGuard.Undefined).Should().Be(InternalTypes.Undefined);
        ((InternalTypes) FastCallGuard.Array).Should().Be(InternalTypes.Array);
        ((InternalTypes) FastCallGuard.Map).Should().Be(InternalTypes.Map);
        ((InternalTypes) FastCallGuard.Set).Should().Be(InternalTypes.Set);

        // Map and Set are distinct bits on purpose: one shared "keyed collection" bit would let
        // Map.prototype.get take the frameless lane with a Set receiver and raise its TypeError with
        // no frame. Nothing but the values above enforces that, so it is asserted rather than assumed.
        ((InternalTypes) (FastCallGuard.Map & FastCallGuard.Set)).Should().Be(InternalTypes.Empty);

        // Date is the one kind with no bit of its own, so it borrows one above every InternalTypes
        // flag; AnyValue, which the generator resolves away and no shape ever carries, borrows the
        // next one down. If a future flag reached either, every guard naming it would start matching
        // values carrying that flag instead of being answered the way it is meant to be — so both
        // borrowed bits are checked against the union of every flag the enum declares.
        var everyInternalType = InternalTypes.Empty;
        foreach (InternalTypes value in Enum.GetValues(typeof(InternalTypes)))
        {
            everyInternalType |= value;
        }

        (everyInternalType & (InternalTypes) FastCallGuard.Date).Should().Be(InternalTypes.Empty);
        (everyInternalType & (InternalTypes) FastCallGuard.AnyValue).Should().Be(InternalTypes.Empty);
        (FastCallGuard.AnyValue & FastCallGuard.Date).Should().Be(FastCallGuard.Any);
    }

    /// <summary>
    /// The <see cref="AWarmedSiteKeepsTheBuiltinFrameWhenAnArgumentCoercesThroughUserCode"/> invariant
    /// for the keyed collections, from the receiver side — the only side they have, since a Map key is
    /// hashed and compared and never coerced, which is exactly what lets their arguments go unguarded.
    /// <para>
    /// The wrong-brand receiver is <c>Object.create(X.prototype)</c> rather than a bare object so the
    /// site's callee stays the very same built-in and the site stays warm; a bare object would resolve
    /// no method at all and raise a different TypeError from a different place.
    /// </para>
    /// </summary>
    [TestCase("Map", "c.get(k)", "get")]
    [TestCase("Map", "c.has(k)", "has")]
    [TestCase("Map", "c.delete(k)", "delete")]
    [TestCase("Map", "c.set(k, 1)", "set")]
    [TestCase("Set", "c.has(k)", "has")]
    [TestCase("Set", "c.add(k)", "add")]
    [TestCase("Set", "c.delete(k)", "delete")]
    public void AWarmedKeyedCollectionSiteFramesAWrongBrandReceiver(string ctor, string call, string builtin)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            function f(c, k) { return {{call}}; }
            const live = new {{ctor}}();
            f(live, "a"); f(live, "a");
            let name = "";
            let stack = "";
            try { f(Object.create({{ctor}}.prototype), "a"); }
            catch (e) { name = e.constructor.name; stack = e.stack; }
            name + "," + (stack.indexOf("at {{builtin}}") >= 0);
            """).AsString();

        result.Should().Be("TypeError,true", "the brand TypeError must keep the frame the leaf lane elides");
    }

    /// <summary>
    /// Map and Set take one <c>InternalTypes</c> bit each, and this is why: a warmed
    /// <c>Map.prototype.get</c> site handed a Set — installed as an own property so the callee does not
    /// change — must fail the receiver guard, keep its frame and throw. A single shared
    /// "keyed collection" bit would let this exact call through frameless.
    /// </summary>
    [TestCase("Map", "Set", "get")]
    [TestCase("Map", "Set", "has")]
    [TestCase("Set", "Map", "add")]
    [TestCase("Set", "Map", "has")]
    public void AWarmedKeyedCollectionSiteFramesTheOtherCollection(string owner, string foreign, string builtin)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            function f(c) { return c.{{builtin}}("a"); }
            const live = new {{owner}}();
            f(live); f(live);
            const impostor = new {{foreign}}();
            impostor.{{builtin}} = {{owner}}.prototype.{{builtin}};
            let name = "";
            let stack = "";
            try { f(impostor); } catch (e) { name = e.constructor.name; stack = e.stack; }
            name + "," + (stack.indexOf("at {{builtin}}") >= 0);
            """).AsString();

        result.Should().Be("TypeError,true");
    }

    /// <summary>
    /// <c>LeafArg0 = AnyValue</c> is a claim about every key a Map or Set can be handed, so every kind
    /// of key is asserted to answer the same warm as cold — objects above all, which are the keys a Map
    /// exists for and the ones a partial guard would have sent back to the framed path.
    /// </summary>
    [Test]
    public void KeyedCollectionLookupsAgreeWarmAndColdForEveryKindOfKey()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            function get(c, k) { return c.get(k); }
            function has(c, k) { return c.has(k); }
            const obj = {};
            const sym = Symbol("s");
            const fn = function () {};
            const m = new Map();
            const keys = [obj, sym, fn, "s", 1, 1.5, 10n, true, null, undefined, NaN, -0];
            for (let i = 0; i < keys.length; i++) { m.set(keys[i], i); }

            // Each entry is the label of a check that FAILED, so a red run names the key kind.
            const bad = [];
            for (let i = 0; i < keys.length; i++) {
                const cold = get(m, keys[i]);
                get(m, keys[i]);
                const warm = get(m, keys[i]);
                if (!(cold === i && warm === i && has(m, keys[i]))) { bad.push(String(typeof keys[i]) + "#" + i); }
            }
            // NaN is SameValueZero-equal to itself and -0 is canonicalized to +0, both warm and cold.
            if (get(m, NaN) !== 10) { bad.push("nan"); }
            if (get(m, 0) !== 11) { bad.push("negative-zero"); }
            if (!has(m, 0)) { bad.push("has-zero"); }
            if (has(m, {})) { bad.push("absent-object"); }
            bad.join(",");
            """).AsString();

        result.Should().BeEmpty();
    }

    /// <summary>
    /// The mutating half. Frame elision drops the recursion charge and the stack a JavaScript error
    /// would report, and nothing else — so an entry written through the frameless lane has to be as
    /// visible to <c>size</c>, to <c>forEach</c> and to a live iterator as one written through the
    /// framed path. Each pair below performs its mutation at a warmed site and reads the result back
    /// through a channel that does not go through the lane at all.
    /// </summary>
    [Test]
    public void MutationsThroughTheFramelessLaneStayVisibleToIterationAndSize()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            // One function per (collection, method) so every site stays monomorphic and warm — a
            // shared `drop` would re-cache its callee when handed the other collection and the
            // frameless branch would never be reached from the second half of this test.
            function put(c, k, v) { return c.set(k, v); }
            function add(c, v) { return c.add(v); }
            function drop(c, k) { return c.delete(k); }
            function undo(c, v) { return c.delete(v); }

            const m = new Map();
            // Warm each site before the entries that matter, so the writes below take the leaf branch.
            put(m, "warm", 0); put(m, "warm", 0);
            drop(m, "warm"); drop(m, "warm");
            for (let i = 0; i < 5; i++) { put(m, "k" + i, i); }
            const seen = [];
            m.forEach(function (v, k) { seen.push(k + "=" + v); });
            const chained = put(m, "x", 9) === m;

            // A live iterator must observe an append made through the lane while it is running.
            const it = m.keys();
            it.next();
            put(m, "late", 1);
            let tail = 0;
            while (!it.next().done) { tail++; }

            const s = new Set();
            add(s, 0); add(s, 0);
            for (let i = 1; i < 5; i++) { add(s, i); }
            undo(s, 99); undo(s, 99);
            const dropped = undo(s, 2) && !undo(s, 2);
            const spread = [...s].join("");

            [m.size, seen.join("|"), chained, tail, s.size, dropped, spread].join(",");
            """).AsString();

        // 5 "k" entries + "x" + "late"; the iterator started after "k0" and must still reach "late".
        result.Should().Be("7,k0=0|k1=1|k2=2|k3=3|k4=4,true,6,4,true,0134");
    }

    /// <summary>
    /// The brand bit is set by the <c>JsMap</c>/<c>JsSet</c> constructor, which is the one every
    /// instance reaches — including the <c>OrdinaryCreateFromConstructor</c> path a subclass takes. A
    /// subclass instance at a warmed site is exactly the case that should stay fast, so it must also
    /// answer identically; an overriding subclass must not.
    /// </summary>
    [Test]
    public void SubclassInstancesKeepTheBuiltinsAnswerAtAWarmedSite()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            class MyMap extends Map {}
            class Shouty extends Map { get(k) { return "!" + super.get(k); } }
            function f(c, k) { return c.get(k); }
            const plain = new Map([["a", 1]]);
            f(plain, "a"); f(plain, "a");
            const sub = new MyMap([["a", 2]]);
            const loud = new Shouty([["a", 3]]);
            [f(sub, "a"), f(sub, "a"), f(loud, "a"), sub instanceof MyMap, sub.size].join(",");
            """).AsString();

        result.Should().Be("2,2,!3,true,1");
    }

    private static FastCallShape ShapeOf(Engine engine, string expression, int argumentCount)
        => ((Function) engine.Evaluate(expression)).GetFastCallShape(argumentCount);

    /// <summary>
    /// A guard-passing call is, by construction, unable to report that its frame was elided: the
    /// built-ins annotated <c>Leaf</c> run no user code and raise no error, so there is nothing left
    /// inside the frameless window for a script to observe. The claims are therefore pinned where
    /// they are decided — the shape the call site reads, and the per-call guard test it runs against
    /// the values it is about to pass — with a conforming set that must take the branch and a
    /// non-conforming one that must not. The behaviour on both sides is pinned by the theories
    /// around this one; what this adds is that the branch exists and admits what it says it does.
    /// </summary>
    [Test]
    public void TheDeclaredGuardsAdmitExactlyTheValuesTheirBodiesAreLeafFor()
    {
        var engine = new Engine();

        JsValue str = new JsString("abc");
        JsValue num = JsNumber.Create(1);
        var undefined = JsValue.Undefined;
        var coercible = engine.Evaluate("({ valueOf: function () { return 1; }, toString: function () { return \"1\"; } })");
        var array = engine.Evaluate("[]");
        var symbol = engine.Evaluate("Symbol()");

        // Number's four predicates inspect the argument and never coerce it, so their guard is the
        // one that names every value: no argument at all can reach user code through them.
        foreach (var predicate in new[] { "isFinite", "isInteger", "isNaN", "isSafeInteger" })
        {
            var shape = ShapeOf(engine, "Number." + predicate, 1);
            shape.Leaf.Should().BeTrue("Number.{0} is leaf", predicate);
            shape.IsLeafFor(undefined, num, undefined).Should().BeTrue();
            shape.IsLeafFor(undefined, coercible, undefined).Should().BeTrue("Number.{0} never coerces", predicate);
            shape.IsLeafFor(undefined, symbol, undefined).Should().BeTrue();
        }

        // The global pair is a single ToNumber, which is a no-op for a number, a parse for a string
        // and NaN for undefined — and user code or a TypeError for everything else.
        foreach (var global in new[] { "isNaN", "isFinite" })
        {
            var shape = ShapeOf(engine, global, 1);
            shape.Leaf.Should().BeTrue("{0} is leaf", global);
            shape.IsLeafFor(undefined, num, undefined).Should().BeTrue();
            shape.IsLeafFor(undefined, str, undefined).Should().BeTrue();
            shape.IsLeafFor(undefined, undefined, undefined).Should().BeTrue();
            shape.IsLeafFor(undefined, coercible, undefined).Should().BeFalse("an object's valueOf is user code");
            shape.IsLeafFor(undefined, symbol, undefined).Should().BeFalse("ToNumber of a Symbol is a TypeError");
        }

        // The search-string family: a string receiver, a string needle, a numeric or absent position.
        foreach (var method in new[] { "indexOf", "startsWith", "endsWith", "includes" })
        {
            var shape = ShapeOf(engine, "String.prototype." + method, 2);
            shape.Leaf.Should().BeTrue("String.prototype.{0} is leaf", method);
            shape.IsLeafFor(str, str, num).Should().BeTrue();
            shape.IsLeafFor(str, str, undefined).Should().BeTrue();
            shape.IsLeafFor(str, num, undefined).Should().BeFalse("only a string needle makes ToString a no-op");
            shape.IsLeafFor(str, coercible, undefined).Should().BeFalse();
            shape.IsLeafFor(str, str, coercible).Should().BeFalse();
            shape.IsLeafFor(coercible, str, num).Should().BeFalse("a hosted receiver coerces through user code");
        }

        // The index family, which takes numbers where the family above takes a string.
        foreach (var method in new[] { "at", "substr" })
        {
            var shape = ShapeOf(engine, "String.prototype." + method, 2);
            shape.Leaf.Should().BeTrue("String.prototype.{0} is leaf", method);
            shape.IsLeafFor(str, num, undefined).Should().BeTrue();
            shape.IsLeafFor(str, undefined, undefined).Should().BeTrue();
            shape.IsLeafFor(str, coercible, undefined).Should().BeFalse();
            shape.IsLeafFor(coercible, num, undefined).Should().BeFalse();
        }

        // Array.isArray is leaf only where the answer is yes: an ArrayInstance settles it outright,
        // and everything else — a revoked Proxy above all — is left to the framed path.
        var isArray = ShapeOf(engine, "Array.isArray", 1);
        isArray.Leaf.Should().BeTrue();
        isArray.IsLeafFor(undefined, array, undefined).Should().BeTrue();
        isArray.IsLeafFor(undefined, coercible, undefined).Should().BeFalse();
        isArray.IsLeafFor(undefined, str, undefined).Should().BeFalse();
    }

    /// <summary>
    /// Each newly leaf built-in, called at a warmed site with arguments its guard admits — the state
    /// and the values the frameless branch is reachable from. Every row is asserted cold as well, so
    /// the lane cannot change an answer, and in a Debug build the leaf audit brackets each of these
    /// calls: a body that reached user code or raised a JavaScript error frameless would fail here
    /// before the value ever got compared.
    /// </summary>
    [TestCase("\"abcdef\".indexOf(\"cd\")", "2")]
    [TestCase("\"abcdef\".indexOf(\"cd\", 3)", "-1")]
    [TestCase("\"abcdef\".indexOf(\"\", 99)", "6")]
    [TestCase("\"abcdef\".startsWith(\"ab\")", "true")]
    [TestCase("\"abcdef\".startsWith(\"cd\", 2)", "true")]
    [TestCase("\"abcdef\".startsWith(\"cd\", -1)", "false")]
    [TestCase("\"abcdef\".endsWith(\"ef\")", "true")]
    [TestCase("\"abcdef\".endsWith(\"cd\", 4)", "true")]
    [TestCase("\"abcdef\".endsWith(\"ef\", 99)", "true")]
    [TestCase("\"abcdef\".includes(\"cd\")", "true")]
    [TestCase("\"abcdef\".includes(\"cd\", 3)", "false")]
    [TestCase("\"abcdef\".includes(\"cd\", 1e10)", "false")]
    [TestCase("\"abcdef\".at(1)", "b")]
    [TestCase("\"abcdef\".at(-1)", "f")]
    [TestCase("\"abcdef\".at()", "a")]
    [TestCase("\"abcdef\".at(99)", "undefined")]
    [TestCase("\"abcdef\".substr(1, 2)", "bc")]
    [TestCase("\"abcdef\".substr(-2)", "ef")]
    [TestCase("\"abcdef\".substr(2)", "cdef")]
    [TestCase("Number.isFinite(1)", "true")]
    [TestCase("Number.isFinite(Infinity)", "false")]
    [TestCase("Number.isFinite(\"1\")", "false")]
    [TestCase("Number.isInteger(1.5)", "false")]
    [TestCase("Number.isInteger(2)", "true")]
    [TestCase("Number.isNaN(NaN)", "true")]
    [TestCase("Number.isNaN(\"NaN\")", "false")]
    [TestCase("Number.isSafeInteger(9007199254740992)", "false")]
    [TestCase("Number.isSafeInteger(9007199254740991)", "true")]
    [TestCase("isNaN(NaN)", "true")]
    [TestCase("isNaN(\"12\")", "false")]
    [TestCase("isNaN(\"nope\")", "true")]
    [TestCase("isNaN()", "true")]
    [TestCase("isFinite(\"12\")", "true")]
    [TestCase("isFinite(\"1e400\")", "false")]
    [TestCase("isFinite()", "false")]
    [TestCase("Array.isArray([])", "true")]
    [TestCase("Array.isArray(\"[]\")", "false")]
    public void ANewlyLeafBuiltinGivesTheSameAnswerWarmAsCold(string expression, string expected)
    {
        var engine = new Engine();

        engine.Evaluate($"function f() {{ return String({expression}); }} f();").AsString().Should().Be(expected);
        engine.Evaluate($"function g() {{ return String({expression}); }} g(); g(); g();").AsString().Should().Be(expected);
    }

    /// <summary>
    /// What <c>FastCallGuard.AnyValue</c> claims about <c>Number</c>'s four predicates, stated as
    /// behaviour: they inspect the argument and never coerce it, so no value a call site can pass
    /// reaches user code — which is why they take the frameless branch for every argument, an object
    /// included. A body that started coercing would show up here as a <c>valueOf</c> that ran, and in
    /// a Debug build would have tripped the leaf audit first.
    /// </summary>
    [Test]
    public void TheNumberPredicatesAnswerAnObjectWithoutCoercingIt()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            let calls = 0;
            const o = { valueOf: function () { calls++; return 1; }, toString: function () { calls++; return "1"; } };
            function f(p) { return [Number.isFinite(p), Number.isInteger(p), Number.isNaN(p), Number.isSafeInteger(p)].join(","); }
            f(1); f(1);
            f(o) + "|" + calls;
            """).AsString();

        result.Should().Be("false,false,false,false|0");
    }

    /// <summary>
    /// <c>Array.isArray</c> is leaf for one shape of argument: one of the engine's own arrays, which
    /// carries <c>InternalTypes.Array</c> and answers the question without consulting anything. The
    /// argument its guard exists to turn away is a revoked Proxy, whose TypeError needs the frame —
    /// and the site is warmed on the leaf branch first, so the declining call is made from the state
    /// the lane has to get right.
    /// </summary>
    [Test]
    public void IsArrayKeepsItsFrameForTheRevokedProxyItsGuardTurnsAway()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            function f(v) { return Array.isArray(v); }
            const warm = [f([]), f([]), f([])].join(",");
            const r = Proxy.revocable([], {});
            r.revoke();
            let name = "";
            let stack = "";
            try { f(r.proxy); } catch (e) { name = e.constructor.name; stack = e.stack; }
            [warm, f({}), name, stack.indexOf("at isArray") >= 0].join("|");
            """).AsString();

        result.Should().Be("true,true,true|false|TypeError|true");
    }

    /// <summary>
    /// A declared argument guard is a claim about values, not about the method, so the receiver guard
    /// still has to hold independently: a boxed or hosted receiver coerces through user code and must
    /// stay framed even when the argument is a plain number that satisfies its own guard.
    /// </summary>
    [TestCase("charCodeAt", "1")]
    [TestCase("charAt", "1")]
    [TestCase("substring", "0, 2")]
    [TestCase("slice", "0, 2")]
    public void ADeclaredArgumentGuardDoesNotExcuseTheReceiverGuard(string method, string args)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            function f(r) { return r.{{method}}({{args}}); }
            const primitive = f("abc");
            f("abc");
            const boxed = f(new String("abc"));
            let stack = "";
            const host = { toString: function () { stack = new Error().stack; return "abc"; } };
            host.{{method}} = String.prototype.{{method}};
            const hosted = f(host);
            [primitive === boxed, primitive === hosted, stack.indexOf("at {{method}}") >= 0].join(",");
            """).AsString();

        result.Should().Be("true,true,true");
    }

    /// <summary>
    /// The declared guards name numbers and <c>undefined</c>. Every other primitive — a string, a
    /// boolean, null, a symbol — fails them and must take the framed path with unchanged semantics,
    /// including the TypeError a symbol argument raises, which the frameless lane must never carry.
    /// </summary>
    [TestCase("\"abcdef\".substring(\"2\")", "cdef")]
    [TestCase("\"abcdef\".substring(true, \"3\")", "bc")]
    [TestCase("\"abcdef\".slice(null, \"3\")", "abc")]
    [TestCase("String(\"abc\".charCodeAt(\"1\"))", "98")]
    [TestCase("\"abc\".charAt(false)", "a")]
    public void NonConformingPrimitiveArgumentsKeepTheirSemanticsAtAWarmedSite(string expression, string expected)
    {
        var engine = new Engine();

        engine.Evaluate($"function f() {{ return {expression}; }} f();").AsString().Should().Be(expected);
        engine.Evaluate($"function g() {{ return {expression}; }} g(); g(); g();").AsString().Should().Be(expected);
    }

    [TestCase("\"abc\".substring(p)")]
    [TestCase("\"abc\".slice(0, p)")]
    [TestCase("\"abc\".charCodeAt(p)")]
    [TestCase("\"abc\".charAt(p)")]
    [TestCase("\"abc\".at(p)")]
    [TestCase("\"abc\".substr(p)")]
    [TestCase("\"abc\".indexOf(p)")]
    [TestCase("\"abc\".startsWith(p)")]
    [TestCase("\"abc\".includes(\"b\", p)")]
    [TestCase("isNaN(p)")]
    [TestCase("isFinite(p)")]
    public void ASymbolArgumentStillRaisesACatchableTypeErrorAtAWarmedSite(string call)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            function f(p) { return {{call}}; }
            f(1); f(1);
            let name = "";
            try { f(Symbol()); } catch (e) { name = e.constructor.name; }
            name;
            """).AsString();

        result.Should().Be("TypeError");
    }

    /// <summary>
    /// The variadic lane's whole point: the span it hands the built-in is sized to the call site's
    /// arity, so an omitted argument is absent rather than an <c>undefined</c> element. Every row
    /// here would change answer if the two argument registers were passed through padded, and each
    /// is asserted cold and warm because only the warm run reaches the lane.
    /// </summary>
    [TestCase("Math.max()", "-Infinity")]
    [TestCase("Math.max(undefined)", "NaN")]
    [TestCase("Math.max(1)", "1")]
    [TestCase("Math.max(1, 2)", "2")]
    [TestCase("Math.max(1, 2, 3)", "3")]
    [TestCase("Math.min()", "Infinity")]
    [TestCase("Math.min(undefined)", "NaN")]
    [TestCase("Math.min(4, 2)", "2")]
    [TestCase("Math.hypot()", "0")]
    [TestCase("Math.hypot(3, 4)", "5")]
    [TestCase("[].push()", "0")]
    [TestCase("[].push(undefined)", "1")]
    [TestCase("[].push(1, 2)", "2")]
    [TestCase("[].push(1, 2, 3)", "3")]
    [TestCase("\"a\".concat()", "a")]
    [TestCase("\"a\".concat(undefined)", "aundefined")]
    [TestCase("\"a\".concat(\"b\", \"c\")", "abc")]
    public void AVariadicBuiltinSeesTheSitesRealArity(string expression, string expected)
    {
        var engine = new Engine();

        engine.Evaluate($"function f() {{ return String({expression}); }} f();").AsString().Should().Be(expected);
        engine.Evaluate($"function g() {{ return String({expression}); }} g(); g(); g();").AsString().Should().Be(expected);
    }

    /// <summary>
    /// A spread makes the arity dynamic, which is precisely what the lane cannot serve, so such a
    /// site must never take it — and must keep giving the right answer.
    /// </summary>
    [Test]
    public void ASpreadArgumentListStaysOffTheVariadicLane()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            function f(xs) { return Math.max(...xs); }
            const out = [f([1, 2]), f([5, 3, 9]), f([])];
            const a = [];
            function g(xs) { return a.push(...xs); }
            out.push(g([1, 2]), g([3]), a.length);
            out.join(",");
            """).AsString();

        result.Should().Be("2,9,-Infinity,2,3,3");
    }

    /// <summary>
    /// <c>Math.max</c> is leaf only under the Number guard its <c>[Rest, ToNumber]</c> tail derives.
    /// An object element coerces through user <c>valueOf</c>, so the frame that code can read in
    /// <c>error.stack</c> must survive — at a warmed site, which is the only place the leaf branch
    /// is reachable from.
    /// </summary>
    [TestCase("Math.max(1, p)", "max")]
    [TestCase("Math.min(p, 1)", "min")]
    [TestCase("Math.hypot(p)", "hypot")]
    public void AWarmedVariadicSiteKeepsTheBuiltinFrameWhenAnElementCoercesThroughUserCode(string call, string builtin)
    {
        var engine = new Engine();
        var stack = engine.Evaluate($$"""
            function f(p) { return {{call}}; }
            f(1); f(1);
            let captured = "";
            try { f({ valueOf: function () { throw new Error("x"); } }); } catch (e) { captured = e.stack; }
            captured;
            """).AsString();

        stack.Should().Contain("at " + builtin, "the built-in frame must survive at a warmed variadic site too");
    }

    /// <summary>
    /// <c>Math.pow</c>, <c>sqrt</c>, <c>tan</c> and <c>tanh</c> at a warmed site. The values are the
    /// edges where a shortcut can differ from the specification: signed zeros, NaN, infinities, a
    /// base of one, subnormal and very large operands, and omitted arguments. The exponent rows follow
    /// https://tc39.es/ecma262/#sec-numeric-types-number-exponentiate step by step. The site's first
    /// evaluation dispatches generically and arms the lane, so every row is asserted for every pass.
    /// </summary>
    [TestCase("Math.pow(a, b)", "1, Infinity", "NaN")]
    [TestCase("Math.pow(a, b)", "1, -Infinity", "NaN")]
    [TestCase("Math.pow(a, b)", "1, NaN", "NaN")]
    [TestCase("Math.pow(a, b)", "NaN, 0", "1")]
    [TestCase("Math.pow(a, b)", "NaN, 2", "NaN")]
    [TestCase("Math.pow(a, b)", "2, -0", "1")]
    [TestCase("Math.pow(a, b)", "-0, -3", "-Infinity")]
    [TestCase("Math.pow(a, b)", "-0, 3", "-0")]
    [TestCase("Math.pow(a, b)", "0, -1", "Infinity")]
    [TestCase("Math.pow(a, b)", "0, 0.5", "0")]
    [TestCase("Math.pow(a, b)", "-2, 3", "-8")]
    [TestCase("Math.pow(a, b)", "-2, 0.5", "NaN")]
    [TestCase("Math.pow(a, b)", "Infinity, -1", "0")]
    [TestCase("Math.pow(a, b)", "Infinity, 2", "Infinity")]
    [TestCase("Math.pow(a, b)", "1, 5", "1")]
    [TestCase("Math.pow(a, b)", "0.5, 2", "0.25")]
    [TestCase("Math.pow(a, b)", "4, -0.5", "0.5")]
    [TestCase("Math.pow(a, b)", "2, 0.5", "1.4142135623730951")]
    [TestCase("Math.pow(a, b)", "3000000000, 2", "9000000000000000000")]
    [TestCase("Math.pow(a, b)", "1e300, 2", "Infinity")]
    [TestCase("Math.pow(a, b)", "2, 1e10", "Infinity")]
    [TestCase("Math.pow(a, b)", "0.5, 1e10", "0")]
    [TestCase("Math.pow(a, b)", "Number.MIN_VALUE, 1", "5e-324")]
    [TestCase("Math.pow(a, b)", "Number.MIN_VALUE, -1", "Infinity")]
    [TestCase("Math.sqrt(a)", "4", "2")]
    [TestCase("Math.sqrt(a)", "-0", "-0")]
    [TestCase("Math.sqrt(a)", "0", "0")]
    [TestCase("Math.sqrt(a)", "-1", "NaN")]
    [TestCase("Math.sqrt(a)", "Infinity", "Infinity")]
    [TestCase("Math.tan(a)", "-0", "-0")]
    [TestCase("Math.tan(a)", "0", "0")]
    [TestCase("Math.tan(a)", "Infinity", "NaN")]
    [TestCase("Math.tan(a)", "NaN", "NaN")]
    [TestCase("Math.tanh(a)", "-0", "-0")]
    [TestCase("Math.tanh(a)", "0", "0")]
    [TestCase("Math.tanh(a)", "Infinity", "1")]
    [TestCase("Math.tanh(a)", "-Infinity", "-1")]
    [TestCase("Math.tanh(a)", "NaN", "NaN")]
    [TestCase("Math.pow()", "", "NaN")]
    [TestCase("Math.pow(a)", "2", "NaN")]
    [TestCase("Math.sqrt()", "", "NaN")]
    [TestCase("Math.tan()", "", "NaN")]
    [TestCase("Math.tanh()", "", "NaN")]
    [TestCase("Math.pow(a, b, c)", "2, 3, 4", "8")]
    [TestCase("Math.sqrt(a, b)", "9, 4", "3")]
    public void AWarmedMathSiteGivesTheSpecifiedResult(string call, string arguments, string expected)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            function f(a, b, c) { return {{call}}; }
            const results = [];
            for (let i = 0; i < 4; i++) {
                const v = f({{arguments}});
                results.push(Object.is(v, -0) ? "-0" : String(v));
            }
            results.join();
            """).AsString();

        result.Should().Be(string.Join(",", expected, expected, expected, expected));
    }

    /// <summary>
    /// An object argument turns the frameless branch down at a site already warmed with numbers:
    /// its <c>valueOf</c> runs once per call, base before exponent, and a throw stops the coercion
    /// of what follows it (https://tc39.es/ecma262/#sec-numeric-types-number-exponentiate is only
    /// reached once both operands are Numbers).
    /// </summary>
    [Test]
    public void AWarmedMathSiteCoercesEachObjectArgumentOnceAndInOrder()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            const log = [];
            const arg = (name, value) => ({ valueOf: function () { log.push(name); return value; } });
            const boom = { valueOf: function () { log.push("boom"); throw new RangeError("boom"); } };
            function pow(a, b) { return Math.pow(a, b); }
            function sqrt(a) { return Math.sqrt(a); }
            function tan(a) { return Math.tan(a); }
            function tanh(a) { return Math.tanh(a); }
            for (let i = 0; i < 3; i++) { pow(2, 3); sqrt(4); tan(0); tanh(0); }

            const out = [];
            out.push(pow(arg("base", 2), arg("exponent", 3)));
            out.push(sqrt(arg("sqrt", 16)));
            out.push(tan(arg("tan", 0)));
            out.push(tanh(arg("tanh", 0)));
            for (const call of [() => pow(boom, arg("unreached", 1)), () => sqrt(boom), () => tan(boom), () => tanh(boom)]) {
                try { call(); out.push("returned"); } catch (e) { out.push(e.constructor.name); }
            }
            out.join() + "|" + log.join();
            """).AsString();

        result.Should().Be("8,4,0,0,RangeError,RangeError,RangeError,RangeError|base,exponent,sqrt,tan,tanh,boom,boom,boom,boom");
    }

    [TestCase("pow", "3, 2", "9")]
    [TestCase("sqrt", "9", "3")]
    [TestCase("tan", "0", "0")]
    [TestCase("tanh", "0", "0")]
    public void ReassigningAMathBuiltinIsObservedByAWarmedSite(string name, string arguments, string expected)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            function f() { return Math.{{name}}({{arguments}}); }
            const original = Math.{{name}};
            const out = [f(), f(), f()];
            Math.{{name}} = function () { return "patched"; };
            out.push(f(), f());
            Math.{{name}} = original;
            out.push(f(), f());
            out.join();
            """).AsString();

        result.Should().Be(string.Join(",", expected, expected, expected, "patched", "patched", expected, expected));
    }

    /// <summary>
    /// The <c>**</c> operator has its own implementation of
    /// https://tc39.es/ecma262/#sec-numeric-types-number-exponentiate and never enters
    /// <c>Math.pow</c>; these are the rows both must agree on.
    /// </summary>
    [TestCase("1, Infinity", "NaN")]
    [TestCase("1, NaN", "NaN")]
    [TestCase("NaN, 0", "1")]
    [TestCase("-0, -3", "-Infinity")]
    [TestCase("-0, 3", "-0")]
    [TestCase("Infinity, -1", "0")]
    [TestCase("-2, 3", "-8")]
    [TestCase("0.5, 2", "0.25")]
    [TestCase("4, -0.5", "0.5")]
    [TestCase("2, 0.5", "1.4142135623730951")]
    public void TheExponentOperatorAgreesWithMathPow(string arguments, string expected)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            const show = v => Object.is(v, -0) ? "-0" : String(v);
            function f(a, b) {
                let compound = a;
                compound **= b;
                return [show(a ** b), show(compound), show(Math.pow(a, b))].join();
            }
            const results = [];
            for (let i = 0; i < 3; i++) {
                results.push(f({{arguments}}));
            }
            results.join();
            """).AsString();

        result.Should().Be(string.Join(",", Enumerable.Repeat(expected, 9)));
    }

    /// <summary>
    /// A suspendable frame declines the lane, so the same calls inside a generator and an async
    /// function stay on the generic path while their arguments suspend.
    /// </summary>
    [Test]
    public void MathCallsWhoseArgumentsSuspendGiveTheSameResultInGeneratorsAndAsyncFunctions()
    {
        var engine = new Engine();
        engine.Execute("""
            function* g() { return Math.pow(yield 1, yield 2) + Math.sqrt(yield 3); }
            async function a() { return Math.pow(await 2, await 10) + Math.sqrt(await 16); }
            var generated = [];
            var awaited = [];
            for (let i = 0; i < 3; i++) {
                const it = g();
                it.next(); it.next(2); it.next(10);
                generated.push(it.next(16).value);
                a().then(v => awaited.push(v));
            }
            """);

        engine.Evaluate("generated.join()").AsString().Should().Be("1028,1028,1028");
        engine.Evaluate("awaited.join()").AsString().Should().Be("1028,1028,1028");
    }

    /// <summary>
    /// The shape itself, which no script can observe: a guard-passing call runs no user code and
    /// raises no error, so only the verdict the call site reads shows that the lane is taken.
    /// </summary>
    [TestCase("pow", 2)]
    [TestCase("sqrt", 1)]
    [TestCase("tan", 1)]
    [TestCase("tanh", 1)]
    public void ANumericMathBuiltinIsLeafForNumbersAlone(string name, int arity)
    {
        var engine = new Engine();
        var integer = JsNumber.Create(2);
        var fraction = JsNumber.Create(0.5);
        var undefined = JsValue.Undefined;
        var coercible = engine.Evaluate("({ valueOf: function () { return 1; } })");
        var symbol = engine.Evaluate("Symbol()");
        var second = arity == 2 ? (JsValue) fraction : undefined;

        var shape = ShapeOf(engine, "Math." + name, arity);

        shape.Supported.Should().BeTrue();
        shape.Leaf.Should().BeTrue();
        shape.IsLeafFor(undefined, integer, second).Should().BeTrue();
        shape.IsLeafFor(undefined, fraction, second).Should().BeTrue();
        shape.IsLeafFor(undefined, coercible, second).Should().BeFalse("an object's valueOf is user code");
        shape.IsLeafFor(undefined, symbol, second).Should().BeFalse("ToNumber of a Symbol is a TypeError");
        shape.IsLeafFor(undefined, new JsString("1"), second).Should().BeFalse("only a Number makes ToNumber a no-op");
        shape.IsLeafFor(undefined, undefined, second).Should().BeFalse("an omitted argument keeps the frame");

        if (arity == 2)
        {
            shape.IsLeafFor(undefined, integer, coercible).Should().BeFalse("the exponent is coerced too");
            shape.IsLeafFor(undefined, integer, undefined).Should().BeFalse();
        }
    }

    /// <summary>
    /// <c>push</c> takes the lane but never its leaf branch: the generic path drives <c>[[Set]]</c> on
    /// an arbitrary array-like, so a setter or a proxy trap is user code that needs the frame — and
    /// its exceptions must stay catchable.
    /// </summary>
    [Test]
    public void PushKeepsItsFrameAndItsSemanticsForExoticReceivers()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            const log = [];
            // The callee has to be `o.push` for the site to reach the lane at all, so every receiver
            // below carries the very same function object and the site stays monomorphic and warm.
            function f(o, v) { return o.push(v); }
            const warm = [];
            f(warm, 1); f(warm, 2);

            const target = { length: 0, push: Array.prototype.push };
            const proxied = new Proxy(target, {
                set: function (t, k, v) { log.push(k); t[k] = v; return true; },
            });
            const viaProxy = f(proxied, "x");

            let stack = "";
            const withSetter = { length: 0, push: Array.prototype.push };
            Object.defineProperty(withSetter, "0", { set: function () { stack = new Error().stack; } });
            f(withSetter, "y");

            let frozen = "";
            const sealed = Object.freeze({ length: 0, push: Array.prototype.push });
            try { f(sealed, "z"); } catch (e) { frozen = e.constructor.name; }

            [warm.length, viaProxy, log.join("+"), stack.indexOf("at push") >= 0, frozen].join(",");
            """).AsString();

        result.Should().Be("2,1,0+length,true,TypeError");
    }

    /// <summary>
    /// Sanity for the annotation sweep: each newly lane-eligible built-in must give the same answer
    /// warm as cold, including the receiver TypeError its brand check raises.
    /// </summary>
    [Test]
    public void NewlyLaneEligibleBuiltinsAgreeWarmAndCold()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            const out = [];
            function run(f, a, b) {
                const cold = f(a, b);
                f(a, b);
                return f(a, b) === cold ? cold : "DRIFT";
            }
            const m = new Map();
            out.push(run(function (k, v) { m.set(k, v); return m.get(k); }, "k", 7));
            const s = new Set([1, 2]);
            out.push(run(function (v) { return s.has(v); }, 1));
            out.push(run(function (v) { return new Set([1, 2]).delete(v); }, 2));
            out.push(run(function (v) { return [1, 2, 3].reverse().join(""); }));
            out.push(run(function (v) { return [1, 2, 3].toReversed().join(""); }));
            out.push(run(function (v) { return [1, 2, 3].shift(); }));
            out.push(run(function (v) { return (1.23456).toFixed(v); }, 2));
            out.push(run(function (v) { return Math.trunc(v); }, -4.7));
            out.push(run(function (v) { return /a(b)/.test(v); }, "cab"));
            out.push(run(function (v) { return ({ x: 1 }).hasOwnProperty(v); }, "x"));
            out.push(run(function (v) { return isNaN(v); }, "nope"));
            out.push(run(function (v) { return isFinite(v); }, "12"));
            out.push(run(function (v) { return typeof Date.now(); }));
            let brand = "";
            try { const g = Map.prototype.get; g({}, 1); g({}, 1); } catch (e) { brand = e.constructor.name; }
            out.push(brand);
            out.join("|");
            """).AsString();

        result.Should().Be("7|true|true|321|321|1|1.23|-4|true|true|true|true|number|TypeError");
    }

    /// <summary>
    /// The audit every migration from a raw <c>JsCallArguments</c> body to positional parameters has to
    /// pass: the lane pads its argument registers with <c>Undefined</c>, so an absent argument and an
    /// explicit <c>undefined</c> become indistinguishable inside the body. Each pair below must therefore
    /// already agree — and each is checked cold as well as warm, since only the warm call takes the lane.
    /// </summary>
    [TestCase("\"abcdef\".includes(\"cd\")", "true")]
    [TestCase("\"abcdef\".includes(\"cd\", undefined)", "true")]
    [TestCase("\"abcdef\".includes(\"cd\", 3)", "false")]
    [TestCase("\"abcdef\".endsWith(\"ef\")", "true")]
    [TestCase("\"abcdef\".endsWith(\"ef\", undefined)", "true")]
    [TestCase("\"abcdef\".endsWith(\"cd\", 4)", "true")]
    [TestCase("String([1,2,3].indexOf(2))", "1")]
    [TestCase("String([1,2,3].indexOf(2, undefined))", "1")]
    [TestCase("String([1,2,3].indexOf(2, 2))", "-1")]
    [TestCase("String([1,2,3].some(function (v) { return v === 2; }))", "true")]
    [TestCase("String([1,2,3].some(function (v) { return v === 2; }, undefined))", "true")]
    [TestCase("String([1,2,3].find(function (v) { return v === 2; }))", "2")]
    [TestCase("String([1,2,3].find(function (v) { return v === 2; }, undefined))", "2")]
    [TestCase("String([1,2,3].findIndex(function (v) { return v === 2; }))", "1")]
    [TestCase("String([1,2,3].findIndex(function (v) { return v === 2; }, undefined))", "1")]
    [TestCase("(255).toString()", "255")]
    [TestCase("(255).toString(undefined)", "255")]
    [TestCase("(255).toString(16)", "ff")]
    public void AnAbsentOptionalArgumentMatchesAnExplicitUndefined(string expression, string expected)
    {
        var engine = new Engine();

        engine.Evaluate($"function f() {{ return String({expression}); }} f();").AsString().Should().Be(expected);
        engine.Evaluate($"function g() {{ return String({expression}); }} g(); g();").AsString().Should().Be(expected);
    }

    /// <summary>
    /// The sibling of <see cref="NewlyLaneEligibleBuiltinsAgreeWarmAndCold"/> for the built-ins whose
    /// bodies had to be migrated off <c>JsCallArguments</c> to become lane-expressible. Callback-taking
    /// methods are included with a <c>thisArg</c>, since that is the second argument register.
    /// </summary>
    [Test]
    public void MigratedLaneEligibleBuiltinsAgreeWarmAndCold()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            const out = [];
            function run(f, a, b) {
                const cold = f(a, b);
                f(a, b);
                return f(a, b) === cold ? cold : "DRIFT";
            }
            out.push(run(function (v, p) { return "abcdef".includes(v, p); }, "cd", 1));
            out.push(run(function (v, p) { return "abcdef".endsWith(v, p); }, "cd", 4));
            out.push(run(function (v, p) { return [1, 2, 3].indexOf(v, p); }, 3, 1));
            const box = { limit: 2 };
            out.push(run(function (f, t) { return [1, 2, 3].some(f, t); }, function (v) { return v > this.limit; }, box));
            out.push(run(function (f, t) { return [1, 2, 3].find(f, t); }, function (v) { return v > this.limit; }, box));
            out.push(run(function (f, t) { return [1, 2, 3].findIndex(f, t); }, function (v) { return v > this.limit; }, box));
            out.push(run(function (v) { return (255).toString(v); }, 16));
            let brand = "";
            try { const t = Number.prototype.toString; t.call({}); t.call({}); } catch (e) { brand = e.constructor.name; }
            out.push(brand);
            let uncallable = "";
            try { [1].find(1); [1].find(1); } catch (e) { uncallable = e.constructor.name; }
            out.push(uncallable);
            out.join("|");
            """).AsString();

        result.Should().Be("true|true|2|true|3|2|ff|TypeError|TypeError");
    }

    /// <summary>
    /// Step 7 of <c>String.prototype.endsWith</c> keys on <c>endPosition</c> being the value
    /// <c>undefined</c>, not on the argument being absent. Jint read the argument with a non-undefined
    /// default that only applied when it was missing, so an explicit <c>undefined</c> was coerced to 0 and
    /// searched an empty prefix. test262 does not discriminate the two (its only <c>undefined</c> case
    /// uses an empty search string, which matches at any position).
    /// </summary>
    [Test]
    public void EndsWithTreatsAnExplicitUndefinedEndPositionAsTheStringLength()
    {
        var engine = new Engine();

        engine.Evaluate("'abc'.endsWith('c', undefined)").AsBoolean().Should().BeTrue();
        engine.Evaluate("'abc'.endsWith('c')").AsBoolean().Should().BeTrue();
        engine.Evaluate("'abc'.endsWith('b', undefined)").AsBoolean().Should().BeFalse();
        // an explicit numeric position is unaffected
        engine.Evaluate("'abc'.endsWith('b', 2)").AsBoolean().Should().BeTrue();
        engine.Evaluate("'abc'.endsWith('c', 0)").AsBoolean().Should().BeFalse();
        // null still coerces to 0, per step 7's else branch
        engine.Evaluate("'abc'.endsWith('c', null)").AsBoolean().Should().BeFalse();
        engine.Evaluate("'abc'.endsWith('', null)").AsBoolean().Should().BeTrue();
    }

#if !NETFRAMEWORK // Math.f16round needs System.Half, which .NET Framework does not have
    /// <summary>
    /// <c>Math.f16round</c> must return a Number for every input. It used to hand back the argument
    /// itself on the infinity / signed-zero branches, which is only the same value when the argument
    /// was already a number.
    /// </summary>
    [Test]
    public void F16RoundAlwaysReturnsANumber()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            const inf = Math.f16round({ valueOf: function () { return Infinity; } });
            const negZero = Math.f16round({ valueOf: function () { return -0; } });
            const zero = Math.f16round({ valueOf: function () { return 0; } });
            const warm = Math.f16round(1.337) === Math.f16round(1.337);
            [typeof inf, inf, typeof negZero, 1 / negZero, typeof zero, 1 / zero, warm].join(",");
            """).AsString();

        result.Should().Be("number,Infinity,number,-Infinity,number,Infinity,true");
    }
#endif

    /// <summary>
    /// A Prepared&lt;Script&gt; shares its handler tree across engines, so a call-site cache populated
    /// by one engine must never be honoured for another engine's built-in instances.
    /// </summary>
    [Test]
    public void APreparedScriptReusedAcrossEnginesDoesNotLeakItsCachedCallee()
    {
        var prepared = Engine.PrepareScript("""
            function f(x) { return Math.abs(x); }
            f(-1); f(-2);
            f(-3);
            """);

        var first = new Engine();
        first.Evaluate(prepared).AsNumber().Should().Be(3);

        // Second engine patches its own Math before running the very same prepared nodes.
        var second = new Engine();
        second.Execute("Math.abs = function () { return 123; };");
        second.Evaluate(prepared).AsNumber().Should().Be(123);

        // First engine must be unaffected by the second engine's patch.
        first.Evaluate(prepared).AsNumber().Should().Be(3);
    }

    [Test]
    public void ArgumentsAreEvaluatedLeftToRightExactlyOnce()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            const order = [];
            function a() { order.push("a"); return 0; }
            function b() { order.push("b"); return 2; }
            const out = "hello".substring(a(), b());
            out + "|" + order.join(",");
            """);

        result.AsString().Should().Be("he|a,b");
    }

    /// <summary>
    /// Spread cannot be served by a fixed-arity lane; it must fall through and stay correct.
    /// </summary>
    [Test]
    public void SpreadArgumentsStillWork()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            const args = [1, 3];
            "abcdef".substring(...args) + "," + Math.max(...[1, 9, 4]);
            """);

        result.AsString().Should().Be("bc,9");
    }

    [Test]
    public void OptionalCallAndOptionalChainingStillWork()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            const s = "abc";
            const missing = undefined;
            (s?.charAt(1) ?? "?") + "," + (missing?.charAt(1) ?? "?");
            """);

        result.AsString().Should().Be("b,?");
    }

    /// <summary>
    /// Generator frames suspend mid-argument-list, which requires ExpressionCache's resume buffer;
    /// the fast lane must decline there rather than evaluating arguments straight into locals.
    /// </summary>
    [Test]
    public void ArgumentsContainingYieldStillResumeCorrectly()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            function* g() {
                const r = "abcdef".substring(yield 1, yield 2);
                return r;
            }
            const it = g();
            it.next();
            it.next(1);
            it.next(4);
            """);

        result.Get("value").AsString().Should().Be("bcd");
    }

    [Test]
    public void CallAndApplyAndBindAreUnaffected()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            const cc = String.prototype.charCodeAt;
            const bound = cc.bind("abc");
            cc.call("abc", 0) + "," + cc.apply("abc", [1]) + "," + bound(2);
            """);

        result.AsString().Should().Be("97,98,99");
    }

    [Test]
    public void ZeroArgumentDateGettersAgreeWithTheirFramedForm()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            const d = new Date(Date.UTC(2021, 4, 17, 8, 30, 15));
            function viaSite(x) { return x.getUTCFullYear(); }
            viaSite(d); viaSite(d);
            const direct = Date.prototype.getUTCFullYear.call(d);
            viaSite(d) === direct && direct === 2021;
            """);

        result.AsBoolean().Should().BeTrue();
    }

    /// <summary>
    /// A receiver of the wrong brand must still produce the spec TypeError, with the built-in's own
    /// frame present, rather than being silently served by a receiver-guarded fast path.
    /// </summary>
    [Test]
    public void AWrongBrandReceiverStillThrowsTypeError()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            let message = "";
            try { Date.prototype.getUTCFullYear.call({}); }
            catch (e) { message = e.constructor.name; }
            message;
            """);

        result.AsString().Should().Be("TypeError");
    }
}
