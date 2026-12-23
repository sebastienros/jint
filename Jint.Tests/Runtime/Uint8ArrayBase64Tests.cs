namespace Jint.Tests.Runtime;

/// <summary>
/// Test262 covers <c>Uint8Array.prototype.toBase64</c> and <c>fromBase64</c> thoroughly, but it runs on
/// net10.0 only — so the downlevel encoding path has never been executed by anything. <c>Jint.Tests</c> is
/// the one suite that also runs on net472, where it binds Jint's net462 asset, which is why these live here.
/// <para>
/// Every expectation is computed from <see cref="Convert"/> on the running framework rather than written out,
/// so the assertions say "the built-in agrees with the BCL's own base64" instead of restating one particular
/// implementation's output. That keeps them meaningful if the encoder underneath is ever swapped.
/// </para>
/// </summary>
public class Uint8ArrayBase64Tests
{
    private readonly Engine _engine = new();

    private static readonly byte[][] Inputs =
    [
        // empty, then each remainder-mod-3, so all three padding shapes are covered
        [],
        [1],
        [1, 2],
        [1, 2, 3],
        // 0xFB/0xFF/0xBF are the byte patterns that produce '+' and '/', the two characters the alphabets differ on
        [0xFB, 0xFF],
        [0xFB, 0xFF, 0xBF],
        [0xFB, 0xFF, 0xBF, 0xFB, 0xFF, 0xBF],
        // every byte value, and something long enough to leave a block-at-a-time encoder nowhere to hide
        [.. Enumerable.Range(0, 256).Select(i => (byte) i)],
        [.. Enumerable.Range(0, 1000).Select(i => (byte) (i * 7))],
    ];

    private static string Literal(byte[] bytes) => "new Uint8Array([" + string.Join(",", bytes.Select(b => b.ToString())) + "])";

    [Fact]
    public void EncodesWhatTheBclEncodes()
    {
        foreach (var bytes in Inputs)
        {
            var because = $"input of {bytes.Length} bytes";
            var base64 = Convert.ToBase64String(bytes);
            var base64Url = base64.Replace('+', '-').Replace('/', '_');
            var literal = Literal(bytes);

            _engine.Evaluate($"{literal}.toBase64()").AsString().Should().Be(base64, because);
            _engine.Evaluate($"{literal}.toBase64({{ omitPadding: true }})").AsString().Should().Be(base64.TrimEnd('='), because);
            _engine.Evaluate($"{literal}.toBase64({{ alphabet: 'base64url' }})").AsString().Should().Be(base64Url, because);
            _engine.Evaluate($"{literal}.toBase64({{ alphabet: 'base64url', omitPadding: true }})").AsString().Should().Be(base64Url.TrimEnd('='), because);
        }
    }

    /// <summary>
    /// A view is encoded from its own first byte, not from the first one of its buffer, and up to its own end.
    /// </summary>
    [Fact]
    public void EncodesTheBytesOfAViewInsideItsBuffer()
    {
        foreach (var bytes in Inputs)
        {
            var because = $"input of {bytes.Length} bytes";
            var base64 = Convert.ToBase64String(bytes);
            _engine.Execute($"var view = {Literal([9, 8, 7, .. bytes, 6, 5])}.subarray(3, -2);");

            _engine.Evaluate("view.toHex()").AsString().Should().Be(string.Concat(bytes.Select(b => b.ToString("x2"))), because);
            _engine.Evaluate("view.toBase64()").AsString().Should().Be(base64, because);
            _engine.Evaluate("view.toBase64({ alphabet: 'base64url' })").AsString().Should().Be(base64.Replace('+', '-').Replace('/', '_'), because);
            _engine.GetValue("view").AsUint8Array().Should().Equal(bytes, because);
        }
    }

    /// <summary>
    /// A view is written from its own first byte and only up to its end, also with what was decoded before an error.
    /// </summary>
    [Theory]
    [InlineData("setFromHex('0a0b0c0d')", "4/2", "1,10,11,4")]
    [InlineData("setFromBase64('CgsMDQ==')", "0/0", "1,2,3,4")]
    [InlineData("setFromBase64('Cg==')", "4/1", "1,10,3,4")]
    [InlineData("setFromHex('0azz')", "SyntaxError", "1,10,3,4")]
    public void DecodesIntoAViewInsideItsBuffer(string call, string expected, string expectedBuffer)
    {
        _engine.Execute($$"""
            var all = new Uint8Array([1, 2, 3, 4]);
            var outcome;
            try { var r = all.subarray(1, 3).{{call}}; outcome = r.read + '/' + r.written; } catch (e) { outcome = e.name; }
            """);

        _engine.Evaluate("outcome").AsString().Should().Be(expected);
        _engine.Evaluate("all.join()").AsString().Should().Be(expectedBuffer);
    }

    [Theory]
    [InlineData("new Uint8Array(buffer)", "01020304", "AQIDBA==")]
    [InlineData("new Uint8Array(buffer, 2)", "0304", "AwQ=")]
    [InlineData("new Uint8Array(buffer, 1, 2)", "0203", "AgM=")]
    [InlineData("new Uint8Array(buffer, 4)", "", "")]
    [InlineData("new Uint8Array(buffer, 4, 0)", "", "")]
    [InlineData("new Uint8Array(buffer, 1).subarray(1, 3)", "0304", "AwQ=")]
    public void EncodesAViewFromItsByteOffset(string view, string hex, string base64)
    {
        _engine.Execute($"var buffer = new Uint8Array([1, 2, 3, 4]).buffer; var view = {view};");

        _engine.Evaluate("view.toHex()").AsString().Should().Be(hex);
        _engine.Evaluate("view.toBase64()").AsString().Should().Be(base64);
    }

    /// <summary>
    /// A view without a length of its own ends where its resizable buffer ends, and has no bytes to give once the buffer
    /// ends before it.
    /// </summary>
    [Fact]
    public void EncodesALengthTrackingViewUpToTheEndOfItsBuffer()
    {
        _engine.Execute("""
            var buffer = new ArrayBuffer(4, { maxByteLength: 8 });
            new Uint8Array(buffer).set([1, 2, 3, 4]);
            var view = new Uint8Array(buffer, 2);
            var fixed = new Uint8Array(buffer, 1, 2);
            function encoded() {
                return [view, fixed].map(v => { try { return v.toHex() + ' ' + v.toBase64(); } catch (e) { return e.name; } }).join();
            }
            """);

        _engine.Evaluate("encoded()").AsString().Should().Be("0304 AwQ=,0203 AgM=");
        _engine.Evaluate("buffer.resize(6); new Uint8Array(buffer).set([5, 6], 4); encoded()").AsString().Should().Be("03040506 AwQFBg==,0203 AgM=");
        _engine.Evaluate("buffer.resize(2); encoded()").AsString().Should().Be(" ,TypeError");
        _engine.Evaluate("buffer.resize(1); encoded()").AsString().Should().Be("TypeError,TypeError");
    }

    [Fact]
    public void RoundTripsThroughEveryAlphabetAndPaddingCombination()
    {
        string[] optionSets = ["{}", "{ omitPadding: true }", "{ alphabet: 'base64url' }", "{ alphabet: 'base64url', omitPadding: true }"];

        foreach (var bytes in Inputs)
        {
            var literal = Literal(bytes);
            foreach (var options in optionSets)
            {
                var because = $"{bytes.Length} bytes encoded with {options}";
                var alphabet = options.Contains("base64url") ? "{ alphabet: 'base64url' }" : "{}";
                var decoded = _engine.Evaluate($"Array.from(Uint8Array.fromBase64({literal}.toBase64({options}), {alphabet}))").AsArray();

                decoded.Length.Should().Be((uint) bytes.Length, because);
                for (var i = 0; i < bytes.Length; i++)
                {
                    decoded[(uint) i].AsNumber().Should().Be(bytes[i], because);
                }
            }
        }
    }

    /// <summary>
    /// The alphabets stay separate: the characters one uses are rejected by the other.
    /// </summary>
    [Theory]
    [InlineData("'+/8='", "{ alphabet: 'base64url' }")]
    [InlineData("'-_8='", "{}")]
    public void RejectsTheOtherAlphabetsCharacters(string input, string options)
    {
        Invoking(() => _engine.Evaluate($"Uint8Array.fromBase64({input}, {options})"))
            .Should().Throw<Jint.Runtime.JavaScriptException>();
    }

    /// <summary>
    /// Both methods answer with <i>OrdinaryObjectCreate(%Object.prototype%)</i>
    /// (https://tc39.es/ecma262/#sec-uint8array.prototype.setfrombase64,
    /// https://tc39.es/ecma262/#sec-uint8array.prototype.setfromhex). The Object constructor stood there instead, so the
    /// result was an object that inherited <c>keys</c> and <c>assign</c> (sebastienros/jint#4982).
    /// </summary>
    [Theory]
    [InlineData("setFromBase64('Zm9v')", """{"read":4,"written":3}""")]
    [InlineData("setFromHex('666f6f')", """{"read":6,"written":3}""")]
    public void TheResultIsAnOrdinaryObject(string call, string json)
    {
        _engine.Execute("var result = new Uint8Array(3)." + call + ";");

        _engine.Evaluate("Object.getPrototypeOf(result) === Object.prototype").AsBoolean().Should().BeTrue();
        _engine.Evaluate("[String(result), result instanceof Object, result.constructor === Object, typeof result.keys, typeof result.name].join()").AsString()
            .Should().Be("[object Object],true,true,undefined,undefined");
        _engine.Evaluate("JSON.stringify(result)").AsString().Should().Be(json);
        _engine.Evaluate("Reflect.ownKeys(result).join()").AsString().Should().Be("read,written");
        _engine.Evaluate("Object.values(Object.getOwnPropertyDescriptors(result)).every(d => d.writable && d.enumerable && d.configurable)").AsBoolean().Should().BeTrue();
        _engine.Evaluate("Object.isExtensible(result)").AsBoolean().Should().BeTrue();
    }

    /// <summary>The prototype comes from the realm of the function, not of its caller.</summary>
    [Theory]
    [InlineData("setFromBase64", "Zm9v")]
    [InlineData("setFromHex", "666f6f")]
    public void TheResultsPrototypeIsOfTheFunctionsRealm(string method, string input)
    {
        _engine.Evaluate($$"""
            new ShadowRealm().evaluate("Object.getPrototypeOf(new Uint8Array(3).{{method}}('{{input}}')) === Object.prototype");
            """).AsBoolean().Should().BeTrue();
    }
}
