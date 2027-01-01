#if NET8_0_OR_GREATER
using System.Security.Cryptography;
using System.Text;
using Jint.WebApi.Url.Parsing;

namespace Jint.WebApi.Fetch;

/// <summary>
/// The check main fetch makes for a request with integrity metadata, https://fetch.spec.whatwg.org/#concept-main-fetch,
/// with "do bytes match metadataList?" of https://w3c.github.io/webappsec-subresource-integrity/. It reads no engine
/// state: the transport asks it off the engine thread, and <c>FetchOperation</c> on it for <c>data:</c> and <c>blob:</c>.
/// </summary>
internal static class SubresourceIntegrity
{
    /// <summary>
    /// The network error the fetch ends in, or <see langword="null"/> when the response may be handed over, which it
    /// always may when <paramref name="metadata"/> is empty.
    /// </summary>
    /// <param name="metadata">The request's integrity metadata.</param>
    /// <param name="body">
    /// The whole body, or <see langword="null"/> for a response without one (a null body status, <c>HEAD</c>, an opaque
    /// response), which fails whatever the metadata says.
    /// </param>
    /// <param name="url">The URL of the response, for the host's copy of the message.</param>
    internal static FetchFailureException? Check(string metadata, ReadOnlyMemory<byte>? body, UrlRecord url)
    {
        if (metadata.Length == 0)
        {
            return null;
        }

        if (body is not { } bytes)
        {
            return Failure("has no body, so it cannot match");
        }

        return Matches(bytes.Span, metadata) ? null : Failure("does not match");

        FetchFailureException Failure(string what)
        {
            // A data: URL is the whole of the content, so it is not repeated.
            var name = string.Equals(url.Scheme, "data", StringComparison.Ordinal) ? "a data: URL" : "'" + url.Serialize(excludeFragment: true) + "'";
            return new FetchFailureException(FetchFailureKind.Integrity, $"The response from {name} {what} the request's integrity metadata.");
        }
    }

    /// <summary>
    /// https://w3c.github.io/webappsec-subresource-integrity/#does-response-match-metadatalist, with "parse metadata"
    /// and "get the strongest metadata from set": metadata without a hash of a known algorithm lets everything through,
    /// and otherwise only the strongest algorithm given counts, whose hashes are alternatives.
    /// </summary>
    private static bool Matches(ReadOnlySpan<byte> bytes, string metadata)
    {
        var strongest = 0;
        var expected = new List<string>();
        foreach (var item in metadata.Split(DataUrl.AsciiWhitespace, StringSplitOptions.RemoveEmptyEntries))
        {
            // Options after '?' are read and dropped.
            var end = item.IndexOf('?');
            var expression = end < 0 ? item : item.Substring(0, end);
            var dash = expression.IndexOf('-');
            var strength = Strength(dash < 0 ? expression : expression.AsSpan(0, dash));
            if (strength == 0 || strength < strongest)
            {
                continue;
            }

            if (strength > strongest)
            {
                strongest = strength;
                expected.Clear();
            }

            // Everything after the first '-': the standard splits on every one, which would cut a base64url digest,
            // which browsers and web-platform-tests accept, with or without its padding.
            expected.Add(dash < 0 ? "" : expression.Substring(dash + 1).Replace('-', '+').Replace('_', '/').TrimEnd('='));
        }

        if (strongest == 0)
        {
            return true;
        }

        var digest = strongest switch
        {
            1 => SHA256.HashData(bytes),
            2 => SHA384.HashData(bytes),
            _ => SHA512.HashData(bytes),
        };

        // Compared case-sensitively, as a List of strings compares.
        return expected.Contains(Convert.ToBase64String(digest).TrimEnd('='));
    }

    /// <summary>
    /// The place of an algorithm in the "valid SRI hash algorithm token set", weakest first, or zero for one that is
    /// not in it.
    /// </summary>
    private static int Strength(ReadOnlySpan<char> algorithm)
    {
        if (Ascii.EqualsIgnoreCase(algorithm, "sha256"))
        {
            return 1;
        }

        if (Ascii.EqualsIgnoreCase(algorithm, "sha384"))
        {
            return 2;
        }

        return Ascii.EqualsIgnoreCase(algorithm, "sha512") ? 3 : 0;
    }
}
#endif
