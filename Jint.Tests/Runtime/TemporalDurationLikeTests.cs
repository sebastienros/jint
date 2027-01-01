namespace Jint.Tests.Runtime;

/// <summary>
/// Every Temporal method that takes a duration-like object reads it in the same way.
/// </summary>
public class TemporalDurationLikeTests
{
    [TestCase("Temporal.Duration.from")]
    [TestCase("new Temporal.Duration().with")]
    [TestCase("new Temporal.Duration().add")]
    [TestCase("new Temporal.Instant(0n).add")]
    [TestCase("new Temporal.PlainDate(2024, 1, 1).add")]
    [TestCase("new Temporal.PlainDateTime(2024, 1, 1).add")]
    [TestCase("new Temporal.PlainTime().subtract")]
    [TestCase("new Temporal.PlainYearMonth(2024, 1).add")]
    [TestCase("new Temporal.ZonedDateTime(0n, 'UTC').subtract")]
    public void ReadsTheFieldsInAlphabeticalOrderAndNamesTheInvalidOne(string method)
    {
        var separator = method.LastIndexOf('.');
        var engine = new Engine();

        engine.Evaluate($$"""
            const reads = [];
            const target = {{method.Substring(0, separator)}};
            const like = new Proxy({ hours: 1, years: 1.5 }, { get(o, key) { reads.push(key); return o[key]; } });
            let message;
            try {
                target.{{method.Substring(separator + 1)}}(like);
            } catch (e) {
                message = `${e.name}: ${e.message}`;
            }
            reads.join() + '|' + message;
            """).AsString().Should().Be(
            "days,hours,microseconds,milliseconds,minutes,months,nanoseconds,seconds,weeks,years|RangeError: Duration years must be an integer");
    }
}
