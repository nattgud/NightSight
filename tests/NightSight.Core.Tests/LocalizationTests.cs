using Xunit;

namespace NightSight.Core.Tests;

public class LocalizationTests
{
    [Fact]
    public void Set_switches_language_and_culture()
    {
        L.Set(L.English);
        Assert.Equal("en", L.T("sv", "en"));
        Assert.Equal("en-GB", L.Culture.Name);
        L.Set(L.Swedish);
        Assert.Equal("sv", L.T("sv", "en"));
        Assert.Equal("sv-SE", L.Culture.Name);
    }

    [Fact]
    public void Unknown_language_falls_back_to_system_language_without_throwing()
    {
        L.Set("xx");
        Assert.Contains(L.Current, new[] { L.Swedish, L.English });
        L.Set(null);
        Assert.Contains(L.Current, new[] { L.Swedish, L.English });
    }
}
