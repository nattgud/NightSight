using NightSight.Core.Monitoring;
using NightSight.Core.Storage;
using Xunit;

namespace NightSight.Core.Tests;

public class NotificationTypesTests
{
    [Fact]
    public void CanBeTurnedOffByTypeAndAltogether()
    {
        var s = new MonitorSettings();
        Assert.All(NotificationTypes.All, t => Assert.True(s.Shows(t)));
        s.MutedNotifications.Add(NotificationTypes.Games);
        Assert.Equal([NotificationTypes.Games], NotificationTypes.All.Where(t => !s.Shows(t)));
        s.NotificationsEnabled = false;
        Assert.All(NotificationTypes.All, t => Assert.False(s.Shows(t)));
    }

    [Fact]
    public void EveryAlertHasAType() => Assert.All(Enum.GetValues<AlertKind>(), k => Assert.Contains(NotificationTypes.Of(k), NotificationTypes.All));
}
