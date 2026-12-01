using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace UsbPcGpuBridge.Core.Logging;

/// <summary>
/// Structured (JSON lines) logging to %LOCALAPPDATA%\UsbPcGpuBridge\logs with
/// rolling + retention. Nothing leaves the machine. Crash reports are written
/// locally; uploading is opt-in via BRIDGE_CRASH_ENDPOINT and never includes
/// device ids, file paths or screen content.
/// </summary>
public static class LoggingSetup
{
    public static string LogDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UsbPcGpuBridge", "logs");

    public static ILoggerFactory Create(bool verbose = false)
    {
        Directory.CreateDirectory(LogDirectory);
        var level = verbose || Environment.GetEnvironmentVariable("BRIDGE_LOG_LEVEL") == "debug"
            ? LogEventLevel.Debug : LogEventLevel.Information;
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Is(level)
            .Enrich.FromLogContext()
            .WriteTo.File(new CompactJsonFormatter(), Path.Combine(LogDirectory, "host-.jsonl"),
                rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7, fileSizeLimitBytes: 20_000_000,
                rollOnFileSizeLimit: true)
            .CreateLogger();
        return LoggerFactory.Create(b => b.AddSerilog(Log.Logger, dispose: true));
    }

    /// <summary>Installs last-chance handlers that persist a local crash report.</summary>
    public static void InstallCrashHandlers(Microsoft.Extensions.Logging.ILogger log)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => WriteCrash(log, e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { log.LogError(e.Exception, "Unobserved task exception"); e.SetObserved(); };
    }

    private static void WriteCrash(Microsoft.Extensions.Logging.ILogger log, Exception? ex)
    {
        try
        {
            log.LogCritical(ex, "Fatal crash");
            var path = Path.Combine(LogDirectory, $"crash-{DateTime.UtcNow:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(path, $"{typeof(LoggingSetup).Assembly.GetName().Version}\n{Environment.OSVersion}\n\n{ex}");
            Log.CloseAndFlush();
        }
        catch { /* never throw from a crash handler */ }
    }
}
