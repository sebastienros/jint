using Jint.Native;
using Jint.Runtime.Interpreter;
using Jint.Runtime.Interpreter.Expressions;
using Variable = System.Linq.Expressions.ParameterExpression;

namespace Jint.Runtime.Compilation;

/// <summary>
/// What compiled code knows about a value before it runs, and so the form it keeps the value in.
/// </summary>
internal enum LocalKind
{
    /// <summary>Nothing is known yet, because the analysis is not finished.</summary>
    None,

    /// <summary>A number, as a <see cref="double"/>.</summary>
    Number,

    /// <summary>A boolean, as a <see cref="bool"/>. Only an expression has this kind.</summary>
    Boolean,

    /// <summary>Any value, as a <see cref="JsValue"/>.</summary>
    Value,

    /// <summary>Any value. A number among them is a <see cref="double"/>, beside a <see cref="JsValue"/> that is null.</summary>
    NumberOrValue,
}

/// <summary>
/// A parameter or a variable of a function that became a variable of the compiled code.
/// </summary>
internal sealed class CompiledLocal(bool isConstant)
{
    internal readonly bool IsConstant = isConstant;

    /// <summary>Whether its declaration comes before the place that the analysis has reached.</summary>
    internal bool IsInitialized;

    internal LocalKind Kind;

    // Its variables in the code. The kind decides which of them it has.
    internal Variable? Number;
    internal Variable? Value;
}

/// <summary>
/// Decides whether a function can be compiled, and finds what the compiled code has to know: which names are its
/// variables, and what kind of value each variable and expression has. A kind follows from all assignments in the source,
/// so it holds for every run.
/// </summary>
/// <remarks>
/// An expression that touches no variable of the function stays with its ordinary handler, whatever it is. One that does, and
/// that <see cref="ExpressionTreeWriter"/> has no code for, keeps the function with the interpreter.
/// </remarks>
internal sealed class CompilationAnalysis
{
    private const int MaxDepth = 120;
    private const int MaxNodes = 6000;

    private readonly List<Dictionary<string, CompiledLocal>> _scopes = [];
    private readonly Dictionary<Node, CompiledLocal> _locals = [];
    private readonly Dictionary<Node, List<CompiledLocal>> _declared = [];
    private readonly HashSet<Node> _interpreted = [];
    private readonly HashSet<Node> _assigning = [];

    // What is stored where: the kind of the source, or the given one when there is no source.
    private readonly List<(CompiledLocal Local, Expression? Source, LocalKind Kind)> _stores = [];
    private readonly Dictionary<Node, LocalKind> _kinds = [];

    // The variables that a loop adds something to.
    private readonly List<CompiledLocal> _appended = [];

    private readonly bool _isArrow;
    private bool _isRejected;
    private bool _kindsAreFinal;
    private int _assignments;
    private int _uses;
    private int _loops;
    private int _depth;
    private int _nodes;

    private CompilationAnalysis(bool isArrow) => _isArrow = isArrow;

    internal List<CompiledLocal> Parameters { get; } = [];

    /// <summary>The variables that the function declares with <c>var</c>.</summary>
    internal List<CompiledLocal> Variables { get; } = [];

    /// <summary>
    /// The analysis of a function, or null when it cannot be compiled.
    /// </summary>
    internal static CompilationAnalysis? Analyze(IFunction function, JintFunctionDefinition.State state)
    {
        if (!state.SupportsRegisterCall
            || !state.IsSimpleParameterList
            || state.FunctionsToInitialize is not null
            || function.Params.Count > RegisterArguments.Capacity)
        {
            return null;
        }

        var analysis = new CompilationAnalysis(function.Type == NodeType.ArrowFunctionExpression);
        analysis.Visit(function, state.VarNames);
        if (analysis._isRejected)
        {
            return null;
        }

        analysis.FindKinds();

        // The interpreter extends a string in place, which compiled code cannot do yet.
        return analysis._appended.Exists(analysis.CanHoldString) ? null : analysis;
    }

    /// <summary>The variable that an identifier names, or null when it belongs to another scope.</summary>
    internal CompiledLocal? LocalOf(Node identifier) => _locals.TryGetValue(identifier, out var local) ? local : null;

    /// <summary>The variables that a block, a body or the head of a loop declares with <c>let</c> and <c>const</c>.</summary>
    internal List<CompiledLocal> DeclaredBy(Node scope) => _declared.TryGetValue(scope, out var locals) ? locals : [];

    /// <summary>Whether the ordinary handler evaluates the expression.</summary>
    internal bool IsInterpreted(Expression expression) => _interpreted.Contains(expression);

    /// <summary>Whether a variable of the function can have another value after the expression.</summary>
    internal bool AssignsLocal(Expression expression) => _assigning.Contains(expression);

    private void Visit(IFunction function, List<Key>? variables)
    {
        var scope = new Dictionary<string, CompiledLocal>(StringComparer.Ordinal);
        _scopes.Add(scope);
        foreach (var parameter in function.Params)
        {
            Parameters.Add(DeclareVariable(scope, ((Identifier) parameter).Name));
        }

        foreach (var name in variables ?? [])
        {
            if (!scope.ContainsKey(name.Name))
            {
                Variables.Add(DeclareVariable(scope, name.Name));
            }
        }

        if (function.Body is FunctionBody body)
        {
            DeclareLexical(body, in body.Body);
            foreach (var statement in body.Body)
            {
                VisitStatement(statement);
            }
        }
        else
        {
            VisitExpression((Expression) function.Body);
        }
    }

    /// <summary>A parameter, or a <c>var</c>. It has a value from the start: an argument, or <c>undefined</c>.</summary>
    private CompiledLocal DeclareVariable(Dictionary<string, CompiledLocal> scope, string name)
    {
        var local = new CompiledLocal(isConstant: false) { IsInitialized = true };
        scope.Add(name, local);
        _stores.Add((local, null, LocalKind.Value));
        return local;
    }

    private bool Enter()
    {
        if (_isRejected)
        {
            return false;
        }

        if (++_nodes > MaxNodes || _depth >= MaxDepth)
        {
            _isRejected = true;
            return false;
        }

        _depth++;
        return true;
    }

    // Statements

    private void DeclareLexical(Node scope, in NodeList<Statement> statements)
    {
        foreach (var statement in statements)
        {
            if (statement is VariableDeclaration declaration)
            {
                DeclareLexical(scope, declaration);
            }
            else if (statement is FunctionDeclaration or ClassDeclaration)
            {
                _isRejected = true;
            }
        }
    }

    private void DeclareLexical(Node scope, VariableDeclaration declaration)
    {
        if (declaration.Kind == VariableDeclarationKind.Var)
        {
            return;
        }

        if (declaration.Kind is not (VariableDeclarationKind.Let or VariableDeclarationKind.Const))
        {
            _isRejected = true;
            return;
        }

        if (!_declared.TryGetValue(scope, out var declared))
        {
            _declared[scope] = declared = [];
        }

        foreach (var declarator in declaration.Declarations)
        {
            if (declarator.Id is not Identifier id)
            {
                _isRejected = true;
                return;
            }

            var local = new CompiledLocal(declaration.Kind == VariableDeclarationKind.Const);
            _scopes[_scopes.Count - 1][id.Name] = local;
            declared.Add(local);
        }
    }

    private void PushScope() => _scopes.Add(new Dictionary<string, CompiledLocal>(StringComparer.Ordinal));

    private void PopScope() => _scopes.RemoveAt(_scopes.Count - 1);

    private void VisitStatement(Statement statement)
    {
        if (!Enter())
        {
            return;
        }

        switch (statement)
        {
            case NestedBlockStatement block:
                PushScope();
                DeclareLexical(block, in block.Body);
                foreach (var child in block.Body)
                {
                    VisitStatement(child);
                }

                PopScope();
                break;

            case ExpressionStatement expression:
                VisitExpression(expression.Expression);
                break;

            case VariableDeclaration declaration:
                VisitDeclaration(declaration);
                break;

            case IfStatement conditional:
                VisitExpression(conditional.Test);
                VisitStatement(conditional.Consequent);
                if (conditional.Alternate is not null)
                {
                    VisitStatement(conditional.Alternate);
                }

                break;

            case ForStatement loop:
                VisitFor(loop);
                break;

            case WhileStatement loop:
                VisitRounds(loop.Test, loop.Body, update: null);
                break;

            case DoWhileStatement loop:
                VisitRounds(loop.Test, loop.Body, update: null);
                break;

            case BreakStatement { Label: null } or ContinueStatement { Label: null } when _loops > 0:
            case EmptyStatement:
                break;

            case ReturnStatement { Argument: var argument }:
                if (argument is not null)
                {
                    VisitExpression(argument);
                }

                break;

            default:
                _isRejected = true;
                break;
        }

        _depth--;
    }

    private void VisitFor(ForStatement loop)
    {
        // No closure sees the variables of the head, so one of each does for all rounds.
        PushScope();
        if (loop.Init is VariableDeclaration head)
        {
            DeclareLexical(loop, head);
            VisitDeclaration(head);
        }
        else if (loop.Init is Expression init)
        {
            VisitExpression(init);
        }

        VisitRounds(loop.Test, loop.Body, loop.Update);
        PopScope();
    }

    private void VisitRounds(Expression? test, Statement body, Expression? update)
    {
        _loops++;
        if (test is not null)
        {
            VisitExpression(test);
        }

        VisitStatement(body);
        if (update is not null)
        {
            VisitExpression(update);
        }

        _loops--;
    }

    private void VisitDeclaration(VariableDeclaration declaration)
    {
        foreach (var declarator in declaration.Declarations)
        {
            if (declarator.Id is not Identifier id || Find(id.Name) is not { } local)
            {
                _isRejected = true;
                return;
            }

            if (declarator.Init is not null)
            {
                VisitStoredValue(declarator.Init);
                _stores.Add((local, declarator.Init, LocalKind.None));
            }
            else if (declaration.Kind != VariableDeclarationKind.Var)
            {
                _stores.Add((local, null, LocalKind.Value));
            }

            _locals[id] = local;
            local.IsInitialized = true;
        }
    }

    // Expressions

    private CompiledLocal? Find(string name)
    {
        for (var i = _scopes.Count - 1; i >= 0; i--)
        {
            if (_scopes[i].TryGetValue(name, out var local))
            {
                return local;
            }
        }

        return null;
    }

    private void VisitExpression(Expression expression)
    {
        if (!Enter())
        {
            return;
        }

        var uses = _uses;
        var assignments = _assignments;
        var interpreted = _interpreted.Count;
        switch (expression)
        {
            case Identifier id when Find(id.Name) is { } local:
                // Before its declaration a read throws, and the interpreter does that.
                _isRejected |= !local.IsInitialized;
                _locals[id] = local;
                _uses++;
                break;

            case Literal when expression is not RegExpLiteral:
                break;

            case NonLogicalBinaryExpression { Operator: not (Operator.In or Operator.InstanceOf) } binary:
                VisitExpression(binary.Left);
                VisitExpression(binary.Right);
                break;

            case LogicalExpression logical:
                VisitExpression(logical.Left);
                VisitExpression(logical.Right);
                break;

            case ConditionalExpression conditional:
                VisitExpression(conditional.Test);
                VisitExpression(conditional.Consequent);
                VisitExpression(conditional.Alternate);
                break;

            case SequenceExpression sequence:
                foreach (var item in sequence.Expressions)
                {
                    VisitExpression(item);
                }

                break;

            case UpdateExpression { Argument: Identifier target } update when Find(target.Name) is not null:
                VisitTarget(target, update);
                break;

            case AssignmentExpression { Left: Identifier target } assignment when Find(target.Name) is not null && IsCompiled(assignment.Operator):
                VisitStoredValue(assignment.Right);
                VisitTarget(target, assignment);
                break;

            case NonUpdateUnaryExpression { Operator: Operator.UnaryNegation or Operator.UnaryPlus or Operator.BitwiseNot or Operator.LogicalNot } unary:
                VisitExpression(unary.Argument);
                break;

            case NonUpdateUnaryExpression { Operator: Operator.TypeOf, Argument: Identifier operand } when Find(operand.Name) is not null:
                VisitExpression(operand);
                break;

            default:
                _isRejected |= TouchesLocal(expression);
                _interpreted.Add(expression);
                break;
        }

        if (_assignments != assignments)
        {
            _assigning.Add(expression);
        }

        if (_uses == uses && _interpreted.Count != interpreted)
        {
            // One handler for the whole is better than one for each part: it may have a faster way for them together.
            _interpreted.Add(expression);
        }

        _depth--;
    }

    private static bool IsCompiled(Operator assignment)
        => assignment == Operator.Assignment || JintAssignmentExpression.GetBinaryOperator(assignment) != Operator.Unknown;

    private void VisitTarget(Identifier target, Expression assignment)
    {
        VisitExpression(target);
        if (LocalOf(target) is not { IsConstant: false } local)
        {
            _isRejected = true;
            return;
        }

        _assignments++;
        _stores.Add((local, assignment, LocalKind.None));
        if (_loops > 0 && IsAppend(assignment, local))
        {
            _appended.Add(local);
        }
    }

    /// <summary>Whether it is <c>x += y</c> or <c>x = x + y</c>.</summary>
    private bool IsAppend(Expression expression, CompiledLocal local) => expression is AssignmentExpression assignment
        && (assignment.Operator == Operator.AdditionAssignment
            || assignment is { Operator: Operator.Assignment, Right: NonLogicalBinaryExpression { Operator: Operator.Addition } sum } && LocalOf(sum.Left) == local);

    /// <summary>A value that a variable receives. A function or class without a name would take that of the variable.</summary>
    private void VisitStoredValue(Expression value)
    {
        _isRejected |= value.Type is NodeType.FunctionExpression or NodeType.ArrowFunctionExpression or NodeType.ClassExpression;
        VisitExpression(value);
    }

    /// <summary>
    /// Whether the handler of an expression could not run on its own, because something in it is a variable of the compiled
    /// code or needs the environment of the call, which compiled code does not make. In doubt it says yes.
    /// </summary>
    private bool TouchesLocal(Node node)
    {
        switch (node)
        {
            case Identifier id:
                return id.Name is "eval" or "arguments" || Find(id.Name) is not null;
            case ThisExpression:
                return !_isArrow;
            case Super or MetaProperty or PrivateIdentifier or ImportExpression or ClassExpression:
                return true;
            case MemberExpression { Computed: false, Property: Identifier } member:
                return TouchesLocal(member.Object);
        }

        if (!Enter())
        {
            return true;
        }

        var touches = false;
        foreach (var child in node.ChildNodes)
        {
            if (TouchesLocal(child))
            {
                touches = true;
                break;
            }
        }

        _depth--;
        return touches;
    }

    // Kinds

    private void FindKinds()
    {
        // A kind only moves towards NumberOrValue, so this ends.
        bool hasChanged;
        do
        {
            hasChanged = false;
            foreach (var (local, source, given) in _stores)
            {
                var kind = Join(local.Kind, source is null ? given : StoredKind(source));
                if (kind != local.Kind)
                {
                    local.Kind = kind;
                    hasChanged = true;
                }
            }
        } while (hasChanged);

        // None is left nowhere: the first value of a variable comes from variables that have one already.
        foreach (var (local, _, _) in _stores)
        {
            if (local.Kind == LocalKind.Boolean)
            {
                local.Kind = LocalKind.Value;
            }
        }

        _kindsAreFinal = true;
    }

    /// <summary>
    /// Whether a variable that something is added to can be a string, as far as the source tells: nothing that is a number for
    /// certain is assigned to it.
    /// </summary>
    private bool CanHoldString(CompiledLocal local)
        => !_stores.Exists(x => x.Local == local && (x.Source is null ? x.Kind : StoredKind(x.Source)) == LocalKind.Number);

    private static LocalKind Join(LocalKind x, LocalKind y)
    {
        if (x == y || y == LocalKind.None)
        {
            return x;
        }

        if (x == LocalKind.None)
        {
            return y;
        }

        return x is LocalKind.Boolean or LocalKind.Value && y is LocalKind.Boolean or LocalKind.Value
            ? LocalKind.Value
            : LocalKind.NumberOrValue;
    }

    internal LocalKind KindOf(Expression expression)
    {
        if (!_kindsAreFinal)
        {
            return FindKind(expression);
        }

        if (!_kinds.TryGetValue(expression, out var kind))
        {
            _kinds[expression] = kind = FindKind(expression);
        }

        return kind;
    }

    private LocalKind FindKind(Expression expression)
    {
        if (_interpreted.Contains(expression))
        {
            return InterpretedKind(expression);
        }

        switch (expression)
        {
            case Identifier id:
                return _locals[id].Kind;
            case NumericLiteral:
                return LocalKind.Number;
            case BooleanLiteral:
                return LocalKind.Boolean;
            case Literal:
                return LocalKind.Value;
            case NonLogicalBinaryExpression binary:
                return KindOf(binary.Operator, KindOf(binary.Left), KindOf(binary.Right));
            case LogicalExpression logical:
                return Join(KindOf(logical.Left), KindOf(logical.Right));
            case ConditionalExpression conditional:
                return Join(KindOf(conditional.Consequent), KindOf(conditional.Alternate));
            case SequenceExpression sequence:
                return KindOf(sequence.Expressions[sequence.Expressions.Count - 1]);
            case UpdateExpression update:
                return NumericKind(KindOf(update.Argument));
            case AssignmentExpression assignment:
                return _locals[assignment.Left].Kind;
            case NonUpdateUnaryExpression unary:
                return unary.Operator switch
                {
                    Operator.LogicalNot => LocalKind.Boolean,
                    Operator.UnaryPlus => LocalKind.Number,
                    Operator.TypeOf => LocalKind.Value,
                    _ => NumericKind(KindOf(unary.Argument)),
                };
            default:
                throw new InvalidOperationException("The analysis has no kind for " + expression.Type);
        }
    }

    /// <summary>The form that is best to ask the handler of an expression for.</summary>
    private static LocalKind InterpretedKind(Expression expression) => expression switch
    {
        NonLogicalBinaryExpression binary => KindOf(binary.Operator, LocalKind.Value, LocalKind.Value) == LocalKind.Boolean
            ? LocalKind.Boolean
            : LocalKind.NumberOrValue,
        NonUpdateUnaryExpression { Operator: Operator.LogicalNot } => LocalKind.Boolean,
        NonUpdateUnaryExpression { Operator: Operator.UnaryNegation or Operator.UnaryPlus or Operator.BitwiseNot } => LocalKind.NumberOrValue,
        UpdateExpression => LocalKind.NumberOrValue,
        _ => LocalKind.Value,
    };

    /// <summary>The kind of what an initializer, an assignment or an update stores.</summary>
    private LocalKind StoredKind(Expression source)
    {
        if (source is not AssignmentExpression assignment || _interpreted.Contains(source))
        {
            return KindOf(source);
        }

        var right = KindOf(assignment.Right);
        return assignment.Operator == Operator.Assignment
            ? right
            : KindOf(JintAssignmentExpression.GetBinaryOperator(assignment.Operator), _locals[assignment.Left].Kind, right);
    }

    /// <summary>The result of an operator that gives a BigInt for a BigInt and a number for everything else.</summary>
    private static LocalKind NumericKind(LocalKind operand)
        => operand is LocalKind.None or LocalKind.Number ? operand : LocalKind.NumberOrValue;

    /// <summary>The kind of an operation on two operands.</summary>
    internal static LocalKind KindOf(Operator op, LocalKind left, LocalKind right)
    {
        switch (op)
        {
            case Operator.LessThan or Operator.LessThanOrEqual or Operator.GreaterThan or Operator.GreaterThanOrEqual
                or Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality
                or Operator.In or Operator.InstanceOf:
                return LocalKind.Boolean;
            case Operator.UnsignedRightShift:
                // A BigInt has none.
                return LocalKind.Number;
        }

        if (left == LocalKind.None || right == LocalKind.None)
        {
            return LocalKind.None;
        }

        // Only + gives something else for one number. The others throw for a number and a BigInt.
        var isNumber = op == Operator.Addition
            ? left == LocalKind.Number && right == LocalKind.Number
            : left == LocalKind.Number || right == LocalKind.Number;
        return isNumber ? LocalKind.Number : LocalKind.NumberOrValue;
    }
}
