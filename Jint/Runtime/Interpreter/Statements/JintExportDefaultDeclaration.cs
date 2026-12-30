using Jint.Native;
using Jint.Native.AsyncFunction;
using Jint.Native.Function;
using Jint.Runtime.Interpreter.Expressions;
using Jint.Runtime.Modules;

namespace Jint.Runtime.Interpreter.Statements;

internal sealed class JintExportDefaultDeclaration : JintStatement<ExportDefaultDeclaration>
{
    private readonly ClassDefinition? _classDefinition;
    private readonly JintFunctionDeclarationStatement? _functionDeclaration;
    private readonly JintExpression? _assignmentExpression;
    private readonly JintExpression? _simpleExpression;

    public JintExportDefaultDeclaration(ExportDefaultDeclaration statement) : base(statement)
    {
        if (statement.Declaration is ClassDeclaration classDeclaration)
        {
            _classDefinition = new ClassDefinition(className: classDeclaration.Id?.Name ?? "default", classDeclaration);
        }
        else if (statement.Declaration is FunctionDeclaration functionDeclaration)
        {
            _functionDeclaration = new JintFunctionDeclarationStatement(functionDeclaration);
        }
        else if (statement.Declaration is AssignmentExpression assignmentExpression)
        {
            _assignmentExpression = JintAssignmentExpression.Build(assignmentExpression);
        }
        else
        {
            _simpleExpression = JintExpression.Build((Expression) statement.Declaration);
        }
    }

    /// <summary>
    ///  https://tc39.es/ecma262/#sec-exports-runtime-semantics-evaluation
    /// </summary>
    protected override Completion ExecuteInternal(EvaluationContext context)
    {
        var env = context.Engine.ExecutionContext.LexicalEnvironment;
        var asyncFn = context.Engine.ExecutionContext.AsyncFunction;

        if (_functionDeclaration is not null)
        {
            // InitializeEnvironment has bound the function. One with a name is a statement of its own for the debugger.
            if (_statement.Declaration is FunctionDeclaration { Id: not null })
            {
                _functionDeclaration.Execute(context);
            }

            return Completion.Empty();
        }

        JsValue value;
        if (_classDefinition is not null)
        {
            value = _classDefinition.BuildConstructor(context, env);

            // A class whose decorator, heritage or computed key suspended is not defined yet; the resume binds it.
            if (asyncFn?._state == AsyncFunctionState.SuspendedAwait)
            {
                return Completion.Empty();
            }

            if (_statement.Declaration is ClassDeclaration { Id: { } id })
            {
                env.InitializeBinding(id.Name, value, DisposeHint.Normal);
                return Completion.Empty();
            }
        }
        else if (_assignmentExpression is not null)
        {
            value = _assignmentExpression.GetValue(context);
        }
        else
        {
            value = _simpleExpression!.GetValue(context);
        }

        // Check if we suspended at an await - don't initialize yet
        if (asyncFn?._state == AsyncFunctionState.SuspendedAwait)
        {
            return Completion.Empty();
        }

        if (value is Function functionInstance && !functionInstance.HasNonEmptyOwnName)
        {
            functionInstance.SetFunctionName("default");
        }

        // https://tc39.es/ecma262/#sec-initializeboundname
        env.InitializeBinding(SourceTextModuleRecord.DefaultBindingName, value, DisposeHint.Normal);
        return Completion.Empty();
    }
}
