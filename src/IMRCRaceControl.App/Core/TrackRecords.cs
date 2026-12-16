using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Core;

public sealed record TrackRecordRow(int Rank, string Driver, int Laps, TimeSpan Time, DateTime Date, string Event)
{
    public string TimeDisplay => RaceEngine.FormatElapsed(Time);
    public string LapsTimeDisplay => $"{Laps} / {TimeDisplay}";
    public string DateDisplay => Date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
}

public sealed record TrackRecordClass(string Id, string Name, string Color, List<TrackRecordRow> Records, string Format = "");

public sealed record TrackRecordDayRow(string DriverKey, TrackRecordRow Record);
public sealed record TrackRecordDayGroup(string Id, string Name, string Color, string Format, DateTime Date, List<TrackRecordDayRow> Records);

public readonly record struct TrackRecordFormat(RaceFormat Format, int Target)
{
    public static TrackRecordFormat From(EventSessionDefinition session) =>
        From(session.RaceFormat, session.RaceMinutesOverride ?? 0, session.TargetLaps);
    public static TrackRecordFormat From(RaceFormat format, double minutes, int laps) =>
        new(format, format == RaceFormat.Laps ? Math.Max(0, laps) :
            double.IsFinite(minutes) && minutes > 0 && minutes <= int.MaxValue / 60d
                ? (int)Math.Round(minutes * 60) : 0);
    public string Label => Format == RaceFormat.Laps ? $"{Target} laps"
        : Target > 0 ? $"{Target / 60d:0.##} min timed" : "Timed · duration unknown";
}

public readonly record struct TrackRecordPerformance(int Laps, TimeSpan Time)
{
    public bool Beats(TrackRecordPerformance other) =>
        Laps > other.Laps || Laps == other.Laps && Time < other.Time;
}

public sealed record TrackRecordPeriod(string Id, string Name, DateTime? From, DateTime? Through)
{
    public bool Contains(DateTime eventDate) => (!From.HasValue || eventDate.Date >= From.Value.Date) &&
        (!Through.HasValue || eventDate.Date <= Through.Value.Date);
    public string DateLabel => From is null && Through is null ? "All dates" :
        $"{(From?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture) ?? "Beginning")} – {(Through?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture) ?? "Present")}";
}

public static class TrackRecords
{
    public static IReadOnlyList<TrackRecordPeriod> LayoutPeriods(TrackProfile track)
    {
        var boundaries=(track.RecordLayouts ?? []).Where(l=>l is not null && !string.IsNullOrWhiteSpace(l.Name) &&
            !string.IsNullOrWhiteSpace(l.Id) && l.EffectiveDate.Date>DateTime.MinValue.Date)
            .OrderBy(l=>l.EffectiveDate.Date).DistinctBy(l=>l.EffectiveDate.Date).ToList();
        var periods=new List<TrackRecordPeriod> { new("original","Original layout",null,
            boundaries.Count>0 ? boundaries[0].EffectiveDate.Date.AddDays(-1) : null) };
        for(int i=0;i<boundaries.Count;i++)
            periods.Add(new(boundaries[i].Id,boundaries[i].Name,boundaries[i].EffectiveDate.Date,
                i+1<boundaries.Count ? boundaries[i+1].EffectiveDate.Date.AddDays(-1) : null));
        return periods;
    }

    public static TrackRecordPeriod PeriodOn(TrackProfile track,DateTime date) =>
        LayoutPeriods(track).Last(p=>p.Contains(date));

    public static DateTime TodayAt(TrackProfile track)
    {
        try { return TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,TimeZoneInfo.FindSystemTimeZoneById(track.TimeZoneId)).Date; }
        catch (TimeZoneNotFoundException) { return DateTime.Today; }
        catch (InvalidTimeZoneException) { return DateTime.Today; }
        catch (ArgumentException) { return DateTime.Today; }
    }

    public static bool InDateRange(DateTime date,DateTime? from,DateTime? through) =>
        (!from.HasValue || date.Date>=from.Value.Date) && (!through.HasValue || date.Date<=through.Value.Date);

    private sealed record Performance(string ClassId, string ClassName, TrackRecordFormat Format,
        string DriverId, string Driver, TrackRecordPerformance Result, RaceDayEventDefinition Event);
    // Count saved result sessions without scanning every lap, so the operator can
    // distinguish a missing venue assignment from an ineligible race format.
    public static bool HasSavedRaceData(EventSessionDefinition s) =>
        s.ProgressStatus == EventSessionStatus.Completed &&
        (s.SessionType == SessionType.Qualifying || s.SessionType == SessionType.Race) &&
        (s.Laps.Count > 0 || s.Results.Count > 0);

    public static List<RaceDayEventDefinition> HistoricalAssignmentCandidates(string trackId, IEnumerable<RaceDayEventDefinition> events) =>
        events.Where(e => !string.Equals(e.Track?.Id, trackId, StringComparison.OrdinalIgnoreCase) &&
            e.Sessions.Any(HasSavedRaceData))
            .OrderByDescending(e => e.EventDate).ThenBy(e => e.Name).ToList();

    public static string DescribeHistory(string trackId, IEnumerable<RaceDayEventDefinition> events, bool includeMains, DateTime? from=null, DateTime? through=null)
    {
        var all = events.ToList();
        var assigned = all.Where(e => string.Equals(e.Track?.Id, trackId, StringComparison.OrdinalIgnoreCase) && InDateRange(e.EventDate,from,through)).ToList();
        var sessions = assigned.SelectMany(e => e.Sessions).Where(HasSavedRaceData).ToList();
        var qualifiers = sessions.Count(s => s.SessionType == SessionType.Qualifying);
        var mains = sessions.Count(s => s.SessionType == SessionType.Race);
        var unassigned = HistoricalAssignmentCandidates(trackId, all);
        var missing = unassigned.Count(e => string.IsNullOrWhiteSpace(e.Track?.Id));
        return $"{assigned.Count} assigned event(s), {qualifiers} completed qualifying race(s), {mains} completed main(s)" +
            (includeMains ? "." : " (mains excluded by record settings).") +
            $" {missing} historical event(s) without a venue; {unassigned.Count - missing} assigned to other venues.";
    }

    private static IEnumerable<Performance> Performances(string trackId, IEnumerable<RaceDayEventDefinition> events,
        IReadOnlySet<string>? excluded = null, bool includeMains = true, DateTime? from = null, DateTime? through = null)
    {
        foreach (var ev in events.Where(e => string.Equals(e.Track?.Id, trackId, StringComparison.OrdinalIgnoreCase) && InDateRange(e.EventDate,from,through)))
        foreach (var s in ev.Sessions.Where(s => s.ProgressStatus == EventSessionStatus.Completed &&
            (s.SessionType == SessionType.Qualifying || (includeMains && s.SessionType == SessionType.Race)) &&
            !string.IsNullOrWhiteSpace(s.ClassId) && !(excluded?.Contains(s.Id) ?? false)))
        {
            var format = TrackRecordFormat.From(s);
            var laps = s.Laps.Where(EligibleLap).GroupBy(l => l.CarNumber)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(l => l.LapNumber).ThenByDescending(l => l.Sequence).First());
            var entrants = s.Entrants.GroupBy(e => e.CarNumber).ToDictionary(g => g.Key, g => g.First());
            var results = s.Results.GroupBy(r => r.CarNumber).ToDictionary(g => g.Key, g => g.First());
            foreach (var car in laps.Keys.Union(results.Keys))
            {
                laps.TryGetValue(car, out var last);
                results.TryGetValue(car, out var row);
                entrants.TryGetValue(car, out var entrant);
                if (row?.Status is "DNF" or "DQ" or "DNS") continue;
                int count = row?.Laps ?? last?.LapNumber ?? 0;
                TimeSpan? time = last?.Elapsed;
                if ((time is null || time <= TimeSpan.Zero || last?.LapNumber != count) && row is not null)
                {
                    time = null; // A mismatched lap's elapsed time is not the saved result's time.
                    var parts = (row.TotalTime ?? "").Split(':');
                    double seconds = 0;
                    bool valid = true;
                    foreach (var part in parts)
                    {
                        if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n) || n < 0)
                        { valid = false; break; }
                        seconds = seconds * 60 + n;
                    }
                    if (valid && seconds > 0 && seconds < TimeSpan.MaxValue.TotalSeconds)
                        time = TimeSpan.FromSeconds(seconds);
                }
                if (count <= 0 || time is null || time <= TimeSpan.Zero) continue;
                var key = !string.IsNullOrWhiteSpace(entrant?.DriverId) ? entrant.DriverId : $"unknown:{ev.Id}:{s.Id}:{car}";
                yield return new(s.ClassId, s.ClassName, format, key,
                    entrant?.DisplayName ?? row?.DriverName ?? last?.DriverName ?? "Driver",
                    new(count, time.Value), ev);
            }
        }
    }

    public static List<TrackRecordClass> Calculate(TrackProfile track, IEnumerable<RaceDayEventDefinition> events,
        IEnumerable<ClassDefinition> classes, int count = 10, string? classId = null, bool includeUnracedClasses = true, bool includeMains = true, DateTime? from = null, DateTime? through = null)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count));
        var performance = Performances(track.Id, events, includeMains: includeMains, from:from, through:through).ToList();
        var discovered = performance.GroupBy(p => p.ClassId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().ClassName, StringComparer.OrdinalIgnoreCase);
        var catalog = classes.Where(c => includeUnracedClasses || discovered.ContainsKey(c.Id))
            .Select(c => (c.Id, c.Name, Color: c.PrintColor))
            .Concat(discovered.Select(k => (Id: k.Key, Name: k.Value, Color: "#DCE1E6")))
            .DistinctBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .Where(c => classId is null || string.Equals(c.Id, classId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c.Name).ThenBy(c => c.Id);
        var groups = performance.ToLookup(p => p.ClassId, StringComparer.OrdinalIgnoreCase);
        var records = new List<TrackRecordClass>();
        foreach (var cls in catalog)
        {
            var formats = groups[cls.Id].GroupBy(p => p.Format).OrderBy(p => p.Key.Format).ThenBy(p => p.Key.Target).ToList();
            if (formats.Count == 0) records.Add(new(cls.Id, cls.Name, cls.Color, []));
            foreach (var format in formats)
            {
                var best = format.GroupBy(p => p.DriverId, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(p => p.Result.Laps).ThenBy(p => p.Result.Time)
                        .ThenBy(p => p.Event.EventDate).First())
                    .OrderByDescending(p => p.Result.Laps).ThenBy(p => p.Result.Time)
                    .ThenBy(p => p.Event.EventDate).ThenBy(p => p.Driver, StringComparer.Ordinal)
                    .Take(count).Select((p, i) => new TrackRecordRow(i + 1, p.Driver, p.Result.Laps, p.Result.Time,
                        p.Event.EventDate, p.Event.Name)).ToList();
                records.Add(new(cls.Id, cls.Name, cls.Color, best, format.Key.Label));
            }
        }
        return records;
    }

    // Each day's three distinct best drivers suffice for any inclusive date range:
    // every omitted driver has at least three other drivers ahead on that same day.
    public static List<TrackRecordDayGroup> CalculateHistory(TrackProfile track, IEnumerable<RaceDayEventDefinition> events,
        IEnumerable<ClassDefinition> classes, bool includeMains = true)
    {
        var catalog=classes.GroupBy(c=>c.Id,StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g=>g.Key,g=>g.First(),StringComparer.OrdinalIgnoreCase);
        var archive=new List<TrackRecordDayGroup>();
        var byClass=Performances(track.Id,events,includeMains:includeMains).GroupBy(p=>p.ClassId,StringComparer.OrdinalIgnoreCase);
        foreach(var cls in byClass)
        {
            catalog.TryGetValue(cls.Key,out var definition);
            foreach(var day in cls.GroupBy(p=>(p.Format,Date:p.Event.EventDate.Date)))
            {
                var best=day.GroupBy(p=>p.DriverId,StringComparer.OrdinalIgnoreCase)
                    .Select(g=>g.OrderByDescending(p=>p.Result.Laps).ThenBy(p=>p.Result.Time).ThenBy(p=>p.Event.EventDate).First())
                    .OrderByDescending(p=>p.Result.Laps).ThenBy(p=>p.Result.Time).ThenBy(p=>p.Event.EventDate)
                    .ThenBy(p=>p.Driver,StringComparer.Ordinal).Take(3)
                    .Select((p,i)=>new TrackRecordDayRow(
                        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(p.DriverId.ToUpperInvariant()))),
                        new TrackRecordRow(i+1,p.Driver,p.Result.Laps,p.Result.Time,p.Event.EventDate,p.Event.Name))).ToList();
                archive.Add(new(definition?.Id??cls.Key,definition?.Name??cls.First().ClassName,
                    definition?.PrintColor??"#DCE1E6",day.Key.Format.Label,day.Key.Date,best));
            }
        }
        return archive.OrderBy(c=>c.Id,StringComparer.Ordinal).ThenBy(c=>c.Format,StringComparer.Ordinal).ThenBy(c=>c.Date).ToList();
    }

    public static DateTime? FirstRecordDate(TrackProfile track,IEnumerable<RaceDayEventDefinition> events,bool includeMains=true) =>
        Performances(track.Id,events,includeMains:includeMains).Select(p=>(DateTime?)p.Event.EventDate.Date).Min();

    public static Dictionary<string, TrackRecordPerformance> BestTimes(string trackId, IEnumerable<RaceDayEventDefinition> events,
        IReadOnlySet<string> excludedRaces, TrackRecordFormat format, bool includeMains = true, DateTime? from=null, DateTime? through=null) =>
        Performances(trackId, events, excludedRaces, includeMains, from, through).Where(p => p.Format == format)
            .GroupBy(p => p.ClassId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.Result.Laps)
                .ThenBy(p => p.Result.Time).First().Result, StringComparer.OrdinalIgnoreCase);

    internal static bool EligibleLap(LapRecord lap) => lap.LapNumber > 0 && lap.LapTime > TimeSpan.Zero;

    public static RaceReport Report(string trackName, IReadOnlyList<TrackRecordClass> classes, int count)
    {
        var report = new RaceReport { Title="Track records", Subtitle=$"{trackName} • Top {count} per class / format • Best laps/time per driver",
            EmptyMessage="No classes available. Add a class to start tracking records." };
        foreach (var c in classes)
            report.Sections.Add(new ReportSection(c.Name, ["Rank","Driver","Laps / Time","Event date","Event"],
                c.Records.Select(r => new[] { r.Rank.ToString(), r.Driver, r.LapsTimeDisplay, r.DateDisplay, r.Event }).ToList(),
                c.Records.Count == 0 ? "No completed race results recorded for this class at this track." : c.Format,
                RoundHeading: c.Format, ClassColor: c.Color));
        return report;
    }
}

public sealed record RaceTrackRecord(string Driver, string ClassName, int Laps, TimeSpan Time)
{
    public string Banner => $"NEW TRACK RECORD  •  {ClassName}  •  {Driver}  •  {Laps} / {RaceEngine.FormatElapsed(Time)}";
    public string Announcement(string spokenName) =>
        $"New track record for {ClassName}. {spokenName}, {Laps} laps in {Time.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture)} seconds.";
}

public sealed class TrackRecordRace(IReadOnlyDictionary<string, TrackRecordPerformance> previous)
{
    private readonly Dictionary<string, TrackRecordPerformance> _leaders = new(previous, StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _finished = [];
    public RaceTrackRecord? Latest { get; private set; }

    public void Reset()
    {
        Latest = null;
        _finished.Clear();
        _leaders.Clear();
        foreach (var item in previous) _leaders.Add(item.Key, item.Value);
    }

    public RaceTrackRecord? DriverFinished(LapRecord finish, string classId, string className, IEnumerable<LapRecord> accepted)
    {
        if (!finish.Finished || !TrackRecords.EligibleLap(finish) || finish.Elapsed <= TimeSpan.Zero ||
            !_finished.Add(finish.CarNumber) || !_leaders.TryGetValue(classId, out var record)) return null;
        var performance = new TrackRecordPerformance(finish.LapNumber, finish.Elapsed);
        if (!performance.Beats(record)) return null;
        _leaders[classId] = performance;
        return Latest = new(finish.DriverName, className, performance.Laps, performance.Time);
    }
}

