using Xunit;
using NightSight.Core.Monitoring;
using NightSight.Core.Storage;

namespace NightSight.Core.Tests;

public class SensorReportTests
{
    private const string Intel = "S\tCpu\tIntel Core\tTemperature\tP-Core #1\t88\nS\tCpu\tIntel Core\tTemperature\tP-Core #1 Distance to TjMax\t12\nS\tCpu\tIntel Core\tTemperature\tCPU Package\t91.5\nL\t100\nEND\n";

    [Fact]
    public void Reads_temperature_and_limit()
    {
        var r = SensorReport.Parse(Intel)!;
        Assert.Equal(91.5, r.CpuTempC);
        Assert.Equal(100, r.CpuLimitC);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ERR\n")]
    [InlineData("S\tCpu\tX\tTemperature\tCPU Package\t91\n")] // avbrutet svar
    public void Incomplete_answer_is_ignored(string text) => Assert.Null(SensorReport.Parse(text));

    [Theory]
    [InlineData("S\tCpu\tAMD\tTemperature\tCore (Tctl/Tdie)\t0\nEND\n")] // 0 = kunde inte läsas
    [InlineData("S\tCpu\tAMD\tTemperature\nskräp\nL\t0\nEND\n")]
    [InlineData("S\tMotherboard\tX\tTemperature\tCPU Core\t60\nEND\n")]
    [InlineData("END\n")]
    public void Unreadable_temperature_is_null_not_a_guess(string text)
    {
        var r = SensorReport.Parse(text)!;
        Assert.Null(r.CpuTempC);
        Assert.Null(r.CpuLimitC);
    }

    [Theory]
    [InlineData("oem7.inf", true)]
    [InlineData("oem7.inf /force", false)]
    [InlineData("oem7.inf\n", false)]
    [InlineData("*", false)]
    [InlineData("usb.inf", false)]
    public void Only_real_package_names_are_removed(string name, bool ok) => Assert.Equal(ok, PawnIo.IsDriverPackageName(name));

    [Theory]
    [InlineData(100.0, 95, 96)]  // processorns egen gräns
    [InlineData(85.0, 95, 81)]
    [InlineData(null, 95, 95)]   // okänd gräns: inställningen
    [InlineData(100.0, 80, 80)]  // eget värde gäller alltid
    public void Warns_just_below_the_processors_own_limit(double? limit, int setting, double expected) =>
        Assert.Equal(expected, new SensorSnapshot(null, null, null, null, CpuLimitC: limit).CpuWarnAboveC(new MonitorSettings { CpuTempWarningC = setting }));
}
