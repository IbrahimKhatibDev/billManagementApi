using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Records every log entry at Warning or above from the API under test, and the
/// API's own Information entries (categories starting <c>BillsMinimalApi.</c>),
/// so a test can tell a read that quietly failed from one that did its work, and
/// can check that logs hold counts and never what a bank file said.
/// <para>
/// The API logs through Serilog, which ignores added logger providers, and
/// whose static logger is shared by every host the suite builds — a second host
/// (the rate-limit tests build their own) takes it over. So this sits in front
/// of the host's own <see cref="ILoggerFactory"/> instead: see
/// <see cref="CaptureFrom"/>. What the host logs still goes on to Serilog.
/// </para>
/// </summary>
public sealed class CapturedLogs
{
    public sealed record Entry(string Category, LogLevel Level, string Message, Exception? Exception);

    private readonly ConcurrentQueue<Entry> _entries = new();

    public void Clear() => _entries.Clear();

    public IReadOnlyList<Entry> Entries(string category) =>
        _entries.Where(e => e.Category == category).ToList();

    public IReadOnlyList<Entry> From<T>() => Entries(typeof(T).FullName!);

    public IReadOnlyList<Entry> All() => _entries.ToList();

    /// <summary>Wraps the logger factory <paramref name="services"/> already
    /// has, so everything created from it is also recorded here.</summary>
    public void CaptureFrom(IServiceCollection services)
    {
        var original = services.Last(d => d.ServiceType == typeof(ILoggerFactory));
        services.Remove(original);

        services.AddSingleton<ILoggerFactory>(sp =>
        {
            var inner = original.ImplementationFactory?.Invoke(sp) as ILoggerFactory
                ?? original.ImplementationInstance as ILoggerFactory
                ?? (ILoggerFactory)ActivatorUtilities.CreateInstance(sp, original.ImplementationType!);

            return new CapturingFactory(inner, _entries);
        });
    }

    private sealed class CapturingFactory(ILoggerFactory inner, ConcurrentQueue<Entry> entries) : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) =>
            new CapturingLogger(categoryName, inner.CreateLogger(categoryName), entries);

        public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);

        public void Dispose() => inner.Dispose();
    }

    private sealed class CapturingLogger(string category, ILogger inner, ConcurrentQueue<Entry> entries) : ILogger
    {
        private bool Captures(LogLevel level) =>
            level >= LogLevel.Warning
            || (level >= LogLevel.Information && category.StartsWith("BillsMinimalApi.", StringComparison.Ordinal));

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => Captures(logLevel) || inner.IsEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (Captures(logLevel))
            {
                entries.Enqueue(new Entry(category, logLevel, formatter(state, exception), exception));
            }

            if (inner.IsEnabled(logLevel))
            {
                inner.Log(logLevel, eventId, state, exception, formatter);
            }
        }
    }
}
