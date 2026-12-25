#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// Pins the guards of the shape-add transition cache a warmed <c>this.x = v</c> site keeps
/// (JintMemberExpression._shapeAddCache): the cached add may replace [[Set]] only while the receiver is
/// extensible and nothing on its prototype chain answers the name.
/// https://tc39.es/ecma262/#sec-ordinarysetwithowndescriptor
/// </summary>
public class ShapeAddTransitionCacheTests
{
    [TestCase("Object.defineProperty(F.prototype,'x',s)", "42:false")]
    [TestCase("Object.defineProperty(Object.prototype,'x',s)", "42:false")]
    [TestCase("Object.setPrototypeOf(F.prototype,Object.defineProperty(Object.create(null),'x',s))", "42:false")]
    [TestCase("Object.defineProperty(F.prototype,'x',{value:1})", ":false")]
    [TestCase("F.prototype.x=7", ":true")]
    public void AChangeAfterWarmUpIsSeenByTheNextAdd(string change, string expected)
    {
        var engine = new Engine();
        engine.Execute("function F(v){this.x=v} for(var i=0;i<20;i++)new F(i); var seen=[],s={set(v){seen.push(v)},configurable:true};");
        engine.Execute(change);

        engine.Evaluate("var o=new F(42); seen.join()+':'+Object.hasOwn(o,'x')").AsString().Should().Be(expected);
    }

    [Test]
    public void ANonExtensibleReceiverRefusesTheCachedAdd()
    {
        var engine = new Engine();
        engine.Execute("function F(p){if(p)Object.preventExtensions(this);this.x=1} for(var i=0;i<40;i++)new F(false);");

        engine.Evaluate("Object.hasOwn(new F(true),'x')").AsBoolean().Should().BeFalse();
    }

    [Test]
    public void AThreeLinkChainStillRunsALateSetter()
    {
        var engine = new Engine();
        engine.Execute("""
            class A { constructor(v) { this.x = v; } }
            class B extends A { constructor(v) { super(v); this.y = v + 1; } }
            for (var i = 0; i < 20; i++) new B(i);
            var seen = [];
            Object.defineProperty(Object.prototype, 'y', { set(v) { seen.push(v); }, configurable: true });
            var o = new B(1);
            """);

        engine.Evaluate("seen.join()").AsString().Should().Be("2");
        engine.Evaluate("Object.keys(o).join()").AsString().Should().Be("x");
    }

    [Test]
    public void OverflowSlotsKeepOrderAndValues()
    {
        var engine = new Engine();
        engine.Execute("""
            function F(n) {
                this.a = n; this.b = n + 1; this.c = n + 2; this.d = n + 3; this.e = n + 4;
                this.f = n + 5; this.g = n + 6; this.h = n + 7; this.i = n + 8; this.j = n + 9;
            }
            for (var k = 0; k < 20; k++) new F(k);
            """);

        engine.Evaluate("Object.entries(new F(100)).join()").AsString()
            .Should().Be("a,100,b,101,c,102,d,103,e,104,f,105,g,106,h,107,i,108,j,109");
    }
}
