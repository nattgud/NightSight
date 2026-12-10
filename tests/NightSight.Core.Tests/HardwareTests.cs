using NightSight.Core.Checks;
using NightSight.Core.Hardware;
using NightSight.Core.Models;
using NightSight.Core.Platform;
using Xunit;

namespace NightSight.Core.Tests;

public class HardwareTests : SwedishTest
{
    [Fact]
    public void Memory_modules_with_same_slot_name_are_numbered()
    {
        var wmi = new FakeWmi().Add("Win32_PhysicalMemory",
            Fake.Row(("Capacity", 8589934592L), ("Speed", 5600L), ("ConfiguredClockSpeed", 4800L), ("DeviceLocator", "DIMM 0"), ("Manufacturer", "Micron Technology"), ("PartNumber", "MTC4C10163S1SC56BD1  "), ("SMBIOSMemoryType", 34L)),
            Fake.Row(("Capacity", 8589934592L), ("Speed", 5600L), ("ConfiguredClockSpeed", 4800L), ("DeviceLocator", "DIMM 0"), ("Manufacturer", "Micron Technology"), ("PartNumber", "MTC4C10163S1SC56BD1"), ("SMBIOSMemoryType", 34L)));
        var rows = HardwareInventory.Memory(wmi);
        Assert.Equal("16 GB · 2 moduler", rows[0].Value);
        Assert.Equal("Modul 1", rows[1].Label);
        Assert.Contains("DDR5", rows[1].Value);
        Assert.Contains("4800 MT/s (klarar 5600)", rows[1].Value);
    }

    [Fact]
    public void Placeholder_vendor_strings_are_hidden()
    {
        var wmi = new FakeWmi()
            .Add("Win32_PhysicalMemory", Fake.Row(("Capacity", 17179869184L), ("DeviceLocator", "ChannelA-DIMM0"), ("Manufacturer", "Unknown"), ("PartNumber", null)))
            .Add("Win32_BaseBoard", Fake.Row(("Manufacturer", "To Be Filled By O.E.M."), ("Product", "Default string")));
        var mem = HardwareInventory.Memory(wmi);
        Assert.DoesNotContain("Unknown", mem[1].Value);
        Assert.Empty(HardwareInventory.Board(wmi));
    }

    [Fact]
    public void Collect_never_throws_and_marks_missing_data()
    {
        var sections = HardwareInventory.Collect(Fake.Context());
        Assert.Contains(sections, s => s.Key == "cpu" && s.Rows.Single().Value == HardwareInventory.Unreadable);
    }

    private static NvGpu Gpu(int? core, int? mem) => new("NVIDIA GeForce RTX 4070", 4, 4, 16, 16, null, null, 60, 10, false,
        new NvGpuClocks(1500, 2800, 10000, 10501, 40, 50, 200, core, mem, "566.36"));

    [Fact]
    public void Offset_text_handles_missing_zero_and_positive()
    {
        Assert.Contains("Kunde inte läsas", HardwareInventory.OffsetText(Gpu(null, null).Clocks!));
        Assert.Contains("fabriksinställning", HardwareInventory.OffsetText(Gpu(0, 0).Clocks!));
        Assert.Contains("+150 MHz", HardwareInventory.OffsetText(Gpu(150, 0).Clocks!));
    }

    [Fact]
    public async Task Stable_overclock_is_ok()
    {
        var gpu = new FakeGpu(); gpu.Gpus.Add(Gpu(150, 500));
        var r = await new GpuOverclockCheck(Fake.Context(gpu: gpu)).RunAsync();
        Assert.Equal(CheckStatus.Ok, r.Status);
    }

    [Fact]
    public async Task Overclock_with_driver_resets_is_flagged_and_names_the_tool()
    {
        var gpu = new FakeGpu(); gpu.Gpus.Add(Gpu(200, 0));
        var procs = new FakeProcesses(); procs.List.Add(new ProcInfo(1, "MSIAfterburner", null));
        var log = new FakeEventLog().Add("Display", 4101);
        var r = await new GpuOverclockCheck(Fake.Context(events: log, gpu: gpu, procs: procs)).RunAsync();
        Assert.Equal(CheckStatus.ImprovementPossible, r.Status);
        Assert.Contains(r.FixSteps, s => s.Contains("MSI Afterburner"));
    }

    [Fact]
    public async Task No_nvidia_card_hides_the_check()
    {
        var r = await new GpuOverclockCheck(Fake.Context()).RunAsync();
        Assert.True(r.Hidden);
    }
}
