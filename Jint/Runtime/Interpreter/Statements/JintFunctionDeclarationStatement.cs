using Jint.Native;
using Jint.Runtime.Environments;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter.Statements;

internal sealed class JintFunctionDeclarationStatement : JintStatement<FunctionDeclaration>
{
    /// <summary>
    /// True when this declaration is <em>directly</em> contained in the StatementList of a Block, a
    /// CaseClause or a DefaultClause and could therefore carry Annex B's var-scope alias. Decided at
    /// build time from the containing statement list - a top-level declaration, or one reached through
    /// a LabelledStatement, never enters <see cref="ExecuteAnnexBVarScopeAssignment"/> at all.
    /// </summary>
    private readonly bool _blockLevel;

    private readonly Key _name;

    public JintFunctionDeclarationStatement(FunctionDeclaration statement, bool blockLevel = false) : base(statement)
    {
        _name = statement.Id?.Name ?? "";

        // B.3.2 covers FunctionDeclaration only - a GeneratorDeclaration, AsyncFunctionDeclaration or
        // AsyncGeneratorDeclaration in a block stays purely block-scoped.
        _blockLevel = blockLevel && statement.Id is not null && !statement.Generator && !statement.Async;
    }

    protected override Completion ExecuteInternal(EvaluationContext context)
    {
        if (_blockLevel)
        {
            ExecuteAnnexBVarScopeAssignment(context);
        }

        return new Completion(CompletionType.Normal, JsEmpty.Instance, ((JintStatement) this)._statement);
    }

    /// <summary>
    /// The "Block-Level Function Declarations Web Legacy Compatibility Semantics" step of
    /// <see href="https://tc39.es/ecma262/#sec-functiondeclarationinstantiation">FunctionDeclarationInstantiation</see>
    /// and of its
    /// <see href="https://tc39.es/ecma262/#sec-evaldeclarationinstantiation">EvalDeclarationInstantiation</see> /
    /// <see href="https://tc39.es/ecma262/#sec-globaldeclarationinstantiation">GlobalDeclarationInstantiation</see>
    /// siblings:
    /// <code>
    /// Let funcEnv be the running execution context's VariableEnvironment.
    /// Let blockEnv be the running execution context's LexicalEnvironment.
    /// Let funcObj be ! blockEnv.GetBindingValue(funcName, false).
    /// Perform ! funcEnv.SetMutableBinding(funcName, funcObj, false).
    /// </code>
    /// This runs <em>in place of</em> the ordinary FunctionDeclaration Evaluation, i.e. when the
    /// declaration statement is reached, not when the block is entered. The distinction is observable:
    /// the var-scoped alias is <c>undefined</c> until then, and the value taken is the block binding's
    /// current one - which a later same-named declaration in the same block has already overwritten.
    /// </summary>
    private void ExecuteAnnexBVarScopeAssignment(EvaluationContext context)
    {
        var engine = context.Engine;
        var executionContext = engine.ExecutionContext;
        if (executionContext.Strict)
        {
            return;
        }

        var varEnv = executionContext.VariableEnvironment;
        var blockEnv = executionContext.LexicalEnvironment;
        if (ReferenceEquals(varEnv, blockEnv) || !IsAliasEligible(engine, in executionContext, _statement))
        {
            return;
        }

        var funcObj = blockEnv.GetBindingValue(_name, strict: false);

        varEnv.SetMutableBinding(_name, funcObj, strict: false);
    }

    /// <summary>
    /// Whether the instantiation of the running code decided that <paramref name="declaration"/> is copied to a
    /// variable. The answer belongs to the declaration and not to its name: functions of one name in blocks of
    /// different depth can differ. It also stays the same while the code runs. A variable that was deleted before the
    /// function is evaluated comes back with the copy
    /// (<see href="https://tc39.es/ecma262/#sec-object-environment-records-setmutablebinding-n-v-s"/>). Shared with the
    /// declaration that is the body of an <c>if</c> statement (<see cref="JintIfStatement"/>).
    /// </summary>
    internal static bool IsAliasEligible(Engine engine, in ExecutionContext executionContext, FunctionDeclaration declaration)
    {
        var copied = executionContext.Function is { _functionDefinition: { } definition }
            ? definition.Initialize().AnnexBFunctionDeclarations
            : engine._annexBFunctionDeclarations;

        return copied is not null && copied.Contains(declaration);
    }
}
