using DevMaster.Core.Common;
using Serilog;
using Serilog.Core;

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
            .MinimumLevel.Information()
            .WriteTo.File(
                path: Path.Combine(paths.LogsDirectory, "devmaster-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: true)
            .CreateLogger();
    }
}
