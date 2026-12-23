using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime.Descriptors;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter.Expressions;

internal sealed class JintTaggedTemplateExpression : JintExpression
{
    internal static readonly JsString PropertyRaw = new JsString("raw");

    private readonly JintExpression _tagIdentifier;
    private readonly JintTemplateLiteralExpression _quasi;
    private readonly bool _isTailPosition;

    public JintTaggedTemplateExpression(TaggedTemplateExpression expression) : base(expression)
    {
        _tagIdentifier = Build(expression.Tag);
        (_tagIdentifier as JintMemberExpression)?.HandsOnBaseAsReceiver();
        _quasi = new JintTemplateLiteralExpression(expression.Quasi);
        _isTailPosition = ReferenceEquals(expression.UserData, TailCallMarker.Instance);
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        var engine = context.Engine;
        var suspendable = engine.ExecutionContext.Suspendable;
        ref readonly var expressions = ref _quasi._expressions;

        // null for a tag that is not callable, which is an error only after the substitutions
        ICallable? tagger;
        JsValue thisObject;
        JsValue[] args;
        int startIndex;

        if (suspendable is { IsResuming: true }
            && suspendable.Data.TryGet(this, out TaggedTemplateSuspendData? suspendData))
        {
            tagger = suspendData!.Tagger;
            thisObject = suspendData.ThisObject;
            args = suspendData.Args;
            startIndex = suspendData.NextExpressionIndex;
        }
        else
        {
            var tagValue = _tagIdentifier.Evaluate(context);
            if (context.IsSuspended())
            {
                // _tagIdentifier (e.g. a member expression) suspended; that expression
                // owns its own resume handling. Don't proceed with sentinel data.
                return JsValue.Undefined;
            }

            tagger = engine.GetValue(tagValue) as ICallable;

            // https://tc39.es/ecma262/#sec-evaluatecall steps 1-2: property references call with
            // GetThisValue (the receiver, or [[ThisValue]] for super tags), environment references
            // with WithBaseObject (the binding object inside `with`, undefined otherwise).
            if (tagValue is Reference reference)
            {
                if (reference.IsPropertyReference)
                {
                    thisObject = reference.ThisValue;
                }
                else
                {
                    thisObject = reference.Base is Environment refEnv ? refEnv.WithBaseObject() : JsValue.Undefined;
                }

                // the reference is fully consumed; return it so each tagged call doesn't leak one pooled instance
                engine._referencePool.Return(reference);
            }
            else
            {
                thisObject = JsValue.Undefined;
            }

            args = engine._jsValueArrayPool.RentArray(expressions.Length + 1);
            args[0] = GetTemplateObject(context);
            startIndex = 0;
        }

        for (var i = startIndex; i < expressions.Length; ++i)
        {
            args[i + 1] = expressions[i].GetValue(context);

            // Without this break, side effects in interpolations after a suspended
            // one would continue to run during the suspended pass.
            if (context.IsSuspended())
            {
                if (suspendable is not null)
                {
                    var data = suspendable.Data.GetOrCreate<TaggedTemplateSuspendData>(this);
                    data.Tagger = tagger;
                    data.ThisObject = thisObject;
                    data.Args = args;
                    data.NextExpressionIndex = i;
                }
                return JsValue.Undefined;
            }
        }

        suspendable?.Data.Clear(this);

        // https://tc39.es/ecma262/#sec-evaluatecall steps 3-5: the arguments are evaluated before the check.
        if (tagger is null)
        {
            ThrowTagNotCallable(context, args);
        }

        if (ScriptFunction.CanPrepareTailCall(context, _isTailPosition)
            && tagger is ScriptFunction tailTarget)
        {
            return engine.RentTailCallRequest(
                tailTarget,
                thisObject,
                args,
                argumentsRented: true,
                _tagIdentifier);
        }

        try
        {
            return tagger.Call(thisObject, args);
        }
        finally
        {
            engine._jsValueArrayPool.ReturnArray(args);
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowTagNotCallable(EvaluationContext context, JsValue[] args)
    {
        context.Engine._jsValueArrayPool.ReturnArray(args);

        // the last substitution left its own node here
        context.LastSyntaxElement = _expression;
        Throw.TypeError(context.Engine.Realm, "Argument must be callable");
    }

    /// <summary>
    /// https://www.ecma-international.org/ecma-262/6.0/#sec-gettemplateobject
    /// </summary>
    private JsArray GetTemplateObject(EvaluationContext context)
    {
        var realm = context.Engine.Realm;
        var templateRegistry = realm._templateMap ??= new ConditionalWeakTable<Node, WeakReference<JsArray>>();

        // The slot outlives the object it points at: the table is keyed on this parse node, so the entry
        // lives exactly as long as the site does, while the template object itself may be collected once
        // no script holds it any more. See Realm._templateMap for why both ends have to be weak.
        if (templateRegistry.TryGetValue(this._expression, out var slot) && slot.TryGetTarget(out var cached))
        {
            return cached;
        }

        ref readonly var elements = ref _quasi._templateLiteralExpression.Quasis;
        var count = (uint) elements.Count;

        var template = new JsArray(context.Engine, count, length: count);
        var rawObj = new JsArray(context.Engine, count, length: count);
        for (uint i = 0; i < elements.Count; ++i)
        {
            var templateElementValue = elements[(int) i].Value;
            template.SetIndexValue(i, templateElementValue.Cooked ?? JsValue.Undefined, updateLength: false);
            rawObj.SetIndexValue(i, templateElementValue.Raw, updateLength: false);
        }

        rawObj.SetIntegrityLevel(ObjectInstance.IntegrityLevel.Frozen);
        template.DefineOwnProperty(PropertyRaw, new PropertyDescriptor(rawObj, PropertyFlag.OnlyWritable));

        template.SetIntegrityLevel(ObjectInstance.IntegrityLevel.Frozen);

        if (slot is null)
        {
            // Add rather than a set: nothing between the lookup above and here can run script - building a
            // template object is a frozen array of literals and cannot reach a getter - so the site cannot
            // have acquired a slot in the meantime.
            templateRegistry.Add(_expression, new WeakReference<JsArray>(template));
        }
        else
        {
            // Rebuilt after the previous object was collected; reusing the slot spares a Remove/Add pair,
            // which matters because ConditionalWeakTable.AddOrUpdate is absent from netstandard2.0.
            slot.SetTarget(template);
        }

        return template;
    }
}
