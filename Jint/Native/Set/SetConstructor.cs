using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.Set;

[JsObject(UseShape = true)]
public sealed partial class SetConstructor : Constructor
{
    private static readonly JsString _functionName = new("Set");

    internal SetConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype)
        : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new SetPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(0, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    internal SetPrototype PrototypeObject { get; }

    protected override void Initialize() => CreateSymbols_Generated();

    public JsSet Construct() => ConstructSet(this);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-set-iterable
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var set = ConstructSet(newTarget);

        if (arguments.Length > 0 && !arguments[0].IsNullOrUndefined())
        {
            var adderValue = set.Get("add");
            var adder = adderValue as ICallable;
            if (adder is null)
            {
                Throw.TypeError(_engine.Realm, "add must be callable");
            }

            var iterable = arguments.At(0).GetIterator(_realm);

            Exception? interruption = null;
            try
            {
                var args = new JsValue[1];
                var iterations = 0;
                while (iterable.TryIteratorStepValue(out var nextValue))
                {
                    // Check constraints periodically so a huge (or native-backed) iterable cannot run uninterrupted.
                    if (++iterations % Engine.ConstraintCheckInterval == 0)
                    {
                        _engine.Constraints.Check();
                    }

                    args[0] = nextValue;
                    adder.Call(set, args);
                    _engine.CheckAmortizedConstraintsAfterNativeStep();
                }
            }
            catch (Exception e) when (Interruption.Note(e, out interruption))
            {
                throw;
            }
            finally
            {
                // Step 8.d closes for the adder's own abrupt completion (step 8.c); step 8.a's does
                // not, and [[Done]] is what tells the two apart on every iteration, not just the first.
                iterable.CloseIfNotDone(CompletionType.Throw, interruption);
            }
        }

        return set;
    }

    private JsSet ConstructSet(JsValue newTarget)
    {
        if (newTarget.IsUndefined())
        {
            Throw.TypeError(_engine.Realm, $"Constructor {GetOwnFunctionNameForMessage()} requires 'new'");
        }

        if (ReferenceEquals(newTarget, this))
        {
            return new JsSet(_engine)
            {
                _prototype = PrototypeObject
            };
        }

        var set = OrdinaryCreateFromConstructor(
            newTarget,
            static intrinsics => intrinsics.Set.PrototypeObject,
            static (Engine engine, Realm _, object? _) => new JsSet(engine));
        return set;
    }

    [JsSymbolAccessor("Species")]
    private static JsValue Species(JsValue thisObject)
    {
        return thisObject;
    }
}
