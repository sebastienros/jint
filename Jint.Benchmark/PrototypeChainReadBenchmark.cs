using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// What a member read costs as a function of <b>how far up the prototype chain the member lives</b>, with no
/// host object anywhere: four plain <c>class</c> declarations, one <c>new</c>, and a loop.
///
/// <para>
/// The member-read inline cache on <c>JintMemberExpression</c> used to be able to remember a holder only when
/// it was the receiver's <em>direct</em> prototype; anything deeper re-walked the chain and paid a
/// <c>GetOwnProperty</c> at every level, on every read, forever. That is not a niche shape — it is what
/// <c>class Leaf extends Derived extends Middle extends Base</c> does with every member <c>Base</c> declares,
/// and what a DOM binding does with every member declared on an interface its element does not directly
/// implement (<c>nodeName</c> on <c>Node.prototype</c>, read off an <c>HTMLParagraphElement</c>, is four links
/// up). This class is the engine-only statement of that cost, so the win is demonstrable without a host
/// object, a wrapper or a binding generator in the picture.
/// </para>
///
/// <para><b>The rows</b></para>
/// <list type="bullet">
/// <item><description>
/// <see cref="OwnPropertyRead"/> — the baseline floor: the loop, the accumulate, and a read that resolves in
/// the receiver's own shape slot. Every other row is this plus one prototype resolution, so the baseline ratio
/// is the honest way to read the table. <b>A control: nothing in this area may move it.</b>
/// </description></item>
/// <item><description>
/// <see cref="DirectPrototypeGetterRead"/> — a getter declared on the receiver's own class prototype, one link
/// up. <b>The comparison, and the second control:</b> this is the shape that already cached, so the deep row
/// converging on it is the result, and this row moving is a regression.
/// </description></item>
/// <item><description>
/// <see cref="RootPrototypeGetterRead"/> — the same getter, declared on the <em>root</em> of a four-level
/// hierarchy and read off a leaf instance, so it sits three links behind the holder. The subject.
/// </description></item>
/// <item><description>
/// <see cref="AbsentNameRead"/> — a name declared <em>nowhere</em> on the chain, so the read walks every link
/// including <c>Object.prototype</c> and ends in <c>undefined</c>. It is the only row that exercises the walk
/// to its end, which is the lane <c>ObjectInstance.Get</c> resolves in a loop rather than by recursing into
/// each prototype (sebastienros/jint#4076) — and the only row over one receiver whose cost is the walk itself
/// rather than a cached hit: an absent name is remembered for a layout, and <c>leaf</c>, the first object of its
/// constructor, has a property dictionary instead of one. It reads <c>NaN</c> into the accumulator, which costs
/// the same add as every other row.
/// </description></item>
/// <item><description>
/// <see cref="DirectPrototypeMethodCall"/> / <see cref="RootPrototypeMethodCall"/> — the same pair for a method
/// <em>call</em>, which resolves its callee through a different entry point on the same node
/// (<c>GetCalleeForCall</c>) and reads a data property rather than invoking an accessor. Both lanes share the
/// cache fields, so the pair is what proves the second one was not left behind.
/// </description></item>
/// <item><description>
/// <see cref="ManyInstanceMethodCall"/> / <see cref="ManyInstanceGetterRead"/> / <see cref="ManyInstanceAbsentRead"/>
/// — the direct-prototype and absent-name reads again, over 1,000 instances of <c>Leaf</c> in an array, so the
/// receiver changes on every iteration while its class and its layout stay the same. <b>Their comparison is the
/// <c>SingleInstance…Indexed</c> twin of each</b>, which runs the identical script over an array that holds one
/// instance 1,000 times: the only difference is whether the receiver changes.
/// </description></item>
/// <item><description>
/// <see cref="AlternatingLayoutAbsentRead"/> — <see cref="ManyInstanceAbsentRead"/> with a second layout: every
/// other instance has one more own property. A site remembers an absent name for two layouts, so every read finds an
/// entry. <b>Its comparison is <see cref="ManyInstanceAbsentRead"/></b>, which needs only the first.
/// </description></item>
/// <item><description>
/// <see cref="PairedLayoutAbsentRead"/> — the same two layouts in pairs, two instances of one and then two of the
/// other. A site with one entry could use it for every second read here, and for none of the row above.
/// </description></item>
/// <item><description>
/// <see cref="TwoClassMethodCall"/> — <see cref="ManyInstanceMethodCall"/> with instances of two classes in turn, which
/// have the same field and a method of the same name each.
/// </description></item>
/// <item><description>
/// <see cref="BuiltinReceiverMethodCall"/> — the changing receiver without a class of the script's own:
/// <c>Map.prototype.get</c> called on 100 maps in turn.
/// </description></item>
/// </list>
///
/// <para>
/// <b>Why a class of its own rather than more rows on <c>HostPrototypeShapeBenchmark</c>.</b> That class is
/// parameterised on <c>HostPrototypeKind</c>, and these rows contain no host object, so every one of them
/// would be reported twice with identical work under two labels that mean nothing to it. Its chain rows are
/// also not comparable to these: they drive <c>('name' in obj)</c>, which resolves through
/// <c>ObjectInstance.HasProperty</c> and never reaches the member-read lane at all.
/// </para>
///
/// <para>
/// <b>Engine isolation.</b> One <see cref="Engine"/> per row, built and warmed in <c>[GlobalSetup]</c> with
/// that row's script and nothing else (<see cref="IsolatedScript"/>). These rows measure <em>warm</em> reads —
/// a per-site inline cache is the whole subject, and a site that never warms measures nothing about it — so
/// engine construction and the first evaluation stay outside the measurement. Sharing one engine would be
/// actively wrong here: the rows read the same property names off the same hierarchy, so one row's warm-up
/// would populate the caches of the next.
/// </para>
/// </summary>
[MemoryDiagnoser]
public class PrototypeChainReadBenchmark
{
    private const int LoopIterations = 20000;

    /// <summary>
    /// Four levels, so a member declared on <c>Base</c> sits three links behind the leaf instance's direct
    /// prototype: instance → <c>Leaf.prototype</c> → <c>Derived.prototype</c> → <c>Middle.prototype</c> →
    /// <c>Base.prototype</c>. The two intermediate classes declare nothing, which is exactly what an
    /// interface hierarchy looks like from the point of view of one inherited member: levels that have to be
    /// asked and have nothing to say.
    /// <para>
    /// The leaf's own <c>value</c> is assigned in the constructor so the receiver is an ordinary shaped
    /// object with one own property — the floor row's target, and the own-property miss every other row's
    /// read has to establish before it may look at a prototype.
    /// </para>
    /// </summary>
    private const string Hierarchy = """
        class Base {
          constructor() { this.value = 1; }
          get rootAttribute() { return this.value; }
          rootOperation() { return this.value; }
        }
        class Middle extends Base { }
        class Derived extends Middle { }
        class Leaf extends Derived {
          get leafAttribute() { return this.value; }
          leafOperation() { return this.value; }
        }
        var leaf = new Leaf();
        """;

    private const int InstanceCount = 1000;

    /// <summary>
    /// Fills <c>items</c> with <see cref="InstanceCount"/> receivers. The instances built first are thrown away:
    /// a constructor gives its first few objects a property dictionary and only later ones a shared layout, and
    /// these rows need every receiver to have the same layout.
    /// </summary>
    private const string InstanceWarmup = "for (var w = 0; w < 32; w++) new Leaf();";

    private static readonly string ManyInstances = $$"""
        {{InstanceWarmup}}
        var items = [];
        for (var n = 0; n < {{InstanceCount}}; n++) items.push(new Leaf());
        """;

    /// <summary>
    /// <see cref="ManyInstances"/>, but the instances for which <paramref name="extended"/> holds get one more own
    /// property. The class and the prototype chain are the same for all of them, so only the layout alternates.
    /// </summary>
    private static string TwoLayouts(string extended) => $$"""
        {{InstanceWarmup}}
        var items = [];
        for (var n = 0; n < {{InstanceCount}}; n++) {
          var item = new Leaf();
          if ({{extended}}) item.extra = 1;
          items.push(item);
        }
        """;

    private static readonly string TwoClasses = $$"""
        class Twin extends Derived {
          leafOperation() { return this.value; }
        }
        {{InstanceWarmup}}
        for (var t = 0; t < 32; t++) new Twin();
        var items = [];
        for (var n = 0; n < {{InstanceCount}}; n++) items.push(n % 2 === 1 ? new Twin() : new Leaf());
        """;

    private static readonly string OneInstance = $$"""
        {{InstanceWarmup}}
        var items = [];
        var single = new Leaf();
        for (var n = 0; n < {{InstanceCount}}; n++) items.push(single);
        """;

    private const string Maps = """
        var maps = [];
        for (var n = 0; n < 100; n++) maps.push(new Map([['key', 1]]));
        """;

    private IsolatedScript _ownRead;
    private IsolatedScript _directGetterRead;
    private IsolatedScript _rootGetterRead;
    private IsolatedScript _absentRead;
    private IsolatedScript _directMethodCall;
    private IsolatedScript _rootMethodCall;
    private IsolatedScript _manyMethodCall;
    private IsolatedScript _manyGetterRead;
    private IsolatedScript _manyAbsentRead;
    private IsolatedScript _alternatingAbsentRead;
    private IsolatedScript _pairedAbsentRead;
    private IsolatedScript _twoClassMethodCall;
    private IsolatedScript _singleMethodCallIndexed;
    private IsolatedScript _singleGetterReadIndexed;
    private IsolatedScript _singleAbsentReadIndexed;
    private IsolatedScript _builtinMethodCall;

    [GlobalSetup]
    public void GlobalSetup()
    {
        _ownRead = Loop("obj.value");
        _directGetterRead = Loop("obj.leafAttribute");
        _rootGetterRead = Loop("obj.rootAttribute");
        _absentRead = Loop("obj.absentAttribute");
        _directMethodCall = Loop("obj.leafOperation()");
        _rootMethodCall = Loop("obj.rootOperation()");

        _manyMethodCall = IndexedLoop(ManyInstances, "items[i].leafOperation()", "total !== iterations");
        _manyGetterRead = IndexedLoop(ManyInstances, "items[i].leafAttribute", "total !== iterations");
        _manyAbsentRead = IndexedLoop(ManyInstances, "items[i].absentAttribute", "total === total");
        _alternatingAbsentRead = IndexedLoop(TwoLayouts("n % 2 === 1"), "items[i].absentAttribute", "total === total");
        _pairedAbsentRead = IndexedLoop(TwoLayouts("n % 4 > 1"), "items[i].absentAttribute", "total === total");
        _twoClassMethodCall = IndexedLoop(TwoClasses, "items[i].leafOperation()", "total !== iterations");
        _singleMethodCallIndexed = IndexedLoop(OneInstance, "items[i].leafOperation()", "total !== iterations");
        _singleGetterReadIndexed = IndexedLoop(OneInstance, "items[i].leafAttribute", "total !== iterations");
        _singleAbsentReadIndexed = IndexedLoop(OneInstance, "items[i].absentAttribute", "total === total");

        _builtinMethodCall = IsolatedScript.Warm(
            $$"""
            (function (maps, key) {
              var total = 0;
              for (var i = 0; i < {{LoopIterations}}; i++) {
                total += maps[i % 100].get(key);
              }
              if (total !== {{LoopIterations}}) throw new Error('unexpected total ' + total);
              return total;
            })(maps, 'key')
            """,
            static () => CreateEngine(Maps));
    }

    private static Engine CreateEngine(string fixture)
    {
        var engine = new Engine();
        engine.Execute(fixture);
        return engine;
    }

    /// <summary>
    /// <see cref="Loop"/> for a receiver that comes out of the array <c>items</c>: the same number of reads, in
    /// passes over the array, and a check of the total. <paramref name="wrong"/> is the condition of a wrong
    /// total; an absent name accumulates <c>NaN</c>, the one value that differs from itself.
    /// </summary>
    private static IsolatedScript IndexedLoop(string instances, string read, string wrong) => IsolatedScript.Warm(
        $$"""
        (function (items) {
          var iterations = {{LoopIterations}};
          var total = 0;
          for (var pass = 0; pass < {{LoopIterations / InstanceCount}}; pass++) {
            for (var i = 0; i < {{InstanceCount}}; i++) {
              total += {{read}};
            }
          }
          if ({{wrong}}) throw new Error('unexpected total ' + total);
          return total;
        })(items)
        """,
        () => CreateEngine(Hierarchy + "\n" + instances));

    /// <summary>
    /// One row's script and its private engine: the shared hierarchy, then a loop whose body is nothing but
    /// the read under test. The read happens inside a function so the member node is a handler-tree node that
    /// warms like one in real code, and the accumulation keeps the result observable so nothing can be
    /// optimised away.
    /// </summary>
    private static IsolatedScript Loop(string read) => IsolatedScript.Warm(
        Engine.PrepareScript($$"""
            (function (obj) {
              var total = 0;
              for (var i = 0; i < {{LoopIterations}}; i++) {
                total += {{read}};
              }
              return total;
            })(leaf)
            """),
        static () => CreateEngine(Hierarchy));

    /// <summary>
    /// Each row owns an <see cref="Engine"/>, and an engine is <see cref="IDisposable"/>. BenchmarkDotNet runs
    /// every case in its own process, so this changes nothing about the measurement — it is here so the class
    /// does not model a lifecycle an embedder should not copy.
    /// </summary>
    [GlobalCleanup]
    public void GlobalCleanup()
    {
        _ownRead.Engine.Dispose();
        _directGetterRead.Engine.Dispose();
        _rootGetterRead.Engine.Dispose();
        _absentRead.Engine.Dispose();
        _directMethodCall.Engine.Dispose();
        _rootMethodCall.Engine.Dispose();
        _manyMethodCall.Engine.Dispose();
        _manyGetterRead.Engine.Dispose();
        _manyAbsentRead.Engine.Dispose();
        _alternatingAbsentRead.Engine.Dispose();
        _pairedAbsentRead.Engine.Dispose();
        _twoClassMethodCall.Engine.Dispose();
        _singleMethodCallIndexed.Engine.Dispose();
        _singleGetterReadIndexed.Engine.Dispose();
        _singleAbsentReadIndexed.Engine.Dispose();
        _builtinMethodCall.Engine.Dispose();
    }

    /// <summary>The floor: an own-property read, resolved in the receiver's own shape slot.</summary>
    [Benchmark(Baseline = true)]
    public JsValue OwnPropertyRead() => _ownRead.Run();

    /// <summary>The comparison: a getter one link up, the shape that already cached.</summary>
    [Benchmark]
    public JsValue DirectPrototypeGetterRead() => _directGetterRead.Run();

    /// <summary>The subject: the same getter, four links up.</summary>
    [Benchmark]
    public JsValue RootPrototypeGetterRead() => _rootGetterRead.Run();

    /// <summary>The walk to its end: a name nowhere on the chain, so every link is asked and none answers.</summary>
    [Benchmark]
    public JsValue AbsentNameRead() => _absentRead.Run();

    /// <summary>The comparison for the call lane: a method one link up.</summary>
    [Benchmark]
    public JsValue DirectPrototypeMethodCall() => _directMethodCall.Run();

    /// <summary>The subject for the call lane: the same method, four links up.</summary>
    [Benchmark]
    public JsValue RootPrototypeMethodCall() => _rootMethodCall.Run();

    /// <summary>The subject: a method one link up, on a different instance each time.</summary>
    [Benchmark]
    public JsValue ManyInstanceMethodCall() => _manyMethodCall.Run();

    /// <summary>The subject: a getter one link up, on a different instance each time.</summary>
    [Benchmark]
    public JsValue ManyInstanceGetterRead() => _manyGetterRead.Run();

    /// <summary>The subject: a name nowhere on the chain, on a different instance each time.</summary>
    [Benchmark]
    public JsValue ManyInstanceAbsentRead() => _manyAbsentRead.Run();

    /// <summary>Both entries of a site: the absent name, on objects of two layouts in turn.</summary>
    [Benchmark]
    public JsValue AlternatingLayoutAbsentRead() => _alternatingAbsentRead.Run();

    /// <summary>The same two layouts, two objects of each at a time.</summary>
    [Benchmark]
    public JsValue PairedLayoutAbsentRead() => _pairedAbsentRead.Run();

    /// <summary>Both entries of a site in the call lane: a method of the same name on objects of two classes in turn.</summary>
    [Benchmark]
    public JsValue TwoClassMethodCall() => _twoClassMethodCall.Run();

    /// <summary>The comparison for <see cref="ManyInstanceMethodCall"/>: the same script, one instance.</summary>
    [Benchmark]
    public JsValue SingleInstanceMethodCallIndexed() => _singleMethodCallIndexed.Run();

    /// <summary>The comparison for <see cref="ManyInstanceGetterRead"/>: the same script, one instance.</summary>
    [Benchmark]
    public JsValue SingleInstanceGetterReadIndexed() => _singleGetterReadIndexed.Run();

    /// <summary>The comparison for <see cref="ManyInstanceAbsentRead"/>: the same script, one instance.</summary>
    [Benchmark]
    public JsValue SingleInstanceAbsentReadIndexed() => _singleAbsentReadIndexed.Run();

    /// <summary>The changing receiver with a built-in prototype: <c>get</c> on 100 maps in turn.</summary>
    [Benchmark]
    public JsValue BuiltinReceiverMethodCall() => _builtinMethodCall.Run();
}
