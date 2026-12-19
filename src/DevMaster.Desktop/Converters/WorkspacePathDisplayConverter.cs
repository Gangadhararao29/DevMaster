using System.Globalization;
using System.IO;
using System.Windows.Data;

namespace DevMaster.Desktop.Converters;

/// <summary>
/// Formats a project or repository path relative to the configured workspace root as {{root}}/projectname.
/// </summary>
public sealed class WorkspacePathDisplayConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var projectPath = values.Length > 0 ? values[0] as string : null;
        var workspaceRoot = values.Length > 1 ? values[1] as string : null;
        return FormatPath(projectPath, workspaceRoot);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    public static string FormatPath(string? projectPath, string? workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            return string.Empty;
        }

        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            return projectPath;
        }

        var normRoot = workspaceRoot.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normProject = projectPath.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (string.IsNullOrEmpty(normRoot))
        {
            return projectPath;
        }

        if (string.Equals(normProject, normRoot, StringComparison.OrdinalIgnoreCase))
        {
            return "{{root}}";
        }

        if (normProject.Length > normRoot.Length &&
            normProject.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase) &&
            (normProject[normRoot.Length] == Path.DirectorySeparatorChar || normProject[normRoot.Length] == Path.AltDirectorySeparatorChar))
        {
            var relative = normProject[(normRoot.Length + 1)..].Replace('\\', '/');
            return $"{{{{root}}}}/{relative}";
        }

        return projectPath;
    }
}
