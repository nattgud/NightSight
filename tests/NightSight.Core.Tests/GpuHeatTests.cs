using NightSight.Core.Platform.Windows;
using Xunit;

namespace NightSight.Core.Tests;

public class GpuHeatTests
{
    [Theory]
    [InlineData(true, false, 10, 65, false)]   // signal på ett svalt kort: falskt larm
    [InlineData(true, false, 3, 72, true)]     // nära gränsen, före nödbromsen
    [InlineData(true, false, -1, 76, true)]
    [InlineData(false, false, 0, 75, false)]   // varmt men inte bromsat
    [InlineData(false, true, 20, 55, true)]    // nödbromsen räknas alltid
    [InlineData(true, false, null, 65, false)] // okänd gräns
    [InlineData(true, false, null, 82, true)]
    [InlineData(true, false, null, null, false)]
    public void OnlyCountsHeatNearTheLimit(bool soft, bool hard, int? margin, int? temp, bool expected) =>
        Assert.Equal(expected, NvmlGpuApi.SlowedByHeat(soft, hard, margin, temp));
}
