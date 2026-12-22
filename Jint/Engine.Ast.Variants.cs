using System.Reflection;
using Range = Acornima.Range;

namespace Jint;

public partial class Engine
{
    /// <summary>
    /// Prepares <paramref name="code"/> from <paramref name="sibling"/> when the two texts differ only inside one
    /// numeric or string literal: the result is the tree a parse of <paramref name="code"/> would have built, with
    /// new nodes only on the path from the root to that literal and every other subtree shared with the sibling.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The caller vouches for the sibling.</b> It must be what
    /// <see cref="PrepareScript(string, string?, bool, ScriptPreparationOptions?)"/> returned for
    /// <paramref name="siblingCode"/> under the source name and strictness <paramref name="code"/> is to be prepared
    /// with, and under <paramref name="options"/> or options equal to them. Nothing here can check that.
    /// </para>
    /// <para>
    /// <b>Why the result is a parse of the new text.</b> The texts have the same length and differ only inside one
    /// token that stays one token of the same kind: a plain decimal integer of at most fifteen digits
    /// (https://tc39.es/ecma262/#sec-literals-numeric-literals), or a string literal with neither an escape nor a
    /// line terminator (https://tc39.es/ecma262/#sec-literals-string-literals, https://tc39.es/ecma262/#sec-line-terminators).
    /// So every other token, every line and every column is what it was, and a node the difference is not inside
    /// spans the same characters in both texts, positions included. Each copy on the path takes the range and
    /// location of the node it replaces and then gets what the preparation publishes on a node — the static
    /// analysis's state, or the retained source text — built from the new text, in the order a parse builds it.
    /// </para>
    /// <para>
    /// <b>What declines</b>, because sharing would be visible or a parse might refuse the text: a literal that is a
    /// non-computed property or class-element key (the key decides a <c>__proto__</c> duplicate or a
    /// <c>constructor</c>, https://tc39.es/ecma262/#sec-object-initializer-static-semantics-early-errors); a directive,
    /// which can change strictness (https://tc39.es/ecma262/#sec-directive-prologues-and-the-use-strict-directive); a
    /// path through a method or accessor whose function is not on it, or through a class whose explicit constructor
    /// is not, because that function's source text is the enclosing production cut from the text its shared state
    /// was built from (https://tc39.es/ecma262/#sec-function.prototype.tostring); a path through an async generator,
    /// whose state writes marks on the return statements it owns; and a request to collect referenced globals.
    /// </para>
    /// <para>
    /// <b>Nothing is written on a shared node</b>, so the sibling keeps running exactly as before on any engine and
    /// thread. One thing the sharing does show: a tagged template the difference is not inside is one site in both
    /// programs, so a realm that runs both gets one template object for it — what a realm running one prepared
    /// script twice already gets.
    /// </para>
    /// </remarks>
    /// <param name="sibling">A preparation of <paramref name="siblingCode"/>.</param>
    /// <param name="siblingCode">The text <paramref name="sibling"/> was prepared from.</param>
    /// <param name="code">The text to prepare.</param>
    /// <param name="options">The options <paramref name="sibling"/> was prepared with.</param>
    /// <param name="variant">The preparation of <paramref name="code"/>, when this answers <see langword="true"/>.</param>
    /// <returns>Whether <paramref name="code"/> was derived; when not, the caller parses it as usual.</returns>
    internal static bool TryPrepareScriptVariant(
        in Prepared<Script> sibling,
        string siblingCode,
        string code,
        ScriptPreparationOptions? options,
        out Prepared<Script> variant)
    {
        variant = default;
        options ??= ScriptPreparationOptions.Default;

        if (sibling.Program is not { } siblingProgram
            || sibling.ParserOptions is null
            || options.CollectReferencedGlobals
            || code.Length != siblingCode.Length
            || !NodePositions.Available)
        {
            return false;
        }

        var prefix = siblingCode.AsSpan().CommonPrefixLength(code.AsSpan());
        if (prefix == code.Length)
        {
            return false;
        }

        // Tree positions index the padded input a source offset prepends; the sibling parsed, so it fits an int.
        var sourceOffset = options.ParsingOptions.SourceOffset;
        var padding = (int) AcornimaExtensions.GetSourceOffsetPaddingLength(sourceOffset);

        var path = PathTo(siblingProgram, padding + prefix);
        if (path[path.Count - 1] is not (NumericLiteral or StringLiteral) || !PathAllowsVariant(path))
        {
            return false;
        }

        var literal = (Literal) path[path.Count - 1];
        var start = literal.Start - padding;
        var end = literal.End - padding;
        if (!siblingCode.AsSpan(end).SequenceEqual(code.AsSpan(end)))
        {
            return false;
        }

        Literal? replacement = literal is NumericLiteral
            ? VariantNumericLiteral(literal.Raw, code.Substring(start, end - start))
            : VariantStringLiteral(literal.Raw, code.Substring(start, end - start));
        if (replacement is null)
        {
            return false;
        }

        NodePositions.Copy(literal, replacement);

        try
        {
            var rewriter = new VariantRewriter(path, replacement);
            if (rewriter.Visit(siblingProgram) is not Script script || !rewriter.Completed)
            {
                return false;
            }

            // The one string a parse would have stamped on every function and recorded beside the program.
            string? sourceText = null;
            if (options.ParsingOptions.RetainFunctionSourceText)
            {
                sourceText = padding > 0 ? AcornimaExtensions.CreateSourceOffsetPadding(sourceOffset, padding) + code : code;
            }

            Publish(rewriter.Built, options, sourceText);
            if (sourceText is not null)
            {
                RecordSourceText(script, sourceText);
            }

            variant = new Prepared<Script>(script, sibling.ParserOptions, referencedGlobals: null, sibling.ParsingConstraints);
            return true;
        }
        catch (Exception e) when (e is ScriptPreparationException or InsufficientExecutionStackException)
        {
            // A path too deep to walk again; the parse the caller falls back to reports it the way it always has.
            return false;
        }
    }

    /// <summary>
    /// The nodes from <paramref name="root"/> down to the deepest one whose range holds <paramref name="position"/>:
    /// one child per level, so the walk costs the depth times the fan-out and never the tree.
    /// </summary>
    private static List<Node> PathTo(Node root, int position)
    {
        var path = new List<Node>();
        var node = root;
        while (true)
        {
            path.Add(node);

            Node? next = null;
            foreach (var child in node.ChildNodes)
            {
                if (child.Start <= position && position < child.End)
                {
                    next = child;
                    break;
                }
            }

            if (next is null)
            {
                return path;
            }

            node = next;
        }
    }

    /// <summary>
    /// Whether every node on <paramref name="path"/> may be copied while the rest of its subtree stays shared; see
    /// the remarks on <see cref="TryPrepareScriptVariant"/>.
    /// </summary>
    private static bool PathAllowsVariant(List<Node> path)
    {
        for (var i = 0; i < path.Count - 1; i++)
        {
            var node = path[i];
            var next = path[i + 1];
            switch (node)
            {
                case Directive:
                case IFunction { Async: true, Generator: true }:
                    return false;

                case IProperty property:
                    if (!property.Computed && ReferenceEquals(property.Key, next))
                    {
                        return false;
                    }

                    // A method's or an accessor's source text is the whole property, cut from the text its function's
                    // state holds; a function off the path keeps the sibling's.
                    if (property.Value is IFunction function && !ReferenceEquals(function, next))
                    {
                        return false;
                    }

                    break;

                case IClass @class:
                    // A class constructor's source text is the whole class, cut the same way: unless the class has
                    // none of its own, its constructor has to be on the path.
                    foreach (var element in @class.Body.Body)
                    {
                        if (element is MethodDefinition { Kind: PropertyKind.Constructor } constructor
                            && (i + 2 >= path.Count || !ReferenceEquals(path[i + 2], constructor)))
                        {
                            return false;
                        }
                    }

                    break;
            }
        }

        return true;
    }

    /// <summary>
    /// The literal <paramref name="raw"/> reads as, when both it and <paramref name="siblingRaw"/> are a plain
    /// decimal integer short enough to be exact in a double without rounding: <c>0</c> or <c>[1-9][0-9]*</c>, at most
    /// fifteen digits.
    /// </summary>
    private static NumericLiteral? VariantNumericLiteral(string siblingRaw, string raw)
    {
        const int MaxExactDigits = 15;
        if (!IsPlainInteger(siblingRaw) || !IsPlainInteger(raw))
        {
            return null;
        }

        long value = 0;
        foreach (var c in raw)
        {
            value = value * 10 + (c - '0');
        }

        return new NumericLiteral(value, raw);

        static bool IsPlainInteger(string raw)
        {
            if (raw.Length is 0 or > MaxExactDigits || (raw[0] == '0' && raw.Length > 1))
            {
                return false;
            }

            foreach (var c in raw)
            {
                if (c is < '0' or > '9')
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// The literal <paramref name="raw"/> reads as, when both it and <paramref name="siblingRaw"/> are one string
    /// literal between the same quotes with no escape and no line terminator, so the value is the text between them.
    /// </summary>
    private static StringLiteral? VariantStringLiteral(string siblingRaw, string raw)
    {
        var quote = siblingRaw[0];
        if (raw.Length < 2 || raw[0] != quote || raw[raw.Length - 1] != quote || !IsPlain(siblingRaw) || !IsPlain(raw))
        {
            return null;
        }

        return new StringLiteral(raw.Substring(1, raw.Length - 2), raw);

        bool IsPlain(string raw)
        {
            for (var i = 1; i < raw.Length - 1; i++)
            {
                var c = raw[i];
                if (c == quote || c is '\\' or '\n' or '\r' or '\u2028' or '\u2029')
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Gives each copied node, innermost first, what a preparation of the new text would have published on it: the
    /// static analysis's state, or the retained <paramref name="sourceText"/> when the analysis is off.
    /// </summary>
    private static void Publish(List<Node> built, ScriptPreparationOptions options, string? sourceText)
    {
        if (options.StaticAnalysis)
        {
            // Only the identifier lane reads the analyzer's scope state, and no identifier is ever on the path.
            var analyzer = new AstAnalyzer(options, referencedGlobals: null);
            foreach (var node in built)
            {
                analyzer.Analyze(node, sourceText);
            }
        }
        else if (sourceText is not null)
        {
            foreach (var node in built)
            {
                if (CarriesSourceText(node.Type))
                {
                    node.UserData = sourceText;
                }
            }
        }
    }

    /// <summary>
    /// Copies the nodes on a path and returns every other node as it is. Acornima's generated <c>UpdateWith</c>
    /// builds each copy from the copied child and the original's other children, so the walk descends only into the
    /// one child on the path; a node nothing changed under would come back as itself, which marks the path broken.
    /// </summary>
    private sealed class VariantRewriter(List<Node> path, Literal replacement) : AstRewriter
    {
        private int _depth;
        private bool _broken;

        /// <summary>The copies, innermost first: the order a parse finishes them in.</summary>
        public List<Node> Built { get; } = new(path.Count);

        public bool Completed => !_broken && Built.Count == path.Count;

        public override object? Visit(Node node)
        {
            if (_depth >= path.Count || !ReferenceEquals(node, path[_depth]))
            {
                return node;
            }

            if (_depth == path.Count - 1)
            {
                Built.Add(replacement);
                return replacement;
            }

            _depth++;
            var copy = (Node) base.Visit(node)!;
            _depth--;

            if (ReferenceEquals(copy, node))
            {
                _broken = true;
                return node;
            }

            NodePositions.Copy(node, copy);
            Built.Add(copy);
            return copy;
        }
    }

    /// <summary>
    /// The <c>init</c> accessors of <see cref="Node.Range"/> and <see cref="Node.Location"/>, bound once. A copy made by
    /// <c>UpdateWith</c> carries neither, and every reader of a position — a stack trace, the debugger,
    /// <c>Function.prototype.toString</c> — needs the original's. Bound from the property metadata of a type named
    /// statically, which the trimmer keeps; when binding fails, nothing is derived.
    /// </summary>
    private static class NodePositions
    {
        private static readonly Action<Node, Range>? SetRange = Bind<Range>(nameof(Node.Range));
        private static readonly Action<Node, SourceLocation>? SetLocation = Bind<SourceLocation>(nameof(Node.Location));

        public static bool Available => SetRange is not null && SetLocation is not null;

        public static void Copy(Node from, Node to)
        {
            SetRange!(to, from.Range);
            SetLocation!(to, from.Location);
        }

        private static Action<Node, T>? Bind<T>(string name)
        {
            var setter = typeof(Node).GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.SetMethod;
            return setter is null
                ? null
                : (Action<Node, T>?) Delegate.CreateDelegate(typeof(Action<Node, T>), setter, throwOnBindFailure: false);
        }
    }
}
