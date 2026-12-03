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
