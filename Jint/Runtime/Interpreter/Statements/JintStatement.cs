using System.Runtime.CompilerServices;
using Acornima;
using Jint.Native;
using Jint.Runtime.Interpreter.Expressions;
using Range = Acornima.Range;

namespace Jint.Runtime.Interpreter.Statements;

internal abstract class JintStatement<T> : JintStatement where T : Statement
{
    internal new readonly T _statement;

    protected JintStatement(T statement) : base(statement)
    {
        _statement = statement;
    }
}

internal abstract class JintStatement
{
    internal readonly Statement _statement;

    protected JintStatement(Statement statement)
    {
        _statement = statement;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | (MethodImplOptions) 512)]
    public Completion Execute(EvaluationContext context)
    {
        if (_statement.Type != NodeType.BlockStatement)
        {
            context.PrepareFor(_statement);
            context.RunBeforeExecuteStatementChecks(_statement);
        }

        return ExecuteInternal(context);
    }

    protected abstract Completion ExecuteInternal(EvaluationContext context);

    /// <summary>
    /// Runs the statement without <see cref="Execute"/>'s per-statement checks, for a handler that stands in
    /// for this one and has already run them for the same node.
    /// </summary>
    internal Completion ExecuteWithoutStatementChecks(EvaluationContext context) => ExecuteInternal(context);

    /// <summary>
    /// Runs the statement without a <see cref="Completion"/> and without the checks of <see cref="Execute"/>, for a loop or a
    /// function body whose statements all have an override of this (<see cref="CanExecuteDirect(Statement, bool)"/>).
    /// </summary>
    /// <returns>
    /// <see langword="null"/> when the statement completed normally, whose value nothing can observe there, and otherwise
    /// the value that it returns from the function, a <see cref="LoopJump"/> for the loop around it, or a
    /// <see cref="ThrownValue"/> for a throw that is not an exception yet. Whoever leaves the last of these statements asks
    /// for that one.
    /// </returns>
    /// <remarks>
    /// The caller guarantees that the statement cannot suspend, that neither coverage nor a debugger is there, and that
    /// the amortized constraints are checked at a bounded rate. An override calls
    /// <see cref="EvaluationContext.ChargeStatement(StatementOrExpression)"/> first: it stands in for the checks of
    /// <see cref="Execute"/>, and decides at which statement a limit throws.
    /// </remarks>
    internal virtual JsValue? ExecuteDirect(EvaluationContext context)
    {
        Throw.InvalidOperationException($"{GetType().Name} has no direct execution, but CanExecuteDirect admits it.");
        return null;
    }

    /// <summary>
    /// Whether <see cref="ExecuteDirect"/> can run <paramref name="statement"/>. This is the one place that decides it, for a
    /// loop, a function body and every statement inside them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The answer depends on the syntax alone, so it is the same for every engine and every run. True promises, for the
    /// statement and for all that are nested in it:
    /// </para>
    /// <list type="bullet">
    /// <item>It is an expression, a declaration with <c>var</c>, <c>let</c> or <c>const</c>, an <c>if</c>, a block, a loop without
    /// a label, a jump or empty. The body of a loop has no loop in it.</item>
    /// <item>It is left at its end, or with a <c>return</c>, a throw, or a <c>break</c> or <c>continue</c> without a label. Such a
    /// jump is for the innermost loop around it, which takes it: no <c>switch</c> is there, and none leaves a loop.</item>
    /// <item>It registers no resource to dispose and declares no function or class. So nothing but the restored scope is due when
    /// a block in it is left. A loop restores its scopes and closes its iterator itself.</item>
    /// </list>
    /// <para>
    /// It does not promise that the statement cannot suspend (<see cref="SuspensionPoints.MaySuspend"/>), that no closure keeps a
    /// scope in it (<see cref="JintBlockStatement.BlockState.CanReuseEnvironment"/>), or that nobody watches the single
    /// statements. The caller asks for those.
    /// </para>
    /// </remarks>
    /// <param name="statement">The statement.</param>
    /// <param name="insideLoop">Whether it is in the body of a loop, where no other loop is admitted.</param>
    internal static bool CanExecuteDirect(Statement statement, bool insideLoop)
    {
        switch (statement.Type)
        {
            case NodeType.ExpressionStatement:
            case NodeType.EmptyStatement:
                return true;

            case NodeType.ReturnStatement:
            case NodeType.ThrowStatement:
                return true;

            case NodeType.BreakStatement:
                return ((BreakStatement) statement).Label is null;

            case NodeType.ContinueStatement:
                return ((ContinueStatement) statement).Label is null;

            case NodeType.VariableDeclaration:
                // using/await using declarations register dispose resources
                return !DeclaresResource(statement);

            case NodeType.ForStatement:
                return !insideLoop
                       && !DeclaresResource(((ForStatement) statement).Init)
                       && CanExecuteDirect(((ForStatement) statement).Body, insideLoop: true);

            case NodeType.ForInStatement:
                return !insideLoop && CanExecuteDirect(((ForInStatement) statement).Body, insideLoop: true);

            case NodeType.ForOfStatement:
                return !insideLoop
                       && !((ForOfStatement) statement).Await
                       && !DeclaresResource(((ForOfStatement) statement).Left)
                       && CanExecuteDirect(((ForOfStatement) statement).Body, insideLoop: true);

            case NodeType.WhileStatement:
                return !insideLoop && CanExecuteDirect(((WhileStatement) statement).Body, insideLoop: true);

            case NodeType.DoWhileStatement:
                return !insideLoop && CanExecuteDirect(((DoWhileStatement) statement).Body, insideLoop: true);

            case NodeType.IfStatement:
                // A chain of else if can have thousands of arms, so it is walked in a loop.
                var ifStatement = (IfStatement) statement;
                while (CanExecuteDirect(ifStatement.Consequent, insideLoop))
                {
                    if (ifStatement.Alternate is not IfStatement elseIf)
                    {
                        return ifStatement.Alternate is null || CanExecuteDirect(ifStatement.Alternate, insideLoop);
                    }

                    ifStatement = elseIf;
                }

                return false;

            case NodeType.BlockStatement:
                return CanExecuteDirect(in ((BlockStatement) statement).Body, insideLoop);

            // Among them the function that sloppy code may declare as a branch: if (c) function f() {}
            default:
                return false;
        }
    }

    /// <summary>
    /// The same for every statement of a list.
    /// </summary>
    internal static bool CanExecuteDirect(in NodeList<Statement> statements, bool insideLoop)
    {
        foreach (var statement in statements.AsSpan())
        {
            if (!CanExecuteDirect(statement, insideLoop))
            {
                return false;
            }
        }

        return true;
    }

    private static bool DeclaresResource(Node? node)
        => node is VariableDeclaration { Kind: VariableDeclarationKind.Using or VariableDeclarationKind.AwaitUsing };

    /// <summary>
    /// Adds the labels stacked above the innermost one to an iteration statement's label set, once, as the label stack
    /// is built; see <see cref="JintIterationStatement{T}"/>. Any other statement has no label set and ignores them.
    /// </summary>
    internal virtual void SetEnclosingLabels(string[] labels)
    {
    }

    public ref readonly SourceLocation Location => ref _statement.LocationRef;

    /// <summary>
    /// Builds a statement that sits directly in the StatementList of a Block, a CaseClause or a
    /// DefaultClause - the position Annex B B.3.2 gives a sloppy-mode function declaration its
    /// var-scope alias in. A LabelledStatement is transparent for that purpose: <c>l: function f(){}</c>
    /// there is treated exactly as the unlabelled form, which is what every web implementation does and
    /// what B.3.1 legalizes the form for.
    /// </summary>
    protected internal static JintStatement BuildBlockLevel(Statement statement)
    {
        return statement.Type switch
        {
            NodeType.FunctionDeclaration => new JintFunctionDeclarationStatement((FunctionDeclaration) statement, blockLevel: true),
            NodeType.LabeledStatement => new JintLabeledStatement((LabeledStatement) statement, blockLevel: true),
            _ => Build(statement)
        };
    }

    protected internal static JintStatement Build(Statement statement)
    {
        // INVARIANT: statement handlers may carry per-engine mutable state (JintBlockStatement._cachedEnv,
        // JintForStatement._cachedLoopEnv — both cache environments that root their engine). They must
        // therefore never be cached on cross-engine shared state such as AST UserData; a prepared script's
        // AST is shared by every engine that runs it, and a shared handler would pin the last-caller engine
        // (issue #2560). The only statement handler ever placed in UserData is the stateless ConstantStatement
        // (Engine.Ast.cs); anything else must stay owned by its per-engine statement list.
        // JintExpression.Build has the same rule for expressions.
        if (statement.UserData is JintStatement preparedStatement)
        {
            return preparedStatement;
        }

        // A handler builds the statements nested in it as it is built. Once per handler built, never per execution.
        using var nesting = SyntaxNesting.Enter();

        JintStatement? result = statement.Type switch
        {
            NodeType.BlockStatement => new JintBlockStatement((NestedBlockStatement) statement),
            // An async generator's own `return Expression;` awaits its value; the generator's State marked it.
            NodeType.ReturnStatement => JintAsyncGeneratorReturnStatement.IsMarked((ReturnStatement) statement)
                ? new JintAsyncGeneratorReturnStatement((ReturnStatement) statement)
                : new JintReturnStatement((ReturnStatement) statement),
            NodeType.VariableDeclaration => new JintVariableDeclaration((VariableDeclaration) statement),
            NodeType.BreakStatement => new JintBreakStatement((BreakStatement) statement),
            NodeType.ContinueStatement => new JintContinueStatement((ContinueStatement) statement),
            NodeType.DoWhileStatement => new JintDoWhileStatement((DoWhileStatement) statement),
            NodeType.EmptyStatement => new JintEmptyStatement((EmptyStatement) statement),
            NodeType.ExpressionStatement => new JintExpressionStatement((ExpressionStatement) statement),
            NodeType.ForStatement => new JintForStatement((ForStatement) statement),
            NodeType.ForInStatement => new JintForInForOfStatement((ForInStatement) statement),
            NodeType.ForOfStatement => new JintForInForOfStatement((ForOfStatement) statement),
            NodeType.IfStatement => BuildIf((IfStatement) statement),
            NodeType.LabeledStatement => new JintLabeledStatement((LabeledStatement) statement),
            NodeType.SwitchStatement => new JintSwitchStatement((SwitchStatement) statement),
            NodeType.FunctionDeclaration => new JintFunctionDeclarationStatement((FunctionDeclaration) statement),
            NodeType.ThrowStatement => new JintThrowStatement((ThrowStatement) statement),
            NodeType.TryStatement => new JintTryStatement((TryStatement) statement),
            NodeType.WhileStatement => new JintWhileStatement((WhileStatement) statement),
            NodeType.WithStatement => new JintWithStatement((WithStatement) statement),
            NodeType.DebuggerStatement => new JintDebuggerStatement((DebuggerStatement) statement),
            NodeType.ClassDeclaration => new JintClassDeclarationStatement((ClassDeclaration) statement),
            NodeType.ExportNamedDeclaration => new JintExportNamedDeclaration((ExportNamedDeclaration) statement),
            NodeType.ExportAllDeclaration => new JintExportAllDeclaration((ExportAllDeclaration) statement),
            NodeType.ExportDefaultDeclaration => new JintExportDefaultDeclaration((ExportDefaultDeclaration) statement),
            NodeType.ImportDeclaration => new JintImportDeclaration((ImportDeclaration) statement),
            _ => null
        };

        if (result is null)
        {
            Throw.ArgumentOutOfRangeException(nameof(statement.Type), $"unsupported statement type '{statement.Type}'");
        }

        return result;
    }

    /// <summary>
    /// Builds an <c>if</c> and the <c>else if</c> chain it heads. The <c>else</c> is a tail position, so the chain is
    /// built from its last arm up in a loop rather than one frame deeper per arm. Running it still recurses once per
    /// arm, so every <see cref="SyntaxNesting.EvaluationProbeInterval"/>th arm that the chain continues below is
    /// behind a <see cref="JintStackProbeStatement"/>; a chain shorter than that runs exactly as before.
    /// </summary>
    private static JintStatement BuildIf(IfStatement statement)
    {
        if (statement.Alternate is not IfStatement)
        {
            return new JintIfStatement(statement);
        }

        var arms = new List<IfStatement> { statement };
        while (arms[arms.Count - 1].Alternate is IfStatement next && next.UserData is not JintStatement)
        {
            arms.Add(next);
        }

        JintStatement built = new JintIfStatement(arms[arms.Count - 1]);
        for (var i = arms.Count - 2; i >= 0; i--)
        {
            var position = i + 1;
            var alternate = position % SyntaxNesting.EvaluationProbeInterval == 0 && position < arms.Count - 1
                ? new JintStackProbeStatement(built)
                : built;
            built = new JintIfStatement(arms[i], alternate);
        }

        return built;
    }

    internal static JsValue? FastResolve(StatementOrExpression statement)
    {
        // Not an async generator's return statement, which awaits even a literal.
        if (statement is ReturnStatement rs && rs.Argument is Literal l && !JintAsyncGeneratorReturnStatement.IsMarked(rs))
        {
            return JintLiteralExpression.ConvertToJsValue(l);
        }

        return null;
    }

    internal static Node? GetSuspensionNode(ISuspendable? suspendable)
    {
        if (suspendable is not { IsResuming: true, LastSuspensionNode: not null })
        {
            return null;
        }

        // LastSuspensionNode may be an AST Node, a JintExpression (an await/yield expression),
        // or a JintStatement. The last case is what `for await...of` records: its implicit await
        // lives in the loop statement itself, not in a JintExpression. Without that case this
        // returned null for EVERY for-await suspension, so resume-aware statements
        // (JintIfStatement, JintSwitchStatement, ...) lost track of which branch they were in and
        // re-evaluated their test on resume - silently taking the other branch when that test
        // reads state the suspended code had already mutated.
        return suspendable.LastSuspensionNode as Node
            ?? (suspendable.LastSuspensionNode as JintExpression)?._expression as Node
            ?? (suspendable.LastSuspensionNode as JintStatement)?._statement;
    }

    /// <summary>
    /// How a statement ends when one of its operands has suspended the frame. The statement asks
    /// <see cref="EvaluationContext.IsSuspended"/> as soon as it has the operand, before it uses the value or runs
    /// anything else: the value is a placeholder, and the resume evaluates the statement again.
    /// </summary>
    internal static Completion SuspendedInOperand(EvaluationContext context, Node source)
    {
        var suspendedValue = context.Engine.ExecutionContext.Suspendable?.SuspendedValue ?? JsValue.Undefined;
        return new Completion(CompletionType.Return, suspendedValue, source);
    }

    internal static bool IsNodeInsideRange(Node node, in Range range)
    {
        return range.Start <= node.Range.Start && node.Range.End <= range.End;
    }
}
