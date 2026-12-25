using System.Xml;
using Jint;
using Jint.Constraints;
using Jint.Native;
using Jint.Runtime;

namespace Documentation.Samples.V4;

public static class SafetySamples
{
    public static Engine Limits()
    {
        #region docs:v4-limits

        var engine = new Engine(options =>
        {
            options.TimeoutInterval(TimeSpan.FromSeconds(2));
            options.MaxStatements(100_000);
            options.LimitMemory(16_000_000); // bytes
            options.LimitRecursion(64);
            options.MaxArraySize(100_000);
            options.RegexTimeoutInterval(TimeSpan.FromMilliseconds(250));
            options.Constraints.StackOverflowGuard = true;
        });

        #endregion

        return engine;
    }

    public static void Deadline(string script, IEnumerable<Order> rows, CancellationToken cancellationToken)
    {
        #region docs:v4-operation-deadline

        var deadline = new OperationDeadlineConstraint(); // one for each engine
        var engine = new Engine(options => options.Constraint(deadline));

        deadline.Begin(TimeSpan.FromSeconds(2), cancellationToken);
        try
        {
            engine.Execute(script);
            foreach (var row in rows)
            {
                engine.Invoke("render", row);
            }
        }
        finally
        {
            deadline.End();
        }

        #endregion
    }

    public static void ResetToken(CancellationToken firstToken, CancellationToken requestAborted)
    {
        #region docs:v4-cancellation-reset

        var engine = new Engine(options => options.CancellationToken(firstToken));

        // Before the next request
        engine.Constraints.Find<CancellationConstraint>()!.Reset(requestAborted);

        #endregion
    }

    public static Engine Custom()
    {
        #region docs:v4-custom-constraint-usage

        var engine = new Engine(options => options.Constraint(() => new HeapConstraint(500_000_000)));

        #endregion

        return engine;
    }

    #region docs:v4-untrusted

    public static string RunUntrusted(string source, CancellationToken requestAborted)
    {
        // Limits do not cover parsing.
        if (source.Length > 50_000)
        {
            throw new ArgumentException("The script is too long.", nameof(source));
        }

        var deadline = new OperationDeadlineConstraint();

        using var engine = new Engine(options =>
        {
            options.Strict();
            options.DisableStringCompilation(); // eval and new Function
            options.AgentCanSuspend = false; // Atomics.wait

            options.AllowClrWrite(false);
            options.Interop.ArrayConversion = ArrayConversionMode.Copy;

            options.TimeoutInterval(TimeSpan.FromSeconds(2));
            options.MaxStatements(50_000);
            options.LimitMemory(16_000_000);
            options.LimitRecursion(64);
            options.MaxArraySize(100_000);
            options.RegexTimeoutInterval(TimeSpan.FromMilliseconds(250));
            options.Constraints.StackOverflowGuard = true;
            options.Constraints.PromiseTimeout = TimeSpan.FromSeconds(2);
            options.CancellationToken(requestAborted);
            options.Constraint(deadline);
        });

        deadline.Begin(TimeSpan.FromSeconds(3), requestAborted);
        try
        {
            JsValue result = engine.Evaluate(source);

            // Accept only the type that you expect.
            return result.IsString() ? result.AsString() : "";
        }
        finally
        {
            deadline.End();
        }
    }

    #endregion

    public static string Catch()
    {
        var engine = new Engine();
        var message = "";

        #region docs:v4-catch

        try
        {
            engine.Execute("throw new TypeError('invalid input')", "rules.js");
        }
        catch (JavaScriptException exception)
        {
            message = $"{exception.Location.SourceFile}, line {exception.Location.Start.Line}: {exception.Error}";
            // rules.js, line 1: TypeError: invalid input
        }

        #endregion

        return message;
    }

    public static Engine CatchClr()
    {
        #region docs:v4-catch-clr

        var engine = new Engine(options =>
            options.CatchClrExceptions(exception => exception is XmlException));

        #endregion

        return engine;
    }

    public static Exception? Original(Engine engine, string script)
    {
        Exception? original = null;

        #region docs:v4-original-exception

        try
        {
            engine.Evaluate(script);
        }
        catch (JavaScriptException exception)
            when (JintException.TryGetClrException(exception, out var clrException))
        {
            original = clrException; // for example the XmlException
        }

        #endregion

        return original;
    }

    public static Engine ThrowError()
    {
        #region docs:v4-throw-error

        var engine = new Engine();

        engine.SetValue("parse", new Action<string>(text =>
        {
            try
            {
                new XmlDocument().LoadXml(text);
            }
            catch (XmlException exception)
            {
                throw new JavaScriptException(engine.Intrinsics.Error, "Not valid XML", exception);
            }
        }));

        #endregion

        return engine;
    }
}

#region docs:v4-custom-constraint

public sealed class HeapConstraint(long maxBytes) : Constraint
{
    // Often, while the script runs
    public override void Check()
    {
        if (GC.GetTotalMemory(forceFullCollection: false) > maxBytes)
        {
            throw new InvalidOperationException("The process uses too much memory.");
        }
    }

    // At the start and the end of each call into the engine
    public override void Reset()
    {
    }
}

#endregion
