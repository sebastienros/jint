using System.Globalization;
using Jint.Runtime;
using Microsoft.Extensions.Time.Testing;

namespace Jint.Tests.PublicInterface;

public class TimeSystemTests
{
    /// <summary>
    /// A host's own offsets are those of <c>Date</c> and of <c>Intl.DateTimeFormat</c>, whatever zone the engine has.
    /// </summary>
    [Theory]
    [InlineData("401, 0, 1, 0, 0, 0, 0", -49512821989000)]
    [InlineData("1900, 0, 1, 0, 0, 0, 0", -2208994789000)]
    [InlineData("1920, 0, 1, 0, 0, 0, 0", -1577929189000)]
    [InlineData("1969, 0, 1, 0, 0, 0, 0", -31543200000)]
    [InlineData("2000, 1, 1, 1, 1, 1, 1", 949359661001)]
    public void ATimeSystemOfTheHostGivesTheOffsets(string input, long expected)
    {
        var engine = new Engine(options =>
        {
            options.TimeZone = TimeZoneInfo.Utc;
            options.TimeSystem = new HelsinkiInWinter();
        });

        engine.Evaluate($"new Date({input}) * 1").AsNumber().Should().Be(expected);
        engine.Evaluate($"new Date({input}).toLocaleTimeString('en-GB')").AsString().Should().Be(expected == 949359661001 ? "01:01:01" : "00:00:00");
    }

    /// <summary>
    /// The clocks of Helsinki went from 0:00:00 to 0:20:11 on 1 May 1921. A local time between the two has the offset before.
    /// </summary>
    [Theory]
    [InlineData("1921, 3, 30, 23, 59, 59", -1535938790000)]
    [InlineData("1921, 4, 1, 0, 10, 0", -1535938189000)]
    [InlineData("1921, 4, 1, 0, 20, 11", -1535938789000)]
    public void ATimeSystemOfTheHostGivesTheOffsetsAtAChangeOfClocks(string input, long expected)
    {
        var engine = new Engine(options => options.TimeSystem = new HelsinkiInWinter());

        engine.Evaluate($"new Date({input}) * 1").AsNumber().Should().Be(expected);
    }

    [Fact]
    public void CanUseTimeProvider()
    {
        // Bracket the evaluation instead of assuming it completes within a fixed window: the
        // engine reads the same system clock, so the script's "now" must land between wall-clock
        // readings taken around it (small slack for coarse timer ticks / clock adjustments). The
        // previous form captured only "before" and allowed 100 ms — evaluation on a loaded CI
        // runner regularly exceeded that and flaked the test.
        var defaultEngine = new Engine();
        var beforeDefault = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        var defaultScriptNow = defaultEngine.Evaluate("new Date() * 1").AsNumber();
        var afterDefault = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        defaultScriptNow.Should().BeInRange(beforeDefault - 100, afterDefault + 100);

        var timeProvider = new FakeTimeProvider();
        timeProvider.SetUtcNow(new DateTimeOffset(2023, 11, 6, 0, 0, 0, 0, TimeSpan.Zero));

        var timeProviderEngine = new Engine(options =>
        {
            options.TimeSystem = new TimeProviderTimeSystem(timeProvider);
        });

        // the fake provider is frozen, so the script must read exactly its instant
        var timeProviderNow = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var timeProviderScriptNow = timeProviderEngine.Evaluate("new Date() * 1").AsNumber();
        timeProviderScriptNow.Should().Be(timeProviderNow);

        timeProviderScriptNow.Should().NotBeInRange(defaultScriptNow - 10000, defaultScriptNow + 10000);
    }
}

/// <summary>The time of Helsinki without summer time: that of its observatory until 1 May 1921, and two hours since.</summary>
file sealed class HelsinkiInWinter() : DefaultTimeSystem(TimeZoneInfo.Utc, CultureInfo.InvariantCulture)
{
    private const long StandardTime = -1_535_938_789_000;

    public override TimeSpan GetUtcOffset(long epochMilliseconds)
        => epochMilliseconds < StandardTime ? new TimeSpan(1, 39, 49) : TimeSpan.FromHours(2);
}

file sealed class TimeProviderTimeSystem : DefaultTimeSystem
{
    private readonly TimeProvider _timeProvider;
    
    public TimeProviderTimeSystem(TimeProvider timeProvider) : base(TimeZoneInfo.Utc, CultureInfo.CurrentCulture)
    {
        _timeProvider = timeProvider;
    }

    public override DateTimeOffset GetUtcNow()
    {
        return _timeProvider.GetUtcNow();
    }
}
