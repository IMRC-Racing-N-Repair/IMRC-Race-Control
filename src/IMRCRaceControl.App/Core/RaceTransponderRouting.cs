using IMRCRaceControl.Models;

namespace IMRCRaceControl.Core;

/// <summary>Race detection is scoped to the enabled entrants on track, never the global driver registry.</summary>
public static class RaceTransponderRouting
{
    public static bool CanRoute(bool recall, RaceState state, EventSessionStatus? sessionStatus,
        IEnumerable<RacerEntry> racers) =>
        !recall && state != RaceState.Complete &&
        sessionStatus is not (EventSessionStatus.Completed or EventSessionStatus.Skipped) &&
        racers.Any(r => r.Enabled);

    public static bool HasTag(string? tags, string transponderId) =>
        !string.IsNullOrWhiteSpace(transponderId) &&
        (tags ?? "").Split(new[] {';', ',', ' '}, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains(transponderId.Trim(), StringComparer.OrdinalIgnoreCase);

    public static RacerEntry? FindCar(IEnumerable<RacerEntry> racers, string transponderId) =>
        racers.FirstOrDefault(r => r.Enabled && HasTag(r.TransponderId, transponderId));

    public static RacerEntry? DuplicateOwner(IEnumerable<RacerEntry> racers, RacerEntry target, string transponderId) =>
        racers.FirstOrDefault(r => r.CarNumber != target.CarNumber && HasTag(r.TransponderId, transponderId));

    // Update the saved entrant for this exact car, including a combined-race
    // runtime entrant and its original class session. Do not change other classes.
    public static void SaveRaceTag(EventSessionDefinition? session, RacerEntry racer, string tag)
    {
        racer.TransponderId = tag;
        var entrant = session?.Entrants.FirstOrDefault(e => e.CarNumber == racer.CarNumber &&
            string.Equals(e.DriverId, racer.DriverId, StringComparison.OrdinalIgnoreCase));
        if (entrant is null) return;
        entrant.TransponderId = tag;
        if (session!.IsCombinedRace)
        {
            var member = session.CombinedMembers.FirstOrDefault(m => m.Id == entrant.SourceSessionId);
            var original = member?.Entrants.FirstOrDefault(e => e.CarNumber == entrant.SourceCarNumber &&
                string.Equals(e.DriverId, racer.DriverId, StringComparison.OrdinalIgnoreCase));
            if (original is not null) original.TransponderId = tag;
        }
    }

    // Spectator display is passive; editing dialogs and other operator tools block
    // automatic popups. The queue itself is not affected by window visibility.
    public static bool CanAutoShow(bool mainActive, bool spectatorActive, bool mainEnabled, bool toolOpen) =>
        (mainActive || spectatorActive) && mainEnabled && !toolOpen;
}
