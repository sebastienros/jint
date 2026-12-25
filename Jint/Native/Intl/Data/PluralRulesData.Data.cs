// Generated from CLDR 48.2 (https://github.com/unicode-org/cldr/releases/tag/release-48-2) by tools/cldr-dates of Jint's main branch (PluralRules.cs);
// do not edit. From cldr-core-48.2.0.tgz (npm integrity sha512-zfmLothncSwfv2jlevoSrgI2VGgH8SDGHXst6jUEotHA8nq9Igeg9jzdJDFtBso9pgJuG89DK16TzrmZDdo2Bg==): supplemental/plurals.json,
// ordinals.json and pluralRanges.json, each rule set compiled to a method over the plural operands.
// Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

namespace Jint.Native.Intl.Data;

internal static partial class PluralRulesData
{
    internal const string CldrVersion = "48.2";

    // Each locale CLDR gives cardinal rules, by the rule set Select evaluates.
    private static readonly Dictionary<string, int> CardinalRuleSets = new(224, StringComparer.OrdinalIgnoreCase)
    {
        ["af"] = 0,
        ["ak"] = 1,
        ["am"] = 2,
        ["an"] = 0,
        ["ar"] = 3,
        ["ars"] = 3,
        ["as"] = 2,
        ["asa"] = 0,
        ["ast"] = 4,
        ["az"] = 0,
        ["bal"] = 0,
        ["be"] = 5,
        ["bem"] = 0,
        ["bez"] = 0,
        ["bg"] = 0,
        ["bho"] = 1,
        ["blo"] = 6,
        ["bm"] = 7,
        ["bn"] = 2,
        ["bo"] = 7,
        ["br"] = 8,
        ["brx"] = 0,
        ["bs"] = 9,
        ["ca"] = 10,
        ["ce"] = 0,
        ["ceb"] = 11,
        ["cgg"] = 0,
        ["chr"] = 0,
        ["ckb"] = 0,
        ["cs"] = 12,
        ["csw"] = 1,
        ["cv"] = 6,
        ["cy"] = 13,
        ["da"] = 14,
        ["de"] = 4,
        ["doi"] = 2,
        ["dsb"] = 15,
        ["dv"] = 0,
        ["dz"] = 7,
        ["ee"] = 0,
        ["el"] = 0,
        ["en"] = 4,
        ["eo"] = 0,
        ["es"] = 16,
        ["et"] = 4,
        ["eu"] = 0,
        ["fa"] = 2,
        ["ff"] = 17,
        ["fi"] = 4,
        ["fil"] = 11,
        ["fo"] = 0,
        ["fr"] = 18,
        ["fur"] = 0,
        ["fy"] = 4,
        ["ga"] = 19,
        ["gd"] = 20,
        ["gl"] = 4,
        ["gsw"] = 0,
        ["gu"] = 2,
        ["guw"] = 1,
        ["gv"] = 21,
        ["ha"] = 0,
        ["haw"] = 0,
        ["he"] = 22,
        ["hi"] = 2,
        ["hnj"] = 7,
        ["hr"] = 9,
        ["hsb"] = 15,
        ["hu"] = 0,
        ["hy"] = 17,
        ["ia"] = 4,
        ["id"] = 7,
        ["ie"] = 4,
        ["ig"] = 7,
        ["ii"] = 7,
        ["io"] = 4,
        ["is"] = 23,
        ["it"] = 10,
        ["iu"] = 24,
        ["ja"] = 7,
        ["jbo"] = 7,
        ["jgo"] = 0,
        ["jmc"] = 0,
        ["jv"] = 7,
        ["jw"] = 7,
        ["ka"] = 0,
        ["kab"] = 17,
        ["kaj"] = 0,
        ["kcg"] = 0,
        ["kde"] = 7,
        ["kea"] = 7,
        ["kk"] = 0,
        ["kkj"] = 0,
        ["kl"] = 0,
        ["km"] = 7,
        ["kn"] = 2,
        ["ko"] = 7,
        ["kok"] = 2,
        ["kok-Latn"] = 2,
        ["ks"] = 0,
        ["ksb"] = 0,
        ["ksh"] = 6,
        ["ku"] = 0,
        ["kw"] = 25,
        ["ky"] = 0,
        ["lag"] = 26,
        ["lb"] = 0,
        ["lg"] = 0,
        ["lij"] = 4,
        ["lkt"] = 7,
        ["lld"] = 10,
        ["ln"] = 1,
        ["lo"] = 7,
        ["lt"] = 27,
        ["lv"] = 28,
        ["mas"] = 0,
        ["mg"] = 1,
        ["mgo"] = 0,
        ["mk"] = 29,
        ["ml"] = 0,
        ["mn"] = 0,
        ["mo"] = 30,
        ["mr"] = 0,
        ["ms"] = 7,
        ["mt"] = 31,
        ["my"] = 7,
        ["nah"] = 0,
        ["naq"] = 24,
        ["nb"] = 0,
        ["nd"] = 0,
        ["ne"] = 0,
        ["nl"] = 4,
        ["nn"] = 0,
        ["nnh"] = 0,
        ["no"] = 0,
        ["nqo"] = 7,
        ["nr"] = 0,
        ["nso"] = 1,
        ["ny"] = 0,
        ["nyn"] = 0,
        ["om"] = 0,
        ["or"] = 0,
        ["os"] = 0,
        ["osa"] = 7,
        ["pa"] = 1,
        ["pap"] = 0,
        ["pcm"] = 2,
        ["pl"] = 32,
        ["prg"] = 28,
        ["ps"] = 0,
        ["pt"] = 33,
        ["pt-PT"] = 10,
        ["rm"] = 0,
        ["ro"] = 30,
        ["rof"] = 0,
        ["ru"] = 34,
        ["rwk"] = 0,
        ["sah"] = 7,
        ["saq"] = 0,
        ["sat"] = 24,
        ["sc"] = 4,
        ["scn"] = 10,
        ["sd"] = 0,
        ["sdh"] = 0,
        ["se"] = 24,
        ["seh"] = 0,
        ["ses"] = 7,
        ["sg"] = 7,
        ["sgs"] = 35,
        ["sh"] = 9,
        ["shi"] = 36,
        ["si"] = 37,
        ["sk"] = 12,
        ["sl"] = 38,
        ["sma"] = 24,
        ["smi"] = 24,
        ["smj"] = 24,
        ["smn"] = 24,
        ["sms"] = 24,
        ["sn"] = 0,
        ["so"] = 0,
        ["sq"] = 0,
        ["sr"] = 9,
        ["ss"] = 0,
        ["ssy"] = 0,
        ["st"] = 0,
        ["su"] = 7,
        ["sv"] = 4,
        ["sw"] = 4,
        ["syr"] = 0,
        ["ta"] = 0,
        ["te"] = 0,
        ["teo"] = 0,
        ["th"] = 7,
        ["ti"] = 1,
        ["tig"] = 0,
        ["tk"] = 0,
        ["tl"] = 11,
        ["tn"] = 0,
        ["to"] = 7,
        ["tpi"] = 7,
        ["tr"] = 0,
        ["ts"] = 0,
        ["tzm"] = 39,
        ["ug"] = 0,
        ["uk"] = 34,
        ["und"] = 7,
        ["ur"] = 4,
        ["uz"] = 0,
        ["ve"] = 0,
        ["vec"] = 10,
        ["vi"] = 7,
        ["vo"] = 0,
        ["vun"] = 0,
        ["wa"] = 1,
        ["wae"] = 0,
        ["wo"] = 7,
        ["xh"] = 0,
        ["xog"] = 0,
        ["yi"] = 4,
        ["yo"] = 7,
        ["yue"] = 7,
        ["zh"] = 7,
        ["zu"] = 2,
    };

    // Each locale CLDR gives ordinal rules, by the rule set Select evaluates.
    private static readonly Dictionary<string, int> OrdinalRuleSets = new(108, StringComparer.OrdinalIgnoreCase)
    {
        ["af"] = 7,
        ["am"] = 7,
        ["an"] = 7,
        ["ar"] = 7,
        ["as"] = 40,
        ["ast"] = 7,
        ["az"] = 41,
        ["bal"] = 0,
        ["be"] = 42,
        ["bg"] = 7,
        ["blo"] = 43,
        ["bn"] = 40,
        ["bs"] = 7,
        ["ca"] = 44,
        ["ce"] = 7,
        ["cs"] = 7,
        ["cv"] = 7,
        ["cy"] = 45,
        ["da"] = 7,
        ["de"] = 7,
        ["dsb"] = 7,
        ["el"] = 7,
        ["en"] = 46,
        ["es"] = 7,
        ["et"] = 7,
        ["eu"] = 7,
        ["fa"] = 7,
        ["fi"] = 7,
        ["fil"] = 0,
        ["fr"] = 0,
        ["fy"] = 7,
        ["ga"] = 0,
        ["gd"] = 47,
        ["gl"] = 7,
        ["gsw"] = 7,
        ["gu"] = 48,
        ["he"] = 7,
        ["hi"] = 48,
        ["hr"] = 7,
        ["hsb"] = 7,
        ["hu"] = 49,
        ["hy"] = 0,
        ["ia"] = 7,
        ["id"] = 7,
        ["ie"] = 7,
        ["is"] = 7,
        ["it"] = 50,
        ["ja"] = 7,
        ["ka"] = 51,
        ["kk"] = 52,
        ["km"] = 7,
        ["kn"] = 7,
        ["ko"] = 7,
        ["kok"] = 53,
        ["kok-Latn"] = 53,
        ["kw"] = 54,
        ["ky"] = 7,
        ["lij"] = 55,
        ["lld"] = 50,
        ["lo"] = 0,
        ["lt"] = 7,
        ["lv"] = 7,
        ["mk"] = 56,
        ["ml"] = 7,
        ["mn"] = 7,
        ["mo"] = 0,
        ["mr"] = 53,
        ["ms"] = 0,
        ["my"] = 7,
        ["nb"] = 7,
        ["ne"] = 57,
        ["nl"] = 7,
        ["no"] = 7,
        ["or"] = 58,
        ["pa"] = 7,
        ["pl"] = 7,
        ["prg"] = 7,
        ["ps"] = 7,
        ["pt"] = 7,
        ["ro"] = 0,
        ["ru"] = 7,
        ["sc"] = 50,
        ["scn"] = 55,
        ["sd"] = 7,
        ["sh"] = 7,
        ["si"] = 7,
        ["sk"] = 7,
        ["sl"] = 7,
        ["sq"] = 59,
        ["sr"] = 7,
        ["sv"] = 60,
        ["sw"] = 7,
        ["ta"] = 7,
        ["te"] = 7,
        ["th"] = 7,
        ["tk"] = 61,
        ["tl"] = 0,
        ["tpi"] = 7,
        ["tr"] = 7,
        ["uk"] = 62,
        ["und"] = 7,
        ["ur"] = 7,
        ["uz"] = 7,
        ["vec"] = 50,
        ["vi"] = 0,
        ["yue"] = 7,
        ["zh"] = 7,
        ["zu"] = 7,
    };

    // Each rule set's categories, in CLDR's order.
    private static readonly string[][] RuleSetCategories =
    [
        ["one", "other"],
        ["one", "other"],
        ["one", "other"],
        ["zero", "one", "two", "few", "many", "other"],
        ["one", "other"],
        ["one", "few", "many", "other"],
        ["zero", "one", "other"],
        ["other"],
        ["one", "two", "few", "many", "other"],
        ["one", "few", "other"],
        ["one", "many", "other"],
        ["one", "other"],
        ["one", "few", "many", "other"],
        ["zero", "one", "two", "few", "many", "other"],
        ["one", "other"],
        ["one", "two", "few", "other"],
        ["one", "many", "other"],
        ["one", "other"],
        ["one", "many", "other"],
        ["one", "two", "few", "many", "other"],
        ["one", "two", "few", "other"],
        ["one", "two", "few", "many", "other"],
        ["one", "two", "other"],
        ["one", "other"],
        ["one", "two", "other"],
        ["zero", "one", "two", "few", "many", "other"],
        ["zero", "one", "other"],
        ["one", "few", "many", "other"],
        ["zero", "one", "other"],
        ["one", "other"],
        ["one", "few", "other"],
        ["one", "two", "few", "many", "other"],
        ["one", "few", "many", "other"],
        ["one", "many", "other"],
        ["one", "few", "many", "other"],
        ["one", "two", "few", "many", "other"],
        ["one", "few", "other"],
        ["one", "other"],
        ["one", "two", "few", "other"],
        ["one", "other"],
        ["one", "two", "few", "many", "other"],
        ["one", "few", "many", "other"],
        ["few", "other"],
        ["zero", "one", "few", "other"],
        ["one", "two", "few", "other"],
        ["zero", "one", "two", "few", "many", "other"],
        ["one", "two", "few", "other"],
        ["one", "two", "few", "other"],
        ["one", "two", "few", "many", "other"],
        ["one", "other"],
        ["many", "other"],
        ["one", "many", "other"],
        ["many", "other"],
        ["one", "two", "few", "other"],
        ["one", "many", "other"],
        ["many", "other"],
        ["one", "two", "many", "other"],
        ["one", "other"],
        ["one", "two", "few", "many", "other"],
        ["one", "many", "other"],
        ["one", "other"],
        ["few", "other"],
        ["few", "other"],
    ];

    // Each locale CLDR gives plural ranges, by its table in RangeTables.
    private static readonly Dictionary<string, int> RangeTableOf = new(91, StringComparer.OrdinalIgnoreCase)
    {
        ["af"] = 0,
        ["ak"] = 1,
        ["am"] = 2,
        ["an"] = 0,
        ["ar"] = 3,
        ["as"] = 2,
        ["az"] = 4,
        ["be"] = 5,
        ["bg"] = 0,
        ["bn"] = 2,
        ["bs"] = 6,
        ["ca"] = 0,
        ["cs"] = 7,
        ["cy"] = 8,
        ["da"] = 9,
        ["de"] = 4,
        ["el"] = 4,
        ["en"] = 0,
        ["es"] = 0,
        ["et"] = 0,
        ["eu"] = 0,
        ["fa"] = 1,
        ["fi"] = 0,
        ["fil"] = 9,
        ["fr"] = 2,
        ["ga"] = 10,
        ["gl"] = 4,
        ["gsw"] = 4,
        ["gu"] = 2,
        ["he"] = 11,
        ["hi"] = 2,
        ["hr"] = 6,
        ["hu"] = 4,
        ["hy"] = 2,
        ["ia"] = 0,
        ["id"] = 12,
        ["io"] = 0,
        ["is"] = 9,
        ["it"] = 4,
        ["ja"] = 12,
        ["ka"] = 13,
        ["kk"] = 4,
        ["km"] = 12,
        ["kn"] = 2,
        ["ko"] = 12,
        ["ky"] = 4,
        ["lij"] = 4,
        ["lo"] = 12,
        ["lt"] = 5,
        ["lv"] = 14,
        ["mk"] = 15,
        ["ml"] = 4,
        ["mn"] = 4,
        ["mr"] = 2,
        ["ms"] = 12,
        ["my"] = 12,
        ["nb"] = 0,
        ["ne"] = 4,
        ["nl"] = 4,
        ["no"] = 0,
        ["or"] = 1,
        ["pa"] = 9,
        ["pcm"] = 0,
        ["pl"] = 7,
        ["ps"] = 2,
        ["pt"] = 2,
        ["ro"] = 16,
        ["ru"] = 5,
        ["sc"] = 4,
        ["scn"] = 4,
        ["sd"] = 1,
        ["si"] = 17,
        ["sk"] = 7,
        ["sl"] = 18,
        ["sq"] = 4,
        ["sr"] = 6,
        ["sv"] = 0,
        ["sw"] = 4,
        ["ta"] = 4,
        ["te"] = 4,
        ["th"] = 12,
        ["tk"] = 4,
        ["tr"] = 4,
        ["ug"] = 4,
        ["uk"] = 5,
        ["ur"] = 0,
        ["uz"] = 4,
        ["vi"] = 12,
        ["yue"] = 12,
        ["zh"] = 12,
        ["zu"] = 2,
    };

    // Each table's ranges: the start category, the end category and the category of the range, a space between.
    private static readonly string[][] RangeTables =
    [
        ["one other other", "other one other", "other other other"],
        ["one one other", "one other other", "other one one", "other other other"],
        ["one one one", "one other other", "other other other"],
        ["few few few", "few many many", "few other other", "many few few", "many many many", "many other other", "one few few", "one many many", "one other other", "one two other", "other few few", "other many many", "other one other", "other other other", "other two other", "two few few", "two many many", "two other other", "zero few few", "zero many many", "zero one zero", "zero other other", "zero two zero"],
        ["one other other", "other one one", "other other other"],
        ["few few few", "few many many", "few one one", "few other other", "many few few", "many many many", "many one one", "many other other", "one few few", "one many many", "one one one", "one other other", "other few few", "other many many", "other one one", "other other other"],
        ["few few few", "few one one", "few other other", "one few few", "one one one", "one other other", "other few few", "other one one", "other other other"],
        ["few few few", "few many many", "few other other", "many few few", "many many many", "many one one", "many other other", "one few few", "one many many", "one other other", "other few few", "other many many", "other one one", "other other other"],
        ["few many many", "few other other", "many other other", "one few few", "one many many", "one other other", "one two two", "other few few", "other many many", "other one one", "other other other", "other two two", "two few few", "two many many", "two other other", "zero few few", "zero many many", "zero one one", "zero other other", "zero two two"],
        ["one one one", "one other other", "other one one", "other other other"],
        ["few few few", "few many many", "few other other", "many many many", "many other other", "one few few", "one many many", "one other other", "one two two", "other few few", "other many many", "other one one", "other other other", "other two two", "two few few", "two many many", "two other other"],
        ["one other other", "one two other", "other one other", "other other other", "other two other", "two other other"],
        ["other other other"],
        ["one other one", "other one other", "other other other"],
        ["one one one", "one other other", "one zero other", "other one one", "other other other", "other zero other", "zero one one", "zero other other", "zero zero other"],
        ["one one other", "one other other", "other one other", "other other other"],
        ["few few few", "few one few", "few other other", "one few few", "one other other", "other few few", "other other other"],
        ["one one one", "one other other", "other one other", "other other other"],
        ["few few few", "few one few", "few other other", "few two two", "one few few", "one one few", "one other other", "one two two", "other few few", "other one few", "other other other", "other two two", "two few few", "two one few", "two other other", "two two two"],
    ];

    private static string Select(int ruleSet, in PluralOperands o)
    {
        switch (ruleSet)
        {
            case 0:
                if (o.N == 1)
                {
                    return "one";
                }

                return "other";
            case 1:
                if (PluralOperands.InRange(o.N, 0, 1))
                {
                    return "one";
                }

                return "other";
            case 2:
                if (o.I == 0 || o.N == 1)
                {
                    return "one";
                }

                return "other";
            case 3:
                if (o.N == 0)
                {
                    return "zero";
                }

                if (o.N == 1)
                {
                    return "one";
                }

                if (o.N == 2)
                {
                    return "two";
                }

                if (PluralOperands.InRange(o.N % 100, 3, 10))
                {
                    return "few";
                }

                if (PluralOperands.InRange(o.N % 100, 11, 99))
                {
                    return "many";
                }

                return "other";
            case 4:
                if (o.I == 1 && o.V == 0)
                {
                    return "one";
                }

                return "other";
            case 5:
                if (o.N % 10 == 1 && !(o.N % 100 == 11))
                {
                    return "one";
                }

                if (PluralOperands.InRange(o.N % 10, 2, 4) && !(PluralOperands.InRange(o.N % 100, 12, 14)))
                {
                    return "few";
                }

                if (o.N % 10 == 0 || PluralOperands.InRange(o.N % 10, 5, 9) || PluralOperands.InRange(o.N % 100, 11, 14))
                {
                    return "many";
                }

                return "other";
            case 6:
                if (o.N == 0)
                {
                    return "zero";
                }

                if (o.N == 1)
                {
                    return "one";
                }

                return "other";
            case 7:
                return "other";
            case 8:
                if (o.N % 10 == 1 && !(o.N % 100 == 11 || o.N % 100 == 71 || o.N % 100 == 91))
                {
                    return "one";
                }

                if (o.N % 10 == 2 && !(o.N % 100 == 12 || o.N % 100 == 72 || o.N % 100 == 92))
                {
                    return "two";
                }

                if ((PluralOperands.InRange(o.N % 10, 3, 4) || o.N % 10 == 9) && !(PluralOperands.InRange(o.N % 100, 10, 19) || PluralOperands.InRange(o.N % 100, 70, 79) || PluralOperands.InRange(o.N % 100, 90, 99)))
                {
                    return "few";
                }

                if (!(o.N == 0) && o.N % 1000000 == 0)
                {
                    return "many";
                }

                return "other";
            case 9:
                if ((o.V == 0 && o.I % 10 == 1 && !(o.I % 100 == 11)) || (o.F % 10 == 1 && !(o.F % 100 == 11)))
                {
                    return "one";
                }

                if ((o.V == 0 && PluralOperands.InRange(o.I % 10, 2, 4) && !(PluralOperands.InRange(o.I % 100, 12, 14))) || (PluralOperands.InRange(o.F % 10, 2, 4) && !(PluralOperands.InRange(o.F % 100, 12, 14))))
                {
                    return "few";
                }

                return "other";
            case 10:
                if (o.I == 1 && o.V == 0)
                {
                    return "one";
                }

                if ((o.E == 0 && !(o.I == 0) && o.I % 1000000 == 0 && o.V == 0) || !(PluralOperands.InRange(o.E, 0, 5)))
                {
                    return "many";
                }

                return "other";
            case 11:
                if ((o.V == 0 && (o.I == 1 || o.I == 2 || o.I == 3)) || (o.V == 0 && !(o.I % 10 == 4 || o.I % 10 == 6 || o.I % 10 == 9)) || (!(o.V == 0) && !(o.F % 10 == 4 || o.F % 10 == 6 || o.F % 10 == 9)))
                {
                    return "one";
                }

                return "other";
            case 12:
                if (o.I == 1 && o.V == 0)
                {
                    return "one";
                }

                if (PluralOperands.InRange(o.I, 2, 4) && o.V == 0)
                {
                    return "few";
                }

                if (!(o.V == 0))
                {
                    return "many";
                }

                return "other";
            case 13:
                if (o.N == 0)
                {
                    return "zero";
                }

                if (o.N == 1)
                {
                    return "one";
                }

                if (o.N == 2)
                {
                    return "two";
                }

                if (o.N == 3)
                {
                    return "few";
                }

                if (o.N == 6)
                {
                    return "many";
                }

                return "other";
            case 14:
                if (o.N == 1 || (!(o.T == 0) && (o.I == 0 || o.I == 1)))
                {
                    return "one";
                }

                return "other";
            case 15:
                if ((o.V == 0 && o.I % 100 == 1) || o.F % 100 == 1)
                {
                    return "one";
                }

                if ((o.V == 0 && o.I % 100 == 2) || o.F % 100 == 2)
                {
                    return "two";
                }

                if ((o.V == 0 && PluralOperands.InRange(o.I % 100, 3, 4)) || PluralOperands.InRange(o.F % 100, 3, 4))
                {
                    return "few";
                }

                return "other";
            case 16:
                if (o.N == 1)
                {
                    return "one";
                }

                if ((o.E == 0 && !(o.I == 0) && o.I % 1000000 == 0 && o.V == 0) || !(PluralOperands.InRange(o.E, 0, 5)))
                {
                    return "many";
                }

                return "other";
            case 17:
                if ((o.I == 0 || o.I == 1))
                {
                    return "one";
                }

                return "other";
            case 18:
                if ((o.I == 0 || o.I == 1))
                {
                    return "one";
                }

                if ((o.E == 0 && !(o.I == 0) && o.I % 1000000 == 0 && o.V == 0) || !(PluralOperands.InRange(o.E, 0, 5)))
                {
                    return "many";
                }

                return "other";
            case 19:
                if (o.N == 1)
                {
                    return "one";
                }

                if (o.N == 2)
                {
                    return "two";
                }

                if (PluralOperands.InRange(o.N, 3, 6))
                {
                    return "few";
                }

                if (PluralOperands.InRange(o.N, 7, 10))
                {
                    return "many";
                }

                return "other";
            case 20:
                if ((o.N == 1 || o.N == 11))
                {
                    return "one";
                }

                if ((o.N == 2 || o.N == 12))
                {
                    return "two";
                }

                if ((PluralOperands.InRange(o.N, 3, 10) || PluralOperands.InRange(o.N, 13, 19)))
                {
                    return "few";
                }

                return "other";
            case 21:
                if (o.V == 0 && o.I % 10 == 1)
                {
                    return "one";
                }

                if (o.V == 0 && o.I % 10 == 2)
                {
                    return "two";
                }

                if (o.V == 0 && (o.I % 100 == 0 || o.I % 100 == 20 || o.I % 100 == 40 || o.I % 100 == 60 || o.I % 100 == 80))
                {
                    return "few";
                }

                if (!(o.V == 0))
                {
                    return "many";
                }

                return "other";
            case 22:
                if ((o.I == 1 && o.V == 0) || (o.I == 0 && !(o.V == 0)))
                {
                    return "one";
                }

                if (o.I == 2 && o.V == 0)
                {
                    return "two";
                }

                return "other";
            case 23:
                if ((o.T == 0 && o.I % 10 == 1 && !(o.I % 100 == 11)) || (o.T % 10 == 1 && !(o.T % 100 == 11)))
                {
                    return "one";
                }

                return "other";
            case 24:
                if (o.N == 1)
                {
                    return "one";
                }

                if (o.N == 2)
                {
                    return "two";
                }

                return "other";
            case 25:
                if (o.N == 0)
                {
                    return "zero";
                }

                if (o.N == 1)
                {
                    return "one";
                }

                if ((o.N % 100 == 2 || o.N % 100 == 22 || o.N % 100 == 42 || o.N % 100 == 62 || o.N % 100 == 82) || (o.N % 1000 == 0 && (PluralOperands.InRange(o.N % 100000, 1000, 20000) || o.N % 100000 == 40000 || o.N % 100000 == 60000 || o.N % 100000 == 80000)) || (!(o.N == 0) && o.N % 1000000 == 100000))
                {
                    return "two";
                }

                if ((o.N % 100 == 3 || o.N % 100 == 23 || o.N % 100 == 43 || o.N % 100 == 63 || o.N % 100 == 83))
                {
                    return "few";
                }

                if (!(o.N == 1) && (o.N % 100 == 1 || o.N % 100 == 21 || o.N % 100 == 41 || o.N % 100 == 61 || o.N % 100 == 81))
                {
                    return "many";
                }

                return "other";
            case 26:
                if (o.N == 0)
                {
                    return "zero";
                }

                if ((o.I == 0 || o.I == 1) && !(o.N == 0))
                {
                    return "one";
                }

                return "other";
            case 27:
                if (o.N % 10 == 1 && !(PluralOperands.InRange(o.N % 100, 11, 19)))
                {
                    return "one";
                }

                if (PluralOperands.InRange(o.N % 10, 2, 9) && !(PluralOperands.InRange(o.N % 100, 11, 19)))
                {
                    return "few";
                }

                if (!(o.F == 0))
                {
                    return "many";
                }

                return "other";
            case 28:
                if (o.N % 10 == 0 || PluralOperands.InRange(o.N % 100, 11, 19) || (o.V == 2 && PluralOperands.InRange(o.F % 100, 11, 19)))
                {
                    return "zero";
                }

                if ((o.N % 10 == 1 && !(o.N % 100 == 11)) || (o.V == 2 && o.F % 10 == 1 && !(o.F % 100 == 11)) || (!(o.V == 2) && o.F % 10 == 1))
                {
                    return "one";
                }

                return "other";
            case 29:
                if ((o.V == 0 && o.I % 10 == 1 && !(o.I % 100 == 11)) || (o.F % 10 == 1 && !(o.F % 100 == 11)))
                {
                    return "one";
                }

                return "other";
            case 30:
                if (o.I == 1 && o.V == 0)
                {
                    return "one";
                }

                if (!(o.V == 0) || o.N == 0 || (!(o.N == 1) && PluralOperands.InRange(o.N % 100, 1, 19)))
                {
                    return "few";
                }

                return "other";
            case 31:
                if (o.N == 1)
                {
                    return "one";
                }

                if (o.N == 2)
                {
                    return "two";
                }

                if (o.N == 0 || PluralOperands.InRange(o.N % 100, 3, 10))
                {
                    return "few";
                }

                if (PluralOperands.InRange(o.N % 100, 11, 19))
                {
                    return "many";
                }

                return "other";
            case 32:
                if (o.I == 1 && o.V == 0)
                {
                    return "one";
                }

                if (o.V == 0 && PluralOperands.InRange(o.I % 10, 2, 4) && !(PluralOperands.InRange(o.I % 100, 12, 14)))
                {
                    return "few";
                }

                if ((o.V == 0 && !(o.I == 1) && PluralOperands.InRange(o.I % 10, 0, 1)) || (o.V == 0 && PluralOperands.InRange(o.I % 10, 5, 9)) || (o.V == 0 && PluralOperands.InRange(o.I % 100, 12, 14)))
                {
                    return "many";
                }

                return "other";
            case 33:
                if (PluralOperands.InRange(o.I, 0, 1))
                {
                    return "one";
                }

                if ((o.E == 0 && !(o.I == 0) && o.I % 1000000 == 0 && o.V == 0) || !(PluralOperands.InRange(o.E, 0, 5)))
                {
                    return "many";
                }

                return "other";
            case 34:
                if (o.V == 0 && o.I % 10 == 1 && !(o.I % 100 == 11))
                {
                    return "one";
                }

                if (o.V == 0 && PluralOperands.InRange(o.I % 10, 2, 4) && !(PluralOperands.InRange(o.I % 100, 12, 14)))
                {
                    return "few";
                }

                if ((o.V == 0 && o.I % 10 == 0) || (o.V == 0 && PluralOperands.InRange(o.I % 10, 5, 9)) || (o.V == 0 && PluralOperands.InRange(o.I % 100, 11, 14)))
                {
                    return "many";
                }

                return "other";
            case 35:
                if (o.N % 10 == 1 && !(o.N % 100 == 11))
                {
                    return "one";
                }

                if (o.N == 2)
                {
                    return "two";
                }

                if (!(o.N == 2) && PluralOperands.InRange(o.N % 10, 2, 9) && !(PluralOperands.InRange(o.N % 100, 11, 19)))
                {
                    return "few";
                }

                if (!(o.F == 0))
                {
                    return "many";
                }

                return "other";
            case 36:
                if (o.I == 0 || o.N == 1)
                {
                    return "one";
                }

                if (PluralOperands.InRange(o.N, 2, 10))
                {
                    return "few";
                }

                return "other";
            case 37:
                if ((o.N == 0 || o.N == 1) || (o.I == 0 && o.F == 1))
                {
                    return "one";
                }

                return "other";
            case 38:
                if (o.V == 0 && o.I % 100 == 1)
                {
                    return "one";
                }

                if (o.V == 0 && o.I % 100 == 2)
                {
                    return "two";
                }

                if ((o.V == 0 && PluralOperands.InRange(o.I % 100, 3, 4)) || !(o.V == 0))
                {
                    return "few";
                }

                return "other";
            case 39:
                if (PluralOperands.InRange(o.N, 0, 1) || PluralOperands.InRange(o.N, 11, 99))
                {
                    return "one";
                }

                return "other";
            case 40:
                if ((o.N == 1 || o.N == 5 || o.N == 7 || o.N == 8 || o.N == 9 || o.N == 10))
                {
                    return "one";
                }

                if ((o.N == 2 || o.N == 3))
                {
                    return "two";
                }

                if (o.N == 4)
                {
                    return "few";
                }

                if (o.N == 6)
                {
                    return "many";
                }

                return "other";
            case 41:
                if ((o.I % 10 == 1 || o.I % 10 == 2 || o.I % 10 == 5 || o.I % 10 == 7 || o.I % 10 == 8) || (o.I % 100 == 20 || o.I % 100 == 50 || o.I % 100 == 70 || o.I % 100 == 80))
                {
                    return "one";
                }

                if ((o.I % 10 == 3 || o.I % 10 == 4) || (o.I % 1000 == 100 || o.I % 1000 == 200 || o.I % 1000 == 300 || o.I % 1000 == 400 || o.I % 1000 == 500 || o.I % 1000 == 600 || o.I % 1000 == 700 || o.I % 1000 == 800 || o.I % 1000 == 900))
                {
                    return "few";
                }

                if (o.I == 0 || o.I % 10 == 6 || (o.I % 100 == 40 || o.I % 100 == 60 || o.I % 100 == 90))
                {
                    return "many";
                }

                return "other";
            case 42:
                if ((o.N % 10 == 2 || o.N % 10 == 3) && !(o.N % 100 == 12 || o.N % 100 == 13))
                {
                    return "few";
                }

                return "other";
            case 43:
                if (o.I == 0)
                {
                    return "zero";
                }

                if (o.I == 1)
                {
                    return "one";
                }

                if ((o.I == 2 || o.I == 3 || o.I == 4 || o.I == 5 || o.I == 6))
                {
                    return "few";
                }

                return "other";
            case 44:
                if ((o.N == 1 || o.N == 3))
                {
                    return "one";
                }

                if (o.N == 2)
                {
                    return "two";
                }

                if (o.N == 4)
                {
                    return "few";
                }

                return "other";
            case 45:
                if ((o.N == 0 || o.N == 7 || o.N == 8 || o.N == 9))
                {
                    return "zero";
                }

                if (o.N == 1)
                {
                    return "one";
                }

                if (o.N == 2)
                {
                    return "two";
                }

                if ((o.N == 3 || o.N == 4))
                {
                    return "few";
                }

                if ((o.N == 5 || o.N == 6))
                {
                    return "many";
                }

                return "other";
            case 46:
                if (o.N % 10 == 1 && !(o.N % 100 == 11))
                {
                    return "one";
                }

                if (o.N % 10 == 2 && !(o.N % 100 == 12))
                {
                    return "two";
                }

                if (o.N % 10 == 3 && !(o.N % 100 == 13))
                {
                    return "few";
                }

                return "other";
            case 47:
                if ((o.N == 1 || o.N == 11))
                {
                    return "one";
                }

                if ((o.N == 2 || o.N == 12))
                {
                    return "two";
                }

                if ((o.N == 3 || o.N == 13))
                {
                    return "few";
                }

                return "other";
            case 48:
                if (o.N == 1)
                {
                    return "one";
                }

                if ((o.N == 2 || o.N == 3))
                {
                    return "two";
                }

                if (o.N == 4)
                {
                    return "few";
                }

                if (o.N == 6)
                {
                    return "many";
                }

                return "other";
            case 49:
                if ((o.N == 1 || o.N == 5))
                {
                    return "one";
                }

                return "other";
            case 50:
                if ((o.N == 11 || o.N == 8 || o.N == 80 || o.N == 800))
                {
                    return "many";
                }

                return "other";
            case 51:
                if (o.I == 1)
                {
                    return "one";
                }

                if (o.I == 0 || (PluralOperands.InRange(o.I % 100, 2, 20) || o.I % 100 == 40 || o.I % 100 == 60 || o.I % 100 == 80))
                {
                    return "many";
                }

                return "other";
            case 52:
                if (o.N % 10 == 6 || o.N % 10 == 9 || (o.N % 10 == 0 && !(o.N == 0)))
                {
                    return "many";
                }

                return "other";
            case 53:
                if (o.N == 1)
                {
                    return "one";
                }

                if ((o.N == 2 || o.N == 3))
                {
                    return "two";
                }

                if (o.N == 4)
                {
                    return "few";
                }

                return "other";
            case 54:
                if (PluralOperands.InRange(o.N, 1, 4) || (PluralOperands.InRange(o.N % 100, 1, 4) || PluralOperands.InRange(o.N % 100, 21, 24) || PluralOperands.InRange(o.N % 100, 41, 44) || PluralOperands.InRange(o.N % 100, 61, 64) || PluralOperands.InRange(o.N % 100, 81, 84)))
                {
                    return "one";
                }

                if (o.N == 5 || o.N % 100 == 5)
                {
                    return "many";
                }

                return "other";
            case 55:
                if ((o.N == 11 || o.N == 8 || PluralOperands.InRange(o.N, 80, 89) || PluralOperands.InRange(o.N, 800, 899)))
                {
                    return "many";
                }

                return "other";
            case 56:
                if (o.I % 10 == 1 && !(o.I % 100 == 11))
                {
                    return "one";
                }

                if (o.I % 10 == 2 && !(o.I % 100 == 12))
                {
                    return "two";
                }

                if ((o.I % 10 == 7 || o.I % 10 == 8) && !(o.I % 100 == 17 || o.I % 100 == 18))
                {
                    return "many";
                }

                return "other";
            case 57:
                if (PluralOperands.InRange(o.N, 1, 4))
                {
                    return "one";
                }

                return "other";
            case 58:
                if ((o.N == 1 || o.N == 5 || PluralOperands.InRange(o.N, 7, 9)))
                {
                    return "one";
                }

                if ((o.N == 2 || o.N == 3))
                {
                    return "two";
                }

                if (o.N == 4)
                {
                    return "few";
                }

                if (o.N == 6)
                {
                    return "many";
                }

                return "other";
            case 59:
                if (o.N == 1)
                {
                    return "one";
                }

                if (o.N % 10 == 4 && !(o.N % 100 == 14))
                {
                    return "many";
                }

                return "other";
            case 60:
                if ((o.N % 10 == 1 || o.N % 10 == 2) && !(o.N % 100 == 11 || o.N % 100 == 12))
                {
                    return "one";
                }

                return "other";
            case 61:
                if ((o.N % 10 == 6 || o.N % 10 == 9) || o.N == 10)
                {
                    return "few";
                }

                return "other";
            case 62:
                if (o.N % 10 == 3 && !(o.N % 100 == 13))
                {
                    return "few";
                }

                return "other";
            default:
                return "other";
        }
    }
}
