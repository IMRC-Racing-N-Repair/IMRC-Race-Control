using IMRCRaceControl.Models;

namespace IMRCRaceControl.Core;

public static class SeedingResults
{
    public static SeedingSettings RulesFor(IEnumerable<EventSessionDefinition> sessions, ClassDefinition cls) =>
        sessions.Where(s => s.ClassId == cls.Id && s.SessionType == SessionType.Seeding && s.SeedingRules != null)
            .MinBy(s => s.Round)?.SeedingRules ?? cls.Seeding;

    // Once S1 is scheduled, keep that event's rules for the rest of the series.
    public static int? NextRound(IReadOnlyList<EventSessionDefinition> sessions, ClassDefinition cls)
    {
        var rules = RulesFor(sessions, cls);
        if (!rules.Enabled) return null;
        var previous = sessions.Where(s => s.ClassId == cls.Id && s.SessionType == SessionType.Seeding)
            .Select(s => s.Round).DefaultIfEmpty(0).Max();
        return previous < rules.Rounds ? previous + 1 : null;
    }

    public static bool HasScoresForRoster(IEnumerable<EventSessionDefinition> sessions, ClassDefinition cls, IEnumerable<SessionEntrant> roster)
    {
        var ids = roster.Select(e => e.DriverId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Rank(sessions, cls.Id, RulesFor(sessions, cls)).Any(score => ids.Contains(score.DriverId));
    }

    public sealed record Score(string DriverId, string Name, int Laps, long Ticks, int Runs, string Rounds)
    {
        public string Display => (Laps > 0 ? $"{Laps} laps / " : "") + $"{TimeSpan.FromTicks(Ticks).TotalSeconds:0.000} s";
    }

    // Never join laps across heats, missing lap numbers or different drivers.
    private static Score? Measure(EventSessionDefinition heat, SessionEntrant entrant, SeedingSettings rules)
    {
        var metric = rules.Metric;
        var laps = heat.Laps.Where(l => l.CarNumber == entrant.CarNumber && l.LapNumber > 0)
            .GroupBy(l => l.LapNumber).OrderBy(g => g.Key)
            .Select(g => g.MaxBy(l => l.Sequence)!).Where(l => l.LapTime > TimeSpan.Zero).ToList();
        int n = SeedingSettings.RequiredLaps(metric,rules.AverageLaps);
        if (laps.Count < n) return null;
        long ticks;
        if (metric == SeedMetric.LapsTime)
            ticks = laps[^1].Elapsed.Ticks;
        else if (metric == SeedMetric.AverageAll)
            ticks = laps.Sum(l => l.LapTime.Ticks) / laps.Count;
        else if (metric is SeedMetric.Average3 or SeedMetric.Average5 or SeedMetric.AverageBest)
            ticks = laps.Select(l => l.LapTime.Ticks).Order().Take(n).Sum() / n;
        else
            ticks = Enumerable.Range(0, laps.Count - n + 1)
                .Where(i => laps[i+n-1].LapNumber - laps[i].LapNumber == n-1)
                .Select(i => laps.GetRange(i,n).Sum(l => l.LapTime.Ticks)).DefaultIfEmpty().Min();
        return ticks <= 0 ? null : new Score(entrant.DriverId, entrant.DisplayName,
            metric == SeedMetric.LapsTime ? laps.Count : 0, ticks, 1, heat.RoundLabel);
    }

    public static List<Score> Rank(IEnumerable<EventSessionDefinition> sessions, string classId, SeedingSettings rules) =>
        ScoreHeats(sessions.Where(s => s.SessionType == SessionType.Seeding && s.ClassId == classId), rules);

    public static List<Score> RankPractice(EventSessionDefinition session) =>
        session.SessionType == SessionType.ClassPractice && session.PracticeRanking is { } rules
            ? ScoreHeats([session], rules) : [];

    public static IEnumerable<EventSessionDefinition> PracticeSources(IEnumerable<EventSessionDefinition> sessions,
        string classId, IEnumerable<SessionEntrant> drivers)
    {
        var ids = drivers.Select(d => d.DriverId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return sessions.Where(s => s.ClassId == classId && RankPractice(s).Any(score => ids.Contains(score.DriverId)))
            .OrderByDescending(s => s.Round);
    }

    private static List<Score> ScoreHeats(IEnumerable<EventSessionDefinition> sessions, SeedingSettings rules)
    {
        var runs = from heat in sessions
                   where heat.ProgressStatus == EventSessionStatus.Completed
                   from entrant in heat.Entrants
                   where !string.IsNullOrWhiteSpace(entrant.DriverId) &&
                         !entrant.DriverId.StartsWith("unknown:", StringComparison.OrdinalIgnoreCase)
                   let score = Measure(heat, entrant, rules)
                   where score != null
                   select score;
        // Count at most one result per round. Full sets precede partial sets.
        return runs.GroupBy(s => s.DriverId, StringComparer.OrdinalIgnoreCase).Select(group =>
        {
            var best = group.OrderByDescending(r => r.Laps).ThenBy(r => r.Ticks).ThenBy(r => r.Rounds)
                .DistinctBy(r => r.Rounds).Take(Math.Max(1, rules.CountBest)).ToList();
            return best[0] with { Runs = best.Count, Laps = best.Sum(r => r.Laps),
                Ticks = best.Sum(r => r.Ticks) / (rules.Metric == SeedMetric.LapsTime ? 1 : best.Count),
                Rounds = string.Join(", ", best.Select(r => r.Rounds)) };
        }).OrderByDescending(s => s.Runs).ThenByDescending(s => s.Laps).ThenBy(s => s.Ticks)
          .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.DriverId, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<SessionEntrant> Order(IEnumerable<SessionEntrant> roster, List<Score> scores)
    {
        var ranks = scores.Select((s,i) => (s.DriverId,i)).ToDictionary(x => x.DriverId,x => x.i,StringComparer.OrdinalIgnoreCase);
        return roster.OrderBy(e => ranks.GetValueOrDefault(e.DriverId,int.MaxValue))
            .ThenBy(e => e.SeedRank > 0 ? e.SeedRank : int.MaxValue)
            .ThenBy(e => e.DisplayName,StringComparer.OrdinalIgnoreCase).ToList();
    }
}
