using NightSight.Core;
using NightSight.Core.Monitoring;
using System.Windows;
using Serilog;
using NightSight.App.Dialogs;
using NightSight.Updater;

namespace NightSight.App.Services;

/// <summary>
/// Söker efter uppdateringar vid start och var 6:e timme. Visar aldrig dialogen medan ett spel körs i helskärm.
/// </summary>
public sealed class UpdateCoordinator
{
    private readonly AppServices _services;
    private readonly TrayService _tray;
    private CancellationTokenSource? _cts;
    private bool _dialogOpen;

    public UpdateCoordinator(AppServices services, TrayService tray)
    {
        _services = services;
        _tray = tray;
    }

    public void Start()
    {
        if (!_services.Updates.IsInstalled)
        {
            Log.Information("Ingen installation hittades – automatiska uppdateringar är avstängda");
            return;
        }
        _cts = new CancellationTokenSource();
        _ = LoopAsync(_cts.Token);
    }

    public void Stop() => _cts?.Cancel();

    private async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), ct);
            while (!ct.IsCancellationRequested)
            {
                await CheckAndOfferAsync(manual: false, ct);
                await Task.Delay(UpdaterConstants.CheckInterval, ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Returnerar en text för inställningssidan.</summary>
    public async Task<string> CheckAndOfferAsync(bool manual, CancellationToken ct = default)
    {
        var result = await _services.Updates.CheckAsync(manual, ct);
        switch (result.Status)
        {
            case UpdateCheckStatus.Available:
                await OfferAsync(result.Update!, manual, ct);
                return L.T($"Version {result.Update!.Version} finns.", $"Version {result.Update!.Version} is available.");
            case UpdateCheckStatus.Postponed:
                return L.T($"Version {result.Update!.Version} finns, men du har valt att vänta med den.", $"Version {result.Update!.Version} is available, but you have chosen to wait with it.");
            case UpdateCheckStatus.UpToDate:
                return L.T("Du har den senaste versionen.", "You have the latest version.");
            default:
                return result.Message ?? L.T("Kunde inte kontrollera uppdateringar.", "Could not check for updates.");
        }
    }

    private async Task OfferAsync(AvailableUpdate update, bool manual, CancellationToken ct)
    {
        if (!manual)
        {
            // Vänta tills inget spel körs i helskärm.
            while (_services.Activity.IsFullscreenAppRunning())
            {
                await Task.Delay(TimeSpan.FromMinutes(1), ct);
            }
            _tray.Notify(L.T("Ny version av NightSight", "New version of NightSight"), L.T($"Version {update.Version} finns. Klicka här för att läsa mer.", $"Version {update.Version} is available. Click here to read more."), "update", NotificationTypes.Updates, onClick: () => ShowDialog(update));
            // Avstängda uppdateringsnotiser: ingen ruta heller. Versionen finns kvar bland notiserna.
            if (!_services.Settings.Monitor.Shows(NotificationTypes.Updates)) return;
        }
        await Application.Current.Dispatcher.InvokeAsync(() => ShowDialog(update));
    }

    private void ShowDialog(AvailableUpdate update)
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        try
        {
            var dlg = new UpdateDialog(_services.Updates, update, _services.Version, () => _services.UpdateBackend.AppContentDir);
            var owner = Application.Current.MainWindow;
            if (owner is { IsVisible: true })
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            dlg.ShowDialog();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Uppdateringsdialogen kunde inte visas");
            DialogHost.Message(L.T("Uppdatering", "Update"), L.T("Uppdateringsdialogen kunde inte visas. Försök igen från Inställningar.", "The update dialog could not be shown. Try again from Settings."), MessageKind.Error);
        }
        finally
        {
            _dialogOpen = false;
        }
    }
}
