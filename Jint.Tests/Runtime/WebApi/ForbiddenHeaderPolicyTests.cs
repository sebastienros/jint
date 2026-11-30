#if NET8_0_OR_GREATER
#nullable enable

namespace Jint.Tests.Runtime.WebApi;

/// <summary>
/// The forbidden request-header and forbidden response-header name lists,
/// https://fetch.spec.whatwg.org/#forbidden-request-header and
/// https://fetch.spec.whatwg.org/#forbidden-response-header-name, which an engine enforces only when its host
/// turned <c>Options.WebApi.Fetch.EnforceForbiddenHeaders</c> on — as <c>Jint.Browser</c> does for a page.
/// </summary>
/// <remarks>
/// The wire half — what a page's request actually carries, and what its script reads off a real response — is
/// pinned over a socket in <c>Jint.Tests.Browser</c>'s <c>ForbiddenHeaderTests</c>. This file pins the
/// grammar, including the method-override rule's value splitting, against the cases
/// <c>fetch/api/headers/headers-forbidden-override.any.js</c> lists.
/// </remarks>
public class ForbiddenHeaderPolicyTests
{
    private static Engine Engine(bool enforce) => new(options =>
    {
        options.UseFetch();
        options.WebApi.Fetch.EnforceForbiddenHeaders = enforce;
    });

    [TestCase("Host")]
    [TestCase("cookie")]
    [TestCase("Cookie2")]
    [TestCase("Origin")]
    [TestCase("Referer")]
    [TestCase("Content-Length")]
    [TestCase("Transfer-Encoding")]
    [TestCase("Connection")]
    [TestCase("Keep-Alive")]
    [TestCase("Accept-Charset")]
    [TestCase("Accept-Encoding")]
    [TestCase("Access-Control-Request-Headers")]
    [TestCase("Access-Control-Request-Method")]
    [TestCase("Date")]
    [TestCase("DNT")]
    [TestCase("Expect")]
    [TestCase("Set-Cookie")]
    [TestCase("TE")]
    [TestCase("Trailer")]
    [TestCase("Upgrade")]
    [TestCase("Via")]
    [TestCase("Proxy-Authorization")]
    [TestCase("proxy-anything")]
    [TestCase("Sec-Fetch-Mode")]
    [TestCase("sec-anything")]
    public void ARequestGuardDropsAForbiddenNameWhenEnforced(string name)
    {
        var script = $"var r = new Request('https://site.example/'); r.headers.append('{name}', 'v'); r.headers.set('{name}', 'w'); r.headers.has('{name}')";

        Engine(enforce: true).Evaluate(script).AsBoolean().Should().BeFalse();
        Engine(enforce: false).Evaluate(script).AsBoolean().Should().BeTrue("a default engine runs server-side and keeps the header");
    }

    [TestCase("TRACE")]
    [TestCase("track")]
    [TestCase("connect")]
    [TestCase("trace,")]
    [TestCase("GET,track ")]
    [TestCase(" connect")]
    public void AMethodOverrideNamingAForbiddenMethodIsForbidden(string value)
    {
        foreach (var header in new[] { "x-http-method-override", "X-HTTP-METHOD", "x-method-override" })
        {
            var engine = Engine(enforce: true);
            engine.SetValue("name", header);
            engine.SetValue("value", value);
            engine.Evaluate("var r = new Request('https://site.example/'); r.headers.append(name, value); r.headers.has(name)")
                .AsBoolean().Should().BeFalse($"{header}: {value}");
        }
    }

    [TestCase("GETTRACE")]
    [TestCase("GET")]
    [TestCase("\",TRACE\",")]
    public void AMethodOverrideNamingAnAllowedMethodIsKept(string value)
    {
        var engine = Engine(enforce: true);
        engine.SetValue("value", value);
        engine.Evaluate("var r = new Request('https://site.example/'); r.headers.append('x-http-method-override', value); r.headers.get('x-http-method-override')")
            .AsString().Should().Be(value);
    }

    [Test]
    public void AResponseGuardDropsSetCookieWhenEnforced()
    {
        const string Script = "var r = new Response('', { headers: { 'Set-Cookie': 'a=b', 'Set-Cookie2': 'c=d', 'X-Kept': '1' } }); [r.headers.has('set-cookie'), r.headers.has('set-cookie2'), r.headers.get('x-kept')].join('|')";

        Engine(enforce: true).Evaluate(Script).AsString().Should().Be("false|false|1");
        Engine(enforce: false).Evaluate(Script).AsString().Should().Be("true|true|1");
    }

    [Test]
    public void ABareHeadersObjectHasNoGuardToEnforce()
    {
        Engine(enforce: true).Evaluate("var h = new Headers({ Host: 'x', 'Set-Cookie': 'a=b' }); h.has('host') && h.has('set-cookie')")
            .AsBoolean().Should().BeTrue("the none guard drops nothing; only a request's and a response's headers do");
    }
}
#endif
