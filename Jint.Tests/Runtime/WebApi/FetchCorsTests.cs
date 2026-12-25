#if NET8_0_OR_GREATER
#nullable enable

using System.Net;
using System.Net.Http;
using Jint.WebApi.Fetch;

namespace Jint.Tests.Runtime.WebApi;

/// <summary>
/// The CORS grammar the transport applies when <c>Options.WebApi.Fetch.EnforceCors</c> is on — the safelists,
/// the CORS check, a preflight's verdict and the CORS filter — and that a default engine is untouched by it.
/// </summary>
/// <remarks>
/// The protocol over real sockets, between two origins, is <c>Jint.Tests.Browser</c>'s <c>CorsTests</c>.
/// </remarks>
public class FetchCorsTests
{
    [TestCase("accept", "text/html", true)]
    [TestCase("accept", "a\"b", false)]
    [TestCase("accept-language", "en-US,fr;q=0.5", true)]
    [TestCase("content-language", "en!", false)]
    [TestCase("content-type", "text/plain;charset=utf-8", true)]
    [TestCase("content-type", "application/x-www-form-urlencoded", true)]
    [TestCase("content-type", "multipart/form-data; boundary=x", true)]
    [TestCase("content-type", "application/json", false)]
    [TestCase("range", "bytes=0-10", true)]
    [TestCase("range", "bytes=-10", false)]
    [TestCase("range", "bytes = 0-10", false)]
    [TestCase("x-custom", "1", false)]
    public void TheSafelistIsTheStandards(string name, string value, bool safelisted)
        => FetchCors.IsSafelistedRequestHeader(name, value).Should().Be(safelisted);

    [Test]
    public void ALongSafelistedValueIsUnsafe()
        => FetchCors.IsSafelistedRequestHeader("accept", new string('a', 129)).Should().BeFalse();

    [Test]
    public void UnsafeNamesAreSortedLowercasedAndDistinct()
    {
        var names = FetchCors.UnsafeRequestHeaderNames(
        [
            new HeaderEntry("x-b", "1"),
            new HeaderEntry("accept", "*/*"),
            new HeaderEntry("x-a", "1"),
            new HeaderEntry("x-b", "2"),
            new HeaderEntry("content-type", "application/json"),
        ]);

        names.Should().Equal("content-type", "x-a", "x-b");
    }

    [Test]
    public void SafelistedValuesOverTheTotalBudgetAreAllUnsafe()
    {
        var value = new string('a', 120);
        var headers = new List<HeaderEntry>();
        for (var i = 0; i < 9; i++)
        {
            headers.Add(new HeaderEntry("accept", value));
        }

        FetchCors.UnsafeRequestHeaderNames(headers).Should().Equal("accept");
    }

    private static HttpResponseMessage Response(params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
        foreach (var (name, value) in headers)
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }

        return response;
    }

    [Test]
    public void TheCorsCheck()
    {
        const string Origin = "https://a.example";

        FetchCors.Check(Response(), Origin, includeCredentials: false).Should().BeFalse();
        FetchCors.Check(Response(("access-control-allow-origin", "*")), Origin, includeCredentials: false).Should().BeTrue();
        FetchCors.Check(Response(("access-control-allow-origin", "*")), Origin, includeCredentials: true).Should().BeFalse();
        FetchCors.Check(Response(("access-control-allow-origin", Origin)), Origin, includeCredentials: true).Should().BeFalse();
        FetchCors.Check(Response(("access-control-allow-origin", Origin), ("access-control-allow-credentials", "true")), Origin, includeCredentials: true).Should().BeTrue();
        FetchCors.Check(Response(("access-control-allow-origin", Origin), ("access-control-allow-credentials", "TRUE")), Origin, includeCredentials: true).Should().BeFalse();
        FetchCors.Check(Response(("access-control-allow-origin", "https://b.example")), Origin, includeCredentials: false).Should().BeFalse();
        FetchCors.Check(Response(("access-control-allow-origin", Origin), ("access-control-allow-origin", Origin)), Origin, includeCredentials: false)
            .Should().BeFalse("two values combine into one that names no origin");
        FetchCors.Check(Response(("access-control-allow-origin", "null")), "null", includeCredentials: false).Should().BeTrue();
    }

    [Test]
    public void APreflightsVerdict()
    {
        const string Origin = "https://a.example";
        var allow = ("access-control-allow-origin", Origin);

        FetchCors.PreflightAllows(Response(allow), Origin, false, "PUT", []).Should().BeFalse("PUT was not allowed");
        FetchCors.PreflightAllows(Response(allow, ("access-control-allow-methods", "GET, PUT")), Origin, false, "PUT", []).Should().BeTrue();
        FetchCors.PreflightAllows(Response(allow, ("access-control-allow-methods", "*")), Origin, false, "PUT", []).Should().BeTrue();
        FetchCors.PreflightAllows(Response(allow, ("access-control-allow-methods", "*"), ("access-control-allow-credentials", "true")), Origin, true, "PUT", [])
            .Should().BeFalse("with credentials `*` is a method name, not a wildcard");
        FetchCors.PreflightAllows(Response(allow), Origin, false, "POST", ["x-token"]).Should().BeFalse();
        FetchCors.PreflightAllows(Response(allow, ("access-control-allow-headers", "X-Token")), Origin, false, "POST", ["x-token"]).Should().BeTrue();
        FetchCors.PreflightAllows(Response(allow, ("access-control-allow-headers", "*")), Origin, false, "POST", ["x-token"]).Should().BeTrue();
        FetchCors.PreflightAllows(Response(allow, ("access-control-allow-headers", "*")), Origin, false, "POST", ["authorization"])
            .Should().BeFalse("`*` never covers Authorization");
        FetchCors.PreflightAllows(Response(allow, ("access-control-allow-methods", "PU T")), Origin, false, "PUT", []).Should().BeFalse("a value that does not parse fails");

        var refused = Response(allow, ("access-control-allow-methods", "PUT"));
        refused.StatusCode = HttpStatusCode.Forbidden;
        FetchCors.PreflightAllows(refused, Origin, false, "PUT", []).Should().BeFalse("a preflight must answer an ok status");
    }

    [Test]
    public void TheCorsFilter()
    {
        List<HeaderEntry> Headers() =>
        [
            new HeaderEntry("content-type", "text/plain"),
            new HeaderEntry("x-exposed", "1"),
            new HeaderEntry("x-hidden", "1"),
            new HeaderEntry("set-cookie", "a=b"),
            new HeaderEntry("access-control-expose-headers", "X-Exposed"),
        ];

        var filtered = Headers();
        FetchCors.FilterResponseHeaders(filtered, includeCredentials: false);
        filtered.Select(h => h.LowerName).Should().Equal("content-type", "x-exposed");

        var all = Headers();
        all[4] = new HeaderEntry("access-control-expose-headers", "*");
        FetchCors.FilterResponseHeaders(all, includeCredentials: false);
        all.Select(h => h.LowerName).Should().Equal("content-type", "x-exposed", "x-hidden", "access-control-expose-headers");

        var credentialed = Headers();
        credentialed[4] = new HeaderEntry("access-control-expose-headers", "*");
        FetchCors.FilterResponseHeaders(credentialed, includeCredentials: true);
        credentialed.Select(h => h.LowerName).Should().Equal("content-type");
    }

    [Test]
    public void ADefaultEngineHasNoNoCorsGuard()
    {
        var engine = new Engine(options => options.UseFetch());
        engine.Evaluate("var r = new Request('https://site.example/', { mode: 'no-cors', method: 'PUT', headers: { 'x-custom': '1' } }); r.method + '|' + r.headers.get('x-custom')")
            .AsString().Should().Be("PUT|1", "a default engine has no origin, so no-cors means nothing to it");

        var enforcing = new Engine(options =>
        {
            options.UseFetch();
            options.WebApi.Fetch.EnforceCors = true;
        });
        enforcing.Evaluate("var r = new Request('https://site.example/', { mode: 'no-cors', headers: { 'x-custom': '1', 'accept': 'text/html' } }); String(r.headers.get('x-custom')) + '|' + r.headers.get('accept')")
            .AsString().Should().Be("null|text/html");
    }
}
#endif
