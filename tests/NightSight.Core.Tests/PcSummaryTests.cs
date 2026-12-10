using NightSight.Core.Analysis;
using NightSight.Core.Hardware;
using NightSight.Core.Models;
using Xunit;

namespace NightSight.Core.Tests;

public class PcSummaryTests : SwedishTest
{
    private static CheckResult R(string id, CheckStatus s, bool hidden = false) =>
        new() { CheckId = id, Category = "x", Title = id, Status = s, Hidden = hidden };

    [Fact]
    public void Worst_visible_result_wins()
    {
        var results = new[] { R("gpu-driver", CheckStatus.Ok), R("pcie-link", CheckStatus.ImprovementPossible), R("gpu-overclock", CheckStatus.Problem, hidden: true) };
        Assert.Equal((CheckStatus.ImprovementPossible, "pcie-link"), PcSummary.StatusFor(PcSummary.Gpu, results));
    }

    [Fact]
    public void No_related_results_gives_no_icon() => Assert.Null(PcSummary.StatusFor(PcSummary.Cpu, [R("gpu-driver", CheckStatus.Problem)]));

    [Fact]
    public void Every_mapped_check_exists()
    {
        var ids = CheckCatalog.Create(Fake.Context(), () => new(), () => new(), null!).Select(c => c.Id).ToHashSet();
        Assert.All(PcSummary.Checks.Values.SelectMany(x => x), id => Assert.Contains(id, ids));
    }

    [Fact]
    public void Memory_is_summarised_in_one_line()
    {
        var wmi = new FakeWmi().Add("Win32_PhysicalMemory",
            Fake.Row(("Capacity", 8589934592L), ("Speed", 5600L), ("ConfiguredClockSpeed", 4800L), ("DeviceLocator", "A"), ("SMBIOSMemoryType", 34L)),
            Fake.Row(("Capacity", 8589934592L), ("Speed", 5600L), ("ConfiguredClockSpeed", 4800L), ("DeviceLocator", "B"), ("SMBIOSMemoryType", 34L)));
        Assert.Equal("16 GB · DDR5 · 4800 MT/s", PcSummary.MemoryText(wmi));
    }

    [Fact]
    public void Missing_data_never_throws() =>
        Assert.All(PcSummary.Collect(Fake.Context()), r => Assert.False(string.IsNullOrWhiteSpace(r.Value)));

    [Fact]
    public void Laptop_model_is_short()
    {
        var wmi = new FakeWmi().Add("Win32_ComputerSystem", Fake.Row(("Manufacturer", "ASUSTeK COMPUTER INC."), ("Model", "ASUS TUF Gaming A15 FA507NVR_FA507NVR"), ("SystemFamily", "ASUS TUF Gaming A15")));
        Assert.Equal("ASUS TUF Gaming A15", PcSummary.ModelText(wmi));
        var msi = new FakeWmi().Add("Win32_ComputerSystem", Fake.Row(("Manufacturer", "Micro-Star International Co., Ltd."), ("Model", "Katana GF66 11UE"), ("SystemFamily", "Default string")));
        Assert.Equal("MSI Katana GF66 11UE", PcSummary.ModelText(msi));
    }
}
