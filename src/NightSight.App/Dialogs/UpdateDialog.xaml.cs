using NightSight.Core;
using System.Text.RegularExpressions;
using System.Windows;
using Serilog;
using NightSight.Updater;

namespace NightSight.App.Dialogs;

/// <summary>Visar ny version och nyheter. Installerar bara efter att användaren klickat "Uppdatera nu".</summary>
public partial class UpdateDialog : Window
{
    private readonly UpdateService _service;
    private readonly AvailableUpdate _update;
    private readonly Func<string?> _contentDir;
    private bool _busy;

    public UpdateDialog(UpdateService service, AvailableUpdate update, string currentVersion, Func<string?> contentDir)
    {
        InitializeComponent();
        _service = service;
        _update = update;
        _contentDir = contentDir;
        FromText.Text = "v" + currentVersion;
        ToText.Text = "v" + update.Version;
        NotesText.Text = string.IsNullOrWhiteSpace(update.NotesMarkdown) ? L.T("Inga versionsanteckningar.", "No release notes.") : PlainText(update.NotesMarkdown);
        Closing += (_, e) =>
        {
            if (_busy) e.Cancel = true; // stäng inte mitt i nedladdningen
        };
    }

    /// <summary>Enkel omvandling av Markdown till läsbar text.</summary>
    internal static string PlainText(string md)
    {
        var lines = md.Replace("\r", "").Split('\n').Select(l =>
        {
            var t = l.TrimEnd();
            t = Regex.Replace(t, @"^#{1,6}\s*", "");
            t = Regex.Replace(t, @"^\s*[-*+]\s+", "•  ");
            t = Regex.Replace(t, @"\*\*(.+?)\*\*", "$1");
            t = Regex.Replace(t, @"`(.+?)`", "$1");
            t = Regex.Replace(t, @"\[(.+?)\]\((.+?)\)", "$1");
            return t;
        });
        return string.Join("\n", lines).Trim();
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        _service.SkipVersion(_update.Version);
        Close();
    }

    private void Later_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _service.RemindLater();
        Close();
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        _busy = true;
        Buttons.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        StatusText.Text = L.T("Hämtar uppdateringen…", "Downloading the update…");
        try
        {
            var progress = new Progress<int>(p =>
            {
                Progress.Value = p;
                StatusText.Text = L.T($"Hämtar uppdateringen… {p} %", $"Downloading the update… {p} %");
            });
            var path = await _service.DownloadAndVerifyAsync(_update, progress);
            StatusText.Text = L.T("Signaturen är kontrollerad. Installerar och startar om NightSight…", "The signature is verified. Installing and restarting NightSight…");
            var dir = _contentDir() ?? throw new UpdateException(L.T("NightSight är inte installerat på vanligt sätt, så uppdateringen kan inte installeras.", "NightSight is not installed the usual way, so the update cannot be installed."));
            await Task.Delay(400);
            _service.ApplyAndRestart(_update, path, new RollbackGuard(dir));
            // Velopack avslutar processen. Hit kommer vi bara om något gick fel.
        }
        catch (UpdateException ex)
        {
            ShowError(ex.Message);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Uppdateringen misslyckades");
            ShowError(L.T("Uppdateringen kunde inte installeras. Inget har ändrats. Försök igen senare.", "The update could not be installed. Nothing has been changed. Try again later."));
        }
    }

    private void ShowError(string message)
    {
        _busy = false;
        Buttons.IsEnabled = true;
        Progress.Visibility = Visibility.Collapsed;
        StatusText.Text = message;
        StatusText.Foreground = (System.Windows.Media.Brush)FindResource("MagentaBrush");
        UpdateButton.Content = L.T("FÖRSÖK IGEN", "TRY AGAIN");
    }
}
