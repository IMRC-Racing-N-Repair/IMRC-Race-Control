using System.Globalization;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Core;

/// <summary>Best qualifying runs from distinct rounds, ranked by total laps then elapsed time.</summary>
public static class OverallQualifyingSeed
{
    public sealed record Run(string DriverId, string Name, int Laps, double Elapsed, double BestLap, int Round)
    {
        public string Rounds { get; init; } = $"Q{Round}";
        public string TotalTime => Elapsed == double.MaxValue ? "—" : RaceEngine.FormatElapsed(TimeSpan.FromSeconds(Elapsed));
        public string LapsTime => $"{Laps} / {TotalTime}";
    }

    public static List<SessionEntrant> SortEntrants(IEnumerable<EventSessionDefinition> sessions,
        string classId, IEnumerable<SessionEntrant> entrants, int? beforeRound = null, int? onlyRound = null)
    {
        var order = BestRuns(sessions, classId, beforeRound, onlyRound)
            .Select((run, index) => (run.DriverId, index))
            .ToDictionary(x => x.DriverId, x => x.index, StringComparer.OrdinalIgnoreCase);
        return entrants.OrderBy(e => order.TryGetValue(e.DriverId, out var rank) ? rank : int.MaxValue)
            .ThenBy(e => e.SeedRank <= 0 ? int.MaxValue : e.SeedRank)
            .ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<string> BestRunOrder(IEnumerable<EventSessionDefinition> sessions, string classId, int? beforeRound = null) =>
        BestRuns(sessions, classId, beforeRound).Select(run => run.DriverId).ToList();

    public static List<Run> BestRuns(IEnumerable<EventSessionDefinition> sessions, string classId,
        int? beforeRound = null, int? onlyRound = null)
    {
        var source = sessions.ToList();
        var count = onlyRound.HasValue ? 1 : CountBest(source,classId);
        var runs = source
            .Where(s => s.SessionType == SessionType.Qualifying &&
                        string.Equals(s.ClassId, classId, StringComparison.OrdinalIgnoreCase) &&
                        s.ProgressStatus == EventSessionStatus.Completed &&
                        (!beforeRound.HasValue || s.Round < beforeRound.Value) &&
                        (!onlyRound.HasValue || s.Round == onlyRound.Value))
            .SelectMany(session => session.Entrants
                .Where(e => !string.IsNullOrWhiteSpace(e.DriverId) &&
                            !e.DriverId.StartsWith("unknown:", StringComparison.OrdinalIgnoreCase))
                .Select(entrant =>
                {
                    var result = session.Results.FirstOrDefault(r => r.CarNumber == entrant.CarNumber);
                    var laps = session.Laps.Where(l => l.CarNumber == entrant.CarNumber)
                        .OrderBy(l => l.LapNumber).ToList();
                    return new Run(entrant.DriverId, entrant.DisplayName,
                        result?.Laps ?? laps.Count,
                        laps.LastOrDefault()?.Elapsed.TotalSeconds ?? ParseSeconds(result?.TotalTime),
                        laps.Count == 0 ? ParseSeconds(result?.BestLap) : laps.Min(l => l.LapTime.TotalSeconds),
                        session.Round);
                }))
            .Where(p => p.Laps > 0);
        return Rank(runs,count);
    }

    public static int CountBest(IEnumerable<EventSessionDefinition> sessions,string classId) =>
        Math.Clamp(sessions.FirstOrDefault(s => s.SessionType == SessionType.Qualifying &&
            string.Equals(s.ClassId,classId,StringComparison.OrdinalIgnoreCase))?.QualifyingCountBest ?? 1,1,99);

    public static List<Run> Rank(IEnumerable<Run> runs,int count)
    {
        count = Math.Clamp(count,1,99);
        return runs.GroupBy(p => p.DriverId, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var best = g.OrderByDescending(p => p.Laps).ThenBy(p => p.Elapsed)
                    .ThenBy(p => p.BestLap).ThenBy(p => p.Round).DistinctBy(p => p.Round).Take(count).ToList();
                if (best.Count == 1) return best[0];
                var elapsed = best.Any(r => r.Elapsed == double.MaxValue) ? double.MaxValue :
                    best.Sum(r => Math.Round(r.Elapsed, 6, MidpointRounding.AwayFromZero));
                return best[0] with { Laps = best.Sum(r => r.Laps), Elapsed = elapsed == double.MaxValue ? elapsed : Math.Round(elapsed,6),
                    BestLap = best.Min(r => r.BestLap), Rounds = string.Join("+",best.OrderBy(r => r.Round).Select(r => $"Q{r.Round}")) };
            })
            .OrderByDescending(p => p.Laps).ThenBy(p => p.Elapsed)
            .ThenBy(p => p.BestLap).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.DriverId, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static double ParseSeconds(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return double.MaxValue;
        double total = 0;
        foreach (var part in text.Split(':'))
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
                !double.IsFinite(value) || value < 0) return double.MaxValue;
            total = total * 60 + value;
        }
        return total > 0 && total < TimeSpan.MaxValue.TotalSeconds ? total : double.MaxValue;
    }

    public static bool IsRanked(QualificationOrder order) =>
        order is QualificationOrder.PracticeResults or QualificationOrder.SeedingResults or QualificationOrder.Ranked or QualificationOrder.PreviousRound or QualificationOrder.OverallRoundResults;

    // Slowest group runs first, but the fastest driver in every group is car 1.
    // Random/manual modes preserve their original order.
    public static List<List<T>> SplitHeats<T>(IEnumerable<T> ordered, int capacity, bool ranked)
    {
        var entrants = ordered.ToList();
        if (entrants.Count == 0) return [];
        if (ranked) entrants.Reverse();
        var count = (int)Math.Ceiling(entrants.Count / (double)Math.Clamp(capacity, 1, 30));
        var baseSize = entrants.Count / count;
        var extra = entrants.Count % count;
        var offset = 0;
        var groups = new List<List<T>>();
        for (var heat = 0; heat < count; heat++)
        {
            var size = baseSize + (heat < extra ? 1 : 0);
            var group = entrants.Skip(offset).Take(size).ToList();
            if (ranked) group.Reverse();
            groups.Add(group);
            offset += size;
        }
        return groups;
    }
}
