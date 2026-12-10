using System.Windows;
using NightSight.App.Dialogs;
using NightSight.Core.Models;

namespace NightSight.App.Services;

/// <summary>Visar dialoger på UI-tråden oavsett varifrån de anropas.</summary>
public static class DialogHost
{
    private static Window? Owner()
    {
        var w = Application.Current?.MainWindow;
        return w is { IsVisible: true, WindowState: not WindowState.Minimized } ? w : null;
    }

    private static T OnUi<T>(Func<T> f)
    {
        var d = Application.Current.Dispatcher;
        return d.CheckAccess() ? f() : d.Invoke(f);
    }

    private static void Place(Window dlg)
    {
        var owner = Owner();
        if (owner is not null)
        {
            dlg.Owner = owner;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.ShowInTaskbar = true;
        }
    }

    public static void Message(string title, string text, MessageKind kind = MessageKind.Info) =>
        OnUi(() =>
        {
            var d = new MessageDialog(title, text, kind);
            Place(d);
            d.ShowDialog();
            return true;
        });

    public static bool Ask(string title, string text, string yes, string no, MessageKind kind = MessageKind.Warning) =>
        OnUi(() =>
        {
            var d = new MessageDialog(title, text, kind, yes, no);
            Place(d);
            return d.ShowDialog() == true;
        });

    public static bool Preview(FixPreview preview) =>
        OnUi(() =>
        {
            var d = new FixPreviewDialog(preview);
            Place(d);
            return d.ShowDialog() == true;
        });

    /// <summary>15-sekundersdialogen efter t.ex. ändrad uppdateringsfrekvens.</summary>
    public static Task<bool> ConfirmKeepAsync(string text, int seconds) =>
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var d = new ConfirmKeepDialog(text, seconds);
            d.ShowDialog();
            return d.Keep;
        }).Task;
}
