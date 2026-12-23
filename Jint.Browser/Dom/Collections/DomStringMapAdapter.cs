using System.Collections;
using Jint.HtmlParser;

namespace Jint.Browser.Dom.Collections;

/// <summary>
/// Adapts an element's <c>data-*</c> attributes to HTML's <c>DOMStringMap</c> naming algorithms.
/// </summary>
internal sealed class DomStringMapAdapter : IEnumerable<KeyValuePair<string, string>>
{
    private const string Prefix = "data-";
    private const string Member = "DOMStringMap";

    private readonly DomRealm _realm;
    private readonly Element _element;
    internal DomNamedMapObject? Wrapper;

    internal DomStringMapAdapter(DomRealm realm, Element element)
    {
        _realm = realm;
        _element = element;
    }

    public string? this[string name]
    {
        get
        {
            // Single pass over `name` checks HTML's hyphen-lowercase exclusion and counts ASCII uppercase
            // characters so reads never allocate a `"data-" + ...` string on the heap.
            var uppercaseCount = 0;
            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (c == '-' && i + 1 < name.Length && IsAsciiLowercase(name[i + 1]))
                {
                    return null;
                }

                if (IsAsciiUppercase(c))
                {
                    uppercaseCount++;
                }
            }

            // "data-" and hyphenated lowercase ASCII expansions are always valid attribute characters, so
            // ToAttributeName(name) is a valid attribute local name iff `name` itself contains no forbidden
            // attribute characters.
            if (name.Length > 0 && !DomNames.IsValidAttributeLocalName(name.AsSpan()))
            {
                return null;
            }

            var attributes = _element.AttributeSpan;
            if (attributes.IsEmpty)
            {
                return null;
            }

            // https://html.spec.whatwg.org/multipage/dom.html#concept-domstringmap-pairs
            var targetLength = Prefix.Length + name.Length + uppercaseCount;
            if (uppercaseCount == 0)
            {
                var suffix = name.AsSpan();
                foreach (var attribute in attributes)
                {
                    var attributeName = attribute.Name;
                    if (attribute.NamespaceUri is null
                        && attributeName.Length == targetLength
                        && attributeName.StartsWith(Prefix, StringComparison.Ordinal)
                        && attributeName.AsSpan(Prefix.Length).SequenceEqual(suffix))
                    {
                        return attribute.Value;
                    }
                }

                return null;
            }

            Span<char> buffer = targetLength <= 128 ? stackalloc char[targetLength] : new char[targetLength];
            Prefix.AsSpan().CopyTo(buffer);
            var write = Prefix.Length;
            foreach (var character in name)
            {
                if (IsAsciiUppercase(character))
                {
                    buffer[write++] = '-';
                    buffer[write++] = (char) (character + ('a' - 'A'));
                }
                else
                {
                    buffer[write++] = character;
                }
            }

            ReadOnlySpan<char> target = buffer;
            foreach (var attribute in attributes)
            {
                if (attribute.NamespaceUri is null && attribute.Name.AsSpan().SequenceEqual(target))
                {
                    return attribute.Value;
                }
            }

            return null;
        }
        set
        {
            // https://html.spec.whatwg.org/multipage/dom.html#dom-domstringmap-setitem
            if (ContainsDashLowercase(name))
            {
                DomFailures.Refuse(
                    _realm,
                    Member,
                    Jint.WebApi.DomException.DomExceptionNames.Syntax,
                    "the property name '" + name + "' contains a hyphen followed by a lowercase ASCII letter.");
            }

            var attributeName = ToAttributeName(name);
            if (!DomNames.IsValidAttributeLocalName(attributeName))
            {
                DomFailures.Refuse(
                    _realm,
                    Member,
                    Jint.WebApi.DomException.DomExceptionNames.InvalidCharacter,
                    "the property name '" + name + "' does not produce a valid attribute name.");
            }

            DomFailures.PrepareMutation(_realm, _element);
            _element.SetAttribute(attributeName, value ?? "");
            DomFailures.CompleteMutation(_realm, _element);
        }
    }

    public void Remove(string name)
    {
        // https://html.spec.whatwg.org/multipage/dom.html#dom-domstringmap-removeitem
        var attributeName = ToAttributeName(name);
        DomFailures.PrepareMutation(_realm, _element);
        _element.RemoveAttribute(attributeName);
        DomFailures.CompleteMutation(_realm, _element);
    }

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator()
    {
        // https://html.spec.whatwg.org/multipage/dom.html#concept-domstringmap-pairs
        foreach (var attribute in _element.Attributes)
        {
            if (attribute.NamespaceUri is not null
                || !attribute.Name.StartsWith(Prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var suffix = attribute.Name.AsSpan(Prefix.Length);
            if (ContainsAsciiUppercase(suffix))
            {
                continue;
            }

            yield return new KeyValuePair<string, string>(ToPropertyName(suffix), attribute.Value);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static string ToAttributeName(string name)
    {
        var uppercaseCount = 0;
        foreach (var character in name)
        {
            if (IsAsciiUppercase(character))
            {
                uppercaseCount++;
            }
        }

        return string.Create(Prefix.Length + name.Length + uppercaseCount, name, static (result, source) =>
        {
            Prefix.AsSpan().CopyTo(result);
            var write = Prefix.Length;
            foreach (var character in source)
            {
                if (IsAsciiUppercase(character))
                {
                    result[write++] = '-';
                    result[write++] = (char) (character + ('a' - 'A'));
                }
                else
                {
                    result[write++] = character;
                }
            }
        });
    }

    private static string ToPropertyName(ReadOnlySpan<char> name)
    {
        var removedHyphens = 0;
        for (var i = 0; i + 1 < name.Length; i++)
        {
            if (name[i] == '-' && IsAsciiLowercase(name[i + 1]))
            {
                removedHyphens++;
                i++;
            }
        }

        return string.Create(name.Length - removedHyphens, name.ToString(), static (result, source) =>
        {
            var write = 0;
            for (var read = 0; read < source.Length; read++)
            {
                var character = source[read];
                if (character == '-' && read + 1 < source.Length && IsAsciiLowercase(source[read + 1]))
                {
                    result[write++] = (char) (source[++read] - ('a' - 'A'));
                }
                else
                {
                    result[write++] = character;
                }
            }
        });
    }

    private static bool ContainsDashLowercase(string name)
    {
        for (var i = 0; i + 1 < name.Length; i++)
        {
            if (name[i] == '-' && IsAsciiLowercase(name[i + 1]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsAsciiUppercase(ReadOnlySpan<char> value)
    {
        foreach (var character in value)
        {
            if (IsAsciiUppercase(character))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAsciiUppercase(char value) => value is >= 'A' and <= 'Z';

    private static bool IsAsciiLowercase(char value) => value is >= 'a' and <= 'z';
}
