#nullable enable

using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// A loop whose body has only simple statements, <c>if</c> and jumps runs them without a completion each. These tests pin
/// that such bodies take that way, whatever the kind of loop, and that nobody can tell.
/// </summary>
public class LoopBodyTests
{
    /// <summary>
    /// Keeps every loop on the general path, because it has to be asked before each statement.
    /// </summary>
    private sealed class AskedForEachStatement : Constraint
    {
        public override void Check()
        {
        }

        public override void Reset()
        {
        }
    }

    private sealed class AskedAtARate : Constraint
    {
        public int Checks { get; private set; }

        public override bool IsAmortizable => true;

        public override void Check() => Checks++;

        public override void Reset()
        {
        }
    }

    private const string Prelude = """
        var log = [];
        function iterable(n, onReturn) {
            return {
                [Symbol.iterator]() {
                    var i = 0;
                    return {
                        next() { return { done: i >= n, value: i++ }; },
                        return() { log.push('return'); if (onReturn) onReturn(); return {}; },
                    };
                },
            };
        }
        function attempt(f) {
            try { return 'value ' + f(); } catch (e) { return 'error ' + e + ' ' + (e && e.stack); }
        }

        """;

    private static Engine CreateEngine(string body, bool general)
    {
        var engine = new Engine(options =>
        {
            if (general)
            {
                options.AddConstraint(new AskedForEachStatement());
            }
        });
        engine.SetValue("hostThrows", new Action(static () => throw new InvalidOperationException("host")));
        engine.Execute(Prelude + "function run(n) { " + body + " }");
        return engine;
    }

    private static string Outcome(string body, bool general)
    {
        var engine = CreateEngine(body, general);

        string result;
        try
        {
            result = engine.Evaluate("attempt(() => run(5))").ToString();
        }
        catch (InvalidOperationException e)
        {
            result = e.Message + " at " + (JintException.TryGetJavaScriptLocation(e, out var location) ? location.ToString() : "?");
        }

        return result + " | " + engine.Evaluate("log.join()");
    }

    [TestCase("let s = ''; for (let i = 0; i < n; i++) { if (i === 1) continue; if (i === 3) break; s += i; } return s;", "value 02 | ")]
    [TestCase("let s = ''; for (var i = 0; i < n; i++) { if (i === 1) { s += 'x'; continue; } else if (i === 3) { s += 'y'; break; } s += i; } return s + i;", "value 0x2y3 | ")]
    [TestCase("for (let i = 0; ; i++) { if (i > n) return i; }", "value 6 | ")]
    [TestCase("for (let i = 0; ; i++) if (i > n) return i;", "value 6 | ")]
    [TestCase("let i = 0; for (;;) { if (++i > n) break; } return i;", "value 6 | ")]
    [TestCase("let i = 0; while (true) { i++; if (i > n) break; } return i;", "value 6 | ")]
    [TestCase("let i = 0, s = ''; while (i < n) { i++; if (i % 2) continue; s += i; } return s;", "value 24 | ")]
    [TestCase("let i = 0; do { i++; if (i === 2) continue; if (i === 4) return i; } while (i < n);", "value 4 | ")]
    [TestCase("let i = 0; do { i++; continue; } while (i < n); return i;", "value 5 | ")]
    [TestCase("let i = 0; do { break; } while (i++ < n); return i;", "value 0 | ")]
    [TestCase("let i = 0; do break; while (i++ < n); return i;", "value 0 | ")]
    [TestCase("for (const x of iterable(n)) { if (x === 1) continue; log.push(x); if (x === 3) break; }", "value undefined | 0,2,3,return")]
    [TestCase("for (const x of iterable(n)) { if (x === 2) return x; }", "value 2 | return")]
    [TestCase("for (const x of iterable(n)) { log.push(x); }", "value undefined | 0,1,2,3,4")]
    [TestCase("for (const x of iterable(n)) { const y = x * 2; if (y > 5) return y; log.push(y); }", "value 6 | 0,2,4,return")]
    [TestCase("for (var k in { a: 1, b: 2, c: 3 }) { if (k === 'b') continue; log.push(k); } return k;", "value c | a,c")]
    [TestCase("for (const k in { a: 1, b: 2, c: 3 }) { const v = k + k; if (v === 'bb') break; log.push(v); }", "value undefined | aa")]
    [TestCase("for (const [a, b] of [[1, 2], [3, 4]]) { const c = a + b; if (c < 4) continue; log.push(c); }", "value undefined | 7")]
    [TestCase("a: b: for (let i = 0; i < n; i++) { log.push(i); if (i < 2) continue a; if (i < 3) continue b; break a; }", "value undefined | 0,1,2,3")]
    [TestCase("a: for (const x of iterable(2)) { for (const y of iterable(3, () => log.push('inner'))) { log.push(y); if (y === 1) continue a; } }", "value undefined | 0,1,return,inner,0,1,return,inner")]
    [TestCase("a: for (let i = 0; i < 3; i++) { let j = 0; while (true) { log.push(j); if (j++ === i) break a; } }", "value undefined | 0")]
    [TestCase("for (const x of iterable(n)) { if (x === 1) throw 'thrown'; }", "error thrown undefined | return")]
    [TestCase("let i = 0; while (true) { if (i++ > 2) throw i; }", "error 4 undefined | ")]
    [TestCase("for (let i = 0; i < n; i++) { try { for (const x of iterable(n)) { const y = x + i; if (y === 2) throw y; } } catch (e) { log.push(e); } if (i === 1) break; }", "value undefined | return,2,return,2")]
    [TestCase("try { for (const x of iterable(n, () => missing())) { if (x === 1) throw x; } } catch (e) { return e; }", "value 1 | return")]
    [TestCase("const t = 'outer'; try { while (true) { const t = 1; throw t; } } catch (e) { return e + t; }", "value 1outer | ")]
    [TestCase("function f(x) { log.push(x); return 7; } for (const x of iterable(n)) { const y = x; if (y === 1) return f(y); }", "value 7 | 1,return")]
    [TestCase("'use strict'; function f(k) { while (true) { if (k === 0) return 'end'; return f(k - 1); } } return f(20);", "value end | ")]
    [TestCase("let s = ''; for (let i = 0; i < 3; i++) { for (let j = 0; j < n; j++) { if (j === i) break; if (j === 1) continue; s += i + '' + j + ' '; } } return s;", "value 10 20  | ")]
    [TestCase("for (let i = 0; i < n; i++) { let j = 0; while (true) { if (i + j > 4) return i + ',' + j; if (j++ === 1) break; } }", "value 4,1 | ")]
    [TestCase("let i = 0; do { for (const x of iterable(3)) { log.push(x); if (x === i) break; } } while (++i < 2); return i;", "value 2 | 0,return,0,1,return")]
    [TestCase("for (const x of iterable(3)) for (const y of iterable(2)) if (y) return x + y;", "value 1 | return,return")]
    [TestCase("for (const x of iterable(3)) { for (const k in { a: 1, b: 2 }) { if (k === 'b') throw k + x; } }", "error b0 undefined | return")]
    [TestCase("for (const x of iterable(3, () => missing())) { while (true) { if (x === 1) throw x; break; } }", "error 1 undefined | return")]
    [TestCase("for (let i = 0; i < n; i++) { if (i === 2) { do { continue; } while (false); break; } log.push(i); }", "value undefined | 0,1")]
    [TestCase("'use strict'; function f(k) { while (true) { for (;;) { if (k === 0) return 'end'; return f(k - 1); } } } return f(20);", "value end | ")]
    public void AJumpEndsThePassAsItAlwaysDid(string body, string expected)
    {
        Outcome(body, general: false).Should().Be(expected);
        Outcome(body, general: true).Should().Be(expected);
    }

    [TestCase("let i = 0, s = 0; while (i < n) { const t = i; i++; if (t === 2) continue; s += t; } return s;", "value 8 | ")]
    [TestCase("let i = 0; do { let t; log.push(t); t = i; i++; } while (i < 2);", "value undefined | ,")]
    [TestCase("const t = 1; let i = 0; while (i < t * 2) { const t = 10; i++; log.push(t); } return t;", "value 1 | 10,10")]
    [TestCase("const t = 1; let i = 0; do { const t = 10; if (i < 0) break; i++; } while (i < t * 2); return i;", "value 2 | ")]
    [TestCase("const t = 1; for (let i = 0; i < 4; i += t) { const t = 10; if (i === 2) continue; log.push(i + t); }", "value undefined | 10,11,13")]
    [TestCase("const t = [1, 2]; for (const x of t) { const t = x * 2; log.push(t); } return t.length;", "value 2 | 2,4")]
    [TestCase("let i = 0; const t = 'outer'; while (i < 1) { const t = 1; if (i++ === 0) break; } return t;", "value outer | ")]
    [TestCase("const t = 'outer'; try { while (true) { const t = 1; null.x; } } catch { return t; }", "value outer | ")]
    [TestCase("const t = 'outer'; try { for (const x of iterable(1, () => log.push(t))) { const t = 1; null.x; } } catch { return t; }", "value outer | return,outer")]
    [TestCase("const t = 'outer'; for (const x of iterable(1, () => log.push(t))) { const t = 1; if (t) break; } return t;", "value outer | return,outer")]
    [TestCase("function f(k) { let i = 0, s = ''; while (i < 2) { const t = k + '.' + i; i++; if (k > 0) s += f(k - 1); s += t + ' '; } return s; } return f(1);", "value 0.0 0.1 1.0 0.0 0.1 1.1  | ")]
    [TestCase("const get = []; let i = 0; while (i < 3) { const t = i++; get.push(() => t); } return get.map(f => f()).join();", "value 0,1,2 | ")]
    [TestCase("const get = []; for (const x of [1, 2]) { get.push(() => x); if (x > 1) break; } return get.map(f => f()).join();", "value 1,2 | ")]
    [TestCase("const get = []; let i = 0; while (get.push(() => i) < 3) { const t = i; i++; } return get.map(f => f()).join();", "value 2,2,2 | ")]
    [TestCase("let i = 0, s = 'a'; while (i < 2) { let t = s; t += 'b'; i++; log.push(t, s); }", "value undefined | ab,a,ab,a")]
    [TestCase("const t = 'outer'; try { while (true) { const t = 1; if (t) return 1; } } finally { log.push(t); }", "value 1 | outer")]
    // and in a block inside the body, which has a scope of its own
    [TestCase("const t = 'outer'; let s = ''; for (let i = 0; i < 3; i++) { if (i === 1) { const t = i; s += t; } else { s += t; } } return s;", "value outer1outer | ")]
    [TestCase("for (let i = 0; i < 2; i++) { if (i >= 0) { let t; log.push(t); t = i; } }", "value undefined | ,")]
    [TestCase("const t = 'outer'; for (let i = 0; i < 4; i++) { if (i > 0) { const t = i; if (t === 1) continue; if (t === 3) break; log.push(t); } log.push(t); }", "value undefined | outer,2,outer")]
    [TestCase("const t = 'outer'; try { while (true) { if (n) { const t = 1; return t; } } } finally { log.push(t); }", "value 1 | outer")]
    [TestCase("const t = 'outer'; try { while (true) { if (n) { const t = 1; throw t; } } } catch (e) { return e + t; }", "value 1outer | ")]
    [TestCase("const t = 'outer'; try { while (true) { if (n) { const t = 1; null.x; } } } catch { return t; }", "value outer | ")]
    [TestCase("const t = 'outer'; try { while (true) { if (n) { const t = null.x; } } } catch { return t; }", "value outer | ")]
    [TestCase("const t = 'outer'; for (let i = 0; i < 2; i++) { try { if (i >= 0) { const t = i; if (t) { const t = 'deep'; null.x; } log.push(t); } } catch { log.push(t); } }", "value undefined | 0,outer")]
    [TestCase("const t = 'outer'; for (const x of iterable(1, () => log.push(t))) { if (n) { const t = x; throw t; } }", "error 0 0 | return,outer")]
    [TestCase("const t = 'outer'; for (const x of iterable(1, () => log.push(t))) { if (n) { const t = x; break; } }", "value undefined | return,outer")]
    [TestCase("const get = []; for (let i = 0; i < 3; i++) { if (i !== 1) { const t = i * 10; get.push(() => t); } } return get.map(f => f()).join();", "value 0,20 | ")]
    [TestCase("const get = []; var i = 0; while (i < 3) { if (n) { let t = i++; get.push(() => t++); } } get[0](); return get.map(f => f()).join();", "value 1,1,2 | ")]
    [TestCase("function f(k) { let s = ''; for (let i = 0; i < 2; i++) { if (i >= 0) { const t = k + '.' + i; if (k > 0) s += f(k - 1); s += t + ' '; } } return s; } return f(1);", "value 0.0 0.1 1.0 0.0 0.1 1.1  | ")]
    [TestCase("for (let i = 0; i < 2; i++) { { const t = i; { let t = 'deep'; log.push(t); } log.push(t); } { var v = i; } log.push(v); }", "value undefined | deep,0,0,deep,1,1")]
    [TestCase("let s = 0; for (let i = 0; i < 2; i++) { if (n) { const { a, b: [c = 5] } = { a: i, b: [] }; s += a + c; } } return s;", "value 11 | ")]
    [TestCase("let s = 0; for (let i = 0; i < 2; i++) { if (n) { const a = 1, b = 1, c = 1, d = 1, e = 1, f = 1, g = 1, h = 1, j = 1, k = 1, l = 1, m = 1, o = 1, p = 1, q = 1, r = 1, t = i; s += a + r + t; } } return s;", "value 5 | ")]
    [TestCase("for (let i = 0; i < 2; i++) { if (n) { const t = i; log.push(eval('t + 1')); } }", "value undefined | 1,2")]
    [TestCase("const t = 'o'; let s = ''; for (let i = 0; i < 2; i++) { const t = i; for (let j = 0; j < 2; j++) { const t = 'i' + j; s += t; } s += t; } return s + t;", "value i0i10i0i11o | ")]
    [TestCase("const get = []; for (let i = 0; i < 2; i++) { for (let j = 0; j < 2; j++) { get.push(() => i * 10 + j); } } return get.map(f => f()).join();", "value 0,1,10,11 | ")]
    [TestCase("const t = 'outer'; try { while (true) { const t = 1; for (const x of [1]) { const t = 2; null.x; } } } catch { return t; }", "value outer | ")]
    [TestCase("function f(k) { let s = ''; for (let i = 0; i < 2; i++) { const a = k + i; for (let j = 0; j < 1; j++) { const b = a + j; if (k > 0) s += f(k - 1); s += b; } } return s; } return f(1);", "value 011012 | ")]
    public void ADeclarationInTheBodyIsNewInEveryPass(string body, string expected)
    {
        Outcome(body, general: false).Should().Be(expected);
        Outcome(body, general: true).Should().Be(expected);
    }

    [TestCase("let i = 0; while (i < n) { if (i++ === 1) { log.push(t); } const t = i; }")]
    [TestCase("let i = 0; while (i < n) { const t = t; }")]
    [TestCase("for (const x of iterable(n)) { if (x === 1) t; const t = x; }")]
    [TestCase("while (true) { const t = 1; t = 2; }")]
    [TestCase("for (const x of iterable(n)) { const t = x; if (t === 1) { t = 2; } }")]
    [TestCase("for (const x of iterable(n)) { x = 1; }")]
    [TestCase("for (const x of iterable(n)) { if (x === 1) missing(); }")]
    [TestCase("for (const x of iterable(n)) { const t = x; if (t === 1) return null.y; }")]
    [TestCase("for (const x of iterable(n)) { if (x === 1) throw new Error('made here'); }")]
    [TestCase("for (const x of iterable(n)) { const v = x * 1n; }")]
    [TestCase("for (const x of iterable(n)) {\n log.push(x);\n const v = Symbol() + 1; }")]
    [TestCase("for (const x of iterable(n)) {\n log.push(x);\n new Array(-1); }")]
    [TestCase("for (const x of iterable(n)) {\n log.push(x);\n x in 1; }")]
    [TestCase("for (const x of iterable(n)) {\n log.push(x);\n Object.defineProperty(1); }")]
    [TestCase("let i = 0; while (true) { const t = i++; if (t > 1)\n return Symbol() + 1; }")]
    [TestCase("for (const x of iterable(n, () => missing())) { if (x === 1) null.y; }")]
    [TestCase("for (const x of iterable(n, () => missing())) { if (x === 1) break; }")]
    [TestCase("for (const x of iterable(n, () => missing())) {\n if (x === 1)\n hostThrows(); }")]
    [TestCase("let i = 0; while (true) { const t = i++;\n if (t > 1)\n hostThrows(); }")]
    [TestCase("for (let i = 0; i < n; i++) {\n i;\n 1n + i; }")]
    [TestCase("for (let i = 0; i < n; i++) {\n const t = 1n + i; }")]
    [TestCase("let i = 0; while (i < n)\n 1n + i;")]
    [TestCase("let i = 0; do { i++;\n if (i * 1n) { i; } } while (i < n);")]
    [TestCase("for (let i = 0; i < n; i++) {\n if (n.a.b) continue; }")]
    [TestCase("while (true) { if (n) {\n log.push(1);\n t;\n const t = 1; } }")]
    [TestCase("while (true) { if (n) {\n const t = t; } }")]
    [TestCase("while (true) { if (n) {\n const t = 1;\n t = 2; } }")]
    [TestCase("while (true) { if (n) {\n const t = 1;\n Symbol() + t; } }")]
    [TestCase("while (true) { if (n) {\n const t = Symbol() + 1; } }")]
    [TestCase("while (true) { if (n) {\n const t = 1;\n hostThrows(); } }")]
    [TestCase("while (true) { if (n) {\n const t = 1;\n throw new Error('made here'); } }")]
    [TestCase("while (true) {\n {\n n;\n Symbol() + 1; } }")]
    // an error raised without an engine is placed at the statement in the innermost block
    [TestCase("while (true) { if (n < 0) break;\n Symbol() + 1; }")]
    [TestCase("while (true) { if (n < 0) break;\n if (n)\n Symbol() + 1; }")]
    [TestCase("while (true) { if (n < 0) break;\n if (n) {\n n++;\n Symbol() + 1; } }")]
    [TestCase("while (true) { if (n < 0) break;\n if (n) {\n return Symbol() + 1; } }")]
    [TestCase("while (true) { if (n < 0) break;\n if (n) {\n if (n)\n throw Symbol() + 1; } }")]
    [TestCase("while (true)\n if (n < 0) break; else\n Symbol() + 1;")]
    [TestCase("while (true)\n if (n < 0) break; else {\n return Symbol() + 1; }")]
    [TestCase("for (let i = 0; i < n; i++, Symbol() + 1) {\n if (n < 0) break; }")]
    [TestCase("let i = 0; do {\n if (i++ > 1) continue; } while (i < n || Symbol() + 1);")]
    [TestCase("for (const x of iterable(n, () => missing()))\n if (x === 1)\n Symbol() + 1;")]
    [TestCase("for (const x of iterable(n, () => missing())) {\n if (x === 1) {\n Symbol() + 1; } }")]
    [TestCase("for (const x of iterable(n, () => missing())) {\n if (x === 1)\n return Symbol() + 1; }")]
    [TestCase("for (const x of iterable(n, () => { throw 'return'; })) {\n if (x === 1)\n throw new Error('body'); }")]
    [TestCase("for (const x of iterable(n, () => { throw 'return'; })) {\n if (x === 1) {\n null.y; } }")]
    [TestCase("for (const x of iterable(n, () => { throw 'return'; })) {\n if (x === 1)\n return 1; }")]
    [TestCase("function f() {\n throw 'deep'; } for (const x of iterable(n, () => missing())) {\n if (x === 1)\n f(); }")]
    // an error in the head of the loop is not placed in the body that ran before it
    [TestCase("for (const { a = Symbol() + 1 } of [{ a: 1 }, {}]) {\n a;\n a; }")]
    [TestCase("while (Symbol() + 1) {\n n;\n n; }")]
    [TestCase("for (let i = 0; i < n; i++, Symbol() + 1) {\n i;\n i; }")]
    // the missing super() is found at the end of the constructor, and is placed at what ran last
    [TestCase("class P { } class C extends P { constructor(p) {\n if (p) super();\n for (var j = 0; ; j++) {\n if (j > 2)\n break;\n log.push(j); }\n } } new C(0);")]
    [TestCase("class P { } class C extends P { constructor(p) {\n if (p) super();\n var j = 0; while (true) {\n log.push(j);\n if (j++ > 2)\n break; }\n } } new C(0);")]
    [TestCase("class P { } class C extends P { constructor(p) {\n if (p) super();\n for (var j = 0; j < 3; j++) {\n if (j > 1)\n continue;\n log.push(j); }\n } } new C(0);")]
    [TestCase("class P { } class C extends P { constructor(p) {\n if (p) super();\n for (const j of [0, 1, 2]) {\n if (j > 1)\n continue;\n log.push(j); }\n } } new C(0);")]
    [TestCase("class P { } class C extends P { constructor(p) {\n if (p) super();\n for (const j of [0, 1, 2]) {\n if (j > 1)\n break;\n log.push(j); }\n } } new C(0);")]
    public void AnErrorIsTheSameOneAtTheSamePlace(string body)
    {
        var outcome = Outcome(body, general: false);
        outcome.Should().Be(Outcome(body, general: true));
        outcome.Should().NotStartWith("value");

        HostLocation(body, general: false).Should().Be(HostLocation(body, general: true));
    }

    /// <summary>
    /// Where the host reads that the error was, when no script catches it.
    /// </summary>
    private static string HostLocation(string body, bool general)
    {
        var exception = Caught.Exception(() => CreateEngine(body, general).Evaluate("run(5)"));
        exception.Should().NotBeNull();
        return JintException.TryGetJavaScriptLocation(exception!, out var location) ? location.ToString() : "?";
    }

    /// <summary>
    /// A limit that is checked at a rate counts the three statements of each of these bodies, once for the whole pass. On the
    /// general path the block counts as well, which shows that these loops do not take it.
    /// </summary>
    [TestCase("for (let i = 0; i < n; i++) { if (i < 0) break; s = i; s = i; }")]
    [TestCase("for (let i = 0; i < n; i++) { if (i < 0) continue; s = i; s = i; }")]
    [TestCase("for (let i = 0; i < n; i++) { if (i < 0) return; s = i; s = i; }")]
    [TestCase("for (let i = 0; i < n; i++) { if (i < 0) throw 1; s = i; s = i; }")]
    [TestCase("for (let i = 0; ; i++) { if (i === n) break; s = i; s = i; }")]
    [TestCase("for (let i = 0; i < n; i++) { const t = i; if (t < 0) { s++; break; } s = t; }")]
    [TestCase("for (var i = 0; i < n; i++) { const t = i; if (t < 0) break; s = t; }")]
    [TestCase("let i = 0; while (true) { if (i === n) break; s = i; i++; }")]
    [TestCase("let i = 0; while (i < n) { const t = i; if (t < 0) break; i++; }")]
    [TestCase("let i = 0; do { const t = i; if (t < 0) return; i++; } while (i < n);")]
    [TestCase("for (const x of list) { s = x; s = x; s = x; }")]
    [TestCase("for (const x of list) { const t = x; if (t < 0) break; s = t; }")]
    [TestCase("for (const k in list) { const t = k; if (t === '') break; s = t; }")]
    [TestCase("for (let i = 0; i < n; i++) { if (i < 0) { const t = i; s = t; } s = i; s = i; }")]
    [TestCase("for (let i = 0; i < n; i++) { { var t = i; } s = t; s = i; }")]
    public void APassCountsTheStatementsOfItsBody(string loop)
    {
        // Every 22nd pass takes the 64 steps below zero.
        CountChecks(loop, 6_400, general: false).Should().BeInRange(6_400 / 22 - 1, 6_400 / 22 + 5);
        CountChecks(loop, 6_400, general: true).Should().BeGreaterThanOrEqualTo(6_400 * 4 / 64);
    }

    /// <summary>
    /// However long the body is, a limit that is checked at a rate waits for fewer than 64 statements and one pass.
    /// </summary>
    [TestCase("for (let i = 0; i < n; i++) { BODY }")]
    [TestCase("for (var i = 0; i < n; i++) { const t = i; if (t < 0) break; BODY }")]
    [TestCase("let i = 0; while (true) { if (i++ === n) break; BODY }")]
    [TestCase("let i = 0; do { BODY } while (++i < n);")]
    [TestCase("for (const x of list) { if (x < 0) return; BODY }")]
    [TestCase("for (const k in list) { BODY }")]
    [TestCase("for (let i = 0; i < n; i++) { if (i >= 0) { BODY } }")]
    [TestCase("for (let i = 0; i < n; i++) { for (let j = 0; j < 1; j++) { BODY } }")]
    public void ALongPassDoesNotPutOffALimit(string loop)
    {
        const int Passes = 20;
        CountChecks(loop.Replace("BODY", string.Concat(Enumerable.Repeat("s++; ", 400))), Passes, general: false).Should().BeGreaterThanOrEqualTo(Passes);
        CountChecks(loop.Replace("BODY", string.Concat(Enumerable.Repeat("s++; ", 40))), Passes, general: false).Should().BeGreaterThanOrEqualTo(Passes / 2);
    }

    /// <summary>
    /// A pass with a loop in it counts that loop as one statement and its declaration as another, and the passes of that loop count their own. On the
    /// general path each statement asks, and the block of a body as well.
    /// </summary>
    [TestCase("for (let i = 0; i < n; i++) { for (let j = 0; j < 2; j++) { s = i; s = j; } s = i; }", 7)]
    [TestCase("let i = 0; while (i < n) { i++; for (const x of [1, 2]) { s = x; s = i; } }", 6)]
    [TestCase("for (const x of list) { let j = 0; do { j++; s = x; } while (j < 2); }", 6)]
    public void APassCountsALoopInItOnce(string loop, int statements)
    {
        CountChecks(loop, 6_400, general: false).Should().BeInRange(6_400 * statements / 72, 6_400 * statements / 64 + 5);
        CountChecks(loop, 6_400, general: true).Should().BeGreaterThan(6_400 * (statements + 1) / 64);
    }

    private static int CountChecks(string loop, int passes, bool general)
    {
        var rate = new AskedAtARate();
        var engine = new Engine(options =>
        {
            options.AddConstraint(rate);
            if (general)
            {
                options.AddConstraint(new AskedForEachStatement());
            }
        });
        engine.Execute("var list = Array.from({ length: " + passes + " }, (_, i) => i); function run(n) { let s = 0; " + loop + " return s; }");

        var before = rate.Checks;
        engine.Execute("run(" + passes + ");");
        return rate.Checks - before;
    }

    /// <summary>
    /// The variable keeps a number as it is, and every pass has the same environment.
    /// </summary>
    [TestCase("for (let i = 0; i < n; i++) { const t = i * 2; if (t < 0) break; s = t; }")]
    [TestCase("for (var i = 0; i < n; i++) { const t = i * 2; s = t; }")]
    [TestCase("let i = 0; while (i < n) { let t = i * 2; if (t < 0) break; s = t; i++; }")]
    [TestCase("let i = 0; do { const t = i * 2; s = t; i++; } while (i < n);")]
    [TestCase("for (const x of list) { const t = x * 2; if (t < 0) continue; s = t; }")]
    [TestCase("for (let i = 0; i < n; i++) { if (i >= 0) { const t = i * 2; s = t; } }")]
    [TestCase("let i = 0; while (i < n) { const u = i * 2; i++; if (u >= 0) { const t = u * 2; if (t < 0) break; s = t; } }")]
    [TestCase("for (const x of list) { { let t = x * 2; s = t; } }")]
    [TestCase("for (let i = 0; i < n; i++) { const t = i * 2; for (let j = 0; j < 2; j++) { const u = t; if (u < 0) break; s = u; } }")]
    [TestCase("let i = 0; while (i < n) { const t = i * 2; i++; do { const u = t; s = u; } while (s < 0); }")]
    [NonParallelizable]
    public void ADeclarationInTheBodyAllocatesNothing(string loop)
    {
        const int N = 20_000;
        var engine = new Engine();
        engine.Execute("var list = Array.from({ length: " + N + " }, (_, i) => i); function run(n) { let s = 0; " + loop + " return s; }");
        var run = engine.GetValue("run");
        engine.Invoke(run, N);
        engine.Invoke(run, N);

        var before = GC.GetAllocatedBytesForCurrentThread();
        engine.Invoke(run, N);
        ((GC.GetAllocatedBytesForCurrentThread() - before) / (double) N).Should().BeLessThan(2);
    }

    [Test]
    public void TheValueOfALoopThatEndsEarlyIsKeptWhereItCanBeSeen()
    {
        var engine = new Engine();
        engine.Evaluate("for (var i = 0; i < 5; i++) { i + 2; break; }").Should().Be(2);
        engine.Evaluate("(function () { return eval('while (true) { 3; break; }'); })()").Should().Be(3);
        engine.Evaluate("eval('for (const x of [1, 2, 3]) { const t = x; t * 10; break; }')").Should().Be(10);
    }
}
