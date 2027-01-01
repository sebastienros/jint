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
    private static bool Matches(ReadOnlySpan<byte> bytes, ReadOnlySpan<char> metadata)
    {
        // The metadata is as long as the script likes, so it is walked where it is, twice, and nothing of it is kept.
        var strongest = 0;
        var rest = metadata;
        while (TryReadHash(ref rest, out var strength, out _))
        {
            strongest = Math.Max(strongest, strength);
        }

        if (strongest == 0)
        {
            return true;
        }

        Span<byte> hash = stackalloc byte[SHA512.HashSizeInBytes];
        var length = strongest switch
        {
            1 => SHA256.HashData(bytes, hash),
            2 => SHA384.HashData(bytes, hash),
            _ => SHA512.HashData(bytes, hash),
        };

        // 88 characters is the base64 of the longest hash, which the buffer therefore always holds.
        Span<char> base64 = stackalloc char[88];
        Convert.TryToBase64Chars(hash.Slice(0, length), base64, out var written);
        var digest = base64.Slice(0, written).TrimEnd('=');

        rest = metadata;
        while (TryReadHash(ref rest, out var strength, out var value))
        {
            if (strength == strongest && IsDigest(value, digest))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Takes the next hash expression off <paramref name="rest"/>, as the <see cref="Strength"/> of its algorithm and
    /// its value, which is empty when there is none; <see langword="false"/> at the end.
    /// </summary>
    private static bool TryReadHash(ref ReadOnlySpan<char> rest, out int strength, out ReadOnlySpan<char> value)
    {
        rest = rest.TrimStart(DataUrl.AsciiWhitespace);
        if (rest.IsEmpty)
        {
            strength = 0;
            value = default;
            return false;
        }

        var end = rest.IndexOfAny(DataUrl.AsciiWhitespace);
        var item = end < 0 ? rest : rest.Slice(0, end);
        rest = rest.Slice(item.Length);

        // Options after '?' are read and dropped.
        var options = item.IndexOf('?');
        var expression = options < 0 ? item : item.Slice(0, options);

        // Everything after the first '-' is the value: the standard splits on every one, which would cut a base64url
        // digest, which browsers and web-platform-tests accept.
        var dash = expression.IndexOf('-');
        strength = Strength(dash < 0 ? expression : expression.Slice(0, dash));
        value = dash < 0 ? default : expression.Slice(dash + 1);
        return true;
    }

    /// <summary>
    /// Whether a value of the metadata is <paramref name="digest"/>, which is base64 without padding. The value may be
    /// base64url and may be padded, and is compared case-sensitively.
    /// </summary>
    private static bool IsDigest(ReadOnlySpan<char> value, ReadOnlySpan<char> digest)
    {
        value = value.TrimEnd('=');
        if (value.Length != digest.Length)
        {
            return false;
        }

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i] switch
            {
                '-' => '+',
                '_' => '/',
                var other => other,
            };

            if (c != digest[i])
            {
                return false;
            }
        }

        return true;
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
