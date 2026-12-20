using DevMaster.Core.Common;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace DevMaster.Infrastructure.Logging;

/// <summary>
/// Configures rolling file logging under %LOCALAPPDATA%\DevMaster\logs\.
/// </summary>
public static class LoggingSetup
{
    public static Logger CreateFileLogger(AppPaths paths)
    {
        paths.EnsureCreated();
        return new LoggerConfiguration()
            .MinimumLevel.Debug()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Information)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Application", "DevMaster")
            .WriteTo.File(
                path: Path.Combine(paths.LogsDirectory, "devmaster-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }
}
