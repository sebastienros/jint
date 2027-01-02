using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Runtime.Interpreter.Expressions;

namespace Jint.Runtime.Interpreter.Statements;

/// <summary>
/// http://www.ecma-international.org/ecma-262/5.1/#sec-12.6.2
/// </summary>
internal sealed class JintWhileStatement : JintIterationStatement<WhileStatement>
{
    private readonly ProbablyBlockStatement _body;
    private readonly JintExpression _test;
    private readonly bool _testMaySuspend;

    // Null for a body that has to run as the statement it is.
    private readonly LoopBody? _loopBody;

    public JintWhileStatement(WhileStatement statement) : base(statement)
    {
        _body = new ProbablyBlockStatement(statement.Body);
        _test = JintExpression.Build(statement.Test);
        _testMaySuspend = SuspensionPoints.MaySuspend(statement.Test);

        _loopBody = SuspensionPoints.MaySuspend(statement) ? null : LoopBody.TryCreate(in _body, statement.Body);
    }

    protected override Completion ExecuteInternal(EvaluationContext context)
    {
        if (_loopBody is not null && LoopBody.CanRun(context))
        {
            return RunLoop<LoopBody.WhileLoop>(context, _loopBody, _test, update: null);
        }

        return ExecuteStatements(context);
    }

    // Out of line, because its frame is large, and a body that runs through RunLoop may call this function again.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private Completion ExecuteStatements(EvaluationContext context)
    {
        var v = JsValue.Undefined;
        var suspensionNode = GetSuspensionNode(context.Engine.ExecutionContext.Suspendable);
        var skipTestOnce = suspensionNode is not null && IsNodeInsideRange(suspensionNode, _statement.Body.Range);

        while (true)
        {
            if (!skipTestOnce)
            {
                if (context.DebugMode)
                {
                    context.Engine.Debugger.OnStep(_test._expression);
                }

                var testHeld = _test.GetBooleanValue(context);

                // Asked before the result is used: a yield that suspends can leave a true value behind.
                if (_testMaySuspend && context.IsSuspended())
                {
                    return SuspendedInOperand(context, _statement);
                }

                if (!testHeld)
                {
                    return new Completion(CompletionType.Normal, v, _statement);
                }
            }

            skipTestOnce = false;

            var completion = _body.Execute(context);

            if (!completion.Value.IsEmpty)
            {
                v = completion.Value;
            }

            // Check for suspension - if suspended, we need to exit the loop
            if (context.IsSuspended())
            {
                var bodySuspendable = context.Engine.ExecutionContext.Suspendable;
                var suspendedValue = bodySuspendable?.SuspendedValue ?? completion.Value;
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
    }
}
