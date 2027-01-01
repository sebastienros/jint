using System.Buffers;
using System.Net.Http;
using System.Text;
using Jint.WebApi.Fetch;
using Jint.WebApi.Url.Parsing;

namespace Jint.Browser.Runtime;

/// <summary>What one subresource fetch produced: the bytes, what they claim to be, and where they came from.</summary>
/// <param name="Bytes">The body, exactly as it arrived.</param>
/// <param name="ContentType">The response's <c>Content-Type</c>, or <see langword="null"/> when it had none.</param>
/// <param name="Url">The URL the resource ended up at, serialized without its fragment.</param>
/// <param name="Fragment">The last hop's fragment: null when absent, empty when an explicit trailing <c>#</c>.</param>
/// <param name="Status">The status of the final response.</param>
/// <param name="LastModified">The final response's resource timestamp, when its header is valid.</param>
/// <param name="DefaultStyle">The final response's preferred stylesheet set name, when supplied.</param>
/// <param name="IsDownload">Whether a frame got a download, whose body is not read.</param>
internal sealed record FetchedSubresource(byte[] Bytes, string? ContentType, string Url, string? Fragment, int Status,
    DateTimeOffset? LastModified = null, string? DefaultStyle = null, bool IsDownload = false)
{
    /// <summary>
    /// The body decoded as text, with the charset the response declared, then the caller's hint, then UTF-8.
    /// </summary>
    /// <remarks>
    /// https://html.spec.whatwg.org/multipage/scripting.html#fetch-a-classic-script — a classic script is
    /// decoded with the response's charset, falling back to the element's <c>charset</c> attribute and then
    /// to the document's encoding. A leading byte-order mark is dropped whatever said so, because it is a
    /// mark and not content.
    /// </remarks>
    internal string Text(string? fallbackCharset = null)
    {
        var declared = ContentType is null ? null : MimeType.Parse(ContentType)?.GetParameter("charset");
        var encoding = Resolve(declared) ?? Resolve(fallbackCharset) ?? Encoding.UTF8;
        return DecodedBodies.GetOrDecode(Bytes, encoding.WebName, encoding, static (bytes, encoding) =>
        {
            var text = encoding.GetString(bytes);
            return (text.Length != 0 && text[0] == '\ufeff' ? text[1..] : text, encoding.WebName);
        }).Text;
    }

    private static Encoding? Resolve(string? label)
    {
        if (string.IsNullOrEmpty(label))
        {
            return null;
        }

        try
        {
            return Encoding.GetEncoding(label);
        }
        catch (ArgumentException)
        {
            // An unknown label is ignored and the next candidate is tried, which is what the standard says.
            return null;
        }
    }
}

/// <summary>One subresource fetch, as the thing that wants the bytes describes it.</summary>
/// <param name="Url">The absolute URL to ask for.</param>
/// <param name="Referrer">The document the reference was found in, or <see langword="null"/>.</param>
/// <param name="Origin">
/// The document URL, kept for its origin alone, or <see langword="null"/> for an opaque one.
/// </param>
/// <param name="MaxResponseBytes">The ceiling on the body.</param>
/// <param name="MaxRedirects">How many hops the chain may follow.</param>
/// <param name="Initiator">What the page's network log should call this request.</param>
/// <param name="UserAgent">The user agent the page reports, which every resource it asks for carries.</param>
/// <param name="BlockBadPorts">The page engine's <c>Options.WebApi.Fetch.BlockBadPorts</c>.</param>
/// <param name="Kind">What the resource is for, which is what a protocol client filters requests on.</param>
/// <param name="Timing">The engine-free recorder for the requesting document's performance timeline.</param>
/// <param name="EnforceCors">
/// Whether the load is a CORS-mode fetch held to the CORS check when it leaves <paramref name="Origin"/>, as a
/// module script's is - https://html.spec.whatwg.org/multipage/webappapis.html#fetch-a-single-module-script.
/// </param>
internal sealed record SubresourceRequest(
    UrlRecord Url,
    UrlRecord? Referrer,
    UrlRecord? Origin,
    long MaxResponseBytes,
    int MaxRedirects,
    RequestInitiator Initiator,
    string UserAgent,
    bool BlockBadPorts,
    PageRequestKind Kind = PageRequestKind.Other,
    FetchResourceTiming? Timing = null,
    bool EnforceCors = false);

/// <summary>Raised when a subresource could not be obtained, with the sentence a page error should carry.</summary>
internal sealed class SubresourceFetchException : Exception
{
    internal SubresourceFetchException(string url, string message, Exception? inner = null)
        : base(message, inner)
    {
        Url = url;
    }

    /// <summary>The URL that could not be loaded.</summary>
    internal string Url { get; }
}

/// <summary>
/// A subresource load — a script, a stylesheet — over the same engine-free pipeline a navigation uses.
/// </summary>
/// <remarks>
/// <para>
/// <b>It is <see cref="DocumentFetch"/>'s sibling and shares everything but the rules.</b> Same transport,
/// same per-hop policy re-check, same cookie jar, same observation; what differs is that a subresource is
/// fetched on someone else's behalf, so its credentials mode is <c>same-origin</c> rather than the
/// <c>include</c> a top-level navigation gets, and a status the server calls an error is a failure rather
/// than a document to show, except in a frame.
/// </para>
/// <para>
/// <b>It runs off the page loop, on whichever thread awaits it</b> — which is what lets the parser driver
/// pump timers and tasks while a parser-blocking <c>&lt;script src&gt;</c> is on its way.
/// </para>
/// </remarks>
internal static class SubresourceFetch
{
#pragma warning disable JINT0002 // The observation types are the engine's preview network seam; a subresource is a host fetch.
    internal static async Task<FetchedSubresource> LoadAsync(
        PageNetwork network,
        HttpClient client,
        SubresourceRequest request,
        PageNetworkRecorder? recorder,
        CancellationToken cancellationToken)
    {
        var url = request.Url.Serialize();

        // The first hop's filter is run here rather than in the transport, which deliberately does not run it
        // twice: a host filter being called once per request is observable to the host.
        var uri = PageUrl.ToUri(request.Url);
        if (uri is null || !network.UrlFilter(uri))
        {
            recorder?.RecordNotFetched(url, request.Initiator, request.Kind, "the browser context's URL filter refused it");
            throw new SubresourceFetchException(url, "'" + url + "' was refused by the browser context's URL filter.");
        }

        // The transport refuses the port as well, but only after the log could have learned of the load.
        if (PortRefusal(request.Url, request.BlockBadPorts) is { } refusal)
        {
            recorder?.RecordNotFetched(url, request.Initiator, request.Kind, refusal.Message, refusal);
            request.Timing?.Complete(0, failed: true);
            throw new SubresourceFetchException(url, "'" + url + "' could not be loaded: " + refusal.Message, refusal);
        }

        var observation = recorder?.Observe(request.Initiator, request.Kind);

        var snapshot = new FetchRequestSnapshot
        {
            Method = "GET",
            Url = request.Url,
            Headers = [],
            Body = null,
            BodyContent = null,
            Redirect = "follow",

            // https://html.spec.whatwg.org/multipage/webappapis.html#fetch-a-classic-script: a subresource is
            // asked for on the document's behalf, so it carries cookies only to its own origin unless the
            // element opted in — and `crossorigin` is accepted and ignored here, so it never does.
            Credentials = JsRequest.CredentialsSameOrigin,
            Referrer = request.Referrer,
            ReferrerPolicy = ReferrerPolicy.StrictOriginWhenCrossOrigin,
            ResourceTiming = request.Timing,
        };

        var policy = new FetchPolicy
        {
            HttpCache = network.HttpCache,
            AllowedSchemes = ["https", "http"],
            UrlFilter = network.UrlFilter,
            BlockBadPorts = request.BlockBadPorts,
            MaxResponseBytes = request.MaxResponseBytes,
            MaxRedirects = request.MaxRedirects,
            // Both are URL records the transport reads through SerializeOrigin(): one decides the Origin
            // header, the other is what a same-origin credentials mode compares a hop against. Neither
            // compares a path, which is why the document's URL is the right thing to pass.
            Origin = request.Origin,
            SameOriginReference = request.Origin,
            CookieJar = network.CookieJar,
            UserAgent = request.UserAgent,
            EnforceCors = request.EnforceCors,
        };

        try
        {
            using var exchange = await FetchTransport
                .SendForStreamAsync(client, snapshot, policy, cancellationToken, observation)
                .ConfigureAwait(false);

            // Freeze document metadata before observers or an awaited body can mutate a
            // retained response. Each header sets the preference in order; the last wins,
            // including an empty value. A comma inside a name is not a list separator.
            var response = exchange.Response;
            var defaultStyle = response.Headers.TryGetValues("Default-Style", out var styles)
                ? styles.LastOrDefault() : null;

            // The debt every SendForStreamAsync caller owes its observer; see FetchObservation.FinalResponse.
            observation?.FinalResponse(exchange);

            var isDownload = request.Kind == PageRequestKind.Frame && IsAttachment(response);
            var bytes = isDownload ? [] : await ReadBoundedAsync(response, request.MaxResponseBytes, cancellationToken).ConfigureAwait(false);

            // The body half of that same debt: a subresource reads its own bytes, so nothing else can hand
            // them to the observer.
            observation?.Data(bytes);
            observation?.Completed(bytes.Length);
            request.Timing?.Complete(bytes.Length);

            var status = (int) response.StatusCode;
            var final = exchange.Url.Serialize(excludeFragment: true);

            // A frame shows the document that came with the error:
            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#loading-a-document
            if (!response.IsSuccessStatusCode && request.Kind != PageRequestKind.Frame)
            {
                // https://html.spec.whatwg.org/multipage/webappapis.html#fetch-a-classic-script step 5: an
                // "ok" status is what makes the fetch a success; anything else is a network error to the
                // element that asked, whatever bytes came with it.
                throw new SubresourceFetchException(
                    final,
                    "'" + final + "' answered " + status.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
            }

            return new FetchedSubresource(bytes, ContentTypeOf(response), final, exchange.Url.Fragment, status,
                response.Content.Headers.LastModified, defaultStyle, isDownload);
        }
        catch (SubresourceFetchException failure)
        {
            // The body was too large, or the answer was an error. The second has ended the request above, and a second
            // end of one is ignored.
            request.Timing?.Complete(0, failed: true);
            observation?.Failed(failure.Message, failure);
            throw;
        }
        catch (OperationCanceledException)
        {
            request.Timing?.Complete(0, failed: true);
            observation?.Failed("The load was cancelled.", null);
            throw;
        }
        catch (Exception exception)
        {
            request.Timing?.Complete(0, failed: true);
            observation?.Failed(exception.Message, exception);
            throw new SubresourceFetchException(url, "'" + url + "' could not be loaded: " + exception.Message, exception);
        }
    }
#pragma warning restore JINT0002

    /// <summary>
    /// The failure of a load of the page's own whose first hop is refused for its port, or <see langword="null"/>
    /// when it is not: https://fetch.spec.whatwg.org/#port-blocking. A redirect's port is the transport's to refuse.
    /// </summary>
    internal static FetchFailureException? PortRefusal(UrlRecord url, bool blockBadPorts)
        => blockBadPorts && BadPorts.Blocks(url) ? BadPorts.Refusal(url) : null;

    // https://www.rfc-editor.org/rfc/rfc6266#section-4.1. The typed header is null when a file name in it is not well formed.
    internal static bool IsAttachment(HttpResponseMessage response)
    {
        if (!response.Content.Headers.TryGetValues("Content-Disposition", out var values)) return false;
        var value = values.First().AsSpan();
        var end = value.IndexOf(';');
        return (end < 0 ? value : value[..end]).Trim().Equals("attachment", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ContentTypeOf(HttpResponseMessage response)
        => response.Content.Headers.TryGetValues("Content-Type", out var values)
            ? string.Join(", ", values)
            : null;

    // The largest declared body allocated up front, before a byte of it has arrived.
    private const int MaxEagerBytes = 8 * 1024 * 1024;

    /// <summary>Reads the body, refusing one that grows past the cap rather than buffering it first.</summary>
    internal static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, long maxBytes, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is { } declared && declared > maxBytes)
        {
            throw new SubresourceFetchException("", "the resource is larger than the " + Describe(maxBytes) + " a page may load.");
        }

        // A body the HTTP cache served is its stored array, which every consumer of a subresource only reads.
        if (response.Content is Jint.WebApi.Fetch.HttpResponseCache.StoredBodyContent stored)
        {
            return stored.Body;
        }

#pragma warning disable CA2007 // The await is on a stream this method owns; there is no context to capture.
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
#pragma warning restore CA2007

        // Content-Length is only a capacity hint. Cap eager allocation and still read through EOF:
        // a custom transport can declare a smaller body or provide no length at all. A declared length within
        // the cap is read straight into an array of that size, the one the body ends up in.
        var declaredLength = response.Content.Headers.ContentLength;
        byte[]? exact = null;
        var filled = 0;
        if (declaredLength is > 0 and <= MaxEagerBytes && declaredLength <= maxBytes)
        {
            exact = new byte[declaredLength.Value];
            while (filled < exact.Length)
            {
                var read = await stream.ReadAsync(exact.AsMemory(filled), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return filled == exact.Length ? exact : exact.AsSpan(0, filled).ToArray();
                }

                filled += read;
            }
        }

        var chunk = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            var capacity = (int) Math.Min(declaredLength ?? 0, 64 * 1024);
            using var buffer = new MemoryStream(Math.Max(capacity, filled));
            if (exact is not null)
            {
                // The declared length is in: unless the transport sends more than it said, that is the body.
                var more = await stream.ReadAsync(chunk.AsMemory(0, 16 * 1024), cancellationToken).ConfigureAwait(false);
                if (more == 0)
                {
                    return exact;
                }

                if (exact.Length + more > maxBytes)
                {
                    throw new SubresourceFetchException("", "the resource exceeded the " + Describe(maxBytes) + " a page may load.");
                }

                buffer.Write(exact, 0, filled);
                buffer.Write(chunk, 0, more);
            }

            while (true)
            {
                var read = await stream.ReadAsync(chunk.AsMemory(0, 16 * 1024), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                if (buffer.Length + read > maxBytes)
                {
                    throw new SubresourceFetchException("", "the resource exceeded the " + Describe(maxBytes) + " a page may load.");
                }

                buffer.Write(chunk, 0, read);
            }

            // The stream owns this array; it never returns to a pool. Transfer it when exactly filled,
            // otherwise trim so consumers see neither unused capacity nor bytes from another response.
            return buffer.TryGetBuffer(out var body) && body.Count == body.Array!.Length
                ? body.Array : buffer.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk, clearArray: true);
        }
    }

    private static string Describe(long bytes)
        => bytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " bytes";
}
