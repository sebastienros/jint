using Jint.Native;

namespace Jint.Runtime.Interpreter.Expressions;

internal sealed class JintTemplateLiteralExpression : JintExpression
{
    internal readonly TemplateLiteral _templateLiteralExpression;
    internal readonly JintExpression[] _expressions;
    private readonly bool _maySuspend;

    public JintTemplateLiteralExpression(TemplateLiteral expression) : base(expression)
    {
        _templateLiteralExpression = expression;
        _maySuspend = SuspensionPoints.MaySuspend(expression);
        ref readonly var expressions = ref expression.Expressions;
        _expressions = new JintExpression[expressions.Count];
        for (var i = 0; i < expressions.Count; i++)
        {
            _expressions[i] = Build(expressions[i]);
        }
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        var parts = new ConcatenationBuilder(context);
        try
        {
            return EvaluateParts(context, ref parts) ? parts.ToJsString() : JsString.Empty;
        }
        finally
        {
            parts.Dispose();
        }
    }

    /// <summary>
    /// Evaluates the template into <paramref name="parts"/>, which is new, and returns false when a substitution suspended.
    /// </summary>
    /// <param name="context">The context of the running script.</param>
    /// <param name="parts">Receives the parts.</param>
    /// <param name="startIndex">
    /// How many substitutions, each with the text before it, the caller has evaluated itself. Only for a template that
    /// cannot suspend.
    /// </param>
    internal bool EvaluateParts(EvaluationContext context, ref ConcatenationBuilder parts, int startIndex = 0)
    {
        var suspendable = context.Engine.ExecutionContext.Suspendable;
        ref readonly var elements = ref _templateLiteralExpression.Quasis;

        bool resumeMidIteration = false;
        if (suspendable is { IsResuming: true }
            && suspendable.Data.TryTake(this, out TemplateLiteralSuspendData? suspendData))
        {
            // The saved accumulator already includes the quasi at startIndex (we
            // appended it before evaluating the interpolation that suspended).
            parts.Restore(suspendData.Deferred, suspendData.Accumulator);
            startIndex = suspendData.NextExpressionIndex;
            resumeMidIteration = true;
        }

        var unboxed = !_maySuspend && context.CanEvaluateUnboxed;
        for (var i = startIndex; i < elements.Count; i++)
        {
            // Skip the quasi append for the resume iteration — it's already there.
            if (!(i == startIndex && resumeMidIteration))
            {
                parts.Append(elements[i].Value.Cooked);
            }

            if (i < _expressions.Length)
            {
                var expression = _expressions[i];
                JsValue? value;
                double number;
                if (unboxed)
                {
                    value = EvaluateOperandNumberOrValue(context, expression, expression._expression is NonLogicalBinaryExpression, out number);
                }
                else
                {
                    value = NumberOrValue(expression.GetValue(context), out number);
                }

                // Without this break, side effects in interpolations after a suspended
                // one would continue to run during the suspended pass.
                if (context.IsSuspended())
                {
                    if (suspendable is not null)
                    {
                        var data = suspendable.Data.GetOrCreate<TemplateLiteralSuspendData>(this);
                        data.Deferred = parts.Deferred;
                        data.Accumulator = parts.Text.ToString();
                        data.NextExpressionIndex = i;
                    }

                    return false;
                }

                if (value is null)
                {
                    parts.Append(number);
                }
                else if (value.IsString())
                {
                    parts.Append(value.AsStringNoTypeCheck());
                }
                else
                {
                    parts.Append(TypeConverter.ToStringNonString(value));
                }
            }
        }

        return true;
    }
}
