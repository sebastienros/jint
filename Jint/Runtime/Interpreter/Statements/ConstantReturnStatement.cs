using Jint.Native;

namespace Jint.Runtime.Interpreter.Statements;

internal sealed class ConstantStatement : JintStatement
{
    private readonly JsValue _value;
    private readonly CompletionType _completionType;

    public ConstantStatement(Statement statement, CompletionType completionType, JsValue value) : base(statement)
    {
        _completionType = completionType;
        _value = value;
    }

    protected override Completion ExecuteInternal(EvaluationContext context) => new(_completionType, _value, _statement);

    internal override JsValue? ExecuteDirect(EvaluationContext context)
    {
        context.PrepareFor(_statement);
        context.ChargeStatement(_statement);
        return _completionType == CompletionType.Return ? _value : null;
    }
}
