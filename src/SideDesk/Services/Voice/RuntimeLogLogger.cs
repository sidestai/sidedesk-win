using Microsoft.Extensions.Logging;

namespace SideDesk.Services.Voice;

/// <summary>把 Microsoft.Extensions.Logging 的日志桥接到 Framework.RuntimeLog（Foundry Local SDK 要求注入 ILogger）</summary>
internal sealed class RuntimeLogLogger : ILogger
{
    public static readonly RuntimeLogLogger Instance = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> formatter)
    {
        var msg = formatter(state, ex);
        switch (level)
        {
            case LogLevel.Error:
            case LogLevel.Critical:
                Framework.RuntimeLog.Error("Whisper", msg);
                break;
            case LogLevel.Warning:
                Framework.RuntimeLog.Warn("Whisper", msg);
                break;
            case LogLevel.Information:
                Framework.RuntimeLog.Info("Whisper", msg);
                break;
            default:
                Framework.RuntimeLog.Debug("Whisper", msg);
                break;
        }
    }
}
