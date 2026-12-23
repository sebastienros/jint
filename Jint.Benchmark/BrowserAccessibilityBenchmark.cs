using System.Text;
using BenchmarkDotNet.Attributes;
using Jint.Browser;

namespace Jint.Benchmark;

/// <summary>
/// Benchmarks <see cref="Page.AccessibilitySnapshotAsync"/> and role-selector queries
/// (<see cref="Page.CountAsync"/> with <c>role=…</c>) over form, ARIA-reference table, and deeply nested
/// <c>contenteditable</c>/<c>inert</c> documents, modeled on Meziantou's <c>AccessibilityBenchmarks</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>What each row measures.</b>
/// <list type="bullet">
/// <item><description><see cref="FormSnapshot"/> — renders an accessibility snapshot over a 400-control form
/// mixing explicit <c>&lt;label for&gt;</c> and wrapping <c>&lt;label&gt;</c> associations plus
/// <c>aria-describedby</c> hints, exercising the single-pass per-root <c>LabelIndex</c> and O(1)
/// <c>NativeIdIndex</c> ID resolution.</description></item>
/// <item><description><see cref="RoleQueryByName"/> — runs <c>CountAsync("role=textbox[name=\"Explicit 199\"]")</c>
/// over the same 400-control form shape through <c>AccessibilityTree.Query</c>.</description></item>
/// <item><description><see cref="DeepEditableAndInertSnapshot"/> — renders an accessibility snapshot over a
/// 300-deep nested <c>contenteditable</c> and <c>inert</c> hierarchy containing 200 controls and regions,
/// exercising top-down focusability propagation.</description></item>
/// <item><description><see cref="TextExtractionControl"/> (baseline control) — runs <see cref="Page.TextAsync"/>
/// over an identical 400-control form document on its own isolated <see cref="Page"/>. It crosses the same
/// <c>PageLoop</c> mailbox and walks the same DOM and CSS visibility cascade without touching
/// <c>AccessibilityTree</c>, <c>AccessibleName</c>, or <c>HtmlLabelAssociation</c>.</description></item>
/// </list>
/// </para>
/// <para>
/// <b>Pass count and mailbox cost.</b> Each document is sized (400 form controls / 300 nesting levels with 200
/// leaves) so a single full-document walk costs roughly 1–3 ms — well above the ~60–70 µs
/// <c>PageLoop</c> mailbox round trip, needing no inner loop.
/// </para>
/// <para>
/// <b>Page isolation.</b> One <see cref="Page"/> (and therefore one native <c>Document</c>, style plan, ID
/// index, and accessibility node-ID table) per row, built and warmed once in <c>[GlobalSetup]</c>. Page
/// construction and HTML parsing stay outside the measurement.
/// </para>
/// </remarks>
[MemoryDiagnoser]
public class BrowserAccessibilityBenchmark
{
    private const int FormHalfControls = 200;
    private const int DeepNestingDepth = 300;
    private const int DeepLeafCount = 200;

    private Browser.Browser _browser = null!;
    private Page _formSnapshotPage = null!;
    private Page _roleQueryPage = null!;
    private Page _deepSnapshotPage = null!;
    private Page _textControlPage = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        _browser = new Browser.Browser();

        var formHtml = BuildFormHtml();
        var deepHtml = BuildDeepEditableAndInertHtml();

        _formSnapshotPage = await _browser.NewPageAsync();
        await _formSnapshotPage.SetContentAsync(formHtml);
        _ = await _formSnapshotPage.AccessibilitySnapshotAsync();

        _roleQueryPage = await _browser.NewPageAsync();
        await _roleQueryPage.SetContentAsync(formHtml);
        _ = await _roleQueryPage.CountAsync("role=textbox[name=\"Explicit 199\"]");

        _deepSnapshotPage = await _browser.NewPageAsync();
        await _deepSnapshotPage.SetContentAsync(deepHtml);
        _ = await _deepSnapshotPage.AccessibilitySnapshotAsync();

        _textControlPage = await _browser.NewPageAsync();
        await _textControlPage.SetContentAsync(formHtml);
        _ = await _textControlPage.TextAsync();
    }

    [Benchmark]
    public Task<string> FormSnapshot() => _formSnapshotPage.AccessibilitySnapshotAsync();

    [Benchmark]
    public Task<int> RoleQueryByName() => _roleQueryPage.CountAsync("role=textbox[name=\"Explicit 199\"]");

    [Benchmark]
    public Task<string> DeepEditableAndInertSnapshot() => _deepSnapshotPage.AccessibilitySnapshotAsync();

    [Benchmark(Baseline = true)]
    public Task<string> TextExtractionControl() => _textControlPage.TextAsync();

    [GlobalCleanup]
    public async Task Cleanup() => await _browser.DisposeAsync();

    private static string BuildFormHtml()
    {
        var sb = new StringBuilder(64 * 1024);
        sb.Append("<!doctype html><html><head><title>Account Settings</title></head><body><main><form>");
        for (var i = 0; i < FormHalfControls; i++)
        {
            sb.Append(
                $"<div class='field'>" +
                $"<label for='exp-{i}'>Explicit {i}</label>" +
                $"<input id='exp-{i}' type='text' value='val-{i}' aria-describedby='hint-{i}'>" +
                $"<span id='hint-{i}'>Help text {i}</span>" +
                $"</div>");
        }

        for (var i = 0; i < FormHalfControls; i++)
        {
            sb.Append(
                $"<div class='field'>" +
                $"<label>Wrapped {i} <input id='wrap-{i}' type='checkbox'></label>" +
                $"</div>");
        }

        sb.Append("</form></main></body></html>");
        return sb.ToString();
    }

    private static string BuildDeepEditableAndInertHtml()
    {
        var sb = new StringBuilder(32 * 1024);
        sb.Append("<!doctype html><html><body><div contenteditable='true'>");
        for (var i = 0; i < DeepNestingDepth; i++)
        {
            sb.Append("<div>");
        }

        for (var i = 0; i < DeepLeafCount / 2; i++)
        {
            sb.Append($"<section role='region' aria-label='Editable {i}'>Item {i}</section>");
        }

        sb.Append("<div inert>");
        for (var i = 0; i < DeepLeafCount / 2; i++)
        {
            sb.Append($"<button type='button'>Inert {i}</button>");
        }

        sb.Append("</div>");
        for (var i = 0; i < DeepNestingDepth; i++)
        {
            sb.Append("</div>");
        }

        sb.Append("</div></body></html>");
        return sb.ToString();
    }
}
