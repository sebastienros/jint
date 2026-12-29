using System.Text.Json;
using Jint.WebApi.Url.Parsing;

namespace Jint.Browser.Runtime.Parsing;

/// <summary>
/// A document's import map: the table a bare module specifier is resolved through.
/// </summary>
/// <remarks>
/// <para>
/// https://html.spec.whatwg.org/multipage/webappapis.html#import-maps — one map per document, declared by a
/// <c>&lt;script type="importmap"&gt;</c> that must come before the first module script. Both halves are
/// implemented: <c>imports</c>, and <c>scopes</c>, which come first: the longest one that matches the base URL of the importing
/// script or module and has an entry wins. A scope that ends in a slash matches as a prefix, and any other matches only that exact URL.
/// </para>
/// <para>
/// <b>A key ending in a slash is a prefix mapping</b>, so <c>"lib/": "/vendor/lib/"</c> resolves
/// <c>lib/a.js</c> to <c>/vendor/lib/a.js</c>; a key that does not is an exact match. Within one table the
/// longest matching key wins, which is what makes an exact entry beat the prefix that contains it. What follows
/// the prefix cannot leave the address.
/// </para>
/// <para>
/// <b>A key or an address that starts with a slash or a dot, or has a scheme, is a URL.</b> It is resolved against the
/// document's base URL when the map is parsed, and a specifier against the base URL of the script that asks, so
/// <c>./a.js</c> and <c>/js/a.js</c> can be one module. Any other key is a bare name, and any other address is none.
/// </para>
/// <para>
/// <b>An entry without a usable address blocks its key</b>, with a page error that names it: the import fails, and no shorter
/// key and no other table answers for it.
/// </para>
/// <para>
/// <b>What is not implemented</b>: <c>integrity</c> (accepted and ignored, like the attribute), and the standard's rule that the
/// whole map is invalid when <c>imports</c>, <c>scopes</c> or a scope is not an object. Here only that table is dropped, with a
/// page error, because a page that mostly works is more useful to a caller than one that reports nothing.
/// </para>
/// </remarks>
internal sealed class ImportMap
{
    private readonly List<Entry> _imports;
    private readonly List<Scope> _scopes;

    private ImportMap(List<Entry> imports, List<Scope> scopes)
    {
        _imports = imports;
        _scopes = scopes;
    }

    /// <summary>Parses the JSON of an import map, resolving every address against <paramref name="baseUrl"/>.</summary>
    /// <param name="json">The element's text.</param>
    /// <param name="baseUrl">The document's base URL.</param>
    /// <param name="problems">Every entry that could not be read, so a page error can name it.</param>
    internal static ImportMap Parse(string json, string baseUrl, List<string> problems)
    {
        var imports = new List<Entry>();
        var scopes = new List<Scope>();

        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException exception)
        {
            problems.Add("the import map is not valid JSON: " + exception.Message);
            return new ImportMap(imports, scopes);
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                problems.Add("the import map's top level is not an object");
                return new ImportMap(imports, scopes);
            }

            if (root.TryGetProperty("imports", out var table))
            {
                imports = ReadTable(table, baseUrl, "imports", problems);
            }

            if (root.TryGetProperty("scopes", out var scopeTable) && scopeTable.ValueKind != JsonValueKind.Object)
            {
                problems.Add("the import map's 'scopes' is not an object");
            }
            else if (scopeTable.ValueKind == JsonValueKind.Object)
            {
                var tables = new Dictionary<string, List<Entry>>(StringComparer.Ordinal);

                foreach (var scope in scopeTable.EnumerateObject())
                {
                    var prefix = PageUrl.Resolve(scope.Name, baseUrl);
                    if (prefix is null)
                    {
                        problems.Add("the import map scope '" + scope.Name + "' is not a URL");
                        continue;
                    }

                    tables[prefix] = ReadTable(scope.Value, baseUrl, "scopes['" + scope.Name + "']", problems);
                }

                foreach (var (prefix, entries) in tables) scopes.Add(new Scope(prefix, entries));
            }
        }

        // The longest scope prefix wins, so ordering them once here is what makes resolution a first match.
        scopes.Sort(static (a, b) => b.Prefix.Length.CompareTo(a.Prefix.Length));
        return new ImportMap(imports, scopes);
    }

    /// <summary>
    /// The URL <paramref name="specifier"/> maps to, or <see langword="null"/> when the map says nothing
    /// about it or blocks it: https://html.spec.whatwg.org/multipage/webappapis.html#resolve-a-module-specifier.
    /// </summary>
    /// <param name="specifier">The specifier as written in the importing module.</param>
    /// <param name="url">The URL that the specifier is, or <see langword="null"/> for a bare name.</param>
    /// <param name="referrer">The base URL of the importing script or module, which selects the scope.</param>
    /// <param name="blocked">Why the import has to fail, when the map blocks it.</param>
    internal string? Resolve(string specifier, UrlRecord? url, string referrer, out string? blocked)
    {
        var name = url?.Serialize() ?? specifier;

        foreach (var scope in _scopes)
        {
            var applies = scope.Prefix.EndsWith('/')
                ? referrer.StartsWith(scope.Prefix, StringComparison.Ordinal)
                : string.Equals(referrer, scope.Prefix, StringComparison.Ordinal);
            if (!applies) continue;

            var scoped = Match(scope.Entries, name, url, out blocked);
            if (scoped is not null || blocked is not null) return scoped;
        }

        return Match(_imports, name, url, out blocked);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/webappapis.html#resolving-an-imports-match</summary>
    private static string? Match(List<Entry> entries, string name, UrlRecord? url, out string? blocked)
    {
        blocked = null;

        foreach (var (key, address) in entries)
        {
            var exact = string.Equals(key, name, StringComparison.Ordinal);

            // A URL such as "data:text/javascript,1" is no path, so no prefix applies to it.
            if (!exact && (!key.EndsWith('/') || !name.StartsWith(key, StringComparison.Ordinal) || url is { IsSpecial: false }))
            {
                continue;
            }

            if (address is null)
            {
                blocked = "The import map has no usable address for '" + key + "'";
                return null;
            }

            if (exact) return address;

            var resolved = PageUrl.Resolve(name[key.Length..], address);
            if (resolved is not null && resolved.StartsWith(address, StringComparison.Ordinal)) return resolved;

            blocked = "The specifier leaves the address that the import map has for '" + key + "'";
            return null;
        }

        return null;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/webappapis.html#sorting-and-normalizing-a-module-specifier-map</summary>
    private static List<Entry> ReadTable(JsonElement table, string baseUrl, string where, List<string> problems)
    {
        if (table.ValueKind != JsonValueKind.Object)
        {
            problems.Add("the import map's '" + where + "' is not an object");
            return [];
        }

        var addresses = new Dictionary<string, string?>(StringComparer.Ordinal);

        foreach (var property in table.EnumerateObject())
        {
            var key = property.Name;

            if (key.Length == 0)
            {
                problems.Add("the import map's '" + where + "' has an entry with an empty name");
                continue;
            }

            string? address = null;

            if (property.Value.ValueKind != JsonValueKind.String)
            {
                problems.Add("the import map entry '" + where + "." + key + "' is not a string");
            }
            else if (PageUrl.ParseSpecifier(property.Value.GetString()!, baseUrl) is not { } url)
            {
                problems.Add("the import map entry '" + where + "." + key + "' names '" + property.Value.GetString()
                    + "', which is not a URL; a relative one starts with '/', './' or '../'");
            }
            else
            {
                address = url.Serialize();

                if (key.EndsWith('/') && !address.EndsWith('/'))
                {
                    problems.Add("the import map entry '" + where + "." + key + "' ends with '/', so its address must end with one too");
                    address = null;
                }
            }

            addresses[PageUrl.ParseSpecifier(key, baseUrl)?.Serialize() ?? key] = address;
        }

        var entries = new List<Entry>(addresses.Count);
        foreach (var (key, address) in addresses) entries.Add(new Entry(key, address));

        // The longest key that matches comes first.
        entries.Sort(static (a, b) => string.CompareOrdinal(b.Key, a.Key));
        return entries;
    }

    /// <param name="Key">A URL or a bare name.</param>
    /// <param name="Address">The URL, or <see langword="null"/> when the map blocks the key.</param>
    private readonly record struct Entry(string Key, string? Address);

    private sealed record Scope(string Prefix, List<Entry> Entries);
}
