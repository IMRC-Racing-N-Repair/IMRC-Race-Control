using IMRCRaceControl.Models;

namespace IMRCRaceControl.Core;

public static class RaceDirectorAdvance
{
    public static int ElapsedSeconds(DateTimeOffset completed, DateTimeOffset now) =>
        Math.Max(0, (int)(now - completed).TotalSeconds);

    public static bool IsDue(int elapsed, bool enabled, int delaySeconds) =>
        enabled && elapsed >= Math.Clamp(delaySeconds, 15, 600);

    public static EventSessionDefinition? NextPending(IEnumerable<EventSessionDefinition> queue, string completedId)
    {
        var sessions = queue.ToList();
        var index = sessions.FindIndex(s => string.Equals(s.Id, completedId, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? null : sessions.Skip(index + 1)
            .FirstOrDefault(s => s.ProgressStatus is EventSessionStatus.Planned or EventSessionStatus.Loaded);
    }
}

/// <summary>Monotonic inter-race delay, independently adjustable from race timing.</summary>
public sealed class RaceDirectorCountdown
{
    private long _deadline;
    private int? _previous;
    public RaceDirectorCountdown(long now, int delaySeconds)
        => _deadline = now + Math.Clamp(delaySeconds, 15, 600) * 1000L;

    public int RemainingSeconds(long now) => (int)Math.Clamp(Math.Ceiling((_deadline - now) / 1000.0), 0, int.MaxValue);

    public bool TryExtend(long now, int seconds)
    {
        if (seconds is not (5 or 15) || RemainingSeconds(now) == 0) return false;
        _deadline += seconds * 1000L;
        // Re-arm any milestones that the extension moved back above (or onto).
        _previous = RemainingSeconds(now) + 1;
        return true;
    }

    public int? AdvanceAnnouncement(long now, IEnumerable<int>? milestones, bool enabled, bool announceInitial)
    {
        var remaining = RemainingSeconds(now);
        var previous = _previous;
        _previous = remaining;
        if (!enabled || remaining == 0) return null;
        if (previous is null && announceInitial) return remaining;
        // If a dispatcher tick was delayed, announce the actual time, not a
        // backlog of thresholds that are already in the past.
        var crossed = (milestones ?? []).Any(value => value >= remaining &&
            (previous is null ? value == remaining : value < previous.Value));
        return crossed ? remaining : null;
    }

    public static bool TryParseMilestones(string? text, out List<int> seconds)
    {
        seconds = [];
        if (string.IsNullOrWhiteSpace(text)) return true;
        foreach (var part in text.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, out var value) || value is < 1 or > 600)
                return false;
            if (!seconds.Contains(value)) seconds.Add(value);
        }
        seconds.Sort((a, b) => b.CompareTo(a));
        return true;
    }

    public static string Clock(int remaining) => $"{remaining / 60}:{remaining % 60:00}";

    // A blocked save/dialog must not consume the next racer's check-in window.
    public void EnsurePreloadWindow(long now)
    {
        if (RemainingSeconds(now) >= 15) return;
        _deadline = now + 15000L;
        _previous = 16;
    }

    public static bool TryParseDelay(string? text, out int seconds)
    {
        seconds = 0;
        var parts = (text ?? "").Trim().Split(':');
        if (parts.Length == 1) return int.TryParse(parts[0], out seconds) && seconds is >= 15 and <= 600;
        if (parts.Length != 2 || !int.TryParse(parts[0], out int minutes) ||
            !int.TryParse(parts[1], out int remainder) || minutes is < 0 or > 10 || remainder is < 0 or > 59)
            return false;
        seconds = minutes * 60 + remainder;
        return seconds is >= 15 and <= 600;
    }

    public static bool ShouldPreload(int remaining, bool nextLoaded) => !nextLoaded && remaining <= 15;

    public static string Announcement(int remaining, bool autoStart = false)
    {
        int minutes = remaining / 60, seconds = remaining % 60;
        var parts = new List<string>();
        if (minutes > 0) parts.Add($"{minutes} {(minutes == 1 ? "minute" : "minutes")}");
        if (seconds > 0 || parts.Count == 0) parts.Add($"{seconds} {(seconds == 1 ? "second" : "seconds")}");
        return string.Join(" and ", parts) + (autoStart ? " until the start of the next race." : " until the next race.");
    }
}
