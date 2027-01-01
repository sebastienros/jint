#nullable enable

using System.Reflection;
using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime.Interpreter;
using Jint.Runtime.Interpreter.Expressions;
using Jint.Runtime.Interpreter.Statements;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Tests.Runtime;

/// <summary>
/// Pins who owns a handler (<see cref="JintExpression"/>, <see cref="JintStatement"/> and what holds them): the engine
/// that built it. Engines that run one prepared program share its syntax tree, and of the handlers only those without
/// any state. The test looks at the objects themselves: it follows every field from each engine and compares what the
/// two reach.
/// </summary>
public class HandlerOwnershipTests
{
    /// <summary>
    /// One of each thing that builds or keeps handlers: hoisted, nested and dynamic functions, evals that reach the
    /// cache all engines share, classes with and without a constructor of their own, computed keys, destructuring,
    /// generators, async functions, and the literals whose handlers are constants. <c>tag</c> differs per engine, so a
    /// cache that answered for the other engine would also show in the result.
    /// </summary>
    private const string Code = """
        var log = [];
        function outer(n) {
            let sum = 0;
            const inner = x => x + n + tag;
            for (let i = 0; i < 3; i++) { { const y = i * 2; sum += inner(y); } }
            for (const v of [1, 2]) { sum += v; }
            for (const k in { a: 1, b: 2 }) { sum += k.length; }
            for (const { p = tag, q: [r = p] = [] } of [{}, { p: 1 }]) { sum += p + r; }
            try { throw tag; } catch (e) { sum += e; }
            try { throw { tag }; } catch ({ tag: e, f = e + tag }) { sum += f; }
            sum += pattern({ a: tag });
            return sum;
        }
        function pattern({ a, b = a + tag }, [c = tag, ...d] = [], ...[e = tag]) { ({ a, b = tag } = { a: c }); [d.x = tag] = []; return a + b + d.x + e; }
        function constant() { return 42; }
        function empty() { return [{}, []].length + -1 + (2 + 3); }
        var Base = class { #p = tag; field = tag + 1; static s = tag; static { this.t = tag; } get p() { return this.#p; } ['c' + 1]() { return tag; } };
        var Derived = class extends Base { m() { return super.c1() + this.field; } };
        function* gen() { yield tag; yield* [1, 2]; }
        async function later() { await null; log.push(tag); }
        var dynamic = new Function('a', 'return a + tag');
        var strictEval = '"use strict"; function add(a, b) { return a + b + tag; } let total = 0; for (let i = 0; i < 3; i++) { total = add(total, i); } total;';
        var results = [];
        for (var round = 0; round < 3; round++) {
            var { a: first = tag, ['b' + round]: second = tag } = { a: tag };
            var literal = { v: tag, ['k' + round]: tag, method() { return tag; }, get g() { return tag; } };
            var instance = new Derived();
            later();
            results.push(outer(round), constant(), empty(), instance.m(), instance.p, Base.s, Base.t, [...gen()].join('-'), dynamic(round),
                eval(strictEval), new Function('a', 'return a + tag')(round), first, second, literal.v + literal.method() + literal.g,
                `t${tag}`, /a+/.test('caat'));
        }
        results.join();
        """;

    // The handlers that all engines may share. The first two are what the static analysis leaves on the syntax tree, the
    // other two are static instances for `[]` and `{}`.
    private static readonly Type[] _stateless =
    [
        typeof(JintConstantExpression),
        typeof(ConstantStatement),
        typeof(JintArrayExpression.JintEmptyArrayExpression),
        typeof(JintObjectExpression.JintEmptyObjectExpression),
    ];

    [Test]
    public void EnginesRunningOnePreparedScriptShareNoHandlerWithState(
        [Values("AABB", "BBAA", "ABAB", "BABA")] string order,
        [Values] bool staticAnalysis)
    {
        var prepared = Engine.PrepareScript(Code, options: new ScriptPreparationOptions { StaticAnalysis = staticAnalysis });

        var a = CreateEngine(tag: 1);
        var b = CreateEngine(tag: 1000);
        var expectedA = CreateEngine(tag: 1).Evaluate(Code).AsString();
        var expectedB = CreateEngine(tag: 1000).Evaluate(Code).AsString();
        expectedA.Should().NotBe(expectedB);

        // An engine keeps the handlers of a script from its second run on.
        foreach (var name in order)
        {
            var isA = name == 'A';
            (isA ? a : b).Evaluate(prepared).AsString().Should().Be(isA ? expectedA : expectedB);
        }

        AssertNoHandlerWithStateIsShared(a, b, prepared.Program!, staticAnalysis);
    }

    [Test]
    public void EnginesImportingOnePreparedModuleShareNoHandlerWithState([Values] bool staticAnalysis)
    {
        var prepared = Engine.PrepareModule(
            Code.Replace("results.join();", "export const result = results.join();"),
            options: new ModulePreparationOptions { StaticAnalysis = staticAnalysis });

        var a = CreateEngine(tag: 1);
        var b = CreateEngine(tag: 1000);
        var results = new List<string>();
        foreach (var engine in new[] { a, b })
        {
            engine.Modules.Add("main", x => x.AddModule(prepared));
            results.Add(engine.Modules.Import("main").Get("result").AsString());
        }

        results[0].Should().Be(CreateEngine(tag: 1).Evaluate(Code).AsString());
        results[1].Should().Be(CreateEngine(tag: 1000).Evaluate(Code).AsString());
        AssertNoHandlerWithStateIsShared(a, b, prepared.Program!, staticAnalysis);
    }

    private static Engine CreateEngine(int tag) => new Engine().SetValue("tag", tag);

    private static void AssertNoHandlerWithStateIsShared(Engine a, Engine b, Program program, bool staticAnalysis)
    {
        var fromA = ObjectGraph.ReachableFrom(a);
        var fromB = ObjectGraph.ReachableFrom(b);

        // The walk found the handlers with caches of each engine, and the tree both run.
        fromA.OfType<JintIdentifierExpression>().Should().HaveCountGreaterThan(50);
        fromB.OfType<JintIdentifierExpression>().Should().HaveCountGreaterThan(50);
        fromA.Contains(program).Should().BeTrue();
        fromB.Contains(program).Should().BeTrue();

        // Types and not objects, because a failure would print everything that an engine holds.
        var shared = fromA.Where(fromB.Contains).ToList();
        TypesOf(shared.Where(IsHandler)).Should().BeSubsetOf(_stateless);
        TypesOf(shared.Where(BelongsToAnEngine)).Should().BeEmpty();

        // The same from the side of the tree, which outlives both engines.
        var fromTree = ObjectGraph.ReachableFrom(program);
        TypesOf(fromTree.Where(BelongsToAnEngine)).Should().BeEmpty();
        var onTree = TypesOf(fromTree.Where(IsHandler));
        if (staticAnalysis)
        {
            onTree.Should().BeEquivalentTo([typeof(JintConstantExpression), typeof(ConstantStatement)]);
        }
        else
        {
            onTree.Should().BeEmpty();
        }
    }

    [Test]
    public void AHandlerThatEnginesShareCannotKeepState()
    {
        foreach (var type in _stateless)
        {
            ObjectGraph.InstanceFieldsOf(type).Where(f => !f.IsInitOnly).Select(f => $"{type.Name}.{f.Name}")
                .Should().BeEmpty("engines share the instance, also on different threads");
        }
    }

    private static List<Type> TypesOf(IEnumerable<object> objects) => objects.Select(x => x.GetType()).Distinct().ToList();

    private static bool IsHandler(object candidate)
        => candidate is JintExpression or JintStatement or JintStatementList or JintFunctionDefinition or ClassDefinition or DestructuringPatternHandler or ParameterListHandler;

    private static bool BelongsToAnEngine(object candidate) => candidate is Engine or Environment or ObjectInstance;

    /// <summary>
    /// The objects that strong references lead to. It follows the fields of the types of Jint and Acornima, the
    /// elements of arrays and of the collections of the runtime, and the targets of delegates.
    /// </summary>
    private static class ObjectGraph
    {
        private static readonly Dictionary<Type, FieldInfo[]> _followed = new();
        private static readonly Lock _lock = new();

        public static HashSet<object> ReachableFrom(object root)
        {
            lock (_lock)
            {
                var visited = new HashSet<object>(ByReference.Instance);
                var pending = new Stack<object>();
                pending.Push(root);
                while (pending.Count > 0)
                {
                    var current = pending.Pop();
                    if (current is Delegate { Target: { } target })
                    {
                        pending.Push(target);
                        continue;
                    }

                    var type = current.GetType();
                    if (!IsFollowed(type) || (!type.IsValueType && !visited.Add(current)))
                    {
                        continue;
                    }

                    if (current is Array array)
                    {
                        if (HoldsReferences(type.GetElementType()!))
                        {
                            foreach (var element in array)
                            {
                                Push(element);
                            }
                        }

                        continue;
                    }

                    if (current is JsObject { ShapeOfOrNull: { } shape } shaped)
                    {
                        // The slots inside the object are an inline array, of which reflection sees the first only.
                        for (var i = 0; i < shape.SlotCount; i++)
                        {
                            Push(shaped.GetSlot(i));
                        }
                    }

                    foreach (var field in FollowedFieldsOf(type))
                    {
                        Push(field.GetValue(current));
                    }
                }

                return visited;

                void Push(object? value)
                {
                    if (value is not null)
                    {
                        pending.Push(value);
                    }
                }
            }
        }

        public static IEnumerable<FieldInfo> InstanceFieldsOf(Type type)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                foreach (var field in current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    yield return field;
                }
            }
        }

        private static FieldInfo[] FollowedFieldsOf(Type type)
        {
            if (!_followed.TryGetValue(type, out var fields))
            {
                _followed[type] = fields = InstanceFieldsOf(type).Where(f => HoldsReferences(f.FieldType) && !IsInlineArray(f.FieldType)).ToArray();
            }

            return fields;
        }

        private static bool IsFollowed(Type type)
            => type.IsArray
               || type.Assembly == typeof(Engine).Assembly
               || type.Assembly == typeof(Node).Assembly
               || type.Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true
               || (type.IsValueType && type.IsGenericType);

        private static bool HoldsReferences(Type type)
            => !type.IsPrimitive && !type.IsEnum && !type.IsPointer && !typeof(MemberInfo).IsAssignableFrom(type) && type != typeof(string);

        private static bool IsInlineArray(Type type)
            => type.IsValueType && type.GetCustomAttributes(inherit: false).Any(x => string.Equals(x.GetType().Name, "InlineArrayAttribute", StringComparison.Ordinal));

        private sealed class ByReference : IEqualityComparer<object>
        {
            public static readonly ByReference Instance = new();

            bool IEqualityComparer<object>.Equals(object? x, object? y) => ReferenceEquals(x, y);

            int IEqualityComparer<object>.GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
