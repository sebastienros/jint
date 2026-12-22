using System.Text.RegularExpressions;
using Jint.Native;
using Jint.Runtime.Interpreter;
using Jint.Runtime.Interpreter.Expressions;
using Jint.Runtime.Interpreter.Statements;

namespace Jint.Tests.Runtime;

public partial class ScriptModulePreparationTests
{
    [Test]
    public void ScriptPreparationAcceptsReturnOutsideOfFunctions()
    {
        var preparedScript = Engine.PrepareScript("return 1;");
        preparedScript.Program.Body[0].Should().BeOfType<ReturnStatement>();
    }

    [Test]
    public void PreparedRegexLiteralsLeaveTheTimeoutToTheExecutingEngine()
    {
        var script = Engine.PrepareScript("var x = /[cgt]/ig; var y = /[cgt]/ig; 'g'.match(x).length;");
        var declaration = script.Program.Body[0].Should().BeOfType<VariableDeclaration>().Which;
        var init = declaration.Declarations[0].Init.Should().BeOfType<RegExpLiteral>().Which;

        // Preparation validates the literal but resolves no timeout: there is no engine to resolve one against.
        var conversionOptions = init.ParseResult.AdditionalData as Engine.RegexConversionOptions;
        conversionOptions.Should().NotBeNull();
        conversionOptions.Timeout.Should().BeNull();

        // Prepared script executes correctly, and the compiled matcher is memoized on the node for reuse.
        new Engine().Evaluate(script).AsNumber().Should().Be(1);
        init.UserData.Should().BeOfType<Jint.Runtime.RegExp.JintRegExpEngine>();
    }

    [Test]
    public void ScriptPreparationFoldsConstants()
    {
        var preparedScript = Engine.PrepareScript("return 1 + 2;");
        var returnStatement = preparedScript.Program.Body[0].Should().BeOfType<ReturnStatement>().Which;
        var constant = (returnStatement.Argument?.UserData).Should().BeOfType<JintConstantExpression>().Which;

        constant.GetValue(null!).AsNumber().Should().Be(3);
        new Engine().Evaluate(preparedScript).AsNumber().Should().Be(3);
    }

    // Folding evaluates the node on an engine-less EvaluationContext, which swallows whatever the evaluation
    // throws, so a gate that dereferences context.Engine does not fail loudly: it silently stops folding.
    // Expected values are ApplyStringOrNumericBinaryOperator's, https://tc39.es/ecma262/#sec-applystringornumericbinaryoperator,
    // cross-checked against Node.
    [TestCase("1 + 2", 3d)]
    [TestCase("'a' + 'b'", "ab")]
    [TestCase("1 + 'b'", "1b")]
    [TestCase("'a' + 1", "a1")]
    [TestCase("7 - 2", 5d)]
    [TestCase("6 * 7", 42d)]
    [TestCase("7 / 2", 3.5d)]
    [TestCase("7 % 4", 3d)]
    [TestCase("5 & 3", 1d)]
    [TestCase("5 | 3", 7d)]
    [TestCase("5 ^ 3", 6d)]
    [TestCase("1 << 3", 8d)]
    [TestCase("16 >> 2", 4d)]
    [TestCase("4294967295 >>> 28", 15d)]
    [TestCase("2147483648 | 0", -2147483648d)]
    [TestCase("1 < 2", true)]
    [TestCase("2 < 1", false)]
    [TestCase("2 > 1", true)]
    [TestCase("1 > 2", false)]
    [TestCase("1 <= 1", true)]
    [TestCase("2 <= 1", false)]
    [TestCase("1 >= 1", true)]
    [TestCase("1 >= 2", false)]
    public void ScriptPreparationFoldsBinaryExpressionsOfLiterals(string expression, object expected)
    {
        var preparedScript = Engine.PrepareScript($"return {expression};");
        var returnStatement = preparedScript.Program.Body[0].Should().BeOfType<ReturnStatement>().Which;
        var constant = (returnStatement.Argument?.UserData).Should().BeOfType<JintConstantExpression>().Which;

        constant.GetValue(null!).ToObject().Should().Be(expected);
        new Engine().Evaluate(preparedScript).ToObject().Should().Be(expected);
    }

    [TestCase("1n + 2n", "3")]
    [TestCase("2n * 3n", "6")]
    [TestCase("7n / 2n", "3")]
    [TestCase("1n << 3n", "8")]
    public void ScriptPreparationFoldsBigIntExpressionsOfLiterals(string expression, string expected)
    {
        var preparedScript = Engine.PrepareScript($"return {expression};");
        var returnStatement = preparedScript.Program.Body[0].Should().BeOfType<ReturnStatement>().Which;
        var constant = (returnStatement.Argument?.UserData).Should().BeOfType<JintConstantExpression>().Which;

        constant.GetValue(null!).IsBigInt().Should().BeTrue();
        constant.GetValue(null!).ToString().Should().Be(expected);
    }

    [Test]
    public void ScriptPreparationLeavesAThrowingBinaryExpressionOfLiteralsToTheEngine()
    {
        // Mixing BigInt and Number throws a TypeError; the fold cannot report it without an engine, so it leaves
        // the node alone and the throw surfaces, with its message, when an engine runs it.
        var preparedScript = Engine.PrepareScript("return 1n + 1;");
        var returnStatement = preparedScript.Program.Body[0].Should().BeOfType<ReturnStatement>().Which;
        (returnStatement.Argument?.UserData is JintConstantExpression).Should().BeFalse();

        var exception = Invoking(() => new Engine().Evaluate(preparedScript)).Should().ThrowExactly<Jint.Runtime.JavaScriptException>().Which;
        exception.Message.Should().Be("Cannot mix BigInt and other types, use explicit conversions");
    }

    // What folds must be what the engine would have computed at run time. The run-time side keeps its operands in
    // variables, so no fold can touch it and it takes the engine's own unboxed lanes.
    [TestCase("1", "2")]
    [TestCase("0", "0")]
    [TestCase("7", "2")]
    [TestCase("0", "3")]
    [TestCase("1.5", "2")]
    [TestCase("2147483648", "1")]
    [TestCase("4294967296", "3")]
    [TestCase("4294967295", "31")]
    [TestCase("1e21", "1")]
    [TestCase("'a'", "'b'")]
    [TestCase("'3'", "4")]
    [TestCase("5", "'x'")]
    [TestCase("true", "2")]
    [TestCase("null", "2")]
    [TestCase("1n", "2n")]
    [TestCase("5n", "3n")]
    public void FoldedBinaryExpressionsEqualTheirRunTimeEvaluation(string left, string right)
    {
        var operators = new[] { "+", "-", "*", "/", "%", "&", "|", "^", "<<", ">>", ">>>", "<", ">", "<=", ">=", "==", "===" };
        foreach (var op in operators)
        {
            var folded = Evaluate($"return {left} {op} {right};");
            var live = Evaluate($"var l = {left}, r = {right}; return l {op} r;");

            if (folded.error is not null || live.error is not null)
            {
                folded.error.Should().Be(live.error, $"`{left} {op} {right}` threw differently when folded and when evaluated");
                continue;
            }

            folded.wasFolded.Should().BeTrue($"`{left} {op} {right}` has literal operands and does not throw");
            JsValue.SameValue(folded.value, live.value).Should().BeTrue($"`{left} {op} {right}` folded to {folded.value} but evaluates to {live.value}");
        }

        static (JsValue value, string error, bool wasFolded) Evaluate(string code)
        {
            var prepared = Engine.PrepareScript(code);
            var returned = ((ReturnStatement) prepared.Program.Body[^1]).Argument;
            var wasFolded = returned?.UserData is JintConstantExpression;
            try
            {
                return (new Engine().Evaluate(prepared), null, wasFolded);
            }
            catch (Jint.Runtime.JavaScriptException e)
            {
                return (null, e.Message, wasFolded);
            }
        }
    }

    [Test]
    public void ScriptPreparationOptimizesNegatingUnaryExpression()
    {
        var preparedScript = Engine.PrepareScript("-1");
        var expression = preparedScript.Program.Body[0].Should().BeOfType<NonSpecialExpressionStatement>().Which;
        var unaryExpression = expression.Expression.Should().BeOfType<NonUpdateUnaryExpression>().Which;
        var constant = unaryExpression.UserData.Should().BeOfType<JintConstantExpression>().Which;

        constant.GetValue(null!).AsNumber().Should().Be(-1);
        new Engine().Evaluate(preparedScript).AsNumber().Should().Be(-1);
    }

    [Test]
    public void ScriptPreparationOptimizesConstantReturn()
    {
        var preparedScript = Engine.PrepareScript("return false;");
        var statement = preparedScript.Program.Body[0].Should().BeOfType<ReturnStatement>().Which;
        var returnStatement = statement.UserData.Should().BeOfType<ConstantStatement>().Which;

        var builtStatement = JintStatement.Build(statement);
        returnStatement.Should().BeSameAs(builtStatement);

        var result = builtStatement.Execute(new EvaluationContext( new Engine())).Value;
        result.Should().Be(JsBoolean.False);
    }

    [Test]
    public void ScriptPreparationCachesTheHoistingScopeOfAScriptRootOnly()
    {
        // A script root's cached scope is what GlobalDeclarationInstantiation, direct eval and ShadowRealm read.
        Engine.PrepareScript("var a = 1; const b = 2;").Program.UserData.Should().BeOfType<CachedHoistingScope>();

        // A module root reports the same node type but has no reader: SourceTextModuleRecord walks its own
        // declarations, so caching a scope for it was a whole-AST walk nothing consumed.
        Engine.PrepareModule("export const a = 1; const b = 2;").Program.UserData.Should().BeNull();
    }

    [Test]
    public void ScriptPreparationBuildsNoBlockStateForFunctionBodies()
    {
        // A function body is a BlockStatement by node type, but the only reader of a block's UserData takes a
        // NestedBlockStatement - the statement list wraps a function body without consulting UserData at all.
        // Retained function source text rides the function node, never its body, so the body stays clean.
        var preparedScript = Engine.PrepareScript("function f() { let a = 1; return a; } f();");
        var declaration = preparedScript.Program.Body[0].Should().BeOfType<FunctionDeclaration>().Which;
        var body = declaration.Body.Should().BeOfType<FunctionBody>().Which;

        body.UserData.Should().BeNull();

        // and executing the body does not lazily fill it in either - the cost is gone, not deferred
        new Engine().Evaluate(preparedScript).AsNumber().Should().Be(1);
        body.UserData.Should().BeNull();
    }

    [Test]
    public void ScriptPreparationBuildsBlockStateForNestedBlocks()
    {
        var preparedScript = Engine.PrepareScript("{ let outer = 1; } function f() { { let inner = 2; return inner; } } f();");

        var topLevelBlock = preparedScript.Program.Body[0].Should().BeOfType<NestedBlockStatement>().Which;
        topLevelBlock.UserData.Should().BeOfType<JintBlockStatement.BlockState>();

        var declaration = preparedScript.Program.Body[1].Should().BeOfType<FunctionDeclaration>().Which;
        var body = declaration.Body.Should().BeOfType<FunctionBody>().Which;
        var blockInFunction = body.Body[0].Should().BeOfType<NestedBlockStatement>().Which;
        blockInFunction.UserData.Should().BeOfType<JintBlockStatement.BlockState>();

        new Engine().Evaluate(preparedScript).AsNumber().Should().Be(2);
    }

    [Test]
    public void CompiledRegexShouldProduceSameResultAsNonCompiled()
    {
        const string Script = """JSON.stringify(/(.*?)a(?!(a+)b\2c)\2(.*)/.exec("baaabaac"))""";

        var engine = new Engine();
        var nonCompiledResult = engine.Evaluate(Script);
        var compiledResult = engine.Evaluate(Engine.PrepareScript(Script));

        nonCompiledResult.Should().Be(compiledResult);
    }

    [Test]
    public void PrepareScriptShouldNotLeakAcornimaException()
    {
        var ex = Invoking(() => Engine.PrepareScript("class A { } A().#nonexistent = 1;")).Should().ThrowExactly<ScriptPreparationException>().Which;
        ex.Message.Should().Be("Could not prepare script: Private field '#nonexistent' must be declared in an enclosing class (<anonymous>:1:17)");
        ex.InnerException.Should().BeOfType<SyntaxErrorException>();
    }

    [Test]
    public void PrepareModuleShouldNotLeakAcornimaException()
    {
        var ex = Invoking(() => Engine.PrepareModule("class A { } A().#nonexistent = 1;")).Should().ThrowExactly<ScriptPreparationException>().Which;
        ex.Message.Should().Be("Could not prepare script: Private field '#nonexistent' must be declared in an enclosing class (<anonymous>:1:17)");
        ex.InnerException.Should().BeOfType<SyntaxErrorException>();
    }
}
