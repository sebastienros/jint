using Jint.Native;

namespace Jint.Runtime.Interpreter.Expressions;

/// <summary>
/// An assignment with a pattern on the left. The pattern itself is the business of
/// <see cref="DestructuringPatternHandler"/>.
/// </summary>
internal sealed class DestructuringPatternAssignmentExpression : JintExpression
{
    private readonly DestructuringPatternHandler _pattern;
    private readonly JintExpression _right;

    public DestructuringPatternAssignmentExpression(AssignmentExpression expression) : base(expression)
    {
        _pattern = DestructuringPatternHandler.Build((DestructuringPattern) expression.Left);
        _right = Build(expression.Right);
    }

    /// <summary>
    /// AssignmentExpression : LeftHandSideExpression = AssignmentExpression with an ObjectLiteral or
    /// ArrayLiteral target (https://tc39.es/ecma262/#sec-assignment-operators-runtime-semantics-evaluation):
    /// GetValue of the right-hand side first, DestructuringAssignmentEvaluation of the pattern over it
    /// second, and the right-hand side's value is the expression's own.
    /// </summary>
    protected override object EvaluateInternal(EvaluationContext context)
    {
        // A resume inside the pattern finds the value parked with it. Evaluating the right-hand side again would repeat its
        // side effects and destructure a second value (sebastienros/jint#4313).
        if (!_pattern.TryGetResumedArgument(context, out var rightValue))
        {
            rightValue = _right.GetValue(context);

            // `({ a } = await p)`: what came back is the placeholder of the suspension and not the value to destructure. The
            // resume runs this expression again, and the pattern then gets the real one (sebastienros/jint#4086).
            if (context.IsSuspended())
            {
                return rightValue;
            }
        }

        _pattern.Bind(context, rightValue, environment: null);
        return rightValue;
    }
}
