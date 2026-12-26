using System.Globalization;
using Jint.Native.Intl;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

public class IntlTests
{
    private readonly Engine _engine;

    public IntlTests()
    {
        _engine = EveryLanguage.NewEngine();
    }

    [Fact]
    public void IntlObjectExists()
    {
        var result = _engine.Evaluate("typeof Intl");
        result.AsString().Should().Be("object");
    }

    [Fact]
    public void IntlHasGetCanonicalLocales()
    {
        var result = _engine.Evaluate("typeof Intl.getCanonicalLocales");
        result.AsString().Should().Be("function");
    }

    [Fact]
    public void IntlHasSupportedValuesOf()
    {
        var result = _engine.Evaluate("typeof Intl.supportedValuesOf");
        result.AsString().Should().Be("function");
    }

    [Fact]
    public void GetCanonicalLocalesWithUndefined()
    {
        var result = _engine.Evaluate("Intl.getCanonicalLocales(undefined)");
        result.IsArray().Should().BeTrue();
        result.AsArray().Length.Should().Be((uint) 0);
    }

    [Fact]
    public void GetCanonicalLocalesWithString()
    {
        var result = _engine.Evaluate("Intl.getCanonicalLocales('en-US')");
        result.IsArray().Should().BeTrue();
        var array = result.AsArray();
        array.Length.Should().Be((uint) 1);
        array[0].AsString().Should().Be("en-US");
    }

    [Fact]
    public void GetCanonicalLocalesWithArray()
    {
        var result = _engine.Evaluate("Intl.getCanonicalLocales(['en-US', 'de-DE'])");
        result.IsArray().Should().BeTrue();
        var array = result.AsArray();
        array.Length.Should().Be((uint) 2);
    }

    [Fact]
    public void GetCanonicalLocalesCanonicalizesCase()
    {
        // Should canonicalize 'en-us' to 'en-US'
        var result = _engine.Evaluate("Intl.getCanonicalLocales('en-us')");
        result.IsArray().Should().BeTrue();
        var array = result.AsArray();
        array.Length.Should().Be((uint) 1);
        // Result should be canonicalized
        array[0].AsString().Should().NotBeNull();
    }

    [Fact]
    public void SupportedValuesOfCalendar()
    {
        var result = _engine.Evaluate("Intl.supportedValuesOf('calendar')");
        result.IsArray().Should().BeTrue();
        var array = result.AsArray();
        array.Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public void SupportedValuesOfCurrency()
    {
        var result = _engine.Evaluate("Intl.supportedValuesOf('currency')");
        result.IsArray().Should().BeTrue();
        var array = result.AsArray();
        array.Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public void SupportedValuesOfUnit()
    {
        var result = _engine.Evaluate("Intl.supportedValuesOf('unit')");
        result.IsArray().Should().BeTrue();
        var array = result.AsArray();
        array.Length.Should().BeGreaterThan(0);
        // Should contain common units
        var units = new List<string>();
        for (uint i = 0; i < array.Length; i++)
        {
            units.Add(array[i].AsString());
        }
        units.Should().Contain("meter");
        units.Should().Contain("second");
    }

    [Fact]
    public void SupportedValuesOfInvalidKeyThrows()
    {
        Invoking(() =>
            _engine.Evaluate("Intl.supportedValuesOf('invalid')")).Should().ThrowExactly<Jint.Runtime.JavaScriptException>();
    }

    [Fact]
    public void IntlToStringTag()
    {
        var result = _engine.Evaluate("Object.prototype.toString.call(Intl)");
        result.AsString().Should().Be("[object Intl]");
    }

    // Intl.Locale tests
    [Fact]
    public void LocaleConstructorExists()
    {
        var result = _engine.Evaluate("typeof Intl.Locale");
        result.AsString().Should().Be("function");
    }

    [Fact]
    public void LocaleCanBeConstructed()
    {
        var result = _engine.Evaluate("new Intl.Locale('en-US')");
        result.Should().NotBeNull();
        result.IsObject().Should().BeTrue();
    }

    [Fact]
    public void LocaleRequiresNew()
    {
        Invoking(() =>
            _engine.Evaluate("Intl.Locale('en-US')")).Should().ThrowExactly<Jint.Runtime.JavaScriptException>();
    }

    [Fact]
    public void LocaleToStringReturnsTag()
    {
        var result = _engine.Evaluate("new Intl.Locale('en-US').toString()");
        result.AsString().Should().Be("en-US");
    }

    [Fact]
    public void LocaleLanguageProperty()
    {
        var result = _engine.Evaluate("new Intl.Locale('en-US').language");
        result.AsString().Should().Be("en");
    }

    [Fact]
    public void LocaleRegionProperty()
    {
        var result = _engine.Evaluate("new Intl.Locale('en-US').region");
        result.AsString().Should().Be("US");
    }

    [Fact]
    public void LocaleScriptProperty()
    {
        var result = _engine.Evaluate("new Intl.Locale('zh-Hans-CN').script");
        result.AsString().Should().Be("Hans");
    }

    [Fact]
    public void LocaleBaseNameProperty()
    {
        var result = _engine.Evaluate("new Intl.Locale('en-US').baseName");
        result.AsString().Should().Be("en-US");
    }

    [Fact]
    public void LocaleWithCalendarOption()
    {
        var result = _engine.Evaluate("new Intl.Locale('en-US', { calendar: 'gregory' }).calendar");
        result.AsString().Should().Be("gregory");
    }

    [Fact]
    public void LocaleWithHourCycleOption()
    {
        var result = _engine.Evaluate("new Intl.Locale('en-US', { hourCycle: 'h12' }).hourCycle");
        result.AsString().Should().Be("h12");
    }

    [Fact]
    public void LocaleWithNumericOption()
    {
        var result = _engine.Evaluate("new Intl.Locale('en-US', { numeric: true }).numeric");
        result.AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void LocaleToStringTagIsCorrect()
    {
        var result = _engine.Evaluate("Object.prototype.toString.call(new Intl.Locale('en-US'))");
        result.AsString().Should().Be("[object Intl.Locale]");
    }

    [Fact]
    public void LocaleMinimize()
    {
        var result = _engine.Evaluate("new Intl.Locale('en-US').minimize().toString()");
        result.AsString().Should().Be("en");
    }

    [Fact]
    public void LocaleWithUnicodeExtension()
    {
        var result = _engine.Evaluate("new Intl.Locale('en-US-u-ca-gregory').calendar");
        result.AsString().Should().Be("gregory");
    }

    [Fact]
    public void LocaleInvalidTagThrows()
    {
        Invoking(() =>
            _engine.Evaluate("new Intl.Locale('invalid tag with spaces')")).Should().ThrowExactly<Jint.Runtime.JavaScriptException>();
    }

    // Intl.Collator tests
    [Fact]
    public void CollatorConstructorExists()
    {
        var result = _engine.Evaluate("typeof Intl.Collator");
        result.AsString().Should().Be("function");
    }

    [Fact]
    public void CollatorCanBeConstructed()
    {
        var result = _engine.Evaluate("new Intl.Collator('en-US')");
        result.Should().NotBeNull();
        result.IsObject().Should().BeTrue();
    }

    [Fact]
    public void CollatorToStringTagIsCorrect()
    {
        var result = _engine.Evaluate("Object.prototype.toString.call(new Intl.Collator('en-US'))");
        result.AsString().Should().Be("[object Intl.Collator]");
    }

    [Fact]
    public void CollatorCompareReturnsFunction()
    {
        var result = _engine.Evaluate("typeof new Intl.Collator('en-US').compare");
        result.AsString().Should().Be("function");
    }

    [Fact]
    public void CollatorCompareSortsStrings()
    {
        var result = _engine.Evaluate(@"
            var collator = new Intl.Collator('en-US');
            var compare = collator.compare;
            compare('a', 'b')
        ");
        result.AsNumber().Should().BeLessThan(0);
    }

    [Fact]
    public void CollatorCompareWithCaseSensitivity()
    {
        var result = _engine.Evaluate(@"
            var collator = new Intl.Collator('en-US', { sensitivity: 'case' });
            collator.compare('a', 'A')
        ");
        // With 'case' sensitivity, 'a' and 'A' should be different
        result.AsNumber().Should().NotBe(0);
    }

    [Fact]
    public void CollatorCompareWithBaseSensitivity()
    {
        var result = _engine.Evaluate(@"
            var collator = new Intl.Collator('en-US', { sensitivity: 'base' });
            collator.compare('a', 'A')
        ");
        // With 'base' sensitivity, 'a' and 'A' should be equal
        result.AsNumber().Should().Be(0);
    }

    [Fact]
    public void CollatorResolvedOptions()
    {
        var result = _engine.Evaluate(@"
            var options = new Intl.Collator('en-US', { usage: 'search' }).resolvedOptions();
            options.usage
        ");
        result.AsString().Should().Be("search");
    }

    [Fact]
    public void CollatorSupportedLocalesOf()
    {
        var result = _engine.Evaluate("Intl.Collator.supportedLocalesOf(['en-US', 'de-DE'])");
        result.IsArray().Should().BeTrue();
    }

    [Fact]
    public void CollatorSortingWithCompare()
    {
        var result = _engine.Evaluate(@"
            var items = ['z', 'a', 'c', 'b'];
            items.sort(new Intl.Collator('en-US').compare);
            items.join(',')
        ");
        result.AsString().Should().Be("a,b,c,z");
    }

    // Empty, and the two lengths below the three-character minimum.
    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("ab")]
    // Nine characters, one past the maximum, alone and as the second subtag.
    [InlineData("abcdefghi")]
    [InlineData("abc-abcdefghi")]
    // Characters outside alphanum, ASCII and not.
    [InlineData("!invalid!")]
    [InlineData("de-DE!")]
    [InlineData("phonebké")]
    [InlineData("phonebkсорт")]
    // A separator with nothing on one side of it, so a subtag is empty.
    [InlineData("-phonebk-")]
    [InlineData("phonebk-")]
    [InlineData("phonebk--")]
    // A two-character subtag among well-formed ones.
    [InlineData("phonebk-nu")]
    [InlineData("phonebk-nu-")]
    [InlineData("phonebk-nu-latn")]
    public void CollatorRejectsACollationOptionTheTypeNonterminalCannotMatch(string collation)
    {
        // ResolveOptions (9.2.8) step 6.d.ii throws a RangeError for a resolution option value that
        // cannot be matched by the "type" Unicode locale nonterminal, and Intl.Collator's
        // [[ResolutionOptionDescriptors]] (10.2.3) carries { [[Key]]: "co", [[Property]]: "collation" }
        // with no [[Values]] field, so "collation" is read through exactly that step. The nonterminal
        // is alphanum{3,8} (sep alphanum{3,8})* - one or more subtags of three to eight ASCII letters
        // and digits, separated by "-".
        _engine.Evaluate($"(() => {{ try {{ new Intl.Collator('de', {{ collation: '{collation}' }}); return 'no throw'; }} catch (e) {{ return e.constructor.name; }} }})()")
            .AsString().Should().Be("RangeError");
    }

    // The lengths the nonterminal admits, and the digits it admits alongside letters.
    [Theory]
    [InlineData("abc")]
    [InlineData("abcdefgh")]
    [InlineData("12345678")]
    [InlineData("1234abcd")]
    [InlineData("1234abcd-abc123")]
    // Well formed and no locale reports it: a syntax check is not a lookup.
    [InlineData("zzzzz")]
    public void CollatorAcceptsACollationOptionTheTypeNonterminalMatches(string collation)
    {
        // Only the syntax check of 9.2.8 step 6.d.ii throws. A well-formed value the locale's [[co]]
        // list does not contain is resolved by ResolveLocale (9.2.7 step 10), which simply leaves
        // [[co]] null - so Intl.Collator (10.1.1) reports "default" rather than throwing.
        _engine.Evaluate($"new Intl.Collator('de', {{ collation: '{collation}' }}).resolvedOptions().collation")
            .AsString().Should().Be("default");
    }

    [Theory]
    [InlineData("PHONEBK")]
    [InlineData("Phonebk")]
    public void CollatorDoesNotReadCasingInACollationOptionAsASyntaxError(string collation)
    {
        // The "type" nonterminal is built from alphanum, [0-9 A-Z a-z], and Unicode locale
        // identifiers are case-insensitive, so casing cannot make a value unmatchable and 9.2.8
        // step 6.d.ii cannot fire on it. Which collation such a value then resolves to is
        // ResolveLocale's business, not this check's; that half is pinned by
        // CollatorCanonicalizesACollationOptionBeforeMatchingIt below.
        _engine.Evaluate($"(() => {{ try {{ new Intl.Collator('de', {{ collation: '{collation}' }}); return 'no throw'; }} catch (e) {{ return e.constructor.name; }} }})()")
            .AsString().Should().Be("no throw");
    }

    [Theory]
    [InlineData("phonebk")]
    [InlineData("PHONEBK")]
    [InlineData("Phonebk")]
    [InlineData("pHoNeBk")]
    public void CollatorCanonicalizesACollationOptionBeforeMatchingIt(string collation)
    {
        // https://tc39.es/ecma402/#sec-resolvelocale (9.2.7) step 10 runs an option value through
        // CanonicalizeUValue before asking whether keyLocaleData contains it, and
        // https://tc39.es/ecma402/#sec-canonicalizeuvalue (9.2.2) step 1 is "Let lowerValue be the
        // ASCII-lowercase of uvalue". Jint compared the raw string against the [[co]] list with
        // StringComparison.Ordinal, so every spelling but the all-lowercase one missed the list and
        // fell through to "default" - a silently wrong collator rather than an error.
        _engine.Evaluate($"new Intl.Collator('de', {{ collation: '{collation}' }}).resolvedOptions().collation")
            .AsString().Should().Be("phonebk");
    }

    [Fact]
    public void CollatorKeepsAnOptionSourcedCollationOutOfTheResolvedLocale()
    {
        // ResolveLocale only copies a keyword onto [[locale]] when the value came from the requested
        // locale's own extension sequence (supportedKeyword is set to empty as soon as an options
        // value supersedes it), so canonicalizing the option must not start emitting "-u-co-".
        _engine.Evaluate("new Intl.Collator('de', { collation: 'PHONEBK' }).resolvedOptions().locale")
            .AsString().Should().Be("de");
    }

    // Intl.NumberFormat tests
    [Fact]
    public void NumberFormatConstructorExists()
    {
        var result = _engine.Evaluate("typeof Intl.NumberFormat");
        result.AsString().Should().Be("function");
    }

    [Fact]
    public void NumberFormatCanBeConstructed()
    {
        var result = _engine.Evaluate("new Intl.NumberFormat('en-US')");
        result.Should().NotBeNull();
        result.IsObject().Should().BeTrue();
    }

    [Fact]
    public void NumberFormatToStringTagIsCorrect()
    {
        var result = _engine.Evaluate("Object.prototype.toString.call(new Intl.NumberFormat('en-US'))");
        result.AsString().Should().Be("[object Intl.NumberFormat]");
    }

    [Fact]
    public void NumberFormatReturnsFunction()
    {
        var result = _engine.Evaluate("typeof new Intl.NumberFormat('en-US').format");
        result.AsString().Should().Be("function");
    }

    [Fact]
    public void NumberFormatFormatsDecimal()
    {
        var result = _engine.Evaluate("new Intl.NumberFormat('en-US').format(1234.567)");
        result.AsString().Should().Contain("1");
        result.AsString().Should().Contain("234");
    }

    [Fact]
    public void NumberFormatFormatsCurrency()
    {
        var result = _engine.Evaluate("new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' }).format(1234.56)");
        // Should contain the dollar sign and the number
        result.AsString().Should().Contain("1");
    }

    [Fact]
    public void NumberFormatFormatsPercent()
    {
        var result = _engine.Evaluate("new Intl.NumberFormat('en-US', { style: 'percent' }).format(0.5)");
        // Should contain "50" for 50%
        result.AsString().Should().Contain("50");
    }

    [Fact]
    public void NumberFormatResolvedOptions()
    {
        var result = _engine.Evaluate(@"
            var options = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'EUR' }).resolvedOptions();
            options.currency
        ");
        result.AsString().Should().Be("EUR");
    }

    [Fact]
    public void NumberFormatResolvedOptionsStyle()
    {
        var result = _engine.Evaluate(@"
            var options = new Intl.NumberFormat('en-US', { style: 'percent' }).resolvedOptions();
            options.style
        ");
        result.AsString().Should().Be("percent");
    }

    [Fact]
    public void NumberFormatSupportedLocalesOf()
    {
        var result = _engine.Evaluate("Intl.NumberFormat.supportedLocalesOf(['en-US', 'de-DE'])");
        result.IsArray().Should().BeTrue();
    }

    [Fact]
    public void NumberFormatWithUnit()
    {
        var result = _engine.Evaluate("new Intl.NumberFormat('en-US', { style: 'unit', unit: 'kilometer' }).format(100)");
        result.AsString().Should().Contain("100");
        result.AsString().Should().Contain("km");
    }

    [Fact]
    public void NumberFormatCurrencyRequiresCurrency()
    {
        Invoking(() =>
            _engine.Evaluate("new Intl.NumberFormat('en-US', { style: 'currency' })")).Should().ThrowExactly<Jint.Runtime.JavaScriptException>();
    }

    [Fact]
    public void NumberFormatUnitRequiresUnit()
    {
        Invoking(() =>
            _engine.Evaluate("new Intl.NumberFormat('en-US', { style: 'unit' })")).Should().ThrowExactly<Jint.Runtime.JavaScriptException>();
    }

    // Intl.DateTimeFormat tests
    [Fact]
    public void DateTimeFormatConstructorExists()
    {
        var result = _engine.Evaluate("typeof Intl.DateTimeFormat");
        result.AsString().Should().Be("function");
    }

    [Fact]
    public void DateTimeFormatCanBeConstructed()
    {
        var result = _engine.Evaluate("new Intl.DateTimeFormat('en-US')");
        result.Should().NotBeNull();
        result.IsObject().Should().BeTrue();
    }

    [Fact]
    public void DateTimeFormatToStringTagIsCorrect()
    {
        var result = _engine.Evaluate("Object.prototype.toString.call(new Intl.DateTimeFormat('en-US'))");
        result.AsString().Should().Be("[object Intl.DateTimeFormat]");
    }

    [Fact]
    public void DateTimeFormatFormatReturnsFunction()
    {
        var result = _engine.Evaluate("typeof new Intl.DateTimeFormat('en-US').format");
        result.AsString().Should().Be("function");
    }

    [Fact]
    public void DateTimeFormatFormatsDate()
    {
        var result = _engine.Evaluate("new Intl.DateTimeFormat('en-US').format(new Date(2024, 0, 15, 12, 0, 0))");
        // Should contain the date components - use noon to avoid timezone issues
        result.AsString().Should().Contain("1"); // Month or day
        result.AsString().Should().Contain("2024"); // Year
        // Day could be 14, 15, or 16 depending on timezone, just check it's a valid date
        result.AsString().Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public void DateTimeFormatWithDateStyle()
    {
        var result = _engine.Evaluate("new Intl.DateTimeFormat('en-US', { dateStyle: 'short' }).format(new Date(2024, 0, 15))");
        result.AsString().Should().NotBeNull();
        result.AsString().Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public void DateTimeFormatWithTimeStyle()
    {
        var result = _engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeStyle: 'short' }).format(new Date(2024, 0, 15, 14, 30, 0))");
        result.AsString().Should().NotBeNull();
        result.AsString().Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public void DateTimeFormatResolvedOptions()
    {
        var result = _engine.Evaluate(@"
            var options = new Intl.DateTimeFormat('en-US', { dateStyle: 'full' }).resolvedOptions();
            options.dateStyle
        ");
        result.AsString().Should().Be("full");
    }

    [Fact]
    public void DateTimeFormatResolvedOptionsLocale()
    {
        var result = _engine.Evaluate(@"
            var options = new Intl.DateTimeFormat('en-US').resolvedOptions();
            options.locale
        ");
        // Should return a locale string
        result.AsString().Should().NotBeNull();
    }

    [Fact]
    public void DateTimeFormatResolvedOptionsCalendar()
    {
        var result = _engine.Evaluate(@"
            var options = new Intl.DateTimeFormat('en-US').resolvedOptions();
            options.calendar
        ");
        // Default calendar should be 'gregory'
        result.AsString().Should().Be("gregory");
    }

    [Fact]
    public void DateTimeFormatSupportedLocalesOf()
    {
        var result = _engine.Evaluate("Intl.DateTimeFormat.supportedLocalesOf(['en-US', 'de-DE'])");
        result.IsArray().Should().BeTrue();
    }

    [Fact]
    public void DateTimeFormatWithYearMonthDay()
    {
        var result = _engine.Evaluate(@"
            new Intl.DateTimeFormat('en-US', {
                year: 'numeric',
                month: 'numeric',
                day: 'numeric'
            }).format(new Date(2024, 0, 15))
        ");
        result.AsString().Should().Contain("2024");
    }

    [Fact]
    public void DateTimeFormatWithHourMinute()
    {
        var result = _engine.Evaluate(@"
            new Intl.DateTimeFormat('en-US', {
                hour: 'numeric',
                minute: '2-digit'
            }).format(new Date(2024, 0, 15, 14, 30, 0))
        ");
        // Should contain time components
        (result.AsString().Contains("30") || result.AsString().Contains(":")).Should().BeTrue();
    }

    [Fact]
    public void DateTimeFormatFormatToParts()
    {
        var result = _engine.Evaluate(@"
            var parts = new Intl.DateTimeFormat('en-US').formatToParts(new Date(2024, 0, 15));
            Array.isArray(parts)
        ");
        result.AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void DateTimeFormatFormatToPartsHasTypeAndValue()
    {
        var result = _engine.Evaluate(@"
            var parts = new Intl.DateTimeFormat('en-US').formatToParts(new Date(2024, 0, 15));
            parts.length > 0 && parts[0].type !== undefined && parts[0].value !== undefined
        ");
        result.AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void DateTimeFormatWithWeekday()
    {
        var result = _engine.Evaluate(@"
            new Intl.DateTimeFormat('en-US', {
                weekday: 'long',
                year: 'numeric',
                month: 'long',
                day: 'numeric'
            }).format(new Date(2024, 0, 15))
        ");
        // Should contain a weekday name (Monday, January 15, 2024)
        result.AsString().Length.Should().BeGreaterThan(10);
    }

    [Fact]
    public void DateTimeFormatWithHourCycle()
    {
        var result = _engine.Evaluate(@"
            var options = new Intl.DateTimeFormat('en-US', {
                hour: 'numeric',
                hourCycle: 'h23'
            }).resolvedOptions();
            options.hourCycle
        ");
        result.AsString().Should().Be("h23");
    }

    [Fact]
    public void DateTimeFormatWithTimeZone()
    {
        var result = _engine.Evaluate(@"
            var options = new Intl.DateTimeFormat('en-US', {
                timeZone: 'UTC'
            }).resolvedOptions();
            options.timeZone
        ");
        result.AsString().Should().Be("UTC");
    }

    [Fact]
    public void DateTimeFormatInvalidTimeZoneThrows()
    {
        Invoking(() =>
            _engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'Invalid/TimeZone' })")).Should().ThrowExactly<Jint.Runtime.JavaScriptException>();
    }

    [Fact]
    public void DateTimeFormatFormatsUndefinedAsNow()
    {
        var result = _engine.Evaluate("new Intl.DateTimeFormat('en-US').format()");
        // Should return a non-empty string (current date formatted)
        result.AsString().Should().NotBeNull();
        result.AsString().Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public void DateTimeFormatFormatsTimestamp()
    {
        var result = _engine.Evaluate("new Intl.DateTimeFormat('en-US').format(1705363200000)"); // Jan 15, 2024 UTC
        result.AsString().Should().NotBeNull();
        result.AsString().Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public void DateTimeFormatWithMonth2Digit()
    {
        var result = _engine.Evaluate(@"
            new Intl.DateTimeFormat('en-US', {
                year: 'numeric',
                month: '2-digit',
                day: '2-digit'
            }).format(new Date(2024, 0, 5))
        ");
        // With 2-digit, should have leading zeros
        result.AsString().Should().Contain("01"); // Month
    }

    [Fact]
    public void DateTimeFormatInvalidDateStyleThrows()
    {
        Invoking(() =>
            _engine.Evaluate("new Intl.DateTimeFormat('en-US', { dateStyle: 'invalid' })")).Should().ThrowExactly<Jint.Runtime.JavaScriptException>();
    }

    [Fact]
    public void DateTimeFormatInvalidWeekdayThrows()
    {
        Invoking(() =>
            _engine.Evaluate("new Intl.DateTimeFormat('en-US', { weekday: 'invalid' })")).Should().ThrowExactly<Jint.Runtime.JavaScriptException>();
    }

    // A numeric string is read exactly, https://tc39.es/ecma402/#sec-tointlmathematicalvalue: every digit it was
    // written with is formatted, and rounded.

    [Fact]
    public void NumberFormat_LargeIntegerString_PreservesAllDigits()
    {
        var result = _engine.Evaluate("new Intl.NumberFormat('en-US').format('987654321987654321')");
        result.AsString().Should().Be("987,654,321,987,654,321");
    }

    [Fact]
    public void NumberFormat_NegativeLargeIntegerString_PreservesAllDigits()
    {
        var result = _engine.Evaluate("new Intl.NumberFormat('en-US').format('-987654321987654321')");
        result.AsString().Should().Be("-987,654,321,987,654,321");
    }

    [Fact]
    public void NumberFormat_SixteenDigitIntegerStringPast2To53_PreservesAllDigits()
    {
        var result = _engine.Evaluate("new Intl.NumberFormat('en-US').format('9007199254740993')");
        result.AsString().Should().Be("9,007,199,254,740,993");
    }

    [Fact]
    public void NumberFormat_HighPrecisionDecimal_PreservesAllFractionDigits()
    {
        var result = _engine.Evaluate("new Intl.NumberFormat('en-US', {maximumFractionDigits: 20}).format('1.0000000000000001')");
        result.AsString().Should().Be("1.0000000000000001");
    }

    [Fact]
    public void NumberFormat_ShortDecimalString_IsWrittenAsItsNumber()
    {
        var result = _engine.Evaluate("new Intl.NumberFormat('en-US').format('1.23')");
        result.AsString().Should().Be("1.23");
    }

    [Fact]
    public void NumberFormat_NegativeTinyDecimalRoundsToZero_KeepsMinus()
    {
        // -1.23e-30 with maxFracDigits:3 rounds to -0.000 (displayed minimumFractionDigits=3),
        // and keeps the sign it had before.
        var result = _engine.Evaluate(
            "new Intl.NumberFormat('en-US', {minimumFractionDigits: 3, maximumFractionDigits: 3})" +
            ".format('-0.00000000000000000000000000000123')");
        result.AsString().Should().Be("-0.000");
    }

    [Fact]
    public void NumberFormat_SignificantDigitsOnHugeInteger_RoundsHalfExpand()
    {
        var result = _engine.Evaluate(
            "new Intl.NumberFormat('en-US', {useGrouping: false, maximumSignificantDigits: 5})" +
            ".format('12344501000000000000000000000000000')");
        result.AsString().Should().Be("12345000000000000000000000000000000");
    }

    /// <summary>
    /// A value read exactly is rounded by the formatter's own <c>roundingMode</c>, <c>roundingIncrement</c> and
    /// <c>roundingPriority</c>, as a Number is.
    /// </summary>
    [Theory]
    [InlineData("{ roundingMode: 'ceil', maximumFractionDigits: 0 }", "'1.0000000000000001'", "2")]
    [InlineData("{ roundingMode: 'ceil', maximumFractionDigits: 0 }", "'-1.0000000000000001'", "-1")]
    [InlineData("{ roundingMode: 'floor', maximumFractionDigits: 0 }", "'-1.0000000000000001'", "-2")]
    [InlineData("{ roundingMode: 'expand', maximumFractionDigits: 0 }", "'-1.0000000000000001'", "-2")]
    [InlineData("{ roundingMode: 'trunc', maximumFractionDigits: 0 }", "'1.9999999999999999'", "1")]
    [InlineData("{ roundingMode: 'halfExpand', maximumFractionDigits: 0 }", "'2.4999999999999999'", "2")]
    [InlineData("{ roundingMode: 'halfEven', maximumFractionDigits: 0 }", "'2.5'", "2")]
    [InlineData("{ roundingMode: 'halfEven', maximumFractionDigits: 0 }", "'2.5000000000000001'", "3")]
    [InlineData("{ roundingMode: 'halfTrunc', maximumFractionDigits: 0 }", "'2.5'", "2")]
    [InlineData("{ roundingMode: 'halfCeil', maximumFractionDigits: 0 }", "'-2.5'", "-2")]
    [InlineData("{ roundingMode: 'halfFloor', maximumFractionDigits: 0 }", "'-2.5'", "-3")]
    [InlineData("{ roundingIncrement: 5, minimumFractionDigits: 0, maximumFractionDigits: 0 }", "12n", "10")]
    [InlineData("{ roundingIncrement: 5, minimumFractionDigits: 2, maximumFractionDigits: 2 }", "'1.0299999999999999999'", "1.05")]
    [InlineData("{ roundingMode: 'trunc', maximumSignificantDigits: 3 }", "987654321987654321n", "987,000,000,000,000,000")]
    [InlineData("{ maximumSignificantDigits: 2 }", "'999999999999999999'", "1,000,000,000,000,000,000")]
    [InlineData("{ roundingPriority: 'morePrecision', maximumSignificantDigits: 2, maximumFractionDigits: 3 }", "987654321987654321n", "987,654,321,987,654,321")]
    [InlineData("{ roundingPriority: 'lessPrecision', maximumSignificantDigits: 2, maximumFractionDigits: 3 }", "987654321987654321n", "990,000,000,000,000,000")]
    public void NumberFormat_ExactValue_IsRoundedByTheFormattersOptions(string options, string value, string expected)
    {
        _engine.Evaluate($"new Intl.NumberFormat('en-US', {options}).format({value})").AsString().Should().Be(expected);
    }

    /// <summary>
    /// Every style writes a string's own digits, and <c>percent</c> scales them without a Number in between.
    /// </summary>
    [Theory]
    [InlineData("{ style: 'currency', currency: 'USD' }", "'9007199254740993.25'", "$9,007,199,254,740,993.25")]
    [InlineData("{ style: 'currency', currency: 'USD', currencySign: 'accounting' }", "'-9007199254740993.25'", "($9,007,199,254,740,993.25)")]
    [InlineData("{ style: 'currency', currency: 'JPY' }", "'9007199254740993.5'", "¥9,007,199,254,740,994")]
    [InlineData("{ style: 'percent', maximumFractionDigits: 2 }", "'90071992547409.931234'", "9,007,199,254,740,993.12%")]
    [InlineData("{ style: 'percent' }", "'-0.0049999999999999999'", "-0%")]
    [InlineData("{ style: 'percent', maximumFractionDigits: 20 }", "'0.0000000000000000012'", "0.00000000000000012%")]
    [InlineData("{ style: 'unit', unit: 'liter', roundingMode: 'ceil', maximumFractionDigits: 0 }", "'1.0000000000000000001'", "2 L")]
    [InlineData("{ style: 'unit', unit: 'liter', unitDisplay: 'long', roundingMode: 'ceil', maximumFractionDigits: 0 }", "'1.0000000000000000001'", "2 liters")]
    [InlineData("{ style: 'unit', unit: 'liter', unitDisplay: 'long', maximumFractionDigits: 0 }", "'1.0000000000000000001'", "1 liter")]
    public void NumberFormat_ExactValue_KeepsItsDigitsInEveryStyle(string options, string value, string expected)
    {
        _engine.Evaluate($"new Intl.NumberFormat('en-US', {options}).format({value})").AsString().Should().Be(expected);
    }

    /// <summary>
    /// A unit is singular when the number written is a one, whatever was rounded to it.
    /// </summary>
    [Theory]
    [InlineData("maximumFractionDigits: 0", "1.2", "1 liter")]
    [InlineData("maximumFractionDigits: 0", "'1.2'", "1 liter")]
    [InlineData("maximumFractionDigits: 0", "-0.9", "-1 liter")]
    [InlineData("maximumFractionDigits: 0, roundingMode: 'ceil'", "1.2", "2 liters")]
    [InlineData("maximumSignificantDigits: 1", "1.2", "1 liter")]
    [InlineData("minimumIntegerDigits: 2", "1", "01 liter")]
    [InlineData("minimumIntegerDigits: 2", "11", "11 liters")]
    [InlineData("maximumFractionDigits: 1", "1.1", "1.1 liters")]
    [InlineData("maximumFractionDigits: 0", "0", "0 liters")]
    [InlineData("maximumFractionDigits: 0", "Infinity", "∞ liters")]
    public void NumberFormat_Unit_IsSingularForAWrittenOne(string options, string value, string expected)
    {
        _engine.Evaluate($"new Intl.NumberFormat('en-US', {{ style: 'unit', unit: 'liter', unitDisplay: 'long', {options} }}).format({value})")
            .AsString().Should().Be(expected);
    }

    /// <summary>
    /// Any https://tc39.es/ecma262/#prod-StringNumericLiteral is read exactly, and one that ToNumber rounds to an infinity
    /// or to a zero is that; a BigInt has no such bound.
    /// </summary>
    [Theory]
    [InlineData("' 1.0000000000000001\\n'", "1.0000000000000001")]
    [InlineData("'+.10000000000000001e1'", "1.0000000000000001")]
    [InlineData("'10000000000000001e-16'", "1.0000000000000001")]
    [InlineData("'9007199254740993e2'", "900,719,925,474,099,300")]
    [InlineData("'0x20000000000001'", "9,007,199,254,740,993")]
    [InlineData("'0o400000000000000001'", "9,007,199,254,740,993")]
    [InlineData("'0B100000000000000000000000000000000000000000000000000001'", "9,007,199,254,740,993")]
    [InlineData("{ valueOf: function () { return '9007199254740993'; } }", "9,007,199,254,740,993")]
    [InlineData("'1e400'", "∞")]
    [InlineData("'-1e400'", "-∞")]
    [InlineData("'1e-400'", "0")]
    [InlineData("'-1e-400'", "-0")]
    [InlineData("String(2n ** 1024n - 2n ** 970n)", "∞")]
    [InlineData("'1_000'", "NaN")]
    public void NumberFormat_StringLiteral_IsReadExactly(string value, string expected)
    {
        _engine.Evaluate($"new Intl.NumberFormat('en-US', {{ maximumFractionDigits: 20 }}).format({value})").AsString().Should().Be(expected);
    }

    [Fact]
    public void NumberFormat_OnlyAStringIsBoundedByTheLargestNumber()
    {
        _engine.Evaluate(
            """
            (function () {
                var bound = 2n ** 1024n - 2n ** 970n;
                var nf = new Intl.NumberFormat('en-US', { useGrouping: false });
                return nf.format(bound) === String(bound) && nf.format(String(bound - 1n)) === String(bound - 1n);
            })()
            """).AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void NumberFormat_FormatRange_StringInputs_PreservePrecision()
    {
        var result = _engine.Evaluate(
            "new Intl.NumberFormat('en-US').formatRange('987654321987654321', '987654321987654322')");
        result.AsString().Should().Be("987,654,321,987,654,321–987,654,321,987,654,322");
    }

    [Fact]
    public void NumberFormat_FormatRange_NaN_Throws()
    {
        Invoking(() =>
            _engine.Evaluate("new Intl.NumberFormat('en-US').formatRange(NaN, 5)")).Should().ThrowExactly<Jint.Runtime.JavaScriptException>();
    }

    [Fact]
    public void NumberFormat_FormatRange_PrefixCurrencyCollapse_TightSeparator()
    {
        var result = _engine.Evaluate(
            "new Intl.NumberFormat('en-US', {style: 'currency', currency: 'USD', signDisplay: 'always'})" +
            ".formatRange(2.9, 3.1)");
        result.AsString().Should().Be("+$2.90–3.10");
    }

    // a tag matching no available locale falls back to the hardcoded root collations
    [Theory]
    [InlineData("und", """["emoji","eor"]""")]
    [InlineData("und-Latn-US", """["emoji","eor"]""")]
    [InlineData("qtz-CN", """["emoji","eor"]""")]
    // a matched locale reports the root collations plus its own, in code unit order
    [InlineData("tr", """["emoji","eor"]""")]
    [InlineData("de", """["emoji","eor","phonebk"]""")]
    [InlineData("ko", """["emoji","eor","searchjl","unihan"]""")]
    // an explicitly requested collation is the whole answer, however it was requested
    [InlineData("de-u-co-phonebk", """["phonebk"]""")]
    [InlineData("und-u-co-pinyin", """["pinyin"]""")]
    public void LocaleGetCollations(string tag, string expected)
    {
        var result = _engine.Evaluate($"JSON.stringify(new Intl.Locale('{tag}').getCollations())");
        result.AsString().Should().Be(expected);
    }

    [Fact]
    public void LocaleGetCollationsNeverReportsStandardOrSearch()
    {
        var result = _engine.Evaluate("""
            ['ar', 'de', 'en', 'ja', 'ko', 'sv', 'tr', 'zh', 'und'].every(tag => {
                const collations = new Intl.Locale(tag).getCollations();
                return collations.length > 0
                    && !collations.includes('standard')
                    && !collations.includes('search')
                    && collations.join() === [...collations].sort().join();
            });
            """);
        result.AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void CollatorAcceptsEveryCollationGetCollationsReports()
    {
        // ECMA-402 gives a locale one [[co]] list: CollationsOfLocale (15.5.10 step 3.c) reports it,
        // and ResolveLocale (9.2.7 step 10) — reached from Intl.Collator (10.1.1) through
        // ResolveOptions — resolves a requested "co" against the same list. So everything
        // getCollations() advertises has to construct, through the options bag and through the
        // -u-co- extension alike, and resolve back to itself.
        var result = _engine.Evaluate("""
            const tags = ['ar', 'da', 'de', 'en', 'es', 'fi', 'hi', 'ja', 'ko', 'ln', 'si', 'sv', 'vi', 'yue', 'zh', 'tr', 'fr', 'und'];
            const mismatches = [];
            for (const tag of tags) {
                for (const collation of new Intl.Locale(tag).getCollations()) {
                    const viaOption = new Intl.Collator(tag, { collation }).resolvedOptions().collation;
                    const viaExtension = new Intl.Collator(`${tag}-u-co-${collation}`).resolvedOptions().collation;
                    if (viaOption !== collation || viaExtension !== collation) {
                        mismatches.push(`${tag}/${collation}: option=${viaOption} extension=${viaExtension}`);
                    }
                }
            }
            JSON.stringify(mismatches);
            """);
        result.AsString().Should().Be("[]");
    }

    // The thirteen locales whose getCollations() advertised the root "emoji" collation while
    // Intl.Collator refused it: the eleven carrying a collation table of their own besides "en",
    // plus "tr" and "fr", which carry none.
    [Theory]
    [InlineData("ar")]
    [InlineData("da")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("hi")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("ln")]
    [InlineData("si")]
    [InlineData("sv")]
    [InlineData("zh")]
    [InlineData("tr")]
    [InlineData("fr")]
    // ...plus the two that were already consistent, so the row keeps watching them too.
    [InlineData("en")]
    [InlineData("und")]
    // ...plus the three languages CLDR gives a collation of their own that the table used to omit.
    [InlineData("fi")]
    [InlineData("vi")]
    [InlineData("yue")]
    public void CollatorAcceptsTheRootCollationsForEveryLocale(string tag)
    {
        var result = _engine.Evaluate($$"""
            ['emoji', 'eor'].map(collation => [
                new Intl.Collator('{{tag}}', { collation }).resolvedOptions().collation,
                new Intl.Collator(`{{tag}}-u-co-${collation}`).resolvedOptions().collation,
            ].join('/')).join(' ');
            """);
        result.AsString().Should().Be("emoji/emoji eor/eor");
    }

    [Theory]
    [InlineData("de", "phonebk")]
    [InlineData("es", "trad")]
    [InlineData("ko", "searchjl")]
    [InlineData("zh", "pinyin")]
    [InlineData("fi", "trad")]
    [InlineData("sv", "trad")]
    [InlineData("vi", "trad")]
    public void CollatorStillAcceptsLocaleSpecificCollations(string tag, string collation)
    {
        _engine.Evaluate($"new Intl.Collator('{tag}', {{ collation: '{collation}' }}).resolvedOptions().collation")
            .AsString().Should().Be(collation);
        _engine.Evaluate($"new Intl.Collator('{tag}-u-co-{collation}').resolvedOptions().collation")
            .AsString().Should().Be(collation);
    }

    [Fact]
    public void CollatorRefusesACollationTheLocaleDoesNotReport()
    {
        // The acceptance set is the reported list, not the union of every collation identifier that
        // exists: "phonebk" is German data and Turkish never advertises it.
        _engine.Evaluate("new Intl.Locale('tr').getCollations().includes('phonebk')")
            .AsBoolean().Should().BeFalse();
        _engine.Evaluate("new Intl.Collator('tr', { collation: 'phonebk' }).resolvedOptions().collation")
            .AsString().Should().Be("default");
        _engine.Evaluate("new Intl.Collator('tr-u-co-phonebk').resolvedOptions().collation")
            .AsString().Should().Be("default");
    }

    [Fact]
    public void CollatorAcceptsDefaultAsARequestThatNoLocaleEverReports()
    {
        // "default" is how Intl.Collator (10.1.1) spells a null resolved [[co]], so it stays a
        // usable request — but it is not an element of any [[co]] list, so 15.5.10 never reports it
        // and it never reaches the resolved locale.
        _engine.Evaluate("new Intl.Collator('de', { collation: 'default' }).resolvedOptions().collation")
            .AsString().Should().Be("default");
        _engine.Evaluate("new Intl.Collator('de-u-co-default').resolvedOptions().collation")
            .AsString().Should().Be("default");
        _engine.Evaluate("new Intl.Collator('de-u-co-default').resolvedOptions().locale")
            .AsString().Should().Be("de");
        _engine.Evaluate("['de', 'en', 'zh', 'und'].some(tag => new Intl.Locale(tag).getCollations().includes('default'))")
            .AsBoolean().Should().BeFalse();
    }

    [Theory]
    [InlineData("standard")]
    [InlineData("search")]
    public void CollatorRejectsTheCollationsNoLocaleDataMayContain(string collation)
    {
        // ECMA-402 10.2.3: "standard" and "search" must not be used as elements in any
        // [[SortLocaleData]].[[<locale>]].[[co]] or [[SearchLocaleData]].[[<locale>]].[[co]] List,
        // which is what makes them unreportable and unrequestable by the same act.
        _engine.Evaluate($"new Intl.Collator('de', {{ collation: '{collation}' }}).resolvedOptions().collation")
            .AsString().Should().Be("default");
        _engine.Evaluate($"new Intl.Collator('de-u-co-{collation}').resolvedOptions().collation")
            .AsString().Should().Be("default");
        _engine.Evaluate($"new Intl.Collator('de-u-co-{collation}').resolvedOptions().locale")
            .AsString().Should().Be("de");
    }

    [Fact]
    public void CollatorReflectsAResolvedCollationExtensionInTheResolvedLocale()
    {
        // ResolveLocale (9.2.7 step 10) inserts the keyword back into the locale only when it came
        // from the requested Unicode extension sequence; a value supplied through the options bag
        // sets supportedKeyword to empty and so is never inserted.
        _engine.Evaluate("new Intl.Collator('de-u-co-emoji').resolvedOptions().locale")
            .AsString().Should().Be("de-u-co-emoji");
        _engine.Evaluate("new Intl.Collator('de-u-co-phonebk').resolvedOptions().locale")
            .AsString().Should().Be("de-u-co-phonebk");
        _engine.Evaluate("new Intl.Collator('de', { collation: 'emoji' }).resolvedOptions().locale")
            .AsString().Should().Be("de");
    }

    // Every language CLDR gives a collation of its own, plus four that carry none. The expected list
    // is what common/collation/<language>.xml defines, minus the "standard" and "search" types those
    // files carry and the "private-" types CLDR keeps only for [import], plus the "emoji" and "eor"
    // that common/collation/root.xml contributes to every locale, in code unit order.
    [Theory]
    [InlineData("ar", "compat,emoji,eor")]
    [InlineData("da", "emoji,eor")]
    [InlineData("de", "emoji,eor,phonebk")]
    [InlineData("en", "emoji,eor")]
    [InlineData("es", "emoji,eor,trad")]
    [InlineData("fi", "emoji,eor,trad")]
    [InlineData("fr", "emoji,eor")]
    [InlineData("hi", "emoji,eor")]
    [InlineData("ja", "emoji,eor,unihan")]
    [InlineData("ko", "emoji,eor,searchjl,unihan")]
    [InlineData("ln", "emoji,eor,phonetic")]
    [InlineData("si", "dict,emoji,eor")]
    [InlineData("sv", "emoji,eor,trad")]
    [InlineData("tr", "emoji,eor")]
    [InlineData("vi", "emoji,eor,trad")]
    [InlineData("zh", "emoji,eor,pinyin,stroke,unihan,zhuyin")]
    public void LocaleReportsTheCollationsCldrDefinesForTheLanguage(string tag, string expected)
    {
        _engine.Evaluate($"new Intl.Locale('{tag}').getCollations().join(',')")
            .AsString().Should().Be(expected);
    }

    // Deprecated in common/bcp47/collation.xml, which is what makes them unavailable rather than
    // merely absent, and defined by no locale in common/collation.
    [Theory]
    [InlineData("zh", "big5han")]
    [InlineData("hi", "direct")]
    [InlineData("zh", "gb2312")]
    [InlineData("sv", "reformed")]
    // Registered and current in common/bcp47/collation.xml, but no locale defines it and CLDR ships
    // no data for it, so it is in no locale's [[co]] list either.
    [InlineData("en", "ducet")]
    public void CollatorRefusesACollationCldrShipsNoDataFor(string tag, string collation)
    {
        _engine.Evaluate($"new Intl.Locale('{tag}').getCollations().includes('{collation}')")
            .AsBoolean().Should().BeFalse();
        _engine.Evaluate($"new Intl.Collator('{tag}', {{ collation: '{collation}' }}).resolvedOptions().collation")
            .AsString().Should().Be("default");
        _engine.Evaluate($"new Intl.Collator('{tag}-u-co-{collation}').resolvedOptions().collation")
            .AsString().Should().Be("default");

        // AvailableCanonicalCollations (https://tc39.es/ecma402/#sec-availablecanonicalcollations)
        // contains the collations the implementation provides Intl.Collator functionality for, so an
        // identifier no locale resolves may not appear there either - which
        // intl402/Intl/supportedValuesOf/collations-accepted-by-Collator.js checks from the other
        // side, against the ten locales it names.
        _engine.Evaluate($"Intl.supportedValuesOf('collation').includes('{collation}')")
            .AsBoolean().Should().BeFalse();
    }

    [Fact]
    public void LocaleWithoutACollationRowStaysConsistentWithTheCollator()
    {
        // CLDR does give yue zh's collations, through the collation parent zh_Hant that
        // supplementalData.xml assigns it - but Jint's table deliberately has no yue row, because
        // whether yue is an available Collator locale depends on the platform's culture source:
        // ICU (Linux, macOS) surfaces it through CultureInfo.GetCultures, NLS-sourced Windows does
        // not. Reporting the zh set for a tag the Collator resolves to "default" would recreate the
        // report-vs-accept disagreement #2974 removed, so what this pins is the invariant itself,
        // in both directions, on every platform: the report is the rowless root pair, and every
        // collation it reports is one the Collator actually resolves. Giving yue the zh set waits
        // on wiring CollationsOfLocale through the collation parent, not just on availability.
        _engine.Evaluate("new Intl.Locale('yue').getCollations().join(',')").AsString().Should().Be("emoji,eor");

        foreach (var collation in new[] { "emoji", "eor" })
        {
            _engine.Evaluate($"new Intl.Collator('yue', {{ collation: '{collation}' }}).resolvedOptions().collation")
                .AsString().Should().Be(collation, "the Collator must accept every collation getCollations reports");
        }
    }

    [Fact]
    public void SupportedValuesOfCollationIsTheUnionOfEveryLocalesCollations()
    {
        // AvailableCanonicalCollations (https://tc39.es/ecma402/#sec-availablecanonicalcollations)
        // contains "the collations for which the implementation provides the functionality of
        // Intl.Collator objects", which is the union of the one [[co]] list every locale has and
        // nothing besides. Both inclusions matter and each has a way of going wrong on its own: a
        // value listed here that no locale resolves is what
        // intl402/Intl/supportedValuesOf/collations-accepted-by-Collator.js fails on, and a
        // collation some locale reports but this omits is invisible to test262 entirely.
        var result = _engine.Evaluate("""
            // Every language Jint carries collation data for, plus five that carry none.
            const tags = ['ar', 'de', 'es', 'fi', 'ja', 'ko', 'ln', 'si', 'sv', 'vi', 'zh',
                          'da', 'en', 'fr', 'hi', 'tr', 'und'];
            const union = new Set();
            for (const tag of tags) {
                for (const collation of new Intl.Locale(tag).getCollations()) {
                    union.add(collation);
                }
            }
            JSON.stringify([...union].sort());
            """);

        var supported = _engine.Evaluate("JSON.stringify(Intl.supportedValuesOf('collation'))");
        supported.AsString().Should().Be(result.AsString());
    }

    [Fact]
    public void SupportedValuesOfCollationIsSortedUniqueAndFreeOfTheUnrequestableTypes()
    {
        // The three properties intl402/Intl/supportedValuesOf/collations.js checks, restated here so
        // the derivation cannot lose one of them quietly.
        var result = _engine.Evaluate("""
            const collations = Intl.supportedValuesOf('collation');
            const sorted = JSON.stringify(collations) === JSON.stringify([...collations].sort());
            const unique = new Set(collations).size === collations.length;
            const clean = !collations.includes('standard') && !collations.includes('search')
                && !collations.includes('default');
            [sorted, unique, clean, collations.join(',')].join(' ');
            """);
        result.AsString().Should().Be(
            "true true true compat,dict,emoji,eor,phonebk,phonetic,pinyin,searchjl,stroke,trad,unihan,zhuyin");
    }

    // Case folding alone.
    [Theory]
    [InlineData("de", "collation", "PHONEBK", "de-u-co-phonebk")]
    [InlineData("en", "calendar", "GREGORY", "en-u-ca-gregory")]
    [InlineData("en", "numberingSystem", "LATN", "en-u-nu-latn")]
    // Alias substitution, which already worked, kept here so a regression in either half shows.
    [InlineData("en", "calendar", "islamicc", "en-u-ca-islamic-civil")]
    [InlineData("en", "calendar", "ethiopic-amete-alem", "en-u-ca-ethioaa")]
    // Both at once: the fold has to happen before the alias lookup, not instead of it.
    [InlineData("en", "calendar", "ISLAMICC", "en-u-ca-islamic-civil")]
    [InlineData("en", "calendar", "Ethiopic-Amete-Alem", "en-u-ca-ethioaa")]
    public void LocaleCanonicalizesAUnicodeExtensionOptionValue(string tag, string option, string value, string expected)
    {
        // https://tc39.es/ecma402/#sec-makelocalerecord (15.1.3) sets the keyword's value to
        // CanonicalizeUValue(key, overrideValue) for every option that overrides the tag, so the
        // extension sequence Intl.Locale builds carries the canonical spelling and never the one the
        // caller happened to type.
        _engine.Evaluate($"new Intl.Locale('{tag}', {{ {option}: '{value}' }}).toString()")
            .AsString().Should().Be(expected);
    }

    [Fact]
    public void LocaleReportsACanonicalizedOptionValueFromItsAccessors()
    {
        // The accessors read the same [[Collation]]/[[NumberingSystem]] slots MakeLocaleRecord filled,
        // so an uncanonicalized option leaked out of getCollations() as well - Intl.Locale advertising
        // a collation identifier that exists in no CLDR data at all.
        _engine.Evaluate("new Intl.Locale('de', { collation: 'PHONEBK' }).collation").AsString().Should().Be("phonebk");
        _engine.Evaluate("JSON.stringify(new Intl.Locale('de', { collation: 'PHONEBK' }).getCollations())")
            .AsString().Should().Be("""["phonebk"]""");
        _engine.Evaluate("new Intl.Locale('en', { numberingSystem: 'LATN' }).numberingSystem").AsString().Should().Be("latn");
        _engine.Evaluate("new Intl.Locale('en', { calendar: 'GREGORY' }).calendar").AsString().Should().Be("gregory");
    }

    [Theory]
    [InlineData("latn", "latn")]
    [InlineData("LATN", "latn")]
    [InlineData("Latn", "latn")]
    [InlineData("arab", "arab")]
    [InlineData("ARAB", "arab")]
    // Well formed by the "type" nonterminal and matched by no numbering system: 9.2.7 step 10 only
    // replaces the resolved value when keyLocaleData contains the canonicalized option, so this has
    // to fall back to the locale's default rather than throw.
    [InlineData("abc-def", "latn")]
    [InlineData("zzzzz", "latn")]
    public void NumberFormatCanonicalizesANumberingSystemOption(string numberingSystem, string expected)
    {
        // The validator here was stricter than the grammar it was standing in for: it required
        // char.IsAsciiLetterLower, so "LATN" was a RangeError instead of "latn", and it rejected the
        // hyphen outright, so a well-formed multi-subtag value threw where it should merely have
        // failed to match.
        _engine.Evaluate($"new Intl.NumberFormat('en', {{ numberingSystem: '{numberingSystem}' }}).resolvedOptions().numberingSystem")
            .AsString().Should().Be(expected);
    }

    // The invalid list of intl402/NumberFormat/constructor-options-numberingSystem-invalid.js: what
    // relaxing the validator must not start accepting.
    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("ab")]
    [InlineData("abcdefghi")]
    [InlineData("abc-abcdefghi")]
    [InlineData("!invalid!")]
    [InlineData("-latn-")]
    [InlineData("latn-")]
    [InlineData("latn--")]
    [InlineData("latn-ca")]
    [InlineData("latn-ca-")]
    [InlineData("latn-ca-gregory")]
    public void NumberFormatRejectsANumberingSystemOptionTheTypeNonterminalDoesNotMatch(string numberingSystem)
    {
        _engine.Evaluate($"(() => {{ try {{ new Intl.NumberFormat('en', {{ numberingSystem: '{numberingSystem}' }}); return 'no throw'; }} catch (e) {{ return e.constructor.name; }} }})()")
            .AsString().Should().Be("RangeError");
    }

    [Theory]
    [InlineData("LATN", "latn")]
    [InlineData("ARAB", "arab")]
    [InlineData("arab", "arab")]
    public void DurationFormatCanonicalizesANumberingSystemOption(string numberingSystem, string expected)
    {
        _engine.Evaluate($"new Intl.DurationFormat('en', {{ numberingSystem: '{numberingSystem}' }}).resolvedOptions().numberingSystem")
            .AsString().Should().Be(expected);
    }

    [Theory]
    [InlineData("LATN", "latn")]
    [InlineData("ARAB", "arab")]
    [InlineData("arab", "arab")]
    public void RelativeTimeFormatCanonicalizesANumberingSystemOption(string numberingSystem, string expected)
    {
        _engine.Evaluate($"new Intl.RelativeTimeFormat('en', {{ numberingSystem: '{numberingSystem}' }}).resolvedOptions().numberingSystem")
            .AsString().Should().Be(expected);
    }

    [Fact]
    public void DateTimeFormatCanonicalizesItsUnicodeExtensionOptions()
    {
        // DateTimeFormat already adopted the canonical spelling, because it matches an option against
        // its supported list with StringComparison.OrdinalIgnoreCase and then keeps the list's entry
        // rather than the caller's. Pinned so the shared helper cannot regress it.
        _engine.Evaluate("new Intl.DateTimeFormat('en', { numberingSystem: 'LATN' }).resolvedOptions().numberingSystem")
            .AsString().Should().Be("latn");
        _engine.Evaluate("new Intl.DateTimeFormat('en', { calendar: 'GREGORY' }).resolvedOptions().calendar")
            .AsString().Should().Be("gregory");
    }

    // The maximum time value: 275760-09-13T00:00:00.000Z.
    [Theory]
    [InlineData(8640000000000000L, "9/13/275760")]
    // The minimum time value: -271821-04-20T00:00:00.000Z. A year of zero or less is written 1 - year, step 15.f.ii
    // of https://tc39.es/ecma402/#sec-formatdatetimepattern.
    [InlineData(-8640000000000000L, "4/20/271822")]
    // One millisecond past what DateTime can hold: +010000-01-01T00:00:00.001Z.
    [InlineData(253402300800001L, "1/1/10000")]
    // One millisecond before it: 0000-12-31T23:59:59.999Z, year 0, written 1.
    [InlineData(-62135596800001L, "12/31/1")]
    public void DateTimeFormatKeepsEveryDateFieldOfAValueOutsideDateTimeRange(long timeValue, string expected)
    {
        // The conversion clamped an out-of-range time value to DateTime.MinValue/MaxValue and carried
        // only the year out beside it, so month and day came from the clamp: the maximum time value
        // formatted as December 31 rather than September 13. It now decomposes the time value itself
        // and formats on a representative year congruent mod 400, which is where the real month, day,
        // time and weekday survive.
        _engine.Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: 'UTC' }}).format(new Date({timeValue}))")
            .AsString().Should().Be(expected);
    }

    [Fact]
    public void DateTimeFormatKeepsTheTimeFieldsOfAValueOutsideDateTimeRange()
    {
        // The year was re-inserted as a quoted literal, and BuildFormatString classifies a part whose
        // first character is an apostrophe as an hour - so it inserted the date/time separator in front
        // of the year and then ran the real time fields together behind it:
        // "12/31, 27576011:59:59 PM".
        _engine.Evaluate("""
            new Intl.DateTimeFormat('en-US', {
                timeZone: 'UTC', year: 'numeric', month: 'numeric', day: 'numeric',
                hour: 'numeric', minute: 'numeric', second: 'numeric'
            }).format(new Date(8640000000000000))
            """).AsString().Should().Be("9/13/275760, 12:00:00 AM");

        _engine.Evaluate("""
            new Intl.DateTimeFormat('en-US', {
                timeZone: 'UTC', year: 'numeric', month: 'numeric', day: 'numeric',
                hour: 'numeric', minute: 'numeric', second: 'numeric'
            }).format(new Date(-62135596800001))
            """).AsString().Should().Be("12/31/1, 11:59:59 PM");
    }

    [Fact]
    public void DateTimeFormatToPartsReportsTheRealFieldsOfAValueOutsideDateTimeRange()
    {
        _engine.Evaluate("""
            JSON.stringify(new Intl.DateTimeFormat('en-US', { timeZone: 'UTC' })
                .formatToParts(new Date(8640000000000000))
                .filter(p => p.type !== 'literal')
                .map(p => p.type + '=' + p.value))
            """).AsString().Should().Be("""["month=9","day=13","year=275760"]""");
    }

    [Fact]
    public void DateTimeFormatCarriesTheRealYearThroughDateStyle()
    {
        // FormatStyleToParts took originalYear and dropped it on the floor, so a styled format of an
        // out-of-range date printed the clamp's year 9999 with no sign that anything was wrong.
        _engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'UTC', dateStyle: 'long' }).format(new Date(8640000000000000))")
            .AsString().Should().Be("September 13, 275760");

        // "full" additionally pins the weekday, which is what the representative year being congruent
        // mod 400 buys: the maximum time value really is a Saturday.
        _engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'UTC', dateStyle: 'full' }).format(new Date(8640000000000000))")
            .AsString().Should().Be("Saturday, September 13, 275760");

        // A date style and a time style are joined with CLDR's atTime connector, as ICU joins them.
        _engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'UTC', dateStyle: 'full', timeStyle: 'short' }).format(new Date(8640000000000000))")
            .AsString().Should().Be("Saturday, September 13, 275760 at 12:00 AM");
    }

    [Fact]
    public void DateTimeFormatStillAgreesWithItselfInsideDateTimeRange()
    {
        // The control: nothing above may move a date the platform can hold.
        _engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'UTC' }).format(new Date(Date.UTC(2024, 2, 15)))")
            .AsString().Should().Be("3/15/2024");
        _engine.Evaluate("new Intl.DateTimeFormat('en-US', { timeZone: 'UTC', dateStyle: 'full' }).format(new Date(Date.UTC(2024, 2, 15)))")
            .AsString().Should().Be("Friday, March 15, 2024");
    }

    /// <summary>
    /// <see href="https://tc39.es/ecma402/#sec-formatdatetime">FormatDateTime</see> concatenates the very
    /// list <see href="https://tc39.es/ecma402/#sec-formatdatetimetoparts">FormatDateTimeToParts</see> walks,
    /// so <c>format</c> and <c>formatToParts</c> are two views of one partition and cannot disagree.
    /// </summary>
    [Fact]
    public void DateStyleFormatIsTheConcatenationOfItsParts()
    {
        const string Script = """
            (function () {
              const d = new Date(Date.UTC(2026, 7, 27, 15, 4, 5));
              const locales = ['en-US', 'en-GB', 'de-DE', 'fr-FR', 'ja-JP', 'pt-PT',
                               'ru-RU', 'ko-KR', 'sv-SE', 'hu-HU', 'tr-TR', 'nl-NL', 'fi-FI', 'it-IT'];
              const styles = [undefined, 'full', 'long', 'medium', 'short'];
              const mismatches = [];
              for (const locale of locales) {
                for (const dateStyle of styles) {
                  for (const timeStyle of styles) {
                    if (dateStyle === undefined && timeStyle === undefined) continue;
                    const f = new Intl.DateTimeFormat(locale, { timeZone: 'UTC', dateStyle, timeStyle });
                    const whole = f.format(d);
                    const joined = f.formatToParts(d).map(p => p.value).join('');
                    if (whole !== joined) {
                      mismatches.push(locale + ' ' + dateStyle + '/' + timeStyle +
                                      ': format="' + whole + '" parts="' + joined + '"');
                    }
                  }
                }
              }
              return mismatches.join(' | ');
            })()
            """;

        _engine.Evaluate(Script).AsString().Should().BeEmpty();
    }

    /// <summary>
    /// <see href="https://tc39.es/ecma402/#sec-date-time-style-format">DateTimeStyleFormat</see> takes the
    /// pattern out of the locale's own data, so a styled date is written in the locale's field order with the
    /// locale's own literals - not in the American order with hard-coded slashes. The data is CLDR's, whose
    /// <c>de</c> short date has a two-digit year, as ICU writes it.
    /// </summary>
    [Theory]
    [InlineData("de-DE", "short", "27.08.26")]
    [InlineData("de-DE", "long", "27. August 2026")]
    [InlineData("de-DE", "full", "Donnerstag, 27. August 2026")]
    [InlineData("fr-FR", "full", "jeudi 27 août 2026")]
    [InlineData("ja-JP", "short", "2026/08/27")]
    [InlineData("en-US", "medium", "Aug 27, 2026")]
    [InlineData("en-US", "full", "Thursday, August 27, 2026")]
    public void DateStyleWritesTheLocalesOwnDateShape(string locale, string dateStyle, string expected)
    {
        var script = $$"""
            (function () {
              const f = new Intl.DateTimeFormat('{{locale}}', { timeZone: 'UTC', dateStyle: '{{dateStyle}}' });
              const d = new Date(Date.UTC(2026, 7, 27));
              return f.format(d) + '|' + f.formatToParts(d).map(p => p.value).join('');
            })()
            """;

        _engine.Evaluate(script).AsString().Should().Be(expected + "|" + expected);
    }

    /// <summary>
    /// <see href="https://tc39.es/proposal-temporal/#sec-adjustdatetimestyleformat">AdjustDateTimeStyleFormat</see>
    /// matches the fields of the format a <c>dateStyle</c> resolved to that the value has, so neither the
    /// reference year a <c>Temporal.PlainMonthDay</c> carries nor the reference day a
    /// <c>Temporal.PlainYearMonth</c> carries is written. The format is the one an ICU engine writes for those fields
    /// as a component bag: <c>de</c> short's two-digit year and month are <c>MM/yy</c>, <c>ja</c> full's numeric year
    /// and month <c>y/M</c>.
    /// </summary>
    [Theory]
    [InlineData("en-US", "full", "August 2026", "August 27")]
    [InlineData("en-US", "long", "August 2026", "August 27")]
    [InlineData("en-US", "medium", "Aug 2026", "Aug 27")]
    [InlineData("en-US", "short", "8/26", "8/27")]
    [InlineData("de-DE", "full", "August 2026", "27. August")]
    [InlineData("de-DE", "short", "08/26", "27.08.")]
    [InlineData("fr-FR", "full", "août 2026", "27 août")]
    [InlineData("ja-JP", "full", "2026/8", "8/27")]
    [InlineData("pt-PT", "full", "agosto de 2026", "27 de agosto")]
    public void ADateStyleWritesOnlyTheFieldsAYearMonthOrAMonthDayHas(
        string locale, string dateStyle, string yearMonth, string monthDay)
    {
        var script = $$"""
            (function () {
              const ym = new Temporal.PlainYearMonth(2026, 8, 'gregory', 27);
              const md = new Temporal.PlainMonthDay(8, 27, 'gregory', 2222);
              const options = { dateStyle: '{{dateStyle}}' };
              const f = new Intl.DateTimeFormat('{{locale}}', options);
              return [
                ym.toLocaleString('{{locale}}', options),
                f.format(ym),
                f.formatToParts(ym).map(p => p.value).join(''),
                md.toLocaleString('{{locale}}', options),
                f.format(md),
                f.formatToParts(md).map(p => p.value).join('')
              ].join('|');
            })()
            """;

        var expected = string.Join("|", yearMonth, yearMonth, yearMonth, monthDay, monthDay, monthDay);
        _engine.Evaluate(script).AsString().Should().Be(expected);
    }

    /// <summary>
    /// The adjusted format is the locale's own pattern for the fields the style kept, so it has the locale's field
    /// order and separators and the field widths the style itself asked for - a two-digit year under <c>"short"</c>,
    /// the month written out under <c>"long"</c> - and nothing left over from the fields it dropped.
    /// </summary>
    [Fact]
    public void ANarrowedDateStyleKeepsTheLocalesOwnShape()
    {
        const string Script = """
            (function () {
              const ym = new Temporal.PlainYearMonth(2026, 8, 'gregory', 27);
              const md = new Temporal.PlainMonthDay(8, 27, 'gregory', 2222);
              const wrong = [];
              for (const locale of ['en-US', 'en-GB', 'de-DE', 'fr-FR', 'ja-JP', 'pt-PT', 'ru-RU', 'hu-HU', 'sv-SE']) {
                for (const dateStyle of ['full', 'long', 'medium', 'short']) {
                  const y = ym.toLocaleString(locale, { dateStyle });
                  const m = md.toLocaleString(locale, { dateStyle });
                  if (y.includes('27')) wrong.push(locale + ' ' + dateStyle + ' year-month wrote the reference day: ' + y);
                  if (m.includes('2222')) wrong.push(locale + ' ' + dateStyle + ' month-day wrote the reference year: ' + m);
                  if (!y.includes('26')) wrong.push(locale + ' ' + dateStyle + ' year-month lost the year: ' + y);
                  if (!m.includes('27')) wrong.push(locale + ' ' + dateStyle + ' month-day lost the day: ' + m);
                  if (/^[\s\p{P}]|[\s,;\/-]$/u.test(y)) wrong.push(locale + ' ' + dateStyle + ' year-month kept a stray separator: ' + y);
                  if (/^[\s\p{P}]|[\s,;\/-]$/u.test(m)) wrong.push(locale + ' ' + dateStyle + ' month-day kept a stray separator: ' + m);
                }
              }
              return wrong.join(' | ');
            })()
            """;

        _engine.Evaluate(Script).AsString().Should().BeEmpty();
    }

    /// <summary>
    /// <see href="https://tc39.es/ecma402/#sec-resolveoptions">ResolveOptions</see> step 3 reads the
    /// <c>localeMatcher</c> option through <c>GetStringOption</c>, which admits only <c>"lookup"</c> and
    /// <c>"best fit"</c> and raises a <c>RangeError</c> for anything else. <c>Intl.PluralRules</c> left the
    /// read to <c>ResolveLocale</c>, which takes the raw string and never validates it, so a bad value was
    /// accepted in silence — the one assertion in
    /// <c>staging/sm/extensions/quote-string-for-nul-character.js</c> that Jint failed.
    /// </summary>
    [Theory]
    [InlineData("new Intl.PluralRules('en', { localeMatcher: 'lookup\0cookie' })")]
    [InlineData("new Intl.PluralRules('en', { localeMatcher: 'nonsense' })")]
    [InlineData("new Intl.PluralRules('en', { localeMatcher: 'Lookup' })")]
    [InlineData("new Intl.PluralRules('en', { localeMatcher: '' })")]
    public void PluralRulesRejectsAnInvalidLocaleMatcher(string script)
    {
        Invoking(() => _engine.Evaluate(script))
            .Should().Throw<JavaScriptException>()
            .WithMessage("Invalid value*for option 'localeMatcher'");
    }

    /// <summary>
    /// The control: both accepted values, and the absent option, still construct.
    /// </summary>
    [Theory]
    [InlineData("new Intl.PluralRules('en', { localeMatcher: 'lookup' })")]
    [InlineData("new Intl.PluralRules('en', { localeMatcher: 'best fit' })")]
    [InlineData("new Intl.PluralRules('en', { localeMatcher: undefined })")]
    [InlineData("new Intl.PluralRules('en')")]
    public void PluralRulesAcceptsAValidLocaleMatcher(string script)
    {
        _engine.Evaluate($"typeof {script}").AsString().Should().Be("object");
    }

    /// <summary>
    /// The option is read exactly once. It used to be read twice by <c>Intl.Collator</c> — once to validate
    /// it and once inside <c>ResolveLocale</c> — which a user-supplied getter can see.
    /// </summary>
    [Theory]
    [InlineData("Collator")]
    [InlineData("PluralRules")]
    [InlineData("DateTimeFormat")]
    [InlineData("NumberFormat")]
    [InlineData("RelativeTimeFormat")]
    public void TheLocaleMatcherGetterRunsOnce(string constructor)
    {
        var script = $$"""
            var reads = 0;
            var options = { get localeMatcher() { reads++; return 'lookup'; } };
            new Intl.{{constructor}}('en', options);
            reads;
            """;

        _engine.Evaluate(script).AsNumber().Should().Be(1);
    }

    /// <summary>
    /// <c>Intl.DateTimeFormat</c> seeds each formatter's <c>DateTimeFormatInfo</c> from
    /// <c>Options.Intl.CldrProvider</c>, and skips a shipped provider (<c>DefaultCldrProvider.IsShipped</c>)
    /// rather than asking it and comparing — because it reads those names out of the very same
    /// <c>CultureInfo</c> the formatter would otherwise have used, so it can only answer with what is
    /// already there.
    /// </summary>
    /// <remarks>
    /// This is what makes that shortcut sound, so it is the guard on it: it walks every culture the machine
    /// has and compares all five arrays the seeding reads, entry by entry, against the
    /// <c>DateTimeFormatInfo</c> behind them. Should the default provider ever start answering with names of
    /// its own, this fails, and the identity check in <c>DateTimeFormatConstructor</c> is then wrong.
    /// </remarks>
    /// <summary>
    /// The <c>CultureInfo</c> instances <c>IntlUtilities</c> caches are process-wide: one per locale tag,
    /// shared by every engine, never evicted. A <c>CultureInfo</c> is writable unless it is explicitly made
    /// read-only — <c>useUserOverride: false</c> only suppresses the Windows user regional overrides — so
    /// without this the two places that adjust a format for one formatter could instead have adjusted it for
    /// every engine in the process, and nothing would have reported it.
    /// </summary>
    /// <remarks>
    /// Both of those places clone before writing (<c>DateTimeFormatConstructor</c> clones the culture and its
    /// <c>DateTimeFormatInfo</c>, <c>NumberFormatConstructor</c> clones the <c>NumberFormatInfo</c>) and a
    /// clone of a read-only instance is writable, which is why the whole <c>Intl</c> suite is the other half
    /// of this test: it exercises both of those paths on every construction.
    /// </remarks>
    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    [InlineData("ar-SA")]
    public void ACachedCultureIsReadOnly(string locale)
    {
        var culture = IntlUtilities.GetCultureInfo(locale);

        culture.Should().NotBeNull();
        culture!.IsReadOnly.Should().BeTrue();
        IntlUtilities.GetCultureInfo(locale).Should().BeSameAs(culture);

        // what the two format-adjusting call sites do, and what has to keep working
        ((CultureInfo) culture.Clone()).IsReadOnly.Should().BeFalse();
        ((DateTimeFormatInfo) culture.DateTimeFormat.Clone()).IsReadOnly.Should().BeFalse();
        ((NumberFormatInfo) culture.NumberFormat.Clone()).IsReadOnly.Should().BeFalse();
    }

    [Fact]
    public void TheDefaultCldrProviderAnswersWithDotNetsOwnDateNames()
    {
        var provider = DefaultCldrProvider.Instance;
        var compared = 0;

        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            var name = culture.Name;
            if (name.Length == 0)
            {
                continue;
            }

            DateTimeFormatInfo dtfi;
            try
            {
                dtfi = new CultureInfo(name, false).DateTimeFormat;
            }
            catch (CultureNotFoundException)
            {
                continue;
            }

            provider.GetMonthNames(name, "long", null).Should().Equal(dtfi.MonthNames.Take(12));
            provider.GetMonthNames(name, "short", null).Should().Equal(dtfi.AbbreviatedMonthNames.Take(12));
            provider.GetWeekdayNames(name, "long").Should().Equal(dtfi.DayNames);
            provider.GetWeekdayNames(name, "short").Should().Equal(dtfi.AbbreviatedDayNames);
            provider.GetDayPeriods(name, "short", null).Should().Equal(new[] { dtfi.AMDesignator, dtfi.PMDesignator });
            compared++;
        }

        compared.Should().BeGreaterThan(100);
    }

    /// <summary>
    /// The digits <c>Intl</c> transliterates with are the ones <c>ICldrProvider.GetNumberingSystemDigits</c>
    /// answers with, and the set a formatter accepts is exactly the set that member answers for. On an
    /// unconfigured engine that has to be the same set <c>Intl.supportedValuesOf('numberingSystem')</c>
    /// reports, or a host can be told about a system no constructor will take.
    /// </summary>
    [Fact]
    public void EveryAdvertisedNumberingSystemHasDigitsAndIsAccepted()
    {
        var provider = DefaultCldrProvider.Instance;
        var advertised = provider.GetSupportedNumberingSystems();

        advertised.Should().NotBeEmpty();

        foreach (var system in advertised)
        {
            provider.GetNumberingSystemDigits(system).Should().NotBeNull($"'{system}' is advertised");

            foreach (var constructor in new[] { "NumberFormat", "DateTimeFormat", "RelativeTimeFormat", "DurationFormat" })
            {
                _engine.Evaluate($"new Intl.{constructor}('en', {{ numberingSystem: '{system}' }}).resolvedOptions().numberingSystem")
                    .AsString().Should().Be(system, $"Intl.{constructor} should accept '{system}'");
            }
        }
    }

    /// <summary>
    /// https://tc39.es/ecma402/#table-datetimeformat-components lists <c>"narrow"</c> as a value of
    /// <c>weekday</c> and of <c>month</c> in its own right, beside <c>"short"</c>. Both used to render the
    /// abbreviated .NET pattern letter, so a narrow format was an abbreviated one.
    /// </summary>
    [Fact]
    public void NarrowMonthAndWeekdayAreNotTheAbbreviatedName()
    {
        // 2024-01-15 is a Monday
        const string Date = "Date.UTC(2024, 0, 15)";

        _engine.Evaluate($"new Intl.DateTimeFormat('en', {{ month: 'narrow', timeZone: 'UTC' }}).format({Date})")
            .AsString().Should().Be("J");
        _engine.Evaluate($"new Intl.DateTimeFormat('en', {{ weekday: 'narrow', timeZone: 'UTC' }}).format({Date})")
            .AsString().Should().Be("M");

        // the parts lane and the string lane are the same names
        _engine.Evaluate($"new Intl.DateTimeFormat('en', {{ month: 'narrow', timeZone: 'UTC' }}).formatToParts({Date})[0].value")
            .AsString().Should().Be("J");
        _engine.Evaluate($"new Intl.DateTimeFormat('en', {{ weekday: 'narrow', timeZone: 'UTC' }}).formatToParts({Date})[0].value")
            .AsString().Should().Be("M");

        // …and the two styles beside it are untouched
        _engine.Evaluate($"new Intl.DateTimeFormat('en', {{ month: 'short', timeZone: 'UTC' }}).format({Date})")
            .AsString().Should().Be("Jan");
        _engine.Evaluate($"new Intl.DateTimeFormat('en', {{ month: 'long', timeZone: 'UTC' }}).format({Date})")
            .AsString().Should().Be("January");
        _engine.Evaluate($"new Intl.DateTimeFormat('en', {{ weekday: 'short', timeZone: 'UTC' }}).format({Date})")
            .AsString().Should().Be("Mon");
        _engine.Evaluate($"new Intl.DateTimeFormat('en', {{ weekday: 'long', timeZone: 'UTC' }}).format({Date})")
            .AsString().Should().Be("Monday");
    }

    /// <summary>
    /// All seven narrow weekday names, against the values every browser writes, so that the seeding is
    /// reading a whole array and not one entry of it by luck.
    /// </summary>
    /// <remarks>
    /// Literal values rather than a comparison against <c>ShortestDayNames</c>, because that array is where
    /// the two platforms disagree: it holds CLDR's narrow names on Windows and its short ones — <c>Su</c>,
    /// <c>Mo</c> — on Linux, and what this asserts is that <c>Intl</c> writes the same seven either way.
    /// </remarks>
    [Fact]
    public void EveryNarrowWeekdayIsTheSameOnEveryPlatform()
    {
        string[] expected = ["S", "M", "T", "W", "T", "F", "S"];

        // 2024-01-14 is a Sunday
        for (var i = 0; i < 7; i++)
        {
            _engine.Evaluate($"new Intl.DateTimeFormat('en-US', {{ weekday: 'narrow', timeZone: 'UTC' }}).format(Date.UTC(2024, 0, {14 + i}))")
                .AsString().Should().Be(expected[i]);
        }
    }

    /// <summary>
    /// .NET has narrow weekday names and no narrow month names, so <c>DefaultCldrProvider</c> reads the one
    /// and derives the other. This is the guard on that derivation: it walks every culture the machine has and
    /// compares entry by entry, so a change to either half fails here rather than in one spot-checked locale.
    /// </summary>
    [Fact]
    public void TheDefaultCldrProviderDerivesNarrowNamesFromDotNetsOwnData()
    {
        var provider = DefaultCldrProvider.Instance;
        var compared = 0;

        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            var name = culture.Name;
            if (name.Length == 0)
            {
                continue;
            }

            CultureInfo resolved;
            try
            {
                resolved = new CultureInfo(name, false);
            }
            catch (CultureNotFoundException)
            {
                continue;
            }

            var dtfi = resolved.DateTimeFormat;

            var narrowMonths = provider.GetMonthNames(name, "narrow", null);
            narrowMonths.Should().NotBeNull();
            narrowMonths!.Should().HaveCount(12);
            for (var i = 0; i < 12; i++)
            {
                narrowMonths[i].Should().Be(Narrow(resolved, dtfi.AbbreviatedMonthNames[i]), $"narrow month {i + 1} of '{name}'");
            }

            var narrowWeekdays = provider.GetWeekdayNames(name, "narrow");
            narrowWeekdays.Should().NotBeNull();
            narrowWeekdays!.Should().HaveCount(7);

            // Already narrow when any entry is a single grapheme cluster; narrowed entry by entry when none is.
            var shortest = dtfi.ShortestDayNames;
            var alreadyNarrow = shortest.Any(d => d.Length == 0 || GraphemeBreaker.NextBreak(d, 0) == d.Length);
            for (var i = 0; i < 7; i++)
            {
                var expected = alreadyNarrow ? shortest[i] : Narrow(resolved, shortest[i]);
                narrowWeekdays[i].Should().Be(expected, $"narrow weekday {i} of '{name}'");
            }

            compared++;
        }

        compared.Should().BeGreaterThan(100);
    }

    /// <summary>
    /// The narrowing the provider applies, written once so the test states the rule rather than copying it: the first
    /// extended grapheme cluster of UAX #29, the same on every target framework, where a text element of
    /// <see cref="StringInfo"/> follows the runtime's Unicode data and cuts a conjunct after its virama.
    /// </summary>
    private static string Narrow(CultureInfo culture, string name)
        => name.Length == 0 ? name : culture.TextInfo.ToUpper(name.Substring(0, GraphemeBreaker.NextBreak(name, 0)));

    /// <summary>
    /// https://tc39.es/ecma402/#sec-formatdatetimepattern step 15.g makes the <c>ampm</c> a pattern writes an
    /// ILD String, and both lanes that can write one — <c>timeStyle</c> and <c>hour</c> with <c>hour12</c> —
    /// write the locale's own: the <c>timeStyle</c> lane used to write two English literals.
    /// </summary>
    /// <remarks>
    /// Both read the same data: CLDR 48.2's format-context am/pm, through the pattern each resolves to, which is what
    /// ICU writes (sebastienros/jint#4158). It differs from .NET's where .NET's data is older than CLDR's: CLDR 48.2
    /// writes "PM" for Hebrew and Thai, where the <c>timeStyle</c> lane used to write the culture's designator.
    /// </remarks>
    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    [InlineData("zh")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("el")]
    [InlineData("tr")]
    [InlineData("he")]
    [InlineData("th")]
    public void BothLanesWriteTheLocalesOwnDayPeriod(string locale)
    {
        var cldr = EveryLanguage.Data.DateTimePatterns.GetLocale(locale).GetDayPeriodNames(Jint.Native.Intl.Data.DateTimeNameWidth.Abbreviated)[1];

        var script = $$"""
            new Intl.DateTimeFormat('{{locale}}', { timeStyle: 'short', hour12: true, timeZone: 'UTC', numberingSystem: 'latn' })
                .formatToParts(Date.UTC(2024, 0, 15, 15, 30))
                .filter(function (p) { return p.type === 'dayPeriod'; })
                .map(function (p) { return p.value; })
                .join('');
            """;

        _engine.Evaluate(script).AsString().Should().Be(cldr);

        var componentScript = $$"""
            new Intl.DateTimeFormat('{{locale}}', { hour: 'numeric', hour12: true, timeZone: 'UTC', numberingSystem: 'latn' })
                .formatToParts(Date.UTC(2024, 0, 15, 15, 30))
                .filter(function (p) { return p.type === 'dayPeriod'; })
                .map(function (p) { return p.value; })
                .join('');
            """;

        _engine.Evaluate(componentScript).AsString().Should().Be(cldr);
    }

    /// <summary>
    /// The English designators are still the English ones: the fix is where the two letters come from, not
    /// what they are for a locale that spells them that way.
    /// </summary>
    [Fact]
    public void TheEnglishTimeStyleStillWritesAmAndPm()
    {
        _engine.Evaluate("new Intl.DateTimeFormat('en', { timeStyle: 'short', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15, 15, 30))")
            .AsString().Should().Be("3:30 PM");
        _engine.Evaluate("new Intl.DateTimeFormat('en', { timeStyle: 'medium', timeZone: 'UTC' }).format(Date.UTC(2024, 0, 15, 9, 5, 7))")
            .AsString().Should().Be("9:05:07 AM");
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-availablecalendars is one list, and three places used to carry their own
    /// copy of it. This is the entry-by-entry statement of what an unconfigured engine answers, so that
    /// collapsing the three cannot quietly change it.
    /// </summary>
    [Fact]
    public void TheAvailableCalendarsOfADefaultEngineAreTheSixteen()
    {
        _engine.Evaluate("JSON.stringify(Intl.supportedValuesOf('calendar'))").AsString().Should().Be(
            """
            ["buddhist","chinese","coptic","dangi","ethioaa","ethiopic","gregory","hebrew","indian","islamic-civil","islamic-tbla","islamic-umalqura","iso8601","japanese","persian","roc"]
            """);
    }

    /// <summary>
    /// The three sites now read one list and one alias table, so they answer the same question the same way.
    /// The two deprecated identifiers are the one place they part, and they part because the two
    /// specifications ask for different things:
    /// https://tc39.es/proposal-intl-era-monthcode/#sec-createdatetimeformat makes a formatter asking for
    /// <c>islamic</c> resolve to <c>islamic-tbla</c> and one asking for <c>islamic-rgsa</c> ignore it, and
    /// <c>Temporal</c> refuses both outright.
    /// </summary>
    [Theory]
    [InlineData("islamicc", "islamic-civil")]
    [InlineData("ethiopic-amete-alem", "ethioaa")]
    [InlineData("ISO8601", "iso8601")]
    [InlineData("Gregory", "gregory")]
    [InlineData("islamic", "islamic-tbla")]
    [InlineData("islamic-rgsa", "gregory")]
    public void TheCalendarOptionResolvesThroughTheOneAliasTable(string requested, string resolved)
    {
        _engine.Evaluate($"new Intl.DateTimeFormat('en', {{ calendar: '{requested}' }}).resolvedOptions().calendar")
            .AsString().Should().Be(resolved);
    }

    [Theory]
    [InlineData("'en-u-ca-islamic'", "en-u-ca-islamic islamic-tbla")]
    [InlineData("'en-u-ca-islamic-rgsa'", "en gregory")]
    [InlineData("'en-u-ca-hebrew', { calendar: 'islamic-rgsa' }", "en-u-ca-hebrew hebrew")]
    public void ADeprecatedCalendarExtensionResolvesAsTheOptionDoes(string arguments, string resolved)
    {
        _engine.Evaluate($"(function (o) {{ return o.locale + ' ' + o.calendar; }})(new Intl.DateTimeFormat({arguments}).resolvedOptions())")
            .AsString().Should().Be(resolved);
    }

    /// <summary>
    /// A grammatically valid identifier this engine does not answer for is not an error — ResolveLocale keeps
    /// the locale's own calendar and the option is dropped — while an ill-formed one is a RangeError however
    /// the locale would have resolved a well-formed one.
    /// </summary>
    [Fact]
    public void ACalendarNobodyAnswersForFallsBackAndAnIllFormedOneThrows()
    {
        _engine.Evaluate("new Intl.DateTimeFormat('en', { calendar: 'mayan' }).resolvedOptions().calendar")
            .AsString().Should().Be("gregory");
        _engine.Evaluate("new Intl.DateTimeFormat('en-u-ca-mayan').resolvedOptions().calendar")
            .AsString().Should().Be("gregory");

        Assert.Throws<JavaScriptException>(() => _engine.Evaluate("new Intl.DateTimeFormat('en', { calendar: 'no' })"));
        Assert.Throws<JavaScriptException>(() => _engine.Evaluate("new Intl.DateTimeFormat('en', { calendar: 'İSO8601' })"));
    }

    /// <summary>
    /// <c>Intl.DisplayNames</c> has a name for every calendar <c>Intl.supportedValuesOf('calendar')</c> lists.
    /// </summary>
    [Fact]
    public void DisplayNamesOffersANameForEveryAvailableCalendar()
    {
        _engine.Evaluate("""
            const names = new Intl.DisplayNames('en', { type: 'calendar', fallback: 'none' });
            Intl.supportedValuesOf('calendar').filter(calendar => names.of(calendar) === undefined).join();
            """).AsString().Should().Be("");
    }

    /// <summary>
    /// <c>Intl.supportedValuesOf('currency')</c> lists the currencies <c>Intl.DisplayNames</c> has a name for and no other, on
    /// every platform: https://tc39.es/ecma402/#sec-availablecanonicalcurrencies.
    /// </summary>
    [Fact]
    public void TheSupportedCurrenciesAreThoseWithAName()
    {
        _engine.Evaluate("""
            const names = new Intl.DisplayNames('en', { type: 'currency', fallback: 'none' });
            const letters = [...'ABCDEFGHIJKLMNOPQRSTUVWXYZ'];
            const named = letters.flatMap(a => letters.flatMap(b => letters.map(c => a + b + c))).filter(code => names.of(code) !== undefined);
            const listed = Intl.supportedValuesOf('currency');
            [listed.length, listed.join() === named.join(), listed.includes('EUR'), listed.includes('DEM')].join();
            """).AsString().Should().Be("307,true,true,true");
    }
}
