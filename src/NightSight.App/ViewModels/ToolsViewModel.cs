using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NightSight.App.Services;
using NightSight.Core.Models;

namespace NightSight.App.ViewModels;

/// <summary>Sidan Verktyg: Windows inbyggda verktyg, grupperade, med en rad om vad varje verktyg är bra för.</summary>
public sealed partial class ToolsViewModel : ObservableObject
{
    private readonly IReadOnlyList<ToolGroup> _builtin;

    public ToolsViewModel()
    {
        _builtin = WindowsTools.All.GroupBy(t => t.Group)
            .Select(g => new ToolGroup(g.Key.ToUpper(NightSight.Core.L.Culture), g.ToList()))
            .ToList();
        _groups = _builtin;
        _ = LoadVendorAppsAsync();
    }

    [ObservableProperty] private IReadOnlyList<ToolGroup> _groups;

    /// <summary>Tillverkarprogram läses i bakgrunden och visas överst – bara de som är installerade.</summary>
    private async Task LoadVendorAppsAsync()
    {
        var apps = await Task.Run(VendorApps.InstalledApps);
        if (apps.Count == 0) return;
        var group = NightSight.Core.L.T("Dina program", "Your programs").ToUpper(NightSight.Core.L.Culture);
        var tools = apps.Select(a => new WindowsTools.Tool("app:" + a.Id, group, a.Name, VendorApps.Describe(a), "")).ToList();
        Groups = [new ToolGroup(group, tools), .. _builtin];
    }

    [RelayCommand]
    private static void Open(string? id) =>
        ShortcutLauncher.Open(id is not null && id.StartsWith("app:", StringComparison.Ordinal) ? id : "tool:" + id);
}

public sealed record ToolGroup(string Name, IReadOnlyList<WindowsTools.Tool> Tools);
