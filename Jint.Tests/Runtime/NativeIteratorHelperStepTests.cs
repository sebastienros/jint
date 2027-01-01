#nullable enable

using Jint.Native.Iterator;

namespace Jint.Tests.Runtime;

/// <summary>
/// The iterator helpers step a built-in iterator without a call of its <c>next</c>, as <c>for</c>-<c>of</c> does. A script
/// sees no difference, and a <c>next</c> that it puts in the place of the built-in one is called.
/// </summary>
public class NativeIteratorHelperStepTests
{
    /// <summary>Walks a collection in several ways. <c>visit</c> runs for each value and may change the collection.</summary>
    private const string Walkers = """
        const walkers = {
            next(source, visit) {
                const it = source[Symbol.iterator]();
                for (let r = it.next(); !r.done; r = it.next()) visit(r.value);
            },
            forEach(source, visit) { source[Symbol.iterator]().forEach(x => visit(x)); },
            map(source, visit) { source[Symbol.iterator]().map(x => visit(x)).toArray(); },
            filter(source, visit) { source[Symbol.iterator]().filter(x => visit(x)).next(); },
            reduce(source, visit) { source[Symbol.iterator]().reduce((_, x) => visit(x), 0); },
            drop(source, visit) { for (const x of source[Symbol.iterator]().drop(0)) visit(x); },
            chunks(source, visit) { for (const [x] of source[Symbol.iterator]().chunks(1)) visit(x); },
            flatMap(source, visit) { for (const x of [0].values().flatMap(() => Object(source))) visit(x); },
            concat(source, visit) { for (const x of Iterator.concat(Object(source))) visit(x); },
            zip(source, visit) { for (const [x] of Iterator.zip([Object(source)])) visit(x); },
        };
        function walk(name, make, change) {
            const source = make(), seen = [];
            walkers[name](source, x => {
                seen.push(String(x));
                if (seen.length === 1) change(source);
            });
            return seen.join();
        }
        """;

    public static MatrixTheoryData<string, string> AHelperVisitsWhatNextVisitsCases => new(
        ["forEach", "map", "filter", "reduce", "drop", "chunks", "flatMap", "concat", "zip"],
        [
            "() => [1, 2, 3], s => { s.length = 1; }",
            "() => [1, 2, 3], s => { s.push(4); s[1] = 9; }",
            "() => [1, , 3], s => { }",
            "() => [1, 2, 3].entries(), s => { }",
            "() => new Set([1, 2, 3]), s => { s.delete(1); s.delete(2); s.add(4); }",
            "() => new Set([1, 2, 3]), s => { s.clear(); s.add(5); }",
            "() => new Map([[1, 1], [2, 2]]), s => { s.delete(2); s.set(3, 3); }",
            "() => new Map([[1, 1], [2, 2]]).keys(), s => { }",
            "() => new Uint8Array([1, 2, 3]), s => { s[2] = 7; }",
            "() => 'a\\u{1F600}b', s => { }",
            "() => 'a1b2'.matchAll(/\\d/g), s => { }",
            "() => (function* () { yield 1; yield 2; })(), s => { }",
        ]);

    [Theory]
    [MemberData(nameof(AHelperVisitsWhatNextVisitsCases))]
    public void AHelperVisitsWhatNextVisits(string walker, string source)
    {
        var engine = new Engine();
        engine.Execute(Walkers);

        var expected = engine.Evaluate($"walk('next', {source})").AsString();

        expected.Should().NotBeEmpty();
        engine.Evaluate($"walk('{walker}', {source})").AsString().Should().Be(expected);
    }

    /// <summary>
    /// The record of a built-in iterator is the iterator, as in a <c>for</c>-<c>of</c>, as long as its <c>next</c> is the
    /// built-in one.
    /// </summary>
    [Theory]
    [InlineData("[1, 2].values()")]
    [InlineData("[1, 2].entries()")]
    [InlineData("new Set([1, 2]).values()")]
    [InlineData("new Map([[1, 2]]).entries()")]
    [InlineData("new Uint8Array([1, 2]).values()")]
    [InlineData("'ab'[Symbol.iterator]()")]
    [InlineData("'ab'.matchAll(/./g)")]
    public void ABuiltInIteratorIsItsOwnRecordWhileItsNextIsInPlace(string source)
    {
        var engine = new Engine();
        var untouched = (IteratorInstance) engine.Evaluate(source);
        IteratorInstance.GetIteratorDirect(untouched).Should().BeSameAs(untouched);

        var ownNext = (IteratorInstance) engine.Evaluate($"Object.assign({source}, {{ next() {{ return {{ done: true }}; }} }})");
        IteratorInstance.GetIteratorDirect(ownNext).Should().BeOfType<IteratorInstance.ObjectIterator>();

        engine.Execute($"Object.getPrototypeOf({source}).next = function () {{ return {{ done: true }}; }};");
        IteratorInstance.GetIteratorDirect(untouched).Should().BeOfType<IteratorInstance.ObjectIterator>();
        IteratorInstance.GetIteratorDirect((IteratorInstance) engine.Evaluate(source)).Should().BeOfType<IteratorInstance.ObjectIterator>();
    }

    /// <summary>
    /// A <c>next</c> that a script puts in the place of the built-in one drives every helper.
    /// </summary>
    [Theory]
    [InlineData("new Set([1, 2]).values().toArray()", "r,r")]
    [InlineData("new Set([1, 2]).values().map(x => x + x).toArray()", "rr,rr")]
    [InlineData("[...[0].values().flatMap(() => new Set([1, 2]))]", "r,r")]
    [InlineData("[...Iterator.concat(new Set([1, 2]))]", "r,r")]
    [InlineData("[...Iterator.zip([new Set([1, 2])])]", "r,r")]
    public void AReplacedNextDrivesEveryHelper(string script, string expected)
    {
        var engine = new Engine();
        engine.Execute("""
            const proto = Object.getPrototypeOf(new Set().values());
            const next = proto.next;
            proto.next = function () { const r = next.call(this); return r.done ? r : { done: false, value: 'r' }; };
            """);
        engine.Evaluate($"({script}).join()").AsString().Should().Be(expected);
    }
}
