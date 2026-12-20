#if NET8_0_OR_GREATER
using Jint.Native;
using Jint.Native.Object;
using Jint.Native.Symbol;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.WebApi.Fetch;

/// <summary>
/// A <c>Headers</c> instance: the JavaScript face of a <see cref="HeaderList"/>.
/// <para>
/// https://fetch.spec.whatwg.org/#headers-class
/// </para>
/// </summary>
/// <remarks>
/// The whole state is the header list and its guard, both of which live on <see cref="List"/>; the instance
/// itself carries no own property, which is what a browser reports for
/// <c>Object.getOwnPropertyNames(new Headers())</c>. <see cref="HeadersPrototype"/> reaches the list through
/// a brand check.
/// </remarks>
internal sealed class JsHeaders : ObjectInstance
{
    internal JsHeaders(Engine engine, HeaderList list) : base(engine, ObjectClass.Object)
    {
        List = list;
    }

    /// <summary>https://fetch.spec.whatwg.org/#concept-headers-header-list</summary>
    internal HeaderList List { get; }

    /// <summary>
    /// The header list fill, https://fetch.spec.whatwg.org/#concept-headers-fill — the <c>HeadersInit</c>
    /// union's two arms.
    /// </summary>
    /// <remarks>
    /// The union is resolved the way https://webidl.spec.whatwg.org/#es-union says: <c>? GetMethod(V,
    /// @@iterator)</c> (https://tc39.es/ecma262/#sec-getmethod), read once. A method is the sequence arm, created from
    /// that method rather than from a second read (https://webidl.spec.whatwg.org/#create-sequence-from-iterable);
    /// undefined or null is the record arm; anything else is GetMethod's TypeError. So a <c>Map</c> and a
    /// <c>Headers</c> both fill pairwise, while a plain object fills from its own enumerable string-keyed
    /// properties.
    /// </remarks>
    internal void Fill(Realm realm, JsValue init)
    {
        if (init is not ObjectInstance initObject)
        {
            Throw.TypeError(realm, "Failed to construct 'Headers': The provided value is not of type '(sequence<sequence<ByteString>> or record<ByteString, ByteString>)'");
            return;
        }

        var iteratorMethod = GetMethod(realm, initObject, initObject, GlobalSymbolRegistry.Iterator);
        if (iteratorMethod is not null)
        {
            FillFromSequence(realm, initObject, iteratorMethod);
            return;
        }

        FillFromRecord(realm, initObject);
    }

    /// <summary>
    /// "If init is a sequence, then for each header of init: if header's size is not 2, then throw a
    /// TypeError; append (header[0], header[1])."
    /// </summary>
    /// <remarks>
    /// The <c>sequence&lt;sequence&lt;ByteString&gt;&gt;</c> conversion completes first, every header read to its end and
    /// each element converted as it is stepped (<see cref="WebIdlPairSequence"/>), and the fill then runs over the result.
    /// So a header the fill refuses (its size, its name or its value) finds both iterators done and closes nothing,
    /// while a conversion that fails closes the header's iterator and then this one (sebastienros/jint#4431).
    /// </remarks>
    private void FillFromSequence(Realm realm, ObjectInstance init, ICallable iteratorMethod)
    {
        var headers = WebIdlPairSequence.Convert(
            _engine,
            realm,
            init.GetIterator(realm, method: iteratorMethod),
            static (r, v) => FetchValues.ToByteString(r, v),
            "Failed to construct 'Headers': The provided value cannot be converted to a sequence");

        foreach (var header in headers)
        {
            if (header.Size != 2)
            {
                Throw.TypeError(realm, "Failed to construct 'Headers': Invalid value — each header must be a name/value pair");
            }

            AppendConverted(realm, header.Name!, header.Value!);
        }
    }

    /// <summary>
    /// "Otherwise, init is a record: for each key → value of init, append (key, value)."
    /// </summary>
    /// <remarks>
    /// <para>
    /// The record is converted <i>in full</i> before the fill appends anything, because the conversion is
    /// what turns the argument into a <c>record&lt;ByteString, ByteString&gt;</c> in the first place —
    /// https://webidl.spec.whatwg.org/#es-record. Its step 3 is <c>? O.[[OwnPropertyKeys]]()</c>, with no
    /// filter, so a Symbol key is a member of the walk like any other; and its step 4 is, per key,
    /// </para>
    /// <list type="number">
    /// <item><description><c>[[GetOwnProperty]]</c>, and</description></item>
    /// <item><description>
    /// when the descriptor exists and is enumerable: "let <i>typedKey</i> be <i>key</i> converted to an IDL
    /// value of type <i>K</i>", then "let <i>value</i> be <c>? Get(O, key)</c>", then the value's own
    /// conversion.
    /// </description></item>
    /// </list>
    /// <para>
    /// The <b>key</b> is converted before the <c>Get</c>, which is the whole of what
    /// <c>fetch/api/headers/headers-record.any.js</c> counts through a proxy: <i>K</i> is <c>ByteString</c>,
    /// so a Symbol key — or a string carrying a code unit above 255 — ends the conversion there, and the
    /// <c>Get</c> that would have followed never happens.
    /// </para>
    /// </remarks>
    private void FillFromRecord(Realm realm, ObjectInstance init)
    {
        var keys = init.GetOwnPropertyKeys();
        var record = new List<(string Name, string Value)>(keys.Count);

        foreach (var key in keys)
        {
            var descriptor = init.GetOwnProperty(key);
            if (descriptor == PropertyDescriptor.Undefined || !descriptor.Enumerable)
            {
                continue;
            }

            var name = FetchValues.ToByteString(realm, key);
            record.Add((name, FetchValues.ToByteString(realm, init.Get(key))));
        }

        foreach (var (name, value) in record)
        {
            AppendConverted(realm, name, value);
        }
    }

    /// <summary>
    /// The <c>append</c> operation, https://fetch.spec.whatwg.org/#dom-headers-append, for the fill above,
    /// whose two <c>ByteString</c> conversions belong to the record conversion that precedes it.
    /// </summary>
    private void AppendConverted(Realm realm, string name, string value)
    {
        var (headerName, headerValue) = ValidateConverted(realm, "append", name, value);
        RequireMutable(realm, "append");
        if (!IgnoredByGuard(headerName, headerValue, HeaderMutation.Append))
        {
            List.Append(headerName, headerValue);
        }
    }

    /// <summary>
    /// The same operation for <c>Headers.prototype.append</c>, where the <c>ByteString</c> conversions are
    /// WebIDL's argument conversions and so happen here.
    /// </summary>
    internal void AppendChecked(Realm realm, JsValue name, JsValue value)
    {
        var (headerName, headerValue) = Validate(realm, "append", name, value);
        RequireMutable(realm, "append");
        if (!IgnoredByGuard(headerName, headerValue, HeaderMutation.Append))
        {
            List.Append(headerName, headerValue);
        }
    }

    /// <summary>
    /// The <c>ByteString</c> argument conversions, in declaration order, and then <see cref="ValidateConverted"/>.
    /// </summary>
    internal static (string Name, string Value) Validate(Realm realm, string operation, JsValue name, JsValue value)
        => ValidateConverted(realm, operation, FetchValues.ToByteString(realm, name), FetchValues.ToByteString(realm, value));

    /// <summary>
    /// Steps 1 and 2 of every mutating operation: normalize the value, then refuse a name that is not a token
    /// or a value carrying NUL, CR or LF.
    /// </summary>
    private static (string Name, string Value) ValidateConverted(Realm realm, string operation, string name, string value)
    {
        var headerValue = HeaderList.Normalize(value);

        if (!HeaderList.IsName(name))
        {
            Throw.TypeError(realm, $"Failed to execute '{operation}' on 'Headers': Invalid name");
        }

        if (!HeaderList.IsValue(headerValue))
        {
            Throw.TypeError(realm, $"Failed to execute '{operation}' on 'Headers': Invalid value");
        }

        return (name, headerValue);
    }

    /// <summary>
    /// The guard check every mutating operation performs,
    /// https://fetch.spec.whatwg.org/#concept-headers-append step 3.
    /// </summary>
    internal void RequireMutable(Realm realm, string operation)
    {
        if (List.Guard == HeadersGuard.Immutable)
        {
            Throw.TypeError(realm, $"Failed to execute '{operation}' on 'Headers': Headers are immutable");
        }
    }

    /// <summary>
    /// The guard's silent refusal, https://fetch.spec.whatwg.org/#concept-headers-append steps 3 and 4 (and the
    /// same steps of <c>set</c> and <c>delete</c>): under the <c>request</c> guard a forbidden request-header,
    /// under the <c>response</c> guard a forbidden response-header name, and under <c>request-no-cors</c>
    /// anything that is not a no-CORS-safelisted request-header, is dropped without an error.
    /// </summary>
    /// <remarks>
    /// The first two only when the engine's host turned <c>Options.WebApi.Fetch.EnforceForbiddenHeaders</c> on —
    /// see <see cref="HeadersGuard"/>; the third guard is only ever set when it enforces CORS.
    /// </remarks>
    internal bool IgnoredByGuard(string name, string value, HeaderMutation mutation)
    {
        switch (List.Guard)
        {
            case HeadersGuard.Request:
                return _engine._webApi?.FetchNetwork.EnforceForbiddenHeaders == true
                    && FetchValues.IsForbiddenRequestHeader(name, mutation == HeaderMutation.Delete ? string.Empty : value);

            case HeadersGuard.Response:
                return _engine._webApi?.FetchNetwork.EnforceForbiddenHeaders == true
                    && FetchValues.IsForbiddenResponseHeaderName(name);

            case HeadersGuard.RequestNoCors:
                if (mutation == HeaderMutation.Delete)
                {
                    // "If headers's guard is "request-no-cors", name is not a no-CORS-safelisted request-header
                    // name, and name is not a privileged no-CORS request-header name, then return."
                    return !FetchCors.IsNoCorsSafelistedRequestHeaderName(name)
                        && !string.Equals(name, "range", StringComparison.OrdinalIgnoreCase);
                }

                // Append checks the value it would combine into; set checks the value it would store.
                if (mutation == HeaderMutation.Append && List.Get(name) is { } existing)
                {
                    value = existing + ", " + value;
                }

                return !FetchCors.IsNoCorsSafelistedRequestHeader(name, value);

            default:
                return false;
        }
    }
}

/// <summary>Which of the three mutating operations a guard is being asked about.</summary>
internal enum HeaderMutation
{
    Append,
    Set,
    Delete,
}
#endif
