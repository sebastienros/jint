using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Temporal.PlainMonthDay</c> made from fields: <c>from</c> and <c>with</c> read them and find the reference date in
/// the same way, https://tc39.es/proposal-temporal/#sec-temporal-calendarmonthdayfromfields. The expected values are V8's.
/// </summary>
public class TemporalPlainMonthDayTests
{
    [Theory]
    [InlineData("coptic", "M04", 23, "1972-01-02")]
    [InlineData("ethiopic", "M04", 23, "1972-01-02")]
    [InlineData("ethioaa", "M04", 23, "1972-01-02")]
    [InlineData("hebrew", "M05L", 30, "1970-03-08")]
    [InlineData("persian", "M12", 30, "1972-03-20")]
    [InlineData("indian", "M10", 15, "1972-01-05")]
    [InlineData("islamic-civil", "M12", 30, "1971-02-26")]
    [InlineData("chinese", "M04L", 30, "1944-06-20")]
    [InlineData("gregory", "M02", 29, "1972-02-29")]
    public void WithFindsTheReferenceDateOfTheNewMonthAndDay(string calendar, string monthCode, int day, string expected)
    {
        var engine = new Engine();
        engine.Execute($"const start = Temporal.PlainMonthDay.from({{ calendar: '{calendar}', monthCode: 'M01', day: 3 }});");
        engine.Execute($"const changed = start.with({{ monthCode: '{monthCode}', day: {day} }});");

        engine.Evaluate("changed.toString()").AsString().Should().Be($"{expected}[u-ca={calendar}]");
        engine.Evaluate($"changed.equals({{ calendar: '{calendar}', monthCode: '{monthCode}', day: {day} }})").AsBoolean().Should().BeTrue();
    }

    [Theory]
    [InlineData("iso8601")]
    [InlineData("gregory")]
    [InlineData("buddhist")]
    [InlineData("roc")]
    [InlineData("japanese")]
    [InlineData("coptic")]
    [InlineData("ethiopic")]
    [InlineData("ethioaa")]
    [InlineData("hebrew")]
    [InlineData("indian")]
    [InlineData("persian")]
    [InlineData("islamic-civil")]
    [InlineData("islamic-tbla")]
    [InlineData("islamic-umalqura")]
    [InlineData("chinese")]
    [InlineData("dangi")]
    public void WithGivesWhatFromGivesForEveryMonthAndDay(string calendar)
    {
        var engine = new Engine();
        engine.Evaluate($$"""
            (() => {
                const calendar = '{{calendar}}';
                const outcome = f => { try { return f().toString(); } catch (e) { return e.constructor.name; } };
                const starts = ['M01', 'M12'].map(monthCode => Temporal.PlainMonthDay.from({ calendar, monthCode, day: 29 }));
                const differences = [];
                for (let month = 0; month <= 14; month++) {
                    for (const leap of ['', 'L']) {
                        const monthCode = 'M' + String(month).padStart(2, '0') + leap;
                        for (let day = 1; day <= 32; day++) {
                            for (const overflow of ['constrain', 'reject']) {
                                const expected = outcome(() => Temporal.PlainMonthDay.from({ calendar, monthCode, day }, { overflow }));
                                for (const start of starts) {
                                    const actual = outcome(() => start.with({ monthCode, day }, { overflow }));
                                    if (actual !== expected) {
                                        differences.push(`${start} with ${monthCode}-${day}, ${overflow}: ${actual}, not ${expected}`);
                                    }
                                }
                            }
                        }
                    }
                }
                return differences.slice(0, 10).join('\n');
            })()
            """).AsString().Should().BeEmpty();
    }

    // A year decides which month and day the fields name, and is then given up
    [Theory]
    [InlineData("coptic", "year: 1739, monthCode: 'M01', day: 1", "1972-09-11")]
    [InlineData("coptic", "year: 1739, month: 13, day: 6", "1971-09-11")]
    [InlineData("coptic", "era: 'am', eraYear: 1740, monthCode: 'M13', day: 6", "1972-09-10")]
    [InlineData("islamic-civil", "year: 1444, monthCode: 'M12', day: 30", "1972-02-15")]
    [InlineData("gregory", "year: 2021, month: 2, day: 29", "1972-02-28")]
    [InlineData("gregory", "era: 'ce', eraYear: 2021, monthCode: 'M02', day: 29", "1972-02-28")]
    [InlineData("buddhist", "year: 2564, monthCode: 'M02', day: 29", "1972-02-28")]
    [InlineData("buddhist", "year: 2563, monthCode: 'M02', day: 29", "1972-02-29")]
    [InlineData("roc", "year: 112, monthCode: 'M02', day: 29", "1972-02-28")]
    [InlineData("roc", "year: 113, monthCode: 'M02', day: 29", "1972-02-29")]
    // The year does not have the leap month, so it is the regular one
    [Theory]
    [InlineData("hebrew", "year: 5783, monthCode: 'M05L', day: 1", "1972-02-16")]
    [InlineData("hebrew", "year: 5784, monthCode: 'M05L', day: 1", "1970-02-07")]
    [InlineData("chinese", "year: 2021, monthCode: 'M05L', day: 6", "1972-06-16")]
    [InlineData("chinese", "year: 2009, monthCode: 'M05L', day: 6", "1971-06-28")]
    // and the ordinal beside it is that of the regular month
    [Theory]
    [InlineData("hebrew", "year: 5783, month: 6, monthCode: 'M05L', day: 1", "1972-02-16")]
    [InlineData("hebrew", "year: 5784, month: 6, monthCode: 'M05L', day: 1", "1970-02-07")]
    [InlineData("chinese", "year: 2021, month: 5, monthCode: 'M05L', day: 1", "1972-06-11")]
    [InlineData("chinese", "year: 2020, month: 7, monthCode: 'M06L', day: 1", "1972-07-11")]
    // The limits are those of ISO dates, whatever number the calendar gives the year
    [Theory]
    [InlineData("buddhist", "year: 276303, monthCode: 'M02', day: 29", "1972-02-29")]
    [InlineData("roc", "year: -273732, monthCode: 'M02', day: 29", "1972-02-28")]
    [InlineData("hebrew", "year: 279000, monthCode: 'M01', day: 1", "1972-09-09")]
    [InlineData("islamic-civil", "year: 283000, monthCode: 'M01', day: 1", "1972-02-16")]
    public void AYearConstrainsTheMonthAndTheDay(string calendar, string fields, string expected)
    {
        var engine = new Engine();
        engine.Evaluate($"Temporal.PlainMonthDay.from({{ calendar: '{calendar}', {fields} }}).toString()")
            .AsString().Should().Be($"{expected}[u-ca={calendar}]");
        engine.Evaluate($"Temporal.PlainMonthDay.from({{ calendar: '{calendar}', monthCode: 'M01', day: 3 }}).with({{ {fields} }}).toString()")
            .AsString().Should().Be($"{expected}[u-ca={calendar}]");
    }

    /// <summary>
    /// The reference year is no field of a month-day, so a receiver that was constructed with one of its own does not
    /// limit the day by it.
    /// </summary>
    [Theory]
    [InlineData("iso8601", "02-29")]
    [InlineData("gregory", "1972-02-29[u-ca=gregory]")]
    public void WithDoesNotUseTheReferenceYearOfTheReceiver(string calendar, string expected)
    {
        new Engine().Evaluate($"new Temporal.PlainMonthDay(1, 31, '{calendar}', 2023).with({{ monthCode: 'M02', day: 29 }}).toString()")
            .AsString().Should().Be(expected);
    }

    [Theory]
    [InlineData("coptic", "monthCode: 'M00', day: 1", "RangeError")]
    [InlineData("coptic", "monthCode: 'M14', day: 1", "RangeError")]
    [InlineData("coptic", "monthCode: 'M01L', day: 1", "RangeError")]
    [InlineData("hebrew", "monthCode: 'M04L', day: 1", "RangeError")]
    [InlineData("gregory", "monthCode: 'M13', day: 1", "RangeError")]
    [InlineData("gregory", "month: 2, day: 1", "TypeError")]
    [InlineData("gregory", "month: 2, monthCode: 'M02', day: 1", "TypeError")]
    [InlineData("gregory", "era: 'ce', monthCode: 'M02', day: 1", "TypeError")]
    [InlineData("gregory", "eraYear: 2021, monthCode: 'M02', day: 1", "TypeError")]
    [InlineData("gregory", "era: 'no', eraYear: 2021, monthCode: 'M02', day: 1", "RangeError")]
    [InlineData("gregory", "era: 'ce', eraYear: 2021, year: 2020, monthCode: 'M02', day: 1", "RangeError")]
    [InlineData("coptic", "year: 1739, month: 3, monthCode: 'M02', day: 1", "RangeError")]
    // The ordinal is that of neither the leap month, which the year does not have, nor the regular one
    [Theory]
    [InlineData("hebrew", "year: 5783, month: 5, monthCode: 'M05L', day: 1", "RangeError")]
    [InlineData("chinese", "year: 2021, month: 6, monthCode: 'M05L', day: 1", "RangeError")]
    [InlineData("roc", "year: 275760, monthCode: 'M02', day: 29", "RangeError")]
    [InlineData("buddhist", "year: -271821, monthCode: 'M02', day: 29", "RangeError")]
    [InlineData("coptic", "year: 275760, monthCode: 'M01', day: 1", "RangeError")]
    [InlineData("coptic", "year: 2147483647, monthCode: 'M01', day: 1", "RangeError")]
    [InlineData("coptic", "year: 2147483647, month: 1, monthCode: 'M01', day: 1", "RangeError")]
    [InlineData("ethioaa", "year: 2147483647, month: 1, monthCode: 'M01', day: 1", "RangeError")]
    [InlineData("hebrew", "year: 2147483647, month: 1, monthCode: 'M01', day: 1", "RangeError")]
    [InlineData("persian", "year: 2147483647, month: 1, monthCode: 'M01', day: 1", "RangeError")]
    [InlineData("persian", "year: 2146000000, month: 1, monthCode: 'M01', day: 1", "RangeError")]
    [InlineData("persian", "year: -2147483648, month: 1, monthCode: 'M01', day: 1", "RangeError")]
    public void FieldsThatNameNoMonthAndDayAreRefused(string calendar, string fields, string expected)
    {
        var engine = new Engine();
        engine.Execute("const outcome = f => { try { return f().toString(); } catch (e) { return e.constructor.name; } };");

        engine.Evaluate($"outcome(() => Temporal.PlainMonthDay.from({{ calendar: '{calendar}', {fields} }}))").AsString().Should().Be(expected);
        engine.Evaluate($"outcome(() => Temporal.PlainMonthDay.from({{ calendar: '{calendar}', monthCode: 'M01', day: 3 }}).with({{ {fields} }}))")
            .AsString().Should().Be(expected);
    }

    [Theory]
    [InlineData("hebrew", "year: 5783, monthCode: 'M05L', day: 1")]
    [InlineData("hebrew", "year: 5783, month: 6, monthCode: 'M05L', day: 1")]
    [InlineData("chinese", "year: 2021, monthCode: 'M05L', day: 1")]
    [InlineData("gregory", "year: 2021, monthCode: 'M02', day: 29")]
    [InlineData("roc", "year: 112, monthCode: 'M02', day: 29")]
    [InlineData("coptic", "year: 1740, monthCode: 'M13', day: 6")]
    public void AYearThatDoesNotHaveTheMonthAndDayRejectsThem(string calendar, string fields)
    {
        var engine = new Engine();
        engine.Execute($"const start = Temporal.PlainMonthDay.from({{ calendar: '{calendar}', monthCode: 'M01', day: 3 }});");

        Invoking(() => engine.Evaluate($"start.with({{ {fields} }}, {{ overflow: 'reject' }})")).Should().ThrowExactly<JavaScriptException>()
            .Which.Error.Get("name").AsString().Should().Be("RangeError");
        Invoking(() => engine.Evaluate($"Temporal.PlainMonthDay.from({{ calendar: '{calendar}', {fields} }}, {{ overflow: 'reject' }})")).Should().ThrowExactly<JavaScriptException>()
            .Which.Error.Get("name").AsString().Should().Be("RangeError");
    }

    [Fact]
    public void WithNeedsAFieldItKnows()
    {
        Invoking(() => new Engine().Evaluate("Temporal.PlainMonthDay.from({ calendar: 'coptic', monthCode: 'M01', day: 3 }).with({ months: 2 })"))
            .Should().ThrowExactly<JavaScriptException>().Which.Error.Get("name").AsString().Should().Be("TypeError");
    }

    // https://tc39.es/proposal-temporal/#sec-temporal-preparecalendarfields reads all fields before the options, and
    // converts each as it reads it, so a malformed month code ends the reading
    [Theory]
    [InlineData("gregory", "day: 1", "day,era,eraYear,month,monthCode,year,overflow", "day,era,eraYear,month,monthCode,year,overflow,TypeError")]
    [InlineData("iso8601", "monthCode: 'M13'", "day,month,monthCode,year,overflow,RangeError", "day,month,monthCode,year,overflow,TypeError")]
    [InlineData("gregory", "monthCode: 'M1'", "day,era,eraYear,month,monthCode,RangeError", "day,era,eraYear,month,monthCode,RangeError")]
    [InlineData("chinese", "monthCode: 'M02'", "day,month,monthCode,year,overflow", "day,month,monthCode,year,overflow,TypeError")]
    [InlineData("gregory", "era: 'ce', monthCode: 'M02', day: 1", "day,era,eraYear,month,monthCode,year,overflow,TypeError", "day,era,eraYear,month,monthCode,year,overflow,TypeError")]
    [InlineData("gregory", "era: Symbol(), eraYear: 1", "day,era,TypeError", "day,era,TypeError")]
    public void FieldsAreReadInOrderAndBeforeTheOptions(string calendar, string fields, string expectedWith, string expectedFrom)
    {
        var engine = new Engine();
        engine.Execute($$"""
            function reads(action) {
                const log = [];
                const spy = target => new Proxy(target, {
                    get(t, key) { if (key !== 'calendar' && key !== 'timeZone') log.push(key); return t[key]; }
                });
                try { action(spy); } catch (e) { log.push(e.constructor.name); }
                return log.join();
            }
            const start = Temporal.PlainMonthDay.from({ calendar: '{{calendar}}', monthCode: 'M01', day: 3 });
            """);

        engine.Evaluate($"reads(spy => start.with(spy({{ {fields} }}), spy({{ overflow: 'constrain' }})))").AsString().Should().Be(expectedWith);
        engine.Evaluate($"reads(spy => Temporal.PlainMonthDay.from(spy({{ calendar: '{calendar}', {fields} }}), spy({{ overflow: 'constrain' }})))").AsString().Should().Be(expectedFrom);
    }
}
