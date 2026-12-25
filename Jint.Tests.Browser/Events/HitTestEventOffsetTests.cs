#nullable enable

using Jint.Browser.Events;
using Jint.Browser.Dom;
using Jint.Browser.Runtime;

namespace Jint.Tests.Browser.Events;

using Browser = global::Jint.Browser.Browser;

/// <summary>CSSOM View's event position uses the box hit before the first listener runs.</summary>
public sealed class HitTestEventOffsetTests
{
    [Test]
    public async Task LaterMouseEventMeasuresAfterPointerCallbackAndBeforeItsOwnCallback()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<div id=before></div><div id=target></div>");
        await page.EvaluateAsync("""
            globalThis.seen = [];
            const target = document.getElementById('target');
            target.addEventListener('pointermove', e => {
              document.getElementById('before').remove();
              seen.push(e.offsetY);
            });
            target.addEventListener('mousemove', e => {
              target.remove();
              seen.push(e.offsetY);
            });
            """);
        await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var target = DomDocumentReads.ById(runtime.Dom, runtime.Document!, "target")!;
            var box = runtime.Layout.Current().ClientBoxOf(target)!.Value;
            InputDispatcher.DispatchMouse(runtime, new MouseInput(
                MouseInputKind.Moved, box.X + 7, box.Y + 3, 0, 0, 1, EventModifiers.None, 0, 0));
            return true;
        });
        (await page.EvaluateAsync<string>("seen.join('|')")).Should().Be("3|19");
        page.Errors.Should().BeEmpty();
    }

    [TestCase("pointermove")]
    [TestCase("pointerdown")]
    [TestCase("pointerup")]
    [TestCase("wheel")]
    public async Task TheFirstEventKeepsTheHitTestOffsetAndRedispatchDoesNotReuseIt(string type)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<div id='before'>before</div><div id='target'>target</div>");
        await page.EvaluateAsync<object>($$"""
            globalThis.seen = [];
            const target = document.getElementById('target');
            target.addEventListener('{{type}}', e => {
              if (e.isTrusted) {
                globalThis.saved = e;
                document.getElementById('before').remove();
              }
              seen.push(e.offsetX, e.offsetY);
            });
            globalThis.following = [];
            target.addEventListener('{{type.Replace("pointer", "mouse", StringComparison.Ordinal)}}', e => {
              if (e.type !== 'wheel') {
                const box = target.getBoundingClientRect();
                following.push(e.offsetY === e.clientY - box.y);
              }
            });
            """);

        await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var target = DomDocumentReads.ById(runtime.Dom, runtime.Document!, "target")!;
            var box = runtime.Layout.Current().ClientBoxOf(target)!.Value;
            var kind = type switch
            {
                "pointermove" => MouseInputKind.Moved,
                "pointerdown" => MouseInputKind.Pressed,
                "pointerup" => MouseInputKind.Released,
                _ => MouseInputKind.Wheel,
            };
            InputDispatcher.DispatchMouse(runtime, new MouseInput(
                kind, box.X + 7, box.Y + 3, 0, 0, 1, EventModifiers.None, 0, 0));
            return true;
        });

        (await page.EvaluateAsync<string>("seen.join('|')")).Should().Be("7|3");
        (await page.EvaluateAsync<string>("following.join('|')"))
            .Should().Be(type == "wheel" ? "" : "true");
        (await page.EvaluateAsync<string>("""
            (() => {
              const box = target.getBoundingClientRect();
              const expected = [saved.clientX - box.x, saved.clientY - box.y];
              target.dispatchEvent(saved);
              return seen.slice(2).join('|') + '=' + expected.join('|');
            })()
            """)).Should().Be("7|19=7|19");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// A real pointer's events start <c>offsetX</c> inside the target's border as well: the first, which takes the box of
    /// the hit test, those that reuse it, and those that measure again because a listener moved the target.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task EveryPointerEventMeasuresFromInsideTheBorder(bool moves)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<div style='display: flex'><div id=before style='flex: none; width: 30px'></div>"
            + "<button id=target style='flex: none; width: 100px; padding: 0 7px; border: 5px solid'>target</button></div>");
        await page.EvaluateAsync($$"""
            globalThis.seen = [];
            const target = document.getElementById('target');
            for (const type of ['pointermove', 'mousemove', 'pointerdown', 'mousedown', 'pointerup', 'mouseup', 'click', 'dblclick', 'wheel']) {
              target.addEventListener(type, e => {
                seen.push(type + ':' + (e.offsetX + target.clientLeft + target.getBoundingClientRect().x - e.clientX));
                if ({{(moves ? "true" : "false")}} && type.startsWith('pointer')) {
                  document.getElementById('before').style.width = (parseInt(document.getElementById('before').style.width) + 1) + 'px';
                }
              });
            }
            """);
        await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var target = DomDocumentReads.ById(runtime.Dom, runtime.Document!, "target")!;
            var box = runtime.Layout.Current().ClientBoxOf(target)!.Value;
            foreach (var kind in new[] { MouseInputKind.Moved, MouseInputKind.Pressed, MouseInputKind.Released, MouseInputKind.Wheel })
            {
                InputDispatcher.DispatchMouse(runtime, new MouseInput(kind, box.X + 20, box.Y + 3, 0, 0, 2, EventModifiers.None, 0, 0));
            }

            return true;
        });

        (await page.EvaluateAsync<string>("seen.join(' ')")).Should().Be(
            "pointermove:0 mousemove:0 pointerdown:0 mousedown:0 pointerup:0 mouseup:0 click:0 dblclick:0 wheel:0");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>A click through the public API, whose box was measured before the pointer moved.</summary>
    [Test]
    public async Task APublicClickMeasuresFromInsideTheBorder()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<button id=target style='display: block; box-sizing: border-box; width: 100px; border: 5px solid'>target</button>");
        await page.EvaluateAsync("""
            globalThis.seen = [];
            for (const type of ['pointermove', 'mousemove', 'pointerdown', 'mousedown', 'pointerup', 'mouseup', 'click']) {
              document.getElementById('target').addEventListener(type, e => seen.push(e.offsetX));
            }
            """);

        (await page.ClickAsync("#target")).Should().BeTrue();

        (await page.EvaluateAsync<string>("seen.join(' ')")).Should().Be("45 45 45 45 45 45 45");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task PublicHoverKeepsTheOffsetBeforeTheListenerRemovesTheTarget()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<div id='before'>before</div><div id='target'>target</div>");
        await page.EvaluateAsync<object>("""
            globalThis.seen = '';
            const target = document.getElementById('target');
            const box = target.getBoundingClientRect();
            globalThis.expected = [box.width / 2, box.height / 2].join('|');
            target.addEventListener('pointermove', e => {
              target.remove();
              seen = [e.offsetX, e.offsetY].join('|');
            });
            """);

        (await page.HoverAsync("#target")).Should().BeTrue();

        (await page.EvaluateAsync<bool>("seen === expected")).Should().BeTrue();
        page.Errors.Should().BeEmpty();
    }
}
