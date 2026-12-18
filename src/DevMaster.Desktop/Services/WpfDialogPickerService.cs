using DevMaster.Core.Interfaces;
using Microsoft.Win32;

namespace DevMaster.Desktop.Services;

/// <summary>
/// Native WPF implementation of folder and file selection dialogs.
/// </summary>
public sealed class WpfDialogPickerService : IFolderPicker, IFilePicker
{
    public Task<string?> PickFolderAsync(string? initialPath = null, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<string?>(cancellationToken);
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            return Task.FromResult(ShowFolderDialog(initialPath));
        }

        return dispatcher.InvokeAsync(() => ShowFolderDialog(initialPath), System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).Task;
    }

    public Task<string?> PickOpenFileAsync(
        string title,
        string filter,
        string? initialDirectory = null,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<string?>(cancellationToken);
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            return Task.FromResult(ShowOpenFileDialog(title, filter, initialDirectory));
        }

        return dispatcher.InvokeAsync(() => ShowOpenFileDialog(title, filter, initialDirectory)).Task;
    }

    public Task<string?> PickSaveFileAsync(
        string title,
        string filter,
        string defaultFileName,
        string? initialDirectory = null,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<string?>(cancellationToken);
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            return Task.FromResult(ShowSaveFileDialog(title, filter, defaultFileName, initialDirectory));
        }

        return dispatcher.InvokeAsync(() => ShowSaveFileDialog(title, filter, defaultFileName, initialDirectory)).Task;
    }

    private static string? ShowFolderDialog(string? initialPath)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Folder",
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
        {
            dialog.InitialDirectory = Path.GetFullPath(initialPath);
        }

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private static string? ShowOpenFileDialog(string title, string filter, string? initialDirectory)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = Path.GetFullPath(initialDirectory);
        }

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private static string? ShowSaveFileDialog(string title, string filter, string defaultFileName, string? initialDirectory)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = defaultFileName
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = Path.GetFullPath(initialDirectory);
        }

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
