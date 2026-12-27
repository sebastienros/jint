using System.Runtime.CompilerServices;
using Jint.Browser.Dom.Collections;
using Jint.HtmlParser;
using Jint.Native;

namespace Jint.Browser.Dom;

/// <summary>HTML form controls from the existing native owner and Browser FACE registry.</summary>
internal sealed class DomFormControlsCollection(DomRealm realm, Element form) : DomHtmlCollection<Element>
{
    private static readonly ConditionalWeakTable<DomRealm, ConditionalWeakTable<Element, DomFormControlsCollection>> _views = new();
    internal Element Form => form;
    internal DomRealm Realm => realm;
    // Allocated only by a successful single-node form named getter, never by elements.
    private List<PastName>? _pastNames;
    private sealed record PastName(string Name, Element Element, ulong Revision);

    // The lists of the names that several controls, or several images, share. form.d, form.elements.d and
    // form.elements.namedItem('d') give the one list of the controls. Allocated by the first such read.
    private Dictionary<(string Name, bool Images), DomRadioNodeList>? _sharedLists;
    private const int FirstSharedListCheck = 8;
    private int _nextSharedListCheck = FirstSharedListCheck;

    internal static DomFormControlsCollection Of(DomRealm realm, Element form)
    {
        var views = _views.GetValue(realm, static _ => new());
        return views.TryGetValue(form, out var existing) ? existing : Create(views, realm, form);
    }

    private static DomFormControlsCollection Create(ConditionalWeakTable<Element, DomFormControlsCollection> views,
        DomRealm realm, Element form) => views.GetValue(form, value => new(realm, value));

    internal override int Length => GetLength(realm);
    // No TryGetCountWitness: native form-associated custom-element category/owner changes can alter
    // membership without a tree/attribute write. A document mutation stamp alone cannot witness it.
    internal override int GetLength(DomRealm caller)
    {
        var count = 0;
        foreach (var unused in Read(caller)) count++;
        return count;
    }
    internal override Element? GetItem(DomRealm caller, uint index)
    {
        foreach (var element in Read(caller))
        {
            if (index == 0) return element;
            index--;
        }
        return null;
    }
    public override IEnumerator<Element> GetEnumerator() => Read(realm).GetEnumerator();
    internal override IEnumerable<Element> Read(DomRealm caller)
        => Elements(images: false, new(caller.NativeReadCheckpoint, caller.CancellationToken));

    internal override JsValue? GetNamedItem(DomRealm caller, string name) => NamedItem(caller, name);

    internal IEnumerable<Element> Elements(bool images, DomReadWork work)
    {
        work.Check();
        foreach (var element in HtmlFormOwner.ControlsOf(form, checkpoint: _ => work.Check(), token: work.Token))
        {
            work.Step();
            var eligible = images
                ? element is { NamespaceUri: Namespaces.Html, LocalName: "img" }
                : HtmlFormOwner.IsListed(element)
                  && !(element is { NamespaceUri: Namespaces.Html, LocalName: "input" }
                      && HtmlInputTypes.Parse(work.Attribute(element, "type")) == HtmlInputType.Image);
            if (!eligible) continue;
            work.Check();
            yield return element;
        }
        work.Check();
    }

    // Every read of an inherited member of the form asks for its name first, so a name that no element of the form has
    // is answered without a walk. HtmlFormControlNames says why that cannot go stale.
    private bool IsAbsent(string name, DomReadWork work)
    {
        if (name.Length == 0) return true;
        if (HtmlFormControlNames.For(form, work.Root(form)) is not { } names) return false;
        work.Account(name.Length);
        return !names.MayContain(name);
    }

    internal IEnumerable<Element> Matching(string name, bool images, DomReadWork work)
    {
        if (IsAbsent(name, work)) yield break;
        var found = false;
        foreach (var element in Elements(images, work))
        {
            if (!work.Equal(work.Attribute(element, "id"), name) && !work.Equal(work.Attribute(element, "name"), name)) continue;
            work.Check();
            found = true;
            yield return element;
        }
        work.Check();
        // A form whose names are only ever found collects none.
        if (!found && work.Root(form) is var root && HtmlFormControlNames.For(form, root) is null)
            HtmlFormControlNames.Build(form, root, _ => work.Check(), work.Token);
    }

    // HTML §4.10.3's form named getter and past names, over the one native owner history.
    internal JsValue? FormNamedItem(DomRealm caller, string name)
    {
        var work = new DomReadWork(caller.NativeReadCheckpoint, caller.CancellationToken);
        work.Check();
        PrunePast(work);
        var absent = IsAbsent(name, work);
        if (absent && _sharedLists is not null)
        {
            _sharedLists.Remove((name, false));
            _sharedLists.Remove((name, true));
        }
        for (var imagePass = 0; !absent && imagePass < 2; imagePass++)
        {
            var (single, list) = Lookup(name, images: imagePass == 1, work);
            if (list is not null) return caller.Wrap(list, DomManualInterfaces.RadioNodeList);
            if (single is null) continue;
            Remember(name, single, work);
            return caller.WrapNode(single);
        }
        if (_pastNames is not null)
        {
            foreach (var entry in _pastNames)
            {
                work.Step();
                if (work.Equal(entry.Name, name)) { work.Check(); return caller.WrapNode(entry.Element); }
            }
        }
        work.Check();
        return null;
    }

    internal IReadOnlyList<string> FormNames(DomRealm caller)
        => FormNames(caller.NativeReadCheckpoint, caller.CancellationToken);

    internal IReadOnlyList<string> FormNames(Action<int>? checkpoint, CancellationToken token)
    {
        var work = new DomReadWork(checkpoint, token);
        work.Check();
        PrunePast(work);
        var names = new List<string>();
        var seen = new HashSet<string>(new BoundedNames(work));
        Dictionary<Element, List<PastName>>? pastByElement = null;
        if (_pastNames is not null)
        {
            pastByElement = new();
            foreach (var entry in _pastNames)
            {
                work.Step();
                if (!pastByElement.TryGetValue(entry.Element, out var entries))
                    pastByElement.Add(entry.Element, entries = []);
                entries.Add(entry);
            }
        }
        var root = work.Root(form);
        if (root is Element element) AddElement(element);
        foreach (var candidate in NodeTraversal.DescendantElements(root, work.Check, work.Token)) AddElement(candidate);
        work.Check();
        return names;

        void AddElement(Element candidate)
        {
            work.Step();
            if (!ReferenceEquals(HtmlFormOwner.Of(candidate), form)) return;
            if ((HtmlFormState.IsListed(candidate)
                    && !(candidate is { NamespaceUri: Namespaces.Html, LocalName: "input" }
                        && HtmlInputTypes.Parse(work.Attribute(candidate, "type")) == HtmlInputType.Image))
                || candidate is { NamespaceUri: Namespaces.Html, LocalName: "img" })
            {
                Add(work.Attribute(candidate, "id"));
                Add(work.Attribute(candidate, "name"));
            }
            if (pastByElement is null || !pastByElement.TryGetValue(candidate, out var past)) return;
            foreach (var entry in past)
            {
                work.Step();
                Add(entry.Name);
            }
        }
        void Add(string? name)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (seen.Add(name)) names.Add(name);
        }
    }

    internal bool HasFormName(DomRealm caller, string name)
        => HasFormName(name, caller.NativeReadCheckpoint, caller.CancellationToken);

    internal bool HasFormName(string name, Action<int>? checkpoint, CancellationToken token)
    {
        if (name.Length == 0) return false;
        var work = new DomReadWork(checkpoint, token);
        work.Check();
        PrunePast(work);
        // A visibility probe neither realizes every name nor adds a past-name entry.
        for (var imagePass = 0; imagePass < 2; imagePass++)
        {
            using var matches = Matching(name, images: imagePass == 1, work).GetEnumerator();
            if (matches.MoveNext()) { work.Check(); return true; }
        }
        if (_pastNames is not null)
        {
            foreach (var entry in _pastNames)
            {
                work.Step();
                if (work.Equal(entry.Name, name)) { work.Check(); return true; }
            }
        }
        work.Check();
        return false;
    }

    private void PrunePast(DomReadWork work)
    {
        if (_pastNames is null) return;
        List<PastName>? retained = null;
        for (var index = 0; index < _pastNames.Count; index++)
        {
            work.Step();
            var entry = _pastNames[index];
            var state = entry.Element.FormAssociationState;
            var valid = state is not null && state.OwnerRevision != ulong.MaxValue
                && state.OwnerRevision == entry.Revision && ReferenceEquals(state.Owner, form);
            if (valid)
            {
                retained?.Add(entry);
            }
            else if (retained is null)
            {
                retained = new();
                for (var prefix = 0; prefix < index; prefix++)
                {
                    work.Step();
                    retained.Add(_pastNames[prefix]);
                }
            }
        }
        work.Check();
        // A canceled scan cannot publish a partially compacted map.
        if (retained is not null) _pastNames = retained;
    }

    private sealed class BoundedNames(DomReadWork work) : IEqualityComparer<string>
    {
        public bool Equals(string? left, string? right)
            => ReferenceEquals(left, right) || right is not null && work.Equal(left, right);
        public int GetHashCode(string value)
        {
            var hash = new HashCode();
            foreach (var character in value)
            {
                work.Step();
                hash.Add(character);
            }
            return hash.ToHashCode();
        }
    }

    private void Remember(string name, Element element, DomReadWork work)
    {
        var state = element.FormAssociationState!;
        if (state.OwnerRevision == ulong.MaxValue) return;
        if (_pastNames is not null)
        {
            for (var index = 0; index < _pastNames.Count; index++)
            {
                work.Step();
                if (!work.Equal(_pastNames[index].Name, name)) continue;
                // Replacing a mapping resets its age, so the oldest entries stay first.
                work.Check();
                _pastNames.RemoveAt(index);
                break;
            }
        }
        work.Check();
        (_pastNames ??= []).Add(new(name, element, state.OwnerRevision));
    }

    // https://html.spec.whatwg.org/multipage/common-dom-interfaces.html#dom-htmlformcontrolscollection-nameditem, except
    // that a shared name gives the list the form keeps for it and not a new one: Dom/divergences.md.
    internal JsValue NamedItem(DomRealm caller, string name)
    {
        var work = new DomReadWork(caller.NativeReadCheckpoint, caller.CancellationToken);
        work.Check();
        var (single, list) = Lookup(name, images: false, work);
        if (list is not null) return caller.Wrap(list, DomManualInterfaces.RadioNodeList);
        return single is null ? JsValue.Null : caller.WrapNode(single);
    }

    /// <summary>The one element that has the name, or the list of those that share it, or neither.</summary>
    private (Element? Single, DomRadioNodeList? List) Lookup(string name, bool images, DomReadWork work)
    {
        using var matches = Matching(name, images, work).GetEnumerator();
        var single = matches.MoveNext() ? matches.Current : null;
        if (single is not null && matches.MoveNext()) return (null, SharedList(name, images, work));
        // The name is not shared (any more). A list that script still has stays live, and the next one is a new one.
        _sharedLists?.Remove((name, images));
        return (single, null);
    }

    private DomRadioNodeList SharedList(string name, bool images, DomReadWork work)
    {
        work.Account(name.Length);
        _sharedLists ??= [];
        if (_sharedLists.TryGetValue((name, images), out var list)) return list;
        if (_sharedLists.Count >= _nextSharedListCheck) DropUnsharedLists(_sharedLists, work);
        list = new DomRadioNodeList(this, name, images);
        _sharedLists.Add((name, images), list);
        return list;
    }

    /// <summary>
    /// Lets go of the lists whose name stopped being shared and was not read again, so that a page that renames its
    /// controls does not collect them. The next look is at twice the number that is left, so its walks stay in proportion
    /// to the lists that were made.
    /// </summary>
    private void DropUnsharedLists(Dictionary<(string Name, bool Images), DomRadioNodeList> lists, DomReadWork work)
    {
        var counts = new Dictionary<(string Name, bool Images), int>(lists.Count);
        for (var imagePass = 0; imagePass < 2; imagePass++)
        {
            foreach (var element in Elements(images: imagePass == 1, work))
            {
                var id = work.Attribute(element, "id");
                var name = work.Attribute(element, "name");
                Count(id, imagePass == 1);
                if (!string.Equals(name, id, StringComparison.Ordinal)) Count(name, imagePass == 1);
            }
        }
        work.Check();
        foreach (var key in lists.Keys)
            if (counts.GetValueOrDefault(key) < 2) lists.Remove(key);
        _nextSharedListCheck = Math.Max(FirstSharedListCheck, lists.Count * 2);

        void Count(string? name, bool images)
        {
            if (name is null) return;
            work.Account(name.Length);
            if (lists.ContainsKey((name, images))) counts[(name, images)] = counts.GetValueOrDefault((name, images)) + 1;
        }
    }

    /// <summary>How many lists of shared names the form keeps.</summary>
    internal int SharedListCount => _sharedLists?.Count ?? 0;
}
