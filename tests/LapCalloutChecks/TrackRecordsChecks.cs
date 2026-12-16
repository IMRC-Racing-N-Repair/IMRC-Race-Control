using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

internal static class TrackRecordsChecks
{
    public static int Run()
    {
        int checks=0;
        void Check(bool value,string name) { if(!value) throw new Exception("Track records: "+name); checks++; }
        var track=new TrackProfile { Id="home",Name="Home" };
        var classes=new List<ClassDefinition> { new() { Id="a",Name="Stock" },new() { Id="b",Name="Modified" },new() { Id="empty",Name="Empty" } };
        var ev=new RaceDayEventDefinition { Track=track,EventDate=new DateTime(2026,10,10),Name="Week 1" };
        EventSessionDefinition Session(string id)
        {
            var s=new EventSessionDefinition { ClassId=id,ClassName=id,ProgressStatus=EventSessionStatus.Completed, RaceMinutesOverride=5 };
            for(int i=1;i<=12;i++)
            {
                s.Entrants.Add(new() { CarNumber=i,DriverId="driver"+i,DriverName="Driver "+i });
                s.Laps.Add(new(i,i,"Driver "+i,1,TimeSpan.FromSeconds(5+i/10d),TimeSpan.FromSeconds(5+i/10d),DateTimeOffset.UtcNow,"decoder",false));
            }
            return s;
        }
        var a=Session("a"); ev.Sessions.Add(a); ev.Sessions.Add(Session("b"));
        // The full result, not the fastest lap, determines each driver’s record.
        a.Laps.Add(a.Laps[0] with { LapNumber=2,LapTime=TimeSpan.FromSeconds(4.5),Elapsed=TimeSpan.FromSeconds(9.6) });
        a.Laps.Add(a.Laps[0] with { LapTime=TimeSpan.Zero });
        a.Breakouts.Add(new(99,1,"Driver 1",3,TimeSpan.FromSeconds(1),TimeSpan.FromSeconds(10),TimeSpan.FromSeconds(3),DateTimeOffset.UtcNow,"decoder"));
        var foreign=new RaceDayEventDefinition { Track=new() { Id="other" },Sessions=[Session("a")] };
        foreign.Sessions[0].Laps=[a.Laps[0] with { LapTime=TimeSpan.FromSeconds(1) }];
        var unknown=new RaceDayEventDefinition { Sessions=[foreign.Sessions[0]] };
        var running=Session("a"); running.ProgressStatus=EventSessionStatus.Running; running.Laps=foreign.Sessions[0].Laps; ev.Sessions.Add(running);
        var practice=Session("a"); practice.SessionType=SessionType.Practice; practice.Laps=foreign.Sessions[0].Laps; ev.Sessions.Add(practice);
        var events=new[]{ev,foreign,unknown};
        var all=TrackRecords.Calculate(track,events,classes);
        Check(all.Count==3,"all classes including empty");
        var stock=all.Single(c=>c.Id=="a");
        Check(stock.Records.Count==10,"default ten unique drivers");
        Check(stock.Records[0].Laps==2 && stock.Records[0].Time==TimeSpan.FromSeconds(9.6),"best laps/time excluding other tracks, practice, running, breakout and zero");
        Check(stock.Records[0].Date==ev.EventDate,"event date retained");
        Check(stock.Records[1].Driver=="Driver 2","duplicate driver excluded");
        Check(stock.Records.Select(r=>r.Rank).SequenceEqual(Enumerable.Range(1,10)),"rank ordering");
        var earlier=new RaceDayEventDefinition { Track=track,EventDate=ev.EventDate.AddDays(-7),Name="Early race" };
        var earlierRace=Session("a");
        earlierRace.Entrants=earlierRace.Entrants.Where(e=>e.CarNumber>=4).ToList();
        earlierRace.Laps=earlierRace.Laps.Where(l=>l.CarNumber>=4).ToList();
        earlier.Sessions.Add(earlierRace);
        var history=TrackRecords.CalculateHistory(track,events.Append(earlier),classes);
        var olderDay=history.Single(g=>g.Id=="a"&&g.Date==earlier.EventDate);
        Check(olderDay.Records.Select(r=>r.Record.Driver).SequenceEqual(new[]{"Driver 4","Driver 5","Driver 6"}),"earlier daily podium not limited by alltime winners");
        Check(history.Count==3 && history.All(g=>g.Records.Count==3),"daily top three only, excludes foreign venue and practice");
        Check(olderDay.Records.All(r=>r.DriverKey.Length==64),"stable anonymized driver identifiers");
        Check(TrackRecords.FirstRecordDate(track,events.Append(earlier))==earlier.EventDate,"earliest eligible record date");
        Check(TrackRecords.FirstRecordDate(new TrackProfile{Id="no-history"},events)==null,"empty track earliest date");
        var five=TrackRecords.Calculate(track,events,classes,5);
        Check(five.Where(c=>c.Id!="empty").All(c=>c.Records.Count==5),"five per class");
        var single=TrackRecords.Calculate(track,events,classes,5,"b");
        Check(single.Count==1 && single[0].Records.Count==5,"single class selection");
        var report=TrackRecords.Report(track.Name,five,5);
        Check(report.Sections.Count==3 && report.Sections.Where(s=>s.Title!="Empty").All(s=>s.Rows.Count==5),"print matches display");
        Check(report.Sections.Single(s=>s.Title=="Stock").Rows[0].SequenceEqual(new[]{"1","Driver 1","2 / 0:09.600","10/10/2026","Week 1"}),"print name time date and event");
        Check(TrackRecords.Calculate(track,events,classes,50).Single(c=>c.Id=="a").Records.Count==12,"count larger than available");
        Check(TrackRecords.Calculate(track,events,[]).Any(c=>c.Id=="a"),"historical class retained");
        a.Id = "stock-history";
        var format = TrackRecordFormat.From(a);
        var baselines = TrackRecords.BestTimes(track.Id, events, new HashSet<string>(), format);
        Check(baselines["a"] == new TrackRecordPerformance(2, TimeSpan.FromSeconds(9.6)) && baselines["b"] == new TrackRecordPerformance(1, TimeSpan.FromSeconds(5.1)),
            "race baselines use completed laps from the same track and class");
        Check(!TrackRecords.BestTimes(track.Id, events, new HashSet<string> { a.Id }, format).ContainsKey("a"),
            "the race being rerun is excluded from the baseline");
        var tracking = new TrackRecordRace(baselines);
        var earlyLap = a.Laps[0] with { LapTime=TimeSpan.FromSeconds(4.2), Elapsed=TimeSpan.FromSeconds(4.2), Finished=false };
        var finish = earlyLap with { LapNumber=3, LapTime=TimeSpan.FromSeconds(6), Elapsed=TimeSpan.FromSeconds(16), Finished=true };
        Check(tracking.DriverFinished(earlyLap, "a", "Stock", [earlyLap]) is null, "no announcement before finishing");
        Check(tracking.DriverFinished(finish, "a", "Stock", [earlyLap,finish]) is { Laps:3, Time.TotalSeconds:16 },
            "announces higher lap count despite slower single lap");
        Check(tracking.DriverFinished(finish, "a", "Stock", [earlyLap,finish]) is null, "does not repeat a finished driver's record");
        var second = finish with { CarNumber=2,LapTime=TimeSpan.FromSeconds(4.3),Elapsed=TimeSpan.FromSeconds(17) };
        Check(tracking.DriverFinished(second, "a", "Stock", [second]) is null, "does not call a time slower than the new leader");
        var tie = finish with { CarNumber=3,LapTime=TimeSpan.FromSeconds(4.2) };
        Check(tracking.DriverFinished(tie, "a", "Stock", [tie]) is null, "does not announce ties");
        var anotherClass = finish with { CarNumber=4,LapTime=TimeSpan.FromSeconds(4.9) };
        Check(tracking.DriverFinished(anotherClass, "b", "Modified", [anotherClass]) is { ClassName:"Modified" },
            "combined racers compete against their own class record");
        var noRecord = finish with { CarNumber=5,LapTime=TimeSpan.FromSeconds(3) };
        Check(tracking.DriverFinished(noRecord, "empty", "Empty", [noRecord]) is null, "does not announce a first benchmark as a broken record");
        tracking.Reset();
        Check(tracking.Latest is null && tracking.DriverFinished(finish, "a", "Stock", [earlyLap,finish]) is not null,
            "record tracking can be recalculated after undoing a passing");
        var longer = Session("a"); longer.RaceMinutesOverride = 8; ev.Sessions.Add(longer);
        var lapRace = Session("a"); lapRace.RaceFormat = RaceFormat.Laps; lapRace.TargetLaps = 20; ev.Sessions.Add(lapRace);
        var separated = TrackRecords.Calculate(track, events, classes, 10, "a");
        Check(separated.Count == 3 && separated.All(c => c.Records[0].Laps <= 2), "timed durations and lap races have separate record tables");
        Check(TrackRecords.BestTimes(track.Id, events, new HashSet<string>(), TrackRecordFormat.From(longer))["a"].Laps == 1, "live baseline only uses matching race format");
        var mains = Session("a"); mains.SessionType = SessionType.Race;
        mains.Laps.Add(mains.Laps[0] with { LapNumber=10, Elapsed=TimeSpan.FromSeconds(50) });
        ev.Sessions.Add(mains);
        Check(TrackRecords.Calculate(track,events,classes,classId:"a",includeMains:false).All(c=>c.Records[0].Laps<10),"mains excluded from history");
        Check(TrackRecords.Calculate(track,events,classes,classId:"a",includeMains:true).Any(c=>c.Records[0].Laps==10),"mains opt-in adds historical results");
        Check(TrackRecords.BestTimes(track.Id,events,new HashSet<string>(),format,includeMains:false)["a"].Laps==2,"qualifying live baseline excludes mains");
        Check(TrackRecords.BestTimes(track.Id,events,new HashSet<string>(),format,includeMains:true)["a"].Laps==10,"opt-in live baseline includes mains");
        mains.Results.Add(new StandingRow { CarNumber=1, Laps=10, Status="DNF", TotalTime="0:50.000" });
        Check(TrackRecords.BestTimes(track.Id,events,new HashSet<string>(),format,includeMains:true)["a"].Laps==2,"timed out driver cannot set a track record");
        // Empty online venue vs. imported historical venue and unassigned history.
        var registered = new TrackProfile { Id="registered", Name="Test track" };
        Check(TrackRecords.Calculate(registered, events, classes, 3, includeUnracedClasses:false).Count == 0,
            "an unrelated registered venue cannot silently publish imported history");
        var candidates = TrackRecords.HistoricalAssignmentCandidates(registered.Id, events);
        Check(candidates.Count == 3 && candidates.Contains(unknown) && candidates.Contains(foreign),
            "operator can identify unassigned and imported events with completed results");
        Check(TrackRecords.DescribeHistory(track.Id, events, false).Contains("1 historical event(s) without a venue; 1 assigned to other venues."),
            "specific venue diagnosis differentiates missing links and other venues");
        var importedOriginal = foreign.Track;
        unknown.Track = registered.Snapshot();
        Check(TrackRecords.Calculate(registered, events, classes, 3, includeUnracedClasses:false).Single().Records.Count==1 &&
            ReferenceEquals(foreign.Track,importedOriginal) && ev.Track.Id==track.Id,
            "explicit assignment makes the selected historical records available without changing unrelated events");
        Check(!TrackRecords.HistoricalAssignmentCandidates(registered.Id, events).Contains(unknown),
            "assigned history no longer appears as a candidate");

        // Imported results may not contain detailed lap passes or elapsed data.
        var summaryEvent = new RaceDayEventDefinition { Track=registered, Sessions=[new EventSessionDefinition
            { ClassId="summary", ClassName="Summary", ProgressStatus=EventSessionStatus.Completed, RaceMinutesOverride=4,
                Entrants=[new() { CarNumber=1, DriverId="one", DriverName="One" }, new() { CarNumber=2, DriverId="two", DriverName="Two" }],
                Results=[new() { CarNumber=1, Laps=50, TotalTime="4:04.000", Status="FINISHED" }, new() { CarNumber=2, Laps=60, TotalTime="4:05.000", Status="DQ" }] }] };
        var summary = TrackRecords.Calculate(registered, [summaryEvent], [], 3, includeUnracedClasses:false).Single();
        Check(summary.Records.Count==1 && summary.Records[0].Laps==50 && summary.Records[0].Time.TotalSeconds==244,
            "historical results-only import uses saved total and excludes disqualified driver");
        summaryEvent.Sessions[0].Laps.Add(new(1,1,"One",49,TimeSpan.FromSeconds(5),TimeSpan.FromSeconds(239),DateTimeOffset.UtcNow,"import",false));
        Check(TrackRecords.Calculate(registered,[summaryEvent],[],3,includeUnracedClasses:false).Single().Records[0].Time.TotalSeconds==244,
            "corrected lap count uses matching saved result total, not partial lap history");
        // Layout boundaries and date filters operate on the event date within the
        // same physical venue; they do not change event IDs or venue ownership.
        var layoutTrack=new TrackProfile { Id="layout-venue", Name="Venue",
            RecordLayouts=[new("fall","Fall layout",new DateTime(2026,10,10)),new("winter","Winter layout",new DateTime(2026,12,1))] };
        var beforeLayout=new RaceDayEventDefinition { Track=layoutTrack.Snapshot(),EventDate=new DateTime(2026,10,9),Sessions=[Session("a")] };
        var firstDay=new RaceDayEventDefinition { Track=layoutTrack.Snapshot(),EventDate=new DateTime(2026,10,10),Sessions=[Session("a")] };
        var lastDay=new RaceDayEventDefinition { Track=layoutTrack.Snapshot(),EventDate=new DateTime(2026,11,30),Sessions=[Session("a")] };
        var winterDay=new RaceDayEventDefinition { Track=layoutTrack.Snapshot(),EventDate=new DateTime(2026,12,1),Sessions=[Session("a")] };
        winterDay.Sessions[0].Laps.Add(winterDay.Sessions[0].Laps[0] with { LapNumber=2,Elapsed=TimeSpan.FromSeconds(10) });
        var layoutEvents=new[]{beforeLayout,firstDay,lastDay,winterDay};
        var fall=TrackRecords.PeriodOn(layoutTrack,new DateTime(2026,11,15));
        var winter=TrackRecords.PeriodOn(layoutTrack,new DateTime(2026,12,1));
        Check(fall.Name=="Fall layout" && fall.Contains(firstDay.EventDate) && fall.Contains(lastDay.EventDate) &&
            !fall.Contains(beforeLayout.EventDate) && !fall.Contains(winterDay.EventDate),"layout starts inclusive and ends before next layout");
        Check(winter.Name=="Winter layout" && TrackRecords.PeriodOn(layoutTrack,beforeLayout.EventDate).Id=="original","original and newer layout history preserved");
        Check(TrackRecords.Calculate(layoutTrack,layoutEvents,classes,3,includeUnracedClasses:false,from:fall.From,through:fall.Through).Single().Records.All(r=>fall.Contains(r.Date) && r.Laps==1),
            "optional prior layout date filter excludes later faster results");
        Check(TrackRecords.Calculate(layoutTrack,layoutEvents,classes,3,includeUnracedClasses:false,from:winter.From,through:winter.Through).Single().Records[0].Laps==2,
            "optional later layout date filter uses dates within its range");
        Check(TrackRecords.Calculate(layoutTrack,layoutEvents,classes,3,includeUnracedClasses:false,from:firstDay.EventDate,through:firstDay.EventDate).Single().Records.All(r=>r.Date==firstDay.EventDate),
            "date range is inclusive and applies before driver ranking");
        Check(TrackRecords.BestTimes(layoutTrack.Id,layoutEvents,new HashSet<string>(),TrackRecordFormat.From(firstDay.Sessions[0]),true)["a"].Laps==2,
            "all-time live track record baseline remains combined after layout changes");
        Check(TrackRecords.Calculate(layoutTrack,layoutEvents,classes,3,includeUnracedClasses:false).Single().Records[0].Laps==2,
            "official all-time records combine layouts by physical venue");
        Check(layoutTrack.Snapshot().Id==layoutTrack.Id && layoutTrack.Snapshot().RecordLayouts.Count==2,"layouts preserve venue identity");
        bool rejected=false; try { TrackRecords.Calculate(track,events,classes,0); } catch(ArgumentOutOfRangeException) { rejected=true; }
        Check(rejected,"invalid count");
        return checks;
    }
}

