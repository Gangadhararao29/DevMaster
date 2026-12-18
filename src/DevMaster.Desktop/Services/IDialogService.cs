using DevMaster.Core.Models;

namespace DevMaster.Desktop.Services;

public interface IDialogService
{
    Task<bool> ConfirmAsync(
        string title,
        string message,
        string confirmLabel = "Confirm",
        bool isDangerous = false);

    Task<bool> RequestApprovalAsync(
        string title,
        string description,
        string commandText,
        string workingDirectory,
        string? warningText = null,
        string approveLabel = "Approve & Run");

    Task<string?> PickIdeAsync(string repositoryName, string currentIde);

    Task<ProjectRecord?> ShowProjectWizardAsync();
}
