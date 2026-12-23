using System.Text.Json;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

internal static class SeedingChecks
{
    public static int Run()
    {
        int count = 0;
        void Check(bool ok,string message)
        {
            if (!ok) throw new Exception("Seeding: " + message);
            count++;
        }
        var rules = new SeedingSettings { Enabled=true,Format=RaceFormat.Laps,TargetLaps=12,Capacity=2 };
        var cls = new ClassDefinition { Id="stock",Name="Stock",Seeding=rules };
        Check(!JsonSerializer.Deserialize<ClassDefinition>("{}")!.Seeding.Enabled,"legacy defaults");
        Check(JsonSerializer.Deserialize<ClassDefinition>(JsonSerializer.Serialize(cls))!.Seeding == rules,"settings persist");
        Check(cls.FormatFor(SessionType.Seeding)==RaceFormat.Laps && cls.LapsFor(SessionType.Seeding)==12 &&
            cls.FormatFor(SessionType.Qualifying)==RaceFormat.Timed && cls.MinutesFor(SessionType.Seeding)==3,"independent format");
        EventSessionDefinition Heat(string driver,int round,params int[] seconds)
        {
            var heat = SavedRoundEditor.CreatePlaceholder(cls,new(SessionType.Seeding,round),[]);
            heat.ProgressStatus=EventSessionStatus.Completed;
            heat.Entrants.Add(new SessionEntrant { CarNumber=1,DriverId=driver,DriverName=driver });
            var elapsed = TimeSpan.Zero;
            for (int i=0;i<seconds.Length;i++)
            {
                var time = TimeSpan.FromSeconds(seconds[i]);
                elapsed += time;
                heat.Laps.Add(new LapRecord(i+1,1,driver,i+1,time,elapsed,DateTimeOffset.UnixEpoch+elapsed,"test",false));
            }
            heat.Results.Add(new StandingRow { CarNumber=1,DriverName=driver,Laps=seconds.Length });
            return heat;
        }
        var practice = Heat("A",1,8,20,10,12,9);
        practice.SessionType = SessionType.ClassPractice;
        practice.SeedingRules = null;
        var second = Heat("B",1,10,10,10,10,10);
        second.Entrants[0].CarNumber = 2;
        practice.Entrants.Add(second.Entrants[0]);
        practice.Laps.AddRange(second.Laps.Select(l => l with { CarNumber = 2 }));
        Check(!SeedingResults.PracticeSources([practice], cls.Id, practice.Entrants).Any(), "controlled practice excluded despite valid laps");
        practice.PracticeRanking = new SeedingSettings { Metric = SeedMetric.FastestLap };
        Check(SeedingResults.RankPractice(practice).First() is { DriverId: "A", Rounds: "P1" }, "practice fastest lap");
        var p2 = JsonSerializer.Deserialize<EventSessionDefinition>(JsonSerializer.Serialize(practice))!;
        p2.Round = 2;
        p2.PracticeRanking = p2.PracticeRanking! with { Metric = SeedMetric.Consecutive3 };
        var scoresP2 = SeedingResults.RankPractice(p2);
        Check(scoresP2.First() is { DriverId: "B", Rounds: "P2" }, "practice consecutive laps");
        Check(SeedingResults.PracticeSources([practice,p2], cls.Id, practice.Entrants).SequenceEqual([p2,practice]), "each ranked practice offered separately");
        Check(!SeedingResults.PracticeSources([practice], "other", practice.Entrants).Any(), "practice restricted to class");
        Check(!SeedingResults.PracticeSources([practice], cls.Id, [new SessionEntrant { DriverId="absent" }]).Any(), "no scores for current roster");
        var roster = SeedingResults.Order([new SessionEntrant { DriverId="absent" }, ..practice.Entrants], scoresP2);
        Check(roster.Select(d => d.DriverId).SequenceEqual(["B","A","absent"]), "practice keeps unscored drivers last");
        Check(OverallQualifyingSeed.IsRanked(QualificationOrder.PracticeResults), "practice uses ranked heat splitting");
        Check(SeedingResults.Rank([practice,p2],cls.Id,rules).Count==0 && OverallQualifyingSeed.BestRuns([practice,p2],cls.Id).Count==0,
            "practice is lineup only");
        var practiceReport = RaceReports.EventStandings(new RaceDayEventDefinition { Sessions=[practice,p2] },cls.Id,new(SessionType.ClassPractice,2));
        Check(practiceReport.Sections.First().Rows.First()[1]=="B", "practice report respects selected round");
        p2.ProgressStatus = EventSessionStatus.Running;
        Check(SeedingResults.RankPractice(p2).Count==0, "running practice excluded");
        practice.PracticeRanking = new SeedingSettings { Metric = SeedMetric.AverageBest, AverageLaps = 6 };
        Check(SeedingResults.RankPractice(practice).Count==0, "practice custom lap minimum");
        var a=Heat("A",1,8,20,10,12,9);
        var b=Heat("B",1,10,10,10,10,10);
        var a2=Heat("A",2,9,9,9);
        var pending=Heat("C",1,1,1,1);
        pending.ProgressStatus=EventSessionStatus.Running;
        var other=Heat("D",1,2,2,2);
        other.ClassId="other";
        var q=new EventSessionDefinition { ClassId=cls.Id,SessionType=SessionType.Qualifying };
        List<EventSessionDefinition> all=[q,a,b,pending,other];
        var fresh = new ClassDefinition { Id = cls.Id };
        Check(SeedingResults.NextRound([], fresh) == null, "disabled class omitted from seeding");
        Check(SeedingResults.NextRound([other], cls) == 1, "enabled class can start S1 independently");
        Check(SeedingResults.NextRound(all, fresh) == 2, "continue saved event after changing class defaults");
        Check(SeedingResults.NextRound([a, a2], cls) == null, "respect class round count");
        Check(SeedingResults.RulesFor(all, fresh) == rules, "event rules override class defaults");
        Check(SeedingResults.HasScoresForRoster(all, fresh, a.Entrants), "prompt Q1 for scored drivers");
        Check(!SeedingResults.HasScoresForRoster(all, fresh, pending.Entrants), "no prompt from running or unrelated drivers");
        Check(!SeedingResults.HasScoresForRoster([other], fresh, other.Entrants), "wrong class excluded");
        var next = SavedRoundEditor.CreatePlaceholder(fresh, new(SessionType.Seeding, 2), all);
        Check(next.SeedingRules == rules && next.TargetLaps == 12 && next.RaceFormat == RaceFormat.Laps, "S2 inherits S1");
        Check(SeedingResults.Rank(all, cls.Id, rules with { Metric = SeedMetric.FastestLap })[0].DriverId == "A" &&
            SeedingResults.Rank(all, cls.Id, SeedingResults.RulesFor(all, fresh))[0].DriverId == "B", "Q1 recalculation preserves seeding");
        foreach (var (metric,expected) in new[] { (SeedMetric.FastestLap,8L), (SeedMetric.Consecutive2,21L),
            (SeedMetric.Consecutive3,31L), (SeedMetric.Consecutive5,59L), (SeedMetric.LapsTime,59L), (SeedMetric.Average3,9L) })
        {
            var scores=SeedingResults.Rank(all,cls.Id,rules with { Metric=metric });
            Check(scores.Count==2 && scores.Single(s=>s.DriverId=="A").Ticks==TimeSpan.TicksPerSecond*expected,metric.ToString());
        }
        var varied=Heat("E",1,10,40,9,11,12,8);
        long TimeFor(SeedMetric metric,int n=4) =>
            SeedingResults.Rank([varied],cls.Id,rules with {Metric=metric,AverageLaps=n}).Single().Ticks;
        Check(TimeFor(SeedMetric.Average5)==TimeSpan.FromSeconds(10).Ticks,"fastest five skip the slow lap");
        Check(TimeFor(SeedMetric.Consecutive5)==TimeSpan.FromSeconds(80).Ticks,"five consecutive include slow lap");
        Check(TimeFor(SeedMetric.AverageBest)==TimeSpan.FromSeconds(9.5).Ticks,"custom best four");
        Check(TimeFor(SeedMetric.AverageAll)==TimeSpan.FromSeconds(15).Ticks,"whole run average");
        var custom=rules with { Metric=SeedMetric.AverageBest, AverageLaps=7 };
        Check(SeedingResults.Rank([varied],cls.Id,custom).Count==0,"insufficient valid laps");
        Check(JsonSerializer.Deserialize<SeedingSettings>(JsonSerializer.Serialize(custom))!.RankingLabel()=="Average of best 7 laps","custom count persists");
        var broken=Heat("X",1,2,3,4,5);
        broken.Laps.RemoveAt(1);
        Check(SeedingResults.Rank([broken],cls.Id,rules).Count==0,"no gap bridging");
        Check(SeedingResults.Rank([a2,a],cls.Id,rules with { Metric=SeedMetric.LapsTime })[0].Laps==5,"laps before elapsed");
        all.Add(a2);
        var ranked=SeedingResults.Rank(all,cls.Id,rules);
        Check(ranked[0].DriverId=="A" && ranked[0].Rounds=="S2","best run across rounds");
        var both=SeedingResults.Rank(all,cls.Id,rules with { CountBest=2 });
        Check(both[0].Ticks==TimeSpan.TicksPerSecond*29 && both[0].Runs==2 && both[1].Runs==1,"best N and partial results");
        var drivers=SeedingResults.Order([pending.Entrants[0],b.Entrants[0],a.Entrants[0]],ranked);
        var heats=OverallQualifyingSeed.SplitHeats(drivers,2,OverallQualifyingSeed.IsRanked(QualificationOrder.SeedingResults));
        Check(heats.Count==2 && heats[^1][0].DriverId=="A" && heats[0][1].DriverId=="C","fastest heat last, unscored included");
        Check(OverallQualifyingSeed.BestRuns(all,cls.Id).Count==0,"exclude from qualifying");
        var ev=new RaceDayEventDefinition { Sessions=all };
        Check(SeriesScoring.QualifyingOrder(ev,cls.Id).Count==0 && SeriesScoring.MainOrder(ev,cls.Id).Count==0,"no series placements");
        Check(RaceSchedule.AvailableRounds(all).Select(r=>r.Label).SequenceEqual(["S1","S2","Q1"]),"separate rounds");
        Check(RaceReports.EventStandings(ev,cls.Id,new(SessionType.Seeding)).Sections[0].Rows[0][1]=="A","overall results report");
        Check(RaceReports.EventStandings(ev,cls.Id,new(SessionType.Seeding,1)).Sections[0].Rows[0][1]=="B","single round report");
        q.QualificationOrder=QualificationOrder.SeedingResults;
        q.Entrants.Add(new SessionEntrant { DriverId="B",SeedingPosition=1,SeedRank=17 });
        var copy=JsonSerializer.Deserialize<EventSessionDefinition>(JsonSerializer.Serialize(q))!;
        Check(copy.Entrants[0].SeedingPosition==1 && copy.Entrants[0].SeedRank==17,"Q1 override independent from manual rank");
        Check(RaceReports.Lineups(ev,cls.Id,new(SessionType.Qualifying,1)).Sections.Single().Rows[0][3]=="1","print edited seed");
        return count;
    }
}
