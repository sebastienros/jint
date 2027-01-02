using System.Collections;
using Jint.Native;
using Jint.Runtime.CallStack;

namespace Jint.Runtime.Debugger;

public sealed class DebugCallStack : IReadOnlyList<CallFrame>
{
    private readonly List<CallFrame> _stack;

    internal DebugCallStack(Engine engine, SourceLocation location, JintCallStack callStack, JsValue? returnValue, long generation)
    {
        var frames = callStack.CollectFrames(engine.ExecutionContexts);
        _stack = new List<CallFrame>(frames.Count + 1);
        var position = location.Start;
        var executionContext = new CallStackExecutionContext(engine.ExecutionContext);
        foreach (var (element, calledFrom) in frames)
        {
            _stack.Add(new CallFrame(element, in executionContext, in location, position, returnValue, _stack.Count, generation));
            location = element.Location;
            position = element.Position;
            if (calledFrom >= 0 && engine.Debugger.TryGetLastStep(calledFrom, out var step))
            {
                // No call expression says where the caller is: a loop or a spread can have resumed the function, and a read
                // of a property or a conversion can have called it.
                location = step;
                position = step.Start;
            }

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
