#nullable enable

using Jint.Native;
using Jint.Runtime;
using Jint.Tests.Runtime.Debugger;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>s += t</c> extends the string in place, without allocating a new value, while the declarative binding that
/// produced it is the only place that holds it (see <see cref="JsString.ConcatenatedString"/>). That is sound only
/// if every route a value takes out of a binding ends the ownership first. Each case here builds an owned string,
/// takes it out of its binding by one route, appends to the binding again, and checks the copy kept its text. Each
/// one fails if the marking on its route is removed.
/// </summary>
public class StringAppendInPlaceTests
{
    [Theory]
    [InlineData("function f() { var s = 'a'; s += 'b'; s += 'c'; var t = s; s += 'd'; return t; } f()", "abc", TestDisplayName = "identifier read of a slot")]
    [InlineData("function f() { var s = 'a'; var held = []; for (var i = 0; i < 3; i++) { s += 'b'; held.push(s); } s += 'c'; return held.join('|'); } f()", "ab|abb|abbb", TestDisplayName = "identifier read of a slot through its cached lane")]
    [InlineData("function f() { var s = 'a'; s += 'b'; s += 'c'; var get = function () { return s; }; var t = get(); s += 'd'; return t; } f()", "abc", TestDisplayName = "closure read")]
    [InlineData("function f() { var s = 'a'; var get = function () { return s; }; var held = []; for (var i = 0; i < 3; i++) { s += 'b'; held.push(get()); } s += 'c'; return held.join('|'); } f()", "ab|abb|abbb", TestDisplayName = "closure read through its cached lane")]
    [InlineData("function f() { var s = 'a'; s += 'b'; s += 'c'; var t = s; (function () { s += 'd'; })(); return t + '|' + s; } f()", "abc|abcd", TestDisplayName = "closure append")]
    [InlineData("function make() { var s = 'a'; return { add: function (x) { s += x; }, read: function () { return s; } }; } var held = []; for (var i = 0; i < 3; i++) { var m = make(); m.add('b'); m.add('c'); held.push(m.read()); m.add('d'); held.push(m.read()); } held.join('|')", "abc|abcd|abc|abcd|abc|abcd", TestDisplayName = "closure read of a new environment at a warmed site")]
    [InlineData("'use strict'; String.prototype.self = function () { return this; }; function f() { var s = 'a'; s += 'b'; s += 'c'; var t = s.self(); s += 'd'; return t; } f()", "abc", TestDisplayName = "method receiver")]
    [InlineData("function f(s) { s += 'b'; s += 'c'; var t = arguments[0]; s += 'd'; return t; } f('a')", "abc", TestDisplayName = "mapped arguments object")]
    [InlineData("function f(s) { eval(''); s += 'b'; s += 'c'; var t = arguments[0]; s += 'd'; return t; } f('a')", "abc", TestDisplayName = "mapped arguments object, dictionary binding")]
    [InlineData("function f() { var s = 'a'; s += 'b'; s += 'c'; var t = eval('s'); s += 'd'; return t; } f()", "abc", TestDisplayName = "direct eval reads a local")]
    [InlineData("function f() { eval(\"var s = 'a'; s += 'b'; s += 'c'; 0;\"); var t = s; s += 'd'; return t; } f()", "abc", TestDisplayName = "eval-declared variable")]
    [InlineData("function f() { var fns = []; for (let s = 'x', i = 0; i < 2; i++) { if (i === 0) { s += 'a'; } fns.push({ append: () => { s += 'z'; }, read: () => s }); } fns[0].append(); return fns[1].read() + '|' + fns[0].read(); } f()", "xa|xaz", TestDisplayName = "per-iteration let copy")]
    [InlineData("function f() { var s = 'a'; s += 'b'; var x = (s += 'c'); s += 'd'; return x; } f()", "abc", TestDisplayName = "value of the += expression assigned")]
    [InlineData("function f() { eval(''); var s = 'a'; s += 'b'; var x = (s += 'c'); s += 'd'; return x; } f()", "abc", TestDisplayName = "value of the += expression assigned, dictionary binding")]
    [InlineData("function f() { var s = 'a'; var x = (s += 'b'); s += 'c'; return x; } f()", "ab", TestDisplayName = "value of a += that created the string, assigned")]
    [InlineData("function f() { eval(''); var s = 'a'; var x = (s += 'b'); s += 'c'; return x; } f()", "ab", TestDisplayName = "value of a += that created the string, assigned, dictionary binding")]
    [InlineData("function id(v) { return v; } function f() { var s = 'a'; s += 'b'; var held = id(s += 'c'); s += 'd'; return held; } f()", "abc", TestDisplayName = "value of the += expression as an argument")]
    [InlineData("function f() { var s = 'a'; s += 'b'; s += 'c'; var t = (s ??= 'q'); s += 'd'; return t; } f()", "abc", TestDisplayName = "value of a ??= that keeps the binding's string")]
    [InlineData("function f() { var s = 'a'; s += 'b'; s += 'c'; var t = (s ||= 'q'); s += 'd'; return t; } f()", "abc", TestDisplayName = "value of a ||= that keeps the binding's string")]
    [InlineData("function f() { var s = 'a'; s += 'b'; var t; s += (t = s, 'c'); s += 'd'; return t; } f()", "ab", TestDisplayName = "right-hand side reads the slot")]
    [InlineData("function f() { eval(''); var s = 'a'; s += 'b'; var t; s += (t = s, 'c'); s += 'd'; return t; } f()", "ab", TestDisplayName = "right-hand side reads the dictionary binding")]
    [InlineData("function f() { eval(''); var s = 'a'; s += 'b'; s += (s = 'z', 'c'); return s; } f()", "abc", TestDisplayName = "right-hand side reassigns the dictionary binding")]
    [InlineData("function f() { var s = 'a'; s += 'b'; var t = s; s += ''; s += 'c'; return t; } f()", "ab", TestDisplayName = "an empty append claims nothing")]
    [InlineData("function f() { eval(''); var s = 'a'; s += 'b'; var t = s; s += ''; s += 'c'; return t; } f()", "ab", TestDisplayName = "an empty append claims nothing in a dictionary binding")]
    [InlineData("function f() { var held = 'a'.concat('b'); var s = held; s += ''; s += 'c'; return held; } f()", "ab", TestDisplayName = "an empty append to a string nothing owns")]
    [InlineData("function f() { eval(''); var held = 'a'.concat('b'); var s = held; s += ''; s += 'c'; return held; } f()", "ab", TestDisplayName = "an empty append to a string nothing owns, dictionary binding")]
    [InlineData("function f() { var t = ''; t += 'a'; t += 'b'; var held = t; var s = { valueOf() { return held; } }; s += ''; s += 'c'; return held; } f()", "ab", TestDisplayName = "an object whose valueOf returns a shared string")]
    [InlineData("function f() { eval(''); var t = ''; t += 'a'; t += 'b'; var held = t; var s = { valueOf() { return held; } }; s += ''; s += 'c'; return held; } f()", "ab", TestDisplayName = "an object whose valueOf returns a shared string, dictionary binding")]
    [InlineData("function f() { var t = ''; t += 'a'; t += 'b'; var held = t; var s = Object.create(null); s.toString = function () { return held; }; s += ''; s += 'c'; return held; } f()", "ab", TestDisplayName = "a null-prototype object whose toString returns a shared string")]
    [InlineData("function f() { var held = 'a'.concat('b'); var s = { valueOf() { return held; } }; s += ''; s += 'c'; return held; } f()", "ab", TestDisplayName = "an object whose valueOf returns a string nothing owns")]
    [InlineData("function f() { eval(''); var held = 'a'.concat('b'); var s = { valueOf() { return held; } }; s += ''; s += 'c'; return held; } f()", "ab", TestDisplayName = "an object whose valueOf returns a string nothing owns, dictionary binding")]
    public void ACopyTakenOutOfTheBindingKeepsItsText(string script, string expected)
    {
        var engine = new Engine();

        engine.Evaluate(script).AsString().Should().Be(expected);
    }

    /// <summary>
    /// A compound assignment reads its left operand before it runs its right-hand side
    /// (https://tc39.es/ecma262/#sec-assignment-operators-runtime-semantics-evaluation), so what the right-hand side
    /// appends to the same variable is not in the result. The append extends the very string that was read, which is
    /// still the one its binding owns, so neither its identity nor its ownership tells: only its length does.
    /// </summary>
    [Theory]
    [InlineData("function f() { let s = 'x'; s += 'a'; function g() { s += 'b'; return 'c'; } s += g(); return s; } f()", "xac")]
    [InlineData("function f() { let s = 'x'; s += 'a'; function g() { s += 'b'; return 'c'; } var v = (s += g()); return v + '|' + s; } f()", "xac|xac")]
    [InlineData("function f() { eval(''); var s = 'x'; s += 'a'; function g() { s += 'b'; return 'c'; } s += g(); return s; } f()", "xac")]
    [InlineData("function f() { eval(''); var s = 'x'; s += 'a'; function g() { s += 'b'; return 'c'; } var v = (s += g()); return v + '|' + s; } f()", "xac|xac")]
    [InlineData("function f() { eval(\"var s = 'x'; s += 'a'; 0;\"); s += (function () { s += 'b'; return 'c'; })(); return s; } f()", "xac")]
    [InlineData("function f() { let s = 'x'; s += 'a'; (function () { s += (s += 'b', 'c'); })(); return s; } f()", "xac")]
    [InlineData("function f() { let s = 'x'; s += 'a'; s += { toString() { s += 'b'; return 'c'; } }; return s; } f()", "xac")]
    [InlineData("function f() { eval(''); var s = 'x'; s += 'a'; s += { toString() { s += 'b'; return 'c'; } }; return s; } f()", "xac")]
    [InlineData("function f() { let s = 'x'; s += 'a'; var o = { get p() { s += 'b'; return 'c'; } }; s += o.p; return s; } f()", "xac")]
    [InlineData("function f() { let s = 'x'; s += 'a'; s += eval(\"s += 'b'; 'c'\"); return s; } f()", "xac")]
    [InlineData("function f() { let s = 'x', t; s += 'a'; s += (s += 'b', t = s, 'c'); return t + '|' + s; } f()", "xab|xac")]
    [InlineData("function f() { let s = 'x'; s += 'a'; s += (s += 'b', ''); return s; } f()", "xa")]
    [InlineData("function f() { eval(''); var s = 'x'; s += 'a'; s += (s += 'b', ''); return s; } f()", "xa")]
    [InlineData("function f() { let s = ''; s += ''; s += (s += 'b', 'c'); return s; } f()", "c")]
    [InlineData("function f() { eval(''); var s = ''; s += ''; s += (s += 'b', ''); return s + '|' + s.length; } f()", "|0")]
    [InlineData("function f() { let s = 'x'; s += 'a'; s += (s += (s += 'b', 'c'), 'd'); return s; } f()", "xad")]
    [InlineData("function f() { let s = 'x'; s += 'a'; for (let i = 0; i < 3; i++) s += (s += 'b', i); return s; } f()", "xa012")]
    [InlineData("function f() { let s = 'x'; s += 'a'; s += (s += 'b', 'c'); var held = s; s += 'd'; s += 'e'; return held + '|' + s; } f()", "xac|xacde")]
    [InlineData("function f() { let s = 'x'; s += 'a'; try { s += (s += 'b', (() => { throw 1; })()); } catch { } return s; } f()", "xab")]
    [InlineData("function f() { let s = '1'; s += '2'; s -= (s += '3', 0); return s; } f()", "12")]
    [InlineData("function f() { let s = '1'; s += '2'; var v = (s *= (s += '3', 1)); return v + '|' + s; } f()", "12|12")]
    [InlineData("function f() { let s = '1'; s += '2'; s |= (s += '3', 0); return s; } f()", "12")]
    [InlineData("function f() { let s = '1'; s += '2'; s **= (s += '3', 1); return s; } f()", "12")]
    public void ARightHandSideThatAppendsToTheVariableDoesNotReachTheResult(string script, string expected)
    {
        var engine = new Engine();

        TypeConverter.ToString(engine.Evaluate(script)).Should().Be(expected);
    }

    /// <summary>
    /// The text the left operand had is found again behind appends that filled its chunk and started others, at every
    /// length around the first chunks' ends. The <c>'!'</c> goes after that text, and the string can be appended to again.
    /// </summary>
    [Theory]
    [InlineData("let s = '';")]
    [InlineData("eval(''); var s = '';")]
    public void ALongAppendByTheRightHandSideDoesNotReachTheResult(string declaration)
    {
        var engine = new Engine();
        engine.Execute($$"""
            function f(before, inside) {
                {{declaration}}
                for (var i = 0; i < before; i++) s += String.fromCharCode(97 + i % 26);
                s += (function () { for (var i = 0; i < inside; i++) s += '0123456789'; return '!'; })();
                s += '?';
                return s;
            }
            """);

        const string Alphabet = "abcdefghijklmnopqrstuvwxyz";
        for (var before = 2; before < 80; before++)
        {
            var text = string.Concat(Enumerable.Range(0, before).Select(i => Alphabet[i % 26]));
            foreach (var inside in new[] { 1, 5, 300 })
            {
                engine.Invoke("f", before, inside).AsString().Should().Be(text + "!?");
            }
        }
    }

    /// <summary>
    /// A generator's appends never extend in place (its frame can suspend, so its <c>+=</c> reads its operand as
    /// usual), and what it yields is a value like any other: a later append inside the generator, or by a closure
    /// over its variable, leaves every string already handed out as it was.
    /// </summary>
    [Fact]
    public void StringsAGeneratorYieldedKeepTheirText()
    {
        var engine = new Engine();

        engine.Evaluate("""
            function* g() { var s = 'a'; s += 'b'; s += 'c'; yield [s, () => { s += 'X'; }]; s += 'd'; s += 'e'; yield s; }
            var it = g();
            var [first, append] = it.next().value;
            append();
            var second = it.next().value;
            append();
            first + '|' + second
            """).AsString().Should().Be("abc|abcXde");
    }

    /// <summary>
    /// A debugger reading a local through its scope hands the value to the host, so it ends the ownership too.
    /// </summary>
    [Theory]
    [InlineData("function f() { var s = 'a'; s += 'b'; s += 'c'; debugger; s += 'd'; return s; } var r = f();", TestDisplayName = "ADebuggerScopeReadKeepsItsText(slot binding)")]
    [InlineData("function f() { eval(''); var s = 'a'; s += 'b'; s += 'c'; debugger; s += 'd'; return s; } var r = f();", TestDisplayName = "ADebuggerScopeReadKeepsItsText(dictionary binding)")]
    public void ADebuggerScopeReadKeepsItsText(string script)
    {
        JsValue? held = null;
        TestHelpers.TestAtBreak(
            engine => engine.Execute(script),
            (engine, info) => held = info.CurrentScopeChain[0].GetBindingValue("s"));

        held!.AsString().Should().Be("abc");
    }

    /// <summary>
    /// A binding that owned a string comes to hold a number: through a numeric compound assignment and an increment,
    /// and through a <c>+=</c> whose right-hand side makes the binding own a string after the lane read its number and
    /// before it stores the unboxed result, which leaves the owned flag on the number. Every read and append after
    /// that sees the number, whichever reader comes first (the identifier read's cached write-back, or the reference
    /// path's <c>ReadSlotSlow</c> for <c>typeof</c>, a closure or eval code), and the strings built from it later keep
    /// their text.
    /// </summary>
    [Theory]
    [InlineData("function f() { var s = ''; s += '1'; s += '2'; s -= 0; s += 1; s++; return s; } f()", "14", TestDisplayName = "ABindingThatOwnedAStringCanHoldANumber(numeric compound assignment and increment)")]
    [InlineData("function f() { var s = 0; s += (function () { s = ''; s += 'a'; s += 'b'; return 1; })(); var a = s; var b = typeof s; var c = (function () { return s; })(); s += 'x'; s += 'y'; var u = s; s += 'z'; return a + '|' + b + '|' + c + '|' + u + '|' + s; } f()", "1|number|1|1xy|1xyz", TestDisplayName = "ABindingThatOwnedAStringCanHoldANumber(read back through the identifier's write-back, then typeof and a closure)")]
    [InlineData("function f() { var s = 0; s += (function () { s = ''; s += 'a'; s += 'b'; return 1; })(); var b = typeof s; var a = s; s += 'x'; return b + '|' + a + '|' + s; } f()", "number|1|1x", TestDisplayName = "ABindingThatOwnedAStringCanHoldANumber(read first through typeof)")]
    [InlineData("function f() { var s = 0; s += (function () { s = ''; s += 'a'; s += 'b'; return 1; })(); var d = (function () { return eval('s'); })(); s += 'x'; return d + '|' + s; } f()", "1|1x", TestDisplayName = "ABindingThatOwnedAStringCanHoldANumber(read first by eval code)")]
    [InlineData("function f() { var s = 0; s += (function () { s = ''; s += 'a'; s += 'b'; return 1; })(); var t = s; s += 'x'; s += 'y'; var u = s; s += 'z'; return typeof t + ':' + t + '|' + u + '|' + s; } f()", "number:1|1xy|1xyz", TestDisplayName = "ABindingThatOwnedAStringCanHoldANumber(right-hand side makes the binding own a string)")]
    [InlineData("function f() { var s = 0; s += (function () { s = ''; s += 'a'; s += 'b'; return 1; })(); var v = (s += 'x'); s += 'y'; var u = s; s += 'z'; return v + '|' + u + '|' + s; } f()", "1x|1xy|1xyz", TestDisplayName = "ABindingThatOwnedAStringCanHoldANumber(then a += whose value is used)")]
    [InlineData("function f() { var s = 0; s += (function () { s = ''; s += 'a'; s += 'b'; return 1; })(); s++; s += 2; return s; } f()", "4", TestDisplayName = "ABindingThatOwnedAStringCanHoldANumber(then numeric updates)")]
    public void ABindingThatOwnedAStringCanHoldANumber(string script, string expected)
    {
        var engine = new Engine();

        engine.Evaluate(script).ToString().Should().Be(expected);
    }

    /// <summary>
    /// The premise of every case above, and the guard against a later change silently falling back to a new value
    /// per append: a one-character append to a function local, or to a variable a direct eval declared, allocates
    /// only its share of the characters' storage.
    /// </summary>
    [Theory]
    [InlineData("function f(n) { var s = ''; for (var i = 0; i < n; i++) { s += 'x'; } return s.length; } f(n)", TestDisplayName = "AnAppendToABindingThatOwnsItsStringAllocatesNoValue(slot binding)")]
    [InlineData("function outer() { eval(\"var s = ''\"); return function (n) { for (var i = 0; i < n; i++) { s += 'x'; } return s.length; }; } var f = outer(); f(n)", TestDisplayName = "AnAppendToABindingThatOwnsItsStringAllocatesNoValue(eval-declared dictionary binding)")]
    [InlineData("function f(n) { var s = 'x'; for (var i = 0; i < s.length && i < n; i++) { s += 'x'; } return s.length; } f(n)", TestDisplayName = "AnAppendToABindingThatOwnsItsStringAllocatesNoValue(loop bounded by the string's length)")]
    public void AnAppendToABindingThatOwnsItsStringAllocatesNoValue(string script)
    {
        var perAppend = AllocatedBytesPerAppend(script);
        if (perAppend is null)
        {
            return;
        }

        // A value object is 48 bytes on 64-bit; the characters cost two bytes each plus their chunks' headers.
        perAppend.Value.Should().BeLessThan(12, "the append extends the string the binding owns rather than allocating a value");
    }

    /// <summary>
    /// The other side: a property is not a binding, so nothing can prove it is the only holder of its string, and each
    /// append allocates a new value. If this ever measures near zero, something extended a string anyone could hold.
    /// </summary>
    [Fact]
    public void AnAppendToAPropertyAllocatesANewValue()
    {
        var perAppend = AllocatedBytesPerAppend("function f(n) { var o = { p: '' }; for (var i = 0; i < n; i++) { o.p += 'x'; } return o.p.length; } f(n)");
        if (perAppend is null)
        {
            return;
        }

        perAppend.Value.Should().BeInRange(40, 64, "each append to a property allocates one immutable value");
    }

    private static double? AllocatedBytesPerAppend(string script)
    {
        if (!GCPolyfills.TryGetAllocatedBytesForCurrentThread(out _))
        {
            // supported on every runtime this suite executes on; see StringConcatenationTests
            return null;
        }

        var engine = new Engine();
        var prepared = Engine.PrepareScript(script);

        // warm the handler tree and the call-site caches, so what is measured is the loop and not reaching it
        engine.SetValue("n", 64);
        engine.Evaluate(prepared);

        long Measure(int iterations)
        {
            engine.SetValue("n", iterations);
            GC.Collect();
            GCPolyfills.TryGetAllocatedBytesForCurrentThread(out var before);
            engine.Evaluate(prepared);
            GCPolyfills.TryGetAllocatedBytesForCurrentThread(out var after);
            return after - before;
        }

        var small = Measure(20_000);
        var large = Measure(40_000);
        return (double) (large - small) / 20_000;
    }
}
