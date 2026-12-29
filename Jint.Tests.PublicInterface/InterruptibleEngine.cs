#nullable enable

using Jint.Runtime;

namespace Jint.Tests.PublicInterface;

/// <summary>An exception that script cannot catch.</summary>
public enum Interruption
{
    HostException,
    StatementLimit,
    TimeLimit,
}

/// <summary>
/// Engines whose script can run into an <see cref="Interruption"/>: <c>stop()</c> ends with it, unless
/// <c>state.passes</c> is set.
/// </summary>
internal static class InterruptibleEngine
{
    internal static Interruption[] Interruptions =>
    [
        Interruption.HostException,
        Interruption.StatementLimit,
        Interruption.TimeLimit,
    ];

    internal static Engine Create(Interruption interruption, Action<Options>? configure = null)
    {
        var interrupt = new Action(static () => { });
        var engine = new Engine(options =>
        {
            switch (interruption)
            {
                case Interruption.HostException:
                    interrupt = static () => throw new InvalidOperationException("secret of the host");
                    break;
                case Interruption.StatementLimit:
                    options.MaxStatements(1_000);
                    break;
                case Interruption.TimeLimit:
                    var limit = new Deadline();
                    options.Constraint(limit);
                    interrupt = limit.Pass;
                    break;
            }

            configure?.Invoke(options);
        });

        engine.SetValue("interrupt", interrupt);
        engine.Execute("""
            var state = { passes: false };
            function stop() { if (!state.passes) { interrupt(); for (;;) { } } }

            // An await reads the constructor of a promise, which runs code of the script outside of any other function.
            function stopsWhenAwaited() {
                return Object.defineProperty(Promise.resolve(1), 'constructor', { get() { stop(); return Promise; } });
            }
            """);
        return engine;
    }

    internal static void ShouldBeTheInterruption(this Exception? failure, Interruption interruption)
    {
        switch (interruption)
        {
            case Interruption.HostException:
                failure.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("secret of the host");
                break;
            case Interruption.StatementLimit:
                failure.Should().BeOfType<StatementsCountOverflowException>();
                break;
            default:
                failure.Should().BeOfType<TimeoutException>();
                break;
        }
    }

    /// <summary>A time limit that a test exceeds without waiting for it. Each call into the engine starts it again.</summary>
    private sealed class Deadline : Constraint
    {
        private bool _passed;

        internal void Pass() => _passed = true;

        public override void Check()
        {
            if (_passed)
            {
                throw new TimeoutException();
            }
        }

        public override void Reset() => _passed = false;
    }
}
