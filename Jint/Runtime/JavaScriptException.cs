using System.Runtime.CompilerServices;
using System.Text;
using Jint.Native;
using Jint.Native.Error;
using Jint.Native.Object;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Descriptors.Specialized;

namespace Jint.Runtime;

public class JavaScriptException : JintException
{
    /// <summary>
    /// The CLR message for a thrown value, read once per exception and handed to the wrapper. Reading an object's
    /// <c>message</c> can run script (a getter, a proxy <c>get</c> trap, a <c>toString</c>). If that script throws,
    /// the message falls back to empty: the exception must keep carrying the value that was thrown, not whatever
    /// the getter threw while the CLR message was being built (#4186).
    /// </summary>
    private static string? GetMessage(JsValue? error)
    {
        string? ret = null;
        if (error is ObjectInstance oi)
        {
            try
            {
                ret = oi.Get(CommonProperties.Message).ToString();
            }
            catch (JavaScriptException)
            {
                ret = "";
            }
        }
        else if (error is not null)
        {
            ret = error.IsSymbol() ? error.ToString() : TypeConverter.ToString(error);
        }

        return ret;
    }

    private readonly JavaScriptErrorWrapperException _jsErrorException;

    public string? JavaScriptStackTrace => _jsErrorException.StackTrace;
    public ref readonly SourceLocation Location => ref _jsErrorException.Location;
    public JsValue Error => _jsErrorException.Error;

    internal JavaScriptException(ErrorConstructor errorConstructor)
        : base("", new JavaScriptErrorWrapperException(errorConstructor.Construct(), ""))
    {
        _jsErrorException = (JavaScriptErrorWrapperException) InnerException!;
    }

    public JavaScriptException(ErrorConstructor errorConstructor, string? message = null)
        : base(message, new JavaScriptErrorWrapperException(errorConstructor.Construct(message), message))
    {
        _jsErrorException = (JavaScriptErrorWrapperException) InnerException!;

        // A frameless built-in must not be able to raise a JavaScript error: the error's stack would
        // be missing the built-in's own frame, which user code can read.
        Native.Function.LeafCallGuard.AssertNotInLeafCall("JavaScript error construction");
    }

    /// <summary>
    /// Creates an exception carrying a JavaScript error that stands in for <paramref name="clrException"/>.
    /// Throw this from host code — a <see cref="Jint.Runtime.Interop.ClrFunction"/> delegate, a module export —
    /// to raise an error the script can catch while the originating CLR exception still reaches the host, read
    /// there with <see cref="JintException.TryGetClrException"/>. A null <paramref name="message"/> takes the
    /// exception's own message.
    /// <para>
    /// Prefer this over projecting the exception into the script
    /// (<c>new JavaScriptException(JsValue.FromObject(engine, ex))</c>). That value is not an <c>Error</c> — it
    /// has no <c>stack</c> and fails <c>instanceof Error</c> — and it hands the running script the exception's
    /// members, including its .NET stack trace and its inner exceptions.
    /// </para>
    /// </summary>
    public JavaScriptException(ErrorConstructor errorConstructor, string? message, Exception clrException)
        : this(errorConstructor, ResolveClrMessage(message, clrException))
    {
        if (Error is ErrorInstance errorInstance)
        {
            errorInstance.SetClrException(clrException);
        }
    }

    private static string? ResolveClrMessage(string? message, Exception clrException)
    {
        if (clrException is null)
        {
            Throw.ArgumentNullException(nameof(clrException));
        }

        return message ?? clrException.Message;
    }

    public JavaScriptException(JsValue error)
        : this(error, GetMessage(error))
    {
    }

    private JavaScriptException(JsValue error, string? message)
        : base(message, new JavaScriptErrorWrapperException(error, message, GetChainedClrException(error)))
    {
        _jsErrorException = (JavaScriptErrorWrapperException) InnerException!;
    }

    /// <summary>
    /// The CLR exception to hang under the wrapper, or null when the error carries none or the engine was not
    /// asked to chain it. Read off the error <em>value</em> here rather than carried on the exception instance,
    /// because this constructor is what every reconstruction of a thrown error passes through — the interpreter
    /// keeps only the error value across a throw completion, and the exception the host finally catches is built
    /// here. Reading it here is therefore what makes the chain appear at all of those sites rather than only
    /// where the error was originally built.
    /// </summary>
    private static Exception? GetChainedClrException(JsValue? error)
    {
        return error is ErrorInstance { ClrException: { } clrException } errorInstance
               && errorInstance.Engine.Options.Interop.ChainClrExceptionAsInnerException
            ? clrException
            : null;
    }

    /// <summary>
    /// The JavaScript error and its JavaScript stack, as a script author would read it.
    /// <para>
    /// Deliberately never the CLR side of the story: a chained CLR exception
    /// (<see cref="Options.InteropOptions.ChainClrExceptionAsInnerException"/>) is rendered by
    /// <see cref="object.ToString"/> on this exception, which is the host-facing string form, and is reachable
    /// through <see cref="Exception.InnerException"/> and <see cref="JintException.TryGetClrException"/>. This
    /// accessor renders the same thing whether that option is on or off.
    /// </para>
    /// </summary>
    public string GetJavaScriptErrorString() => _jsErrorException.Render(includeChainedClrException: false);

    /// <summary>
    /// Returns this exception as the base exception.
    /// The inner exception is a private implementation detail and should not be exposed.
    /// </summary>
    public override Exception GetBaseException() => this;

    public JavaScriptException SetJavaScriptCallstack(Engine engine, in SourceLocation location, bool overwriteExisting = false)
    {
        _jsErrorException.SetCallstack(engine, in location, overwriteExisting);
        return this;
    }

    public JavaScriptException SetJavaScriptLocation(in SourceLocation location)
    {
        _jsErrorException.SetLocation(in location);
        return this;
    }

    private sealed class JavaScriptErrorWrapperException : JintException
    {
        private string? _callStack;
        private SourceLocation _location;

        internal JavaScriptErrorWrapperException(JsValue error, string? message = null, Exception? clrException = null)
            : base(message ?? GetMessage(error), clrException)
        {
            Error = error;
        }

        public JsValue Error { get; }

        public ref readonly SourceLocation Location => ref _location;

        internal void SetLocation(in SourceLocation location)
        {
            _location = location;
        }

        internal void SetCallstack(Engine engine, in SourceLocation location, bool overwriteExisting)
        {
            _location = location;

            var errObj = Error.IsObject() ? Error.AsObject() : null;
            if (errObj is null)
            {
                _callStack = engine.CallStack.BuildCallStackString(engine, location);
                return;
            }

            if (!overwriteExisting && ExistingStack(errObj) is { } existingStack)
            {
                _callStack = existingStack;
                return;
            }

            // The built stack is the host's (JavaScriptStackTrace, GetJavaScriptErrorString), and a thrown object
            // is left exactly as it was thrown: a property defined here would be an own key the script never
            // added, written even into a frozen object (issue #4430). An error keeps it in its [[ErrorData]],
            // where %Error.prototype%'s "stack" accessor reads it and its setter can still replace it; any other
            // object keeps it in the engine's weak table, so each function body the throw leaves (a new
            // exception every time) reports the frames from where it was thrown, not only the outermost one.
            if (errObj is JsError jsError)
            {
                // An error whose "stack" does not read as a string (Error.prototype.stack deleted, an own
                // non-string "stack", a prototype without the accessor) still has the one recorded where it was
                // thrown; rebuilding it at each later boundary would see fewer frames every time.
                if (!overwriteExisting && jsError._stack is JsString recordedErrorStack)
                {
                    _callStack = recordedErrorStack.ToString();
                    return;
                }

                _callStack = engine.CallStack.BuildCallStackString(engine, location);
                jsError._stack = JsString.Create(_callStack);
                jsError._stackCapture = null;
                return;
            }

            var recorded = engine._thrownObjectStacks ??= new ConditionalWeakTable<ObjectInstance, string>();
            if (!overwriteExisting && recorded.TryGetValue(errObj, out var recordedStack))
            {
                _callStack = recordedStack;
                return;
            }

            _callStack = engine.CallStack.BuildCallStackString(engine, location);
            recorded.Remove(errObj);
            recorded.Add(errObj, _callStack);
        }

        /// <summary>
        /// The stack a thrown object already carries, read without running any script, or <see langword="null"/>
        /// when it carries none that reads as a string.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A throw performs no operation on its value (https://tc39.es/ecma262/#sec-throw-statement-runtime-semantics-evaluation),
        /// and this runs at every function, generator, <c>eval</c> and <c>await</c> boundary the throw leaves: a
        /// <c>[[HasProperty]]</c> or <c>[[Get]]</c> here is a proxy trap or a getter the script can count, and one
        /// that throws replaces the value being thrown (issue #4813). So the prototype chain is walked by
        /// descriptors alone, and a string in a data property is the stack: own or inherited, the one the
        /// <c>stack</c> setter leaves on an error, or a <c>DOMException</c>'s, which renders on first read.
        /// </para>
        /// <para>
        /// Where only a call could say — an accessor, or a proxy on the walk — an error answers from its
        /// <c>[[ErrorData]]</c>, which is what the engine's own <c>stack</c> accessor returns and keeps the stack
        /// from where it was constructed; anything else has none, as that accessor answers for it (an
        /// <c>Object.create(Error.prototype)</c> such as WPT idlharness's <c>IdlHarnessError</c>). Absent, or not
        /// a string, is none as well.
        /// </para>
        /// </remarks>
        private static string? ExistingStack(ObjectInstance thrown)
        {
            var descriptor = FindOnPrototypeChain(thrown, CommonProperties.Stack);

            // A member of a wrapped CLR object is the host's own code, not script.
            if (descriptor is ReflectionDescriptor clrMember)
            {
                return clrMember.Value is JsString clrStack ? clrStack.ToString() : null;
            }

            if (descriptor is not null && !descriptor.IsAccessorDescriptor())
            {
                return descriptor.Value is JsString ownStack ? ownStack.ToString() : null;
            }

            return thrown is JsError error && error.StackFromErrorData() is JsString recorded
                ? recorded.ToString()
                : null;
        }

        private const int MaxPrototypeHops = 32;

        /// <summary>
        /// The own property <c>[[Get]]</c> would read <paramref name="key"/> from, the first one up
        /// <paramref name="obj"/>'s prototype chain, found by descriptor lookups alone.
        /// <see cref="PropertyDescriptor.Undefined"/> when the chain ends without one; <see langword="null"/>
        /// when the walk meets a proxy, whose every step is a trap, or climbs past <see cref="MaxPrototypeHops"/>.
        /// </summary>
        private static PropertyDescriptor? FindOnPrototypeChain(ObjectInstance obj, JsValue key)
        {
            ObjectInstance? current = obj;
            for (var hops = 0; current is not null && hops < MaxPrototypeHops; hops++)
            {
                if (current is JsProxy)
                {
                    return null;
                }

                var descriptor = current.GetOwnProperty(key);
                if (!ReferenceEquals(descriptor, PropertyDescriptor.Undefined))
                {
                    return descriptor;
                }

                current = current.Prototype;
            }

            return current is null ? PropertyDescriptor.Undefined : null;
        }

        /// <summary>
        /// Returns the call stack of the JavaScript exception.
        /// </summary>
        public override string? StackTrace
        {
            get
            {
                if (_callStack is not null)
                {
                    return _callStack;
                }

                if (Error is not ObjectInstance oi)
                {
                    return null;
                }

                var callstack = oi.Get(CommonProperties.Stack, Error);

                return callstack.IsUndefined()
                    ? null
                    : callstack.AsString();
            }
        }

        public override string ToString() => Render(includeChainedClrException: true);

        /// <summary>
        /// <paramref name="includeChainedClrException"/> is false for
        /// <see cref="JavaScriptException.GetJavaScriptErrorString"/>, which promises the JavaScript error and
        /// nothing else; the string form of the exception itself keeps the chain.
        /// </summary>
        internal string Render(bool includeChainedClrException)
        {
            var sb = new ValueStringBuilder();

            sb.Append("Error");
            var message = Message;
            if (!string.IsNullOrEmpty(message))
            {
                sb.Append(": ");
                sb.Append(message);
            }

            // Exception.ToString() renders an inner exception between the message and the frames. This override
            // replaces that rendering wholesale, so a chained CLR exception has to be spelled out here or it
            // would be reachable through InnerException and yet invisible in every log line.
            if (includeChainedClrException && InnerException is { } innerException)
            {
                sb.Append(" ---> ");
                sb.Append(innerException.ToString());
                sb.Append(Environment.NewLine);
                sb.Append("   --- End of inner exception stack trace ---");
            }

            var stackTrace = StackTrace;
            if (stackTrace != null)
            {
                sb.Append(Environment.NewLine);
                sb.Append(stackTrace);
            }

            return sb.ToString();
        }
    }
}
