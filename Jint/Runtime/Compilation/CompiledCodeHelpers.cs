using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Runtime.Interpreter;

namespace Jint.Runtime.Compilation;

/// <summary>
/// The few things that only compiled code needs a method for. The operators are static methods of their handlers, which the
/// interpreter calls as well.
/// </summary>
internal static class CompiledCodeHelpers
{
    /// <summary>
    /// What the interpreter does before a statement. The code calls it only if <see cref="EvaluationContext.HasStatementChecks"/>.
    /// </summary>
    internal static void CheckStatement(EvaluationContext context, StatementOrExpression statement)
    {
        context.PrepareFor(statement);
        context.RunBeforeExecuteStatementChecks(statement);
    }

    /// <summary>The number of a value that is one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double NumberOf(JsValue value) => Unsafe.As<JsNumber>(value)._value;

    /// <summary>
    /// <c>left === right</c> for operands that are not both numbers, where null stands for a number.
    /// </summary>
    internal static bool AreStrictlyEqual(JsValue? left, JsValue? right) => left is not null && right is not null && left == right;
}
