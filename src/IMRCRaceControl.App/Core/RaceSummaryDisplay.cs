using IMRCRaceControl.Models;

namespace IMRCRaceControl.Core;

public static class RaceSummaryDisplay
{
    public static string Fastest(IEnumerable<StandingRow> standings)
    {
        var fastest = standings.Where(s => s.IsFastestLap && s.BestLap != "—").ToList();
        return fastest.Count == 0 ? "Fastest: —" : "Fastest: " + string.Join(" / ",
            fastest.Select(f => $"{f.BestLap} {f.DriverName}" +
                (string.IsNullOrWhiteSpace(f.BestLapNumber) || f.BestLapNumber == "—" ? "" : $" (L{f.BestLapNumber})")));
    }
}
