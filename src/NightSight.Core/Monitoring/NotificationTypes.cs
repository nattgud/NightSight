using NightSight.Core.Storage;

namespace NightSight.Core.Monitoring;

/// <summary>De typer av notiser som kan stängas av var för sig. Avstängda notiser sparas ändå i historiken.</summary>
public static class NotificationTypes
{
    public const string Security = "security", Temperature = "temperature", Errors = "errors", Programs = "programs",
        Daily = "daily", Games = "games", Updates = "updates", Power = "power";

    public static readonly IReadOnlyList<string> All = [Security, Temperature, Errors, Programs, Daily, Games, Updates, Power];

    public static string Of(AlertKind kind) => kind switch
    {
        AlertKind.Security => Security,
        AlertKind.CpuTemperature or AlertKind.GpuTemperature => Temperature,
        AlertKind.EventLog => Errors,
        AlertKind.DailyCheck => Daily,
        AlertKind.GameSession => Games,
        _ => Programs,
    };

    public static string Name(string type) => type switch
    {
        Security => L.T("Hot som Microsoft Defender hittat", "Threats found by Microsoft Defender"),
        Temperature => L.T("Höga temperaturer", "High temperatures"),
        Errors => L.T("Krascher och allvarliga fel", "Crashes and serious errors"),
        Programs => L.T("Program som belastar datorn", "Programs that strain the PC"),
        Daily => L.T("Nya problem från den dagliga kontrollen", "New problems from the daily check"),
        Games => L.T("Rapport efter spel", "Report after gaming"),
        Updates => L.T("Nya versioner av NightSight", "New versions of NightSight"),
        _ => L.T("Energischemat återställt", "Power plan restored"),
    };

    /// <summary>Ska en notis av den här typen visas på skärmen?</summary>
    public static bool Shows(this MonitorSettings s, string type) => s.NotificationsEnabled && !s.MutedNotifications.Contains(type);
}
