using NightSight.Core.Models;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using NightSight.App.Services;
using NightSight.Core;
using NightSight.Core.Fixes;
using NightSight.Core.Hardware;
using NightSight.Core.Monitoring;

namespace NightSight.App.ViewModels;

/// <summary>
/// Hårdvarusidan. Inventeringen läses en gång när sidan öppnas; fläktar och klockfrekvenser
/// uppdateras var 3:e sekund, men bara medan sidan syns.
/// </summary>
public sealed partial class HardwareViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _liveBusy;

    public HardwareViewModel(AppServices services)
    {
        _services = services;
        _timer.Tick += (_, _) => _ = RefreshLiveAsync();
    }

    [ObservableProperty] private IReadOnlyList<HardwareSection> _sections = Array.Empty<HardwareSection>();
    [ObservableProperty] private IReadOnlyList<HardwareRow> _fans = Array.Empty<HardwareRow>();
    [ObservableProperty] private IReadOnlyList<HardwareRow> _clocks = Array.Empty<HardwareRow>();
    [ObservableProperty] private bool _loading;
    [ObservableProperty] private bool _noFans;
    [ObservableProperty] private IReadOnlyList<Shortcut> _fanApps = Array.Empty<Shortcut>();
    [ObservableProperty] private IReadOnlyList<Shortcut> _hardwareApps = Array.Empty<Shortcut>();

    // ---- Utökad hårdvaruläsning ----
    [ObservableProperty] private FpsHelperStatus? _extendedStatus;
    [ObservableProperty] private bool _extendedBusy;
    [ObservableProperty] private string? _extendedMessage;
    [ObservableProperty] private IReadOnlyList<HardwareRow> _extendedRows = Array.Empty<HardwareRow>();
    private int _extendedTries;

    public bool ExtendedOffered => SensorsHelper.IsShipped && ExtendedStatus is FpsHelperStatus.NotInstalled or FpsHelperStatus.Outdated;
    public bool ExtendedOn => ExtendedStatus == FpsHelperStatus.Ready;

    public string ExtendedText => ExtendedStatus == FpsHelperStatus.Outdated
        ? L.T("Sensorläsaren har uppdaterats och behöver godkännas en gång till.", "The sensor reader has been updated and needs to be approved once more.")
        : L.T("Läs processorns temperatur och effekt, och på många stationära datorer även moderkortets fläktar, temperaturer och spänningar. Då kan NightSight varna innan processorn blir så varm att den saktar ner. NightSight installerar den kostnadsfria drivrutinen PawnIO åt dig och läser bara av värden, inget ändras. Windows frågar om administratörsbehörighet en gång.",
              "Read the processor's temperature and power, and on many desktop PCs also the motherboard's fans, temperatures and voltages. NightSight can then warn before the processor gets so hot that it slows down. NightSight installs the free PawnIO driver for you and only reads values, nothing is changed. Windows asks for administrator permission once.");

    partial void OnExtendedStatusChanged(FpsHelperStatus? value)
    {
        OnPropertyChanged(nameof(ExtendedOffered));
        OnPropertyChanged(nameof(ExtendedOn));
        OnPropertyChanged(nameof(ExtendedText));
    }

    [RelayCommand]
    private Task EnableExtended() => RunExtended("install-sensors");

    [RelayCommand]
    private Task DisableExtended() => RunExtended("remove-sensors");

    private async Task RunExtended(string command)
    {
        if (ExtendedBusy) return;
        ExtendedBusy = true;
        ExtendedMessage = L.T("Arbetar… det kan ta någon minut.", "Working… this can take a minute.");
        try
        {
            var (outcome, result) = await new ElevatedRunner().RunAsync(command, Guid.NewGuid(), CancellationToken.None);
            ExtendedStatus = await Task.Run(SensorsHelper.Refresh);
            ExtendedRows = Array.Empty<HardwareRow>();
            _extendedTries = 0;
            ExtendedMessage = outcome switch
            {
                ElevationOutcome.Success => string.IsNullOrEmpty(result?.Message) ? null : result.Message,
                ElevationOutcome.Cancelled => L.T("Godkännandet avbröts – inget ändrades.", "The approval was cancelled – nothing was changed."),
                _ => result?.Message ?? L.T("Det gick inte. Försök igen, eller starta om datorn och försök sedan.", "It did not work. Try again, or restart the PC and then try."),
            };
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Den utökade hårdvaruläsningen kunde inte ändras");
            ExtendedMessage = L.T("Det gick inte. Försök igen.", "It did not work. Try again.");
        }
        finally
        {
            ExtendedBusy = false;
        }
    }

    /// <summary>De värden som säger något: temperaturer, processorns effekt och moderkortets namngivna spänningar.</summary>
    private static List<HardwareRow> RowsFrom(SensorReport report)
    {
        var rows = new List<HardwareRow>();
        if (report.CpuTempC is { } t)
        {
            rows.Add(new(L.T("Processor · temperatur", "Processor · temperature"), $"{t:0} °C" + (report.CpuLimitC is { } max ? L.T($" (saktar ner vid {max:0} °C)", $" (slows down at {max:0} °C)") : "")));
        }
        if (report.Values.FirstOrDefault(v => v is { Part: "Cpu", Type: "Power", Value: > 0 } && v.Name.Contains("Package", StringComparison.OrdinalIgnoreCase)) is { } power)
        {
            rows.Add(new(L.T("Processor · effekt", "Processor · power"), $"{power.Value:0} W"));
        }
        foreach (var v in report.Values.Where(v => v.Part == "Motherboard"))
        {
            // Namnlösa ingångar ("Temperature #3", "Voltage #5") är ofta oanslutna och skulle bara förvirra.
            if (v.Name.Contains('#')) continue;
            if (v is { Type: "Temperature", Value: > 5 and < 125 }) rows.Add(new(v.Name, $"{v.Value:0} °C"));
            else if (v is { Type: "Voltage", Value: > 0 }) rows.Add(new(v.Name, $"{v.Value:0.00} V"));
        }
        return rows;
    }

    public bool HasFanApps => FanApps.Count > 0;
    public bool HasHardwareApps => HardwareApps.Count > 0;

    partial void OnFanAppsChanged(IReadOnlyList<Shortcut> value) => OnPropertyChanged(nameof(HasFanApps));
    partial void OnHardwareAppsChanged(IReadOnlyList<Shortcut> value) => OnPropertyChanged(nameof(HasHardwareApps));

    [RelayCommand]
    private static void OpenApp(string? target) => ShortcutLauncher.Open(target);

    public async void Show()
    {
        _timer.Start();
        if (Sections.Count == 0)
        {
            var apps = Task.Run(() => (VendorApps.For(VendorApps.Use.Fans), VendorApps.For(VendorApps.Use.Overclock, VendorApps.Use.Monitoring, VendorApps.Use.Drivers)));
            await Reload();
            (FanApps, HardwareApps) = await apps;
        }
        _ = RefreshLiveAsync();
    }

    public void Hide()
    {
        _timer.Stop();
        if (!_services.Monitor.IsRunning) _services.Monitor.ReleaseStandaloneSensors();
    }

    [RelayCommand]
    private async Task Reload()
    {
        if (Loading) return;
        Loading = true;
        try
        {
            Sections = (await Task.Run(() => HardwareInventory.Collect(_services.Ctx)))
                .Select(x => x with { Title = x.Title.ToUpper(L.Culture) }).ToList();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Hårdvaruinventeringen misslyckades");
        }
        finally
        {
            Loading = false;
        }
    }

    private static string ShortGpu(string name) =>
        name.Replace("NVIDIA ", "").Replace("GeForce ", "").Replace(" Laptop GPU", "").Trim();

    private async Task RefreshLiveAsync()
    {
        if (_liveBusy) return;
        _liveBusy = true;
        try
        {
            var sensors = _services.Monitor.Sensors;
            var (fans, clocks, status, extended) = await Task.Run(() =>
            {
                var f = new List<HardwareRow>();
                var st = SensorsHelper.Status;
                var ext = st == FpsHelperStatus.Ready ? sensors.ReadExtended() : null;
                foreach (var fan in ext?.Values.Where(v => v is { Part: "Motherboard", Type: "Fan", Value: > 0 and < 30000 }) ?? [])
                {
                    f.Add(new HardwareRow($"{fan.Device} · {fan.Name}", $"{fan.Value:0} RPM"));
                }
                foreach (var fan in sensors.ReadFans())
                {
                    var value = fan.Rpm is { } rpm ? $"{rpm:0} RPM" : fan.Percent is { } p ? $"{p:0} %" : HardwareInventory.Unreadable;
                    f.Add(new HardwareRow($"{fan.Device} · {fan.Name}", value));
                }
                var c = new List<HardwareRow>();
                foreach (var g in _services.Ctx.Gpu.GetNvidiaGpus())
                {
                    if (g.Clocks is not { } k) continue;
                    var gn = ShortGpu(g.Name);
                    if (k.CoreMhz is { } core) c.Add(new(gn + L.T(" · kärna", " · core"), $"{core} MHz" + (k.CoreMaxMhz is { } m ? $" / {m} MHz" : "")));
                    if (k.MemoryMhz is { } mem) c.Add(new(gn + L.T(" · minne", " · memory"), $"{mem} MHz" + (k.MemoryMaxMhz is { } mm ? $" / {mm} MHz" : "")));
                    if (k.PowerWatts is { } w) c.Add(new(gn + L.T(" · effekt", " · power"), $"{w:0} W" + (k.PowerLimitWatts is { } pl ? $" / {pl:0} W" : "")));
                    if (k.FanPercent is { } fp) f.Add(new(gn + L.T(" · fläkt", " · fan"), $"{fp} %"));
                    c.Add(new(gn + L.T(" · överklockning", " · overclock"), HardwareInventory.OffsetText(k)));
                }
                foreach (var (device, name, mhz) in sensors.ReadClocks())
                {
                    c.Add(new($"{device} · {name}", $"{mhz:0} MHz"));
                }
                return (f, c, st, ext);
            });
            if (!ExtendedBusy)
            {
                ExtendedStatus = status;
                if (extended is not null) ExtendedRows = RowsFrom(extended);
                if (status == FpsHelperStatus.Ready && ExtendedRows.Count == 0 && ++_extendedTries == 8)
                {
                    ExtendedMessage ??= L.T("Inga värden kunde läsas. Din processor kan vara för ny för att stödjas ännu, eller så blockerar något drivrutinen. Starta om datorn och titta igen.",
                        "No values could be read. Your processor may be too new to be supported yet, or something is blocking the driver. Restart the PC and look again.");
                }
            }
            Fans = fans;
            Clocks = clocks;
            NoFans = fans.Count == 0;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Livevärden kunde inte läsas");
        }
        finally
        {
            _liveBusy = false;
        }
    }
}
