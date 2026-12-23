using System.Globalization;
using System.Text.RegularExpressions;
using IMRCRaceControl.Models;
namespace IMRCRaceControl.Core;
public sealed class RaceReport
{
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string EmptyMessage { get; set; } = "No results or lineups match this selection.";
    public bool IsLineup { get; set; }
    public LineupEventDetails? EventDetails { get; set; }
    public bool IsLapMatrix { get; set; }
    public List<ReportSection> Sections { get; } = [];
    public ReportSection? ResultsSummary { get; set; }
    public ReportSection? PriorQualifying { get; set; }
    public Dictionary<(int Section, int Lap, int Column), ReportLapDetail> LapDetails { get; } = [];
    public Dictionary<string, ReportTextStyle> TextStyles { get; } = new(StringComparer.Ordinal);
}
public sealed record LineupEventDetails(string EventName, string EventDate, int RegisteredDrivers, int ClassEntries);
public sealed record ReportLapDetail(int Position, string Pace, bool BestLap);
public sealed record ReportSection(string Title, string[] Columns, List<string[]> Rows, string Notes = "", string RoundHeading = "", string ClassColor = "#DCE1E6", int RaceNumber = 0)
{
    public ReportSection? ResultsSummary { get; init; }
    public ReportSection? PriorQualifying { get; init; }
}
public sealed record EventReportScope(SessionType? Type = null, int? Round = null)
{
    public string Label => Type == SessionType.ClassPractice ? $"Practice round {Round}" : Type == SessionType.Seeding ? (Round.HasValue ? $"Seeding round {Round}" : "Overall seeding") : Type == SessionType.Qualifying ? $"Qualifying round {Round}" : Type == SessionType.Race ? "Mains" : "All rounds / mains";
    public bool Matches(EventSessionDefinition session) =>
        (Type is null || session.SessionType == Type) && (Round is null || session.Round == Round);
    public static EventReportScope InitialSelection(IReadOnlyList<EventReportScope> choices, EventReportScope? previous = null) =>
        choices.FirstOrDefault(choice => choice == previous)
        ?? choices.FirstOrDefault(choice => choice.Type is not null)
        ?? new EventReportScope();

    public static List<EventReportScope> Available(RaceDayEventDefinition? raceEvent)
    {
        var choices = new List<EventReportScope> { new() };
        if (raceEvent is null) return choices;
        choices.AddRange(raceEvent.Sessions.Where(s => s.SessionType == SessionType.ClassPractice)
            .Select(s => s.Round).Distinct().Order().Select(round => new EventReportScope(SessionType.ClassPractice, round)));
        if (raceEvent.Sessions.Any(s => s.SessionType == SessionType.Seeding))
        {
            choices.Add(new(SessionType.Seeding));
            choices.AddRange(raceEvent.Sessions.Where(s => s.SessionType == SessionType.Seeding)
                .Select(s => s.Round).Distinct().Order().Select(round => new EventReportScope(SessionType.Seeding, round)));
        }
        choices.AddRange(raceEvent.Sessions.Where(s => s.SessionType == SessionType.Qualifying)
            .Select(s => s.Round).Distinct().Order().Select(round => new EventReportScope(SessionType.Qualifying, round)));
        if (raceEvent.Sessions.Any(s => s.SessionType == SessionType.Race)) choices.Add(new(SessionType.Race));
        return choices;
    }
}
public static class RaceReports
{
    public static RaceReport CompletedRace(RaceDayEventDefinition ev, EventSessionDefinition session, int? carNumber = null)
    {
        if (session.ProgressStatus != EventSessionStatus.Completed)
            throw new InvalidOperationException("Choose a completed race to export.");
        var report = new RaceReport { Title = "Race results", IsLapMatrix=true,
            Subtitle = $"{ev.Name} • {ev.EventDate:MM/dd/yyyy} • {session.RoundLabel} • {session.DashboardDisplay}" };
        if(session.CombinedRaceId.Length>0)
            report.Subtitle += " • Sharing track: " + string.Join(" + ",CombinedRaces.Members(ev.Sessions,session).Select(s=>s.ClassName).Distinct()) + " • Scored separately";
        var cars = session.Entrants.Select(e => e.CarNumber).Concat(session.Results.Select(r => r.CarNumber))
            .Concat(session.Laps.Select(l => l.CarNumber)).Concat(session.Breakouts.Select(b=>b.CarNumber)).Distinct().Where(c => carNumber is null || c == carNumber).Order().ToList();
        string Name(int car)
        {
            var entrant=session.Entrants.FirstOrDefault(e=>e.CarNumber==car);
            if (!string.IsNullOrWhiteSpace(entrant?.Nickname)) return entrant.Nickname.Trim();
            var full=entrant?.DriverName ?? session.Results.FirstOrDefault(r=>r.CarNumber==car)?.DriverName ?? session.Laps.FirstOrDefault(l=>l.CarNumber==car)?.DriverName ?? "Driver";
            return full.Split(' ',StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "Driver";
        }
        var names=cars.ToDictionary(c=>c,Name);
        var priorRanks = new Dictionary<string,int>();
        if (session.SessionType is SessionType.Qualifying or SessionType.Race)
            report.PriorQualifying = PriorQualifying(ev, session, cars, out priorRanks);
        else if (session.SessionType is SessionType.Seeding or SessionType.ClassPractice)
        {
            var rules = session.SeedingRules ?? new();
            var scores = session.SessionType == SessionType.ClassPractice ? SeedingResults.RankPractice(session) : SeedingResults.Rank([session], session.ClassId, rules);
            priorRanks = scores.Select((s,i) => (s.DriverId,i)).ToDictionary(x => x.DriverId,x => x.i+1);
        }
        string QualRank(int car)
        {
            var entrant=session.Entrants.FirstOrDefault(e=>e.CarNumber==car);
            return entrant is not null && priorRanks.TryGetValue(entrant.DriverId,out var rank) ? rank.ToString() : "—";
        }
        report.ResultsSummary = new ReportSection("RACE RESULTS",
            ["Pos", "Car", "Driver", "Laps", "Time", "Behind", "Best", "Avg 5", "Avg 10", "Avg 15", session.SessionType == SessionType.ClassPractice ? "Practice rank" : session.SessionType == SessionType.Seeding ? "Heat seed" : "Qual #"],
            session.Results.OrderBy(r=>r.Position).Select(r=>new[] {
                r.Position.ToString(), CombinedRaces.TrackCar(ev.Sessions,session,r.CarNumber).ToString(), r.DriverName, r.Laps.ToString(), r.TotalTime,
                r.GapBehind, r.BestLap, r.Average5, r.Average10, r.Average15, QualRank(r.CarNumber) }).ToList(),
            "No saved finishing results.");
        // Rank the actual field at each crossing, even for a single-driver export.
        var positions = new Dictionary<long,int>();
        var latest = new Dictionary<int,LapRecord>();
        foreach(var lap in session.Laps.OrderBy(l=>l.Timestamp).ThenBy(l=>l.Sequence))
        {
            latest[lap.CarNumber]=lap;
            positions[lap.Sequence]=latest.Values.OrderByDescending(l=>l.LapNumber).ThenBy(l=>l.Elapsed)
                .ThenBy(l=>l.CarNumber).Select(l=>l.CarNumber).ToList().IndexOf(lap.CarNumber)+1;
        }
        string Pace(LapRecord lap)
        {
            if(lap.Elapsed<=TimeSpan.Zero || lap.LapNumber<=0)return "—";
            var average=lap.Elapsed.TotalSeconds/lap.LapNumber;
            int target;
            if(lap.Finished) target=lap.LapNumber;
            else if(session.RaceFormat==RaceFormat.Laps)target=Math.Max(lap.LapNumber,session.TargetLaps);
            else if(session.RaceMinutesOverride is double minutes && minutes>0 && double.IsFinite(minutes))
                target=Math.Max(lap.LapNumber,(int)Math.Floor(minutes*60/average)+1);
            else return "—"; // Older races may not retain their duration. Do not guess.
            return $"{target}/{RaceEngine.FormatElapsed(TimeSpan.FromSeconds(target*average))}";
        }
        var groupCount=(cars.Count+7)/8;
        var carOffset=0;
        for(var groupIndex=0;groupIndex<groupCount;groupIndex++)
        {
            var size=cars.Count/groupCount+(groupIndex<cars.Count%groupCount?1:0);
            var group=cars.Skip(carOffset).Take(size).ToArray();carOffset+=size;
            var columns=new[]{"Lap"}.Concat(group.Select(c=>names.Values.Count(n=>n==names[c])>1 ? $"{names[c]} #{c}" : names[c])).ToArray();
            var byCar=group.ToDictionary(c=>c,c=>session.Laps.Where(l=>l.CarNumber==c).GroupBy(l=>l.LapNumber).ToDictionary(g=>g.Key,g=>g.OrderByDescending(l=>l.Sequence).First().LapTimeDisplay));
            var breakouts=session.Breakouts.Where(b=>group.Contains(b.CarNumber)).GroupBy(b=>(b.CarNumber,b.AttemptedLapNumber))
                .ToDictionary(g=>g.Key,g=>string.Join(", ",g.OrderBy(b=>b.Timestamp).ThenBy(b=>b.Sequence).Select(b=>"B-Out: "+b.LapTime.TotalSeconds.ToString("0.000",System.Globalization.CultureInfo.InvariantCulture))));
            var lapNumbers=group.SelectMany(c=>byCar[c].Keys).Concat(breakouts.Keys.Select(k=>k.AttemptedLapNumber)).Distinct().Order();
            string Cell(int car,int lap)
            {
                var valid=byCar[car].GetValueOrDefault(lap,"—");
                return breakouts.TryGetValue((car,lap),out var rejected) ? rejected+"\n"+valid : valid;
            }
            for(var column=0;column<group.Length;column++)
            {
                var car=group[column];
                var laps=session.Laps.Where(l=>l.CarNumber==car).ToList();
                var best=laps.Where(l=>l.LapTime>TimeSpan.Zero).Select(l=>(TimeSpan?)l.LapTime).Min();
                foreach(var lap in laps.GroupBy(l=>l.LapNumber).Select(g=>g.OrderByDescending(l=>l.Sequence).First()))
                    report.LapDetails[(report.Sections.Count,lap.LapNumber,column+1)]=new(positions[lap.Sequence],Pace(lap),lap.LapTime==best);
            }
            var rows=lapNumbers.Select(n=>new[]{n.ToString()}.Concat(group.Select(c=>Cell(c,n))).ToArray()).ToList();
            var round=session.SessionType!=SessionType.Race ? $"{session.RoundGroupHeading} • HEAT {session.Heat}" : $"MAIN ROUND {session.MainLeg} • {session.HeatMainDisplay}-MAIN";
            var groupLabel=groupCount>1?$" • REPORT {groupIndex+1} OF {groupCount} • CARS {group.First()}–{group.Last()}":"";
            report.Sections.Add(new ReportSection(session.ClassName,columns,rows,rows.Count==0 ? "No recorded laps." : "",$"RACE #{session.RaceNumber} • {round}{groupLabel}")
            {
                ResultsSummary=report.ResultsSummary,
                PriorQualifying=session.SessionType is SessionType.ClassPractice or SessionType.Seeding ? null : PriorQualifying(ev,session,group.ToList(),out _)
            });
        }
        return report;
    }

    private static ReportSection PriorQualifying(RaceDayEventDefinition ev, EventSessionDefinition current, List<int> cars, out Dictionary<string,int> ranks)
    {
        bool Before(EventSessionDefinition s) => s.Id!=current.Id &&
            (current.StartedAt.HasValue && s.CompletedAt.HasValue ? s.CompletedAt<=current.StartedAt :
                current.SessionType==SessionType.Race || s.Round<current.Round ||
                (s.Round==current.Round && s.QueueOrder<current.QueueOrder));
        if (OverallQualifyingSeed.CountBest(ev.Sessions,current.ClassId)>1)
        {
            var combined = OverallQualifyingSeed.BestRuns(ev.Sessions.Where(Before),current.ClassId);
            var included = current.Entrants.Where(e=>cars.Contains(e.CarNumber)).Select(e=>e.DriverId).ToHashSet();
            ranks = combined.Select((r,i)=>(r.DriverId,i)).ToDictionary(x=>x.DriverId,x=>x.i+1);
            return new("COMBINED QUALIFYING • BEFORE THIS RACE",["Qual #","Driver","Laps","Time","Rounds"],
                combined.Select((r,i)=>(r,i)).Where(x=>included.Contains(x.r.DriverId))
                    .Select(x=>new[]{(x.i+1).ToString(),x.r.Name,x.r.Laps.ToString(),x.r.TotalTime,x.r.Rounds}).ToList());
        }
        var runs=ev.Sessions.Where(s=>s.ClassId==current.ClassId && s.SessionType==SessionType.Qualifying &&
            s.ProgressStatus==EventSessionStatus.Completed && Before(s))
            .SelectMany(s=>s.Entrants.Where(e=>!string.IsNullOrWhiteSpace(e.DriverId)).SelectMany(e=>
                s.Results.Where(r=>r.CarNumber==e.CarNumber && r.Laps>0).Select(r=>(Session:s,Entrant:e,Result:r))))
            .GroupBy(x=>x.Entrant.DriverId).Select(g=>g.OrderByDescending(x=>x.Result.Laps)
                .ThenBy(x=>TimeSeconds(x.Result.TotalTime)).ThenBy(x=>x.Session.Round).First())
            .OrderByDescending(x=>x.Result.Laps).ThenBy(x=>TimeSeconds(x.Result.TotalTime)).ThenBy(x=>x.Entrant.DriverId).ToList();
        ranks=runs.Select((x,index)=>(Id:x.Entrant.DriverId,Rank:index+1)).ToDictionary(x=>x.Id,x=>x.Rank);
        var selected=current.Entrants.Where(e=>cars.Contains(e.CarNumber)).Select(e=>e.DriverId).ToHashSet();
        var rows=runs.Select((x,index)=>(Run:x,Rank:index+1)).Where(x=>selected.Contains(x.Run.Entrant.DriverId))
            .Select(x=>new[] {x.Rank.ToString(),x.Run.Entrant.DriverName,x.Run.Result.Laps.ToString(),x.Run.Result.TotalTime,
                x.Run.Session.Round.ToString(),x.Run.Session.RaceNumber.ToString(),x.Run.Result.Position.ToString(),x.Run.Result.BestLap,x.Run.Result.Top3}).ToList();
        return new("QUALIFYING ORDER • BEFORE THIS RACE",["Qual #","Driver","Laps","Time","Round","Race","Pos","Best","Best 3"],rows,
            "No prior qualifying results available for these drivers.");
    }

    private static double TimeSeconds(string text)
    {
        double total=0;
        foreach(var part in text.Split(':'))
        {
            if(!double.TryParse(part,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var value) || !double.IsFinite(value) || value<0)return double.MaxValue;
            total=total*60+value;
        }
        return total;
    }

    public static string LapReportCsv(RaceReport report)
    {
        static string Cell(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        var lines = new List<string> { Cell(report.Subtitle) };
        void Table(ReportSection? section)
        {
            if(section is null)return;
            lines.Add(Cell(section.Title));
            lines.Add(string.Join(",",section.Columns.Select(Cell)));
            lines.AddRange(section.Rows.Select(row=>string.Join(",",row.Select(Cell))));
            if(section.Rows.Count==0)lines.Add(Cell(section.Notes));
            lines.Add("");
        }
        for(var index=0;index<report.Sections.Count;index++)
        {
            var section=report.Sections[index];
            lines.Add(Cell(section.RoundHeading));
            Table(section.ResultsSummary ?? report.ResultsSummary);
            lines.Add(Cell("LAP ANALYSIS • P:position/lap time | pace laps/time"));
            lines.Add(string.Join(",",section.Columns.Select(Cell)));
            foreach(var row in section.Rows)
                lines.Add(string.Join(",",row.Select((value,column)=> {
                    var text=value.Replace("\n"," / ");
                    if(column>0 && int.TryParse(row[0],out var lap) && report.LapDetails.TryGetValue((index,lap,column),out var detail))
                        text=$"P:{detail.Position}/{text} | {detail.Pace}";
                    return Cell(text);
                })));
            if(section.Rows.Count==0) lines.Add(Cell(section.Notes));
            lines.Add("");
            Table(section.PriorQualifying ?? report.PriorQualifying);
        }
        return string.Join("\r\n", lines);
    }

    public static string BestQualifyingResult(RaceDayEventDefinition ev, string classId, string driverId)
    {
        var run = OverallQualifyingSeed.BestRuns(ev.Sessions, classId)
            .FirstOrDefault(r => string.Equals(r.DriverId, driverId, StringComparison.OrdinalIgnoreCase));
        return run is null ? "—" : $"{run.LapsTime} ({run.Rounds[1..]})";
    }

    private static string Number(decimal n) => n.ToString("0.##");

    // Match the event's actual date (not just any number or year in its name).
    private static string EventNameAndDate(RaceDayEventDefinition ev)
    {
        string[] fullFormats = ["M/d/yyyy","MM/dd/yyyy","M/d/yy","MM/dd/yy","M/dd/yyyy","MM/d/yyyy",
            "yyyy-MM-dd","M-d-yyyy","MM-dd-yyyy","M-d-yy","MM-dd-yy","M-dd-yyyy","MM-d-yyyy",
            "MMM d, yyyy","MMMM d, yyyy","MMM d yyyy","MMMM d yyyy","d MMM yyyy","d MMMM yyyy"];
        string[] shortFormats = ["M/d","MM/dd","M/dd","MM/d","M-d","MM-dd","MMM d","MMMM d","d MMM","d MMMM"];
        var name = ev.Name.Trim();
        bool ContainsDate(IEnumerable<string> formats, bool shortDate) => formats
            .Select(format => ev.EventDate.ToString(format,CultureInfo.InvariantCulture))
            .Any(date => Regex.IsMatch(name,@"(?<![\p{L}\p{N}/-])"+Regex.Escape(date)+
                @"(?![\p{L}\p{N}/-])"+(shortDate ? @"(?!,?\s+\d{2,4}\b)" : ""),RegexOptions.IgnoreCase|RegexOptions.CultureInvariant));
        // Do not match a short date embedded in a different full date.
        var dateAlreadyInName = ContainsDate(fullFormats,false) || ContainsDate(shortFormats,true);
        return dateAlreadyInName ? name : $"{name} • {ev.EventDate:MM/dd/yyyy}";
    }
    public static RaceReport Lineups(RaceDayEventDefinition ev, string? classId = null, EventReportScope? scope = null, RentalTransponderState? rentals = null, IEnumerable<ClassDefinition>? classes = null, IEnumerable<DriverRatingRow>? ratings = null)
    {
        scope ??= new EventReportScope();
        RaceSchedule.AssignRaceNumbers(ev.Sessions);
        var eventLabel = EventNameAndDate(ev);
        var totals = EventRegistration.Summarize(ev);
        var report = new RaceReport { Title = "Race event lineups", IsLineup = true,
            Subtitle = $"{eventLabel} • {scope.Label}",
            EventDetails = new(ev.Name.Trim(), ev.EventDate.ToString("MM/dd/yyyy",CultureInfo.InvariantCulture), totals.Drivers, totals.Entries),
            EmptyMessage = "No saved lineups match this event, round and class. Save the round in Rounds / Mains first; races do not need to be completed." };
        var rentalLabels = new RentalPrintFormatting(rentals, report);
        var ratingRows = (ratings ?? []).GroupBy(r => (r.ClassId, r.DriverId)).ToDictionary(g => g.Key, g => g.First());
        string RatingFor(EventSessionDefinition session, SessionEntrant entrant) =>
            ratingRows.TryGetValue((session.ClassId, entrant.DriverId), out var rating)
                ? $"{rating.RatingDisplay} / {rating.SafetyDisplay}" : "1500 / 3.00*";
        foreach (var s in RaceSchedule.DisplayOrder(ev.Sessions.Where(s=>(classId is null || s.ClassId==classId) && scope.Matches(s))))
        {
            var roundHeading = s.SessionType == SessionType.Seeding ? $"Seeding Round {s.Round}" : s.SessionType == SessionType.Qualifying ? $"Qualifying Round {s.Round}"
                : s.SessionType == SessionType.Race ? $"Main Round {s.MainLeg}" : $"Practice Round {s.Round}";
            var raceHeading = $"RACE #{s.RaceNumber} - {s.ClassName} - " +
                (s.SessionType == SessionType.Race ? $"{s.HeatMainDisplay}-MAIN" : $"HEAT {s.Heat}");
            if(s.CombinedRaceId.Length>0)raceHeading += " • COMBINED — " + string.Join(" + ",CombinedRaces.Members(ev.Sessions,s).Select(m=>m.ClassName).Distinct()) + " (scored separately)";
            if (s.SessionType == SessionType.ClassPractice)
            {
                report.Sections.Add(new ReportSection($"{s.Name} • {s.RaceMinutesOverride:0.###} minutes", ["Car","Driver","Transponder"],
                    s.Entrants.OrderBy(e => e.CarNumber).Select(e => new[] { e.CarNumber.ToString(), e.DisplayName, rentalLabels.Format(e.TransponderId) }).ToList(),
                    RoundHeading: roundHeading, ClassColor: classes?.FirstOrDefault(c => c.Id == s.ClassId)?.PrintColor ?? ClassPrintColors.Choices[0].Hex, RaceNumber: s.RaceNumber));
                continue;
            }
            var previous = s.SessionType == SessionType.Qualifying && s.QualificationOrder == QualificationOrder.PreviousRound;
            var runs = OverallQualifyingSeed.BestRuns(ev.Sessions, s.ClassId,
                s.SessionType == SessionType.Qualifying ? s.Round : null, previous ? s.Round - 1 : null);
            var ranks = runs.Select((run, index) => (run, rank: index + 1))
                .ToDictionary(x => x.run.DriverId, StringComparer.OrdinalIgnoreCase);
            string SeedResult(SessionEntrant e)
            {
                if (s.QualificationOrder == QualificationOrder.PracticeResults || s.SessionType == SessionType.Qualifying && s.QualificationOrder == QualificationOrder.SeedingResults)
                    return e.SeedingPosition?.ToString() ?? "—";
                if (s.SessionType == SessionType.Seeding && s.QualificationOrder != QualificationOrder.Ranked) return "—";
                if (s.SessionType != SessionType.Race && s.QualificationOrder == QualificationOrder.Ranked)
                    return e.SeedRank > 0 ? e.SeedRank.ToString() : "—";
                if (!ranks.TryGetValue(e.DriverId, out var result)) return "—";
                return $"#{result.rank} · {result.run.LapsTime} ({result.run.Rounds})";
            }
            var seedHeader = s.QualificationOrder == QualificationOrder.PracticeResults ? $"P{s.PracticeSourceRound} seed" : s.SessionType == SessionType.Qualifying && s.QualificationOrder == QualificationOrder.SeedingResults
                ? "Q1 seed" : s.SessionType == SessionType.Seeding || s.SessionType == SessionType.Qualifying && s.QualificationOrder == QualificationOrder.Ranked
                ? "Rank" : previous ? $"Q{s.Round - 1} · laps / time" : OverallQualifyingSeed.CountBest(ev.Sessions,s.ClassId)>1 ? "Combined qual" : "Best qual · laps / time";
            report.Sections.Add(new ReportSection(raceHeading, ["Car","Driver","Transponder",seedHeader,"Rating / SR"],
                s.Entrants.OrderBy(e=>e.CarNumber).Select(e=>new[] { CombinedRaces.TrackCar(ev.Sessions,s,e.CarNumber).ToString(),e.DisplayName,rentalLabels.Format(e.TransponderId),SeedResult(e),RatingFor(s,e) }).ToList(),
                RoundHeading: roundHeading, ClassColor: classes?.FirstOrDefault(c => c.Id == s.ClassId)?.PrintColor ?? ClassPrintColors.Choices[0].Hex, RaceNumber: s.RaceNumber));
        }
        return report;
    }
    public static string PreviousRoundResult(RaceDayEventDefinition ev, EventSessionDefinition current, string driverId)
    {
        if (string.IsNullOrWhiteSpace(driverId) || driverId.StartsWith("unknown:", StringComparison.OrdinalIgnoreCase)) return "—";
        // Join by retained driver identity, not name, car number, or transponder.
        var previous = ev.Sessions.Where(s => s.Id != current.Id && s.ClassId == current.ClassId && s.ProgressStatus == EventSessionStatus.Completed &&
            (current.SessionType == SessionType.Race
                ? s.SessionType == SessionType.Qualifying || (s.SessionType == SessionType.Race && s.MainLeg < current.MainLeg)
                : s.SessionType == current.SessionType && s.Round < current.Round))
            .OrderByDescending(s => s.SessionType == SessionType.Race ? 1 : 0)
            .ThenByDescending(s => s.SessionType == SessionType.Race ? s.MainLeg : s.Round)
            .ThenByDescending(s => s.CompletedAt).ThenByDescending(s => s.QueueOrder);
        foreach (var session in previous)
        {
            var entrants = session.Entrants.Where(e => e.DriverId == driverId).ToList();
            if (entrants.Count != 1 || session.Entrants.Count(e => e.CarNumber == entrants[0].CarNumber) != 1) continue;
            var results = session.Results.Where(r => r.CarNumber == entrants[0].CarNumber).ToList();
            if (results.Count == 1) return $"{session.RoundLabel} · {results[0].Laps} / {results[0].TotalTime}";
        }
        return "—";
    }
    public static RaceReport EventStandings(RaceDayEventDefinition ev, string? classId = null, EventReportScope? scope = null, IEnumerable<ClassDefinition>? classes = null)
    {
        scope ??= new EventReportScope();
        var report = new RaceReport { Title="Race event completed results", Subtitle=$"{ev.Name} • {ev.EventDate:MM/dd/yyyy} • {scope.Label}",
            EmptyMessage="No completed results match this selection yet. To print racer placements before racing, choose Event / round lineups in the report menu." };
        foreach (var group in ev.Sessions.Where(s=>(classId is null || s.ClassId==classId) && scope.Matches(s)).GroupBy(s=>s.ClassId))
        {
            var cls=group.First().ClassName;
            var color = classes?.FirstOrDefault(c => c.Id == group.Key)?.PrintColor ?? ClassPrintColors.Choices[0].Hex;
            var sectionStart = report.Sections.Count;
            foreach (var practice in group.Where(s => s.SessionType == SessionType.ClassPractice &&
                         s.ProgressStatus == EventSessionStatus.Completed && s.PracticeRanking != null).OrderBy(s => s.Round))
            {
                var scores = SeedingResults.RankPractice(practice);
                report.Sections.Add(new ReportSection($"{cls} • Practice {practice.RoundLabel} • {practice.PracticeRanking!.RankingLabel()}",
                    ["Rank","Driver","Score"], scores.Select((score,i) => new[] { (i+1).ToString(), score.Name, score.Display }).ToList(),
                    scores.Count == 0 ? "No valid scores." : "Practice ranking for lineup use only."));
            }
            var seedHeats = group.Where(s => s.SessionType == SessionType.Seeding && s.ProgressStatus == EventSessionStatus.Completed)
                .OrderByDescending(s => s.Round).ToList();
            if (seedHeats.Count > 0)
            {
                var rules = seedHeats[0].SeedingRules ?? classes?.FirstOrDefault(c => c.Id == group.Key)?.Seeding ?? new();
                var scores = SeedingResults.Rank(seedHeats,group.Key,rules);
                report.Sections.Add(new ReportSection($"{cls} • {(scope.Round.HasValue ? scope.Label : "Overall seeding")} • {rules.RankingLabel()}",
                    ["Seed","Driver","Score","Rounds"],scores.Select((score,i) => new[] { (i+1).ToString(),score.Name,score.Display,score.Rounds }).ToList(),
                    scores.Count == 0 ? "No valid scores." : "Calculated from recorded laps before any Q1 lineup changes."));
            }
            var q=scope.Type is SessionType.ClassPractice or SessionType.Seeding or SessionType.Race ? [] : SeriesScoring.QualifyingOrder(ev,group.Key,scope.Round);
            var count = OverallQualifyingSeed.CountBest(ev.Sessions,group.Key);
            if (q.Count>0 && count>1 && scope.Round == null)
            {
                var totals = OverallQualifyingSeed.BestRuns(ev.Sessions,group.Key);
                report.Sections.Add(new ReportSection($"{cls} • Combined qualifying • best {count}",
                    ["Position","Driver","Laps","Total time","Counted rounds"],
                    totals.Select((r,i)=>new[] { (i+1).ToString(),r.Name,r.Laps.ToString(),r.TotalTime,r.Rounds }).ToList()));
            }
            else if (q.Count>0) report.Sections.Add(new ReportSection($"{cls} • {(scope.Round.HasValue ? scope.Label : "Overall qualifying")}",["Position","Driver"],q.Select((d,i)=>new[] {(i+1).ToString(),d.DriverName}).ToList()));
            var m=scope.Type is SessionType.ClassPractice or SessionType.Seeding or SessionType.Qualifying ? [] : SeriesScoring.MainOrder(ev,group.Key);
            if (m.Count>0) report.Sections.Add(new ReportSection($"{cls} • Overall mains",["Position","Driver"],m.Select((d,i)=>new[] {(i+1).ToString(),d.DriverName}).ToList(),"Repeated mains use the configured best runs. Incomplete main groups are excluded."));
            foreach (var s in group.Where(s=>s.ProgressStatus==EventSessionStatus.Completed).OrderBy(s=>s.QueueOrder))
                report.Sections.Add(new ReportSection(s.SessionType == SessionType.Seeding ? $"{s.Name} • Heat laps and time" : s.Name,["Pos","Car","Driver","Laps","Total time","Fast lap"],s.Results.OrderBy(r=>r.Position).Select(r=>new[] {r.Position.ToString(),r.CarNumber.ToString(),r.DriverName,r.Laps.ToString(),r.TotalTime,r.BestLap}).ToList()));
            for (var i = sectionStart; i < report.Sections.Count; i++) report.Sections[i] = report.Sections[i] with { ClassColor = color };
        }
        return report;
    }
    public static RaceReport Series(RaceSeriesDefinition series, IEnumerable<RaceDayEventDefinition> events, string? classId=null, IEnumerable<DriverProfile>? drivers=null, IEnumerable<ClassDefinition>? classDefinitions=null)
    {
        var allEvents=events.ToList();
        var selected=SeriesScoring.SelectedEvents(series,allEvents);
        var report=new RaceReport { Title=$"Series standings — {series.Name}", Subtitle=$"{series.StartDate:MM/dd/yyyy}–{series.EndDate:MM/dd/yyyy} • "+(series.BestEventCount>0 ? $"Best {series.BestEventCount}" : "All events count")+ $" • {selected.Count} selected events" };
        var classNames=(classDefinitions ?? []).ToDictionary(c=>c.Id,c=>c.Name);
        var classes=selected.SelectMany(e=>e.Sessions.Select(s=>(s.ClassId,s.ClassName)))
            .Concat(selected.SelectMany(e=>e.DriverAssignments).Select(a=>(a.ClassId,ClassName:classNames.GetValueOrDefault(a.ClassId,"Class")))).Where(c=>classId is null || c.ClassId==classId).GroupBy(c=>c.ClassId).Select(g=>g.First());
        foreach (var cls in classes)
        {
            var rows=SeriesScoring.Calculate(series,allEvents,cls.ClassId,drivers);
            if (rows.Count == 0) continue;
            report.Sections.Add(new ReportSection(cls.ClassName,["Pos","Driver","Points","Attended","Counted","Dropped pts"],rows.Select(r=>new[] {r.Position.ToString(),r.DriverName,Number(r.Points),r.Events.ToString(),r.CountedEvents.ToString(),Number(r.DroppedPoints)}).ToList()));
            foreach (var row in rows)
            {
                report.Sections.Add(new ReportSection($"{cls.ClassName} • {row.DriverName}",["Event","Qual","Main","Bonus","Adjust","Total","Status"], row.Weeks.Select(w=>new[] {$"{w.EventDate:MM/dd} {w.EventName}",Number(w.Qualifying),Number(w.Mains),Number(w.Bonuses),Number(w.Adjustment),Number(w.Total),w.Status}).ToList(),$"Series-total adjustments (always counted): {row.ManualPoints:0.##}"));
                var adjustments=series.Adjustments.Where(a=>a.ClassId==cls.ClassId && a.DriverId==row.DriverId).ToList();
                if (adjustments.Count>0) report.Sections.Add(new ReportSection($"{row.DriverName} • Adjustment notes",["Event / total","Points","Reason","Entered"],adjustments.Select(a=>new[] {a.EventName,Number(a.Amount),a.Note,a.CreatedAt.LocalDateTime.ToString("g")}).ToList()));
            }
        }
        return report;
    }
    public static RaceReport Practice(string driverName, DateTime start, DateTime end, IEnumerable<(PracticeHistoryRow Stint,IReadOnlyList<PracticeHistoryLapRow> Laps)> stints, RentalTransponderState? rentals = null, IEnumerable<ClassDefinition>? classes = null)
    {
        var report=new RaceReport { Title=$"Practice — {driverName}",Subtitle=$"{start:MM/dd/yyyy}–{end:MM/dd/yyyy}" };
        var rentalLabels = new RentalPrintFormatting(rentals, report);
        foreach (var (stint,laps) in stints.OrderBy(s=>s.Stint.StartedAt))
            report.Sections.Add(new ReportSection($"{stint.DateDisplay} • {stint.TimeDisplay}",["Lap","Lap time (s)","Crossing time"],laps.Select(l=>new[] {l.LapNumber.ToString(),l.LapTimeDisplay,l.TimeDisplay}).ToList(),$"{stint.LapCount} laps • Best {stint.BestLapDisplay} • Average {stint.AverageLapDisplay} • Transponder {rentalLabels.Format(stint.TransponderId)}"));
        return report;
    }
}
