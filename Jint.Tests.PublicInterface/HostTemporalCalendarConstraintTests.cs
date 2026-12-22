#nullable enable

using Jint.Runtime;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// A bulk month addition in a calendar whose years hold different numbers of months is a CLR walk of one
/// step per calendar year crossed, and these pin that a host's bound reaches inside it.
/// </summary>
/// <remarks>
/// The walk crosses no statement boundary, so nothing in the interpreter's per-statement path is reached
/// while it runs: before <see href="https://github.com/sebastienros/jint/issues/3511"/> a
/// <c>TimeoutInterval</c>, a <c>MaxStatements</c> and a cancelled token were all unobserved until the walk
/// had ended by itself. Every test here therefore asserts that the exception is <em>raised</em>, never how
/// long anything took: the budgets are chosen so that the work is far larger than the bound, and a machine
/// under load only makes them fire sooner.
/// </remarks>
public class HostTemporalCalendarConstraintTests
{
    /// <summary>
    /// Three million months is some two hundred and fifty thousand lunisolar years, which is three orders of
    /// magnitude past the walk's constraint-check interval. It ends outside what the calendar can represent,
    /// so an engine without a bound answers it with a <c>RangeError</c> — but only after the whole walk.
    /// </summary>
    private const string BulkChineseAddition =
        "Temporal.PlainDate.from('2000-01-01').withCalendar('chinese').add({ months: 3000000 }).toString()";

    private const string BulkHebrewAddition =
        "Temporal.PlainDate.from('2000-01-01').withCalendar('hebrew').add({ months: 3000000 }).toString()";

    /// <summary>A month difference is measured by walking, so the walk is where its cost is too.</summary>
    private const string BulkHebrewDifference =
        "Temporal.PlainDate.from('1600-01-01').withCalendar('hebrew')"
        + ".until(Temporal.PlainDate.from('2200-01-01').withCalendar('hebrew'), { largestUnit: 'month' })"
        + ".toString()";

    [Fact]
    public void AnExecutionTimeoutStopsABulkMonthAddition()
    {
        var engine = new Engine(options => options.TimeoutInterval(TimeSpan.FromMilliseconds(100)));

        Assert.Throws<TimeoutException>(() => engine.Evaluate(BulkChineseAddition));
    }

    [Fact]
    public void AStatementBudgetStopsABulkMonthAddition()
    {
        var engine = new Engine(options => options.MaxStatements(5));

        Assert.Throws<StatementsCountOverflowException>(() => engine.Evaluate(BulkChineseAddition));
    }

    [Fact]
    public void ACancelledTokenStopsABulkMonthAddition()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var engine = new Engine(options => options.CancellationToken(cancellation.Token));

        Assert.Throws<ExecutionCanceledException>(() => engine.Evaluate(BulkChineseAddition));
    }

    /// <summary>
    /// <c>hebrew</c> walks the same loop for a different reason — twelve months one year and thirteen the
    /// next — so it is bounded by the same check rather than by anything lunisolar.
    /// </summary>
    [Fact]
    public void ACancelledTokenStopsABulkMonthAdditionInHebrew()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var engine = new Engine(options => options.CancellationToken(cancellation.Token));

        Assert.Throws<ExecutionCanceledException>(() => engine.Evaluate(BulkHebrewAddition));
    }

    [Fact]
    public void ACancelledTokenStopsAMonthDifferenceWalk()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var engine = new Engine(options => options.CancellationToken(cancellation.Token));

        Assert.Throws<ExecutionCanceledException>(() => engine.Evaluate(BulkHebrewDifference));
    }

    /// <summary>
    /// The other half of a bound worth having: an ordinary date still gets its answer. A year's worth of
    /// months is one step of the walk, so nothing an everyday script does reaches the check at all — which
    /// is why a statement budget of one leaves this addition alone.
    /// </summary>
    [Fact]
    public void AnOrdinaryAdditionIsNotChargedForTheCheck()
    {
        var engine = new Engine(options => options.MaxStatements(1));

        var result = engine.Evaluate(
            "Temporal.PlainDate.from('2000-01-01').withCalendar('chinese').add({ months: 13 }).toString()");

        result.AsString().Should().Be("2001-01-19[u-ca=chinese]");
    }

    /// <summary>
    /// An engine with no constraints answers a long walk, and answers it the same as it always did: the
    /// check bounds the walk without changing where it lands. The addition and the difference both take
    /// more steps than one check interval, and the last one ends past the calendar's range.
    /// </summary>
    [Theory]
    [InlineData("Temporal.PlainDate.from('1600-01-01').withCalendar('hebrew').add({ months: 7000 }).toString()", "2165-12-17[u-ca=hebrew]")]
    [InlineData(BulkHebrewDifference, "P7420M29D")]
    [InlineData("try { Temporal.PlainDate.from('2000-01-01').withCalendar('chinese').add({ months: 10000 }).toString() } catch (e) { e.name }", "RangeError")]
    public void AnUnboundedEngineStillAnswersALongWalk(string script, string expected)
    {
        var engine = new Engine();

        engine.Evaluate(script).AsString().Should().Be(expected);
    }
}
