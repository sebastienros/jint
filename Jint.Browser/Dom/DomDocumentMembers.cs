using Jint.Browser.Runtime;
using Jint.HtmlParser;
using Jint.Native;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Browser.Dom;

internal static class DomDocumentMembers
{
    // HTML §7.3: manufactured documents have no browsing context or window.
    internal static JsValue DefaultView(DomRealm realm, Document document)
        => DomBrowsingContext.Of(document) is not null && PageRuntime.FindBrowsingContext(realm.Engine, document) is { } runtime
            ? FrameWindows.ForDocument(runtime, document) : JsValue.Null;

    /// <summary>
    /// Gives a document its <c>location</c>, https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-document-location.
    /// The attribute is <c>[LegacyUnforgeable]</c>, so it is a property of the document itself that script cannot delete or
    /// redefine and that no element called <c>location</c> hides.
    /// </summary>
    internal static void DefineLocation(DomRealm realm, DomNodeObject document)
        // https://webidl.spec.whatwg.org/#define-the-attributes: one getter and one setter for all documents of a realm. The
        // property never changes, so the documents can share the descriptor too.
        => document.DefineOwnPropertyUnchecked("location", realm.DocumentLocation ??= CreateLocation(realm));

    private static GetSetPropertyDescriptor CreateLocation(DomRealm realm)
    {
        const string Member = "Document.location";
        var get = DomFailures.Guard(Member, static (thisObject, _) =>
        {
            var self = DomBindings.Bind<Document>(thisObject, Member);
            return self.Realm.Hooks.Location(self.Realm, self.Target);
        });
        var set = DomFailures.GuardMutation(Member, static (thisObject, arguments) =>
        {
            var self = DomBindings.Bind<Document>(thisObject, Member);
            self.Realm.Hooks.SetLocation(self.Realm, self.Target, DomConvert.RequiredText(arguments, 0, Member));
            return JsValue.Undefined;
        });
        return new GetSetPropertyDescriptor(
            ClrFunction.CreateBuiltIn(realm.Engine, realm.OwningRealm, "get location", get, 0),
            ClrFunction.CreateBuiltIn(realm.Engine, realm.OwningRealm, "set location", set, 1),
            PropertyFlag.OnlyEnumerable);
    }
}
