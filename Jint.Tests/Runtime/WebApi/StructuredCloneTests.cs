#if NET8_0_OR_GREATER
#nullable enable

using System.Reflection;
using Jint.Native;
using Jint.Native.Intl;
using Jint.Native.Object;
using Jint.Native.Temporal;
using Jint.Runtime;

namespace Jint.Tests.Runtime.WebApi;

/// <summary>
/// <c>structuredClone</c> as the HTML Standard specifies it —
/// https://html.spec.whatwg.org/multipage/structured-data.html#dom-structuredclone.
/// </summary>
public class StructuredCloneTests
{
    private static Engine WebEngine()
    {
        var engine = new Engine(options => options.UseWebApis(WebApiFeatures.StructuredClone));

        // Every "does this throw, and with what?" assertion goes through this, so a DataCloneError is
        // distinguished from the TypeError the argument conversion raises.
        engine.Execute("function err(f) { try { f(); return 'no error'; } catch (e) { return e.name; } }");
        return engine;
    }

    private static string Err(Engine engine, string body) => engine.Evaluate("err(function() { " + body + " })").AsString();

    /// <summary>
    /// The same engine plus the File API, for the <c>Blob</c> and <c>File</c> serialization steps.
    /// </summary>
    private static Engine FileEngine()
    {
        var engine = new Engine(options => options.UseWebApis(WebApiFeatures.StructuredClone | WebApiFeatures.Files));
        engine.Execute("function err(f) { try { f(); return 'no error'; } catch (e) { return e.name; } }");
        return engine;
    }

    // ---------------------------------------------------------------- the function itself

    [Test]
    public void IsAWebIdlOperationOnTheGlobal()
    {
        var engine = WebEngine();

        engine.Evaluate("typeof structuredClone").AsString().Should().Be("function");
        engine.Evaluate("structuredClone.name").AsString().Should().Be("structuredClone");
        engine.Evaluate("structuredClone.length").AsNumber().Should().Be(1);

        // An operation is not a constructor.
        Err(engine, "new structuredClone(1)").Should().Be("TypeError");
    }

    [Test]
    public void RequiresTheValueArgument()
    {
        var engine = WebEngine();

        Err(engine, "structuredClone()").Should().Be("TypeError");

        // ... but an explicit undefined is a value like any other.
        engine.Evaluate("structuredClone(undefined) === undefined").AsBoolean().Should().BeTrue();
    }

    // ---------------------------------------------------------------- primitives

    [TestCase("undefined")]
    [TestCase("null")]
    [TestCase("true")]
    [TestCase("42")]
    [TestCase("'text'")]
    [TestCase("123456789012345678901234567890n")]
    public void ReturnsAPrimitiveAsItself(string expression)
    {
        var engine = WebEngine();

        engine.Evaluate($"structuredClone({expression}) === {expression} || Object.is(structuredClone({expression}), {expression})")
            .AsBoolean().Should().BeTrue();
    }

    [Test]
    public void PreservesNegativeZeroAndNaN()
    {
        var engine = WebEngine();

        engine.Evaluate("Object.is(structuredClone(-0), -0)").AsBoolean().Should().BeTrue();
        engine.Evaluate("Number.isNaN(structuredClone(NaN))").AsBoolean().Should().BeTrue();
        engine.Evaluate("structuredClone(Infinity)").AsNumber().Should().Be(double.PositiveInfinity);
    }

    [Test]
    public void RefusesASymbol()
    {
        var engine = WebEngine();

        Err(engine, "structuredClone(Symbol('x'))").Should().Be("DataCloneError");
        Err(engine, "structuredClone({ s: Symbol('x') })").Should().Be("DataCloneError");
    }

    // ---------------------------------------------------------------- ordinary objects

    [Test]
    public void ClonesTheOwnEnumerableStringKeyedProperties()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var source = { a: 1, b: 'two', c: { deep: true } };
            Object.defineProperty(source, 'hidden', { value: 'no', enumerable: false });
            source[Symbol('key')] = 'no';
            var clone = structuredClone(source);");

        engine.Evaluate("clone !== source").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.a").AsNumber().Should().Be(1);
        engine.Evaluate("clone.b").AsString().Should().Be("two");
        engine.Evaluate("clone.c.deep").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.c !== source.c").AsBoolean().Should().BeTrue();

        // Neither a non-enumerable property nor a symbol-keyed one is in EnumerableOwnProperties.
        engine.Evaluate("'hidden' in clone").AsBoolean().Should().BeFalse();
        engine.Evaluate("Object.getOwnPropertySymbols(clone).length").AsNumber().Should().Be(0);
    }

    [Test]
    public void RecreatesEveryPropertyAsAPlainDataProperty()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var source = {};
            Object.defineProperty(source, 'frozen', { value: 1, enumerable: true, writable: false, configurable: false });
            var descriptor = Object.getOwnPropertyDescriptor(structuredClone(source), 'frozen');");

        // CreateDataProperty, so the clone's attributes are the defaults whatever the source's were.
        engine.Evaluate("descriptor.value").AsNumber().Should().Be(1);
        engine.Evaluate("descriptor.writable").AsBoolean().Should().BeTrue();
        engine.Evaluate("descriptor.enumerable").AsBoolean().Should().BeTrue();
        engine.Evaluate("descriptor.configurable").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void GivesEveryCloneTheCurrentRealmsObjectPrototype()
    {
        var engine = WebEngine();

        // A class instance loses its prototype: the algorithm records properties, never the [[Prototype]].
        engine.Execute("class Point { constructor() { this.x = 1; } greet() { return 'hi'; } } var clone = structuredClone(new Point());");
        engine.Evaluate("Object.getPrototypeOf(clone) === Object.prototype").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone instanceof Point").AsBoolean().Should().BeFalse();
        engine.Evaluate("clone.x").AsNumber().Should().Be(1);

        // And a null-prototype object gains one: deserialization creates "a new Object in targetRealm".
        engine.Execute("var bare = Object.create(null); bare.a = 1; var bareClone = structuredClone(bare);");
        engine.Evaluate("Object.getPrototypeOf(bareClone) === Object.prototype").AsBoolean().Should().BeTrue();
        engine.Evaluate("bareClone.a").AsNumber().Should().Be(1);
    }

    [Test]
    public void InvokesGettersAndClonesWhatTheyReturn()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var calls = 0;
            var source = { get value() { calls++; return { nested: calls }; } };
            var clone = structuredClone(source);");

        engine.Evaluate("calls").AsNumber().Should().Be(1);
        engine.Evaluate("clone.value.nested").AsNumber().Should().Be(1);

        // The clone holds the produced value as data, so reading it again does not re-run the getter.
        engine.Evaluate("clone.value").AsObject().Should().BeSameAs(engine.Evaluate("clone.value").AsObject());
        engine.Evaluate("calls").AsNumber().Should().Be(1);
    }

    [Test]
    public void WalksDepthFirstInPropertyOrder()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var order = [];
            var source = {
                get a() { order.push('a'); return { get inner() { order.push('inner'); return 1; } }; },
                get b() { order.push('b'); return 2; }
            };
            structuredClone(source);");

        // A value's own graph is finished before its next sibling is read, which is the order the
        // specification's recursion produces and the only order a getter can tell apart.
        engine.Evaluate("order.join(',')").AsString().Should().Be("a,inner,b");
    }

    [Test]
    public void SkipsAKeyAnEarlierGetterDeleted()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var source = { get a() { delete this.b; return 1; }, b: 2 };
            var clone = structuredClone(source);");

        // The key list is snapshot up front, so 'b' is still on it — the HasOwnProperty re-check is what
        // keeps it out of the clone.
        engine.Evaluate("clone.a").AsNumber().Should().Be(1);
        engine.Evaluate("'b' in clone").AsBoolean().Should().BeFalse();
    }

    [Test]
    public void PropagatesWhatAGetterThrows()
    {
        var engine = WebEngine();

        Err(engine, "structuredClone({ get boom() { throw new RangeError('nope'); } })").Should().Be("RangeError");
    }

    // ---------------------------------------------------------------- identity and cycles

    [Test]
    public void PreservesCyclesThroughTheMemoryMap()
    {
        var engine = WebEngine();

        engine.Execute("var source = { name: 'root' }; source.self = source; var clone = structuredClone(source);");

        engine.Evaluate("clone.self === clone").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone !== source").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void PreservesSharedIdentity()
    {
        var engine = WebEngine();

        engine.Execute("var shared = { v: 1 }; var clone = structuredClone({ x: shared, y: shared, z: [shared] });");

        engine.Evaluate("clone.x === clone.y").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.z[0] === clone.x").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.x !== shared").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void GivesEachCallItsOwnMemory()
    {
        var engine = WebEngine();

        engine.Execute("var source = { a: 1 };");
        engine.Evaluate("structuredClone(source) !== structuredClone(source)").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void ClonesADeeplyNestedGraphWithoutOverflowingTheStack()
    {
        var engine = WebEngine();

        // The specification's algorithm recurses once per edge and bounds nothing; a native stack overflow
        // takes the process down rather than raising something a host can catch, so the walk is iterative and
        // this depth simply works.
        engine.Execute(@"
            var root = {};
            var cursor = root;
            for (var i = 0; i < 100000; i++) { cursor.next = {}; cursor = cursor.next; }
            var clone = structuredClone(root);
            var depth = 0;
            for (var node = clone; node.next; node = node.next) { depth++; }");

        engine.Evaluate("depth").AsNumber().Should().Be(100000);
        engine.Evaluate("clone !== root").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void ClonesADeeplyNestedArrayAndMapChainWithoutOverflowingTheStack()
    {
        var engine = WebEngine();

        // The array and Map frames are separate from the plain-object one, so they get their own depth pin.
        engine.Execute(@"
            var arrayRoot = [];
            var arrayCursor = arrayRoot;
            var mapRoot = new Map();
            var mapCursor = mapRoot;
            for (var i = 0; i < 100000; i++) {
                var nextArray = []; arrayCursor.push(nextArray); arrayCursor = nextArray;
                var nextMap = new Map(); mapCursor.set('next', nextMap); mapCursor = nextMap;
            }
            var arrayClone = structuredClone(arrayRoot);
            var mapClone = structuredClone(mapRoot);
            var arrayDepth = 0;
            for (var a = arrayClone; a.length; a = a[0]) { arrayDepth++; }
            var mapDepth = 0;
            for (var m = mapClone; m.size; m = m.get('next')) { mapDepth++; }");

        engine.Evaluate("arrayDepth").AsNumber().Should().Be(100000);
        engine.Evaluate("mapDepth").AsNumber().Should().Be(100000);
    }

    // ---------------------------------------------------------------- installation

    [Test]
    public void IsInstalledOnlyWhenTheFeatureIsNamed()
    {
        new Engine().Evaluate("typeof structuredClone").AsString().Should().Be("undefined");
        new Engine(options => options.UseWebApis(WebApiFeatures.Console)).Evaluate("typeof structuredClone").AsString().Should().Be("undefined");
        new Engine(options => options.UseWebApis()).Evaluate("typeof structuredClone").AsString().Should().Be("function");
    }

    [Test]
    public void IsAnUnmaterializedLazyGlobalWithTheWebIdlAttributes()
    {
        var engine = WebEngine();
        var descriptor = engine.Realm.GlobalObject.GetOwnProperty("structuredClone");

        descriptor.Should().BeOfType<Jint.Runtime.Descriptors.Specialized.LazyPropertyDescriptor<Realm>>();
        descriptor._value.Should().BeNull();

        // A WebIDL operation on the global is writable, enumerable and configurable.
        descriptor.Writable.Should().BeTrue();
        descriptor.Enumerable.Should().BeTrue();
        descriptor.Configurable.Should().BeTrue();
    }

    [Test]
    public void DoesNotReachIntoAShadowRealm()
    {
        var engine = WebEngine();

        engine.Evaluate("new ShadowRealm().evaluate('typeof structuredClone')").AsString().Should().Be("undefined");
        engine.Evaluate("typeof structuredClone").AsString().Should().Be("function");
    }

    [Test]
    public void SurvivesAGlobalSnapshotRestore()
    {
        var engine = WebEngine();
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();

        engine.Execute("var kept = structuredClone({ a: 1 });");
        engine.Realm.GlobalObject.GetOwnProperty("structuredClone")._value.Should().NotBeNull();

        engine.Advanced.RestoreGlobalSnapshot(snapshot);

        engine.Realm.GlobalObject.GetOwnProperty("structuredClone")._value.Should().BeNull();
        engine.Evaluate("structuredClone({ a: 1 }).a").AsNumber().Should().Be(1);
        engine.Evaluate("typeof kept").AsString().Should().Be("undefined");
    }

    // ---------------------------------------------------------------- arrays

    [Test]
    public void ClonesAnArrayWithItsLengthHolesAndExtraProperties()
    {
        var engine = WebEngine();

        engine.Execute("var source = [1, , 3]; source.extra = 'x'; source.length = 5; var clone = structuredClone(source);");

        engine.Evaluate("Array.isArray(clone)").AsBoolean().Should().BeTrue();
        engine.Evaluate("Object.getPrototypeOf(clone) === Array.prototype").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.length").AsNumber().Should().Be(5);
        engine.Evaluate("clone[0]").AsNumber().Should().Be(1);
        engine.Evaluate("1 in clone").AsBoolean().Should().BeFalse();
        engine.Evaluate("clone[2]").AsNumber().Should().Be(3);
        engine.Evaluate("clone.extra").AsString().Should().Be("x");
    }

    [Test]
    public void ClonesNestedArrays()
    {
        var engine = WebEngine();

        engine.Execute("var clone = structuredClone([[1, [2, [3]]], { a: [4] }]);");

        engine.Evaluate("clone[0][1][1][0]").AsNumber().Should().Be(3);
        engine.Evaluate("clone[1].a[0]").AsNumber().Should().Be(4);
    }

    // ---------------------------------------------------------------- Date, RegExp, boxed primitives

    [Test]
    public void ClonesADateByItsTimeValue()
    {
        var engine = WebEngine();

        engine.Evaluate("structuredClone(new Date(1234567890123)).getTime()").AsNumber().Should().Be(1234567890123d);
        engine.Evaluate("Number.isNaN(structuredClone(new Date(NaN)).getTime())").AsBoolean().Should().BeTrue();
        engine.Evaluate("structuredClone(new Date(0)) instanceof Date").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void ClonesARegExpBySourceAndFlagsButNotLastIndex()
    {
        var engine = WebEngine();

        engine.Execute("var source = /a(b+)c/gi; source.lastIndex = 5; var clone = structuredClone(source);");

        engine.Evaluate("clone.source").AsString().Should().Be("a(b+)c");
        engine.Evaluate("clone.flags").AsString().Should().Be("gi");

        // [[OriginalSource]] and [[OriginalFlags]] serialize; lastIndex does not, so the clone starts at 0.
        engine.Evaluate("clone.lastIndex").AsNumber().Should().Be(0);
        engine.Evaluate("clone.exec('xxABBBC')[1]").AsString().Should().Be("BBB");
        engine.Evaluate("clone instanceof RegExp").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void ClonesABoxedPrimitiveByItsDataSlot()
    {
        var engine = WebEngine();

        engine.Evaluate("typeof structuredClone(new Number(3))").AsString().Should().Be("object");
        engine.Evaluate("structuredClone(new Number(3)).valueOf()").AsNumber().Should().Be(3);
        engine.Evaluate("structuredClone(new String('hi')).valueOf()").AsString().Should().Be("hi");
        engine.Evaluate("structuredClone(new Boolean(true)).valueOf()").AsBoolean().Should().BeTrue();
        engine.Evaluate("structuredClone(Object(7n)).valueOf() === 7n").AsBoolean().Should().BeTrue();

        // The data slot is all that is recorded: a boxed primitive's own properties are not walked.
        engine.Execute("var boxed = new Number(3); boxed.tag = 'x';");
        engine.Evaluate("structuredClone(boxed).tag === undefined").AsBoolean().Should().BeTrue();
    }

    // ---------------------------------------------------------------- Map and Set

    [Test]
    public void ClonesAMapWithItsEntriesInOrder()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var key = { id: 1 };
            var source = new Map([['a', 1], [key, { v: 2 }], [3, 'three']]);
            var clone = structuredClone(source);");

        engine.Evaluate("clone instanceof Map").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.size").AsNumber().Should().Be(3);
        engine.Evaluate("Array.from(clone.keys()).map(function(k) { return typeof k; }).join(',')").AsString()
            .Should().Be("string,object,number");
        engine.Evaluate("clone.get('a')").AsNumber().Should().Be(1);
        engine.Evaluate("clone.has(key)").AsBoolean().Should().BeFalse();
        engine.Evaluate("Array.from(clone.values())[1].v").AsNumber().Should().Be(2);
    }

    [Test]
    public void ClonesASetWithItsValuesInOrder()
    {
        var engine = WebEngine();

        engine.Execute("var clone = structuredClone(new Set(['a', 2, { v: 3 }]));");

        engine.Evaluate("clone instanceof Set").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.size").AsNumber().Should().Be(3);
        engine.Evaluate("Array.from(clone)[2].v").AsNumber().Should().Be(3);
    }

    [Test]
    public void LetsACollectionContainItself()
    {
        var engine = WebEngine();

        // The container is registered in memory before its contents are walked, which is what makes this
        // terminate at all.
        engine.Execute("var map = new Map(); map.set('self', map); var mapClone = structuredClone(map);");
        engine.Evaluate("mapClone.get('self') === mapClone").AsBoolean().Should().BeTrue();

        engine.Execute("var set = new Set(); set.add(set); var setClone = structuredClone(set);");
        engine.Evaluate("setClone.has(setClone)").AsBoolean().Should().BeTrue();
    }

    // ---------------------------------------------------------------- errors

    [TestCase("Error")]
    [TestCase("EvalError")]
    [TestCase("RangeError")]
    [TestCase("ReferenceError")]
    [TestCase("SyntaxError")]
    [TestCase("TypeError")]
    [TestCase("URIError")]
    public void KeepsAWhitelistedErrorName(string name)
    {
        var engine = WebEngine();

        engine.Execute($"var clone = structuredClone(new {name}('boom'));");

        engine.Evaluate("clone.name").AsString().Should().Be(name);
        engine.Evaluate($"clone instanceof {name}").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.message").AsString().Should().Be("boom");
    }

    [Test]
    public void ReducesAnyOtherErrorNameToError()
    {
        var engine = WebEngine();

        engine.Execute("var renamed = new TypeError('x'); renamed.name = 'MyError'; var clone = structuredClone(renamed);");
        engine.Evaluate("clone.name").AsString().Should().Be("Error");
        engine.Evaluate("Object.getPrototypeOf(clone) === Error.prototype").AsBoolean().Should().BeTrue();

        // AggregateError is not on the list either, and its `errors` is not carried.
        engine.Execute("var aggregate = structuredClone(new AggregateError([new Error('inner')], 'outer'));");
        engine.Evaluate("aggregate.name").AsString().Should().Be("Error");
        engine.Evaluate("aggregate.message").AsString().Should().Be("outer");
        engine.Evaluate("aggregate.errors === undefined").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void CarriesOnlyTheErrorsNameMessageCauseAndStack()
    {
        var engine = WebEngine();

        engine.Execute("var source = new TypeError('boom'); source.extra = 'dropped'; var clone = structuredClone(source);");

        // An Error's serialization walks no property list, so nothing but the four recorded fields survives.
        engine.Evaluate("clone.extra === undefined").AsBoolean().Should().BeTrue();

        // `message` comes back as a writable, non-enumerable, configurable own property.
        engine.Evaluate("Object.keys(clone).length").AsNumber().Should().Be(0);
        engine.Evaluate("Object.getOwnPropertyDescriptor(clone, 'message').enumerable").AsBoolean().Should().BeFalse();
        engine.Evaluate("Object.getOwnPropertyDescriptor(clone, 'message').writable").AsBoolean().Should().BeTrue();

        // The stack is the "interesting accompanying data" both specifications invite a user agent to carry,
        // and it is the source's, not the clone site's.
        engine.Evaluate("clone.stack").AsString().Should().Be(engine.Evaluate("source.stack").AsString());
    }

    [Test]
    public void OmitsAnAbsentOrAccessorMessage()
    {
        var engine = WebEngine();

        // An error with no own message inherits Error.prototype.message, and the clone must not turn that
        // into an own property.
        engine.Execute("var clone = structuredClone(new Error());");
        engine.Evaluate("Object.getOwnPropertyDescriptor(clone, 'message') === undefined").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.message").AsString().Should().Be("");

        // An accessor `message` is read as undefined rather than invoked.
        engine.Execute(@"
            var invoked = false;
            var source = new Error('ignored');
            Object.defineProperty(source, 'message', { get: function() { invoked = true; return 'from getter'; }, configurable: true });
            var accessorClone = structuredClone(source);");
        engine.Evaluate("invoked").AsBoolean().Should().BeFalse();
        engine.Evaluate("Object.getOwnPropertyDescriptor(accessorClone, 'message') === undefined").AsBoolean().Should().BeTrue();
    }

    [TestCase("Error")]
    [TestCase("EvalError")]
    [TestCase("RangeError")]
    [TestCase("ReferenceError")]
    [TestCase("SyntaxError")]
    [TestCase("TypeError")]
    [TestCase("URIError")]
    public void CarriesTheErrorsCause(string name)
    {
        var engine = WebEngine();

        engine.Execute($"var source = new {name}('Error message here', {{ cause: 'my cause' }}); source.foo = 'testing'; var clone = structuredClone(source);");

        engine.Evaluate("clone.cause").AsString().Should().Be("my cause");
        engine.Evaluate("clone.name").AsString().Should().Be(name);
        engine.Evaluate("clone.message").AsString().Should().Be("Error message here");

        // A property the script put there itself is still not carried: `cause` rides the error's own
        // serialization, not a property walk.
        engine.Evaluate("clone.foo === undefined").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void GivesTheCloneNoCauseWhenTheSourceHasNone()
    {
        var engine = WebEngine();

        // `new Error(message)` installs no `cause` at all, and neither does Error.prototype, so the clone
        // must not invent one — `'cause' in clone` stays false rather than becoming a property holding
        // undefined.
        engine.Execute("var clone = structuredClone(new Error('boom'));");
        engine.Evaluate("'cause' in clone").AsBoolean().Should().BeFalse();
        engine.Evaluate("clone.cause === undefined").AsBoolean().Should().BeTrue();

        // An explicit `undefined` cause is a property, and survives as one.
        engine.Execute("var explicitClone = structuredClone(new Error('boom', { cause: undefined }));");
        engine.Evaluate("'cause' in explicitClone").AsBoolean().Should().BeTrue();
        engine.Evaluate("explicitClone.cause === undefined").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void GivesTheCauseTheAttributesTheLanguageWouldHave()
    {
        var engine = WebEngine();

        engine.Execute("var clone = structuredClone(new Error('boom', { cause: 'why' }));");

        // InstallErrorCause uses CreateNonEnumerableDataPropertyOrThrow, so an error the engine built has a
        // writable, non-enumerable, configurable own `cause`; the clone has to look the same.
        engine.Evaluate("Object.keys(clone).length").AsNumber().Should().Be(0);
        engine.Evaluate("Object.getOwnPropertyDescriptor(clone, 'cause').enumerable").AsBoolean().Should().BeFalse();
        engine.Evaluate("Object.getOwnPropertyDescriptor(clone, 'cause').writable").AsBoolean().Should().BeTrue();
        engine.Evaluate("Object.getOwnPropertyDescriptor(clone, 'cause').configurable").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void SubSerializesTheCauseThroughTheOneMemoryMap()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var payload = { a: 1 };
            var source = new Error('boom', { cause: payload });
            var clone = structuredClone({ e: source, p: payload });");

        // The cause is cloned rather than shared ...
        engine.Evaluate("clone.e.cause !== payload").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.e.cause.a").AsNumber().Should().Be(1);

        // ... and it went through the same memory map as everything else, so one source object is still one
        // clone however many places reach it.
        engine.Evaluate("clone.e.cause === clone.p").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void TerminatesOnAnErrorThatIsItsOwnCause()
    {
        var engine = WebEngine();

        engine.Execute("var source = new Error('boom'); source.cause = source; var clone = structuredClone(source);");

        engine.Evaluate("clone !== source").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.cause === clone").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void RefusesAnUncloneableCause()
    {
        var engine = WebEngine();

        Err(engine, "structuredClone(new Error('boom', { cause: function() {} }))").Should().Be("DataCloneError");
        Err(engine, "structuredClone(new Error('boom', { cause: Symbol() }))").Should().Be("DataCloneError");
    }

    [Test]
    public void ReadsCauseAsAnOwnDataPropertyOnly()
    {
        var engine = WebEngine();

        // Exactly what `message` does: an accessor is not invoked, and an inherited `cause` is not an own
        // one, so neither reaches the clone.
        engine.Execute(@"
            var invoked = false;
            var source = new Error('boom');
            Object.defineProperty(source, 'cause', { get: function() { invoked = true; return 'from getter'; }, configurable: true });
            var accessorClone = structuredClone(source);");
        engine.Evaluate("invoked").AsBoolean().Should().BeFalse();
        engine.Evaluate("'cause' in accessorClone").AsBoolean().Should().BeFalse();

        engine.Execute(@"
            var inherited = new Error('boom');
            Object.setPrototypeOf(inherited, Object.create(Error.prototype, { cause: { value: 'inherited' } }));
            var inheritedClone = structuredClone(inherited);");
        engine.Evaluate("'cause' in inheritedClone").AsBoolean().Should().BeFalse();
    }

    [Test]
    public void ClonesADomExceptionByNameAndMessage()
    {
        var engine = WebEngine();

        engine.Execute("var source = new DOMException('gone', 'AbortError'); var clone = structuredClone(source);");

        // https://webidl.spec.whatwg.org/#idl-DOMException declares the interface [Serializable].
        engine.Evaluate("clone !== source").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone instanceof DOMException").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.name").AsString().Should().Be("AbortError");
        engine.Evaluate("clone.message").AsString().Should().Be("gone");
        engine.Evaluate("clone.code").AsNumber().Should().Be(20);
        engine.Evaluate("clone.stack").AsString().Should().Be(engine.Evaluate("source.stack").AsString());
    }

    // ---------------------------------------------------------------- ArrayBuffer and views

    [Test]
    public void CopiesAnArrayBuffersBytes()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var source = new ArrayBuffer(4);
            new Uint8Array(source).set([1, 2, 3, 4]);
            var clone = structuredClone(source);
            new Uint8Array(source)[0] = 99;");

        engine.Evaluate("clone !== source").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.byteLength").AsNumber().Should().Be(4);
        engine.Evaluate("Array.from(new Uint8Array(clone)).join(',')").AsString().Should().Be("1,2,3,4");
    }

    [Test]
    public void KeepsAResizableArrayBufferResizable()
    {
        var engine = WebEngine();

        engine.Execute("var clone = structuredClone(new ArrayBuffer(4, { maxByteLength: 8 }));");

        engine.Evaluate("clone.resizable").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.maxByteLength").AsNumber().Should().Be(8);
        engine.Evaluate("clone.byteLength").AsNumber().Should().Be(4);
        engine.Execute("clone.resize(8);");
        engine.Evaluate("clone.byteLength").AsNumber().Should().Be(8);
    }

    [Test]
    public void RefusesADetachedArrayBuffer()
    {
        var engine = WebEngine();

        engine.Execute("var buffer = new ArrayBuffer(4); structuredClone(0, { transfer: [buffer] });");

        engine.Evaluate("buffer.byteLength").AsNumber().Should().Be(0);
        Err(engine, "structuredClone(buffer)").Should().Be("DataCloneError");
        Err(engine, "structuredClone({ b: buffer })").Should().Be("DataCloneError");
    }

    [Test]
    public void RefusesASharedArrayBuffer()
    {
        var engine = WebEngine();

        // Serializable only in a cross-origin-isolated agent cluster, which Jint has no notion of.
        Err(engine, "structuredClone(new SharedArrayBuffer(4))").Should().Be("DataCloneError");
    }

    [Test]
    public void ClonesTwoViewsOfOneBufferAsTwoViewsOfOneClonedBuffer()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var buffer = new ArrayBuffer(8);
            new Uint8Array(buffer).set([1, 2, 3, 4, 5, 6, 7, 8]);
            var clone = structuredClone({ head: new Uint8Array(buffer, 0, 4), tail: new Uint8Array(buffer, 4, 4) });");

        // The memory map is what makes this hold: the buffer is serialized once.
        engine.Evaluate("clone.head.buffer === clone.tail.buffer").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.head.buffer !== buffer").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.head.byteOffset").AsNumber().Should().Be(0);
        engine.Evaluate("clone.tail.byteOffset").AsNumber().Should().Be(4);
        engine.Evaluate("Array.from(clone.tail).join(',')").AsString().Should().Be("5,6,7,8");

        // Writing through one view is visible in the other, exactly as in the source.
        engine.Execute("clone.head[0] = 42;");
        engine.Evaluate("new Uint8Array(clone.tail.buffer)[0]").AsNumber().Should().Be(42);
    }

    [TestCase("Int8Array")]
    [TestCase("Uint8Array")]
    [TestCase("Uint8ClampedArray")]
    [TestCase("Int16Array")]
    [TestCase("Uint16Array")]
    [TestCase("Int32Array")]
    [TestCase("Uint32Array")]
    [TestCase("Float32Array")]
    [TestCase("Float64Array")]
    public void ClonesEveryNumericTypedArrayKind(string kind)
    {
        var engine = WebEngine();

        engine.Execute($"var source = new {kind}([1, 2, 3]); var clone = structuredClone(source);");

        engine.Evaluate($"clone instanceof {kind}").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.length").AsNumber().Should().Be(3);
        engine.Evaluate("Array.from(clone).join(',')").AsString().Should().Be("1,2,3");
        engine.Evaluate("clone.buffer !== source.buffer").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void ClonesABigIntTypedArray()
    {
        var engine = WebEngine();

        engine.Execute("var clone = structuredClone(new BigInt64Array([1n, -2n]));");

        engine.Evaluate("clone instanceof BigInt64Array").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone[1] === -2n").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void ClonesADataViewWithItsOffsetAndLength()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var buffer = new ArrayBuffer(12);
            var source = new DataView(buffer, 2, 8);
            source.setInt32(0, 123456);
            var clone = structuredClone(source);");

        engine.Evaluate("clone instanceof DataView").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.byteOffset").AsNumber().Should().Be(2);
        engine.Evaluate("clone.byteLength").AsNumber().Should().Be(8);
        engine.Evaluate("clone.getInt32(0)").AsNumber().Should().Be(123456);
        engine.Evaluate("clone.buffer.byteLength").AsNumber().Should().Be(12);
        engine.Evaluate("clone.buffer !== buffer").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void KeepsALengthTrackingViewTracking()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var buffer = new ArrayBuffer(4, { maxByteLength: 8 });
            var clone = structuredClone({ array: new Uint8Array(buffer), view: new DataView(buffer) });");

        engine.Evaluate("clone.array.length").AsNumber().Should().Be(4);
        engine.Evaluate("clone.view.byteLength").AsNumber().Should().Be(4);

        engine.Execute("clone.array.buffer.resize(8);");
        engine.Evaluate("clone.array.length").AsNumber().Should().Be(8);
        engine.Evaluate("clone.view.byteLength").AsNumber().Should().Be(8);
    }

    [Test]
    public void RefusesAViewThatItsBufferNoLongerCovers()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var buffer = new ArrayBuffer(8, { maxByteLength: 8 });
            var array = new Uint8Array(buffer, 4, 4);
            var view = new DataView(buffer, 4, 4);
            buffer.resize(2);");

        Err(engine, "structuredClone(array)").Should().Be("DataCloneError");
        Err(engine, "structuredClone(view)").Should().Be("DataCloneError");
    }

    // ---------------------------------------------------------------- transfer

    [Test]
    public void TransfersAnArrayBufferInsteadOfCopyingIt()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var buffer = new ArrayBuffer(4);
            new Uint8Array(buffer).set([1, 2, 3, 4]);
            var clone = structuredClone({ payload: buffer }, { transfer: [buffer] });");

        engine.Evaluate("buffer.byteLength").AsNumber().Should().Be(0);
        engine.Evaluate("clone.payload.byteLength").AsNumber().Should().Be(4);
        engine.Evaluate("Array.from(new Uint8Array(clone.payload)).join(',')").AsString().Should().Be("1,2,3,4");
    }

    [Test]
    public void MapsATransferredBufferReachedFromTheValueToTheTransferredResult()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var buffer = new ArrayBuffer(4);
            new Uint8Array(buffer).set([9, 8, 7, 6]);
            var clone = structuredClone({ direct: buffer, view: new Uint8Array(buffer) }, { transfer: [buffer] });");

        // One result buffer, reached both directly and through the view.
        engine.Evaluate("clone.view.buffer === clone.direct").AsBoolean().Should().BeTrue();
        engine.Evaluate("Array.from(clone.view).join(',')").AsString().Should().Be("9,8,7,6");
        engine.Evaluate("buffer.byteLength").AsNumber().Should().Be(0);
    }

    [Test]
    public void TransfersABufferTheValueNeverReaches()
    {
        var engine = WebEngine();

        engine.Execute("var buffer = new ArrayBuffer(4); var clone = structuredClone('unrelated', { transfer: [buffer] });");

        engine.Evaluate("clone").AsString().Should().Be("unrelated");
        engine.Evaluate("buffer.byteLength").AsNumber().Should().Be(0);
    }

    [Test]
    public void DetachesOnlyAfterTheWholeGraphHasBeenWalked()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var buffer = new ArrayBuffer(4);
            var source = {
                get first() { new Uint8Array(buffer).set([1, 2, 3, 4]); return 'ok'; },
                second: buffer
            };
            var clone = structuredClone(source, { transfer: [buffer] });");

        // A getter reached during the walk can still read and write the buffer, and what it wrote is what
        // the clone carries — the transfer steps run after serialization.
        engine.Evaluate("clone.first").AsString().Should().Be("ok");
        engine.Evaluate("Array.from(new Uint8Array(clone.second)).join(',')").AsString().Should().Be("1,2,3,4");
        engine.Evaluate("buffer.byteLength").AsNumber().Should().Be(0);
    }

    [Test]
    public void RefusesADuplicateInTheTransferList()
    {
        var engine = WebEngine();

        engine.Execute("var buffer = new ArrayBuffer(4);");
        Err(engine, "structuredClone(0, { transfer: [buffer, buffer] })").Should().Be("DataCloneError");

        // The refusal happens before anything is detached.
        engine.Evaluate("buffer.byteLength").AsNumber().Should().Be(4);
    }

    [Test]
    public void RefusesANonTransferableEntry()
    {
        var engine = WebEngine();

        Err(engine, "structuredClone(0, { transfer: [{}] })").Should().Be("DataCloneError");
        Err(engine, "structuredClone(0, { transfer: [new Uint8Array(4)] })").Should().Be("DataCloneError");
        Err(engine, "structuredClone(0, { transfer: [new SharedArrayBuffer(4)] })").Should().Be("DataCloneError");
    }

    [Test]
    public void RefusesAnAlreadyDetachedEntry()
    {
        var engine = WebEngine();

        engine.Execute("var buffer = new ArrayBuffer(4); structuredClone(0, { transfer: [buffer] });");
        Err(engine, "structuredClone(0, { transfer: [buffer] })").Should().Be("DataCloneError");
    }

    [Test]
    public void RefusesABufferAGetterDetachedDuringTheWalk()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var buffer = new ArrayBuffer(4);
            var source = { get sabotage() { structuredClone(0, { transfer: [buffer] }); return 1; } };");

        // The detached check on the transfer list is step 5.1, after serialization — so this is caught, and
        // caught as a DataCloneError.
        Err(engine, "structuredClone(source, { transfer: [buffer] })").Should().Be("DataCloneError");
    }

    [Test]
    public void ValidatesTheOptionsDictionaryBeforeCloningAnything()
    {
        var engine = WebEngine();

        // An omitted, undefined or null dictionary is the empty dictionary.
        engine.Evaluate("structuredClone(1, undefined)").AsNumber().Should().Be(1);
        engine.Evaluate("structuredClone(1, null)").AsNumber().Should().Be(1);
        engine.Evaluate("structuredClone(1, {})").AsNumber().Should().Be(1);
        engine.Evaluate("structuredClone(1, { transfer: undefined })").AsNumber().Should().Be(1);
        engine.Evaluate("structuredClone(1, { transfer: [] })").AsNumber().Should().Be(1);

        // Anything else is a WebIDL conversion failure, which is a TypeError and not a DataCloneError.
        Err(engine, "structuredClone(1, 5)").Should().Be("TypeError");
        Err(engine, "structuredClone(1, 'nope')").Should().Be("TypeError");
        Err(engine, "structuredClone(1, { transfer: 5 })").Should().Be("TypeError");
        Err(engine, "structuredClone(1, { transfer: [1] })").Should().Be("TypeError");
    }

    [Test]
    public void TakesTheTransferListThroughTheIteratorProtocol()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var buffer = new ArrayBuffer(4);
            var clone = structuredClone(buffer, { transfer: new Set([buffer]) });");

        // A WebIDL sequence is built from any iterable, not from an array-like.
        engine.Evaluate("clone.byteLength").AsNumber().Should().Be(4);
        engine.Evaluate("buffer.byteLength").AsNumber().Should().Be(0);
    }

    // ---------------------------------------------------------------- %Object.prototype%

    [Test]
    public void ClonesObjectPrototypeAsAnOrdinaryObject()
    {
        var engine = WebEngine();

        engine.Execute("var clone = structuredClone(Object.prototype);");

        engine.Evaluate("clone !== Object.prototype").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone instanceof Object").AsBoolean().Should().BeTrue();

        // Everything Object.prototype carries is non-enumerable, so the clone is empty.
        engine.Evaluate("Object.getOwnPropertyNames(clone).length").AsNumber().Should().Be(0);
    }

    [Test]
    public void ObjectPrototypesCloneLosesItsImmutablePrototypeExoticness()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var clone = structuredClone(Object.prototype);
            var newProto = { some: 'proto' };
            Object.setPrototypeOf(clone, newProto);");

        // %Object.prototype% is an immutable prototype exotic object and this would have thrown on it; the
        // clone is an ordinary object, which is exactly what step 24's note says the result must be.
        engine.Evaluate("Object.getPrototypeOf(clone) === newProto").AsBoolean().Should().BeTrue();

        // The source is untouched and still refuses.
        Err(engine, "Object.setPrototypeOf(Object.prototype, { })").Should().Be("TypeError");
    }

    [Test]
    public void ReachesObjectPrototypeInsideAGraph()
    {
        var engine = WebEngine();

        engine.Execute("var clone = structuredClone({ p: Object.prototype, q: Object.prototype });");

        engine.Evaluate("typeof clone.p").AsString().Should().Be("object");
        engine.Evaluate("clone.p !== Object.prototype").AsBoolean().Should().BeTrue();

        // One source object is one clone, through the same memory map as everything else.
        engine.Evaluate("clone.p === clone.q").AsBoolean().Should().BeTrue();
    }

    // ---------------------------------------------------------------- other built-ins without an internal slot

    [TestCase("Error.prototype")]
    [TestCase("TypeError.prototype")]
    [TestCase("AggregateError.prototype")]
    [TestCase("Map.prototype")]
    [TestCase("Object.getPrototypeOf(Int8Array.prototype)")]
    [TestCase("Object.getPrototypeOf([][Symbol.iterator]())")]
    [TestCase("Object.getPrototypeOf(function* () {}).prototype")]
    [TestCase("Object.getPrototypeOf(async function* () {}).prototype")]
    [TestCase("(function Foo() {}).prototype")]
    [TestCase("Math")]
    [TestCase("Temporal.Now")]
    public void ClonesABuiltInWithoutAnInternalSlotAsAPlainObject(string expression)
    {
        var engine = WebEngine();

        engine.Execute($"var source = {expression}; var clone = structuredClone({{ first: source, second: source }});");

        engine.Evaluate("Object.getPrototypeOf(clone.first) === Object.prototype").AsBoolean().Should().BeTrue();
        engine.Evaluate("Object.prototype.toString.call(clone.first)").AsString().Should().Be("[object Object]");

        // None of its own properties is enumerable, so the clone has none.
        engine.Evaluate("Reflect.ownKeys(clone.first).length").AsNumber().Should().Be(0);

        engine.Evaluate("clone.first !== source && clone.first === clone.second").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void ClonesEveryPrototypeAndNamespaceOfTheLanguageByWhatItIs()
    {
        var engine = WebEngine();

        // The two exceptions are the web interfaces of this engine. ReadsTheEnumerableMembersOfAnInterfacePrototype
        // has them.
        engine.Execute(@"
            function describe(value) {
                try {
                    const clone = structuredClone(value);
                    const proto = Object.getPrototypeOf(clone);
                    return proto === Object.prototype ? 'plain ' + Reflect.ownKeys(clone).length : proto.constructor.name;
                } catch (e) { return e.name; }
            }

            var plain = 0;
            var others = [];
            for (const holder of [globalThis, Intl, Temporal]) {
                for (const name of Object.getOwnPropertyNames(holder)) {
                    if (name === 'globalThis' || name === 'DOMException' || name === 'QuotaExceededError' || !/^[A-Z]/.test(name)) continue;
                    const value = holder[name];
                    const subject = typeof value === 'function' ? value.prototype : value;
                    if (typeof subject !== 'object' && typeof subject !== 'function') continue;
                    const result = describe(subject);
                    if (result === 'plain 0') plain++; else others.push(name + ': ' + result);
                }
            }");

        engine.Evaluate("others.sort().join()").AsString().Should().Be(
            "Array: Array,Boolean: Boolean,Function: DataCloneError,Number: Number,String: String");
        engine.Evaluate("plain").AsNumber().Should().BeGreaterThan(50);
    }

    /// <summary>
    /// The serializer takes these base types as a whole, because none of their types has an internal slot. State needs
    /// a field, so a new field fails here until somebody has decided what it holds. If it stands for an internal slot,
    /// the clone would lose it, and <c>StructuredSerializer.IsPlainObject</c> has to leave the type out.
    /// </summary>
    [Test]
    public void NoTypeThatClonesAsAPlainObjectHoldsAnInternalSlot()
    {
        string[] otherBuiltIns =
        [
            "AsyncGeneratorFunctionPrototype._prototypeObject",
            "AsyncGeneratorPrototype._constructor",
            "ConsoleInstance._traceFunction",
            "EventPrototype._isTrustedDescriptor",
            "EventPrototype._isTrustedGetter",
            "GeneratorFunctionPrototype._prototypeObject",
            "GeneratorPrototype._constructor",
            "GeneratorPrototype._originalNextFunction",
            "HeadersPrototype._iteratorPrototype",
            "IteratorHelperPrototype._iteratorPrototype",
            "IteratorPrototype._originalIteratorFunction",
            "IteratorPrototype._originalNextFunction",
            "MapPrototype.<OriginalSetFunction>k__BackingField",
            "RegExpPrototype._defaultExec",
            "RegExpPrototype._execFunction",
            "SetPrototype.<OriginalAddFunction>k__BackingField",
            "UrlSearchParamsPrototype._iteratorPrototype",
            "WeakSetPrototype.<OriginalAddFunction>k__BackingField",
        ];

        // Which built-in the object is, or a service of the engine.
        string[] fixedAtCreation =
        [
            "DatePrototype._timeSystem",
            "IteratorPrototype._brand",
            "NativeErrorPrototype._name",
            "TypedArrayPrototype._bytesPerElement",
        ];

        string[] caches =
        [
            "IntlInstance._supportedTimeZones",
            "IteratorPrototype._inheritsNoReturnMethod",
            "IteratorPrototype._iteratorMethodDescriptor",
            "IteratorPrototype._iteratorMethodHolder",
            "IteratorPrototype._iteratorMethodHolderVersion",
            "IteratorPrototype._iteratorMethodPrototype",
            "IteratorPrototype._iteratorMethodVersion",
            "IteratorPrototype._nextDescriptor",
            "IteratorPrototype._nextDescriptorVersion",
            "IteratorPrototype._returnLookupGrandparent",
            "IteratorPrototype._returnLookupGrandparentVersion",
            "IteratorPrototype._returnLookupParent",
            "IteratorPrototype._returnLookupParentVersion",
            "IteratorPrototype._returnLookupVersion",
            "ObjectPrototype._objectChangeFlags",
            "PromisePrototype._constructorDescriptor",
            "PromisePrototype._constructorDescriptorVersion",
            "PromisePrototype._untouchedVersion",
            "RegExpPrototype._builtInPropertiesVersion",
            "RegExpPrototype._execDescriptor",
            "RegExpPrototype._execDescriptorVersion",
            "RegExpPrototype._spansBuffer",
        ];

        // State that no standard keeps in an internal slot: https://console.spec.whatwg.org/#count-map, and the
        // generator behind Math.random.
        string[] stateWithoutASlot =
        [
            "ConsoleInstance._counts",
            "ConsoleInstance._groupDepth",
            "ConsoleInstance._timers",
            "MathInstance._random",
        ];

        Type[] roots = [typeof(Prototype), typeof(BuiltinShapeObject), typeof(IntlInstance), typeof(TemporalInstance)];

        var fields = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in typeof(Engine).Assembly.GetTypes().Where(t => Array.Exists(roots, r => r.IsAssignableFrom(t))))
        {
            for (var declaring = type; declaring != typeof(ObjectInstance); declaring = declaring.BaseType!)
            {
                foreach (var field in declaring.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    // Every built-in knows its realm and its constructor, and a shaped one keeps its properties here.
                    if (field.FieldType != typeof(Realm)
                        && !typeof(Constructor).IsAssignableFrom(field.FieldType)
                        && field.Name is not ("_builtinDescriptors" or "__builtinDescriptors"))
                    {
                        fields.Add($"{declaring.Name}.{field.Name}");
                    }
                }
            }
        }

        string[] reviewed = [.. otherBuiltIns, .. fixedAtCreation, .. caches, .. stateWithoutASlot];
        fields.Should().BeEquivalentTo(reviewed);
    }

    [TestCase("Boolean.prototype", "[object Boolean]", "false")]
    [TestCase("Number.prototype", "[object Number]", "0")]
    [TestCase("String.prototype", "[object String]", "")]
    [TestCase("Array.prototype", "[object Array]", "")]
    public void ClonesAPrototypeThatIsAnObjectOfItsClassAsThatClass(string expression, string tag, string text)
    {
        var engine = WebEngine();

        engine.Execute($"var clone = structuredClone({expression});");

        engine.Evaluate("Object.prototype.toString.call(clone)").AsString().Should().Be(tag);
        engine.Evaluate("String(clone)").AsString().Should().Be(text);
        engine.Evaluate($"clone !== {expression} && Object.getPrototypeOf(clone) === {expression}").AsBoolean().Should().BeTrue();
    }

    [TestCase("Error.prototype")]
    [TestCase("Map.prototype")]
    [TestCase("JSON")]
    [TestCase("(function Foo() {}).prototype")]
    public void CarriesWhatAScriptAddedToABuiltIn(string expression)
    {
        var engine = WebEngine();

        engine.Execute($"var source = {expression}; source.extra = {{ list: [1, 2] }}; var clone = structuredClone(source);");

        engine.Evaluate("JSON.stringify(clone)").AsString().Should().Be("""{"extra":{"list":[1,2]}}""");
        engine.Evaluate("clone.extra !== source.extra").AsBoolean().Should().BeTrue();

        // An enumerable function makes the object uncloneable, like any other object.
        engine.Execute("source.helper = function() {};");
        Err(engine, "structuredClone(source)").Should().Be("DataCloneError");
    }

    [TestCase("[{ a: 1 }][Symbol.iterator]()")]
    [TestCase("new Set([{ a: 1 }]).values()")]
    [TestCase("(function* () { yield { a: 1 }; })()")]
    public void ClonesAnIteratorResult(string iterator)
    {
        var engine = WebEngine();

        engine.Execute($@"
            var iterator = {iterator};
            var source = iterator.next();
            var clone = structuredClone(source);
            var last = structuredClone(iterator.next());");

        engine.Evaluate("JSON.stringify(clone)").AsString().Should().Be("""{"value":{"a":1},"done":false}""");
        engine.Evaluate("clone.value !== source.value").AsBoolean().Should().BeTrue();
        engine.Evaluate("'value' in last && last.value === undefined && last.done").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void ReadsTheEnumerableMembersOfAnInterfacePrototype()
    {
        // An interface prototype object is an ordinary object whose attributes and operations are enumerable, so
        // the walk reads its getters, and they refuse an object that is no instance.
        var engine = FileEngine();

        Err(engine, "structuredClone(DOMException.prototype)").Should().Be("TypeError");
        Err(engine, "structuredClone(QuotaExceededError.prototype)").Should().Be("TypeError");

        // Without its enumerable members there is nothing left to refuse.
        engine.Execute("for (const key of Object.keys(Blob.prototype)) delete Blob.prototype[key];");
        engine.Evaluate("Reflect.ownKeys(structuredClone(Blob.prototype)).length").AsNumber().Should().Be(0);
    }

    [TestCase("console")]
    [TestCase("EventTarget.prototype")]
    public void RefusesTheEnumerableFunctionsOfANamespaceAndOfAnInterfacePrototype(string expression)
    {
        var engine = new Engine(options => options.UseWebApis(
            WebApiFeatures.StructuredClone | WebApiFeatures.Console | WebApiFeatures.Events));

        // The message tells that the walk came to a function, and that the object itself was not refused.
        engine.Evaluate($"try {{ structuredClone({expression}); }} catch (e) {{ e.name + ': ' + e.message; }}")
            .AsString().Should().Be("DataCloneError: A function could not be cloned");
    }

    // ---------------------------------------------------------------- refusals

    [TestCase("function() {}")]
    [TestCase("class Foo {}")]
    [TestCase("Math.max")]
    [TestCase("new Proxy({}, {})")]
    [TestCase("new WeakMap()")]
    [TestCase("new WeakSet()")]
    [TestCase("new WeakRef({})")]
    [TestCase("Promise.resolve(1)")]
    [TestCase("new Map()[Symbol.iterator]()")]
    [TestCase("(function* () {})()")]
    [TestCase("Function.prototype")]
    [TestCase("(function() { return arguments; })()")]
    [TestCase("(function() { 'use strict'; return arguments; })()")]
    [TestCase("JSON.rawJSON('1')")]
    [TestCase("new Intl.Locale('en')")]
    [TestCase("globalThis")]
    public void RefusesAnUncloneableObject(string expression)
    {
        var engine = WebEngine();

        Err(engine, $"structuredClone({expression})").Should().Be("DataCloneError");
        Err(engine, $"structuredClone({{ nested: {expression} }})").Should().Be("DataCloneError");
    }

    [Test]
    public void RaisesTheRefusalAsADomException()
    {
        var engine = WebEngine();

        engine.Execute(@"
            var caught;
            try { structuredClone(function() {}); } catch (e) { caught = e; }");

        engine.Evaluate("caught instanceof DOMException").AsBoolean().Should().BeTrue();
        engine.Evaluate("caught.name").AsString().Should().Be("DataCloneError");
        engine.Evaluate("caught.code").AsNumber().Should().Be(25);
        engine.Evaluate("typeof caught.message").AsString().Should().Be("string");
    }

    [Test]
    public void RefusesADomExceptionEvenWhenTheGlobalWasShadowed()
    {
        // The algorithm reaches the interface object through the realm's intrinsics, so a script that
        // replaced the global cannot make the failure unreportable.
        var engine = WebEngine();
        engine.Execute("var real = DOMException; DOMException = 1;");

        engine.Execute("var caught; try { structuredClone(Symbol()); } catch (e) { caught = e; }");
        engine.Evaluate("caught instanceof real").AsBoolean().Should().BeTrue();
        engine.Evaluate("caught.name").AsString().Should().Be("DataCloneError");
    }

    // ---------------------------------------------------------------- Blob and File

    [Test]
    public void ClonesABlobsByteSequenceAndType()
    {
        var engine = FileEngine();

        engine.Execute("var source = new Blob(['foo'], { type: 'text/x-bar' }); var clone = structuredClone(source);");

        engine.Evaluate("clone !== source").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone instanceof Blob").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone instanceof File").AsBoolean().Should().BeFalse();
        engine.Evaluate("Object.getPrototypeOf(clone) === Blob.prototype").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.size").AsNumber().Should().Be(3);
        engine.Evaluate("clone.type").AsString().Should().Be("text/x-bar");
        engine.Evaluate("clone.text()").UnwrapIfPromise().AsString().Should().Be("foo");
    }

    [Test]
    public void ClonesAnEmptyBlobAndOneWhoseBytesAreNotUtf8()
    {
        var engine = FileEngine();

        engine.Execute("var empty = structuredClone(new Blob(['']));");
        engine.Evaluate("empty.size").AsNumber().Should().Be(0);
        engine.Evaluate("empty.type").AsString().Should().Be("");

        // The battery's unpaired-surrogate rows: what is carried is a byte sequence, not text, so bytes that
        // are not valid UTF-8 survive unchanged.
        engine.Execute("var clone = structuredClone(new Blob([new Uint8Array([0xED, 0xA0, 0x80, 0x00])]));");
        engine.Evaluate("clone.size").AsNumber().Should().Be(4);

        engine.SetValue("cloneBytes", engine.Evaluate("clone.bytes()").UnwrapIfPromise());
        engine.Evaluate("Array.from(cloneBytes).join(',')").AsString().Should().Be("237,160,128,0");
    }

    [Test]
    public void ClonesAFilesNameAndLastModifiedAsWell()
    {
        var engine = FileEngine();

        engine.Execute("var source = new File(['foo'], 'bar', { type: 'text/x-bar', lastModified: 42 }); var clone = structuredClone(source);");

        engine.Evaluate("clone !== source").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone instanceof File").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone instanceof Blob").AsBoolean().Should().BeTrue();
        engine.Evaluate("Object.getPrototypeOf(clone) === File.prototype").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.name").AsString().Should().Be("bar");
        engine.Evaluate("clone.lastModified").AsNumber().Should().Be(42);
        engine.Evaluate("clone.type").AsString().Should().Be("text/x-bar");
        engine.Evaluate("clone.size").AsNumber().Should().Be(3);
        engine.Evaluate("clone.text()").UnwrapIfPromise().AsString().Should().Be("foo");
    }

    [Test]
    public void DeserializesAFileSubclassAsAPlainFile()
    {
        var engine = FileEngine();

        // Only the primary interface takes part in serialization, so a subclass loses its own prototype.
        engine.Execute("class FileSubclass extends File {} var source = new FileSubclass([], 'n'); var clone = structuredClone(source);");

        engine.Evaluate("Object.getPrototypeOf(clone) === File.prototype").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone instanceof FileSubclass").AsBoolean().Should().BeFalse();
        engine.Evaluate("clone.name").AsString().Should().Be("n");
    }

    [Test]
    public void DeserializesABlobWhoseInterfaceObjectWasDeletedFromTheGlobal()
    {
        var engine = FileEngine();

        // The deserializer reaches the prototype through the realm's intrinsics, so a script that deleted the
        // global cannot make a record undeliverable.
        engine.Execute(@"
            var blobInterface = globalThis.Blob;
            var source = new blobInterface(['x']);
            delete globalThis.Blob;
            var clone = structuredClone(source);");

        engine.Evaluate("typeof globalThis.Blob").AsString().Should().Be("undefined");
        engine.Evaluate("clone instanceof blobInterface").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.size").AsNumber().Should().Be(1);
    }

    [Test]
    public void ReachesABlobThroughEveryContainerAndKeepsItsIdentity()
    {
        var engine = FileEngine();

        engine.Execute(@"
            var blob = new Blob(['x'], { type: 'text/plain' });
            var graph = { a: blob, list: [blob], map: new Map([['k', blob]]), set: new Set([blob]) };
            graph.self = graph;
            var clone = structuredClone(graph);");

        engine.Evaluate("clone.a instanceof Blob").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.a !== blob").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.a.type").AsString().Should().Be("text/plain");

        // One source blob is one clone, wherever it is reached from.
        engine.Evaluate("clone.list[0] === clone.a").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.map.get('k') === clone.a").AsBoolean().Should().BeTrue();
        engine.Evaluate("Array.from(clone.set)[0] === clone.a").AsBoolean().Should().BeTrue();
        engine.Evaluate("clone.self === clone").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void RefusesABlobOrAFileInTheTransferList()
    {
        var engine = FileEngine();

        // Neither has an [[ArrayBufferData]] internal slot nor a [[Detached]] one, so
        // StructuredSerializeWithTransfer step 2.1 refuses it — [Serializable] is not [Transferable].
        Err(engine, "structuredClone(0, { transfer: [new Blob(['x'])] })").Should().Be("DataCloneError");
        Err(engine, "structuredClone(0, { transfer: [new File(['x'], 'n')] })").Should().Be("DataCloneError");
    }

    [Test]
    public void ClonesABlobWhoseSourceBufferHasSinceBeenDetached()
    {
        var engine = FileEngine();

        engine.Execute(@"
            var buffer = new ArrayBuffer(3);
            new Uint8Array(buffer).set([1, 2, 3]);
            var blob = new Blob([buffer]);
            structuredClone(0, { transfer: [buffer] });
            var clone = structuredClone(blob);");

        // The blob took a copy at construction, so the buffer's detachment cannot reach it.
        engine.Evaluate("buffer.byteLength").AsNumber().Should().Be(0);
        engine.Evaluate("clone.size").AsNumber().Should().Be(3);

        engine.SetValue("cloneBytes", engine.Evaluate("clone.bytes()").UnwrapIfPromise());
        engine.Evaluate("Array.from(cloneBytes).join(',')").AsString().Should().Be("1,2,3");
    }

    [Test]
    public void SharesTheBlobsByteSequenceWithItsCloneRatherThanCopyingIt()
    {
        var engine = FileEngine();

        engine.Execute("var source = new Blob(['abcdef']); var clone = structuredClone(source);");

        var source = (Jint.WebApi.Files.JsBlob) engine.Evaluate("source").AsObject();
        var clone = (Jint.WebApi.Files.JsBlob) engine.Evaluate("clone").AsObject();

        // A Blob is immutable by specification and never hands its array out, so the record carries the byte
        // sequence itself rather than a copy of it — unlike an ArrayBuffer, whose storage script can write to.
        System.Runtime.InteropServices.MemoryMarshal.TryGetArray(source.Data, out var sourceSegment).Should().BeTrue();
        System.Runtime.InteropServices.MemoryMarshal.TryGetArray(clone.Data, out var cloneSegment).Should().BeTrue();
        ReferenceEquals(sourceSegment.Array, cloneSegment.Array).Should().BeTrue();
    }

    [Test]
    public void HandsEveryBroadcastDestinationItsOwnBlobOverOneRecord()
    {
        var sender = FileEngine();
        var blob = sender.Evaluate("new Blob(['xyz'], { type: 'text/plain' })");
        var record = new Jint.WebApi.StructuredClone.StructuredSerializer(sender, sender.Realm).Serialize(blob, transferList: null);

        // A BroadcastChannel serializes once and every destination deserializes that one record, which is the
        // case a transferred ArrayBuffer's storage has to be copied for. A Blob's byte sequence does not: it
        // is immutable and never handed out, so the shared record stays readable however many receivers take
        // it, and each gets a Blob of its own realm.
        foreach (var _ in new[] { 1, 2 })
        {
            var receiver = FileEngine();
            var revived = new Jint.WebApi.StructuredClone.StructuredDeserializer(receiver, receiver.Realm, sharedRecord: true)
                .Deserialize(in record);

            receiver.SetValue("revived", revived);
            receiver.Evaluate("revived instanceof Blob").AsBoolean().Should().BeTrue();
            receiver.Evaluate("Object.getPrototypeOf(revived) === Blob.prototype").AsBoolean().Should().BeTrue();
            receiver.Evaluate("revived.type").AsString().Should().Be("text/plain");
            receiver.Evaluate("revived.text()").UnwrapIfPromise().AsString().Should().Be("xyz");
        }
    }

    [Test]
    public void RefusesToDeserializeABlobOnAnEngineThatDoesNotExposeTheInterface()
    {
        var sender = FileEngine();
        var blob = sender.Evaluate("new Blob(['x'])");
        var record = new Jint.WebApi.StructuredClone.StructuredSerializer(sender, sender.Realm).Serialize(blob, transferList: null);

        // "If the interface identified by interfaceName is not exposed in targetRealm, then throw a
        // DataCloneError" — an engine that never enabled the File API has no Blob to build.
        var receiver = new Engine(options => options.UseWebApis(WebApiFeatures.StructuredClone));
        var deserializer = new Jint.WebApi.StructuredClone.StructuredDeserializer(receiver, receiver.Realm);

        var thrown = Assert.Throws<Jint.Runtime.JavaScriptException>(() => deserializer.Deserialize(in record))!;
        thrown.Error.Get("name").AsString().Should().Be("DataCloneError");

        // ... while an engine that did enable it receives the blob whole.
        var fileReceiver = FileEngine();
        var revived = new Jint.WebApi.StructuredClone.StructuredDeserializer(fileReceiver, fileReceiver.Realm).Deserialize(in record);
        fileReceiver.SetValue("revived", revived);
        fileReceiver.Evaluate("revived instanceof Blob").AsBoolean().Should().BeTrue();
        fileReceiver.Evaluate("revived.size").AsNumber().Should().Be(1);
    }
}
#endif
