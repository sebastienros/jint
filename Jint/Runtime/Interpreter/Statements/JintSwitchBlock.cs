using Jint.Native;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter.Expressions;
using Environment = Jint.Runtime.Environments.Environment;
using Range = Acornima.Range;

namespace Jint.Runtime.Interpreter.Statements;

internal sealed class JintSwitchBlock
{
    private readonly JintSwitchCase[] _jintSwitchBlock;
    private readonly DeclarationCache _lexicalDeclarations;

    public JintSwitchBlock(NodeList<SwitchCase> switchBlock)
    {
        _jintSwitchBlock = new JintSwitchCase[switchBlock.Count];
        List<ScopedDeclaration>? declarations = null;
        var allLexicalScoped = true;

        for (var i = 0; i < _jintSwitchBlock.Length; i++)
        {
            var switchCase = new JintSwitchCase(switchBlock[i]);
            _jintSwitchBlock[i] = switchCase;

            if (switchCase.LexicalDeclarations.Declarations.Count > 0)
            {
                declarations ??= [];
                declarations.AddRange(switchCase.LexicalDeclarations.Declarations);
                allLexicalScoped &= switchCase.LexicalDeclarations.AllLexicalScoped;
            }
        }

        _lexicalDeclarations = new DeclarationCache(declarations ?? [], allLexicalScoped);
    }

    public Completion Execute(EvaluationContext context, JsValue input)
    {
        return Execute(context, input, startIndex: 0, hit: false, resumed: null);
    }

    public Completion? ExecuteResume(EvaluationContext context, Node suspensionNode)
    {
        var temp = _jintSwitchBlock;
        for (var i = 0; i < temp.Length; i++)
        {
            var clause = temp[i];
            if (!JintStatement.IsNodeInsideRange(suspensionNode, in clause.Range))
            {
                continue;
            }

            // Taken, not only read: an error that leaves the block then leaves nothing for its next evaluation.
            SwitchBlockSuspendData? resumed = null;
            context.Engine.ExecutionContext.Suspendable?.Data.TryTake(this, out resumed);

            var suspendedInTest = clause.TestRange is { } testRange && JintStatement.IsNodeInsideRange(suspensionNode, in testRange);
            return Execute(context, resumed?.Input ?? JsValue.Undefined, i, hit: !suspendedInTest, resumed);
        }

        return null;
    }

    private Completion Execute(EvaluationContext context, JsValue input, int startIndex, bool hit, SwitchBlockSuspendData? resumed)
    {
        return _lexicalDeclarations.Declarations.Count == 0
            ? EvaluateClauses(context, input, startIndex, hit, resumed, blockEnv: null, oldEnv: null)
            : EvaluateClausesInBlockEnvironment(context, input, startIndex, hit, resumed);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-switch-statement-runtime-semantics-evaluation
    /// </summary>
    private Completion EvaluateClausesInBlockEnvironment(
        EvaluationContext context,
        JsValue input,
        int startIndex,
        bool hit,
        SwitchBlockSuspendData? resumed)
    {
        var engine = context.Engine;
        var oldEnv = resumed?.OuterEnvironment ?? engine.ExecutionContext.LexicalEnvironment;
        var blockEnv = resumed?.BlockEnvironment;
        if (blockEnv is null)
        {
            blockEnv = JintEnvironment.NewDeclarativeEnvironment(engine, oldEnv);
            JintStatementList.BlockDeclarationInstantiation(blockEnv, _lexicalDeclarations);
        }

        engine.UpdateLexicalEnvironment(blockEnv);
        try
        {
            return EvaluateClauses(context, input, startIndex, hit, resumed, blockEnv, oldEnv);
        }
        finally
        {
            // A clause's statements hand a script error back as a completion, but its test throws.
            engine.UpdateLexicalEnvironment(oldEnv);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-runtime-semantics-caseblockevaluation
    /// </summary>
    private Completion EvaluateClauses(
        EvaluationContext context,
        JsValue input,
        int startIndex,
        bool hit,
        SwitchBlockSuspendData? resumed,
        DeclarativeEnvironment? blockEnv,
        Environment? oldEnv)
    {
        var v = resumed?.AccumulatedValue ?? JsValue.Undefined;
        var defaultCaseIndex = resumed?.DefaultCaseIndex ?? -1;
        var l = context.LastSyntaxElement;

        var i = startIndex;
        var temp = _jintSwitchBlock;

start:
        for (; i < temp.Length; i++)
        {
            var clause = temp[i];
            if (!hit)
            {
                if (clause.Test == null)
                {
                    defaultCaseIndex = i;
                    continue;
                }

                var clauseSelector = clause.Test.GetValue(context);
                if (context.IsSuspended())
                {
                    SaveSuspendData(context, input, defaultCaseIndex, v, blockEnv, oldEnv);
                    var suspendedValue = context.Engine.ExecutionContext.Suspendable?.SuspendedValue ?? JsValue.Undefined;
                    return new Completion(CompletionType.Return, suspendedValue, clause.Test._expression);
                }

                if (clauseSelector != input)
                {
                    continue;
                }

                hit = true;
            }

            var r = clause.Consequent.Execute(context);
            if (context.IsSuspended())
            {
                SaveSuspendData(context, input, defaultCaseIndex, v, blockEnv, oldEnv);
            }

            if (r.Type != CompletionType.Normal)
            {
                return r.UpdateEmpty(v);
            }

            l = r._source;
            v = r.Value.IsUndefined() ? v : r.Value;
        }

        // do we need to execute the default case ?
        if (!hit && defaultCaseIndex != -1)
        {
            // jump back to loop and start from default case
            hit = true;
            i = defaultCaseIndex;
            goto start;
        }

        return new Completion(CompletionType.Normal, v, l);
    }

    private void SaveSuspendData(
        EvaluationContext context,
        JsValue input,
        int defaultCaseIndex,
        JsValue value,
        DeclarativeEnvironment? blockEnv,
        Environment? oldEnv)
    {
        var suspendable = context.Engine.ExecutionContext.Suspendable;
        if (suspendable is not null)
        {
            var data = suspendable.Data.GetOrCreate<SwitchBlockSuspendData>(this);
            data.Input = input;
            data.DefaultCaseIndex = defaultCaseIndex;
            data.AccumulatedValue = value;
            data.BlockEnvironment = blockEnv;
            data.OuterEnvironment = oldEnv;
        }
    }

    private sealed class JintSwitchCase
    {
        internal readonly JintStatementList Consequent;
        internal readonly JintExpression? Test;
        internal readonly DeclarationCache LexicalDeclarations;
        internal readonly Range Range;
        internal readonly Range? TestRange;

        public JintSwitchCase(SwitchCase switchCase)
        {
            // blockLevel: a CaseClause / DefaultClause StatementList carries Annex B B.3.2's
            // var-scope alias exactly as a Block's does.
            Consequent = new JintStatementList(statement: null, switchCase.Consequent, CompletionValueObservability.Inherit, blockLevel: true);
            LexicalDeclarations = DeclarationCacheBuilder.Build(switchCase);
            Range = switchCase.Range;
            TestRange = switchCase.Test?.Range;

            if (switchCase.Test != null)
            {
                Test = JintExpression.Build(switchCase.Test);
            }
        }
    }
}
