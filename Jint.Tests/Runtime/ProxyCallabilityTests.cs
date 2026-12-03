namespace Jint.Tests.Runtime;

/// <summary>
/// A proxy has [[Call]] only if its target is callable, and [[Construct]] only if its target is a constructor
/// (https://tc39.es/ecma262/#sec-proxycreate), so IsCallable (https://tc39.es/ecma262/#sec-iscallable) of a proxy
/// over a plain object is false wherever the specification asks it — not only when the proxy is finally called.
/// Expected values are what V8 prints for the same script.
/// </summary>
public class ProxyCallabilityTests
{
    private static string Outcome(string script)
    {
        var engine = new Engine();
        engine.Execute("var p = new Proxy({}, {}); var fp = new Proxy(function () { return 42; }, {}); var ap = new Proxy(() => 1, {});");
        return engine.Evaluate($$"""
            (function () {
                try { var r = (function () { {{script}} })(); return r === undefined ? 'no error' : String(r); }
                catch (e) { return e.name; }
            })();
            """).AsString();
    }

    // the four cases issue #4780 reports
    [InlineData("new Promise(p)")]
    [InlineData("Object.defineProperty({}, 'x', { set: p })")]
    [InlineData("[].forEach(p)")]
    [InlineData("[].map(p)")]
    // the other IsCallable checks a value taken from script passes through
    [InlineData("Object.defineProperty({}, 'x', { get: p })")]
    [InlineData("Array.from([1], p)")]
    [InlineData("[2, 1].sort(p)")]
    [InlineData("new Int8Array([2, 1]).sort(p)")]
    [InlineData("Int8Array.from([1], p)")]
    [InlineData("[].filter(p)")]
    [InlineData("[].reduce(p, 0)")]
    [InlineData("[].findLast(p)")]
    [InlineData("new FinalizationRegistry(p)")]
    [InlineData("for (var x of { [Symbol.iterator]: p }) {}")]
    [InlineData("'a'.replace({ [Symbol.replace]: p }, 'b')")]
    [InlineData("Function.prototype.call.call(p)")]
    [InlineData("Reflect.apply(p, null, [])")]
    [InlineData("p()")]
    // IsConstructor: a proxy over a non-constructor is not a constructor either
    [InlineData("new p()")]
    [InlineData("new ap()")]
    [InlineData("class C extends p {}")]
    [InlineData("class C extends ap {}")]
    [InlineData("Reflect.construct(ap, [])")]
    [InlineData("Reflect.construct(function () {}, [], ap)")]
    [InlineData("Promise.all.call(ap, [])")]
    [InlineData("Promise.resolve.call(p, 1)")]
    [Theory]
    public void ANonCallableProxyIsRejectedWhereAFunctionIsRequired(string script)
    {
        Outcome(script).Should().Be("TypeError");
    }

    [Fact]
    public void TypeofAProxyFollowsItsTarget()
    {
        Outcome("return typeof p + ',' + typeof fp + ',' + typeof ap").Should().Be("object,function,function");
    }

    [Fact]
    public void ACallableProxyIsStillAcceptedEverywhere()
    {
        Outcome("""
            var r = [];
            r.push(new Promise(fp) instanceof Promise);
            Object.defineProperty({}, 'x', { get: fp, set: fp });
            [1].forEach(fp);
            r.push([1].map(fp)[0]);
            r.push(Array.from([1], fp)[0]);
            r.push(fp());
            r.push(typeof new fp());
            r.push(Reflect.construct(fp, []) instanceof Object);
            class C extends fp {}
            r.push(typeof new C());
            r.push('a'.replace('a', fp));
            return r.join();
            """).Should().Be("true,42,42,42,object,true,object,42");
    }

    [Fact]
    public void ARevokedCallableProxyIsStillCallable()
    {
        // [[Call]] is installed by ProxyCreate and outlives revocation: IsCallable stays true, the call throws
        Outcome("""
            var r = Proxy.revocable(function () {}, {});
            r.revoke();
            [].forEach(r.proxy);
            return typeof r.proxy;
            """).Should().Be("function");
    }

    [Fact]
    public void ANonCallableProxyAsAReplaceValueIsStringified()
    {
        // https://tc39.es/ecma262/#sec-string.prototype.replace step 5: functionalReplace is IsCallable(replaceValue)
        Outcome("return 'a'.replace('a', p) + '|' + 'a'.replace(/a/, p)").Should().Be("[object Object]|[object Object]");
    }

    [Fact]
    public void ToPrimitiveSkipsANonCallableProxyMethod()
    {
        // https://tc39.es/ecma262/#sec-ordinarytoprimitive: a method that is not callable is skipped
        Outcome("return ({ toString: p, valueOf: function () { return 7; } }) + ''").Should().Be("7");
    }

    [Fact]
    public void ObjectPrototypeToStringTagsByCallability()
    {
        Outcome("return Object.prototype.toString.call(p) + Object.prototype.toString.call(fp)")
            .Should().Be("[object Object][object Function]");
    }

    [Fact]
    public void PromiseThenFallsBackForANonCallableProxyHandler()
    {
        // https://tc39.es/ecma262/#sec-performpromisethen: a non-callable handler is replaced by the default one
        var engine = new Engine();
        engine.Evaluate("""
            var p = new Proxy({}, {});
            var log = [];
            Promise.resolve(1).then(p, p).then(function (v) { log.push('ok ' + v); });
            Promise.reject(2).then(p, p).then(null, function (v) { log.push('rejected ' + v); });
            """);
        engine.Evaluate("log.join()").AsString().Should().Be("ok 1,rejected 2");
    }

    [Fact]
    public void AThenableWithANonCallableProxyThenIsAPlainValue()
    {
        // https://tc39.es/ecma262/#sec-promise-resolve-functions step 13: a non-callable then fulfils with the object
        var engine = new Engine();
        engine.Evaluate("""
            var log = [];
            var thenable = { then: new Proxy({}, {}) };
            Promise.resolve(thenable).then(function (v) { log.push(v === thenable); });
            (async function () { log.push((await thenable) === thenable); })();
            """);
        engine.Evaluate("log.join()").AsString().Should().Be("true,true");
    }

    [Fact]
    public void GeneratorAndAsyncDelegationRejectANonCallableProxyIterator()
    {
        var engine = new Engine();
        engine.Evaluate("""
            var p = new Proxy({}, {});
            var log = [];
            function* g() { yield* { [Symbol.iterator]: p }; }
            try { g().next(); log.push('no error'); } catch (e) { log.push(e.name); }
            async function* ag() { yield* { [Symbol.asyncIterator]: p }; }
            ag().next().then(function () { log.push('no error'); }, function (e) { log.push(e.name); });
            """);
        engine.Evaluate("log.join()").AsString().Should().Be("TypeError,TypeError");
    }
}
