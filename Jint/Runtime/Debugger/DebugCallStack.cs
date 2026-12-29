using System.Collections;
using Jint.Native;
using Jint.Runtime.CallStack;

namespace Jint.Runtime.Debugger;

public sealed class DebugCallStack : IReadOnlyList<CallFrame>
{
    private readonly List<CallFrame> _stack;

    internal DebugCallStack(Engine engine, SourceLocation location, JintCallStack callStack, JsValue? returnValue, long generation)
    {
        _stack = new List<CallFrame>(callStack.Count + 1);
        var position = location.Start;
        var executionContext = new CallStackExecutionContext(engine.ExecutionContext);
        foreach (var element in callStack.Stack)
        {
            _stack.Add(new CallFrame(element, in executionContext, in location, position, returnValue, _stack.Count, generation));
            location = element.Location;
            position = element.Position;
            returnValue = null;
            executionContext = element.CallingExecutionContext;
        }
        // Add root location
        _stack.Add(new CallFrame(null, in executionContext, in location, position, returnValue: null, _stack.Count, generation));
    }

    public CallFrame this[int index] => _stack[index];

    public int Count => _stack.Count;

    public IEnumerator<CallFrame> GetEnumerator()
    {
        return _stack.GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }
}
