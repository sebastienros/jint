using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Jint.Runtime.Interpreter.Statements;

/// <summary>
/// Helper to remove virtual dispatch from block statements when it's most common target.
/// This is especially true for things like for statements body
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct ProbablyBlockStatement
{
    private readonly JintStatement? _statement = null;
    private readonly JintBlockStatement? _blockStatement = null;

    internal JintStatement? Statement => _statement;
    internal JintBlockStatement? BlockStatement => _blockStatement;

    public ProbablyBlockStatement(Statement statement, bool takesThrows = false)
    {
        if (statement is NestedBlockStatement blockStatement)
        {
            _blockStatement = new JintBlockStatement(blockStatement, takesThrows);
        }
        else
        {
            _statement = JintStatement.Build(statement);
        }
    }

    /// <summary>
    /// A statement that is not a block, already built.
    /// </summary>
    public ProbablyBlockStatement(JintStatement statement)
    {
        _statement = statement;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Completion Execute(EvaluationContext context)
    {
        if (_blockStatement is not null)
        {
            return _blockStatement.ExecuteBlock(context);
        }

        return _statement!.Execute(context);
    }

    /// <summary>
    /// Tight-loop entry; see <see cref="JintStatement.ExecuteDiscarded"/>. The enclosing loop's
    /// shape predicate admits block targets only when they carry no lexical declarations, so the
    /// block-env ceremony is skipped along with the per-statement bookkeeping.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ExecuteDiscarded(EvaluationContext context)
    {
        if (_blockStatement is not null)
        {
            _blockStatement.ExecuteDiscardedContents(context);
        }
        else
        {
            _statement!.ExecuteDiscarded(context);
        }
    }
}
