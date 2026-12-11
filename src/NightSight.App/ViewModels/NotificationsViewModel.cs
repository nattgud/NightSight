using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NightSight.App.Services;
using NightSight.Core;
using NightSight.Core.Storage;

namespace NightSight.App.ViewModels;

/// <summary>Historik över notiserna. Varje notis leder till sidan där det finns mer om den.</summary>
public sealed partial class NotificationsViewModel : ObservableObject
{
    private readonly Action<string> _open;

    public NotificationsViewModel(Action<string> open)
    {
        _open = open;
        TrayService.Logged += () => Application.Current?.Dispatcher.BeginInvoke(Reload);
        Reload();
    }

    public ObservableCollection<NotificationEntry> Items { get; } = new();

    [ObservableProperty] private bool _isEmpty = true;
    [ObservableProperty] private int _unread;

    /// <summary>Länken på startsidan.</summary>
    public string LinkText => Unread > 0 ? L.T($"Notiser ({Unread} nya) →", $"Notifications ({Unread} new) →") : L.T("Notiser →", "Notifications →");

    partial void OnUnreadChanged(int value) => OnPropertyChanged(nameof(LinkText));

    /// <summary>Sidan har visats: allt räknas som läst.</summary>
    public void MarkSeen()
    {
        Stores.Notifications.Update(n => n.SeenUntil = DateTimeOffset.Now);
        Unread = 0;
    }

    public void Reload()
    {
        Items.Clear();
        var log = Stores.Notifications.Load();
        foreach (var n in log.Items) Items.Add(n);
        Unread = log.Items.Count(n => n.Time > log.SeenUntil);
        IsEmpty = Items.Count == 0;
    }

    [RelayCommand]
    private void Open(NotificationEntry? entry)
    {
        if (entry is not null) _open(entry.Target);
    }

    [RelayCommand]
    private void Clear()
    {
        Stores.Notifications.Update(n => n.Items.Clear());
        Reload();
    }
}
