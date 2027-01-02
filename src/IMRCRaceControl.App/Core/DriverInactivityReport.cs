using IMRCRaceControl.Models;

namespace IMRCRaceControl.Core;

public sealed record InactiveDriverRow(string DriverId, string DriverName, string Nickname,
    DateTime LastRaced, int DaysInactive, string LastEvent, string LastClass, string LastTrack)
{
    public string LastRacedDisplay => UsDateText.Format(LastRaced);
}

/// <summary>One row per known driver whose most recent recorded competition predates the cutoff.</summary>
public static class DriverInactivityReport
{
    private sealed record RaceVisit(DateTime Date, DateTimeOffset Timestamp, int QueueOrder,
        string Event, string Class, string Track);

    public static IReadOnlyList<InactiveDriverRow> Find(IEnumerable<DriverProfile> drivers,
        IEnumerable<RaceDayEventDefinition> events, DateTime cutoff, DateTime today)
    {
        cutoff = cutoff.Date;
        today = today.Date;
        if (cutoff > today) throw new ArgumentOutOfRangeException(nameof(cutoff));

        var profiles = drivers.Where(d => !string.IsNullOrWhiteSpace(d.Id))
            .GroupBy(d => d.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var latest = new Dictionary<string, RaceVisit>(StringComparer.OrdinalIgnoreCase);

        foreach (var ev in events)
        {
            // Historical imports use the race day's calendar date, not the import/save timestamp.
            var date = ev.EventDate.Date;
            if (date > today) continue;
            foreach (var session in ev.Sessions)
            {
                if (session.ProgressStatus != EventSessionStatus.Completed ||
                    session.SessionType is not (SessionType.Qualifying or SessionType.Race or SessionType.Seeding))
                    continue;

                var didNotStart = session.Results.Where(r =>
                    r.Status.Trim().Equals("DNS", StringComparison.OrdinalIgnoreCase) ||
                    r.Status.Trim().Equals("Did not start", StringComparison.OrdinalIgnoreCase))
                    .Select(r => r.CarNumber).ToHashSet();
                var raced = session.Results.Where(r => r.Laps > 0).Select(r => r.CarNumber).ToHashSet();
                var starters = session.Entrants.GroupBy(e => e.CarNumber)
                    .Where(g => g.Count() == 1).Select(g => g.First())
                    .Where(e => !string.IsNullOrWhiteSpace(e.DriverId) && profiles.ContainsKey(e.DriverId)
                        && !didNotStart.Contains(e.CarNumber)).ToArray();
                // Some imported sessions contain lap history but have no complete result row.
                // Avoid traversing large lap collections when all known starters already have evidence.
                var missing = starters.Where(e => !raced.Contains(e.CarNumber)).Select(e => e.CarNumber).ToHashSet();
                if (missing.Count > 0)
                    foreach (var lap in session.Laps)
                        if (lap.LapNumber > 0 && lap.LapTime > TimeSpan.Zero && missing.Remove(lap.CarNumber))
                        {
                            raced.Add(lap.CarNumber);
                            if (missing.Count == 0) break;
                        }

                var visit = new RaceVisit(date, session.StartedAt ?? session.CompletedAt ?? DateTimeOffset.MinValue,
                    session.QueueOrder, ev.Name, session.ClassName, ev.Track?.Name ?? string.Empty);
                foreach (var entrant in starters)
                {
                    if (!raced.Contains(entrant.CarNumber)) continue;
                    if (!latest.TryGetValue(entrant.DriverId, out var previous) ||
                        visit.Date > previous.Date ||
                        (visit.Date == previous.Date && (visit.Timestamp > previous.Timestamp ||
                            (visit.Timestamp == previous.Timestamp && visit.QueueOrder >= previous.QueueOrder))))
                        latest[entrant.DriverId] = visit;
                }
            }
        }

        return latest.Where(pair => pair.Value.Date < cutoff)
            .Select(pair =>
            {
                var driver = profiles[pair.Key];
                var visit = pair.Value;
                return new InactiveDriverRow(driver.Id,
                    string.IsNullOrWhiteSpace(driver.FullName) ? driver.DisplayName : driver.FullName,
                    driver.Nickname, visit.Date, (today - visit.Date).Days, visit.Event, visit.Class, visit.Track);
            })
            .OrderBy(row => row.LastRaced).ThenBy(row => row.DriverName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(row => row.DriverId, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
