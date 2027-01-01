using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

internal static class RaceFinishGraceChecks
{
    internal static int Run()
    {
        var checks = 0;
        void Check(bool ok, string label) { if (!ok) throw new InvalidDataException("Finish grace: " + label); checks++; }
        var start = DateTimeOffset.Parse("2026-11-01T12:00:00Z");
        var cars = new[] { new RacerEntry { CarNumber = 1, DriverName = "One", Enabled = true },
            new RacerEntry { CarNumber = 2, DriverName = "Two", Enabled = true },
            new RacerEntry { CarNumber = 3, DriverName = "Three", Enabled = true } };
        RaceEngine Begin(StartStyle style, RaceFormat format = RaceFormat.Timed, int grace = 30)
        {
            var e = new RaceEngine();
            e.Start(cars, TimeSpan.FromSeconds(10), 2, format, TimeSpan.Zero, SessionType.Qualifying, style, start, grace);
            return e;
        }
        PassingResult Pass(RaceEngine e,int car,int seconds) => e.RegisterPassing(car,"test",start.AddSeconds(seconds));
        StandingRow Row(RaceEngine e,int car,int seconds) => e.GetStandings(start.AddSeconds(seconds)).Single(r=>r.CarNumber==car);
        var tone = Begin(StartStyle.Tone, grace:5);
        Pass(tone,1,1); Pass(tone,2,2); Pass(tone,2,6);
        var timedFinish = Pass(tone,1,11);
        Check(timedFinish.Lap?.Finished == true && timedFinish.DriverFinished,"normal final crossing remains valid and signals driver finish");
        Check(RaceAudioSchedule.DriverFinishText(timedFinish,SessionType.Qualifying,new AppSettings(),"One")=="One finished.", "Timed qualifier announces finish");
        tone.Tick(start.AddSeconds(14));
        Check(tone.State != RaceState.Complete && Row(tone,2,14).Status=="FINAL LAP","waits entire grace");
        var timedOut = Pass(tone,2,15);
        Check(!timedOut.Accepted && !timedOut.DriverFinished && RaceAudioSchedule.DriverFinishText(timedOut,SessionType.Qualifying,new AppSettings(),"Two") is null,"cutoff rejects passing and does not falsely announce finish");
        Check(tone.State == RaceState.Complete && tone.AllDriversFinished,"global clock closes all stalled drivers");
        Check(Row(tone,2,15).Status=="DNF" && Row(tone,2,15).Laps==1 && !Row(tone,2,15).IsFinished,"timeout preserves earned laps without false finish");
        Check(Row(tone,3,15).Status=="DNF" && Row(tone,3,15).Laps==0,"never started racer cannot block race");
        var individual=Begin(StartStyle.IndividualCrossing,grace:5);
        Pass(individual,1,0);Pass(individual,2,4);Pass(individual,1,7);Pass(individual,2,10);
        individual.Tick(start.AddSeconds(15));
        Check(Row(individual,1,15).Status=="DNF" && Row(individual,2,15).Status=="FINAL LAP" && individual.State!=RaceState.Complete,"separate personal deadlines");
        Check(Pass(individual,2,18).Lap?.Finished==true,"later starter receives own full grace");
        Check(!Pass(individual,3,18).Accepted,"cannot open a full new clock during final grace");
        individual.Tick(start.AddSeconds(19));
        Check(individual.State==RaceState.Complete && Row(individual,3,19).Status=="DNF","unstarted racer closes when last personal grace ends");
        var leader=Begin(StartStyle.LeaderCrossing,grace:5);
        Pass(leader,1,4);Pass(leader,2,8);leader.Tick(start.AddSeconds(18));
        Check(leader.State!=RaceState.Complete,"leader clock grace begins at crossing, not arming");
        leader.Tick(start.AddSeconds(19));
        Check(leader.State==RaceState.Complete,"leader clock times out at shared deadline");
        var laps=Begin(StartStyle.Tone,RaceFormat.Laps,5);
        Pass(laps,1,1);Pass(laps,2,1);Pass(laps,1,5);Pass(laps,2,6);Pass(laps,1,9);
        Check(Pass(laps,2,12).Lap?.Finished==true,"lap target opens grace and allows final crossing");
        laps.Tick(start.AddSeconds(14));
        Check(laps.State==RaceState.Complete && Row(laps,3,14).Status=="DNF","lap target closes stalled racer on cutoff");
        Check(Begin(StartStyle.Tone,grace:0).FinishGraceSeconds==5 && Begin(StartStyle.Tone,grace:100).FinishGraceSeconds==60,"limits are enforced");
        var defaults=new AppSettings();
        Check(defaults.RaceFinishGraceSeconds==30 && !defaults.AllowMainsTrackRecords,"new and migrating settings default correctly");
        var restored=System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"RaceFinishGraceSeconds\":45,\"AllowMainsTrackRecords\":true}")!;
        Check(restored.RaceFinishGraceSeconds==45 && restored.AllowMainsTrackRecords,"new preferences persist");
        return checks;
    }
}
