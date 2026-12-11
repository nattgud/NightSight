namespace NightSight.Core.Models;

/// <summary>Resultatet av en kontroll.</summary>
public enum CheckStatus
{
    Ok,
    ImprovementPossible,
    Problem,
    Undetermined,
}

public enum Severity
{
    Info = 0,
    Low = 1,
    Medium = 2,
    High = 3,
}

public static class Categories
{
    public static string HardwareBios => L.T("Hårdvara och BIOS", "Hardware and BIOS");
    public static string Laptop => L.T("Bärbar dator", "Laptop");
    public static string Storage => L.T("Lagring", "Storage");
    public static string DriversSystem => L.T("Drivrutiner och system", "Drivers and system");
    public static string Background => L.T("Bakgrundsprogram", "Background programs");
    public static string Network => L.T("Nätverk", "Network");
    public static string Security => L.T("Säkerhet kontra prestanda", "Security vs. performance");
    public static string Settings => L.T("Windows-inställningar", "Windows settings");
    public static string EventLog => L.T("Händelseloggen", "Event log");
    public static string Exposure => L.T("Är datorn öppen utåt?", "Is the PC exposed?");
    public static string Threats => L.T("Dolda hot", "Hidden threats");

    public static string[] Order =>
    [
        Settings, HardwareBios, Laptop, Storage, DriversSystem, Background, Network, EventLog, Exposure, Threats, Security,
    ];
}

/// <summary>Ett fynd från en kontroll, på enkel svenska.</summary>
public sealed record CheckResult
{
    public required string CheckId { get; init; }
    public required string Category { get; init; }
    public required string Title { get; init; }
    public required CheckStatus Status { get; init; }
    public Severity Severity { get; init; } = Severity.Info;

    /// <summary>Kort sammanfattning som visas i listan.</summary>
    public string Summary { get; init; } = "";

    /// <summary>Vad det är och varför det spelar roll.</summary>
    public string Explanation { get; init; } = "";

    public string? Measured { get; init; }
    public string? Expected { get; init; }

    /// <summary>Numrerade steg: "Så fixar du det".</summary>
    public IReadOnlyList<string> FixSteps { get; init; } = Array.Empty<string>();

    /// <summary>Knappar som öppnar rätt ställe direkt (Windows-verktyg, inställningssidor eller andra fynd).</summary>
    public IReadOnlyList<Shortcut> Shortcuts { get; init; } = Array.Empty<Shortcut>();

    public string? LinkUrl { get; init; }
    public string? LinkText { get; init; }

    /// <summary>Sant om fyndet kan åtgärdas av en automatisk åtgärd (fas 1).</summary>
    public bool AutoFixAvailable { get; init; }

    /// <summary>Sant om kontrollen inte gäller den här datorn (t.ex. batteri på stationär dator). Visas inte.</summary>
    public bool Hidden { get; init; }

    public static CheckResult Undetermined(ICheck check, string reason) => new()
    {
        CheckId = check.Id,
        Category = check.Category,
        Title = check.Title,
        Status = CheckStatus.Undetermined,
        Severity = Severity.Info,
        Summary = reason,
        Explanation = L.T("NightSight kunde inte läsa den här informationen på din dator. Det betyder inte att något är fel.", "NightSight could not read this information on your PC. That does not mean anything is wrong."),
    };
}

/// <summary>En rad i förhandsvisningen av en automatisk åtgärd.</summary>
public sealed record FixPreviewItem(string What, string From, string To);

public sealed record FixPreview(string CheckId, string Title, IReadOnlyList<FixPreviewItem> Items, string? Note = null, bool RequiresAdmin = false);

public enum ChangeState
{
    PendingConfirmation,
    Applied,
    Undone,
    Failed,
    Expired,
}

/// <summary>En post i ändringshistoriken. OriginalValue innehåller allt som behövs för att ångra.</summary>
public sealed class ChangeRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string CheckId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public ChangeState State { get; set; } = ChangeState.Applied;

    /// <summary>JSON med ursprungsvärden (format bestäms av kontrollen).</summary>
    public string OriginalValue { get; set; } = "";

    /// <summary>JSON med de nya värdena.</summary>
    public string NewValue { get; set; } = "";

    public DateTimeOffset? UndoExpires { get; set; }
    public DateTimeOffset? UndoneAt { get; set; }
    public string? Message { get; set; }

    /// <summary>Beskrivningen och meddelandet på alla språk (tomt i historik från äldre versioner).</summary>
    public Dictionary<string, string> DescriptionTexts { get; set; } = new();
    public Dictionary<string, string> MessageTexts { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public string LocalDescription => DescriptionTexts.GetValueOrDefault(L.Current) ?? Description;

    [System.Text.Json.Serialization.JsonIgnore]
    public string? LocalMessage => MessageTexts.GetValueOrDefault(L.Current) ?? Message;

    /// <summary>Sätter beskrivningen på alla språk.</summary>
    public ChangeRecord Describe(Func<string> text)
    {
        DescriptionTexts = L.InAll(text);
        Description = text();
        return this;
    }

    /// <summary>Sätter meddelandet på alla språk.</summary>
    public ChangeRecord SetMessage(Func<string> text)
    {
        MessageTexts = L.InAll(text);
        Message = text();
        return this;
    }

    public bool CanUndo => State == ChangeState.Applied && (UndoExpires is null || UndoExpires > DateTimeOffset.Now);
}

public sealed class FixException : Exception
{
    public FixException(string userMessage, Exception? inner = null) : base(userMessage, inner) { }
}
