using Jint.HtmlParser;
using Jint.WebApi.Url.Parsing;

namespace Jint.Browser.Dom;

/// <summary>HTML §4.10.19.7.2's IDL-exposed autofill value, without an autofill provider.</summary>
internal static class BrowserAutocomplete
{
    /// <summary>
    /// The getter of <c>autocomplete</c> on an <c>input</c>, a <c>select</c> and a <c>textarea</c>, which share the model:
    /// https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#autofill-processing-model
    /// </summary>
    internal static string Get(DomRealm realm, Element control)
    {
        var work = new DomReadWork(realm.NativeReadCheckpoint, realm.CancellationToken);
        work.Check();
        var raw = work.Attribute(control, "autocomplete");
        // Only a hidden input wears the autofill anchor mantle. A type attribute of the other two means nothing.
        var anchor = control.LocalName == "input" && work.EqualAsciiIgnoreCase(work.Attribute(control, "type"), "hidden");
        var result = Parse(raw, anchor, work);
        work.Check();
        return result;
    }

    internal static string Parse(string? raw, bool anchor, DomReadWork work)
    {
        if (raw is null) return "";
        // No valid category accepts more than five tokens. Charge every character inspected.
        var tokens = new List<string>(5);
        for (var position = 0; position < raw.Length;)
        {
            work.Step();
            if (Whitespace(raw[position])) { position++; continue; }
            var start = position++;
            while (position < raw.Length)
            {
                work.Step();
                if (Whitespace(raw[position])) break;
                position++;
            }
            if (tokens.Count == 5) return "";
            // The standard's text keeps the page's spelling of the field and the credential, and its editors call that a bug:
            // https://github.com/whatwg/html/issues/13028. Browsers answer in lower case throughout. See divergences.md.
            tokens.Add(UrlCharacters.AsciiLowercase(raw[start..position]));
        }
        if (tokens.Count == 0) return "";
        var index = tokens.Count - 1;
        var category = Category(tokens[index], work);
        if (category == FieldCategory.Invalid || tokens.Count > Maximum(category)) return "";
        if (category is FieldCategory.Off or FieldCategory.Automatic)
            return anchor ? "" : category == FieldCategory.Off ? "off" : "on";

        if (category == FieldCategory.Credential)
        {
            if (index == 0) return tokens[0];
            category = Category(tokens[--index], work);
            if (category is not (FieldCategory.Normal or FieldCategory.Contact) || index + 1 > Maximum(category)) return "";
        }
        if (index > 0)
        {
            index--;
            if (category == FieldCategory.Contact && OneOf(tokens[index], work, ContactHints))
            {
                if (index == 0) return string.Join(' ', tokens);
                index--;
            }
            if (OneOf(tokens[index], work, AddressHints))
            {
                if (index == 0) return string.Join(' ', tokens);
                index--;
            }
            if (index != 0 || !Section(tokens[index], work)) return "";
        }
        return string.Join(' ', tokens);
    }

    private static readonly string[] ContactHints = ["home", "work", "mobile", "fax", "pager"];
    private static readonly string[] AddressHints = ["shipping", "billing"];
    private static readonly string[] ContactFields = ["tel", "tel-country-code", "tel-national", "tel-area-code", "tel-local", "tel-local-prefix", "tel-local-suffix", "tel-extension", "email", "impp"];
    private static readonly string[] NormalFields = ["name", "honorific-prefix", "given-name", "additional-name", "family-name", "honorific-suffix", "nickname", "organization-title", "username", "new-password", "current-password", "one-time-code", "organization", "street-address", "address-line1", "address-line2", "address-line3", "address-level4", "address-level3", "address-level2", "address-level1", "country", "country-name", "postal-code", "cc-name", "cc-given-name", "cc-additional-name", "cc-family-name", "cc-number", "cc-exp", "cc-exp-month", "cc-exp-year", "cc-csc", "cc-type", "transaction-currency", "transaction-amount", "language", "bday", "bday-day", "bday-month", "bday-year", "sex", "url", "photo"];
    private enum FieldCategory { Invalid, Off, Automatic, Normal, Contact, Credential }
    private static FieldCategory Category(string token, DomReadWork work)
    {
        if (work.Equal(token, "off")) return FieldCategory.Off;
        if (work.Equal(token, "on")) return FieldCategory.Automatic;
        if (work.Equal(token, "webauthn")) return FieldCategory.Credential;
        if (OneOf(token, work, ContactFields)) return FieldCategory.Contact;
        return OneOf(token, work, NormalFields) ? FieldCategory.Normal : FieldCategory.Invalid;
    }
    private static int Maximum(FieldCategory category) => category switch { FieldCategory.Normal => 3, FieldCategory.Contact => 4, FieldCategory.Credential => 5, _ => 1 };
    private static bool OneOf(string token, DomReadWork work, string[] keywords)
    {
        foreach (var keyword in keywords) if (work.Equal(token, keyword)) return true;
        return false;
    }
    private static bool Section(string token, DomReadWork work) =>
        token.Length >= 8 && work.EqualSpan(token.AsSpan(0, 8), "section-");
    private static bool Whitespace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';
}
