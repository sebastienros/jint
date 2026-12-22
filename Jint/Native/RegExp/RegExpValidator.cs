using System.Diagnostics.CodeAnalysis;
using Jint.Runtime.RegExp;

namespace Jint.Native.RegExp;

/// <summary>
/// Acornima's regular expression validator, extended with the buffer boundary assertions it does not parse yet.
/// </summary>
/// <remarks>
/// <c>\A</c>, <c>\z</c> and <c>\Z</c> (https://github.com/tc39/proposal-regexp-buffer-boundaries) are assertions under
/// the <c>u</c> and <c>v</c> flags, where Acornima reports an invalid escape. <c>\B</c> has the same grammar in those
/// modes: it takes no quantifier and is refused in a class. So a pattern that uses them is validated with <c>\B</c> in
/// their place, which keeps every error at its position. Once Jint takes an Acornima that parses them
/// (https://github.com/adams85/acornima/pull/65), delete this class and call
/// <see cref="RegExpParsingContext.Validate"/> and <see cref="Tokenizer.ValidateRegExp"/> directly.
/// </remarks>
internal static class RegExpValidator
{
    /// <summary>
    /// Reports the early errors of a regular expression literal to the parser that is reading it.
    /// </summary>
    internal static void Validate(in RegExpParsingContext context)
    {
        var pattern = context.Pattern;
        var masked = MaskBufferBoundaries(pattern, context.Flags);
        if (ReferenceEquals(masked, pattern))
        {
            context.Validate();
            return;
        }

        if (!TryValidate(masked, context.Flags, out var error))
        {
            // The error's index counts from the pattern, which follows the literal's opening slash, and the reporter
            // takes a composite format string.
            var message = Describe(error, masked, pattern).Replace("{", "{{").Replace("}", "}}");
            context.ReportSyntaxError(context.Range.Start + 1 + error.Index, message, error.Code);
        }
    }

    /// <summary>
    /// The message of the first early error in <paramref name="pattern"/> and <paramref name="flags"/>, or
    /// <see langword="null"/> when there is none.
    /// </summary>
    internal static string? GetSyntaxError(string pattern, string flags)
    {
        var masked = MaskBufferBoundaries(pattern, flags);
        return TryValidate(masked, flags, out var error) ? null : Describe(error, masked, pattern);
    }

    private static bool TryValidate(string pattern, string flags, [NotNullWhen(false)] out ParseError? error)
        => Tokenizer.ValidateRegExp(pattern, flags, out error, Engine.BaseParserOptions.EcmaVersion, Engine.BaseParserOptions.ExperimentalESFeatures);

    private static string Describe(ParseError error, string masked, string pattern)
        => ReferenceEquals(masked, pattern) ? error.Description : error.Description.Replace(masked, pattern);

    /// <summary>
    /// Replaces each buffer boundary escape with <c>\B</c>, or returns <paramref name="pattern"/> itself when it has none.
    /// </summary>
    private static string MaskBufferBoundaries(string pattern, string flags)
    {
        const RegExpFlags UnicodeModes = RegExpFlags.Unicode | RegExpFlags.UnicodeSets;
        if (RegExpConstructor.ParseFlags(flags) is not { } parsedFlags || (parsedFlags & UnicodeModes) == RegExpFlags.None)
        {
            return pattern;
        }

        char[]? masked = null;
        for (var i = 0; i < pattern.Length - 1; i++)
        {
            if (pattern[i] != '\\')
            {
                continue;
            }

            // Step onto the escaped character, so that the second backslash of \\A does not start an escape.
            i++;
            if (pattern[i] is 'A' or 'z' or 'Z')
            {
                masked ??= pattern.ToCharArray();
                masked[i] = 'B';
            }
        }

        return masked is null ? pattern : new string(masked);
    }
}
