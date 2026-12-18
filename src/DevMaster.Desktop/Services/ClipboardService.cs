using System.Windows;

namespace DevMaster.Desktop.Services;

public interface IClipboardService
{
    bool TrySetText(string text);
}

public sealed class WpfClipboardService : IClipboardService
{
    public bool TrySetText(string text)
    {
        try
        {
            System.Windows.Clipboard.SetText(text ?? string.Empty);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
