#nullable enable

using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime.Environments;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Tests.Runtime;

/// <summary>
/// How the declarations of a script's top level are stored: what <see cref="GlobalLexicalSlotTests"/> cannot see.
/// </summary>
public class GlobalLexicalSlotInternalsTests
{
    private static GlobalDeclarativeEnvironment Record(Engine engine) => engine.Realm.GlobalEnv._declarativeRecord;

    private static Binding BindingOf(Engine engine, string name)
    {
        Record(engine).TryFind(name, out var segment, out var slot).Should().BeTrue();
        return segment!._slots![slot];
    }

    [Test]
    public void AnEngineThatHasDeclaredNothingHasNoSegment()
    {
        var engine = new Engine();
        engine.Execute("var a = 1; function f() { let local = 1; return local; } f(); { let inBlock = 1; }");

        Record(engine).LastSegment.Should().BeNull();
        Record(engine).HasBindings().Should().BeFalse();
    }

    [Test]
    public void EveryScriptThatDeclaresSomethingAddsOneSegmentThatNeverMoves()
    {
        var engine = new Engine();
        engine.Execute("let a = 1, b = 2; const c = 3; class D { }");
        var first = Record(engine).LastSegment!;
        var slots = first._slots;

        engine.Execute("a += b; var v = c;");
        Record(engine).LastSegment.Should().BeSameAs(first);

        for (var i = 0; i < 20; i++)
        {
            engine.Execute($"let e{i} = a++;");
        }

        first._slots.Should().BeSameAs(slots, "a lane holds a reference into the array while a right-hand side runs");
        first._dictionary.Should().BeNull();
        Record(engine).Count.Should().Be(24);

        var count = 0;
        var segment = Record(engine).LastSegment;
        for (; segment!.Previous is not null; segment = segment.Previous)
        {
            count++;
        }

        count.Should().Be(20);
        segment.Should().BeSameAs(first);
    }

    [Test]
    public void EnginesShareTheNamesOfAPreparedScriptAndNotItsSlots()
    {
        var script = Engine.PrepareScript("let a = 1; const b = 'text';");
        Engine first = new(), second = new();
        first.Execute(script);
        second.Execute(script);

        Record(first).LastSegment!._slotNames.Should().BeSameAs(Record(second).LastSegment!._slotNames);
        Record(first).LastSegment!._slots.Should().NotBeSameAs(Record(second).LastSegment!._slots);
        first.Execute("a = 2;");
        second.Evaluate("a").AsNumber().Should().Be(1);
    }

    /// <summary>
    /// The lanes write a number as they do to a local.
    /// </summary>
    [TestCase("total = total + 1;")]
    [TestCase("total += 1;")]
    [TestCase("total++;")]
    public void AFunctionStoresANumberUnboxed(string statement)
    {
        var engine = new Engine();
        engine.Execute($"let total = 0.5; function f() {{ {statement} }} f(); f();");

        BindingOf(engine, "total").IsUnboxedNumber.Should().BeTrue();
        engine.Evaluate("total").AsNumber().Should().Be(2.5);
    }

    /// <summary>
    /// A host, a later script and a snapshot read these bindings, so none of them ever holds a string that the next append
    /// extends in place. A local of a function does, which is the control.
    /// </summary>
    [Test]
    public void ABindingOfAScriptNeverOwnsAString()
    {
        var engine = new Engine();
        engine.Execute("""
            let s = '', t = 'x';
            function append() { for (var i = 0; i < 50; i++) { s += 'abc'; var last = s += 'd'; t = s; t += '!'; } }
            const nested = () => { for (let i = 0; i < 50; i++) { const y = i; s += y; } };
            """);
        Check();
        engine.Execute("append(); nested();");
        Check();
        engine.Execute("for (var i = 0; i < 50; i++) { s += 'e'; t += s.length; } s += s;");
        Check();
        engine.Execute("s = 'fresh'; s += 'e'; s += 'f';");
        Check();
        engine.Evaluate("s").AsString().Should().Be("freshef");

        var closure = (ScriptFunction) engine.Evaluate("(function () { var own = ''; own += 'a'; own += 'b'; return () => own; })()");
        ((DeclarativeEnvironment) closure._environment!)._slots.Should().Contain(binding => binding.OwnsString);

        void Check()
        {
            for (var segment = Record(engine).LastSegment; segment is not null; segment = segment.Previous)
            {
                foreach (var binding in segment._slots!)
                {
                    binding.OwnsString.Should().BeFalse();
                    binding.MutableAndMayOwnString.Should().BeFalse();
                }
            }
        }
    }

    /// <summary>
    /// All sites in global code that find a name in one segment share its path, and one of them then runs somewhere else.
    /// </summary>
    [Test]
    public void ASiteThatLeavesGlobalCodeDoesNotTakeTheOthersAlong()
    {
        var engine = new Engine();
        engine.Execute("let w = 0, x = 1;");
        var name = new Environment.BindingName("x");
        var global = engine.Realm.GlobalEnv;
        var segment = Record(engine).LastSegment;
        var nested = NewScope(engine, global, "a");
        var shared = segment!.PathInGlobalCode(global);

        SlotLocationCache first = new(), second = new();
        for (var round = 0; round < 3; round++)
        {
            Resolve(ref first, global);
            Resolve(ref second, global);
            Resolve(ref first, nested);
            shared.IsPinned(engine, global).Should().BeTrue();
            shared.IsPinned(engine, nested).Should().BeFalse();
            shared.Holder.Should().BeSameAs(segment);
            Resolve(ref second, global);
            Resolve(ref first, global);
        }

        segment.PathInGlobalCode(global).Should().BeSameAs(shared);

        void Resolve(ref SlotLocationCache cache, Environment env)
        {
            cache.TryResolve(engine, env, name, out var holder, out var slot).Should().BeTrue();
            holder.Should().BeSameAs(segment);
            slot.Should().Be(1);
        }
    }

    /// <summary>
    /// A path passes any number of scopes, but not the object of a <c>with</c> statement. A site inside one keeps no location:
    /// with one, each of its reads would try the path in vain before it walks the chain, and try to remember it again after.
    /// </summary>
    [Test]
    public void ASiteWithoutAPathToTheGlobalEnvironmentStopsTrying([Range(1, 8)] int hops, [Values] bool insideWith, [Values] bool byRead)
    {
        var engine = new Engine();
        engine.Execute("let w = 0, x = 1;");
        var name = new Environment.BindingName("x");
        var global = engine.Realm.GlobalEnv;
        var segment = Record(engine).LastSegment!;
        Environment env = global;
        for (var i = 0; i < hops; i++)
        {
            env = i == 0 && insideWith
                ? JintEnvironment.NewObjectEnvironment(engine, new JsObject(engine), env, provideThis: true, withEnvironment: true)
                : NewScope(engine, env, "a");
        }

        var hasPath = !insideWith;
        var cache = new SlotLocationCache();
        for (var round = 0; round < 3; round++)
        {
            if (byRead)
            {
                cache.Remember(engine, env, global, segment, slotIndex: 1);
                cache.HasLocation.Should().Be(hasPath);
                cache.IsGlobalOutOfReach.Should().Be(!hasPath);
            }

            cache.TryResolve(engine, env, name, out var holder, out _).Should().Be(hasPath);
            holder.Should().BeSameAs(hasPath ? segment : null);
            cache.HasLocation.Should().Be(hasPath);
        }

        // an eval source can run in a function whose local has the name as well
        var function = NewScope(engine, global, "x");
        cache.Remember(engine, NewScope(engine, function, "a"), function, slotIndex: 0);
        cache.HasLocation.Should().BeTrue();
        cache.FindPinned(engine, function).Should().BeSameAs(function);
        cache.TryResolve(engine, function, name, out var local, out var slot).Should().BeTrue();
        local.Should().BeSameAs(function);
        slot.Should().Be(0);
    }

    private static DeclarativeEnvironment NewScope(Engine engine, Environment outer, string name)
    {
        var scope = JintEnvironment.NewDeclarativeEnvironment(engine, outer);
        scope._slotNames = [name];
        scope._slots = new Binding[1];
        return scope;
    }

    [Test]
    public void ARestoreEndsEveryPathAndASiteStaysReady()
    {
        var engine = new Engine();
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        var script = Engine.PrepareScript("let x = 1;");
        var name = new Environment.BindingName("x");
        var global = engine.Realm.GlobalEnv;
        var nested = JintEnvironment.NewDeclarativeEnvironment(engine, global);
        SlotLocationCache inGlobalCode = new(), inFunction = new();

        for (var round = 0; round < 3; round++)
        {
            engine.Execute(script);
            var segment = Record(engine).LastSegment;
            inGlobalCode.TryResolve(engine, global, name, out var holder, out _).Should().BeTrue();
            holder.Should().BeSameAs(segment);
            inFunction.TryResolve(engine, nested, name, out holder, out _).Should().BeTrue();
            holder.Should().BeSameAs(segment);

            engine.Advanced.RestoreGlobalSnapshot(snapshot);

            inGlobalCode.FindPinned(engine, global).Should().BeNull();
            inFunction.FindPinned(engine, nested).Should().BeNull();
        }
    }

#if NET
    [Test]
    public void ASiteInGlobalCodeFindsItsSlotWithoutAllocating()
    {
        var engine = new Engine();
        engine.Execute("let x = 1;");
        var name = new Environment.BindingName("x");
        var global = engine.Realm.GlobalEnv;
        var first = new SlotLocationCache();
        first.TryResolve(engine, global, name, out _, out _).Should().BeTrue();

        var before = GC.GetAllocatedBytesForCurrentThread();
        var found = 0;
        for (var i = 0; i < 100; i++)
        {
            var site = new SlotLocationCache();
            if (site.TryResolve(engine, global, name, out _, out _) && site.TryResolve(engine, global, name, out _, out _))
            {
                found++;
            }
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        found.Should().Be(100);
        allocated.Should().Be(0, "the sites of global code share the path of the segment");
    }
#endif
}
