namespace Jint.Native.Intl.Data;

/// <summary>
/// CLDR's alias rules (<c>supplemental/aliases.json</c>, generated into <c>LocaleAliasData.Data.cs</c> by
/// <c>tools/cldr-dates</c>) applied to a unicode_language_id as UTS #35 Annex C applies them
/// (https://www.unicode.org/reports/tr35/#LocaleId_Canonicalization): what
/// https://tc39.es/ecma402/#sec-canonicalizeunicodelocaleid replaces a deprecated or legacy subtag with. <c>iw</c> is
/// <c>he</c>, <c>sh</c> is <c>sr-Latn</c>, <c>art-lojban</c> is <c>jbo</c>, <c>sgn-BR</c> is <c>bzs</c>, <c>SU</c> is
/// the successor its language is likeliest in (<c>hy-SU</c> is <c>hy-AM</c>), and <c>no</c> stays <c>no</c>.
/// </summary>
internal static partial class LocaleAliasData
{
    private const string AnyLanguage = "und";

    private static readonly Lazy<Rule[]> _rules = new(BuildRules);

    /// <summary>
    /// Replaces the aliased subtags of a language id in place: the language rules first, the most fields first and again
    /// on what a replacement gives until none matches, then the territory, script and variant aliases. The variants are
    /// left unsorted. Whether anything changed.
    /// </summary>
    internal static bool Apply(ref string language, ref string? script, ref string? region, List<string> variants)
    {
        var changed = false;

        // CLDR's replacements are canonical, so a chain is short; the bound only keeps a bad table from spinning.
        for (var pass = 0; pass < 8 && ApplyLanguageRule(ref language, ref script, ref region, variants); pass++)
        {
            changed = true;
        }

        if (region is not null && TerritoryAliases.TryGetValue(region, out var regions))
        {
            region = ChooseRegion(language, script, regions);
            changed = true;
        }

        if (script is not null && ScriptAliases.TryGetValue(script, out var replacementScript))
        {
            script = replacementScript;
            changed = true;
        }

        for (var i = 0; i < variants.Count; i++)
        {
            if (VariantAliases.TryGetValue(variants[i], out var replacementVariant))
            {
                variants[i] = replacementVariant;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// The region that took the place of <paramref name="region"/>, a deprecated or numeric code in upper case, as
    /// <see cref="Apply"/> replaces it in a tag that names no language: <c>BU</c> is <c>MM</c>. Null if none did.
    /// </summary>
    internal static string? GetReplacementRegion(string region)
        => TerritoryAliases.TryGetValue(region, out var regions) ? ChooseRegion(AnyLanguage, script: null, regions) : null;

    private static bool ApplyLanguageRule(ref string language, ref string? script, ref string? region, List<string> variants)
    {
        foreach (var rule in _rules.Value)
        {
            if (rule.Type.Matches(language, script, region, variants))
            {
                rule.ApplyTo(ref language, ref script, ref region, variants);
                return true;
            }
        }

        if (LanguageAliases.TryGetValue(language, out var replacement))
        {
            new Rule(new LanguageId(language, null, null, []), LanguageId.Parse(replacement)).ApplyTo(ref language, ref script, ref region, variants);
            return true;
        }

        return false;
    }

    /// <summary>
    /// A territory that split into several: the one the language (and script) is likeliest in if it is among them, else the
    /// first, as UTS #35 chooses (<c>hy-SU</c> is <c>hy-AM</c>, <c>und-Arab-SU</c> is <c>und-Arab-RU</c>).
    /// </summary>
    private static string ChooseRegion(string language, string? script, string regions)
    {
        var space = regions.IndexOf(' ');
        if (space < 0)
        {
            return regions;
        }

        var likely = LikelySubtags.AddLikelySubtags(LikelySubtags.BuildBaseTag(language, script, null));
        LikelySubtags.ParseBaseName(LikelySubtags.ExtractBaseName(likely), out _, out _, out var likelyRegion, out _);
        foreach (var candidate in regions.Split(' '))
        {
            if (string.Equals(candidate, likelyRegion, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return regions.Substring(0, space);
    }

    private static Rule[] BuildRules()
    {
        var rules = new Rule[RuleTypesAndReplacements.Length / 2];
        for (var i = 0; i < rules.Length; i++)
        {
            rules[i] = new Rule(LanguageId.Parse(RuleTypesAndReplacements[2 * i]), LanguageId.Parse(RuleTypesAndReplacements[2 * i + 1]));
        }

        return rules;
    }

    private sealed class LanguageId
    {
        internal LanguageId(string language, string? script, string? region, string[] variants)
        {
            Language = language;
            Script = script;
            Region = region;
            Variants = variants;
        }

        internal string Language { get; }

        internal string? Script { get; }

        internal string? Region { get; }

        internal string[] Variants { get; }

        internal static LanguageId Parse(string tag)
        {
            LikelySubtags.ParseBaseName(tag, out var language, out var script, out var region, out var variants);
            return new LanguageId(language ?? AnyLanguage, script, region, [.. variants]);
        }

        /// <summary>Whether a rule of this type matches: its language (unless und), script, region and every variant.</summary>
        internal bool Matches(string language, string? script, string? region, List<string> variants)
        {
            if ((!string.Equals(Language, AnyLanguage, StringComparison.Ordinal) && !string.Equals(Language, language, StringComparison.OrdinalIgnoreCase))
                || (Script is not null && !string.Equals(Script, script, StringComparison.OrdinalIgnoreCase))
                || (Region is not null && !string.Equals(Region, region, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            foreach (var variant in Variants)
            {
                if (!Contains(variants, variant))
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// A rule: a field its type names takes the replacement's value, which may be none (<c>sgn-BR</c> to <c>bzs</c> drops the
    /// region); a field it does not name keeps its value, and takes the replacement's only if it had none (<c>cnr</c> to
    /// <c>sr-ME</c> adds a region); the type's variants are removed and the replacement's added.
    /// </summary>
    private sealed class Rule
    {
        internal Rule(LanguageId type, LanguageId replacement)
        {
            Type = type;
            Replacement = replacement;
        }

        internal LanguageId Type { get; }

        internal LanguageId Replacement { get; }

        internal void ApplyTo(ref string language, ref string? script, ref string? region, List<string> variants)
        {
            if (!string.Equals(Replacement.Language, AnyLanguage, StringComparison.Ordinal)
                && (!string.Equals(Type.Language, AnyLanguage, StringComparison.Ordinal) || string.Equals(language, AnyLanguage, StringComparison.Ordinal)))
            {
                language = Replacement.Language;
            }

            script = Type.Script is not null ? Replacement.Script : script ?? Replacement.Script;
            region = Type.Region is not null ? Replacement.Region : region ?? Replacement.Region;

            foreach (var variant in Type.Variants)
            {
                for (var i = variants.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(variants[i], variant, StringComparison.OrdinalIgnoreCase))
                    {
                        variants.RemoveAt(i);
                    }
                }
            }

            foreach (var variant in Replacement.Variants)
            {
                if (!Contains(variants, variant))
                {
                    variants.Add(variant);
                }
            }
        }
    }

    private static bool Contains(List<string> variants, string variant)
    {
        foreach (var candidate in variants)
        {
            if (string.Equals(candidate, variant, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
