using Jint.Runtime.Interpreter.Expressions;

namespace Jint.Runtime.CallStack;

/// <summary>
/// The one point a stack frame shows for a node: line and column of the same place in the source.
/// </summary>
/// <remarks>
/// It is the start of the node, with two exceptions. A member is shown at its property name, so that the calls of
/// <c>a.b().c()</c> have positions of their own; for a method name, Node.js shows the same point. A function that is
/// called where it is written is shown at its end, next to the arguments. Every reader of frames takes the point from
/// here: the text of a stack, the frames of the console, the debugger and the sampling profiler.
/// </remarks>
internal static class StackPosition
{
    /// <summary>
    /// The point of the node that was running in the innermost frame.
    /// </summary>
    public static Position Of(Node? node)
    {
        if (node is ChainExpression chain)
        {
            node = chain.Expression;
        }

        if (node is MemberExpression member)
        {
            node = member.Property;
        }

        return node?.LocationRef.Start ?? default;
    }

    /// <summary>
    /// The point of a call in the frame of the caller, given what the call pushed: the expression that was called.
    /// </summary>
    public static Position OfCallee(JintExpression? callee)
    {
        var node = callee?._expression;
        return node is IFunction ? node.LocationRef.End : Of(node);
    }
}
