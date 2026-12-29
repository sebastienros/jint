using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Jint.Tests.Browser.DevTools;

/// <summary>An <see cref="ILoggerFactory"/> that keeps what a client logged, every protocol message included.</summary>
internal sealed class RecordingLoggerFactory : ILoggerFactory
{
    private readonly ConcurrentQueue<Entry> _entries = new();
    private readonly long _created = Stopwatch.GetTimestamp();

    /// <summary>Everything logged so far, oldest first.</summary>
    internal IReadOnlyCollection<Entry> Entries => [.. _entries];

    /// <summary>Every entry logged at error level or above.</summary>
    internal IReadOnlyCollection<Entry> Errors => [.. _entries.Where(static entry => entry.Level >= LogLevel.Error)];

    public ILogger CreateLogger(string categoryName) => new Recorder(this);

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }

    /// <summary>One entry.</summary>
    /// <param name="Time">When it was logged, counted from the creation of the factory.</param>
    /// <param name="Level">Its level.</param>
    /// <param name="Message">Its formatted message.</param>
    /// <param name="Exception">Its exception, if it carried one.</param>
    internal readonly record struct Entry(TimeSpan Time, LogLevel Level, string Message, Exception? Exception);

    private sealed class Recorder(RecordingLoggerFactory owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => owner._entries.Enqueue(new Entry(Stopwatch.GetElapsedTime(owner._created), logLevel, formatter(state, exception), exception));
    }
}
