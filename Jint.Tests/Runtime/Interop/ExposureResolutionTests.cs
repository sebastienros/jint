#nullable enable

using System.Collections;
using System.Collections.ObjectModel;
using Jint.Runtime.Interop;
using Newtonsoft.Json.Linq;

namespace Jint.Tests.Runtime.Interop;

/// <summary>
/// Which declared types hand a list target's exposure to its runtime type (#4524). The answer is resolved once per
/// declared type, and a type that may not defer is what keeps an ordinary crossing at one flag test, so the set is
/// pinned here rather than left to be inferred from behaviour.
/// </summary>
public class ExposureResolutionTests
{
    [Theory]
    [InlineData(typeof(JToken), true)]
    [InlineData(typeof(JContainer), true)]
    [InlineData(typeof(Collection<int>), true)]
    [InlineData(typeof(JArray), true)]
    // an interface names the view the host asked for, and a type addressed by key alone has none to hand over
    [InlineData(typeof(IEnumerable<JToken>), false)]
    [InlineData(typeof(IDictionary<string, JToken>), false)]
    [InlineData(typeof(IList<int>), false)]
    [InlineData(typeof(IReadOnlyList<int>), false)]
    [InlineData(typeof(IList), false)]
    [InlineData(typeof(JObject), false)]
    // a sealed type, an array and a value type have no other runtime type
    [InlineData(typeof(string), false)]
    [InlineData(typeof(int[]), false)]
    [InlineData(typeof(int), false)]
    public void RuntimeTypeMayDecide(Type declared, bool expected)
    {
        ObjectWrapper.ResolveExposure(declared).RuntimeTypeMayDecide.Should().Be(expected);
    }

    [Fact]
    public void AListCrossingAsAClassItDerivesFromDefers()
    {
        AssertDefers(typeof(JToken), JObject.Parse("{}"), true);
        AssertDefers(typeof(JToken), JArray.Parse("[]"), true);
        AssertDefers(typeof(JContainer), JObject.Parse("{}"), true);
        AssertDefers(typeof(IEnumerable<JToken>), JObject.Parse("{}"), false);
        AssertDefers(typeof(IDictionary<string, JToken>), JObject.Parse("{}"), false);
        // its own type
        AssertDefers(typeof(JArray), JArray.Parse("[]"), false);
        // no list
        AssertDefers(typeof(JToken), new JValue(1), false);
        // a type the target does not implement keeps its answer
        AssertDefers(typeof(Collection<int>), JArray.Parse("[]"), false);
    }

    /// <summary>
    /// A declared <see cref="object"/> names nothing about its target, so the target is wrapped as its runtime type,
    /// view and all, as <see cref="ObjectWrapper.ClrType"/> already reported.
    /// </summary>
    [Fact]
    public void ADeclaredObjectIsWrappedAsTheRuntimeType()
    {
        var engine = new Engine();
        foreach (var target in new object[] { new List<int> { 1 }, JArray.Parse("[1]"), JObject.Parse("{}"), new HashSet<int>() })
        {
            var asObject = ObjectWrapper.Create(engine, target, typeof(object));
            var asItself = ObjectWrapper.Create(engine, target, target.GetType());

            asObject.GetType().Should().Be(asItself.GetType(), "{0} typed object", target.GetType());
            ((ObjectWrapper) asObject).ClrType.Should().Be(target.GetType());
        }
    }

    private static void AssertDefers(Type declared, object target, bool expected)
        => ObjectWrapper.ResolveExposure(declared).DefersToRuntimeTypeOf(target).Should().Be(expected, "{0} typed {1}", target.GetType(), declared);
}
