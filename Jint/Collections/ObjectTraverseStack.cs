using Jint.Native;
using Jint.Pooling;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Collections;


/// <summary>
/// Cache reusable <see cref="Reference" /> instances as we allocate them a lot.
/// </summary>
internal sealed class ObjectTraverseStackPool
{
    private const int PoolSize = 10;
    private readonly ObjectPool<ObjectTraverseStack> _pool;

    public ObjectTraverseStackPool()
    {
        _pool = new ObjectPool<ObjectTraverseStack>(Factory, PoolSize);
    }

    /// <summary>
    /// How many instances the pool is holding right now, for
    /// <see cref="Engine.DiagnosticOperations.GetMemoryReport(int)"/>; at most <see cref="PoolSize"/>.
    /// </summary>
    internal int PooledCount => _pool.PooledCount;

    private static ObjectTraverseStack Factory()
    {
        return new ObjectTraverseStack(null!);
    }

    public ObjectTraverseStack Rent(Engine engine)
    {
        var stack = _pool.Allocate();
        stack.Reset(engine);
        return stack;
    }

    public void Return(ObjectTraverseStack? reference)
    {
        if (reference == null)
        {
            return;
        }
        _pool.Free(reference);
    }
}

/// <summary>
/// Helps traversing objects and checks for cyclic references.
/// </summary>
internal sealed class ObjectTraverseStack
{
    private Engine _engine;
    private readonly Realm? _realm;
    private readonly Stack<object> _stack = new();

    /// <param name="engine">The engine of the objects.</param>
    /// <param name="realm">The realm of the error for a cycle, or <see langword="null"/> for the running one.</param>
    public ObjectTraverseStack(Engine engine, Realm? realm = null)
    {
        _engine = engine;
        _realm = realm;
    }

    public bool TryEnter(JsValue value)
    {
        if (value is null)
        {
            Throw.ArgumentNullException(nameof(value));
        }

        if (value is ObjectWrapper wrapper ? ContainsTarget(wrapper.Target) : _stack.Contains(value))
        {
            return false;
        }

        _stack.Push(value);

        return true;
    }

    /// <summary>
    /// Whether a wrapper of <paramref name="target"/> was entered. A property can give a new wrapper of one host object at each
    /// read, so the targets are compared, and by reference: two objects that the <c>Equals</c> of their class takes for equal,
    /// as entities with the same id, are still two objects. Only a value type is compared by its value, as each read gives a
    /// new copy of it, so one that contains itself would never be found by reference.
    /// </summary>
    private bool ContainsTarget(object target)
    {
        foreach (var entered in _stack)
        {
            if (entered is ObjectWrapper wrapper
                && (ReferenceEquals(wrapper.Target, target) || (target is ValueType && target.Equals(wrapper.Target))))
            {
                return true;
            }
        }

        return false;
    }

    public void Enter(JsValue value)
    {
        if (!TryEnter(value))
        {
            Throw.TypeError(_realm ?? _engine.Realm, "Cyclic reference detected.");
        }
    }

    public void Exit()
    {
        _stack.Pop();
    }

    public void Reset(Engine engine)
    {
        _stack.Clear();
        _engine = engine;
    }
}
