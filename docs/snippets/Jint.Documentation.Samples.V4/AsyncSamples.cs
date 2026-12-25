using Jint;
using Jint.Native;
using Jint.Runtime;

namespace Documentation.Samples.V4;

public static class AsyncSamples
{
    public static async Task<string> TaskDelegate()
    {
        #region docs:v4-async

        var engine = new Engine();

        // A delegate that returns a Task gives the script a promise.
        engine.SetValue("loadName", new Func<int, Task<string>>(async id =>
        {
            await Task.Delay(10); // your database or HTTP call
            return $"user {id}";
        }));

        JsValue result = await engine.EvaluateAsync("""
            (async () => {
                const name = await loadName(7);
                return name.toUpperCase();
            })()
            """);

        string text = result.AsString(); // "USER 7"

        #endregion

        return text;
    }

    public static async Task<string> TaskInterop(UserStore store)
    {
        #region docs:v4-task-interop

        var engine = new Engine(options =>
            options.ExperimentalFeatures = ExperimentalFeature.TaskInterop);

        engine.SetValue("store", store);

        JsValue name = await engine.EvaluateAsync("store.LoadNameAsync(7)");

        #endregion

        return name.AsString();
    }

    public static async Task<JsValue> Cancel(string script, CancellationToken requestAborted)
    {
        #region docs:v4-async-cancel

        var engine = new Engine(options =>
        {
            options.CancellationToken(requestAborted); // while the script runs
            options.TimeoutInterval(TimeSpan.FromSeconds(5));
            options.Constraints.PromiseTimeout = TimeSpan.FromSeconds(5);
        });

        JsValue result = await engine.EvaluateAsync(
            script, cancellationToken: requestAborted); // while it waits for a promise

        #endregion

        return result;
    }

    public static async Task<JsValue> Unwrap(Engine engine)
    {
        #region docs:v4-unwrap

        JsValue pending = engine.Invoke("computeAsync", 7);
        JsValue result = await pending.UnwrapIfPromiseAsync();

        #endregion

        return result;
    }

    public static Engine Hooks()
    {
        #region docs:v4-job-hooks-usage

        var engine = new Engine(options => options.Host.JobCallbacks = new FlowHooks());

        #endregion

        return engine;
    }
}

public sealed class UserStore
{
    public async Task<string> LoadNameAsync(int id)
    {
        await Task.Delay(10);
        return $"user {id}";
    }
}

#region docs:v4-job-hooks

public sealed class FlowHooks : JobCallbackHooks
{
    public static readonly AsyncLocal<string?> Current = new();

    // The script registers a callback: then, await, …
    protected override object? Capture(Engine engine) => Current.Value;

    // Before the callback runs
    protected override object? Enter(Engine engine, object hostDefined)
    {
        var previous = Current.Value;
        Current.Value = (string) hostDefined;
        return previous;
    }

    // After it, also when it throws
    protected override void Exit(Engine engine, object? token) => Current.Value = (string?) token;
}

#endregion
