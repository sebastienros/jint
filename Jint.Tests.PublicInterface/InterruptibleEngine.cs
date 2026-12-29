#nullable enable

using Jint.Runtime;

namespace Jint.Tests.PublicInterface;

/// <summary>An exception that script cannot catch.</summary>
public enum Interruption
{
    HostException,
    StatementLimit,
#if NET8_0_OR_GREATER
    TimeLimit,
#endif
}

/// <summary>
/// Engines whose script can run into an <see cref="Interruption"/>: <c>stop()</c> ends with it, unless
/// <c>state.passes</c> is set.
/// </summary>
internal static class InterruptibleEngine
{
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
                    options.LimitStatements(1_000);
                    break;
#if NET8_0_OR_GREATER
                case Interruption.TimeLimit:
                    var clock = new ShiftedClock();
                    options.Constraints.TimeProvider = clock;
                    options.LimitExecutionTime(TimeSpan.FromHours(1));
                    interrupt = () => clock.Shift(TimeSpan.FromHours(2));
                    break;
#endif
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

#if NET8_0_OR_GREATER
    /// <summary>The real clock, so that <c>PromiseTimeout</c> works, which a test can put forward.</summary>
    private sealed class ShiftedClock : TimeProvider
    {
        private long _shift;

        public override long GetTimestamp() => base.GetTimestamp() + _shift;

        internal void Shift(TimeSpan time) => _shift += (long) (time.TotalSeconds * TimestampFrequency);
    }
#endif
}
