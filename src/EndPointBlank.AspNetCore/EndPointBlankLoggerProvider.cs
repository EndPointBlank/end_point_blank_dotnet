using EndPointBlank.Reporting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace EndPointBlank.AspNetCore;

/// <summary>
/// Sends <see cref="ILogger"/> entries to EndPointBlank as application logs (<c>/api/application_logs</c>),
/// stamped with the current request's caller and path. Add it with <c>logging.AddEndPointBlank()</c>.
/// </summary>
/// <remarks>
/// <para>
/// Entries in <c>Microsoft.*</c> and <c>System.*</c> categories are sent from <see cref="LogLevel.Warning"/>
/// up, all others from <see cref="LogLevel.Information"/> up; the SDK's own <c>EndPointBlank*</c> categories are
/// never sent. Levels map as Trace/Debug/Information to <c>info</c>, Warning to <c>warn</c>, Error to
/// <c>error</c> and Critical to <c>fatal</c>. Sending never blocks or throws into the caller.
/// </para>
/// <para>
/// Entries always go through the runtime's bounded background queue (500 entries, at most
/// <see cref="EndPointBlankOptions.WorkerCount"/> sends in flight), even in <see cref="LogMode.Direct"/>; entries
/// beyond the queue's capacity are dropped.
/// </para>
/// <para>
/// Like every log entry, these are <b>not masked</b>: the message and, for an entry with an exception, the
/// exception's type and message (<c>data.exception</c>) are sent as they are. Keep secrets out of log messages and
/// exception messages, or do not add this provider.
/// </para>
/// </remarks>
public sealed class EndPointBlankLoggerProvider : ILoggerProvider
{
    [ThreadStatic]
    private static bool _sending;

    private readonly Func<EndPointBlankRuntime?> _runtime;

    /// <summary>Creates a provider that sends through <paramref name="runtime"/>.</summary>
    /// <param name="runtime">The runtime.</param>
    public EndPointBlankLoggerProvider(EndPointBlankRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = () => runtime;
    }

    internal EndPointBlankLoggerProvider(IServiceProvider services)
    {
        EndPointBlankRuntime? resolved = null;
        _runtime = () => resolved ??= services.GetService<EndPointBlankRuntime>();
    }

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName ?? string.Empty);

    /// <inheritdoc />
    public void Dispose()
    {
    }

    internal static string? LevelName(LogLevel level) => level switch
    {
        LogLevel.Trace or LogLevel.Debug or LogLevel.Information => LogLevels.Info,
        LogLevel.Warning => LogLevels.Warn,
        LogLevel.Error => LogLevels.Error,
        LogLevel.Critical => LogLevels.Fatal,
        _ => null,
    };

    internal static bool Enabled(string category, LogLevel level)
    {
        if (level == LogLevel.None || category.StartsWith("EndPointBlank", StringComparison.Ordinal))
        {
            return false;
        }

        var framework = category.StartsWith("Microsoft.", StringComparison.Ordinal) || category.StartsWith("System.", StringComparison.Ordinal);
        return level >= (framework ? LogLevel.Warning : LogLevel.Information);
    }

    private void Send(string category, LogLevel level, string message, Exception? exception)
    {
        if (_sending || LevelName(level) is not { } name || _runtime() is not { } runtime)
        {
            return;
        }

        _sending = true;
        try
        {
            var data = new Dictionary<string, object?> { ["category"] = category };
            if (exception is not null)
            {
                data["exception"] = exception.GetType().FullName + ": " + exception.Message;
            }

            // Always through the bounded queue, whatever LogMode says: a per-line POST would let outbound
            // sockets and tasks grow with log volume whenever the log plane is slow.
            runtime.Logs.Enqueue(message, name, data);
        }
        catch (Exception)
        {
            // Logging must never break the caller.
        }
        finally
        {
            _sending = false;
        }
    }

    private sealed class Logger : ILogger
    {
        private readonly EndPointBlankLoggerProvider _provider;
        private readonly string _category;

        public Logger(EndPointBlankLoggerProvider provider, string category)
        {
            _provider = provider;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => Enabled(_category, logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            _provider.Send(_category, logLevel, formatter(state, exception), exception);
        }
    }
}

/// <summary>Adds <see cref="EndPointBlankLoggerProvider"/> to logging.</summary>
public static class EndPointBlankLoggingBuilderExtensions
{
    /// <summary>
    /// Sends this application's log entries to EndPointBlank through the <see cref="EndPointBlankRuntime"/>
    /// registered by <c>AddEndPointBlank()</c>, resolved on first use.
    /// </summary>
    /// <param name="builder">The logging builder.</param>
    /// <returns>The builder.</returns>
    public static ILoggingBuilder AddEndPointBlank(this ILoggingBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, EndPointBlankLoggerProvider>(
            provider => new EndPointBlankLoggerProvider(provider)));
        return builder;
    }
}
