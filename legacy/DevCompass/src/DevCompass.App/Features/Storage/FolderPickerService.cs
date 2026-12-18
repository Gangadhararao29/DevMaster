using System.Windows.Forms;

namespace DevCompass.App.Features.Storage;

public interface IFolderPicker
{
    Task<string?> PickFolderAsync(string? initialPath, CancellationToken cancellationToken = default);
}

public sealed class WinFormsFolderPicker : IFolderPicker
{
    public Task<string?> PickFolderAsync(string? initialPath, CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    tcs.TrySetCanceled(cancellationToken);
                    return;
                }

                using var dialog = new FolderBrowserDialog
                {
                    Description = "Select folder",
                    UseDescriptionForTitle = true,
                    ShowNewFolderButton = false
                };

                if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
                {
                    dialog.InitialDirectory = Path.GetFullPath(initialPath);
                }

                var result = dialog.ShowDialog();
                tcs.TrySetResult(result == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath)
                    ? dialog.SelectedPath
                    : null);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        return tcs.Task;
    }
}
