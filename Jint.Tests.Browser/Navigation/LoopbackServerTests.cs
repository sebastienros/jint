using System.Net.Http;

namespace Jint.Tests.Browser.Navigation;

/// <summary>
/// The fixture server itself, where its own contract is what a test depends on.
/// </summary>
public sealed class LoopbackServerTests
{
    /// <summary>
    /// Disposing twice does nothing the second time, which is what <see cref="IDisposable"/> asks for.
    /// </summary>
    /// <remarks>
    /// A suite that hands its server to a <c>LoopbackPage</c> and also writes <c>using var server = …</c>
    /// disposes it twice, and the second call used to <c>Cancel()</c> an already-disposed
    /// <see cref="System.Threading.CancellationTokenSource"/> — an <see cref="ObjectDisposedException"/> out
    /// of a <c>using</c> block, which fails whichever test happened to be shaped that way rather than the
    /// one that owns the mistake ([#3720](https://github.com/sebastienros/jint/issues/3720)).
    /// </remarks>
    [Test]
    public void DisposingTwiceIsNotAnError()
    {
        var server = new LoopbackServer();
        server.Dispose();

        var again = server.Dispose;

        again.Should().NotThrow();
    }

    /// <summary>A held response sends its headers at once, and the rest of its body when the test releases it.</summary>
    [Test]
    public async Task AHeldResponseSendsTheRestOfItsBodyWhenItIsReleased()
    {
        using var server = new LoopbackServer();
        var hold = new ResponseHold();
        server.Map("/held", _ => LoopbackResponse.Text("now, later").HeldBy(hold, sent: 3));

        using var client = new HttpClient { Timeout = TestBudgets.WedgeCeiling };
        using var response = await client.GetAsync(server.Url("/held"), HttpCompletionOption.ResponseHeadersRead);
        using var body = new StreamReader(await response.Content.ReadAsStreamAsync());

        var start = new char[3];
        await body.ReadBlockAsync(start).AsTask().WaitAsync(TestBudgets.WedgeCeiling);
        new string(start).Should().Be("now");

        await hold.Reached.WaitAsync(TestBudgets.WedgeCeiling);
        var rest = body.ReadToEndAsync();
        rest.IsCompleted.Should().BeFalse("the test has not released the response yet");

        hold.Release();
        (await rest.WaitAsync(TestBudgets.WedgeCeiling)).Should().Be(", later");
    }
}
