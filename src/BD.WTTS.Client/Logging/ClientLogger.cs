// ReSharper disable once CheckNamespace
namespace BD.WTTS.Logging;

/// <summary>
/// 客户端日志
/// <para>https://github.com/dotnet/extensions/blob/v3.1.5/src/Logging/Logging.Console/src/ConsoleLogger.cs</para>
/// </summary>
public abstract class ClientLogger : ILogger
{
    protected readonly string name;

    public ClientLogger(string name) => this.name = name;

    public virtual IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        return NullScope.Instance;
    }

    public virtual bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
            return;

        if (formatter == null)
            throw new ArgumentNullException(nameof(formatter));

        var message = formatter(state, exception);

        if (!string.IsNullOrEmpty(message) || exception != null)
            WriteMessage(logLevel, name, eventId.Id, message, exception);
    }

    public virtual void WriteMessage(LogLevel logLevel, string logName, int eventId, string? message, Exception? exception)
    {
        var logBuilder = new StringBuilder();

        Services.DefaultLogMessageFormatter.CreateDefaultLogMessage(logBuilder, logName, eventId, message, exception);

        var logMessage = logBuilder.ToString();
        WriteMessage(logLevel, logMessage);
    }

    public abstract void WriteMessage(LogLevel logLevel, string message);
}