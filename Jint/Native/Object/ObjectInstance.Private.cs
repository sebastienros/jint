using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Jint.Native.Function;
using Jint.Runtime;

namespace Jint.Native.Object;

public partial class ObjectInstance
{
    // [[PrivateElements]] is a packed array in the object's SymbolDictionary, so the reference does not cost 8 bytes on
    // every ObjectInstance. Elements are found by PrivateName identity, which is what the specification's
    // PrivateElementFind compares.

    /// <summary>
    /// https://tc39.es/ecma262/#sec-initializeinstanceelements
    /// </summary>
    internal void InitializeInstanceElements(ScriptFunction constructor)
    {
        var methods = constructor._privateMethods;
        if (methods is not null)
        {
            for (var i = 0; i < methods.Count; i++)
            {
                PrivateMethodOrAccessorAdd(methods[i]);
            }
        }

        var fields = constructor._fields;
        if (fields is not null)
        {
            for (var i = 0; i < fields.Count; i++)
            {
                DefineField(this, fields[i]);
            }
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-privatemethodoraccessoradd
    /// </summary>
    internal void PrivateMethodOrAccessorAdd(PrivateElement method)
    {
        // If the host is a web browser, then
        // Perform ? HostEnsureCanAddPrivateElement(O).

        if (!Extensible)
        {
            Throw.TypeError(_engine.Realm, "Object is not extensible");
        }

        var entry = PrivateElementFind(method.Key);
        if (entry is not null)
        {
            Throw.TypeError(_engine.Realm, "Already present");
        }

        AddPrivateElement(method);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-privatefieldadd
    /// </summary>
    private void PrivateFieldAdd(ClassFieldDefinition field, PrivateName property, JsValue value)
    {
        // If the host is a web browser, then
        // Perform ? HostEnsureCanAddPrivateElement(O).

        if (!Extensible)
        {
            ThrowFieldError(_engine, field, "Object is not extensible");
        }

        var entry = PrivateElementFind(property);
        if (entry is not null)
        {
            ThrowFieldError(_engine, field, "Already present");
        }

        AddPrivateElement(new PrivateElement { Key = property, Kind = PrivateElementKind.Field, Value = value });
    }

    /// <summary>
    /// Reports a field that cannot be defined where it is written. The node is set only here: by then the last node that
    /// ran can be one of the parent's constructor, or of a constructor that Jint synthesizes, which is in no file.
    /// </summary>
    [DoesNotReturn]
    private static void ThrowFieldError(Engine engine, ClassFieldDefinition field, string message)
    {
        if (field.Node is { } node)
        {
            engine._evaluationContext.PrepareFor(node);
        }

        Throw.TypeError(engine.Realm, message);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-privateget
    /// </summary>
    internal JsValue PrivateGet(PrivateName property)
    {
        var entry = PrivateElementFind(property);
        if (entry is null)
        {
            Throw.TypeError(_engine.Realm, $"Cannot read private member #{property} from an object whose class did not declare it");
        }

        if (entry.Kind is PrivateElementKind.Field or PrivateElementKind.Method)
        {
            return entry.Value ?? Undefined;
        }

        var getter = entry.Get;
        if (getter is null)
        {
            Throw.TypeError(_engine.Realm, $"'#{property}' was defined without a getter");
        }

        var callable = (ICallable) getter;
        return _engine.Call(callable, this, Arguments.Empty, null);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-privateset
    /// </summary>
    internal void PrivateSet(PrivateName property, JsValue value)
    {
        var entry = PrivateElementFind(property);
        if (entry is null)
        {
            Throw.TypeError(_engine.Realm, "Not found");
        }

        if (entry.Kind == PrivateElementKind.Field)
        {
            entry.Value = value;
        }
        else if (entry.Kind == PrivateElementKind.Method)
        {
            Throw.TypeError(_engine.Realm, "Cannot set method");
        }
        else
        {
            var setter = entry.Set;
            if (setter is null)
            {
                Throw.TypeError(_engine.Realm, $"'#{property}' was defined without a setter");
            }

            _engine.Call(setter, this, [value]);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-privateelementfind
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal PrivateElement? PrivateElementFind(PrivateName property)
    {
        var elements = _symbols?.PrivateElements;
        if (elements is not null)
        {
            for (var i = 0; i < elements.Length; i++)
            {
                var element = elements[i];
                if (element is null)
                {
                    break;
                }

                if (ReferenceEquals(element.Key, property))
                {
                    return element;
                }
            }
        }

        return null;
    }

    /// <summary>Appends to [[PrivateElements]]; the caller has checked the name is not already present.</summary>
    private void AddPrivateElement(PrivateElement element)
    {
        ref var elements = ref (_symbols ??= new SymbolDictionary()).PrivateElements;
        if (elements is null)
        {
            elements = [element, null!, null!, null!];
            return;
        }

        var count = 0;
        while (count < elements.Length && elements[count] is not null)
        {
            count++;
        }

        if (count == elements.Length)
        {
            System.Array.Resize(ref elements, count * 2);
        }

        elements[count] = element;
    }
}

internal sealed class ClassFieldDefinition
{
    public required JsValue Name { get; set; }
    public Function.Function? Initializer { get; set; }

    /// <summary>
    /// Where the field is: its initializer, or its key when it has none. Null for a definition that a suspended key left
    /// unfinished, and for one that only runs what decorators added.
    /// </summary>
    public Expression? Node { get; init; }

    /// <summary>
    /// The name <see cref="ObjectInstance.DefineField"/> gives the function its initializer answers, or <c>null</c> when it
    /// gives none. It is decided once, from the syntax, when the class is defined: ClassFieldDefinitionEvaluation applies
    /// NamedEvaluation "If IsAnonymousFunctionDefinition(AssignmentExpression) is true"
    /// (https://tc39.es/ecma262/#sec-isanonymousfunctiondefinition), and a function that an <c>eval</c>, a comma or a call
    /// produced is not one, however anonymous it is. Deciding at each construction, from the value, would name it.
    /// </summary>
    public JsValue? InitializerFunctionName { get; set; }
}

internal sealed class ClassStaticBlockDefinition
{
    public required Function.Function BodyFunction { get; set; }
}

internal sealed class PrivateElement
{
    public required PrivateName Key { get; set; }
    public PrivateElementKind Kind { get; set; }
    public JsValue? Value { get; set; }
    public JsValue? Get { get; set; }
    public JsValue? Set { get; set; }
}

internal enum PrivateElementKind
{
    Field,
    Method,
    Accessor
}
