#nullable enable

using Jint.Native;

namespace Jint.Tests.Runtime;

/// <summary>
/// Two defects in how a class element or an object-literal method is defined.
/// <list type="bullet">
/// <item>
/// <see href="https://github.com/sebastienros/jint/issues/4795">#4795</see>: MethodDefinitionEvaluation
/// (https://tc39.es/ecma262/#sec-runtime-semantics-methoddefinitionevaluation) creates an async method's closure with
/// %AsyncFunction.prototype% as its [[Prototype]], an async generator method's with %AsyncGeneratorFunction.prototype%,
/// a generator method's with %GeneratorFunction.prototype%, and any other method's with %Function.prototype%. Async
/// methods got %Function.prototype%.
/// </item>
/// <item>
/// <see href="https://github.com/sebastienros/jint/issues/4798">#4798</see>: ClassFieldDefinitionEvaluation
/// (https://tc39.es/ecma262/#sec-runtime-semantics-classfielddefinitionevaluation) names the initializer's value only
/// "if IsAnonymousFunctionDefinition(AssignmentExpression) is true"
/// (https://tc39.es/ecma262/#sec-isanonymousfunctiondefinition) — a question about the initializer's syntax, not
/// about what it happens to evaluate to. A field named every function the initializer returned.
/// </item>
/// </list>
/// Every expected value below was produced by running the same script in Node (v26), except the
/// <c>accessor</c> cases, which Node has no syntax for and which follow the decorators spec text.
/// </summary>
public class MethodAndFieldDefinitionTests
{
    private static string Run(string script)
    {
        var engine = new Engine();
        return engine.Evaluate(script).AsString();
    }

    // ------------------------------------------------------------------ #4795: the prototype of a method

    private const string Prototypes = """
        var AF = Object.getPrototypeOf(async function () {});
        var AGF = Object.getPrototypeOf(async function* () {});
        var GF = Object.getPrototypeOf(function* () {});
        var FP = Function.prototype;
        """;

    /// <summary>
    /// The issue's own script, in an object literal and a class, instance and static, and the two function
    /// expressions that were already right.
    /// </summary>
    [Test]
    public void AnAsyncMethodIsAnAsyncFunction()
    {
        var result = Run(Prototypes + """
            var o = { async m() {} };
            class C { async m() {} static async s() {} }
            JSON.stringify([
              Object.getPrototypeOf(o.m) === AF,
              Object.getPrototypeOf(C.prototype.m) === AF,
              Object.getPrototypeOf(C.s) === AF,
              Object.getPrototypeOf(async function () {}) === AF,
              Object.getPrototypeOf(async () => {}) === AF
            ]);
            """);

        Assert.That(result, Is.EqualTo("[true,true,true,true,true]"));
    }

    /// <summary>
    /// All four kinds of method side by side, in an object literal and in a class: the one the engine
    /// already got right must stay right, and the async ones must not borrow a neighbour's prototype.
    /// </summary>
    [Test]
    public void EveryKindOfMethodGetsItsOwnFunctionPrototype()
    {
        var result = Run(Prototypes + """
            var o = { async am() {}, async *agm() {}, *gm() {}, m() {}, get g() { return 1; }, set s(v) {} };
            class C {
              async am() {} static async sam() {}
              async *agm() {} static async *sagm() {}
              *gm() {} static *sgm() {}
              m() {} static sm() {}
              get g() { return 1; } set s(v) {}
            }
            var p = C.prototype;
            var og = Object.getOwnPropertyDescriptor(o, "g").get;
            var os = Object.getOwnPropertyDescriptor(o, "s").set;
            var cg = Object.getOwnPropertyDescriptor(p, "g").get;
            var cs = Object.getOwnPropertyDescriptor(p, "s").set;
            JSON.stringify([
              [o.am, o.agm, o.gm, o.m, og, os].map(function (f) { return Object.getPrototypeOf(f) === AF ? "AF" : Object.getPrototypeOf(f) === AGF ? "AGF" : Object.getPrototypeOf(f) === GF ? "GF" : Object.getPrototypeOf(f) === FP ? "FP" : "?"; }),
              [p.am, C.sam, p.agm, C.sagm, p.gm, C.sgm, p.m, C.sm, cg, cs].map(function (f) { return Object.getPrototypeOf(f) === AF ? "AF" : Object.getPrototypeOf(f) === AGF ? "AGF" : Object.getPrototypeOf(f) === GF ? "GF" : Object.getPrototypeOf(f) === FP ? "FP" : "?"; })
            ]);
            """);

        Assert.That(result, Is.EqualTo("[[\"AF\",\"AGF\",\"GF\",\"FP\",\"FP\",\"FP\"],[\"AF\",\"AF\",\"AGF\",\"AGF\",\"GF\",\"GF\",\"FP\",\"FP\",\"FP\",\"FP\"]]"));
    }

    /// <summary>
    /// A computed key and a private name reach the same definition by other routes (the key is evaluated
    /// first; a private method is read back through a method of the class).
    /// </summary>
    [Test]
    public void AnAsyncMethodWithAComputedKeyOrAPrivateNameIsAnAsyncFunction()
    {
        var result = Run(Prototypes + """
            var key = "k";
            var o = { async [key + 1]() {}, async *[key + 2]() {} };
            class C {
              async [key + 1]() {} static async [key + 2]() {}
              async #p() {} static async #sp() {}
              async *#gp() {} static async *#sgp() {}
              reads() { return [this.#p, C.#sp, this.#gp, C.#sgp]; }
            }
            var [p, sp, gp, sgp] = new C().reads();
            JSON.stringify([
              Object.getPrototypeOf(o.k1) === AF,
              Object.getPrototypeOf(o.k2) === AGF,
              Object.getPrototypeOf(C.prototype.k1) === AF,
              Object.getPrototypeOf(C.k2) === AF,
              Object.getPrototypeOf(p) === AF,
              Object.getPrototypeOf(sp) === AF,
              Object.getPrototypeOf(gp) === AGF,
              Object.getPrototypeOf(sgp) === AGF
            ]);
            """);

        Assert.That(result, Is.EqualTo("[true,true,true,true,true,true,true,true]"));
    }

    /// <summary>
    /// What the prototype is for, observably: the tag, <c>instanceof</c>, the inherited members and the
    /// absence of a <c>prototype</c> property (an async method is not a constructor).
    /// </summary>
    [Test]
    public void AnAsyncMethodInheritsTheAsyncFunctionIntrinsics()
    {
        var result = Run("""
            var o = { async m() {} };
            class C { async m() {} }
            JSON.stringify([
              Object.prototype.toString.call(o.m),
              Object.prototype.toString.call(C.prototype.m),
              o.m[Symbol.toStringTag],
              o.m instanceof Function,
              o.m.hasOwnProperty("prototype"),
              o.m.name,
              C.prototype.m.name,
              Object.getPrototypeOf(Object.getPrototypeOf(C.prototype.m)) === Function.prototype
            ]);
            """);

        Assert.That(result, Is.EqualTo("[\"[object AsyncFunction]\",\"[object AsyncFunction]\",\"AsyncFunction\",true,false,\"m\",\"m\",true]"));
    }

    /// <summary>
    /// The decorators' route into MethodDefinitionEvaluation: the function a decorator is handed is the
    /// method as defined.
    /// </summary>
    [Test]
    public void ADecoratedAsyncMethodIsAnAsyncFunction()
    {
        var result = Run("""
            var AF = Object.getPrototypeOf(async function () {});
            var seen = [];
            function dec(value, context) { seen.push(Object.getPrototypeOf(value) === AF); }
            class C { @dec async m() {} @dec static async s() {} }
            JSON.stringify([seen, Object.getPrototypeOf(C.prototype.m) === AF, Object.getPrototypeOf(C.s) === AF]);
            """);

        Assert.That(result, Is.EqualTo("[[true,true],true,true]"));
    }

    // ------------------------------------------------------------------ #4798: the name of a field's function

    /// <summary>
    /// The issue's own script: <c>eval</c> and a comma expression are not anonymous function definitions, a
    /// named function is not anonymous, an arrow is.
    /// </summary>
    [Test]
    public void AFieldNamesOnlyAnAnonymousFunctionDefinition()
    {
        var result = Run("""
            function named() {}
            class C {
              a = eval("() => 1");
              #b = eval("() => 2");
              getB() { return this.#b; }
              static c = eval("(function () {})");
              d = (0, function () {});
              e = named;
              f = () => 3;
            }
            var c = new C();
            JSON.stringify([c.a.name, c.getB().name, C.c.name, c.d.name, c.e.name, c.f.name]);
            """);

        Assert.That(result, Is.EqualTo("[\"\",\"\",\"\",\"\",\"named\",\"f\"]"));
    }

    /// <summary>
    /// Every kind of anonymous function definition is named; a function that has a name, a class that has a
    /// name, and anything that is not itself a function definition are not.
    /// </summary>
    [Test]
    public void EveryKindOfFunctionDefinitionAFieldMayHold()
    {
        var result = Run("""
            var s = Symbol("s");
            function named() {}
            class C {
              g = function () {};
              h = (function () {});
              i = async () => {};
              j = function* () {};
              u = async function* () {};
              k = class {};
              l = function inner() {};
              m = class Inner {};
              n = true ? function () {} : 0;
              o = (0, class {});
              v = eval("(class {})");
              [s] = () => 1;
              static p = () => 1;
              static #q = function () {};
              static getQ() { return C.#q; }
              #r = () => 1;
              getR() { return this.#r; }
              #t = eval("(function () {})");
              getT() { return this.#t; }
            }
            var c = new C();
            JSON.stringify([c.g.name, c.h.name, c.i.name, c.j.name, c.u.name, c.k.name, c.l.name, c.m.name, c.n.name, c.o.name, c.v.name,
                            c[s].name, C.p.name, C.getQ().name, c.getR().name, c.getT().name]);
            """);

        Assert.That(result, Is.EqualTo("[\"g\",\"h\",\"i\",\"j\",\"u\",\"k\",\"inner\",\"Inner\",\"\",\"\",\"\",\"[s]\",\"p\",\"#q\",\"#r\",\"\"]"));
    }

    /// <summary>
    /// Naming is a property of the field, not of the first instance: every construction defines it again.
    /// </summary>
    [Test]
    public void EveryInstanceOfAClassNamesItsFieldsTheSameWay()
    {
        var result = Run("""
            class C {
              a = () => 1;
              b = eval("() => 2");
            }
            var x = new C(), y = new C(), z = new C();
            JSON.stringify([x, y, z].map(function (c) { return [c.a.name, c.b.name]; }));
            """);

        Assert.That(result, Is.EqualTo("[[\"a\",\"\"],[\"a\",\"\"],[\"a\",\"\"]]"));
    }

    /// <summary>
    /// An already named function the initializer returns keeps its name, and an initializer that returns
    /// the same anonymous function under two fields leaves the first name in place — one function, one name,
    /// as for a variable.
    /// </summary>
    [Test]
    public void AnInitializerThatReturnsAFunctionItDidNotCreateDoesNotRenameIt()
    {
        var result = Run("""
            var shared = (0, function () {});
            class C {
              a = shared;
              b = shared;
              c = (shared);
            }
            var c = new C();
            JSON.stringify([shared.name, c.a.name, c.b === shared, c.c === shared]);
            """);

        Assert.That(result, Is.EqualTo("[\"\",\"\",true,true]"));
    }

    /// <summary>
    /// The decorators spec text names the value inside the field's own initializer, so a decorator's initializer
    /// that answers an anonymous function it created is handed an unnamed function, and one that answers the field's
    /// own anonymous function gets it with the name.
    /// </summary>
    [Test]
    public void ADecoratedFieldIsNamedByItsOwnInitializerOnly()
    {
        var result = Run("""
            function replace(value, context) { return function (v) { return eval("() => 0"); }; }
            function keep(value, context) { return function (v) { return v; }; }
            class C {
              @keep a = () => 1;
              @replace b = () => 2;
              @keep c = eval("() => 3");
            }
            var c = new C();
            JSON.stringify([c.a.name, c.b.name, c.c.name]);
            """);

        Assert.That(result, Is.EqualTo("[\"a\",\"\",\"\"]"));
    }

    /// <summary>
    /// An auto-accessor's backing storage is initialized as a field is: only an anonymous function definition is
    /// named, with the accessor's name.
    /// </summary>
    [Test]
    public void AnAutoAccessorNamesOnlyAnAnonymousFunctionDefinition()
    {
        var result = Run("""
            class C {
              accessor a = () => 1;
              accessor b = eval("() => 2");
              static accessor c = function () {};
              static accessor d = eval("(function () {})");
            }
            var c = new C();
            JSON.stringify([c.a.name, c.b.name, C.c.name, C.d.name]);
            """);

        Assert.That(result, Is.EqualTo("[\"a\",\"\",\"c\",\"\"]"));
    }

    /// <summary>
    /// A static field and an instance field of one class see the same rule, and a field whose value is
    /// not a function at all is untouched.
    /// </summary>
    [Test]
    public void AFieldThatHoldsNoFunctionIsUntouched()
    {
        var result = Run("""
            class C {
              a = 1;
              b;
              static c = { f: 1 };
              d = [() => 1];
            }
            var c = new C();
            JSON.stringify([c.a, "b" in c, c.b === undefined, C.c.f, c.d[0].name]);
            """);

        Assert.That(result, Is.EqualTo("[1,true,true,1,\"\"]"));
    }
}
