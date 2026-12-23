#if NET8_0_OR_GREATER
#nullable enable

using Jint.WebApi;

namespace Jint.Tests.Runtime.WebApi;

/// <summary>
/// Pathological input validation for the WHATWG URL parser — https://url.spec.whatwg.org/#url-parsing.
/// </summary>
public sealed class UrlHardeningTests
{
    private static Engine WebEngine() => new(options => options.UseWebApis(WebApiFeatures.Url));

    [Test]
    public void LongIpv4NumberIsParsedInLinearTime()
    {
        DedicatedThread.Run(
            () =>
            {
                var engine = WebEngine();
                var zeros = new string('0', 1_000_000);
                var nines = new string('9', 1_000_000);

                engine.SetValue("inRangeOctal", $"http://{zeros}123/");
                engine.SetValue("inRangeHex", $"http://0x{zeros}7b/");
                engine.SetValue("overflowing", $"http://{nines}/");

                engine.Evaluate("new URL(inRangeOctal).href").AsString().Should().Be("http://0.0.0.83/");
                engine.Evaluate("new URL(inRangeHex).href").AsString().Should().Be("http://0.0.0.123/");
                engine.Evaluate("URL.canParse(overflowing)").AsBoolean().Should().BeFalse();
            },
            joinTimeout: TimeSpan.FromSeconds(15),
            maxStackSize: DedicatedThread.DefaultStackSize);
    }

    [Test]
    public void ManyAtSignsInAuthorityAreParsedInLinearTime()
    {
        DedicatedThread.Run(
            () =>
            {
                var engine = WebEngine();
                const int AtCount = 200_000;
                var ats = new string('@', AtCount);

                engine.SetValue("userOnly", $"http://{ats}example.com/");
                engine.Execute("const parsedUser = new URL(userOnly);");
                engine.Evaluate("parsedUser.hostname").AsString().Should().Be("example.com");
                engine.Evaluate("parsedUser.password").AsString().Should().BeEmpty();
                engine.Evaluate("parsedUser.username.length").AsNumber().Should().Be((AtCount - 1) * 3);
                engine.Evaluate("parsedUser.username.startsWith('%40%40') && parsedUser.username.endsWith('%40')")
                    .AsBoolean().Should().BeTrue();

                engine.SetValue("withPassword", $"http://user:pw{ats}example.com/");
                engine.Execute("const parsedPw = new URL(withPassword);");
                engine.Evaluate("parsedPw.hostname").AsString().Should().Be("example.com");
                engine.Evaluate("parsedPw.username").AsString().Should().Be("user");
                engine.Evaluate("parsedPw.password.length").AsNumber().Should().Be(2 + (AtCount - 1) * 3);
                engine.Evaluate("parsedPw.password.startsWith('pw%40') && parsedPw.password.endsWith('%40')")
                    .AsBoolean().Should().BeTrue();
            },
            joinTimeout: TimeSpan.FromSeconds(15),
            maxStackSize: DedicatedThread.DefaultStackSize);
    }
}
#endif
