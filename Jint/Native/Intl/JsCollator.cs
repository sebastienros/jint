using System.Globalization;
using System.Text;
using Jint.Native.Object;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#collator-objects
/// Represents an Intl.Collator instance with locale-aware string comparison.
/// </summary>
internal sealed class JsCollator : ObjectInstance
{
    /// <summary>
    /// The function the <c>compare</c> getter answers ([[BoundCompare]]); created on the first read and the same object on every later one.
    /// </summary>
    internal Jint.Runtime.Interop.ClrFunction? BoundCompare;

    /// <summary>Whether <see cref="CaseFirst"/> asks for another order of case than <see cref="CompareInfo"/> has.</summary>
    private readonly bool _reordersCase;

    internal JsCollator(
        Engine engine,
        ObjectInstance prototype,
        string locale,
        string usage,
        string sensitivity,
        bool ignorePunctuation,
        string collation,
        bool numeric,
        string caseFirst,
        bool reordersCase,
        CompareInfo compareInfo,
        CompareOptions compareOptions) : base(engine)
    {
        _prototype = prototype;
        Locale = locale;
        Usage = usage;
        Sensitivity = sensitivity;
        IgnorePunctuation = ignorePunctuation;
        Collation = collation;
        Numeric = numeric;
        CaseFirst = caseFirst;
        _reordersCase = reordersCase;
        CompareInfo = compareInfo;
        CompareOptions = compareOptions;
    }

    /// <summary>
    /// The locale used for collation.
    /// </summary>
    internal string Locale { get; }

    /// <summary>
    /// "sort" or "search" - the intended usage.
    /// </summary>
    internal string Usage { get; }

    /// <summary>
    /// "base", "accent", "case", or "variant" - the sensitivity level.
    /// </summary>
    internal string Sensitivity { get; }

    /// <summary>
    /// Whether punctuation should be ignored.
    /// </summary>
    internal bool IgnorePunctuation { get; }

    /// <summary>
    /// The collation type (e.g., "default", "phonebook").
    /// </summary>
    internal string Collation { get; }

    /// <summary>
    /// Whether numeric sorting is enabled.
    /// </summary>
    internal bool Numeric { get; }

    /// <summary>
    /// "upper", "lower", or "false" - case ordering.
    /// </summary>
    internal string CaseFirst { get; }

    /// <summary>
    /// The .NET CompareInfo for string comparison.
    /// </summary>
    internal CompareInfo CompareInfo { get; }

    /// <summary>
    /// The .NET CompareOptions derived from collator settings.
    /// </summary>
    internal CompareOptions CompareOptions { get; }

    /// <summary>
    /// Compares two strings according to the collator's locale and options.
    /// </summary>
    internal int Compare(string x, string y)
    {
        // Normalize strings to NFC form so that canonically equivalent strings compare as equal
        // For example: "ö" (U+00F6) should equal "o\u0308" (o + combining umlaut). Through the code-point
        // normalization String.prototype.normalize uses, as a JavaScript string may hold a lone surrogate,
        // which string.Normalize refuses with an ArgumentException that escaped the engine.
        x = Jint.Native.String.StringPrototype.NormalizeCodePoints(x, System.Text.NormalizationForm.FormC);
        y = Jint.Native.String.StringPrototype.NormalizeCodePoints(y, System.Text.NormalizationForm.FormC);

        if (Numeric)
        {
            x = WriteNumbersInSortableForm(x);
            y = WriteNumbersInSortableForm(y);
        }

        var result = CompareInfo.Compare(x, y, CompareOptions);

        if (result != 0 && _reordersCase && CompareInfo.Compare(x, y, CompareOptions | CompareOptions.IgnoreCase) == 0)
        {
            var caseOrder = CompareCase(x, y);
            if (caseOrder != 0)
            {
                result = string.Equals(CaseFirst, "upper", System.StringComparison.Ordinal) ? -caseOrder : caseOrder;
            }
        }

        // Some locales (like Thai) inherently ignore punctuation/symbols in comparison.
        // If ignorePunctuation is false and the result is 0 but strings differ, check if the
        // difference is only in punctuation/symbols (by removing them and comparing).
        if (result == 0 && !IgnorePunctuation && !string.Equals(x, y, System.StringComparison.Ordinal))
        {
            // Strip all punctuation/symbols and see if what remains is equal
            var xStripped = StripPunctuation(x);
            var yStripped = StripPunctuation(y);
            if (string.Equals(xStripped, yStripped, System.StringComparison.Ordinal))
            {
                // The difference is only in punctuation/symbols which should not be ignored
                result = string.CompareOrdinal(x, y);
            }
        }

        // Normalize result to -1, 0, or 1 (ECMA-402 only guarantees sign, but tests expect these values)
        return result < 0 ? -1 : result > 0 ? 1 : 0;
    }

    /// <summary>
    /// Puts the length of each number in front of it, and the length of that length in front of both: 7 becomes "017"
    /// and 42 "0242". Digits compared from left to right then sort numbers by value, whatever their size, and the
    /// strings can still be compared as a whole, as accents and letter pairs such as "ch" require.
    /// </summary>
    private static string WriteNumbersInSortableForm(string s)
    {
        var i = 0;
        while (i < s.Length && GetDigit(s, i) < 0)
        {
            i++;
        }

        if (i == s.Length)
        {
            return s;
        }

        var builder = new ValueStringBuilder(stackalloc char[128]);
        builder.Append(s.AsSpan(0, i));

        while (i < s.Length)
        {
            var digit = GetDigit(s, i);
            if (digit < 0)
            {
                builder.Append(s[i]);
                i++;
                continue;
            }

            while (digit == 0)
            {
                i += DigitWidth(s, i);
                digit = GetDigit(s, i);
            }

            var length = 0;
            for (var j = i; GetDigit(s, j) >= 0; j += DigitWidth(s, j))
            {
                length++;
            }

            var lengthText = length.ToString(CultureInfo.InvariantCulture);
            builder.Append((char) ('0' + lengthText.Length - 1));
            builder.Append(lengthText);

            for (; digit >= 0; digit = GetDigit(s, i))
            {
                builder.Append((char) ('0' + digit));
                i += DigitWidth(s, i);
            }
        }

        return builder.ToString();
    }

    /// <summary>The value of the decimal digit at <paramref name="index"/> in any script, or -1.</summary>
    private static int GetDigit(string s, int index)
    {
        if ((uint) index >= (uint) s.Length)
        {
            return -1;
        }

        var c = s[index];
        if (c < 128)
        {
            return char.IsAsciiDigit(c) ? c - '0' : -1;
        }

        // The category first: .NET Framework also gives a superscript a decimal value.
        return CharUnicodeInfo.GetUnicodeCategory(s, index) == UnicodeCategory.DecimalDigitNumber
            ? CharUnicodeInfo.GetDecimalDigitValue(s, index)
            : -1;
    }

    private static int DigitWidth(string s, int index) => char.IsHighSurrogate(s[index]) ? 2 : 1;

    /// <summary>
    /// Orders two strings that differ only in case by the first letter whose case differs, lowercase before titlecase
    /// before uppercase. 0 when there is none, for example between a letter and its full-width form.
    /// </summary>
    private static int CompareCase(string x, string y)
    {
        int xi = 0, yi = 0;
        while (xi < x.Length || yi < y.Length)
        {
            var order = NextLetterCase(x, ref xi) - NextLetterCase(y, ref yi);
            if (order != 0)
            {
                return order < 0 ? -1 : 1;
            }
        }

        return 0;
    }

    /// <summary>
    /// The case of the next letter, and past the end that of a lowercase one. What is no letter is skipped, because
    /// one of the strings can have punctuation or accents that the comparison ignores.
    /// </summary>
    private static int NextLetterCase(string s, ref int index)
    {
        while (index < s.Length)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(s, index);
            index += char.IsSurrogatePair(s, index) ? 2 : 1;

            switch (category)
            {
                case UnicodeCategory.UppercaseLetter:
                    return 2;
                case UnicodeCategory.TitlecaseLetter:
                    return 1;
                case UnicodeCategory.LowercaseLetter:
                case UnicodeCategory.OtherLetter:
                case UnicodeCategory.ModifierLetter:
                    return 0;
            }
        }

        return 0;
    }

    /// <summary>
    /// Strips punctuation and symbol characters from a string.
    /// </summary>
    private static string StripPunctuation(string s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return s;
        }

        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (!char.IsPunctuation(c) && !char.IsSymbol(c) && !char.IsWhiteSpace(c))
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
