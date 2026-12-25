using Acornima.Ast;

namespace Jint.DevTools;

/// <summary>
/// One parse per process of a script every page receives: an automation client's injected script, its helper
/// declarations, a framework bundle.
/// </summary>
/// <remarks>
/// <para>
/// A <see cref="Prepared{TProgram}"/> is reusable across engines and safe to share between threads, which is
/// exactly what the engine asks a host to do with a script it runs repeatedly. Playwright evaluates a 329 KB
/// injected script in every new page, and a test suite loads the same bundle into every page it opens; both
/// were parsed again each time.
/// </para>
/// <para>
/// Scripts are prepared with the static analysis, so what it publishes is built once rather than by every
/// engine that runs them. The key is everything that shapes the parse: the source text, its name, the line it
/// starts on, strict mode and whether function source text is retained. A caller uses the cache only for an
/// engine whose parsing options are otherwise the defaults.
/// </para>
/// <para>
/// A text that is not cached may still be a <em>variant</em> of one that is: Playwright numbers the documents a
/// frame navigates through and writes that number into the options its injected script ends with, so every
/// navigation sends a text one digit away from the last. From <see cref="VariantMinimumLength"/> on, a miss
/// looks for a cached text of the same length under the same key parts and asks
/// <c>Engine.TryPrepareScriptVariant</c> for a tree that copies only the path to the literal that differs and
/// shares the rest; anything else is parsed. A shorter miss, or one with no sibling of its length, costs nothing
/// or one dictionary lookup more than it did.
/// </para>
/// <para>
/// Bounded by source length — a prepared script retains about fifteen bytes per character — and evicted least
/// recently used, so the scripts every page needs stay while one-off ones leave. A derived script is counted at
/// its full length although it holds little of its own, because it keeps the tree it shares alive after the
/// sibling it came from has been evicted.
/// </para>
/// </remarks>
internal static class PreparedScriptCache
{
    /// <summary>Below this a parse costs less than the lookup's hash of the text; such scripts are not cached.</summary>
    internal const int MinimumLength = 32;

    /// <summary>
    /// From this length on, a miss looks for a cached sibling of the same length to derive from: well below an
    /// injected script or a framework bundle, and well above the expressions a client sends one by one.
    /// </summary>
    internal const int VariantMinimumLength = 4096;

    /// <summary>
    /// How many same-length siblings one miss tries, newest first. A sibling that is not a variant is refused
    /// after a vectorized comparison and a walk down one path of its tree, so this only bounds a pathological cache.
    /// </summary>
    private const int MaxSiblingAttempts = 4;

    /// <summary>The bound on the cached source, in UTF-16 code units: about 30 MB of syntax trees.</summary>
    internal const long MaxCachedCharacters = 2L * 1024 * 1024;

    private static readonly TimeSpan DefaultRegexTimeout = new Options().Constraints.RegexTimeout;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<Key, LinkedListNode<Entry>> Entries = new();
    private static readonly LinkedList<Entry> Recency = new();

    // The entries of at least VariantMinimumLength, by length, oldest first. Few: the cache holds at most a few
    // hundred texts that long, and those that share a length are almost always variants of one another.
    private static readonly Dictionary<int, List<LinkedListNode<Entry>>> SameLength = new();
    private static long _characters;
    private static long _parses;
    private static long _derivations;

    /// <summary>How many requests were answered by parsing; for tests.</summary>
    internal static long Parses => Interlocked.Read(ref _parses);

    /// <summary>How many requests were answered by deriving from a cached sibling; for tests.</summary>
    internal static long Derivations => Interlocked.Read(ref _derivations);

    /// <summary>How much source the cache currently holds; for tests.</summary>
    internal static long CachedCharacters
    {
        get
        {
            lock (Gate)
            {
                return _characters;
            }
        }
    }

    /// <summary>
    /// Whether an engine built from <paramref name="options"/> parses exactly as a cached script was parsed.
    /// </summary>
    /// <remarks>
    /// Source and node limits and a regular-expression timeout are part of what an engine's own parse applies;
    /// an engine that sets any of them parses for itself, so a cached tree never carries another engine's
    /// limits or bypasses its own. Strict mode and source-text retention are in the key instead.
    /// </remarks>
    internal static bool Suits(Options options)
        => options.Parsing.MaxSourceLength is null
            && options.Parsing.MaxNodeCount is null
            && options.Constraints.RegexTimeout == DefaultRegexTimeout;

    /// <summary>Answers the prepared form of <paramref name="code"/>, parsing it on the first request.</summary>
    /// <param name="code">The source text.</param>
    /// <param name="source">The name stack traces and the debugger know it by, or <see langword="null"/>.</param>
    /// <param name="line">The one-based line of the enclosing document the text starts on; 1 or less for none.</param>
    /// <param name="strict">Whether the engine runs its scripts in strict mode.</param>
    /// <param name="retainSourceText">Whether the engine retains function source text.</param>
    /// <exception cref="ScriptPreparationException">The text does not parse; nothing is cached.</exception>
    internal static Prepared<Script> GetOrPrepare(string code, string? source, int line, bool strict, bool retainSourceText)
    {
        var key = new Key(code, source, Math.Max(line, 1), strict, retainSourceText);
        LinkedListNode<Entry>[]? siblings = null;
        lock (Gate)
        {
            if (Entries.TryGetValue(key, out var hit))
            {
                Recency.Remove(hit);
                Recency.AddFirst(hit);
                return hit.Value.Script;
            }

            if (code.Length >= VariantMinimumLength)
            {
                siblings = SiblingsOf(in key);
            }
        }

        var options = PreparationOptions(in key);
        var prepared = default(Prepared<Script>);
        var donor = siblings is null ? null : Derive(siblings, code, options, out prepared);
        if (donor is null)
        {
            Interlocked.Increment(ref _parses);
            prepared = Engine.PrepareScript(code, source, strict, options);
        }
        else
        {
            Interlocked.Increment(ref _derivations);
        }

        if (code.Length > MaxCachedCharacters)
        {
            return prepared;
        }

        lock (Gate)
        {
            if (Entries.TryGetValue(key, out var raced))
            {
                return raced.Value.Script;
            }

            while (_characters + code.Length > MaxCachedCharacters && Recency.Last is { } oldest)
            {
                Recency.RemoveLast();
                Entries.Remove(oldest.Value.Key);
                _characters -= oldest.Value.Key.Code.Length;
                ForgetSibling(oldest);
            }

            // The sibling a variant came from is the one the next variant will most likely come from too.
            if (donor?.List is not null)
            {
                Recency.Remove(donor);
                Recency.AddFirst(donor);
            }

            var added = Recency.AddFirst(new Entry(key, prepared));
            Entries.Add(key, added);
            _characters += code.Length;
            if (code.Length >= VariantMinimumLength)
            {
                RememberSibling(added);
            }
        }

        return prepared;
    }

    private static ScriptPreparationOptions PreparationOptions(in Key key)
    {
        var parsing = key.RetainSourceText ? new ScriptParsingOptions { RetainFunctionSourceText = true } : ScriptParsingOptions.Default;
        if (key.Line > 1)
        {
            parsing = parsing with { SourceOffset = Acornima.Position.From(key.Line, 0) };
        }

        return new ScriptPreparationOptions
        {
            ParsingOptions = parsing,
            StaticAnalysis = true,
        };
    }

    /// <summary>
    /// The cached texts <paramref name="key"/> could be a variant of: the same length, prepared the same way, newest
    /// first. Called under the lock; the entries' values never change once added, so they are read after it.
    /// </summary>
    private static LinkedListNode<Entry>[]? SiblingsOf(in Key key)
    {
        if (!SameLength.TryGetValue(key.Code.Length, out var sameLength))
        {
            return null;
        }

        LinkedListNode<Entry>[]? siblings = null;
        var count = 0;
        for (var i = sameLength.Count - 1; i >= 0 && count < MaxSiblingAttempts; i--)
        {
            var candidate = sameLength[i].Value.Key;
            if (candidate.Line == key.Line
                && candidate.Strict == key.Strict
                && candidate.RetainSourceText == key.RetainSourceText
                && string.Equals(candidate.Source, key.Source, StringComparison.Ordinal))
            {
                siblings ??= new LinkedListNode<Entry>[Math.Min(sameLength.Count, MaxSiblingAttempts)];
                siblings[count++] = sameLength[i];
            }
        }

        return siblings is null || count == siblings.Length ? siblings : siblings[..count];
    }

    /// <summary>Derives <paramref name="code"/> from the first of <paramref name="siblings"/> it is a variant of.</summary>
    private static LinkedListNode<Entry>? Derive(LinkedListNode<Entry>[] siblings, string code, ScriptPreparationOptions options, out Prepared<Script> prepared)
    {
        foreach (var sibling in siblings)
        {
            var entry = sibling.Value;
            if (Engine.TryPrepareScriptVariant(entry.Script, entry.Key.Code, code, options, out prepared))
            {
                return sibling;
            }
        }

        prepared = default;
        return null;
    }

    private static void RememberSibling(LinkedListNode<Entry> node)
    {
        var length = node.Value.Key.Code.Length;
        if (!SameLength.TryGetValue(length, out var sameLength))
        {
            SameLength[length] = sameLength = new List<LinkedListNode<Entry>>(1);
        }

        sameLength.Add(node);
    }

    private static void ForgetSibling(LinkedListNode<Entry> node)
    {
        var length = node.Value.Key.Code.Length;
        if (length >= VariantMinimumLength && SameLength.TryGetValue(length, out var sameLength))
        {
            sameLength.Remove(node);
            if (sameLength.Count == 0)
            {
                SameLength.Remove(length);
            }
        }
    }

    /// <summary>Forgets every cached script; for tests.</summary>
    internal static void Clear()
    {
        lock (Gate)
        {
            Entries.Clear();
            Recency.Clear();
            SameLength.Clear();
            _characters = 0;
        }
    }

    private readonly record struct Key(string Code, string? Source, int Line, bool Strict, bool RetainSourceText);

    private readonly record struct Entry(Key Key, Prepared<Script> Script);
}
