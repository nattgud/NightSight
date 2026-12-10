using NightSight.Core.Models;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using NightSight.App.Services;
using NightSight.Core;
using NightSight.Core.Hardware;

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
            var (fans, clocks) = await Task.Run(() =>
            {
                var f = new List<HardwareRow>();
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
                return (f, c);
            });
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
