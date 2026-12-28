using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Browser.Dom.Files;
using Jint.Browser.Events;
using Jint.Browser.Extraction;
using Jint.Browser.Runtime;
using Jint.Runtime;
using Jint.WebApi.Events;

namespace Jint.Browser;

/// <summary>
/// Driving a page the way a user does: a click, a fill, a key, a scroll, and waiting for what they cause.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every one of these is the path the protocol's own <c>Input</c> domain takes.</b> A click is a hit test
/// against the flat box model and then the pointer, mouse and activation sequence
/// <c>Events/InputDispatcher</c> fires; a key is the same dispatcher's <c>keydown</c> / <c>keypress</c> /
/// <c>beforeinput</c> / <c>input</c> chain over the same editor. So a caller in this process and a Puppeteer
/// or Playwright client on the socket cannot make a page do two different things, and everything either of
/// them fires is <c>isTrusted</c>, because both stand in for a user.
/// </para>
/// <para>
/// <b>What a target may be.</b> A CSS selector, or <c>ref=<i>n</i></c> — an identifier
/// <see cref="AccessibilitySnapshotAsync"/> printed, which is what lets a caller act on something it found by
/// role and name rather than having to invent a selector for it. A target that matches nothing answers
/// <see langword="false"/> rather than throwing: "there is no Save button" is an answer, not a fault.
/// </para>
/// <para>
/// <b>Or an element named by its role, its label or its text, as a Playwright locator names it.</b>
/// <c>role=button[name="Next"]</c> asks the role and accessible-name computation
/// <see cref="AccessibilitySnapshotAsync"/> prints from — so <c>aria-labelledby</c>, <c>&lt;label&gt;</c>,
/// <c>aria-label</c>, <c>alt</c> and <c>title</c> all name it — in .NET, without the page's script and
/// without a snapshot. The name is a case-insensitive substring; <c>[name="Next"s]</c> is an exact,
/// case-sensitive match. <c>[level=2]</c>, <c>[checked]</c> / <c>[checked=false|mixed]</c>,
/// <c>[pressed]</c>, <c>[expanded]</c>, <c>[selected]</c>, <c>[disabled]</c> and <c>[include-hidden]</c>
/// narrow it further; an element the snapshot leaves out as hidden is found only with
/// <c>[include-hidden]</c>. <c>label=Email</c> is a control by its label and <c>text=Save</c> the deepest
/// element whose text contains it, both case-insensitive, and exact when quoted (<c>text="Save"</c>). The
/// <c>internal:role=</c> / <c>internal:label=</c> / <c>internal:text=</c> forms a Playwright locator
/// serializes to, <c>css=</c>, and Puppeteer's <c>aria/<i>name</i>[role="button"]</c> are accepted too.
/// Parts chain with <c>&gt;&gt;</c>, each resolved inside the elements the part before it found:
/// <c>[data-filter-group=type] &gt;&gt; role=checkbox[name="Integration"]</c>. A malformed locator, like
/// an invalid selector, matches nothing.
/// </para>
/// </remarks>
public sealed partial class Page
{
    /// <summary>How long a wait sleeps between two looks at the document.</summary>
    /// <remarks>
    /// Off the loop, so the page runs its timers, its promises and its fetches in between — a wait that held
    /// the loop would be a wait for something the page could never do.
    /// </remarks>
    private static readonly TimeSpan WaitPoll = TimeSpan.FromMilliseconds(25);

    /// <summary>How long an action waits for its target when the caller names no ceiling.</summary>
    /// <remarks>The same 30 seconds <see cref="NavigationOptions.Timeout"/> allows a navigation by default.</remarks>
    private static readonly TimeSpan DefaultActionTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Clicks what <paramref name="target"/> names, and waits for any navigation it causes.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="options">How far to wait for a navigation the click causes; the defaults when omitted.</param>
    /// <returns><see langword="true"/> when an element matched and was clicked.</returns>
    /// <remarks>
    /// <para>
    /// The element is scrolled into view first, the way every client library's click path does, and the click
    /// lands at the centre of its box — so what is clicked is what a hit test at that point would find, which
    /// for a container is a descendant, exactly as in a browser, and the click bubbles back up.
    /// </para>
    /// <para>
    /// <b>The activation behaviour runs.</b> A link is followed, a submit button submits, a checkbox toggles,
    /// a <c>&lt;label&gt;</c> forwards to its control and a <c>&lt;summary&gt;</c> opens its
    /// <c>&lt;details&gt;</c> — and a navigation any of that starts is awaited before this task completes, so
    /// the page has committed the next document by the time a caller reads <see cref="Url"/>.
    /// </para>
    /// <para>
    /// An element with no box — <c>hidden</c>, <c>display: none</c>, <c>visibility: hidden</c> — is not
    /// clicked, and answers <see langword="false"/>. The same applies when the centre is hit by an
    /// unrelated element before input starts: no input is dispatched to that other element. If a
    /// listener moves the target during input, the pointer sequence completes normally, but the result
    /// is <see langword="false"/> when the actual click target is outside the requested element.
    /// </para>
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> ClickAsync(string target, NavigationOptions? options = null) => ClickAsync(target, 0, options);

    /// <summary>Clicks the indexed element that <paramref name="target"/> names.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="index">The zero-based match, or a negative offset from the last match.</param>
    /// <param name="options">How far to wait for a navigation the click causes; the defaults when omitted.</param>
    /// <returns><see langword="true"/> when the indexed element matched and was clicked.</returns>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> ClickAsync(string target, int index, NavigationOptions? options = null)
        => ClickAsync(target, index, options, clickCount: 1);

    /// <summary>Double-clicks what <paramref name="target"/> names, and waits for any navigation it causes.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="index">The zero-based match, or a negative offset from the last match.</param>
    /// <param name="options">How far to wait for a navigation the clicks cause; the defaults when omitted.</param>
    /// <returns><see langword="true"/> when the indexed element matched and was double-clicked.</returns>
    /// <remarks>
    /// Two presses and releases at the centre of the element's box, then <c>dblclick</c>: the sequence
    /// <a href="https://w3c.github.io/uievents/#events-mouseevent-event-order">UI Events</a> orders —
    /// <c>mousedown</c>, <c>mouseup</c>, <c>click</c> with <c>detail</c> 1, the same with <c>detail</c> 2, then
    /// <c>dblclick</c>. The target is hit-tested once, as for <see cref="ClickAsync(string, NavigationOptions)"/>.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> DoubleClickAsync(string target, int index = 0, NavigationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return ClickAsync(target, index, options, clickCount: 2);
    }

    private async Task<bool> ClickAsync(string target, int index, NavigationOptions? options, int clickCount)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(_closed, this);

        // Fast path: check for pending animation frames and imminent timers in the same mailbox turn as
        // the first click attempt. When nothing is pending (the common case), a click completes in one
        // round trip instead of three.
        var initial = await _loop.PostAsync(engine =>
        {
            if (PageRuntime.Find(engine) is { } runtime)
            {
                if (runtime.AnimationFrames is { HasCallbacks: true } lane)
                {
                    return (Settle: 1, Frame: lane.FramesRun, Result: default((bool Clicked, NavigationRequest? Navigation, bool Dispatched)));
                }

                if (engine._webApi?.TimeUntilNextDueTimer() is { } due && due <= ImminentTimerWindow)
                {
                    return (Settle: 2, Frame: -1L, Result: default);
                }
            }

            return (Settle: 0, Frame: -1L, Result: ClickOnce(engine));
        }).ConfigureAwait(false);

        (bool Clicked, NavigationRequest? Navigation, bool Dispatched) captured;
        if (initial.Settle != 0)
        {
            if (initial.Settle == 1)
            {
                await WaitForAsync(
                    engine => PageRuntime.Find(engine)?.AnimationFrames.FramesRun ?? long.MaxValue,
                    run => run > initial.Frame,
                    FrameSettleTimeout).ConfigureAwait(false);
            }

            await SettleImminentTimersAsync().ConfigureAwait(false);

            // An attempt that dispatched nothing — no match, no box, another element on top — may be retried while
            // the context's action timeout lasts; one that dispatched input is never repeated.
            captured = default;
            await ActAsync(async () =>
            {
                captured = await _loop.PostAsync(ClickOnce).ConfigureAwait(false);
                return captured.Clicked || captured.Dispatched;
            }).ConfigureAwait(false);
        }
        else
        {
            captured = initial.Result;
            if (!captured.Clicked && !captured.Dispatched)
            {
                await ActRetryAsync(async () =>
                {
                    captured = await _loop.PostAsync(ClickOnce).ConfigureAwait(false);
                    return captured.Clicked || captured.Dispatched;
                }).ConfigureAwait(false);
            }
        }

        if (captured.Navigation is { } navigation)
        {
            await NavigateCoreAsync(navigation with { Options = options ?? NavigationOptions.Default }).ConfigureAwait(false);
        }

        return captured.Clicked;

        (bool Clicked, NavigationRequest? Navigation, bool Dispatched) ClickOnce(Engine engine)
        {
            if (PageRuntime.Find(engine) is not { } runtime || ElementLocator.Find(runtime.Dom, runtime.Document, target, index) is not { } element)
            {
                return (false, null, false);
            }

            if (runtime.Layout.ScrollIntoView(element, "nearest") is not { } box)
            {
                return (false, null, false);
            }

            var x = box.X + (box.Width / 2);
            var y = box.Y + (box.Height / 2);
            var point = runtime.Layout.ReadPoint();
            var initialHit = point.ElementFromPoint(x, y);
            if (!InputDispatcher.IsWithin(engine, initialHit, element))
                return (false, null, false);
            var initialHitBox = initialHit is null ? null : point.HitBoxOf(initialHit);

            // Captured rather than started, for the reason SubmitFormAsync captures: the navigation a click
            // causes is one this caller can be handed instead of one that runs off on its own.
            _capturingNavigation = true;
            _capturedNavigation = null;

            try
            {
                var beforeMove = runtime.Layout.CaptureBoxSnapshot();
                InputDispatcher.DispatchMouse(
                    runtime,
                    new MouseInput(MouseInputKind.Moved, x, y, 0, 0, 0, EventModifiers.None, 0, 0),
                    knownHit: initialHit,
                    knownHitBox: initialHitBox,
                    knownSnapshot: beforeMove);

                // Moving the pointer moves :hover, and a rule keyed on it can show or hide content around the
                // element - a toolbar revealed on hover above it - and move it. A user aims at where the element
                // is once the pointer is over it, as Playwright re-checks its target before pressing, so the press
                // goes to the element's box after the move, not before it.
                var hit = initialHit;
                var hitBox = initialHitBox;
                var snapshot = beforeMove;
                if (!runtime.Layout.IsBoxSnapshotCurrent(beforeMove))
                {
                    hit = null;
                    hitBox = null;
                    snapshot = default;
                    if (runtime.Layout.ClientBoxOf(element) is { } moved
                        && (moved.X != box.X || moved.Y != box.Y || moved.Width != box.Width || moved.Height != box.Height))
                    {
                        x = moved.X + (moved.Width / 2);
                        y = moved.Y + (moved.Height / 2);
                        InputDispatcher.DispatchMouse(runtime, new MouseInput(MouseInputKind.Moved, x, y, 0, 0, 0, EventModifiers.None, 0, 0));
                    }
                }

                var clicked = true;
                for (var count = 1; count <= clickCount; count++)
                {
                    InputDispatcher.DispatchMouse(
                        runtime,
                        new MouseInput(MouseInputKind.Pressed, x, y, 0, 1, count, EventModifiers.None, 0, 0),
                        knownHit: hit,
                        knownHitBox: hitBox,
                        knownSnapshot: snapshot);
                    clicked &= InputDispatcher.DispatchMouse(
                        runtime,
                        new MouseInput(MouseInputKind.Released, x, y, 0, 0, count, EventModifiers.None, 0, 0),
                        expectedClickTarget: element,
                        knownHit: hit,
                        knownHitBox: hitBox,
                        knownSnapshot: snapshot);
                }

                return (clicked, _capturedNavigation, true);
            }
            finally
            {
                _capturingNavigation = false;
                _capturedNavigation = null;
            }
        }
    }

    /// <summary>Makes the page report itself as a touch device, or stop reporting itself as one.</summary>
    /// <param name="enabled">Whether the page is to be a touch device.</param>
    /// <param name="maxTouchPoints">How many contacts it reports; ignored while <paramref name="enabled"/> is false.</param>
    /// <remarks>
    /// <para>
    /// <b>This decides what a page detects, not what it receives.</b> It adds <c>ontouchstart</c> to
    /// <c>window</c>, <c>document</c> and <c>Element.prototype</c> — the presence test every responsive
    /// framework branches on — answers <c>navigator.maxTouchPoints</c> with the number, and makes
    /// <c>(pointer: coarse)</c> and <c>(hover: none)</c> match, announcing the change to any
    /// <c>MediaQueryList</c> whose answer moved. <see cref="TapAsync(string, NavigationOptions)"/> delivers a
    /// touch whether or not this was ever called, exactly as <c>Input.dispatchTouchEvent</c> does: a page
    /// that added a <c>touchstart</c> listener hears one either way, and this is what lets it decide to add
    /// one.
    /// </para>
    /// <para>
    /// It is the page's rather than a document's, so it survives every navigation after it — which is the
    /// whole point of an override, and what lets a caller set it once and then drive a site.
    /// </para>
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task SetTouchEmulationAsync(bool enabled, int maxTouchPoints = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxTouchPoints, 1);
        ObjectDisposedException.ThrowIf(_closed, this);

        return _loop.PostAsync(engine =>
        {
            TouchEmulation.Set(Emulation, PageRuntime.Find(engine), enabled, maxTouchPoints);
            return true;
        });
    }

    /// <summary>Taps what <paramref name="target"/> names, and waits for any navigation it causes.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="options">How far to wait for a navigation the tap causes; the defaults when omitted.</param>
    /// <returns><see langword="true"/> when an element matched and was tapped.</returns>
    /// <remarks>
    /// <para>
    /// One finger down at the centre of the element's box and up again: <c>touchstart</c> then
    /// <c>touchend</c>, and — because nothing cancelled the <c>touchstart</c> — the compatibility mouse
    /// events Touch Events §8 says a tap leaves behind, which is <c>mousemove</c>, <c>mousedown</c>,
    /// <c>mouseup</c> and <c>click</c>. <b>So a tap activates.</b> A link is followed, a submit button
    /// submits, a checkbox toggles, and a navigation any of it starts is awaited before this task completes.
    /// </para>
    /// <para>
    /// <b>A page that handles the touch itself gets no click.</b> <c>preventDefault()</c> on the
    /// <c>touchstart</c> suppresses all four, which is exactly what a carousel or a custom gesture does and
    /// what makes this different from <see cref="ClickAsync(string, NavigationOptions)"/> rather than a
    /// synonym for it.
    /// </para>
    /// <para>
    /// The element is scrolled into view first, and one with no box — <c>hidden</c>, <c>display: none</c>,
    /// <c>visibility: hidden</c> — is not tapped and answers <see langword="false"/>.
    /// </para>
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> TapAsync(string target, NavigationOptions? options = null) => TapAsync(target, 0, options);

    /// <summary>Taps the indexed element that <paramref name="target"/> names.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="index">The zero-based match, or a negative offset from the last match.</param>
    /// <param name="options">How far to wait for a navigation the tap causes; the defaults when omitted.</param>
    /// <returns><see langword="true"/> when the indexed element matched and was tapped.</returns>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public async Task<bool> TapAsync(string target, int index, NavigationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(_closed, this);

        var captured = await _loop.PostAsync((bool Tapped, NavigationRequest? Navigation) (engine) =>
        {
            if (PageRuntime.Find(engine) is not { } runtime || ElementLocator.Find(runtime.Dom, runtime.Document, target, index) is not { } element)
            {
                return (Tapped: false, Navigation: (NavigationRequest?) null);
            }

            if (runtime.Layout.ScrollIntoView(element, "nearest") is not { } box)
            {
                return (false, null);
            }

            return (true, TapAt(runtime, box.X + (box.Width / 2), box.Y + (box.Height / 2)));
        }).ConfigureAwait(false);

        if (captured.Navigation is { } navigation)
        {
            await NavigateCoreAsync(navigation with { Options = options ?? NavigationOptions.Default }).ConfigureAwait(false);
        }

        return captured.Tapped;
    }

    /// <summary>Taps the point <paramref name="x"/>, <paramref name="y"/> in the viewport.</summary>
    /// <param name="x">The viewport <c>x</c> coordinate, in CSS pixels.</param>
    /// <param name="y">The viewport <c>y</c> coordinate, in CSS pixels.</param>
    /// <param name="options">How far to wait for a navigation the tap causes; the defaults when omitted.</param>
    /// <remarks>
    /// The coordinate form of <see cref="TapAsync(string, NavigationOptions)"/>, for a caller that already
    /// has a point — a box it read, or a client library's touchscreen. The point is hit-tested against the
    /// same flat box model, and one that hits no box lands on the document element rather than on nothing.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public async Task TapAsync(double x, double y, NavigationOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(_closed, this);

        var captured = await _loop.PostAsync(NavigationRequest? (engine) =>
            PageRuntime.Find(engine) is { } runtime ? TapAt(runtime, x, y) : null).ConfigureAwait(false);

        if (captured is { } navigation)
        {
            await NavigateCoreAsync(navigation with { Options = options ?? NavigationOptions.Default }).ConfigureAwait(false);
        }
    }

    /// <summary>One finger down and up at a point, on the loop, answering the navigation it caused.</summary>
    /// <remarks>
    /// Captured rather than started, for the reason <see cref="ClickAsync(string, int, NavigationOptions)"/>
    /// captures: the navigation a tap causes is one this caller can be handed instead of one that runs off on
    /// its own.
    /// </remarks>
    private NavigationRequest? TapAt(PageRuntime runtime, double x, double y)
    {
        _capturingNavigation = true;
        _capturedNavigation = null;

        try
        {
            InputDispatcher.DispatchTouch(
                runtime,
                new TouchInput(TouchInputKind.Start, [TouchPointInput.At(x, y)], EventModifiers.None));

            // https://chromedevtools.github.io/devtools-protocol/tot/Input/#method-dispatchTouchEvent — an
            // end carries no contacts and lifts whatever is down, which is the finger the start put there.
            InputDispatcher.DispatchTouch(runtime, TouchInput.Of(TouchInputKind.End));
            return _capturedNavigation;
        }
        finally
        {
            _capturingNavigation = false;
            _capturedNavigation = null;
        }
    }

    /// <summary>Moves the pointer over what <paramref name="target"/> names.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <returns><see langword="true"/> when an element matched and had a box to move to.</returns>
    /// <remarks>
    /// One <c>pointermove</c> and one <c>mousemove</c> at the centre of the element's box. <b>No boundary
    /// events</b> — no <c>mouseover</c>, <c>mouseenter</c>, <c>mouseout</c> or <c>mouseleave</c> — because
    /// those need the pointer's previous position and the ancestor chains of both elements, which this model
    /// does not keep. A hover menu written against <c>mouseenter</c> therefore does not open; one written
    /// against <c>mousemove</c> does. The element under the pointer, and its ancestors, match <c>:hover</c>
    /// until the next mouse event moves it.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> HoverAsync(string target) => HoverAsync(target, 0);

    /// <summary>Moves the pointer over the indexed element that <paramref name="target"/> names.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="index">The zero-based match, or a negative offset from the last match.</param>
    /// <returns><see langword="true"/> when the indexed element matched and had a box to move to.</returns>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> HoverAsync(string target, int index)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(_closed, this);

        return ActAsync(() => _loop.PostAsync(engine =>
        {
            if (PageRuntime.Find(engine) is not { } runtime || ElementLocator.Find(runtime.Dom, runtime.Document, target, index) is not { } element)
            {
                return false;
            }

            if (runtime.Layout.ClientBoxOf(element) is not { } box)
            {
                return false;
            }

            InputDispatcher.DispatchMouse(
                runtime,
                new MouseInput(MouseInputKind.Moved, box.X + (box.Width / 2), box.Y + (box.Height / 2), 0, 0, 0, EventModifiers.None, 0, 0));

            return true;
        }));
    }

    /// <summary>Replaces the value of the control <paramref name="target"/> names with <paramref name="text"/>.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="text">The value to leave in the control.</param>
    /// <returns><see langword="true"/> when an editable element matched.</returns>
    /// <remarks>
    /// Focus, select all, then insert — which is one <c>beforeinput</c> and one <c>input</c> rather than the
    /// one per character <see cref="TypeAsync(string, string)"/> fires, and is what a client library's
    /// <c>fill</c> does. Use it when the value is what matters; use <see cref="TypeAsync(string, string)"/>
    /// when the page is listening for the
    /// keys. Date, month, week, time and local date-time controls instead commit a sanitized whole value
    /// and fire <c>input</c> then <c>change</c>; invalid values throw <see cref="ArgumentException"/>.
    /// Disabled, readonly and unsupported controls answer <see langword="false"/>, and so does a control that is
    /// not being rendered — <c>display: none</c> on it or an ancestor, <c>visibility: hidden</c>, or inside a closed
    /// <c>&lt;details&gt;</c> — or that is inside an <c>inert</c> subtree, because it cannot take focus.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> FillAsync(string target, string text) => FillAsync(target, 0, text);

    /// <summary>Replaces the value of the indexed control that <paramref name="target"/> names.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="index">The zero-based match, or a negative offset from the last match.</param>
    /// <param name="text">The value to leave in the control.</param>
    /// <returns><see langword="true"/> when the indexed editable element matched.</returns>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> FillAsync(string target, int index, string text)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(text);
        ObjectDisposedException.ThrowIf(_closed, this);

        return ActAsync(() => _loop.PostAsync(engine =>
        {
            if (PageRuntime.Find(engine) is not { } runtime || ElementLocator.Find(runtime.Dom, runtime.Document, target, index) is not { } element)
            {
                return false;
            }

            // A control that is not being rendered (#4618) or is inert (#4625) cannot take focus, and the
            // keys would reach whatever kept it.
            if (!FocusController.IsBeingRendered(runtime.Dom, element) || FocusController.IsInInertSubtree(element))
            {
                return false;
            }

            using var mutation = runtime.Dom.MutateLayout();
            if (element is { NamespaceUri: Namespaces.Html, LocalName: "input" }
                && element.GetHtmlState()!.GetInputValueState(runtime.Dom.NativeReadCheckpoint, runtime.Dom.CancellationToken) is { } state
                && state.Type is HtmlInputType.Date or HtmlInputType.Month or HtmlInputType.Week or HtmlInputType.Time or HtmlInputType.DateTimeLocal)
            {
                FocusController.Focus(runtime.Dom, element, alreadyVerifiedRendered: true);
                var previous = state.GetValue(runtime.Dom.NativeReadCheckpoint, runtime.Dom.CancellationToken);
                if (!state.ApplyPickerUserValue(text, runtime.Dom.NativeReadCheckpoint, runtime.Dom.CancellationToken))
                    return false;
                if (!string.Equals(previous, state.GetValue(runtime.Dom.NativeReadCheckpoint, runtime.Dom.CancellationToken), StringComparison.Ordinal))
                {
                    ActivationBehaviors.Fire(runtime.Dom.WrapNode(element), "input", bubbles: true, composed: true);
                    ActivationBehaviors.Fire(runtime.Dom.WrapNode(element), "change", bubbles: true, composed: false);
                }
                return true;
            }

            if (!TextEditing.IsEditable(runtime.Dom, element) && ContentEditing.HostOf(element) is null)
                return false;

            FocusController.Focus(runtime.Dom, element, alreadyVerifiedRendered: true);

            // The dispatcher's own select-all, which is what a client sends as commands: ["selectAll"], so a
            // fill and a client's fill clear the control the same way rather than two ways.
            InputDispatcher.DispatchKey(
                runtime,
                KeyOptions.For("a") with { Modifiers = EventModifiers.Control, Commands = ["selectAll"] },
                KeyInputKind.RawKeyDown);

            InputDispatcher.InsertText(runtime, text);
            return true;
        }));
    }

    /// <summary>Types <paramref name="text"/> into what <paramref name="target"/> names, one key at a time.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="text">The characters to type.</param>
    /// <returns><see langword="true"/> when an element matched and was focused.</returns>
    /// <remarks>
    /// The control is focused and each character becomes a <c>keydown</c>, a <c>keypress</c>, the insertion
    /// with its <c>beforeinput</c> and <c>input</c>, and a <c>keyup</c> — so a page filtering keystrokes, an
    /// autocomplete listening for <c>input</c> and a form's <c>maxlength</c> all see what they would see from
    /// a user. It does <b>not</b> clear the control first; <see cref="FillAsync(string, string)"/> is the one
    /// that does. An element that is not being rendered — <c>display: none</c> on it or an ancestor,
    /// <c>visibility: hidden</c>, or inside a closed <c>&lt;details&gt;</c> — or that is inside an <c>inert</c> subtree
    /// cannot take focus, so nothing is typed and the answer is <see langword="false"/>.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> TypeAsync(string target, string text) => TypeAsync(target, 0, text);

    /// <summary>Types into the indexed element that <paramref name="target"/> names.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="index">The zero-based match, or a negative offset from the last match.</param>
    /// <param name="text">The characters to type.</param>
    /// <returns><see langword="true"/> when the indexed element matched and was focused.</returns>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> TypeAsync(string target, int index, string text)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(text);
        ObjectDisposedException.ThrowIf(_closed, this);

        return ActAsync(() => _loop.PostAsync(engine =>
        {
            if (PageRuntime.Find(engine) is not { } runtime || ElementLocator.Find(runtime.Dom, runtime.Document, target, index) is not { } element)
            {
                return false;
            }

            if (!FocusController.IsBeingRendered(runtime.Dom, element) || FocusController.IsInInertSubtree(element))
            {
                return false;
            }

            FocusController.Focus(runtime.Dom, element, alreadyVerifiedRendered: true);

            foreach (var rune in text.EnumerateRunes())
            {
                var key = rune.ToString();
                InputDispatcher.DispatchKey(runtime, KeyOptions.For(key), KeyInputKind.KeyDown);
                InputDispatcher.DispatchKey(runtime, KeyOptions.For(key), KeyInputKind.KeyUp);
            }

            return true;
        }));
    }

    /// <summary>Types <paramref name="text"/> at whatever the page has focused.</summary>
    /// <param name="text">The characters to type.</param>
    /// <returns><see langword="true"/> always, because keys always reach something — the body when nothing is focused.</returns>
    /// <remarks>
    /// The keyboard half of <see cref="TypeAsync(string, string)"/> without the focusing: each character is the
    /// same <c>keydown</c>, <c>keypress</c>, insertion and <c>keyup</c>, dispatched at the focused element. It is
    /// what a client library's <c>keyboard.type</c> does, for an editor that moves focus into an element of its
    /// own on a click — CodeMirror's or Monaco's hidden input — so a caller clicks the editor and types, without
    /// knowing which element took the focus.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> TypeAsync(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ObjectDisposedException.ThrowIf(_closed, this);

        return _loop.PostAsync(engine =>
        {
            if (PageRuntime.Find(engine) is not { } runtime)
            {
                return false;
            }

            foreach (var rune in text.EnumerateRunes())
            {
                var key = rune.ToString();
                InputDispatcher.DispatchKey(runtime, KeyOptions.For(key), KeyInputKind.KeyDown);
                InputDispatcher.DispatchKey(runtime, KeyOptions.For(key), KeyInputKind.KeyUp);
            }

            return true;
        });
    }

    /// <summary>Presses one key at whatever the page has focused.</summary>
    /// <param name="key">A <c>KeyboardEvent.key</c> value: a character, or a name such as <c>Enter</c> or <c>Tab</c>.</param>
    /// <param name="options">How far to wait for a navigation the key causes; the defaults when omitted.</param>
    /// <returns><see langword="true"/> always, because a key always reaches something — the body when nothing is focused.</returns>
    /// <remarks>
    /// <c>Enter</c> in a single-line control is HTML's implicit submission, so a form it submits is navigated
    /// and awaited here the way <see cref="ClickAsync(string, NavigationOptions)"/> awaits a link's.
    /// <c>Tab</c> moves focus along the
    /// sequential focus order, the editing keys edit, and everything else fires its events and does nothing.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> PressAsync(string key, NavigationOptions? options = null)
        => PressAsync(key, KeyModifiers.None, options);

    /// <summary>Presses a key with modifier keys held at whatever the page has focused.</summary>
    /// <param name="key">A <c>KeyboardEvent.key</c> value.</param>
    /// <param name="modifiers">Modifiers carried by both the keydown and keyup events.</param>
    /// <param name="options">How far to wait for a navigation the key causes.</param>
    /// <returns><see langword="true"/> when the key was dispatched.</returns>
    public async Task<bool> PressAsync(string key, KeyModifiers modifiers, NavigationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        var input = KeyInputFor(key, modifiers);
        ObjectDisposedException.ThrowIf(_closed, this);

        var captured = await _loop.PostAsync(NavigationRequest? (engine) =>
            PageRuntime.Find(engine) is { } runtime ? PressOnLoop(runtime, input) : null).ConfigureAwait(false);

        if (captured is { } navigation)
        {
            await NavigateCoreAsync(navigation with { Options = options ?? NavigationOptions.Default }).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>Focuses what <paramref name="target"/> names, then presses one key at it.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="key">A <c>KeyboardEvent.key</c> value: a character, or a name such as <c>Escape</c> or <c>ArrowDown</c>.</param>
    /// <param name="modifiers">Modifiers carried by both the keydown and keyup events.</param>
    /// <param name="index">The zero-based match, or a negative offset from the last match.</param>
    /// <param name="options">How far to wait for a navigation the key causes; the defaults when omitted.</param>
    /// <param name="timeout">
    /// How long to wait for a focusable match; 30 seconds when omitted, <see cref="TimeSpan.Zero"/> to look
    /// once, <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> for no ceiling.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a focusable element matched and the key was pressed;
    /// <see langword="false"/> when none did before the timeout, in which case no key is pressed at all.
    /// </returns>
    /// <remarks>
    /// <para>
    /// What a client library's <c>locator.press</c> does: <see cref="FocusAsync(string, int, TimeSpan?)"/>,
    /// then <see cref="PressAsync(string, KeyModifiers, NavigationOptions)"/> — in <b>one</b> turn of the
    /// page's loop, so no timer or promise of the page's can move focus between the two. A <c>focus</c> or
    /// <c>focusin</c> listener that moves focus itself still can, and the key then goes where the page sent
    /// focus, as it would for a user.
    /// </para>
    /// <para>
    /// A match that is not focusable — disabled, not being rendered, inside an <c>inert</c> subtree, or an element
    /// with neither an interactive kind nor a <c>tabindex</c> — is waited past rather than pressed at, because
    /// the key would otherwise reach the body, which is the one thing a caller naming a target did not ask for.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="modifiers"/> carries an undefined bit, or <paramref name="timeout"/> is negative and not
    /// infinite.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public async Task<bool> PressAsync(
        string target,
        string key,
        KeyModifiers modifiers = KeyModifiers.None,
        int index = 0,
        NavigationOptions? options = null,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(key);
        var input = KeyInputFor(key, modifiers);
        var wait = ActionTimeout(timeout);
        ObjectDisposedException.ThrowIf(_closed, this);

        // Parsed once rather than on every look; a target that cannot be parsed matches nothing, ever.
        if (ElementLocator.TryParse(target) is not { } locator)
        {
            return false;
        }

        NavigationRequest? captured = null;
        var pressed = await WaitForAsync(engine =>
        {
            if (PageRuntime.Find(engine) is not { } runtime
                || locator.TryFind(runtime.Dom, runtime.Document, index) is not { } element
                || !FocusController.Focus(runtime.Dom, element))
            {
                return false;
            }

            captured = PressOnLoop(runtime, input);
            return true;
        }, wait).ConfigureAwait(false);

        if (captured is { } navigation)
        {
            await NavigateCoreAsync(navigation with { Options = options ?? NavigationOptions.Default }).ConfigureAwait(false);
        }

        return pressed;
    }

    /// <summary>Focuses what <paramref name="target"/> names, as <c>element.focus()</c> would.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="index">The zero-based match, or a negative offset from the last match.</param>
    /// <param name="timeout">
    /// How long to wait for a focusable match; 30 seconds when omitted, <see cref="TimeSpan.Zero"/> to look
    /// once, <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> for no ceiling.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a focusable element matched and was focused; <see langword="false"/> when
    /// none did before the timeout.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>The focusing steps <c>element.focus()</c> runs, without the interpreter.</b> Focus moves, and the
    /// focus update steps fire <c>blur</c> and <c>focusout</c> at the element losing it, then <c>focus</c> and
    /// <c>focusin</c> at this one — each trusted, each carrying the other as its <c>relatedTarget</c> — and a
    /// text control the user had edited fires <c>change</c> on the way out. Focusing the element that already
    /// has focus fires nothing and answers <see langword="true"/>.
    /// </para>
    /// <para>
    /// <b>The wait is for a focusable match, not merely a present one.</b> An element is focusable when its kind
    /// makes it so (a link with <c>href</c>, a control, a <c>&lt;summary&gt;</c>, an editing host) or when it
    /// carries a valid <c>tabindex</c> — a negative one included, which only removes it from <kbd>Tab</kbd>
    /// order — and when it is not disabled, is being rendered (no <c>display: none</c> on it or an ancestor,
    /// no <c>hidden</c>, no <c>visibility: hidden</c>, no closed <c>&lt;details&gt;</c> around it) and is not inside an <c>inert</c> subtree (its own
    /// attribute, an ancestor's, or an enclosing <c>&lt;iframe&gt;</c>'s). So a
    /// control a framework renders disabled and enables later is focused once it is enabled, and one behind an
    /// <c>inert</c> backdrop is focused once the backdrop goes. The page is looked at from off the loop, so it
    /// goes on running its timers, its promises and its fetches while the wait lasts.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is negative and not infinite.</exception>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> FocusAsync(string target, int index = 0, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        var wait = ActionTimeout(timeout);
        ObjectDisposedException.ThrowIf(_closed, this);

        if (ElementLocator.TryParse(target) is not { } locator)
        {
            return Task.FromResult(false);
        }

        return WaitForAsync(
            engine => PageRuntime.Find(engine) is { } runtime
                && locator.TryFind(runtime.Dom, runtime.Document, index) is { } element
                && FocusController.Focus(runtime.Dom, element),
            wait);
    }

    /// <summary>Takes focus away from what <paramref name="target"/> names, as <c>element.blur()</c> would.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="index">The zero-based match, or a negative offset from the last match.</param>
    /// <param name="timeout">
    /// How long to wait for a match; 30 seconds when omitted, <see cref="TimeSpan.Zero"/> to look once,
    /// <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> for no ceiling.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when an element matched; <see langword="false"/> when none did before the timeout.
    /// </returns>
    /// <remarks>
    /// HTML's unfocusing steps: when the element has focus, focus leaves it for the viewport —
    /// <c>document.activeElement</c> becomes the body — and <c>blur</c> then <c>focusout</c> fire at it, with no
    /// <c>relatedTarget</c>. An element that does not have focus is left alone and still answers
    /// <see langword="true"/>, as <c>element.blur()</c> does nothing for it: what a caller is told is that the
    /// element no longer holds focus, unless a listener gave it back.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is negative and not infinite.</exception>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> BlurAsync(string target, int index = 0, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        var wait = ActionTimeout(timeout);
        ObjectDisposedException.ThrowIf(_closed, this);

        if (ElementLocator.TryParse(target) is not { } locator)
        {
            return Task.FromResult(false);
        }

        return WaitForAsync(engine =>
        {
            if (PageRuntime.Find(engine) is not { } runtime
                || locator.TryFind(runtime.Dom, runtime.Document, index) is not { } element)
            {
                return false;
            }

            FocusController.Blur(runtime.Dom, element);
            return true;
        }, wait);
    }

    private static TimeSpan ActionTimeout(TimeSpan? timeout)
    {
        var value = timeout ?? DefaultActionTimeout;
        return value >= TimeSpan.Zero || value == System.Threading.Timeout.InfiniteTimeSpan
            ? value
            : throw new ArgumentOutOfRangeException(nameof(timeout), value, "Timeout must not be negative unless it is infinite.");
    }

    /// <summary>The dispatcher's description of <paramref name="key"/> held with <paramref name="modifiers"/>.</summary>
    private static KeyOptions KeyInputFor(string key, KeyModifiers modifiers)
    {
        if ((modifiers & ~(KeyModifiers.Alt | KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) != 0)
            throw new ArgumentOutOfRangeException(nameof(modifiers));

        return KeyOptions.For(key) with
        {
            Modifiers = ((modifiers & KeyModifiers.Alt) != 0 ? EventModifiers.Alt : EventModifiers.None)
                | ((modifiers & KeyModifiers.Control) != 0 ? EventModifiers.Control : EventModifiers.None)
                | ((modifiers & KeyModifiers.Meta) != 0 ? EventModifiers.Meta : EventModifiers.None)
                | ((modifiers & KeyModifiers.Shift) != 0 ? EventModifiers.Shift : EventModifiers.None),
        };
    }

    /// <summary>One key down and up at whatever has focus, on the loop, answering the navigation it caused.</summary>
    /// <remarks>
    /// Captured rather than started, for the reason <see cref="ClickAsync(string, int, NavigationOptions)"/>
    /// captures: <kbd>Enter</kbd>'s implicit submission is a navigation this caller can be handed instead of
    /// one that runs off on its own.
    /// </remarks>
    private NavigationRequest? PressOnLoop(PageRuntime runtime, KeyOptions input)
    {
        _capturingNavigation = true;
        _capturedNavigation = null;

        try
        {
            InputDispatcher.DispatchKey(runtime, input, KeyInputKind.KeyDown);
            InputDispatcher.DispatchKey(runtime, input, KeyInputKind.KeyUp);
            return _capturedNavigation;
        }
        finally
        {
            _capturingNavigation = false;
            _capturedNavigation = null;
        }
    }

    /// <summary>Selects the option of a <c>&lt;select&gt;</c> whose value or label is <paramref name="value"/>.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="value">The option's <c>value</c>, or its text when no option carries that value.</param>
    /// <returns><see langword="true"/> when a <c>&lt;select&gt;</c> matched and had such an option.</returns>
    /// <remarks>
    /// The control is focused, the option is selected, and <c>input</c> and <c>change</c> fire in that order,
    /// which is what HTML's <i>send select update notifications</i> says and what every framework's
    /// <c>onChange</c> is bound to.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> SelectAsync(string target, string value) => SelectAsync(target, 0, value);

    /// <summary>Selects an option in the indexed <c>&lt;select&gt;</c> that <paramref name="target"/> names.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="index">The zero-based match, or a negative offset from the last match.</param>
    /// <param name="value">The option's value, or its text when no option carries that value.</param>
    /// <returns><see langword="true"/> when the indexed select matched and had such an option.</returns>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> SelectAsync(string target, int index, string value)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(value);
        ObjectDisposedException.ThrowIf(_closed, this);

        return ActAsync(() => _loop.PostAsync(engine =>
        {
            if (PageRuntime.Find(engine) is not { } runtime || ElementLocator.Find(runtime.Dom, runtime.Document, target, index) is not Element { NamespaceUri: Namespaces.Html, LocalName: "select" } select)
            {
                return false;
            }

            var token = runtime.Dom.CancellationToken;
            var checkpoint = runtime.Dom.NativeReadCheckpoint;
            var work = new DomReadWork(checkpoint, token);
            work.Check();
            var options = select.GetHtmlState()!.GetSelectState(checkpoint, token)!.Options.Snapshot(checkpoint, token);
            Element? option = null;
            foreach (var candidate in options)
            {
                work.Step();
                if (work.Equal(candidate.GetHtmlState()!.GetOptionState(checkpoint, token)!.GetValue(checkpoint, token), value))
                {
                    option = candidate;
                    break;
                }
            }
            if (option is null)
            {
                foreach (var candidate in options)
                {
                    work.Step();
                    if (work.Equal(candidate.GetHtmlState()!.GetOptionState(checkpoint, token)!.GetText(checkpoint, token), value))
                    {
                        option = candidate;
                        break;
                    }
                }
            }
            work.Check();

            if (option is null)
            {
                return false;
            }

            // As FillAsync: a select that cannot take focus is not one a user could choose from.
            if (!FocusController.IsBeingRendered(runtime.Dom, select) || FocusController.IsInInertSubtree(select))
            {
                return false;
            }

            FocusController.Focus(runtime.Dom, select);

            // The option's own activation behaviour, so a selection made here and one made by clicking the
            // option change the same state and fire the same two events at the same element.
            ActivationBehaviors.SelectOption(runtime.Dom, option);
            return true;
        }));
    }

    /// <summary>Selects host files into the file input <paramref name="target"/> names.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="paths">Paths on this machine, in the order they were chosen.</param>
    /// <returns><see langword="true"/> when an <c>&lt;input type=file&gt;</c> matched.</returns>
    /// <remarks>
    /// <para>
    /// This is the file chooser a headless browser does not have: clicking a file input records that a page
    /// asked for a picker nobody could open, and this is what answers instead — the same algorithm the
    /// protocol's <c>DOM.setFileInputFiles</c> and the Playwright adapter's <c>SetInputFilesAsync</c> run,
    /// so neither can make a page do something the other cannot.
    /// </para>
    /// <para>
    /// The page then sees a <c>FileList</c> on <c>input.files</c>, a fake Windows path plus the first file's name
    /// on <c>input.value</c> — HTML's own answer, not a Windows detail — and one <c>input</c> event followed
    /// by one <c>change</c> event, both trusted and both bubbling. A submission of the form carries the
    /// bytes as <c>multipart/form-data</c> parts.
    /// </para>
    /// <para>
    /// <b>The files are read here, before the page is touched.</b> The bytes become a <c>Blob</c> the page
    /// owns, so a file that changes or is deleted afterwards changes nothing; and the read happens off the
    /// page loop, so a slow disk does not spend the page's own turn budget. An input without the
    /// <c>multiple</c> attribute takes the first file and no more, which is what HTML says a user agent must
    /// allow. Passing no paths clears the selection, and still fires both events.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> or <paramref name="paths"/> is null.</exception>
    /// <exception cref="FileNotFoundException">One of the paths names no file.</exception>
    /// <exception cref="IOException">One of the files could not be read.</exception>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> SetInputFilesAsync(string target, IReadOnlyList<string> paths)
        => SetInputFilesAsync(target, 0, paths);

    /// <summary>Selects host files into the indexed file input that <paramref name="target"/> names.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="index">The zero-based match, or a negative offset from the last match.</param>
    /// <param name="paths">Paths on this machine, in the order they were chosen.</param>
    /// <returns><see langword="true"/> when the indexed match was an <c>&lt;input type=file&gt;</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> or <paramref name="paths"/> is null.</exception>
    /// <exception cref="FileNotFoundException">One of the paths names no file.</exception>
    /// <exception cref="IOException">One of the files could not be read.</exception>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> SetInputFilesAsync(string target, int index, IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(paths);
        ObjectDisposedException.ThrowIf(_closed, this);

        var selected = new List<SelectedFile>(paths.Count);

        foreach (var path in paths)
        {
            ArgumentNullException.ThrowIfNull(path, nameof(paths));
            selected.Add(FileSelection.Read(path));
        }

        return SelectFilesAsync(target, index, selected);
    }

    /// <summary>Selects files held in memory into the file input <paramref name="target"/> names.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="files">The files, in the order they were chosen.</param>
    /// <returns><see langword="true"/> when an <c>&lt;input type=file&gt;</c> matched.</returns>
    /// <remarks>
    /// The overload for content with no path — a generated document, a fixture in a resource. Everything
    /// else is as <see cref="SetInputFilesAsync(string, IReadOnlyList{string})"/> describes it.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> or <paramref name="files"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> SetInputFilesAsync(string target, IReadOnlyList<PageFile> files)
        => SetInputFilesAsync(target, 0, files);

    /// <summary>Selects files held in memory into the indexed file input that <paramref name="target"/> names.</summary>
    /// <param name="target">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="index">The zero-based match, or a negative offset from the last match.</param>
    /// <param name="files">The files, in the order they were chosen.</param>
    /// <returns><see langword="true"/> when the indexed match was an <c>&lt;input type=file&gt;</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> or <paramref name="files"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> SetInputFilesAsync(string target, int index, IReadOnlyList<PageFile> files)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(files);
        ObjectDisposedException.ThrowIf(_closed, this);

        var selected = new List<SelectedFile>(files.Count);

        foreach (var file in files)
        {
            ArgumentNullException.ThrowIfNull(file, nameof(files));
            selected.Add(new SelectedFile(
                file.Name,
                file.MimeType,
                file.Content,
                file.LastModified.ToUnixTimeMilliseconds()));
        }

        return SelectFilesAsync(target, index, selected);
    }

    /// <summary>The one place a selection is made, whatever the files came from.</summary>
    private Task<bool> SelectFilesAsync(string target, int index, List<SelectedFile> files)
        => ActAsync(() => _loop.PostAsync(engine =>
        {
            if (PageRuntime.Find(engine) is not { } runtime
                || ElementLocator.Find(runtime.Dom, runtime.Document, target, index) is not Element { NamespaceUri: Namespaces.Html, LocalName: "input" } input
                || !FileSelection.IsFileInput(input))
            {
                return false;
            }

            FileSelection.Update(runtime, input, files);
            return true;
        }));

    /// <summary>Scrolls the page to <paramref name="y"/>, clamped to the document.</summary>
    /// <param name="y">The offset from the top of the document, in CSS pixels.</param>
    /// <remarks>
    /// The scroll is virtual — there is no layout, so the offset is a number every client rectangle subtracts
    /// — and it queues one <c>scroll</c> event at the document, which is what a page's own infinite-scroll
    /// listener is waiting for. <c>scrollX</c> is always zero, because every box is exactly the viewport wide.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task ScrollToAsync(double y)
    {
        ObjectDisposedException.ThrowIf(_closed, this);

        return _loop.PostAsync(engine =>
        {
            PageRuntime.Find(engine)?.Layout.ScrollTo(y);
            return true;
        });
    }

    /// <summary>Waits until an element matching <paramref name="selector"/> is in the document.</summary>
    /// <param name="selector">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="timeout">The ceiling on the wait.</param>
    /// <returns><see langword="true"/> when it appeared, <see langword="false"/> when the timeout won.</returns>
    /// <remarks>
    /// <b>Present, not visible.</b> An element that is in the document but has no box satisfies this: a
    /// visibility question needs a rendering, and this browser has none. The document is looked at every few
    /// milliseconds from off the loop, so the page goes on running its timers, its promises and its fetches
    /// while the wait lasts.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> WaitForSelectorAsync(string selector, TimeSpan timeout) => WaitForSelectorAsync(selector, 0, timeout);

    /// <summary>Waits until the indexed element matching <paramref name="selector"/> is in the document.</summary>
    /// <param name="selector">A target: a CSS selector, a <c>ref=</c> from an accessibility snapshot, or a <c>role=</c>, <c>label=</c> or <c>text=</c> locator, optionally chained with <c>&gt;&gt;</c>.</param>
    /// <param name="index">The zero-based match, or a negative offset from the last match.</param>
    /// <param name="timeout">The ceiling on the wait.</param>
    /// <returns><see langword="true"/> when it appeared, <see langword="false"/> when the timeout won.</returns>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> WaitForSelectorAsync(string selector, int index, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ObjectDisposedException.ThrowIf(_closed, this);

        var locator = ElementLocator.TryParse(selector);
        return WaitForAsync(engine => locator?.TryFind(DomRealm.Of(engine), PageRuntime.Find(engine)?.Document, index) is not null, timeout);
    }

    /// <summary>Waits until <paramref name="text"/> appears in the document's rendered text.</summary>
    /// <param name="text">The text to look for, compared literally.</param>
    /// <param name="timeout">The ceiling on the wait.</param>
    /// <returns><see langword="true"/> when it appeared, <see langword="false"/> when the timeout won.</returns>
    /// <remarks>
    /// The text is the one <see cref="TextAsync"/> answers — the document's <c>innerText</c>, so the contents
    /// of a <c>&lt;script&gt;</c> and of a hidden subtree do not count, and neither does an attribute.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> WaitForTextAsync(string text, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(text);
        ObjectDisposedException.ThrowIf(_closed, this);

        return WaitForAsync(
            engine => PageRuntime.Find(engine)?.Document is { } document
                && PageContent.Text(document, mainContentOnly: false, maxLength: 0).Contains(text, StringComparison.Ordinal),
            timeout);
    }

    /// <summary>Waits until <paramref name="expression"/> answers something truthy in the page.</summary>
    /// <param name="expression">A JavaScript expression, evaluated in the page between looks.</param>
    /// <param name="timeout">The ceiling on the wait.</param>
    /// <returns>
    /// <see langword="true"/> when it became truthy, <see langword="false"/> when the timeout won or the
    /// page closed first.
    /// </returns>
    /// <remarks>
    /// <para>
    /// The general form of the two waits above, for a condition neither an element nor a piece of text can
    /// state — <c>location.pathname === '/next'</c>, a list that has reached a length, a flag a framework
    /// set. It is the same wait: the page is looked at from off the loop, so it goes on running its timers,
    /// its promises and its fetches while this lasts.
    /// </para>
    /// <para>
    /// <b>An expression that throws is not yet true</b>, so
    /// <c>document.querySelector('#x').textContent === 'y'</c> is a usable condition while <c>#x</c> is
    /// still being rendered. If the timeout wins and the last evaluation threw, that failure is what comes
    /// out rather than <see langword="false"/> — a typo in the expression is a failure with a reason, not a
    /// silent wait.
    /// </para>
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> WaitForAsync(string expression, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ObjectDisposedException.ThrowIf(_closed, this);

        return WaitForScriptAsync(expression, argument: null, timeout);
    }
    /// <summary>Looks at the document until <paramref name="condition"/> holds, or until the time runs out.</summary>
    private Task<bool> WaitForAsync(Func<Engine, bool> condition, TimeSpan timeout)
        => WaitForAsync(condition, static satisfied => satisfied, timeout);

    /// <summary>
    /// Reads the document on the loop until <paramref name="match"/>, applied off the loop to the detached
    /// reading, holds — or until the time runs out.
    /// </summary>
    /// <remarks>
    /// The split is where caller code runs: a <see cref="System.Text.RegularExpressions.Regex"/> or a
    /// predicate a caller supplied sees only the CLR value the read returned, on the waiting thread, so it can
    /// neither touch page-loop state nor hold the loop while it runs.
    /// </remarks>
    private async Task<bool> WaitForAsync<T>(Func<Engine, T> read, Func<T, bool> match, TimeSpan timeout)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        while (true)
        {
            // Taken before the look, so a turn that ends while it is posted or running still wakes the wait.
            var turned = Volatile.Read(ref _turnEnded).Task;

            T reading;
            try
            {
                // A look only reads, so a parse waiting for a script answers it too, as a browser's page does.
                reading = await _loop.PostReentrantAsync(engine =>
                {
                    // The look is a turn of its own, and the end of it must not wake the wait that made it.
                    _waitLooking = true;
                    return read(engine);
                }).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) when (_closed)
            {
                return false;
            }
            catch (ExecutionCanceledException) when (_closed)
            {
                return false;
            }
            catch (OperationCanceledException) when (_closed)
            {
                // A look already running when the page closed sees the DOM's cancellation token fire.
                return false;
            }
            if (match(reading))
            {
                return true;
            }

            if (_closed
                || (timeout != System.Threading.Timeout.InfiniteTimeSpan
                    && System.Diagnostics.Stopwatch.GetElapsedTime(started) >= timeout))
            {
                return false;
            }

            // The document only changes in a turn of the loop — a task, a timer, a fetch's completion, a host
            // call — so the next look waits for one to end rather than sleeping a fixed interval. The poll is
            // the ceiling, for what changes off the loop: the request log, a navigation committing.
            await turned.WaitAsync(WaitPoll).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>
    /// Lets the timers due within a frame run before a click lands, as they do while Playwright waits for the
    /// target's box to be stable across two animation frames. Bootstrap ends a collapse's transition on a timer
    /// due 5 ms after it starts, even when the transition lasts nothing, and ignores a toggle until it has: a click
    /// that follows another sooner than a browser can is lost. Nothing is waited for when no timer is that close.
    /// </summary>
    private async Task SettleImminentTimersAsync()
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        bool Settled(Engine engine)
        {
            var remaining = ImminentTimerWindow - System.Diagnostics.Stopwatch.GetElapsedTime(start);
            return engine._webApi?.TimeUntilNextDueTimer() is not { } due || due > remaining;
        }

        bool settled;
        try
        {
            settled = await _loop.PostAsync(Settled).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) when (_closed)
        {
            return;
        }

        if (!settled)
        {
            await WaitForAsync(Settled, done => done, FrameSettleTimeout).ConfigureAwait(false);
        }
    }

    /// <summary>How close a timer must be due for a click to let it run first: a frame.</summary>
    private static readonly TimeSpan ImminentTimerWindow = TimeSpan.FromMilliseconds(16);

    /// <summary>The longest a click waits for a pending frame: a few frames' worth, for a loop that is busy.</summary>
    private static readonly TimeSpan FrameSettleTimeout = TimeSpan.FromMilliseconds(100);

    /// <summary>Completed, and replaced, at the end of every turn of the loop that was not a wait's own look.</summary>
    private TaskCompletionSource _turnEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Whether the turn now ending was a wait's look; written and read on the loop thread only.</summary>
    private bool _waitLooking;

    /// <summary>Wakes every wait parked on the turn that just ended; called on the loop thread.</summary>
    private void SignalTurnEnded()
    {
        if (_waitLooking)
        {
            _waitLooking = false;
            return;
        }

        Interlocked.Exchange(ref _turnEnded, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    }
    /// <summary>
    /// Runs an action's attempt, and repeats it while it answers <see langword="false"/> and the context's
    /// <see cref="BrowserContextOptions.ActionTimeout"/> lasts.
    /// </summary>
    /// <remarks>
    /// An attempt answers <see langword="false"/> only when it did nothing — no match, a match that is not being
    /// rendered or not editable, an element on top of it — so repeating it is what a user waiting for the page
    /// to be ready does. Between two attempts the page runs: the look is posted to the loop like any other.
    /// </remarks>
    private async Task<bool> ActAsync(Func<Task<bool>> attempt)
    {
        if (await attempt().ConfigureAwait(false))
        {
            return true;
        }

        return await ActRetryAsync(attempt).ConfigureAwait(false);
    }

    private async Task<bool> ActRetryAsync(Func<Task<bool>> attempt)
    {
        var timeout = Context.ActionTimeout;
        if (timeout <= TimeSpan.Zero)
        {
            return false;
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (!_closed && (timeout == System.Threading.Timeout.InfiniteTimeSpan || System.Diagnostics.Stopwatch.GetElapsedTime(started) < timeout))
        {
            // Taken after the attempt, whose own turn has ended by now, so only the page's next turn wakes it.
            var turned = Volatile.Read(ref _turnEnded).Task;
            await turned.WaitAsync(WaitPoll).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            try
            {
                if (await attempt().ConfigureAwait(false))
                {
                    return true;
                }
            }
            catch (ObjectDisposedException) when (_closed)
            {
                return false;
            }
        }

        return false;
    }

}
