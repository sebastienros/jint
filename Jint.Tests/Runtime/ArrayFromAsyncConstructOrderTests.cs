#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// Array.fromAsync gets the iterator from the async or sync iterable first and constructs the result only once it has
/// one (https://tc39.es/ecma262/#sec-array.fromasync); an array-like converts with ToObject, reads its length, then
/// constructs with that length. The tests drain the event loop through Execute. Expected values are Node's.
/// </summary>
public class ArrayFromAsyncConstructOrderTests
{
    private static string Run(string script)
    {
        var engine = new Engine();
        engine.Execute("var log = []; var out = '';");
        engine.Execute(script);
        return engine.Evaluate("out + log.join(', ')").AsString();
    }

    [Fact]
    public void AnAsyncIterableIsRequestedBeforeTheConstructorRuns()
    {
        Run("""
            function C() { log.push("construct"); }
            var items = {
              [Symbol.asyncIterator]() { log.push("@@asyncIterator"); return this; },
              next() { return Promise.resolve({ done: true }); }
            };
            Array.fromAsync.call(C, items).then(function () { out = "done: "; }, function (e) { out = "rejected " + e + ": "; });
            """).Should().Be("done: @@asyncIterator, construct");
    }

    [Fact]
    public void ASyncIterableIsRequestedBeforeTheConstructorRuns()
    {
        Run("""
            function C() { log.push("construct"); }
            var items = {
              [Symbol.iterator]() { log.push("@@iterator"); return { next() { return { done: true }; } }; }
            };
            Array.fromAsync.call(C, items).then(function () { out = "done: "; }, function (e) { out = "rejected " + e + ": "; });
            """).Should().Be("done: @@iterator, construct");
    }

    [Fact]
    public void AThrowingIteratorMethodMeansTheConstructorNeverRuns()
    {
        Run("""
            function C() { log.push("construct"); }
            var items = { [Symbol.asyncIterator]() { log.push("@@asyncIterator"); throw new RangeError("boom"); } };
            Array.fromAsync.call(C, items).then(function () { out = "done: "; }, function (e) { out = "rejected " + e.name + ": "; });
            """).Should().Be("rejected RangeError: @@asyncIterator");
    }

    [Fact]
    public void ANonObjectIteratorMeansTheConstructorNeverRuns()
    {
        Run("""
            function C() { log.push("construct"); }
            var items = { [Symbol.asyncIterator]() { log.push("@@asyncIterator"); return 1; } };
            Array.fromAsync.call(C, items).then(function () { out = "done: "; }, function (e) { out = "rejected " + e.name + ": "; });
            """).Should().Be("rejected TypeError: @@asyncIterator");
    }

    [Fact]
    public void AnArrayLikeReadsLengthBeforeConstructingWithIt()
    {
        Run("""
            function C(len) { log.push("construct " + len); }
            var items = { get length() { log.push("length"); return 2; }, 0: "a", 1: "b" };
            Array.fromAsync.call(C, items).then(function (r) { out = r[0] + r[1] + ": "; }, function (e) { out = "rejected " + e + ": "; });
            """).Should().Be("ab: length, construct 2");
    }

    [Fact]
    public void TheDefaultConstructorStillCollectsEveryValue()
    {
        Run("""
            var items = (async function* () { yield 1; yield 2; yield 3; })();
            Array.fromAsync(items).then(function (r) { out = r.join("-") + ": "; });
            """).Should().Be("1-2-3: ");
    }

    [Fact]
    public void ASubclassConstructorIsStillUsedForAnIterable()
    {
        Run("""
            class MyArray extends Array {}
            Array.fromAsync.call(MyArray, [1, 2]).then(function (r) { out = (r instanceof MyArray) + " " + r.length + ": "; });
            """).Should().Be("true 2: ");
    }
}
