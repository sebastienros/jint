#nullable enable

#if NET8_0_OR_GREATER

using System.Runtime.Loader;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>TimeZoneInfo.GetSystemTimeZones()</c> reads the whole tz database on Linux and macOS, hundreds of
/// milliseconds the first time a process asks. A script that names one zone, or none, must not pay for it.
/// </summary>
/// <remarks>
/// Non-parallelizable because .NET keeps the list for the whole process, so a fixture running beside this one
/// could list the zones while the test watches for it.
/// </remarks>
[CollectionDefinition(nameof(SystemTimeZoneListingTests), DisableParallelization = true)]
[Collection(nameof(SystemTimeZoneListingTests))]
public class SystemTimeZoneListingTests
{
    [Fact]
    public void TheFirstUseOfATimeZoneDoesNotListEveryZoneOfTheSystem()
    {
        TimeZoneInfo.ClearCachedData();

        // A second copy of the assembly has statics of its own, so this is a first use whatever ran before.
        var context = new AssemblyLoadContext("jint-first-time-zone-use", isCollectible: true);
        var engineType = context.LoadFromAssemblyPath(typeof(Engine).Assembly.Location).GetType("Jint.Engine", throwOnError: true)!;
        dynamic engine = Activator.CreateInstance(engineType)!;
        string offset = engine.Evaluate("Temporal.ZonedDateTime.from('2020-06-01T00:00[Europe/Helsinki]').offset").ToString();
        offset.Should().Be("+03:00");

        AllocatedByListingTheZones().Should().BeGreaterThan(0, "the engine must have left the list for this call to build");
        AllocatedByListingTheZones().Should().Be(0, "a list .NET already has costs nothing, which is what the line above relies on");
    }

    private static long AllocatedByListingTheZones()
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        TimeZoneInfo.GetSystemTimeZones();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}

#endif
