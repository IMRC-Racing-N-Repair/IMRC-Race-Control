namespace IMRCRaceControl.Models;

public sealed record PreRaceCue(int Seconds, string Message, bool Enabled = true);

public sealed record PreRaceSettings
{
    public int LeadSeconds { get; init; } = 1800;
    public int BetweenHeatSeconds { get; init; } = 180;
    public int CountdownSeconds { get; init; } = 5;
    public bool AfterAutoLoad { get; init; }
    public bool StartAtZero { get; init; }
    public List<PreRaceCue> Cues { get; init; } =
    [
        new(1800, "Next race in {time}. Please prepare for {race}."),
        new(1200, "{race} in {time}. Upcoming drivers are {drivers}."),
        new(600, "{time} until {race}. Drivers, please get ready."),
        new(180, "{time} to go. Drivers, move to your starting positions."),
        new(120, "Track open for warm-up. {time} until {race}.")
    ];

    public static string Clock(int seconds) => $"{seconds / 60:00}:{seconds % 60:00}";

    public static bool TryTime(string text, out int seconds)
    {
        seconds = 0;
        var parts = text.Trim().Split(':');
        int remainder = 0;
        if (parts.Length > 2 || !int.TryParse(parts[0], out var minutes) || minutes is < 0 or > 1440 ||
            parts.Length == 2 && (!int.TryParse(parts[1],out remainder) || remainder is < 0 or > 59)) return false;
        seconds = minutes * 60 + remainder;
        return seconds is >= 1 and <= 86400;
    }

    public string? Error()
    {
        if (LeadSeconds is < 1 or > 86400 || BetweenHeatSeconds is < 1 or > 86400)
            return "Enter a pre-race duration from 00:01 to 1440:00.";
        if (CountdownSeconds is < 0 or > 60 || CountdownSeconds > LeadSeconds || AfterAutoLoad && CountdownSeconds > BetweenHeatSeconds)
            return "Choose a final count of 0–60 seconds within each active duration.";
        if (Cues == null || Cues.Any(c => c == null || c.Seconds is < 1 or > 86400 ||
            c.Enabled && (string.IsNullOrWhiteSpace(c.Message) || c.Seconds <= CountdownSeconds)))
            return "Each enabled announcement needs a message and a time before the final count.";
        if (Cues.Where(c => c.Enabled).GroupBy(c => c.Seconds).Any(g => g.Count() > 1))
            return "Use a different time for each enabled announcement.";
        return null;
    }
}
