using NightSight.Core.Models;
using Xunit;

namespace NightSight.Core.Tests;

public class VendorAppTests : SwedishTest
{
    [Fact]
    public void Only_installed_apps_get_buttons_and_links_are_rejected()
    {
        VendorApps.SetSource(() =>
        [
            ("Armoury Crate", "B9ECED6F.ArmouryCrate_qmba6cd70vzyy!App"),
            ("NVIDIA App", "com.nvidia.nvapp"),
            ("MSI Afterburner", "steam://rungameid/1"),
            ("CrystalDiskInfo", "C:\\Tools\\cdi.exe\" & calc"),
        ]);
        try
        {
            Assert.True(VendorApps.IsInstalled("armoury-crate"));
            Assert.True(VendorApps.IsInstalled("nvidia-app"));
            Assert.False(VendorApps.IsInstalled("msi-afterburner"));
            Assert.False(VendorApps.IsInstalled("crystaldiskinfo"));
            Assert.True(Shortcut.IsAllowedTarget("app:armoury-crate"));
            Assert.False(Shortcut.IsAllowedTarget("app:msi-center"));
            Assert.Contains(ShortcutCatalog.For("gpu-driver"), s => s.Target == "app:nvidia-app");
            Assert.DoesNotContain(ShortcutCatalog.For("gpu-driver"), s => s.Target == "app:armoury-crate");
        }
        finally
        {
            VendorApps.SetSource(() => []);
        }
    }
}
