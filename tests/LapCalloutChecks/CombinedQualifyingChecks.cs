using System.Text.Json;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

internal static class CombinedQualifyingChecks
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool ok,string label)
        {
            if (!ok) throw new Exception("Combined qualifying: " + label);
            checks++;
        }
        var cls = new ClassDefinition { Id="stock",Name="Stock",QualifyingCountBest=2 };
        var ev = new RaceDayEventDefinition();
        EventSessionDefinition Heat(string driver,int round,int laps,int time)
        {
            var heat=SavedRoundEditor.CreatePlaceholder(cls,new(SessionType.Qualifying,round),[]);
            heat.Entrants.Add(new SessionEntrant { CarNumber=1, DriverId=driver, DriverName=driver });
            heat.Results.Add(new StandingRow { CarNumber=1, DriverName=driver,Laps=laps,TotalTime=$"5:{time:00}.000" });
            heat.ProgressStatus=EventSessionStatus.Completed;
            ev.Sessions.Add(heat);
            return heat;
        }
        Heat("A",1,12,1);
        Heat("A",2,5,1);
        Heat("A",3,8,5);
        Heat("B",1,6,2);
        Heat("B",2,11,2);
        Heat("B",3,10,4);
        Heat("B",2,11,9);
        Heat("C",1,10,9);
        Heat("C",2,11,5);
        Heat("D",1,14,8);
        Heat("D",2,15,5).ProgressStatus=EventSessionStatus.Running;
        Heat("A",4,99,1).SessionType=SessionType.Seeding;
        Heat("A",4,99,1).ClassId="another";
        var runs=OverallQualifyingSeed.BestRuns(ev.Sessions,cls.Id);
        Check(runs.Select(r=>r.DriverId).SequenceEqual(["B","C","A","D"]),"laps then combined time");
        Check(runs[0].Laps==21 && runs[0].Elapsed==606 && runs[0].Rounds=="Q2+Q3","distinct best two");
        Check(runs[2].Laps==20 && runs[2].Rounds=="Q1+Q3","individual drops");
        Check(runs[3].Laps==14,"unfinished ignored");
        Check(OverallQualifyingSeed.BestRuns(ev.Sessions,cls.Id,onlyRound:2)[0].Laps==11,"single round stays separate");
        Check(OverallQualifyingSeed.BestRuns(ev.Sessions,cls.Id,beforeRound:3).Single(r=>r.DriverId=="A").Laps==17,"no future results");
        Check(SeriesScoring.QualifyingOrder(ev,cls.Id,useEventRanking:false)[0].DriverId=="B","combined TQ");
        var entrants=ev.Sessions.SelectMany(s=>s.Entrants).DistinctBy(e=>e.DriverId).ToList();
        Check(OverallQualifyingSeed.SortEntrants(ev.Sessions,cls.Id,entrants)[0].DriverId=="B","main order");
        Check(RaceReports.EventStandings(ev,cls.Id,new(SessionType.Qualifying)).Sections[0].Rows[0][4]=="Q2+Q3","counted rounds in report");
        var saved = JsonSerializer.Deserialize<RaceDayEventDefinition>(JsonSerializer.Serialize(ev))!;
        Check(OverallQualifyingSeed.BestRuns(saved.Sessions,cls.Id)[0].Laps==21,"event rule round trip");
        foreach(var s in saved.Sessions) s.QualifyingCountBest=1;
        Check(OverallQualifyingSeed.BestRuns(saved.Sessions,cls.Id)[0].DriverId=="D","single run unchanged");
        Check(JsonSerializer.Deserialize<ClassDefinition>("{}")!.QualifyingCountBest==1,"legacy default");
        return checks;
    }
}
