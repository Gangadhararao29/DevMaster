using Microsoft.Win32;

namespace DevMaster.Infrastructure.Detection;

public sealed record RegistryPathSnapshot(
    IReadOnlyList<string> UserPathEntries,
    IReadOnlyList<string> MachinePathEntries);

/// <summary>
/// Reads User and Machine PATH entries from Windows Registry and refreshes current process PATH.
/// </summary>
public static class WindowsRegistryReader
{
    public static RegistryPathSnapshot ReadPathSnapshot()
    {
        var userEntries = ReadSubKeyPath(Registry.CurrentUser, "Environment");
        var machineEntries = ReadSubKeyPath(
            Registry.LocalMachine,
            @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");

        return new RegistryPathSnapshot(userEntries, machineEntries);
    }

    public static void RefreshProcessPathFromRegistry()
    {
        var snapshot = ReadPathSnapshot();
        var merged = snapshot.MachinePathEntries
            .Concat(snapshot.UserPathEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (merged.Count > 0)
        {
            Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, merged), EnvironmentVariableTarget.Process);
        }
    }

    private static IReadOnlyList<string> ReadSubKeyPath(RegistryKey hive, string subKeyPath)
    {
        try
        {
            using var key = hive.OpenSubKey(subKeyPath, writable: false);
            var raw = key?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (string.IsNullOrWhiteSpace(raw)) return [];

            return raw.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(Environment.ExpandEnvironmentVariables)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .ToList();
        }
        catch
        {
            return [];
        }
    }
}
