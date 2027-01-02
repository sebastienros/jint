using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Jint.Native;
using Jint.Runtime.Interpreter;
using Jint.Runtime.Interpreter.Expressions;
using Jint.Runtime.Interpreter.Statements;
using E = System.Linq.Expressions.Expression;
using LabelTarget = System.Linq.Expressions.LabelTarget;
using Variable = System.Linq.Expressions.ParameterExpression;

#pragma warning disable CA1859 // every part of a tree is an expression, whatever its node is

namespace Jint.Runtime.Compilation;

/// <summary>
/// Writes an analyzed function as an expression tree, which .NET compiles.
/// </summary>
/// <remarks>
/// <para>
/// An expression of the script becomes statements, which go to a list, and an <see cref="Operand"/>, which is where its value
/// is then. Two unboxed numbers are added, compared and so on by instructions in the code. Everything else calls the static
/// method of the operator's handler.
/// </para>
/// <para>
/// The code belongs to all engines. It may hold syntax nodes and constants, and reaches the engine through its parameters.
/// </para>
/// </remarks>
internal sealed class ExpressionTreeWriter
{
    /// <summary>An operator on evaluated operands: null with the number in the last argument, or a value.</summary>
    private delegate JsValue? BinaryOperation(EvaluationContext context, Node node, JsValue left, JsValue right, out double number);

    private delegate JsValue? BitwiseOperation(EvaluationContext context, Node node, Operator op, JsValue left, JsValue right, out double number);

    private delegate JsValue? UnaryOperation(EvaluationContext context, Node node, JsValue value, out double number);

    private delegate JsValue UpdateOperation(EvaluationContext context, Node node, int change, ref JsValue value);

    private static readonly MethodInfo _add = new BinaryOperation(JintBinaryExpression.Add).Method;
    private static readonly MethodInfo _subtract = new BinaryOperation(JintBinaryExpression.Subtract).Method;
    private static readonly MethodInfo _multiply = new BinaryOperation(JintBinaryExpression.Multiply).Method;
    private static readonly MethodInfo _divide = new BinaryOperation(JintBinaryExpression.Divide).Method;
    private static readonly MethodInfo _remainder = new BinaryOperation(JintBinaryExpression.Remainder).Method;
    private static readonly MethodInfo _exponentiate = new Func<EvaluationContext, Node, JsValue, JsValue, JsValue>(JintBinaryExpression.Exponentiate).Method;
    private static readonly MethodInfo _bitwise = new BitwiseOperation(JintBinaryExpression.EvaluateBitwiseOperation).Method;
    private static readonly MethodInfo _negate = new UnaryOperation(JintUnaryExpression.Negate).Method;
    private static readonly MethodInfo _bitwiseNot = new UnaryOperation(JintUnaryExpression.BitwiseNot).Method;
    private static readonly MethodInfo _toNumber = new Func<EvaluationContext, Node, JsValue, double>(JintUnaryExpression.ToNumber).Method;
    private static readonly MethodInfo _typeOf = new Func<JsValue, JsString>(JintUnaryExpression.GetTypeOfString).Method;
    private static readonly MethodInfo _computeUpdate = new UpdateOperation(JintUpdateExpression.ComputeUpdate).Method;

    private static readonly MethodInfo _isLess = new Func<EvaluationContext, Node, JsValue, JsValue, bool>(JintBinaryExpression.IsLess).Method;
    private static readonly MethodInfo _isGreater = new Func<EvaluationContext, Node, JsValue, JsValue, bool>(JintBinaryExpression.IsGreater).Method;
    private static readonly MethodInfo _isLessOrEqual = new Func<EvaluationContext, Node, JsValue, JsValue, bool>(JintBinaryExpression.IsLessOrEqual).Method;
    private static readonly MethodInfo _isGreaterOrEqual = new Func<EvaluationContext, Node, JsValue, JsValue, bool>(JintBinaryExpression.IsGreaterOrEqual).Method;
    private static readonly MethodInfo _areLooselyEqual = new Func<EvaluationContext, Node, JsValue, JsValue, bool>(JintBinaryExpression.AreLooselyEqual).Method;
    private static readonly MethodInfo _areStrictlyEqual = new Func<JsValue?, JsValue?, bool>(CompiledCodeHelpers.AreStrictlyEqual).Method;

    private static readonly MethodInfo _remainderOfNumbers = new Func<double, double, double>(JintExpression.RemainderUnboxed).Method;
    private static readonly MethodInfo _bitwiseOfNumbers = new Func<Operator, double, double, double>(JintBinaryExpression.EvaluateBitwiseDouble).Method;

    private static readonly MethodInfo _isNumber = typeof(JsValue).GetMethod(nameof(JsValue.IsNumber), Type.EmptyTypes)!;
    private static readonly MethodInfo _numberOf = new Func<JsValue, double>(CompiledCodeHelpers.NumberOf).Method;
    private static readonly MethodInfo _boxNumber = new Func<JsValue?, double, JsValue>(JintExpression.BoxNumber).Method;
    private static readonly MethodInfo _isTruthy = new Func<double, bool>(JsNumber.IsTruthy).Method;
    private static readonly MethodInfo _toBoolean = new Func<JsValue, bool>(TypeConverter.ToBoolean).Method;
    private static readonly MethodInfo _isNullOrUndefined = new Func<JsValue, bool>(JsValueExtensions.IsNullOrUndefined).Method;
    private static readonly MethodInfo _checkStatement = new Action<EvaluationContext, StatementOrExpression>(CompiledCodeHelpers.CheckStatement).Method;

    private static readonly MethodInfo _prepareFor = typeof(EvaluationContext).GetMethod(nameof(EvaluationContext.PrepareFor))!;
    private static readonly PropertyInfo _hasStatementChecks = typeof(EvaluationContext).GetProperty(nameof(EvaluationContext.HasStatementChecks), BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo _interpret = HandlerMethod(nameof(CompiledCodeState.Interpret));
    private static readonly MethodInfo _interpretNumberOrValue = HandlerMethod(nameof(CompiledCodeState.InterpretNumberOrValue));
    private static readonly MethodInfo _interpretAndDiscard = HandlerMethod(nameof(CompiledCodeState.InterpretAndDiscard));
    private static readonly MethodInfo _interpretAsBoolean = HandlerMethod(nameof(CompiledCodeState.InterpretAsBoolean));

    private static readonly E _null = E.Constant(null, typeof(JsValue));
    private static readonly E _undefined = Constant(JsValue.Undefined);
    private static readonly E _true = Constant(JsBoolean.True);
    private static readonly E _false = Constant(JsBoolean.False);

    private readonly CompilationAnalysis _analysis;
    private readonly List<Expression> _interpreted = [];

    private readonly Variable _state = E.Parameter(typeof(CompiledCodeState), "state");
    private readonly Variable _context = E.Parameter(typeof(EvaluationContext), "context");
    private readonly Variable[] _arguments = new Variable[RegisterArguments.Capacity];
    private readonly Variable _position = E.Parameter(typeof(Node).MakeByRefType(), "position");

    private readonly List<Variable> _variables = [];

    // The temporaries of the statement, and those that the next one can use again: .NET needs longer for more variables.
    private readonly List<Variable> _taken = [];
    private readonly List<Variable> _unused = [];

    // What is passed by reference lives in memory and not in a register, so only these two are.
    private readonly Variable _result;
    private readonly Variable _converted;

    private readonly LabelTarget _return = E.Label(typeof(JsValue), "return");
    private readonly Stack<(LabelTarget Break, LabelTarget Continue)> _loops = new();

    // The statement that errors without a place of their own are located at, or null in an expression body, which is that place.
    private Statement? _statement;

    private ExpressionTreeWriter(CompilationAnalysis analysis)
    {
        _analysis = analysis;
        _result = NewVariable(typeof(double));
        _converted = NewVariable(typeof(JsValue));
        for (var i = 0; i < _arguments.Length; i++)
        {
            _arguments[i] = E.Parameter(typeof(JsValue));
        }
    }

    internal static CompiledCode Compile(IFunction function, CompilationAnalysis analysis)
    {
        var writer = new ExpressionTreeWriter(analysis);
        var output = new List<E>();
        writer.WriteFunction(function, output);
        return new CompiledCode(writer.Compile(output), writer._interpreted.ToArray());
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Options.Compilation.Enabled asks DynamicCode.CanCompile before it names the compiler.")]
    private CompiledBody Compile(List<E> output)
        => E.Lambda<CompiledBody>(E.Block(typeof(JsValue), _variables, output), [_state, _context, .. _arguments, _position]).Compile();

    private void WriteFunction(IFunction function, List<E> output)
    {
        for (var i = 0; i < _analysis.Parameters.Count; i++)
        {
            Declare(_analysis.Parameters[i]);
            Store(_analysis.Parameters[i], Operand.OfValue(_arguments[i]), output);
        }

        foreach (var variable in _analysis.Variables)
        {
            Declare(variable);
            Store(variable, Operand.OfValue(_undefined), output);
        }

        if (function.Body is FunctionBody body)
        {
            DeclareAll(body);
            WriteList(in body.Body, output);
            output.Add(E.Label(_return, _undefined));
        }
        else
        {
            output.Add(Box(Evaluate((Expression) function.Body, output)));
        }
    }

    // Variables

    /// <summary>
    /// Where the value of an evaluated expression is. Reading it has no effect, and gives the same as long as no variable of
    /// the script is assigned.
    /// </summary>
    /// <param name="Kind">The kind, which decides which of the other two are there.</param>
    /// <param name="Value">A <see cref="JsValue"/>, or the <see cref="bool"/> of a boolean.</param>
    /// <param name="Number">A <see cref="double"/>.</param>
    private readonly record struct Operand(LocalKind Kind, E? Value, E? Number)
    {
        internal static Operand OfNumber(E number) => new(LocalKind.Number, null, number);

        internal static Operand OfBoolean(E boolean) => new(LocalKind.Boolean, boolean, null);

        internal static Operand OfValue(E value) => new(LocalKind.Value, value, null);

        internal static Operand Of(CompiledLocal local) => new(local.Kind, local.Value, local.Number);
    }

    private static MethodInfo HandlerMethod(string name)
        => typeof(CompiledCodeState).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static E Constant(JsValue value) => E.Constant(value, typeof(JsValue));

    private static E Constant(Node node) => E.Constant(node, typeof(Node));

    private Variable NewVariable(Type type)
    {
        var variable = E.Variable(type);
        _variables.Add(variable);
        return variable;
    }

    /// <summary>A variable for the rest of the statement.</summary>
    private Variable Temporary(Type type)
    {
        var index = _unused.FindLastIndex(x => x.Type == type);
        Variable variable;
        if (index < 0)
        {
            variable = NewVariable(type);
        }
        else
        {
            variable = _unused[index];
            _unused.RemoveAt(index);
        }

        _taken.Add(variable);
        return variable;
    }

    private Operand NewTarget(LocalKind kind) => new(
        kind,
        kind switch
        {
            LocalKind.Number => null,
            LocalKind.Boolean => Temporary(typeof(bool)),
            _ => Temporary(typeof(JsValue)),
        },
        kind is LocalKind.Number or LocalKind.NumberOrValue ? Temporary(typeof(double)) : null);

    private void Declare(CompiledLocal local)
    {
        local.Number = local.Kind is LocalKind.Number or LocalKind.NumberOrValue ? NewVariable(typeof(double)) : null;
        local.Value = local.Kind is LocalKind.Value or LocalKind.NumberOrValue ? NewVariable(typeof(JsValue)) : null;
    }

    private void DeclareAll(Node scope)
    {
        foreach (var local in _analysis.DeclaredBy(scope))
        {
            Declare(local);
        }
    }

    private static void Store(CompiledLocal local, Operand source, List<E> output) => Store(Operand.Of(local), source, output);

    /// <summary>Assigns a value to the variables of <paramref name="target"/>, whose kind has room for it.</summary>
    private static void Store(Operand target, Operand source, List<E> output)
    {
        switch (target.Kind)
        {
            case LocalKind.Number:
                output.Add(E.Assign(target.Number!, source.Number!));
                break;
            case LocalKind.Boolean:
                output.Add(E.Assign(target.Value!, source.Value!));
                break;
            case LocalKind.Value:
                output.Add(E.Assign(target.Value!, Box(source)));
                break;
            case LocalKind.NumberOrValue when source.Kind is LocalKind.Number or LocalKind.NumberOrValue:
                output.Add(E.Assign(target.Number!, source.Number!));
                output.Add(E.Assign(target.Value!, source.Value ?? _null));
                break;
            case LocalKind.NumberOrValue when source.Kind is LocalKind.Value:
                output.Add(E.IfThenElse(
                    IsNumber(source)!,
                    E.Block(E.Assign(target.Number!, NumberOf(source)), E.Assign(target.Value!, _null)),
                    E.Assign(target.Value!, source.Value!)));
                break;
            default:
                output.Add(E.Assign(target.Value!, Box(source)));
                break;
        }
    }

    /// <summary>Copies a value, so that it stays the same and can be read any number of times.</summary>
    private Operand Copy(Operand source, List<E> output)
    {
        if ((source.Value ?? source.Number) is System.Linq.Expressions.ConstantExpression)
        {
            return source;
        }

        var target = NewTarget(source.Kind);
        Store(target, source, output);
        return target;
    }

    /// <summary>A number that is a calculation becomes a variable, so that reading it twice does not calculate it twice.</summary>
    private Operand Simplify(Operand source, List<E> output)
        => source.Kind == LocalKind.Number && source.Number is not (Variable or System.Linq.Expressions.ConstantExpression)
            ? Copy(source, output)
            : source;

    /// <summary>The value as an object. A number gets one.</summary>
    private static E Box(Operand operand) => operand.Kind switch
    {
        LocalKind.Number => E.Call(_boxNumber, _null, operand.Number!),
        LocalKind.Boolean => E.Condition(operand.Value!, _true, _false),
        LocalKind.Value => operand.Value!,
        _ => E.Call(_boxNumber, operand.Value!, operand.Number!),
    };

    /// <summary>Whether a value is a number, or null when it is one for certain.</summary>
    private static E? IsNumber(Operand operand) => operand.Kind switch
    {
        LocalKind.Number => null,
        LocalKind.Boolean => E.Constant(false),
        LocalKind.Value => E.Call(operand.Value!, _isNumber),
        _ => E.ReferenceEqual(operand.Value!, _null),
    };

    private static E? AreNumbers(Operand left, Operand right)
    {
        var x = IsNumber(left);
        var y = IsNumber(right);
        return x is null ? y : y is null ? x : E.AndAlso(x, y);
    }

    /// <summary>The number of a value that <see cref="IsNumber"/> says is one.</summary>
    private static E NumberOf(Operand operand) => operand.Kind switch
    {
        LocalKind.Boolean => E.Constant(0d),
        LocalKind.Value => E.Call(_numberOf, operand.Value!),
        _ => operand.Number!,
    };

    // Statements

    private void CheckStatement(StatementOrExpression statement, List<E> output)
        => output.Add(E.IfThen(
            E.Property(_context, _hasStatementChecks),
            Throwing(E.Call(_checkStatement, _context, E.Constant(statement, typeof(StatementOrExpression))))));

    /// <summary>
    /// A call that can throw, with the position for the error. What calculates with raw numbers needs none, and so a loop of
    /// them writes none.
    /// </summary>
    private E Throwing(E call) => _statement is null ? call : E.Block(E.Assign(_position, Constant(_statement)), call);

    private void WriteList(in NodeList<Statement> statements, List<E> output)
    {
        foreach (var statement in statements)
        {
            // JintStatementList does not run a statement whose value it has ready, so no limit counts it.
            WriteLocated(statement, output, isCounted: JintStatement.FastResolve(statement) is null);
        }
    }

    /// <summary>A statement that is an item of a list, and so the position of what is thrown in it.</summary>
    private void WriteLocated(Statement statement, List<E> output, bool isCounted = true)
    {
        var outer = _statement;
        var start = output.Count;
        var interpreted = _interpreted.Count;
        _statement = statement;
        WriteStatement(statement, output, isCounted);
        _statement = outer;

        // A statement that only calculates notes no node in a loop, where that would cost something in every round.
        if (isCounted && (_loops.Count == 0 || _interpreted.Count > interpreted))
        {
            output.Insert(start, Note(statement));
        }
    }

    /// <summary>
    /// Makes a statement the current node, as the interpreter does. It stays that after the function has returned, and so a
    /// built-in that called the function and throws names it in the stack trace.
    /// </summary>
    private E Note(Statement statement) => E.Call(_context, _prepareFor, Constant(statement));

    private void WriteStatement(Statement statement, List<E> output, bool isCounted = true)
    {
        var taken = _taken.Count;
        if (statement is NestedBlockStatement block)
        {
            WriteBlock(block, output);
        }
        else
        {
            if (isCounted)
            {
                CheckStatement(statement, output);
            }

            WriteUncounted(statement, output);
        }

        _unused.AddRange(_taken.GetRange(taken, _taken.Count - taken));
        _taken.RemoveRange(taken, _taken.Count - taken);
    }

    private void WriteBlock(NestedBlockStatement block, List<E> output)
    {
        DeclareAll(block);
        if (block.Body.Count == 1)
        {
            // As in JintBlockStatement, which then runs the statement without a list.
            WriteLocated(block.Body[0], output);
            return;
        }

        CheckStatement(block, output);
        WriteList(in block.Body, output);
    }

    private void WriteUncounted(Statement statement, List<E> output)
    {
        switch (statement)
        {
            case ExpressionStatement expression:
                Discard(expression.Expression, output);
                break;

            case VariableDeclaration declaration:
                WriteDeclaration(declaration, output);
                break;

            case IfStatement conditional:
                var test = Test(conditional.Test, output);
                var consequent = WriteNested(conditional.Consequent);
                output.Add(conditional.Alternate is null
                    ? E.IfThen(test, consequent)
                    : E.IfThenElse(test, consequent, WriteNested(conditional.Alternate)));
                break;

            case ForStatement loop:
                DeclareAll(loop);
                if (loop.Init is VariableDeclaration head)
                {
                    WriteStatement(head, output);
                }
                else if (loop.Init is Expression init)
                {
                    Discard(init, output);
                }

                WriteLoop(loop.Test, loop.Body, loop.Update, testsFirst: true, output);
                break;

            case WhileStatement loop:
                WriteLoop(loop.Test, loop.Body, update: null, testsFirst: true, output);
                break;

            case DoWhileStatement loop:
                WriteLoop(loop.Test, loop.Body, update: null, testsFirst: false, output);
                break;

            case BreakStatement:
                output.Add(E.Break(_loops.Peek().Break));
                break;

            case ContinueStatement:
                output.Add(E.Continue(_loops.Peek().Continue));
                break;

            case ReturnStatement result:
                if (statement != _statement)
                {
                    output.Add(Note(statement));
                }

                output.Add(E.Return(_return, result.Argument is null ? _undefined : Box(Evaluate(result.Argument, output))));
                break;
        }
    }

    private E WriteNested(Statement statement)
    {
        var output = new List<E>();
        WriteStatement(statement, output);
        return Block(output);
    }

    private static E Block(List<E> output) => output.Count == 0 ? E.Empty() : E.Block(typeof(void), output);

    private void WriteLoop(Expression? test, Statement body, Expression? update, bool testsFirst, List<E> output)
    {
        var end = E.Label("end");
        var next = E.Label("next");
        var round = new List<E>();
        if (testsFirst)
        {
            WriteLoopTest(test, end, round);
        }

        _loops.Push((end, next));
        WriteStatement(body, round);
        _loops.Pop();

        round.Add(E.Label(next));
        if (update is not null)
        {
            Discard(update, round);
        }

        if (!testsFirst)
        {
            WriteLoopTest(test, end, round);
        }

        output.Add(E.Loop(Block(round), end));
    }

    private void WriteLoopTest(Expression? test, LabelTarget end, List<E> output)
    {
        if (test is not null)
        {
            output.Add(E.IfThen(E.Not(Test(test, output)), E.Break(end)));
        }
    }

    private void WriteDeclaration(VariableDeclaration declaration, List<E> output)
    {
        foreach (var declarator in declaration.Declarations)
        {
            var local = _analysis.LocalOf(declarator.Id)!;
            if (declarator.Init is not null)
            {
                Store(local, Evaluate(declarator.Init, output), output);
            }
            else if (declaration.Kind != VariableDeclarationKind.Var)
            {
                Store(local, Operand.OfValue(_undefined), output);
            }
        }
    }

    // Expressions

    private E CallHandler(MethodInfo method, Expression expression, params E[] arguments)
    {
        _interpreted.Add(expression);
        return Throwing(E.Call(_state, method, [_context, E.Constant(_interpreted.Count - 1), .. arguments]));
    }

    private Operand Interpret(Expression expression, LocalKind kind, List<E> output)
    {
        var target = NewTarget(kind);
        if (kind == LocalKind.NumberOrValue)
        {
            output.Add(E.Assign(target.Value!, CallHandler(_interpretNumberOrValue, expression, _result)));
            output.Add(E.Assign(target.Number!, _result));
        }
        else
        {
            output.Add(E.Assign(target.Value!, CallHandler(kind == LocalKind.Boolean ? _interpretAsBoolean : _interpret, expression)));
        }

        return target;
    }

    /// <summary>Evaluates an expression whose value nobody reads.</summary>
    private void Discard(Expression expression, List<E> output)
    {
        if (_analysis.IsInterpreted(expression))
        {
            output.Add(CallHandler(_interpretAndDiscard, expression));
        }
        else if (expression is UpdateExpression update)
        {
            Update(update, isDiscarded: true, output);
        }
        else
        {
            // What stays behind as an operand has no effect, except for a number that is converted to a boolean and the like.
            Evaluate(expression, output);
        }
    }

    /// <summary>
    /// Writes the evaluation of an expression. Afterwards its value is in the operand.
    /// </summary>
    private Operand Evaluate(Expression expression, List<E> output)
    {
        if (_analysis.IsInterpreted(expression))
        {
            return Interpret(expression, _analysis.KindOf(expression), output);
        }

        switch (expression)
        {
            case Identifier:
                return Operand.Of(_analysis.LocalOf(expression)!);
            case NumericLiteral number:
                return Operand.OfNumber(E.Constant(number.Value));
            case BooleanLiteral boolean:
                return Operand.OfBoolean(E.Constant(boolean.Value));
            case Literal literal:
                return Operand.OfValue(Constant(JintLiteralExpression.ConvertToJsValue(literal)!));
            case UpdateExpression update:
                return Update(update, isDiscarded: false, output);
            case AssignmentExpression assignment:
                return Assign(assignment, output);
            case NonUpdateUnaryExpression { Operator: not Operator.LogicalNot } unary:
                return Unary(unary, output);
            case NonLogicalBinaryExpression binary when _analysis.KindOf(binary) != LocalKind.Boolean:
                var (left, right) = Operands(binary.Left, binary.Right, output);
                return Binary(binary.Operator, left, right, binary, output);
            case LogicalExpression logical:
                return Logical(logical, output);
            case ConditionalExpression conditional:
                return Conditional(conditional, output);
            case SequenceExpression sequence:
                return Evaluate(DiscardAllButLast(sequence, output), output);
            default:
                // A comparison, or a negation. Another place in the code may read the result later.
                var target = NewTarget(LocalKind.Boolean);
                output.Add(E.Assign(target.Value!, Test(expression, output)));
                return target;
        }
    }

    /// <summary>
    /// <see cref="Evaluate"/> for an operator that wants a number. A handler then need not make an object for it.
    /// </summary>
    private Operand EvaluateNumeric(Expression expression, List<E> output)
        => _analysis.IsInterpreted(expression)
            ? Interpret(expression, LocalKind.NumberOrValue, output)
            : Evaluate(expression, output);

    private Operand Keep(E value, List<E> output)
    {
        var target = NewTarget(LocalKind.Value);
        output.Add(E.Assign(target.Value!, value));
        return target;
    }

    private Expression DiscardAllButLast(SequenceExpression sequence, List<E> output)
    {
        var last = sequence.Expressions.Count - 1;
        for (var i = 0; i < last; i++)
        {
            Discard(sequence.Expressions[i], output);
        }

        return sequence.Expressions[last];
    }

    /// <summary>Evaluates two operands from left to right.</summary>
    private (Operand Left, Operand Right) Operands(Expression left, Expression right, List<E> output)
    {
        var x = EvaluateNumeric(left, output);
        if (_analysis.AssignsLocal(right))
        {
            x = Copy(x, output);
        }

        return (x, EvaluateNumeric(right, output));
    }

    private Operand Conditional(ConditionalExpression conditional, List<E> output)
    {
        var target = NewTarget(_analysis.KindOf(conditional));
        output.Add(E.IfThenElse(
            Test(conditional.Test, output),
            EvaluateInto(target, conditional.Consequent),
            EvaluateInto(target, conditional.Alternate)));
        return target;
    }

    private E EvaluateInto(Operand target, Expression expression)
    {
        var output = new List<E>();
        Store(target, Evaluate(expression, output), output);
        return Block(output);
    }

    private Operand Logical(LogicalExpression logical, List<E> output)
    {
        var target = NewTarget(_analysis.KindOf(logical));
        var left = Simplify(Evaluate(logical.Left, output), output);
        Store(target, left, output);
        E? needsRight = logical.Operator switch
        {
            Operator.LogicalAnd => IsTruthy(left),
            Operator.LogicalOr => E.Not(IsTruthy(left)),
            _ => IsNullish(left),
        };

        if (needsRight is not null)
        {
            output.Add(E.IfThen(needsRight, EvaluateInto(target, logical.Right)));
        }

        return target;
    }

    /// <summary>Whether a value is null or undefined, or null when its kind has neither.</summary>
    private static E? IsNullish(Operand operand) => operand.Kind switch
    {
        LocalKind.Number or LocalKind.Boolean => null,
        LocalKind.Value => E.Call(_isNullOrUndefined, operand.Value!),
        _ => E.AndAlso(E.ReferenceNotEqual(operand.Value!, _null), E.Call(_isNullOrUndefined, operand.Value!)),
    };

    private static E IsTruthy(Operand operand) => operand.Kind switch
    {
        LocalKind.Number => E.Call(_isTruthy, operand.Number!),
        LocalKind.Boolean => operand.Value!,
        LocalKind.Value => E.Call(_toBoolean, operand.Value!),
        _ => E.Condition(E.ReferenceEqual(operand.Value!, _null), E.Call(_isTruthy, operand.Number!), E.Call(_toBoolean, operand.Value!)),
    };

    /// <summary>
    /// The expression as a boolean. The result may have effects, so it has to go into the output once, as the next thing.
    /// </summary>
    private E Test(Expression expression, List<E> output)
    {
        if (_analysis.IsInterpreted(expression))
        {
            return CallHandler(_interpretAsBoolean, expression);
        }

        switch (expression)
        {
            case NonUpdateUnaryExpression { Operator: Operator.LogicalNot } unary:
                return E.Not(Test(unary.Argument, output));
            case LogicalExpression { Operator: Operator.LogicalAnd } logical:
                return E.AndAlso(Test(logical.Left, output), TestLater(logical.Right));
            case LogicalExpression { Operator: Operator.LogicalOr } logical:
                return E.OrElse(Test(logical.Left, output), TestLater(logical.Right));
            case ConditionalExpression conditional:
                return E.Condition(Test(conditional.Test, output), TestLater(conditional.Consequent), TestLater(conditional.Alternate));
            case SequenceExpression sequence:
                return Test(DiscardAllButLast(sequence, output), output);
            case NonLogicalBinaryExpression binary when _analysis.KindOf(binary) == LocalKind.Boolean:
                var (left, right) = Operands(binary.Left, binary.Right, output);
                return Compare(binary, left, right, output);
            default:
                return IsTruthy(Evaluate(expression, output));
        }
    }

    /// <summary>A test that only some runs make, with all that belongs to it.</summary>
    private E TestLater(Expression expression)
    {
        var output = new List<E>();
        output.Add(Test(expression, output));
        return output.Count == 1 ? output[0] : E.Block(typeof(bool), output);
    }

    // Operators

    private Operand Assign(AssignmentExpression assignment, List<E> output)
    {
        var local = _analysis.LocalOf(assignment.Left)!;
        if (assignment.Operator == Operator.Assignment)
        {
            Store(local, Evaluate(assignment.Right, output), output);
        }
        else
        {
            var (left, right) = Operands((Expression) assignment.Left, assignment.Right, output);
            Store(local, Binary(JintAssignmentExpression.GetBinaryOperator(assignment.Operator), left, right, assignment, output), output);
        }

        return Operand.Of(local);
    }

    /// <summary>Adds or subtracts one. The result is the value that the expression has.</summary>
    private Operand Update(UpdateExpression update, bool isDiscarded, List<E> output)
    {
        var local = _analysis.LocalOf(update.Argument)!;
        var change = update.Operator == Operator.Increment ? 1 : -1;
        var add = E.Assign(local.Number!, E.Add(local.Number!, E.Constant((double) change)));

        var needsOld = !update.Prefix && !isDiscarded;
        var old = needsOld ? Copy(Operand.Of(local), output) : default;
        if (local.Kind == LocalKind.Number)
        {
            output.Add(add);
        }
        else
        {
            var convert = new List<E> { E.Assign(_converted, local.Value!) };
            var updated = Keep(Throwing(E.Call(_computeUpdate, _context, Constant(update), E.Constant(change), _converted)), convert);
            Store(local, updated, convert);
            if (needsOld)
            {
                // ToNumeric has made a number or a BigInt of it.
                Store(old, Operand.OfValue(_converted), convert);
            }

            output.Add(E.IfThenElse(E.ReferenceEqual(local.Value!, _null), add, Block(convert)));
        }

        return needsOld ? old : Operand.Of(local);
    }

    private Operand Unary(NonUpdateUnaryExpression unary, List<E> output)
    {
        var operand = EvaluateNumeric(unary.Argument, output);
        switch (unary.Operator)
        {
            case Operator.TypeOf:
                return Keep(E.Call(_typeOf, Box(operand)), output);

            case Operator.UnaryPlus:
                if (operand.Kind == LocalKind.Number)
                {
                    return operand;
                }

                var number = NewTarget(LocalKind.Number);
                output.Add(E.Assign(number.Number!, E.Condition(
                    IsNumber(operand)!,
                    NumberOf(operand),
                    Throwing(E.Call(_toNumber, _context, Constant(unary), Box(operand))))));
                return number;
        }

        var isNegation = unary.Operator == Operator.UnaryNegation;
        E OfNumber(E x) => isNegation ? E.Negate(x) : Calculate(Operator.BitwiseXor, x, E.Constant(-1d));
        return Choose(
            _analysis.KindOf(unary),
            IsNumber(operand),
            () => OfNumber(NumberOf(operand)),
            () => E.Call(isNegation ? _negate : _bitwiseNot, _context, Constant(unary), Box(operand), _result),
            output);
    }

    /// <summary>
    /// The result of an operator: calculated in place for numbers, and else the answer of a static method, which is null with
    /// a number in <see cref="_result"/>, or a value.
    /// </summary>
    private Operand Choose(LocalKind kind, E? areNumbers, Func<E> calculate, Func<E> call, List<E> output)
    {
        if (areNumbers is null)
        {
            return Operand.OfNumber(calculate());
        }

        var target = NewTarget(kind);
        var calculated = new List<E>();
        Store(target, Operand.OfNumber(calculate()), calculated);

        var called = new List<E>();
        if (kind == LocalKind.Number)
        {
            called.Add(Throwing(call()));
            called.Add(E.Assign(target.Number!, _result));
        }
        else
        {
            called.Add(E.Assign(target.Value!, Throwing(call())));
            called.Add(E.Assign(target.Number!, _result));
        }

        output.Add(E.IfThenElse(areNumbers, Block(calculated), Block(called)));
        return target;
    }

    /// <summary>
    /// The operation on two operands, for a binary expression and for an assignment that contains one. An error is reported
    /// at <paramref name="node"/>.
    /// </summary>
    private Operand Binary(Operator op, Operand left, Operand right, Node node, List<E> output)
    {
        var kind = CompilationAnalysis.KindOf(op, left.Kind, right.Kind);
        if (op == Operator.Exponentiation)
        {
            // It has no form for raw numbers.
            var power = Keep(Throwing(E.Call(_exponentiate, _context, Constant(node), Box(left), Box(right))), output);
            var result = NewTarget(kind);
            Store(result, kind == LocalKind.Number ? Operand.OfNumber(NumberOf(power)) : power, output);
            return result;
        }

        var areNumbers = AreNumbers(left, right);
        if (areNumbers is not null)
        {
            left = Simplify(left, output);
            right = Simplify(right, output);
        }

        return Choose(
            kind,
            areNumbers,
            () => Calculate(op, NumberOf(left), NumberOf(right)),
            () => op switch
            {
                Operator.Addition => E.Call(_add, _context, Constant(node), Box(left), Box(right), _result),
                Operator.Subtraction => E.Call(_subtract, _context, Constant(node), Box(left), Box(right), _result),
                Operator.Multiplication => E.Call(_multiply, _context, Constant(node), Box(left), Box(right), _result),
                Operator.Division => E.Call(_divide, _context, Constant(node), Box(left), Box(right), _result),
                Operator.Remainder => E.Call(_remainder, _context, Constant(node), Box(left), Box(right), _result),
                _ => E.Call(_bitwise, _context, Constant(node), E.Constant(op), Box(left), Box(right), _result),
            },
            output);
    }

    /// <summary>The operation on two raw numbers.</summary>
    private static E Calculate(Operator op, E left, E right) => op switch
    {
        Operator.Addition => E.Add(left, right),
        Operator.Subtraction => E.Subtract(left, right),
        Operator.Multiplication => E.Multiply(left, right),
        Operator.Division => E.Divide(left, right),
        Operator.Remainder => E.Call(_remainderOfNumbers, left, right),
        _ => E.Call(_bitwiseOfNumbers, E.Constant(op), left, right),
    };

    private E Compare(NonLogicalBinaryExpression binary, Operand left, Operand right, List<E> output)
    {
        var op = binary.Operator;
        var areNumbers = AreNumbers(left, right);
        if (areNumbers is null)
        {
            return CompareNumbers(op, left.Number!, right.Number!);
        }

        left = Simplify(left, output);
        right = Simplify(right, output);
        E call;
        if (op is Operator.StrictEquality or Operator.StrictInequality)
        {
            call = E.Call(_areStrictlyEqual, ValueUnlessNumber(left), ValueUnlessNumber(right));
        }
        else
        {
            var method = op switch
            {
                Operator.LessThan => _isLess,
                Operator.LessThanOrEqual => _isLessOrEqual,
                Operator.GreaterThan => _isGreater,
                Operator.GreaterThanOrEqual => _isGreaterOrEqual,
                _ => _areLooselyEqual,
            };
            call = E.Call(method, _context, Constant(binary), Box(left), Box(right));
        }

        call = Throwing(call);
        return E.Condition(
            areNumbers,
            CompareNumbers(op, NumberOf(left), NumberOf(right)),
            op is Operator.Inequality or Operator.StrictInequality ? E.Not(call) : call);
    }

    private static E ValueUnlessNumber(Operand operand) => operand.Kind switch
    {
        LocalKind.Number => _null,
        LocalKind.Boolean => Box(operand),
        _ => operand.Value!,
    };

    private static E CompareNumbers(Operator op, E left, E right) => op switch
    {
        Operator.LessThan => E.LessThan(left, right),
        Operator.LessThanOrEqual => E.LessThanOrEqual(left, right),
        Operator.GreaterThan => E.GreaterThan(left, right),
        Operator.GreaterThanOrEqual => E.GreaterThanOrEqual(left, right),
        Operator.Equality or Operator.StrictEquality => E.Equal(left, right),
        _ => E.NotEqual(left, right),
    };
}
