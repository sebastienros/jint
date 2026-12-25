namespace Jint.Runtime.Interpreter;

/// <summary>
/// Decides at build time whether evaluating a node could suspend the generator or async frame it runs in.
/// </summary>
/// <remarks>
/// <para>
/// A <c>yield</c> or <c>await</c> anywhere inside the node counts, unless it sits in a nested function,
/// whose suspensions belong to that function's own frame. Class nodes are descended conservatively: a
/// computed member key evaluates in the enclosing frame.
/// </para>
/// <para>
/// The answer lets a handler keep its resume bookkeeping off the path that cannot suspend.
/// <c>JintObjectExpression</c> decides its shape-backed build with it, <c>JintVariableDeclaration</c>
/// whether a declaration list has to remember the declarator it suspended at, <c>JintCallExpression</c>
/// and <c>JintNewExpression</c> whether a call has to keep its callee for a resume in its arguments,
/// <c>JintImportExpression</c> whether an <c>import()</c> has to keep its specifier for a resume in its options, and
/// <c>ClassDefinition</c> whether a class has to stop at a suspended decorator or park what it built for a resume in
/// its heritage or a computed key.
/// </para>
/// </remarks>
internal static class MaySuspendVisitor
{
    internal static bool MaySuspend(Node node) => !IsLeaf(node) && MaySuspend(node, SyntaxNesting.StartWalk());

    // Most of what a call's handler asks about: answered without starting a walk, or listing children there are none of.
    private static bool IsLeaf(Node node) => node.Type is NodeType.Identifier or NodeType.Literal;

    private static bool MaySuspend(Node node, int depth)
    {
        if (node.Type is NodeType.YieldExpression or NodeType.AwaitExpression)
        {
            return true;
        }

        if (node.Type is NodeType.FunctionDeclaration or NodeType.FunctionExpression or NodeType.ArrowFunctionExpression)
        {
            return false;
        }

        SyntaxNesting.CheckLevel(node, depth);

        foreach (var childNode in node.ChildNodes)
        {
            if (!IsLeaf(childNode) && MaySuspend(childNode, depth + 1))
            {
                return true;
            }
        }

        return false;
    }
}
