using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Desktop.Controls;

namespace DevMaster.Desktop.Services;

/// <summary>
/// WPF modal implementation of IDialogService with headless fallback safety.
/// </summary>
public sealed class WpfDialogService : IDialogService
{
    private readonly IFolderPicker _folderPicker;
    private readonly IProjectDiscoveryService _discoveryService;

    public WpfDialogService(IFolderPicker folderPicker, IProjectDiscoveryService discoveryService)
    {
        _folderPicker = folderPicker;
        _discoveryService = discoveryService;
    }

    public Task<bool> ConfirmAsync(
        string title,
        string message,
        string confirmLabel = "Confirm",
        bool isDangerous = false)
    {
        if (System.Windows.Application.Current is null)
        {
            return Task.FromResult(false);
        }

        var dlg = new ConfirmDialog(title, message, confirmLabel, isDangerous)
        {
            Owner = System.Windows.Application.Current.MainWindow
        };
        return Task.FromResult(dlg.ShowDialog() == true);
    }

    public Task<bool> RequestApprovalAsync(
        string title,
        string description,
        string commandText,
        string workingDirectory,
        string? warningText = null,
        string approveLabel = "Approve & Run")
    {
        if (System.Windows.Application.Current is null)
        {
            return Task.FromResult(false);
        }

        var dlg = new ApprovalDialog(title, description, commandText, workingDirectory, warningText, approveLabel)
        {
            Owner = System.Windows.Application.Current.MainWindow
        };
        return Task.FromResult(dlg.ShowDialog() == true);
    }

    public Task<string?> PickIdeAsync(string repositoryName, string currentIde)
    {
        if (System.Windows.Application.Current is null)
        {
            return Task.FromResult<string?>(null);
        }

        var dlg = new IdePickerDialog(repositoryName, currentIde)
        {
            Owner = System.Windows.Application.Current.MainWindow
        };
        return Task.FromResult(dlg.ShowDialog() == true ? dlg.SelectedIde : null);
    }

    public Task<ProjectRecord?> ShowProjectWizardAsync()
    {
        if (System.Windows.Application.Current is null)
        {
            return Task.FromResult<ProjectRecord?>(null);
        }

        var dlg = new ProjectWizardDialog(_folderPicker, _discoveryService)
        {
            Owner = System.Windows.Application.Current.MainWindow
        };
        return Task.FromResult(dlg.ShowDialog() == true ? dlg.CreatedProject : null);
    }
}
