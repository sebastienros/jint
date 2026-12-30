using System.Diagnostics.CodeAnalysis;
using Jint.Diagnostics;
using Jint.Native.Error;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Environments;
using Jint.Runtime.Interop;
using Jint.Runtime.Interpreter;
using Jint.Runtime.Interpreter.Statements;
using Jint.Runtime.Modules;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Native.ShadowRealm;

/// <summary>
/// https://tc39.es/proposal-shadowrealm/#sec-properties-of-shadowrealm-instances
/// </summary>
#pragma warning disable MA0049
public sealed class ShadowRealm : ObjectInstance
#pragma warning restore MA0049
{
    internal readonly Realm _shadowRealm;
    private readonly ExecutionContext _executionContext;

    internal ShadowRealm(Engine engine, in ExecutionContext executionContext, Realm shadowRealm) : base(engine)
    {
        _executionContext = executionContext;
        _shadowRealm = shadowRealm;
    }

    public JsValue Evaluate(string sourceText, ScriptParsingOptions? parsingOptions = null)
    {
        using var ownership = _engine.EnterHostCall();
        var callerRealm = _engine.Realm;
        var parser = parsingOptions is null
            ? _engine.GetParserFor(_engine.GetActiveParserOptions())
            : _engine.GetParserFor(parsingOptions);
        return PerformShadowRealmEval(sourceText, parser.Options, parser, callerRealm);
    }

    public JsValue Evaluate(in Prepared<Script> preparedScript)
    {
        using var ownership = _engine.EnterHostCall();
        if (!preparedScript.IsValid)
        {
            Throw.InvalidPreparedScriptArgumentException(nameof(preparedScript));
        }

        var callerRealm = _engine.Realm;
        return PerformShadowRealmEval(in preparedScript, callerRealm);
    }

    /// <summary>
    /// Imports one named export of a module into this shadow realm, returning a promise for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The module graph is loaded, linked and evaluated inside this realm. Only the named export crosses
    /// back, through the same wrapping <see cref="Evaluate(string, ScriptParsingOptions)"/> applies: a
    /// callable arrives as a wrapped function of the calling realm, and anything else is refused.
    /// </para>
    /// <para>
    /// The returned promise is already settled for a module graph the engine could load synchronously.
    /// With an <see cref="Runtime.Modules.IAsyncModuleLoader"/> it may still be pending, and the host is
    /// what gives the engine the turns that settle it.
    /// </para>
    /// </remarks>
    /// <param name="specifier">The module specifier, resolved by the engine's module loader.</param>
    /// <param name="exportName">The name of the export to take from the module's namespace.</param>
    /// <returns>A promise that settles with the wrapped export.</returns>
    public JsValue ImportValue(string specifier, string exportName)
    {
        using var ownership = _engine.EnterHostCall();
        var interruptionsOnEntry = _engine._interruptionCount;
        var callerRealm = _engine.Realm;
        var value = ShadowRealmImportValue(specifier, exportName, callerRealm);
        _engine.RunAvailableContinuationsSince(interruptionsOnEntry);
        return value;
    }

    /// <summary>
    /// Registers a delegate with given name on this shadow realm's global object. Delegate becomes a
    /// JavaScript function that can be called.
    /// </summary>
    /// <remarks>
    /// <b>This is the one <c>SetValue</c> overload whose property attributes differ</b>, exactly as on
    /// <see cref="Engine.SetValue(string, Delegate)"/>: a delegate is installed with
    /// <see cref="PropertyFlag.NonEnumerable"/> — writable and configurable, but <em>not</em> enumerable —
    /// while every other overload produces the ordinary configurable/enumerable/writable data property. So
    /// a delegate registered here does not appear in <c>Object.keys(globalThis)</c> or a <c>for..in</c>
    /// over the shadow realm's global object, and every other value does.
    /// </remarks>
    public ShadowRealm SetValue(string name, Delegate value)
    {
        using var ownership = _engine.EnterHostCall();
        using var realmScope = EnterRealm();
        GlobalValueRegistration.RegisterDelegate(_engine, _shadowRealm.GlobalObject, name, value);
        return this;
    }

    /// <summary>
    /// Registers a string value as variable on this shadow realm's global object.
    /// </summary>
    public ShadowRealm SetValue(string name, string? value)
    {
        return SetValue(name, value is null ? JsValue.Null : JsString.Create(value));
    }

    /// <summary>
    /// Registers a double value as variable on this shadow realm's global object.
    /// </summary>
    public ShadowRealm SetValue(string name, double value)
    {
        return SetValue(name, (JsValue) JsNumber.Create(value));
    }

    /// <summary>
    /// Registers an integer value as variable on this shadow realm's global object.
    /// </summary>
    public ShadowRealm SetValue(string name, int value)
    {
        return SetValue(name, (JsValue) JsNumber.Create(value));
    }

    /// <summary>
    /// Registers a boolean value as variable on this shadow realm's global object.
    /// </summary>
    public ShadowRealm SetValue(string name, bool value)
    {
        return SetValue(name, (JsValue) (value ? JsBoolean.True : JsBoolean.False));
    }

    /// <summary>
    /// Registers a native JS value as variable on this shadow realm's global object.
    /// </summary>
    public ShadowRealm SetValue(string name, JsValue value)
    {
        using var ownership = _engine.EnterHostCall();
        using var realmScope = EnterRealm();
        GlobalValueRegistration.Register(_shadowRealm.GlobalObject, name, value);
        return this;
    }

    /// <summary>
    /// Registers an object value as variable on this shadow realm's global object, creates an interop
    /// wrapper when needed.
    /// </summary>
    /// <remarks>
    /// This overload binds only where the argument's static type is <see cref="object"/> — a typed
    /// variable picks <see cref="SetValue{T}(string, T)"/>, whose type parameter carries
    /// <c>[DynamicallyAccessedMembers]</c> and therefore preserves what Jint reflects over. Here there is
    /// no type to annotate, which is the whole of the difference.
    /// </remarks>
    [RequiresUnreferencedCode(GlobalValueRegistration.RequiresUnreferencedCodeMessage)]
    public ShadowRealm SetValue(string name, object? obj)
    {
        using var ownership = _engine.EnterHostCall();
        using var realmScope = EnterRealm();
        GlobalValueRegistration.RegisterObject(_engine, _shadowRealm.GlobalObject, name, obj);
        return this;
    }

    /// <summary>
    /// Registers a CLR type as variable on this shadow realm's global object, creates an interop wrapper
    /// when needed.
    /// </summary>
    public ShadowRealm SetValue(string name, [DynamicallyAccessedMembers(InteropHelper.DefaultDynamicallyAccessedMemberTypes)] Type type)
    {
        using var ownership = _engine.EnterHostCall();
        using var realmScope = EnterRealm();
        GlobalValueRegistration.RegisterType(_engine, _shadowRealm.GlobalObject, name, type);
        return this;
    }

    /// <summary>
    /// Registers an object value as variable on this shadow realm's global object, creates an interop
    /// wrapper when needed.
    /// </summary>
    public ShadowRealm SetValue<[DynamicallyAccessedMembers(InteropHelper.DefaultDynamicallyAccessedMemberTypes)] T>(string name, T? obj)
    {
        using var ownership = _engine.EnterHostCall();
        using var realmScope = EnterRealm();
        GlobalValueRegistration.RegisterTyped(_engine, _shadowRealm.GlobalObject, name, obj);
        return this;
    }

    /// <summary>
    /// Registers an array as variable on this shadow realm's global object, creates an interop wrapper
    /// when needed. Behaves exactly like <see cref="SetValue{T}(string, T)"/>; it exists so that the
    /// annotation lands on the <em>element</em> type, for the reasons
    /// <see cref="Engine.SetValue{T}(string, T[])"/> spells out.
    /// </summary>
    public ShadowRealm SetValue<[DynamicallyAccessedMembers(InteropHelper.DefaultDynamicallyAccessedMemberTypes)] T>(string name, T[]? obj)
    {
        using var ownership = _engine.EnterHostCall();
        using var realmScope = EnterRealm();
        GlobalValueRegistration.RegisterArray(_engine, _shadowRealm.GlobalObject, name, obj);
        return this;
    }

    /// <summary>
    /// Makes this shadow realm the engine's running realm for the duration of the scope, so a value built
    /// inside it belongs to this realm rather than to whichever realm the host called from.
    /// </summary>
    /// <remarks>
    /// It is the execution context <see cref="ShadowRealmImportValue"/> already enters, used for the same
    /// reason: <c>Engine.Realm</c> is the running context's realm, and every interop construction reads it
    /// to pick a prototype — <see cref="JsValue.FromObject"/> through the <c>ObjectInstance</c> base
    /// constructor, <see cref="TypeReference.CreateTypeReference(Engine, Type)"/> through
    /// <c>TypeReferencePrototype</c>, and <c>DelegateWrapper</c> directly. Without it a wrapper installed on
    /// this realm's global object carried the principal realm's <c>Object.prototype</c>, and
    /// <c>instanceof Object</c> inside the realm answered false for it (sebastienros/jint#3325).
    /// </remarks>
    private RealmScope EnterRealm()
    {
        _engine.EnterExecutionContext(in _executionContext);
        return new RealmScope(_engine);
    }

    private readonly struct RealmScope(Engine engine) : IDisposable
    {
        public void Dispose() => engine.LeaveExecutionContext();
    }

    /// <summary>
    /// https://tc39.es/proposal-shadowrealm/#sec-performshadowrealmeval
    /// </summary>
    internal JsValue PerformShadowRealmEval(string sourceText, ParserOptions parserOptions, JintParser parser, Realm callerRealm)
    {
        var evalRealm = _shadowRealm;

        _engine._host.EnsureCanCompileStrings(callerRealm, evalRealm);

        Script script;
        try
        {
            script = parser.ParseScriptGuarded(callerRealm, sourceText, strict: _engine._isStrict);
        }
        catch (ParseErrorException e)
        {
            if (string.Equals(e.Error.Code, "InvalidLhsInAssignment", StringComparison.Ordinal))
            {
                Throw.ReferenceError(callerRealm, e.Description);
            }
            else
            {
                Throw.SyntaxError(callerRealm, e.Message);
            }

            return default;
        }

        return PerformShadowRealmEvalInternal(new Prepared<Script>(
            script,
            parserOptions,
            parsingConstraints: parser.Constraints), callerRealm);
    }

    internal JsValue PerformShadowRealmEval(in Prepared<Script> preparedScript, Realm callerRealm)
    {
        var evalRealm = _shadowRealm;

        _engine._host.EnsureCanCompileStrings(callerRealm, evalRealm);

        return PerformShadowRealmEvalInternal(in preparedScript, callerRealm);
    }

    internal JsValue PerformShadowRealmEvalInternal(in Prepared<Script> preparedScript, Realm callerRealm)
    {
        var evalRealm = _shadowRealm;

        var script = preparedScript.Program!;
        ref readonly var body = ref script.Body;
        if (body.Count == 0)
        {
            return Undefined;
        }

        var validator = new ShadowScriptValidator(callerRealm);
        validator.Visit(script);

        var strictEval = script.Strict;
        var runningContext = _engine.ExecutionContext;
        var lexEnv = JintEnvironment.NewDeclarativeEnvironment(_engine, evalRealm.GlobalEnv);
        Environment varEnv = evalRealm.GlobalEnv;

        if (strictEval)
        {
            varEnv = lexEnv;
        }

        // If runningContext is not already suspended, suspend runningContext.

        var parsingConstraints = _engine.CombineParsingConstraints(preparedScript.ParsingConstraints);
        var scriptRecord = new ScriptRecord(
            evalRealm,
            script,
            script.Location.SourceFile,
            parsingConstraints,
            preparedScript.ParserOptions);
        var evalContext = new ExecutionContext(
            scriptRecord,
            lexEnv,
            varEnv,
            null,
            evalRealm,
            null,
            parserOptions: preparedScript.ParserOptions,
            strict: strictEval);
        _engine.EnterExecutionContext(in evalContext);

        var outerAnnexBFunctions = _engine._annexBFunctionDeclarations;
        Completion result;
        try
        {
            _engine.EvalDeclarationInstantiation(script, script.GetHoistingScope(), varEnv, lexEnv, privateEnv: null, strictEval);

            // Joins the engine's context rather than substituting a fresh one. The old code did the
            // latter, with a TODO asking which was correct: a fresh context differed only in the
            // completion-observability flag, which the shadow script's own statement list sets on
            // entry and restores in a finally. The shadow realm itself arrives through the execution
            // context pushed above, which the evaluation context knows nothing about.
            result = new JintScript(script).Execute(_engine._evaluationContext);

            if (result.Type == CompletionType.Throw)
            {
                ThrowCrossRealmError(callerRealm, CopiedErrorMessage(result.GetValueOrDefault()));
            }
        }
        finally
        {
            _engine._annexBFunctionDeclarations = outerAnnexBFunctions;
            _engine.LeaveExecutionContext();
        }

        return GetWrappedValue(callerRealm, callerRealm, result.Value);
    }


    /// <summary>
    /// https://tc39.es/proposal-shadowrealm/#sec-getwrappedvalue
    /// </summary>
    private static JsValue GetWrappedValue(Realm throwerRealm, Realm callerRealm, JsValue value)
    {
        if (value is ObjectInstance oi)
        {
            if (!oi.HasCall)
            {
                ThrowCrossRealmError(throwerRealm, "Result is not callable");
            }

            return WrappedFunctionCreate(throwerRealm, callerRealm, oi);
        }

        return value;
    }

    /// <summary>
    /// https://tc39.es/proposal-shadowrealm/#sec-wrappedfunctioncreate
    /// </summary>
    private static WrappedFunction WrappedFunctionCreate(Realm throwerRealm, Realm callerRealm, ObjectInstance target)
    {
        var wrapped = new WrappedFunction(callerRealm.GlobalEnv._engine, callerRealm, target);
        string? failure = null;
        Exception? thrown = null;
        try
        {
            CopyNameAndLength(wrapped, target);
        }
        catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrown))
        {
            // Recorded, then thrown once the handler has returned: see WrappedFunction.Call for why a throw
            // from inside this catch is a native stack overflow waiting for a deep enough recursion.
            failure = thrown.Message;
        }

        if (failure is not null)
        {
            ThrowCrossRealmError(throwerRealm, failure);
        }

        return wrapped;
    }

    /// <summary>
    /// https://tc39.es/proposal-shadowrealm/#sec-copynameandlength
    /// </summary>
    private static void CopyNameAndLength(WrappedFunction f, ObjectInstance target, string? prefix = null, int argCount = 0)
    {
        var L = JsNumber.PositiveZero;
        var targetHasLength = target.HasOwnProperty("length");
        if (targetHasLength)
        {
            var targetLen = target.Get("length");
            if (targetLen is JsNumber number)
            {
                if (number.IsPositiveInfinity())
                {
                    L = number;
                }
                else if (number.IsNegativeInfinity())
                {
                    L = JsNumber.PositiveZero;
                }
                else
                {
                    var targetLenAsInt = TypeConverter.ToIntegerOrInfinity(targetLen);
                    L = JsNumber.Create(System.Math.Max(targetLenAsInt - argCount, 0));
                }
            }
        }

        f.SetFunctionLength(L);
        var targetName = target.Get(CommonProperties.Name);
        if (!targetName.IsString())
        {
            targetName = JsString.Empty;
        }

        f.SetFunctionName(targetName, prefix);
    }

    /// <summary>
    /// https://tc39.es/proposal-shadowrealm/#sec-shadowrealmimportvalue
    /// </summary>
    internal JsValue ShadowRealmImportValue(
        string specifierString,
        string exportNameString,
        Realm callerRealm)
    {
        var innerCapability = PromiseConstructor.NewPromiseCapability(_engine, callerRealm.Intrinsics.Promise);

        // var runningContext = _engine.ExecutionContext;
        // 4. If runningContext is not already suspended, suspend runningContext.

        _engine.EnterExecutionContext(in _executionContext);
        try
        {
            var moduleRequest = new ModuleRequest(specifierString, []);
            _engine._host.LoadImportedModule(null, moduleRequest, new DynamicImportPayload(_engine, moduleRequest, innerCapability));
        }
        finally
        {
            // module resolution failures throw ModuleResolutionException (not JavaScriptException);
            // the entered frame must not leak — the execution-context depth gates the
            // host-boundary constraint checks
            _engine.LeaveExecutionContext();
        }

        var onFulfilled = new StepsFunction(_engine, callerRealm, exportNameString);
        var onRejected = new ImportValueErrorFunction(_engine, callerRealm);
        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, callerRealm.Intrinsics.Promise);
        var value = PromiseOperations.PerformPromiseThen(_engine, (JsPromise) innerCapability.PromiseInstance, onFulfilled, onRejected, promiseCapability);

        return value;
    }

    /// <summary>
    /// https://tc39.es/proposal-shadowrealm/#sec-import-value-error-functions — copies a failed import into a
    /// <c>TypeError</c> of the realm that asked for it.
    /// </summary>
    /// <remarks>
    /// This used to be <c>%ThrowTypeError%</c>, which runs nothing either but says only what it says about
    /// <c>arguments.callee</c> in strict code — that 'caller', 'callee' and 'arguments' may not be accessed —
    /// so a module that failed to evaluate was reported as a property access it never made.
    /// </remarks>
    private sealed class ImportValueErrorFunction : Function.Function
    {
        public ImportValueErrorFunction(Engine engine, Realm callerRealm) : base(engine, callerRealm, JsString.Empty)
        {
            SetFunctionLength(JsNumber.PositiveOne);
        }

        protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
        {
            ThrowCrossRealmError(_realm, CopiedErrorMessage(arguments.At(0)));
            return Undefined;
        }
    }

    private sealed class StepsFunction : Function.Function
    {
        private readonly string _exportNameString;

        public StepsFunction(Engine engine, Realm realm, string exportNameString) : base(engine, realm, JsString.Empty)
        {
            _exportNameString = exportNameString;
            SetFunctionLength(JsNumber.PositiveOne);
        }

        protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
        {
            var exports = (ModuleNamespace) arguments.At(0);
            var f = this;
            var s = _exportNameString;
            var hasOwn = exports.HasOwnProperty(s);
            if (!hasOwn)
            {
                Throw.TypeError(_realm, $"export name {s} missing");
            }

            var value = exports.Get(s);
            var realm = f._realm;
            return GetWrappedValue(_engine.Realm, realm, value);
        }
    }

    private static ShadowRealm ValidateShadowRealmObject(Realm callerRealm, JsValue thisObj)
    {
        var instance = thisObj as ShadowRealm;
        if (instance is null)
        {
            Throw.TypeError(callerRealm, "object must be a ShadowRealm");
        }

        return instance;
    }

    private const string CrossRealmErrorPrefix = "Cross-Realm Error: ";

    /// <summary>
    /// Throws the TypeError https://tc39.es/proposal-shadowrealm/#sec-create-type-error-copy creates in
    /// <paramref name="callerRealm"/>. Its message is left to the host, so it carries the message of the error
    /// that crossed, marked once as a crossing.
    /// </summary>
    /// <remarks>
    /// Marked <em>once</em>: a message that already carries the mark is reused as it is, because a failure that
    /// crosses a chain of wrapped functions is copied at every hop, and a mark added per hop made a chain
    /// <c>n</c> hops deep build <c>n</c> ever-longer strings — quadratic in the depth of a chain script builds
    /// in a loop — to say nothing the first mark had not.
    /// </remarks>
    [DoesNotReturn]
    private static void ThrowCrossRealmError(Realm callerRealm, string message)
    {
        Throw.TypeError(callerRealm, message.StartsWith(CrossRealmErrorPrefix, StringComparison.Ordinal) ? message : CrossRealmErrorPrefix + message);
    }

    private const string NotAnErrorMessage = "an object that is not an Error was thrown";

    /// <summary>
    /// What the copy https://tc39.es/proposal-shadowrealm/#sec-create-type-error-copy makes of
    /// <paramref name="originalError"/> says about it, read without running any script — which the operation
    /// requires in so many words: it "must not cause any ECMAScript code execution".
    /// </summary>
    /// <remarks>
    /// <para>
    /// A primitive is its own string form, which calls nothing; a symbol, which <c>ToString</c> refuses, is
    /// written as its descriptive string. An object carrying <c>[[ErrorData]]</c> is the line
    /// <c>Error.prototype.toString</c> would write, from <see cref="ValueSlotReader.ErrorText"/>: its
    /// <c>name</c> and <c>message</c> where each is a data property holding a string, never through an
    /// accessor. Any other object — a proxy included, whatever it stands for — is described by kind alone,
    /// because everything that would say more about it (<c>toString</c>, <c>@@toPrimitive</c>, a trap) is
    /// script. This was <c>ToString</c> of the thrown value, which ran all of those, and when one of them
    /// threw, its exception — an object of the shadow realm — reached the caller in place of the copy.
    /// </para>
    /// <para>
    /// An error that is itself a copy, from a shadow realm nested inside this one, is described by its message
    /// alone, which already says it crossed: prefixed with its <c>TypeError</c> name, it would be marked again
    /// by <see cref="ThrowCrossRealmError"/> at every realm on the way out.
    /// </para>
    /// </remarks>
    private static string CopiedErrorMessage(JsValue originalError)
    {
        if (originalError is not ObjectInstance obj)
        {
            return originalError.IsSymbol() ? originalError.ToString() : TypeConverter.ToString(originalError);
        }

        if (obj is not (JsError or IErrorData))
        {
            return NotAnErrorMessage;
        }

        ValueSlotReader.ErrorText(obj, out var name, out var message);
        return message.StartsWith(CrossRealmErrorPrefix, StringComparison.Ordinal)
            ? message
            : ValueSlotReader.ErrorLine(name, message);
    }

    private sealed class WrappedFunction : Function.Function
    {
        private readonly ObjectInstance _wrappedTargetFunction;

        public WrappedFunction(
            Engine engine,
            Realm callerRealm,
            ObjectInstance wrappedTargetFunction) : base(engine, callerRealm, null)
        {
            _wrappedTargetFunction = wrappedTargetFunction;
            _prototype = callerRealm.Intrinsics.Function.PrototypeObject;
        }

        /// <summary>
        /// https://tc39.es/proposal-shadowrealm/#sec-wrapped-function-exotic-objects-call-thisargument-argumentslist
        /// </summary>
        protected internal override JsValue Call(JsValue thisArgument, JsCallArguments arguments)
        {
            var target = _wrappedTargetFunction;
            var targetRealm = GetFunctionRealm(target);
            var callerRealm = GetFunctionRealm(this);

            var wrappedArgs = new JsValue[arguments.Length];
            for (var i = 0; i < arguments.Length; i++)
            {
                wrappedArgs[i] = GetWrappedValue(callerRealm, targetRealm, arguments[i]);
            }

            var wrappedThisArgument = GetWrappedValue(callerRealm, targetRealm, thisArgument);

            JsValue result;
            string? failure = null;
            Exception? thrown = null;
            try
            {
                result = _engine.Call((ICallable) target, wrappedThisArgument, wrappedArgs, expression: null);
            }
            catch (Exception ex) when (ThrowCompletion.Is(ex, ref thrown))
            {
                // The copy is thrown after the handler has returned, never from inside it. A throw from a
                // catch block is dispatched on top of the one being handled, whose frames — everything from
                // here down to where it was raised — stay on the native stack until the handler returns. So a
                // failure crossing a chain of wrapped functions nested one exception dispatch per hop, which
                // no stack probe sees: a chain script builds by passing a function back and forth across the
                // boundary a few hundred times turned the guard's catchable RangeError at its bottom into a
                // native stack overflow on the way back up. Thrown below, the frames it handled are gone first.
                result = Undefined;
                failure = thrown.Message;
            }

            if (failure is not null)
            {
                ThrowCrossRealmError(_realm, failure);
            }

            return GetWrappedValue(callerRealm, callerRealm, result);
        }

        public override string ToString() => _wrappedTargetFunction.ToString();
    }

    /// <summary>
    /// https://tc39.es/proposal-shadowrealm/#sec-performshadowrealmeval
    ///
    /// If body Contains NewTarget is true, throw a SyntaxError exception.
    /// If body Contains SuperProperty is true, throw a SyntaxError exception.
    /// If body Contains SuperCall is true, throw a SyntaxError exception.
    ///
    /// Mirrors the static semantics Contains (https://tc39.es/ecma262/#sec-static-semantics-contains):
    /// the search must not descend into nested function bodies or class element values, where
    /// super/new.target are legal, only into arrow functions (transparent for super/new.target),
    /// class heritage expressions, decorators and computed property names.
    /// </summary>
    private sealed class ShadowScriptValidator : AstVisitor
    {
        private readonly Realm _realm;

        public ShadowScriptValidator(Realm realm)
        {
            _realm = realm;
        }

        protected override object VisitSuper(Super super)
        {
            Throw.SyntaxError(_realm, "'super' keyword unexpected here");
            return super;
        }

        protected override object VisitMetaProperty(MetaProperty metaProperty)
        {
            // new.target; import.meta cannot occur in a script
            if (string.Equals(metaProperty.Meta.Name, "new", StringComparison.Ordinal))
            {
                Throw.SyntaxError(_realm, "new.target expression is not allowed here");
            }
            return metaProperty;
        }

        protected override object VisitFunctionDeclaration(FunctionDeclaration node) => node;

        protected override object VisitFunctionExpression(FunctionExpression node) => node;

        protected override object VisitMethodDefinition(MethodDefinition node) => VisitClassProperty(node, node.Decorators);

        protected override object VisitPropertyDefinition(PropertyDefinition node) => VisitClassProperty(node, node.Decorators);

        protected override object VisitAccessorProperty(AccessorProperty node) => VisitClassProperty(node, node.Decorators);

        protected override object VisitStaticBlock(StaticBlock node) => node;

        private ClassProperty VisitClassProperty(ClassProperty node, in NodeList<Decorator> decorators)
        {
            // decorators and a computed property name evaluate in the scope enclosing the class;
            // the value (method body or field initializer) has its own home object
            foreach (var decorator in decorators)
            {
                Visit(decorator);
            }

            if (node.Computed)
            {
                Visit(node.Key);
            }

            return node;
        }
    }
}
