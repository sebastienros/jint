using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Runtime.Interpreter.Expressions;

namespace Jint.Runtime.Interpreter.Statements;

/// <summary>
/// http://www.ecma-international.org/ecma-262/5.1/#sec-12.6.1
/// </summary>
internal sealed class JintDoWhileStatement : JintIterationStatement<DoWhileStatement>
{
    private readonly ProbablyBlockStatement _body;
    private readonly JintExpression _test;

    // Null for a body that has to run as the statement it is.
    private readonly LoopBody? _loopBody;

    public JintDoWhileStatement(DoWhileStatement statement) : base(statement)
    {
        _body = new ProbablyBlockStatement(statement.Body);
        _test = JintExpression.Build(statement.Test);

        _loopBody = SuspensionPoints.MaySuspend(statement) ? null : LoopBody.TryCreate(in _body, statement.Body);
    }

    protected override Completion ExecuteInternal(EvaluationContext context)
    {
        if (_loopBody is not null && LoopBody.CanRun(context))
        {
            return RunLoop<LoopBody.DoWhileLoop>(context, _loopBody, _test, update: null);
        }

        return ExecuteStatements(context);
    }

    // Out of line, because its frame is large, and a body that runs through RunLoop may call this function again.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private Completion ExecuteStatements(EvaluationContext context)
    {
        JsValue v = JsValue.Undefined;
        bool iterating;
        var suspensionNode = GetSuspensionNode(context.Engine.ExecutionContext.Suspendable);
        var skipBodyOnce = suspensionNode is not null && IsNodeInsideRange(suspensionNode, _statement.Test.Range);

        do
        {
            if (!skipBodyOnce)
            {
                var completion = _body.Execute(context);
                if (!completion.Value.IsEmpty)
                {
                    v = completion.Value;
                }

                // Check for generator suspension - if the generator is suspended, we need to exit the loop
                if (context.IsSuspended())
                {
                    var generator = context.Engine.ExecutionContext.Generator;
                    var suspendedValue = generator?._suspendedValue ?? completion.Value;
                    return new Completion(CompletionType.Return, suspendedValue, _statement);
                }

                if (BreaksLoop(in completion))
                {
                    return new Completion(CompletionType.Normal, v, _statement);
                }

                if (completion.Type != CompletionType.Normal && !ContinuesLoop(in completion))
                {
                    return completion;
                }
            }
            else
            {
                skipBodyOnce = false;
            }

            if (context.DebugMode)
            {
                context.Engine.Debugger.OnStep(_test._expression);
            }

            var testValue = _test.GetValue(context);

            // Check for async/generator suspension after evaluating the test expression
            if (context.IsSuspended())
            {
                var generator = context.Engine.ExecutionContext.Generator;
                var asyncFn = context.Engine.ExecutionContext.AsyncFunction;
                var suspendedValue = generator?._suspendedValue ?? asyncFn?._resumeValue ?? JsValue.Undefined;
                return new Completion(CompletionType.Return, suspendedValue, _statement);
            }

            iterating = TypeConverter.ToBoolean(testValue);
        } while (iterating);

        return new Completion(CompletionType.Normal, v, ((JintStatement) this)._statement);
    }
}
