using System.Net.Http;
using System.Text;
using Jint.Browser.Dom;
using Jint.WebApi.Fetch;
using Jint.WebApi.Url.Parsing;

namespace Jint.Browser.Runtime;

/// <summary>What one document fetch produced: the markup to parse, and the response it came from.</summary>
/// <param name="Markup">
/// The markup, already decoded and — for a plain-text answer — wrapped. It is HTML or XML according to
/// <paramref name="ContentType"/>, which is why it is not called <c>Html</c>.
/// </param>
/// <param name="Url">The URL the document ends up with: the last hop of the redirect chain.</param>
/// <param name="Response">The response, for <see cref="Page.Response"/>.</param>
/// <param name="RedirectCount">The redirect count exposed by Navigation Timing, zero for a cross-origin chain.</param>
/// <param name="ContentType">
/// Which of HTML's <i>read</i> algorithms the navigate rules chose: <c>text/html</c> for markup and for the
/// <c>&lt;pre&gt;</c> a text document was wrapped in, and the response's own essence for an XML MIME type.
/// </param>
/// <param name="Timing">The document fetch's engine-free clock and timing facts.</param>
internal sealed record FetchedDocument(
    string Markup,
    string Url,
    PageResponse Response,
    int RedirectCount,
    string ContentType,
    FetchResourceTiming Timing);

/// <summary>
/// A navigation's document fetch: Jint's own engine-free fetch pipeline, driven by the page rather than by
/// a script.
/// </summary>
/// <remarks>
/// <para>
/// <b>It runs off the page loop, on whichever thread awaits it.</b> That is the whole reason it goes through
/// <c>FetchTransport</c> — the layer built to hold no engine state — rather than through a <c>fetch()</c>
/// call inside the outgoing document: the page's thread goes on pumping timers, answering requests and
/// obeying a close while the response is on its way, and the engine the new document will run in does not
/// exist yet.
/// </para>
/// <para>
/// <b>The policy is the context's, and it is re-checked per hop.</b> A redirect is followed here rather than
/// by <see cref="HttpClient"/> precisely so that <c>BrowserContextOptions.UrlFilter</c> and the scheme list
/// see every hop; a server answering <c>302 Location: http://169.254.169.254/</c> is refused at the second
/// hop and not at the socket. The first hop's filter is run by the caller, because the transport
/// deliberately does not run it twice.
/// </para>
/// <para>
/// <b>What a document may be.</b> <c>text/html</c> is parsed as markup; an
/// <a href="https://mimesniff.spec.whatwg.org/#xml-mime-type">XML MIME type</a> is
/// <a href="https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-xml">read with the XML
/// parser</a> and becomes a real XML document, whose scripts do not run; JSON, JavaScript,
/// <c>text/plain</c>, <c>text/css</c> and <c>text/vtt</c> use HTML's text document — a <c>&lt;pre&gt;</c>
/// holding the text, which is what makes <c>document.body.textContent</c> the file. Anything else is refused with a
/// <see cref="NavigationFailedException"/> naming the type, because a page showing a PDF or an image as if
/// it were markup would be worse than a page saying it cannot.
/// </para>
/// </remarks>
internal static class DocumentFetch
{
#pragma warning disable JINT0002 // The observation types are the engine's preview network seam; a document fetch is a host fetch.
    internal static async Task<FetchedDocument> LoadAsync(
        PageNetwork network,
        HttpClient client,
        DocumentRequest request,
        PageNetworkRecorder? recorder,
        string loaderId,
        CancellationToken cancellationToken,
        TimeProvider? clock = null)
    {
        // The document's own request is addressed by the loaderId, which is what Chrome does and what every
        // client reads as "this request is the navigation": Puppeteer decides a request is a navigation by
        // comparing exactly those two strings.
        var observation = recorder?.Observe(RequestInitiator.Document, PageRequestKind.Document, loaderId);
        var timing = new FetchResourceTiming(clock ?? TimeProvider.System, 0, request.Url.Serialize(excludeFragment: true),
            "navigation", request.Url.SerializeOrigin(), JsRequest.CredentialsInclude);

        var headers = new List<HeaderEntry>();
        if (request.ContentType is { } contentType)
        {
            headers.Add(new HeaderEntry("content-type", contentType));
        }

        var snapshot = new FetchRequestSnapshot
        {
            Method = request.Method,
            Url = request.Url,
            Headers = headers,
            Body = request.Body,
            BodyContent = null,
            Redirect = "follow",

            // A top-level navigation always carries its cookies: it is the document's own request, and the
            // same-origin rule exists for a subresource asking on someone else's behalf.
            Credentials = JsRequest.CredentialsInclude,
            Referrer = request.Referrer,
            ReferrerPolicy = ReferrerPolicy.StrictOriginWhenCrossOrigin,
            ResourceTiming = timing,
        };

        var policy = new FetchPolicy
        {
            HttpCache = network.HttpCache,
            IsNavigation = true,
            AllowedSchemes = ["https", "http"],
            UrlFilter = network.UrlFilter,
            BlockBadPorts = request.BlockBadPorts,
            MaxResponseBytes = request.MaxResponseBytes,
            MaxRedirects = request.MaxRedirects,
            Origin = request.Origin,
            SameOriginReference = request.Origin,
            CookieJar = network.CookieJar,
            UserAgent = request.UserAgent,
        };

        try
        {
            using var exchange = await FetchTransport
                .SendForStreamAsync(client, snapshot, policy, cancellationToken, observation)
                .ConfigureAwait(false);

            var response = exchange.Response;
            var headerList = Collect(response);

            // The debt every SendForStreamAsync caller owes its observer; see FetchObservation.FinalResponse.
            observation?.FinalResponse(exchange, ToFetchHeaders(headerList));

            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#attempt-to-populate-the-history-entry's-document
            var isDownload = SubresourceFetch.IsAttachment(response);
            if (isDownload || IsNoContent((int) response.StatusCode))
            {
                observation?.Completed(0);
                timing.Complete(0);
                var answered = exchange.Url.Serialize(excludeFragment: true);
                throw new NavigationFailedException(answered, isDownload
                    ? "'" + answered + "' is a download, and this version has nowhere to save it; the page stays where it is."
                    : "'" + answered + "' answered " + ((int) response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + ", which carries no document; the page stays where it is.")
                {
                    KeepsDocument = true,
                    IsDownload = isDownload,
                };
            }

            var bytes = await ReadBoundedAsync(response, request.MaxResponseBytes, cancellationToken).ConfigureAwait(false);

            // The body half of the debt FetchObservation.FinalResponse names: this method reads the bytes
            // itself, so it is the only place the observer can be handed them.
            observation?.Data(bytes);
            observation?.Completed(bytes.Length);
            timing.Complete(bytes.Length);

            var url = exchange.Url.Serialize(excludeFragment: true);
            var pageResponse = new PageResponse(
                url,
                (int) response.StatusCode,
                response.ReasonPhrase ?? "",
                headerList,
                exchange.Redirected);

            var document = Decode(bytes, pageResponse, url);
            return new FetchedDocument(document.Text, url, pageResponse,
                exchange.HasCrossOriginRedirect ? 0 : exchange.RedirectCount,
                document.ContentType, timing);
        }
        catch (OperationCanceledException)
        {
            observation?.Failed("The navigation was cancelled.", null);
            throw;
        }
        catch (NavigationFailedException failure) when (failure.KeepsDocument)
        {
            // The request itself has succeeded.
            throw;
        }
        catch (NavigationFailedException failure)
        {
            observation?.Failed(failure.Message, failure);
            throw;
        }
        catch (Exception exception)
        {
            observation?.Failed(exception.Message, exception);
            throw new NavigationFailedException(
                request.Url.Serialize(),
                "Navigation to '" + request.Url.Serialize() + "' failed: " + exception.Message,
                exception);
        }
    }
#pragma warning restore JINT0002

    /// <summary>Whether an answer with this status leaves the document that is shown in place, whatever comes with it.</summary>
    internal static bool IsNoContent(int status) => status is 204 or 205;

    /// <summary>
    /// Reads the body, refusing one that grows past the cap rather than buffering it and then complaining.
    /// </summary>
    private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, long maxBytes, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is { } declared && declared > maxBytes)
        {
            throw new NavigationFailedException(
                "",
                "The document is " + declared.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " bytes, which is more than the " + maxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " a page may load.");
        }

#pragma warning disable CA2007 // The await is on a stream this method owns; there is no context to capture.
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
#pragma warning restore CA2007

        var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];

        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > maxBytes)
            {
                throw new NavigationFailedException(
                    "",
                    "The document exceeded the " + maxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + " bytes a page may load.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate — what kind of document the
    /// response's <c>Content-Type</c> asks for, and the encoding to read it in.
    /// </summary>
    private static (string Text, string ContentType) Decode(byte[] bytes, PageResponse response, string url)
        => Decode(bytes, response.Header("content-type"), url);

    internal static (string Text, string ContentType) Decode(byte[] bytes, string? declared, string url)
    {
        var mime = declared is null ? null : MimeType.Parse(declared);
        var essence = mime?.Essence;

        var encoding = EncodingFor(mime, bytes);
        var text = Read(bytes, encoding);

        if (essence is null)
        {
            // No Content-Type at all. Browsers sniff; the one distinction that matters here is markup versus
            // text, and a body whose first non-space character opens a tag is markup.
            essence = LooksLikeMarkup(text) ? DomContentType.Html : "text/plain";
        }

        if (string.Equals(essence, DomContentType.Html, StringComparison.OrdinalIgnoreCase))
        {
            return (text, DomContentType.Html);
        }

        // https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-xml — an XML MIME type is read
        // with the XML parser, which is a real XML document and not markup wrapped in an HTML skeleton. The
        // decoded text and MIME essence go to ParserDriver's native XML path. XmlDocumentParser builds a
        // DocumentKind.Xml document; Browser retains the essence as its `contentType`, which createElement
        // uses to decide whether an XHTML document's elements are in the HTML namespace. XML navigation
        // does not execute scripts because it has no HTML session host-request sequence. DOMParser is
        // separately inert for both HTML and XML, as recorded in Dom/divergences.md.
        if (DomContentType.IsXml(essence))
        {
            return (text, essence);
        }

        // https://html.spec.whatwg.org/multipage/browsing-the-web.html#loading-a-document
        // https://mimesniff.spec.whatwg.org/#json-mime-type
        // MIME essences are already lowercased. These types are text documents, not markup or scripts.
        if (essence is "text/plain" or "text/css" or "text/vtt" or "application/json" or "text/json"
            || essence.EndsWith("+json", StringComparison.Ordinal)
            || JavaScriptMime.IsJavaScript(essence))
        {
            // The wrapper *is* the document HTML's read text asked for, so what is parsed from here is HTML
            // whatever the response said it was.
            return (PlainTextDocument(text), DomContentType.Html);
        }

        throw new NavigationFailedException(
            url,
            "Navigation to '" + url + "' produced a '" + essence + "' response, and a page can render only "
            + "HTML, XML and text documents (plain text, JSON, JavaScript, CSS and WebVTT) in this version. "
            + "Fetch it with fetch() or XMLHttpRequest instead.");
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-text — the text inside a
    /// <c>&lt;pre&gt;</c>, so that <c>document.body.textContent</c> is the file and the DOM is a real one.
    /// </summary>
    private static string PlainTextDocument(string text)
    {
        var escaped = text
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

        // Text documents use no-quirks mode. The synthetic newline is the one the HTML parser discards
        // after <pre>, so a leading newline in the response remains part of the document's text.
        return "<!doctype html><html><head></head><body><pre>\n" + escaped + "</pre></body></html>";
    }

    private static bool LooksLikeMarkup(string text)
    {
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                continue;
            }

            return c == '<';
        }

        return false;
    }

    /// <summary>
    /// The encoding: the <c>charset</c> parameter, then a byte-order mark, then UTF-8 — which is what the
    /// encoding sniffing algorithm reduces to for a document the network answered with a type.
    /// </summary>
    private static Encoding EncodingFor(MimeType? mime, byte[] bytes)
    {
        if (mime?.GetParameter("charset") is { Length: > 0 } charset)
        {
            try
            {
                return Encoding.GetEncoding(charset);
            }
            catch (ArgumentException)
            {
                // An unknown label is ignored and the sniffing goes on, which is what the standard says.
            }
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8;
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode;
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode;
        }

        return Encoding.UTF8;
    }

    private static string Read(byte[] bytes, Encoding encoding)
    {
        var text = encoding.GetString(bytes);

        // A UTF-8 BOM decodes to U+FEFF, which would become a text node before <html> and push the parser
        // into a shape no page intends.
        return text.Length != 0 && text[0] == '﻿' ? text[1..] : text;
    }

    private static List<PageHeader> Collect(HttpResponseMessage response)
    {
        var headers = new List<PageHeader>();
        Collect(headers, response.Headers);
        Collect(headers, response.Content.Headers);
        return headers;
    }

    private static void Collect(List<PageHeader> headers, System.Net.Http.Headers.HttpHeaders source)
    {
        foreach (var header in source.NonValidated)
        {
            foreach (var value in header.Value)
            {
                headers.Add(new PageHeader(HeaderList.Lowercase(header.Key), value));
            }
        }
    }

#pragma warning disable JINT0002 // The observation types are the engine's preview network seam.
    private static FetchHeader[] ToFetchHeaders(List<PageHeader> headers)
    {
        var converted = new FetchHeader[headers.Count];
        for (var i = 0; i < headers.Count; i++)
        {
            converted[i] = new FetchHeader(headers[i].Name, headers[i].Value);
        }

        return converted;
    }
#pragma warning restore JINT0002
}

/// <summary>One document fetch, as the navigator describes it.</summary>
/// <param name="Url">The URL to ask for.</param>
/// <param name="Method">The HTTP method — <c>GET</c>, or a form's <c>POST</c>.</param>
/// <param name="Body">The request body, for a form submission.</param>
/// <param name="ContentType">The body's <c>Content-Type</c>, when there is a body.</param>
/// <param name="Referrer">The document this navigation started from, or <see langword="null"/>.</param>
/// <param name="Origin">The origin the request reports, or <see langword="null"/> for an opaque one.</param>
/// <param name="MaxResponseBytes">The ceiling on the document's size.</param>
/// <param name="MaxRedirects">How many hops the chain may follow.</param>
/// <param name="BlockBadPorts">The page engine's <c>Options.WebApi.Fetch.BlockBadPorts</c>.</param>
/// <param name="UserAgent">The user agent the page reports, which its own request carries too.</param>
internal sealed record DocumentRequest(
    UrlRecord Url,
    string Method,
    ReadOnlyMemory<byte>? Body,
    string? ContentType,
    UrlRecord? Referrer,
    UrlRecord? Origin,
    long MaxResponseBytes,
    int MaxRedirects,
    bool BlockBadPorts,
    string UserAgent);
