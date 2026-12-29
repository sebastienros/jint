using System.Runtime.CompilerServices;
using Jint.Native.Function;
using Jint.Runtime.Interpreter.Statements;
using Jint.Runtime.Modules;

namespace Jint.Runtime.Interpreter;

/// <summary>
/// Which nodes of a generator, an async function or a module with top-level await can suspend the frame they run in:
/// a node that is a suspension point, and every node around one.
/// </summary>
/// <remarks>
/// <para>
/// A suspension point is an <c>await</c>, a <c>yield</c>, a <c>for await</c>, an <c>await using</c>, whose disposal the
/// statement around it awaits, and the <c>return Expression;</c> of an async generator. One in a nested function belongs
/// to that function's own frame. The decorators, the heritage and the computed keys of a class run in the frame around it.
/// </para>
/// <para>
/// <see cref="MarkBody"/> finds them all in one walk over the body, before a handler of the body is built, and leaves the
/// answer on the syntax tree. <see cref="MaySuspend"/> only reads it, so a handler can ask when it is built, whatever is
/// below it, and a handler that builds its operands on first use asks no later than any other. Two places create a body
/// that can suspend, and both mark it: <see cref="JintFunctionDefinition.BuildState"/>, for every function however it was
/// written or prepared, and <see cref="SourceTextModuleRecord"/>. All other code is never walked, and a node without a
/// mark cannot suspend.
/// </para>
/// <para>
/// A handler that takes a lane without resume bookkeeping for a node wrongly without a mark would repeat side effects or
/// lose a value, and nothing would throw. So where <see cref="HostContractVerification"/> is on, a frame that suspends
/// calls <see cref="Verify"/>.
/// </para>
/// </remarks>
internal static class SuspensionPoints
{
    // The suspension points Verify has found marked. Keyed by syntax node, so it holds nothing of an engine.
    private static readonly ConditionalWeakTable<Node, Mark> _verified = new();

    /// <summary>
    /// Whether evaluating <paramref name="node"/> can suspend the frame it runs in.
    /// </summary>
    internal static bool MaySuspend(Node node)
    {
        return node.UserData switch
        {
            Mark => true,
            JintBlockStatement.BlockState blockState => blockState.MaySuspend,
            // A class keeps its source text on the node, so its parts answer.
            _ => node.Type is NodeType.ClassDeclaration or NodeType.ClassExpression
                 && ((IClass) node).AnyPartEvaluatedInEnclosingFrame(elementDecorators: true, MaySuspend),
        };
    }

    /// <summary>
    /// Whether evaluating one of <paramref name="nodes"/> can suspend the frame they run in.
    /// </summary>
    internal static bool AnyMaySuspend<T>(ReadOnlySpan<T> nodes) where T : Node?
    {
        foreach (var node in nodes)
        {
            if (node is not null && MaySuspend(node))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Marks what can suspend in <paramref name="body"/>: a function's body, or a module.
    /// </summary>
    /// <remarks>
    /// The marks are the same for every engine that runs the tree. The caller publishes the walk: no engine may build a
    /// handler of the body before it is done. What the static analysis left on a marked node is replaced, which only a
    /// member expression's name can be, and its handler works that out again; a <c>return</c> of a literal in an async
    /// generator has to lose what it had, because it awaits.
    /// </remarks>
    /// <param name="body">The root of the walk.</param>
    /// <param name="asyncGenerator">Whether the body is an async generator's, whose <c>return Expression;</c> awaits.</param>
    internal static void MarkBody(Node body, bool asyncGenerator)
    {
        _ = Visit(body, asyncGenerator);
    }

    private static bool Visit(Node node, bool asyncGenerator)
    {
        if (node.Type is NodeType.FunctionDeclaration or NodeType.FunctionExpression or NodeType.ArrowFunctionExpression)
        {
            return false;
        }

        using var nesting = SyntaxNesting.Enter();

        var awaitsReturn = asyncGenerator && node is ReturnStatement { Argument: not null };
        var maySuspend = awaitsReturn || IsSuspensionPoint(node);
        foreach (var child in node.ChildNodes)
        {
            maySuspend |= Visit(child, asyncGenerator);
        }

        if (maySuspend)
        {
            SetMark(node, awaitsReturn ? Mark.AwaitedReturn : Mark.Instance);
        }

        return maySuspend;
    }

    private static bool IsSuspensionPoint(Node node)
    {
        return node.Type switch
        {
            NodeType.AwaitExpression or NodeType.YieldExpression => true,
            NodeType.ForOfStatement => ((ForOfStatement) node).Await,
            NodeType.VariableDeclaration => ((VariableDeclaration) node).Kind == VariableDeclarationKind.AwaitUsing,
            _ => false,
        };
    }

    private static void SetMark(Node node, Mark mark)
    {
        if (node.UserData is JintBlockStatement.BlockState blockState)
        {
            blockState.MaySuspend = true;
        }
        else if (node.Type is not (NodeType.ClassDeclaration or NodeType.ClassExpression) && !ReferenceEquals(node.UserData, mark))
        {
            node.UserData = mark;
        }
    }

    /// <summary>
    /// Fails unless the frame that is about to suspend at <paramref name="suspensionPoint"/> runs a body in which that
    /// node and every node around it carry the mark. Call it behind <see cref="HostContractVerification.Enabled"/>.
    /// </summary>
    internal static void Verify(Engine engine, Node suspensionPoint)
    {
        if (_verified.TryGetValue(suspensionPoint, out _))
        {
            return;
        }

        ref readonly var executionContext = ref engine.ExecutionContext;
        if (executionContext.Suspendable is null)
        {
            return;
        }

        Node? body = executionContext.Function switch
        {
            ScriptFunction { _functionDefinition: { } definition } => definition.Function.Body,
            null => (executionContext.ScriptOrModule as SourceTextModuleRecord)?._source,
            _ => null,
        };

        var unmarked = default(Node);
        if (body is null || !FindUnmarked(body, suspensionPoint, ref unmarked))
        {
            HostContractVerification.Fail($"A frame suspends at a {suspensionPoint.Type} that is not in the body it runs.");
        }

        if (unmarked is not null)
        {
            HostContractVerification.Fail($"A frame suspends at a {suspensionPoint.Type} inside a {unmarked.Type} that was taken for one that cannot suspend.");
        }

        _verified.GetValue(suspensionPoint, static _ => Mark.Instance);
    }

    /// <summary>
    /// Whether <paramref name="target"/> is at or below <paramref name="node"/>; <paramref name="unmarked"/> is then the
    /// innermost node between the two that lacks the mark.
    /// </summary>
    private static bool FindUnmarked(Node node, Node target, ref Node? unmarked)
    {
        var found = ReferenceEquals(node, target);
        if (!found && node.Type is not (NodeType.FunctionDeclaration or NodeType.FunctionExpression or NodeType.ArrowFunctionExpression))
        {
            foreach (var child in node.ChildNodes)
            {
                if (FindUnmarked(child, target, ref unmarked))
                {
                    found = true;
                    break;
                }
            }
        }

        if (found && unmarked is null && !MaySuspend(node))
        {
            unmarked = node;
        }

        return found;
    }

    /// <summary>
    /// What <see cref="MarkBody"/> leaves in <see cref="Node.UserData"/>.
    /// </summary>
    internal sealed class Mark
    {
        internal static readonly Mark Instance = new();

        /// <summary>
        /// The mark of an async generator's <c>return Expression;</c>, which is built as <see cref="JintAsyncGeneratorReturnStatement"/>.
        /// </summary>
        internal static readonly Mark AwaitedReturn = new();

        private Mark()
        {
        }
    }
}
