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
        var varEnv = FindVariableScopeOfCopy(engine, in executionContext, _statement);
        var blockEnv = executionContext.LexicalEnvironment;
        if (varEnv is null || ReferenceEquals(varEnv, blockEnv))
        {
            return;
        }

        var funcObj = blockEnv.GetBindingValue(_name, strict: false);

        varEnv.SetMutableBinding(_name, funcObj, strict: false);
    }

    /// <summary>
    /// The scope with the variable to which <paramref name="declaration"/> is copied, or <see langword="null"/> when the
    /// instantiation of the running code decided that it is not copied. Strict code copies nothing, except the code that
    /// the debugger evaluates where strict code is paused.
    /// <para>
    /// The answer belongs to the declaration and not to its name: functions of one name in blocks of different depth can
    /// differ. It also stays the same while the code runs. A variable that was deleted before the function is evaluated
    /// comes back with the copy
    /// (<see href="https://tc39.es/ecma262/#sec-object-environment-records-setmutablebinding-n-v-s"/>). Shared with the
    /// declaration that is the body of an <c>if</c> statement (<see cref="JintIfStatement"/>).
    /// </para>
    /// </summary>
    internal static Environment? FindVariableScopeOfCopy(
        Engine engine,
        in ExecutionContext executionContext,
        FunctionDeclaration declaration)
    {
        if (executionContext.Function is { _functionDefinition: { } definition })
        {
            if (executionContext.Strict)
            {
                return null;
            }

            var copied = definition.Initialize().AnnexBFunctionDeclarations;
            return copied is not null && copied.Contains(declaration) ? executionContext.VariableEnvironment : null;
        }

        Environment? scope = null;
        engine._annexBFunctionDeclarations?.TryGetValue(declaration, out scope);
        return scope;
    }
}
