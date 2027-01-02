using Jint.Native;
using Jint.Runtime.Interpreter.Expressions;

namespace Jint.Runtime.Interpreter.Statements;

/// <summary>
/// http://www.ecma-international.org/ecma-262/5.1/#sec-12.13
/// </summary>
internal sealed class JintThrowStatement : JintStatement<ThrowStatement>
{
    private readonly JintExpression _argument;

    public JintThrowStatement(ThrowStatement statement) : base(statement)
    {
        _argument = JintExpression.Build(statement.Argument);
    }

    protected override Completion ExecuteInternal(EvaluationContext context)
    {
        var value = _argument.GetValue(context);

        // Nothing is thrown yet, and the debugger must not hear of it.
        if (context.IsSuspended())
        {
            return SuspendedInOperand(context, _statement);
        }

        if (context.DebugMode)
        {
            context.Engine.Debugger.OnExceptionThrown(value, _argument._expression.Location);
        }

        return new Completion(CompletionType.Throw, value, _argument._expression);
    }

    internal override JsValue? ExecuteDirect(EvaluationContext context)
    {
        context.PrepareFor(_statement);
        context.ChargeStatement(_statement);
        return new ThrownValue(new Completion(CompletionType.Throw, _argument.GetValue(context), _argument._expression));
    }
}

/// <summary>
/// A throw on its way out of statements that run with <see cref="JintStatement.ExecuteDirect"/>, which stands where a
/// returned value would. It becomes the completion again where those statements end, and never reaches a script.
/// </summary>
/// <remarks>
/// A <c>try</c> in the same function then catches it without an exception of .NET. The statement does not raise one,
/// because it cannot tell whether there is such a <c>try</c> around it.
/// </remarks>
internal sealed class ThrownValue : JsValue
{
    internal readonly Completion _completion;

    internal ThrownValue(in Completion completion)
        : base(InternalTypes.TailCall)
    {
        _completion = completion;
    }

    /// <summary>
    /// The completion of statements that ended with <paramref name="end"/>, which one of them returned or threw.
    /// </summary>
    internal static Completion ToCompletion(JsValue end, Node source)
        => end is ThrownValue thrown ? thrown._completion : new Completion(CompletionType.Return, end, source);

    public override object? ToObject() => throw new InvalidOperationException("A thrown value escaped the statements that run directly.");
}
