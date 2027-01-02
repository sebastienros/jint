using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Jint.Native;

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
    /// See <see cref="JintStatement.ExecuteDirect"/>. <see cref="JintStatement.CanExecuteDirect(Statement, bool)"/> admits a block
    /// only when it has no lexical declarations, so it needs no environment.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public JsValue? ExecuteDirect(EvaluationContext context)
        => _blockStatement is not null
            ? _blockStatement.ExecuteDirectContents(context)
            : _statement!.ExecuteDirect(context);
}
