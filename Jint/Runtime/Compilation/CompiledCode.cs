using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Runtime.Interpreter;
using Jint.Runtime.Interpreter.Expressions;

namespace Jint.Runtime.Compilation;

/// <summary>
/// The body of a function as .NET code. Arguments that the call did not give are <c>undefined</c>.
/// </summary>
/// <remarks>
/// Before a call that can throw, the code writes the statement to <c>position</c>. An error that does not say where it was
/// raised is located there, as with <c>JintStatementList.ExecuteDirect</c>.
/// </remarks>
internal delegate JsValue CompiledBody(
    CompiledCodeState state,
    EvaluationContext context,
    JsValue argument0,
    JsValue argument1,
    JsValue argument2,
    JsValue argument3,
    ref Node? position);

/// <summary>
/// The compiled body of a function, for all engines. It holds syntax nodes and constants, and nothing of an engine.
/// </summary>
/// <param name="body">The code.</param>
/// <param name="interpreted">The expressions in it that their ordinary handlers evaluate.</param>
internal sealed class CompiledCode(CompiledBody body, Expression[] interpreted)
{
    /// <summary>Stands for a function that cannot be compiled.</summary>
    internal static readonly CompiledCode Rejected = new(static (_, _, _, _, _, _, ref _) => JsValue.Undefined, []);

    internal readonly CompiledBody Body = body;
    internal readonly Expression[] Interpreted = interpreted;
}

/// <summary>
/// The compiled body of a function as one engine runs it, with the handlers that belong to that engine.
/// </summary>
internal sealed class CompiledCodeState(CompiledCode code)
{
    private readonly CompiledBody _body = code.Body;
    private readonly Expression[] _interpreted = code.Interpreted;
    private readonly JintExpression[] _handlers = System.Array.ConvertAll(code.Interpreted, JintExpression.Build);

    /// <summary>
    /// Runs the code, with the checks that <c>JintFunctionDefinition.EvaluateBodyFast</c> makes before a body.
    /// </summary>
    /// <param name="context">The context of the engine.</param>
    /// <param name="body">The body of the function in the source.</param>
    /// <param name="argument0">The first argument.</param>
    /// <param name="argument1">The second argument.</param>
    /// <param name="argument2">The third argument.</param>
    /// <param name="argument3">The fourth argument.</param>
    /// <param name="position">
    /// Receives the body once the caller has to locate what is thrown in it, and then the statement that runs.
    /// </param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal JsValue Run(
        EvaluationContext context,
        StatementOrExpression body,
        JsValue argument0,
        JsValue argument1,
        JsValue argument2,
        JsValue argument3,
        ref Node? position)
    {
        if (context.HasStatementChecks)
        {
            CheckBody(context, body, ref position);
        }

        position = body;
        return _body(this, context, argument0, argument1, argument2, argument3, ref position);
    }

    /// <summary>
    /// A limit that ends the call here belongs to an expression body already, and not yet to a list of statements.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckBody(EvaluationContext context, StatementOrExpression body, ref Node? position)
    {
        if (body is FunctionBody)
        {
            context.PrepareFor(body);
        }
        else
        {
            position = body;
        }

        context.RunBeforeExecuteStatementChecks(body);
    }

    /// <summary>Evaluates an expression that is not compiled.</summary>
    internal JsValue Interpret(EvaluationContext context, int index)
    {
        var outer = context.LastSyntaxElement;
        var value = GetHandler(context, index).GetValue(context);
        context.LastSyntaxElement = outer;
        return value;
    }

    /// <summary>The same where a number is used as a number: null with the number, or another value.</summary>
    internal JsValue? InterpretNumberOrValue(EvaluationContext context, int index, out double number)
    {
        var outer = context.LastSyntaxElement;
        var value = GetHandler(context, index).EvaluateNumberOrValue(context, out number);
        context.LastSyntaxElement = outer;
        return value;
    }

    /// <summary>The same where nothing reads the value.</summary>
    internal void InterpretAndDiscard(EvaluationContext context, int index)
    {
        var outer = context.LastSyntaxElement;
        GetHandler(context, index).EvaluateAndDiscard(context);
        context.LastSyntaxElement = outer;
    }

    /// <summary>The same where only the truth of the value counts.</summary>
    internal bool InterpretAsBoolean(EvaluationContext context, int index)
    {
        var outer = context.LastSyntaxElement;
        var value = GetHandler(context, index).GetBooleanValue(context);
        context.LastSyntaxElement = outer;
        return value;
    }

    private JintExpression GetHandler(EvaluationContext context, int index)
    {
        // Not the node of the handler: an empty object literal shares one handler, whose node has no location.
        context.PrepareFor(_interpreted[index]);
        return _handlers[index];
    }
}
