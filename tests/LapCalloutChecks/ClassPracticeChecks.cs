using System.Text.Json;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

internal static class ClassPracticeChecks
{
    public static int Run()
    {
        int count = 0;
        void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            count++;
        }
        var cls = new ClassDefinition { Id = "stock", CallGridPositions = true, CallStaggeredNames = true, StaggerSeconds = 4 };
        var restored = JsonSerializer.Deserialize<ClassDefinition>(JsonSerializer.Serialize(cls))!;
        var racers = new[] {
            new RacerEntry { CarNumber=5, DriverName="Lee", ClassId=cls.Id },
            new RacerEntry { CarNumber=2, DriverName="Sam", DriverId="s", ClassId=cls.Id },
            new RacerEntry { CarNumber=3, Enabled=false, DriverName="Kim" }
        };
        var drivers = StartCalls.Roster(racers, [new DriverProfile { Id="s", PhoneticName="Sammy" }], [restored], null);
        Check(StartCalls.Lineup(drivers) == "Position 1, Sammy. Position 2, Lee", "Grid order and phonetic names");
        Check(PreRaceSequence.Expand("{lineup}",1,"Race","Names","Grid") == "Grid", "Lineup macro");
        Check(!new StartCalls(drivers,StartStyle.Tone,0).Pending, "Tone excludes stagger calls");
        Check(!new StartCalls(StartCalls.Roster(racers,[],[],new()),StartStyle.IndividualCrossing,0).Pending, "Calls opt in");
        var calls = new StartCalls(drivers,StartStyle.IndividualCrossing,0);
        Check(calls.Take(999,false,_=>false) == null && calls.Take(1000,false,_=>false) == "Sammy", "Call after tone");
        Check(calls.Take(4999,false,_=>false)==null && calls.Take(5000,true,_=>false)==null, "Spacing and busy speech");
        Check(calls.Take(6000,false,_=>false)=="Lee" && !calls.Pending, "One call per driver");
        calls = new StartCalls(drivers,StartStyle.IndividualCrossing,0);
        Check(calls.Take(1000,false,car=>car==2)=="Lee", "Skip early crossing");
        var engine = new RaceEngine();
        var start = DateTimeOffset.UnixEpoch;
        engine.Start(racers,TimeSpan.FromMinutes(1),1,RaceFormat.Laps,TimeSpan.Zero,SessionType.ClassPractice,StartStyle.IndividualCrossing,start);
        Check(engine.StartStyle==StartStyle.Tone && engine.RaceFormat==RaceFormat.Timed,"Practice is timed");
        Check(!engine.RegisterPassing(3,"test",start.AddSeconds(1)).Accepted,"Unlisted car");
        Check(engine.RegisterPassing(5,"test",start.AddSeconds(30)).Code==PassingResultCode.StartCrossing,"Late entry");
        Check(engine.RegisterPassing(5,"test",start.AddSeconds(45)).Lap?.LapTime==TimeSpan.FromSeconds(15),"Full lap only");
        Check(!engine.RegisterPassing(5,"test",start.AddSeconds(60)).Accepted && engine.State==RaceState.Complete && engine.AllDriversFinished,"Hard cutoff with absent driver");
        var p = new EventSessionDefinition { ClassId=cls.Id, SessionType=SessionType.ClassPractice, Round=1,
            ProgressStatus=EventSessionStatus.Completed, Results=[new StandingRow { CarNumber=5, DriverName="Lee", Laps=1 }] };
        var ev = new RaceDayEventDefinition { Sessions=[p] };
        Check(RaceSchedule.AvailableRounds([p]).Single().Label=="P1" && p.ScheduleStageOrder < SessionType.Seeding.StageOrder(),"Practice schedule");
        var scope = EventReportScope.Available(ev).Single(s=>s.Type==SessionType.ClassPractice);
        Check(RaceReports.EventStandings(ev,cls.Id,scope).Sections.Single().Rows.Single()[2]=="Lee","Practice report");
        Check(SeedingResults.Rank([p],cls.Id,new()).Count==0 && OverallQualifyingSeed.BestRuns([p],cls.Id).Count==0,"No competitive credit");
        return count;
    }
}
