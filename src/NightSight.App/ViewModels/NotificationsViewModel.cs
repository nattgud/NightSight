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

    public void Reload()
    {
        Items.Clear();
        foreach (var n in Stores.Notifications.Load().Items) Items.Add(n);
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
