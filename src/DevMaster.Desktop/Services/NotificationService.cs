using System.Collections.ObjectModel;
using DevMaster.Core.Enums;

namespace DevMaster.Desktop.Services;

public sealed record NotificationMessage(
    string Id,
    string Title,
    string Message,
    StatusTone Tone,
    DateTimeOffset CreatedAtUtc);

public interface INotificationService
{
    ReadOnlyObservableCollection<NotificationMessage> History { get; }
    NotificationMessage? ActiveBanner { get; }
    event EventHandler? BannerChanged;
    void Notify(string title, string message, StatusTone tone = StatusTone.Info);
    void DismissBanner();
    void ClearHistory();
}

/// <summary>
/// Non-blocking shell notification service for status banners and notification history.
/// </summary>
public sealed class NotificationService : INotificationService
{
    private const int MaxHistory = 50;
    private readonly ObservableCollection<NotificationMessage> _history = [];

    public ReadOnlyObservableCollection<NotificationMessage> History { get; }
    public NotificationMessage? ActiveBanner { get; private set; }

    public event EventHandler? BannerChanged;

    public NotificationService()
    {
        History = new ReadOnlyObservableCollection<NotificationMessage>(_history);
    }

    public void Notify(string title, string message, StatusTone tone = StatusTone.Info)
    {
        var item = new NotificationMessage(
            Guid.NewGuid().ToString("N")[..10],
            title,
            message,
            tone,
            DateTimeOffset.UtcNow);

        void Apply()
        {
            _history.Insert(0, item);
            while (_history.Count > MaxHistory)
            {
                _history.RemoveAt(_history.Count - 1);
            }
            ActiveBanner = item;
            BannerChanged?.Invoke(this, EventArgs.Empty);
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Apply();
        }
        else
        {
            dispatcher.Invoke(Apply);
        }
    }

    public void DismissBanner()
    {
        ActiveBanner = null;
        BannerChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearHistory()
    {
        _history.Clear();
    }
}
