#if NET8_0_OR_GREATER
using System.Runtime.InteropServices;
using Jint.Extensions;
using Jint.Native;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;

namespace Jint.WebApi.Crypto;

/// <summary>
/// The eight fields a JSON Web Key describes an RSA private key by —
/// https://www.rfc-editor.org/rfc/rfc7518#section-6.3.2 and, for the first two, #section-6.3.1 — each one
/// the big-endian magnitude of the value, which is what base64url is applied to.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct RsaJwkPrivateFields(
    byte[] N,
    byte[] E,
    byte[] D,
    byte[] P,
    byte[] Q,
    byte[] Dp,
    byte[] Dq,
    byte[] Qi);

/// <summary>
/// The members of a <c>JsonWebKey</c> dictionary that this engine's algorithms use —
/// https://w3c.github.io/webcrypto/#JsonWebKey-dictionary, whose fields are those of
/// https://www.rfc-editor.org/rfc/rfc7517 and https://www.rfc-editor.org/rfc/rfc7518.
/// </summary>
/// <remarks>
/// <para>
/// A documented simplification: the dictionary declares eighteen members and this reads the seventeen an
/// <c>oct</c>, an <c>RSA</c> or an <c>EC</c> key can be described by — <c>alg</c>, <c>crv</c>, <c>d</c>,
/// <c>dp</c>, <c>dq</c>, <c>e</c>, <c>ext</c>, <c>k</c>, <c>key_ops</c>, <c>kty</c>, <c>n</c>, <c>p</c>,
/// <c>q</c>, <c>qi</c>, <c>use</c>, <c>x</c> and <c>y</c>. The one left is <c>oth</c>, so a getter on it is
/// not invoked where a browser's WebIDL conversion would invoke it and could raise a <c>TypeError</c> from
/// converting its value. The specification's own note covers the difference: "fields that are not explicitly
/// referred to in the key import procedures for an algorithm are ignored".
/// </para>
/// <para>
/// <c>oth</c>'s absence is worth naming, because a JWK carrying it describes an RSA key with more than two
/// prime factors and the five CRT fields read here then describe only the first two. Nothing silently
/// succeeds: the parameters are handed to the platform's own RSA importer, which validates them against
/// <c>n</c> and refuses the mismatch, so such a key is a <c>DataError</c> rather than a key that is quietly
/// wrong.
/// </para>
/// <para>
/// The seventeen that <i>are</i> read are read in lexicographical order, which is the order WebIDL converts a
/// dictionary's members in, so a JWK built out of getters sees them run in the order a browser runs them.
/// </para>
/// </remarks>
internal sealed class JsonWebKeyData
{
    private static readonly JsString _algKey = new("alg");
    private static readonly JsString _crvKey = new("crv");
    private static readonly JsString _dKey = new("d");
    private static readonly JsString _dpKey = new("dp");
    private static readonly JsString _dqKey = new("dq");
    private static readonly JsString _eKey = new("e");
    private static readonly JsString _extKey = new("ext");
    private static readonly JsString _kKey = new("k");
    private static readonly JsString _keyOpsKey = new("key_ops");
    private static readonly JsString _ktyKey = new("kty");
    private static readonly JsString _nKey = new("n");
    private static readonly JsString _pKey = new("p");
    private static readonly JsString _qKey = new("q");
    private static readonly JsString _qiKey = new("qi");
    private static readonly JsString _useKey = new("use");
    private static readonly JsString _xKey = new("x");
    private static readonly JsString _yKey = new("y");

    /// <summary>
    /// The shape <c>exportKey("jwk")</c> answers with for a symmetric key. Both algorithms set every one of
    /// the five, and WebIDL converts a dictionary to an object in lexicographical order of its members —
    /// https://webidl.spec.whatwg.org/#es-dictionary — so one layout describes both and
    /// <c>Object.keys(jwk)</c> is stable.
    /// </summary>
    private static readonly JsObjectLayout _octExportLayout = JsObjectLayout.CreateBuilder()
        .Add("alg")
        .Add("ext")
        .Add("k")
        .Add("key_ops")
        .Add("kty")
        .Build();

    /// <summary>
    /// The shape <c>exportKey("jwk")</c> answers with for an RSA <i>public</i> key: the two members Section
    /// 6.3.1 of JSON Web Algorithms defines, plus the four every export carries, in lexicographical order.
    /// </summary>
    private static readonly JsObjectLayout _rsaPublicExportLayout = JsObjectLayout.CreateBuilder()
        .Add("alg")
        .Add("e")
        .Add("ext")
        .Add("key_ops")
        .Add("kty")
        .Add("n")
        .Build();

    /// <summary>
    /// The shape <c>exportKey("jwk")</c> answers with for an RSA <i>private</i> key: the public members plus
    /// the six of Section 6.3.2, again in lexicographical order.
    /// </summary>
    private static readonly JsObjectLayout _rsaPrivateExportLayout = JsObjectLayout.CreateBuilder()
        .Add("alg")
        .Add("d")
        .Add("dp")
        .Add("dq")
        .Add("e")
        .Add("ext")
        .Add("key_ops")
        .Add("kty")
        .Add("n")
        .Add("p")
        .Add("q")
        .Add("qi")
        .Build();

    /// <summary>
    /// The shape <c>exportKey("jwk")</c> answers with for an elliptic-curve <i>public</i> key: the three
    /// members Section 6.2.1 of JSON Web Algorithms defines, plus the three every export carries — again in
    /// lexicographical order.
    /// </summary>
    /// <remarks>
    /// <b>There is no <c>alg</c>.</b> The RSA export steps set one and the ECDSA and ECDH export steps
    /// deliberately do not: an EC key's curve is in <c>crv</c>, and for ECDSA the hash is not a property of
    /// the key at all, so there is nothing an <c>alg</c> could truthfully name. Import still reads the field
    /// when it is present — a JOSE document carries <c>ES256</c> — which is why the two directions are not
    /// symmetric here and are symmetric for RSA. It is what a browser exports too.
    /// </remarks>
    private static readonly JsObjectLayout _ecPublicExportLayout = JsObjectLayout.CreateBuilder()
        .Add("crv")
        .Add("ext")
        .Add("key_ops")
        .Add("kty")
        .Add("x")
        .Add("y")
        .Build();

    /// <summary>
    /// The shape <c>exportKey("jwk")</c> answers with for an elliptic-curve <i>private</i> key: the public
    /// members plus <c>d</c> of Section 6.2.2.1, in lexicographical order.
    /// </summary>
    private static readonly JsObjectLayout _ecPrivateExportLayout = JsObjectLayout.CreateBuilder()
        .Add("crv")
        .Add("d")
        .Add("ext")
        .Add("key_ops")
        .Add("kty")
        .Add("x")
        .Add("y")
        .Build();

    /// <summary>The <c>alg</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? Alg { get; private set; }

    /// <summary>The <c>crv</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? Crv { get; private set; }

    /// <summary>The <c>d</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? D { get; private set; }

    /// <summary>The <c>dp</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? Dp { get; private set; }

    /// <summary>The <c>dq</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? Dq { get; private set; }

    /// <summary>The <c>e</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? E { get; private set; }

    /// <summary>The <c>ext</c> field, or <see langword="null"/> when it is not present.</summary>
    internal bool? Ext { get; private set; }

    /// <summary>The <c>k</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? K { get; private set; }

    /// <summary>The <c>key_ops</c> field, or <see langword="null"/> when it is not present.</summary>
    internal List<string>? KeyOps { get; private set; }

    /// <summary>The <c>kty</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? Kty { get; private set; }

    /// <summary>The <c>n</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? N { get; private set; }

    /// <summary>The <c>p</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? P { get; private set; }

    /// <summary>The <c>q</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? Q { get; private set; }

    /// <summary>The <c>qi</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? Qi { get; private set; }

    /// <summary>The <c>use</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? Use { get; private set; }

    /// <summary>The <c>x</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? X { get; private set; }

    /// <summary>The <c>y</c> field, or <see langword="null"/> when it is not present.</summary>
    internal string? Y { get; private set; }

    /// <summary>
    /// Converts the ECMAScript object a script passed as <c>keyData</c> to the dictionary.
    /// </summary>
    internal static JsonWebKeyData Read(CryptoContext context, ObjectInstance source, string what)
    {
        var jwk = new JsonWebKeyData
        {
            Alg = ReadString(source, _algKey),
            Crv = ReadString(source, _crvKey),
            D = ReadString(source, _dKey),
            Dp = ReadString(source, _dpKey),
            Dq = ReadString(source, _dqKey),
            E = ReadString(source, _eKey),
            Ext = ReadBoolean(source, _extKey),
            K = ReadString(source, _kKey),
            KeyOps = ReadStringSequence(context, source, what),
            Kty = ReadString(source, _ktyKey),
            N = ReadString(source, _nKey),
            P = ReadString(source, _pKey),
            Q = ReadString(source, _qKey),
            Qi = ReadString(source, _qiKey),
            Use = ReadString(source, _useKey),
            X = ReadString(source, _xKey),
            Y = ReadString(source, _yKey),
        };

        return jwk;
    }

    private static string? ReadString(ObjectInstance source, JsString key)
    {
        var value = source.Get(key);
        return value.IsUndefined() ? null : TypeConverter.ToString(value);
    }

    private static bool? ReadBoolean(ObjectInstance source, JsString key)
    {
        var value = source.Get(key);
        return value.IsUndefined() ? null : TypeConverter.ToBoolean(value);
    }

    /// <summary>
    /// <c>sequence&lt;DOMString&gt; key_ops</c>: iterated with the iterator protocol, so a value that is not
    /// iterable is the <c>TypeError</c> WebIDL raises rather than a <c>DataError</c>.
    /// </summary>
    private static List<string>? ReadStringSequence(CryptoContext context, ObjectInstance source, string what)
    {
        var value = source.Get(_keyOpsKey);
        if (value.IsUndefined())
        {
            return null;
        }

        var result = new List<string>();
        var iterator = value.GetIterator(context.Realm);

        Exception? interruption = null;
        try
        {
            while (iterator.TryIteratorStepValue(out var element))
            {
                result.Add(TypeConverter.ToString(element));
            }
        }
        catch (Exception e) when (Interruption.Note(e, out interruption))
        {
            throw;
        }
        finally
        {
            iterator.CloseIfNotDone(CompletionType.Throw, interruption);
        }

        return result;
    }

    /// <summary>
    /// The first three JWK steps both symmetric algorithms share: the key type must be <c>oct</c>, the key
    /// must meet "the requirements of Section 6.4 of JSON Web Algorithms" — which for an <c>oct</c> key is
    /// that <c>k</c> is present, https://www.rfc-editor.org/rfc/rfc7518#section-6.4.1 saying "This member
    /// MUST be present" — and <c>k</c> is then decoded.
    /// </summary>
    internal byte[] RequireOctAndDecodeKey(CryptoContext context, string what)
    {
        RequireKeyType(context, "oct", what);

        if (K is null)
        {
            context.ThrowDataError(what + ": the JSON Web Key has no k field, which Section 6.4.1 of JSON Web Algorithms requires for a key of type 'oct'.");
        }

        return DecodeBase64Url(context, K, "k", what);
    }

    /// <summary>
    /// "If the kty field of jwk is not a case-sensitive string match to <c>expected</c>, then throw a
    /// DataError" — the step every algorithm's JWK branch makes, differing only in the type it names.
    /// </summary>
    internal void RequireKeyType(CryptoContext context, string expected, string what)
    {
        if (!string.Equals(Kty, expected, StringComparison.Ordinal))
        {
            context.ThrowDataError(
                what + ": the kty field of the JSON Web Key is " + Describe(Kty) + " rather than '" + expected + "'.");
        }
    }

    /// <summary>
    /// A JWK field that must be present and must decode as base64url — the shape every RSA parameter has.
    /// </summary>
    internal static byte[] RequireBase64UrlField(CryptoContext context, string? value, string field, string what)
    {
        if (value is null)
        {
            context.ThrowDataError(
                what + ": the JSON Web Key has no " + field + " field, which JSON Web Algorithms requires for a key of this type.");
        }

        return DecodeBase64Url(context, value, field, what);
    }

    /// <summary>
    /// "Let data be the byte sequence obtained by decoding the k field of jwk" — decoded as the base64url
    /// encoding of https://www.rfc-editor.org/rfc/rfc7515#section-2, which is the alphabet <c>A-Za-z0-9-_</c>
    /// "with all trailing '=' characters omitted".
    /// </summary>
    /// <remarks>
    /// The alphabet is checked here rather than left to the decoder: <see cref="WebEncoders"/> maps
    /// <c>-</c> and <c>_</c> back to the standard alphabet and then hands the whole string to
    /// <see cref="Convert"/>, which accepts <c>+</c>, <c>/</c>, padding and whitespace — all of which are
    /// exactly what a base64url string may not contain. Accepting them would mean importing a key from a
    /// document that no other implementation would read.
    /// </remarks>
    private static byte[] DecodeBase64Url(CryptoContext context, string value, string field, string what)
    {
        foreach (var c in value)
        {
            var valid = char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_';
            if (!valid)
            {
                context.ThrowDataError(what + ": the " + field + " field of the JSON Web Key contains '" + c + "', which is not a base64url character.");
            }
        }

        // A base64url string of length 4n+1 encodes a fractional byte and cannot be decoded at all.
        if (value.Length % 4 == 1)
        {
            context.ThrowDataError(what + ": the " + field + " field of the JSON Web Key has a length of " + value.Length + ", which no base64url encoding has.");
        }

        try
        {
            return WebEncoders.Base64UrlDecode(value.AsSpan());
        }
        catch (FormatException)
        {
            context.ThrowDataError(what + ": the " + field + " field of the JSON Web Key is not a valid base64url encoding.");
            return null!;
        }
    }

    /// <summary>
    /// The last three JWK steps every algorithm shares, in the order they appear in all of them: <c>use</c>,
    /// <c>key_ops</c> and <c>ext</c>. <c>expectedUse</c> is "sig" for a signing key and "enc" for an
    /// encryption key, which is the only part of these three steps that differs between them.
    /// </summary>
    internal void ValidateUseKeyOpsAndExt(
        CryptoContext context,
        KeyUsage usages,
        bool extractable,
        string expectedUse,
        string what)
    {
        // "If usages is non-empty and the use field of jwk is present and is not <expectedUse>, then throw a
        // DataError." An empty usages list makes the field irrelevant, because nothing is being asked of the
        // key.
        if (usages != KeyUsage.None && Use is not null && !string.Equals(Use, expectedUse, StringComparison.Ordinal))
        {
            context.ThrowDataError(
                what + ": the use field of the JSON Web Key is '" + Use + "' rather than '" + expectedUse + "', so it cannot be imported with these usages.");
        }

        // "If the key_ops field of jwk is present, and is invalid according to the requirements of JSON Web
        // Key or does not contain all of the specified usages values, then throw a DataError."
        if (KeyOps is not null)
        {
            // https://www.rfc-editor.org/rfc/rfc7517#section-4.3: "Duplicate key operation values MUST NOT be
            // present in the array." Nothing else about the array is checkable here — an unrecognized
            // operation name is allowed to be there, it simply cannot match a usage.
            for (var i = 0; i < KeyOps.Count; i++)
            {
                for (var j = i + 1; j < KeyOps.Count; j++)
                {
                    if (string.Equals(KeyOps[i], KeyOps[j], StringComparison.Ordinal))
                    {
                        context.ThrowDataError(
                            what + ": the key_ops field of the JSON Web Key lists '" + KeyOps[i] + "' more than once, which JSON Web Key forbids.");
                    }
                }
            }

            var missing = MissingFromKeyOps(usages);
            if (missing != KeyUsage.None)
            {
                context.ThrowDataError(
                    what + ": the key_ops field of the JSON Web Key does not contain the requested usage(s) " + KeyUsages.Describe(missing) + ".");
            }
        }

        // "If the ext field of jwk is present and has the value false and extractable is true, then throw a
        // DataError." A key marked non-extractable cannot be imported as an extractable one, which is the one
        // promise a JWK can make about its own future.
        if (Ext == false && extractable)
        {
            context.ThrowDataError(what + ": the JSON Web Key has ext: false, so it cannot be imported as an extractable key.");
        }
    }

    private KeyUsage MissingFromKeyOps(KeyUsage usages)
    {
        var present = KeyUsage.None;
        foreach (var name in KeyOps!)
        {
            if (KeyUsages.TryParse(name, out var usage))
            {
                present |= usage;
            }
        }

        return usages & ~present;
    }

    /// <summary>
    /// The object <c>exportKey("jwk")</c> resolves with for a symmetric key: the five fields both algorithms
    /// set, with <c>k</c> carrying the key material "encoded according to Section 6.4 of JSON Web Algorithms"
    /// — base64url with no padding.
    /// </summary>
    internal static JsObject CreateOctExport(
        Engine engine,
        ReadOnlySpan<byte> keyMaterial,
        string alg,
        KeyUsage usages,
        bool extractable)
    {
        return JsObject.Create(
            engine,
            _octExportLayout,
            [
                JsString.Create(alg),
                extractable ? JsBoolean.True : JsBoolean.False,
                JsString.Create(WebEncoders.Base64UrlEncode(keyMaterial, omitPadding: true)),
                KeyUsages.ToArray(engine, usages),
                JsString.Create("oct"),
            ]);
    }

    /// <summary>
    /// The object <c>exportKey("jwk")</c> resolves with for an RSA public key: <c>n</c> and <c>e</c> "set
    /// according to the corresponding definitions in JSON Web Algorithms, Section 6.3.1", plus the four
    /// fields every export carries.
    /// </summary>
    internal static JsObject CreateRsaPublicExport(
        Engine engine,
        string alg,
        ReadOnlySpan<byte> modulus,
        ReadOnlySpan<byte> exponent,
        KeyUsage usages,
        bool extractable)
    {
        return JsObject.Create(
            engine,
            _rsaPublicExportLayout,
            [
                JsString.Create(alg),
                Encode(exponent),
                extractable ? JsBoolean.True : JsBoolean.False,
                KeyUsages.ToArray(engine, usages),
                JsString.Create("RSA"),
                Encode(modulus),
            ]);
    }

    /// <summary>
    /// The object <c>exportKey("jwk")</c> resolves with for an RSA private key: the public members plus
    /// <c>d</c>, <c>p</c>, <c>q</c>, <c>dp</c>, <c>dq</c> and <c>qi</c> "according to the corresponding
    /// definitions in JSON Web Algorithms, Section 6.3.2".
    /// </summary>
    internal static JsObject CreateRsaPrivateExport(
        Engine engine,
        string alg,
        in RsaJwkPrivateFields fields,
        KeyUsage usages,
        bool extractable)
    {
        return JsObject.Create(
            engine,
            _rsaPrivateExportLayout,
            [
                JsString.Create(alg),
                Encode(fields.D),
                Encode(fields.Dp),
                Encode(fields.Dq),
                Encode(fields.E),
                extractable ? JsBoolean.True : JsBoolean.False,
                KeyUsages.ToArray(engine, usages),
                JsString.Create("RSA"),
                Encode(fields.N),
                Encode(fields.P),
                Encode(fields.Q),
                Encode(fields.Qi),
            ]);
    }

    /// <summary>
    /// The object <c>exportKey("jwk")</c> resolves with for an elliptic-curve public key: <c>crv</c>, and
    /// <c>x</c> and <c>y</c> "according to the definition in Section 6.2.1.2 [and 6.2.1.3] of JSON Web
    /// Algorithms", plus the three fields every export carries. See <see cref="_ecPublicExportLayout"/> for
    /// why there is no <c>alg</c>.
    /// </summary>
    /// <remarks>
    /// <paramref name="x"/> and <paramref name="y"/> arrive at the curve's own field width and are encoded as
    /// they are — Section 6.2.1.2 says "The length of this octet string MUST be the full size of a coordinate
    /// for the curve", which is the opposite of the minimal-length encoding every RSA field uses, and it is
    /// what makes a coordinate whose leading byte is zero keep its width instead of losing it.
    /// </remarks>
    internal static JsObject CreateEcPublicExport(
        Engine engine,
        string namedCurve,
        ReadOnlySpan<byte> x,
        ReadOnlySpan<byte> y,
        KeyUsage usages,
        bool extractable)
    {
        return JsObject.Create(
            engine,
            _ecPublicExportLayout,
            [
                JsString.Create(namedCurve),
                extractable ? JsBoolean.True : JsBoolean.False,
                KeyUsages.ToArray(engine, usages),
                JsString.Create("EC"),
                Encode(x),
                Encode(y),
            ]);
    }

    /// <summary>
    /// The object <c>exportKey("jwk")</c> resolves with for an elliptic-curve private key: the public
    /// members plus <c>d</c> "according to the definition in Section 6.2.2.1 of JSON Web Algorithms", which
    /// is fixed-width for the same reason the coordinates are.
    /// </summary>
    internal static JsObject CreateEcPrivateExport(
        Engine engine,
        string namedCurve,
        ReadOnlySpan<byte> x,
        ReadOnlySpan<byte> y,
        ReadOnlySpan<byte> d,
        KeyUsage usages,
        bool extractable)
    {
        return JsObject.Create(
            engine,
            _ecPrivateExportLayout,
            [
                JsString.Create(namedCurve),
                Encode(d),
                extractable ? JsBoolean.True : JsBoolean.False,
                KeyUsages.ToArray(engine, usages),
                JsString.Create("EC"),
                Encode(x),
                Encode(y),
            ]);
    }

    private static JsString Encode(ReadOnlySpan<byte> value)
        => JsString.Create(WebEncoders.Base64UrlEncode(value, omitPadding: true));

    private static string Describe(string? value) => value is null ? "absent" : "'" + value + "'";
}
#endif
