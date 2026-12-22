using IMRCRaceControl.Core;
using IMRCRaceControl.Models;
using System.Text.Json;

internal static class PreRaceChecks
{
    public static int Run()
    {
        int count = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("Pre-race: " + name);
            count++;
        }
        var settings = JsonSerializer.Deserialize<AppSettings>("{}")!.PreRace;
        Check(!settings.StartAtZero && !settings.AfterAutoLoad, "manual by default");
        var full = new PreRaceSequence(settings,false,0);
        var calls = new List<int>();
        for (long t = 0; t <= 1800000; t += 100)
            if (full.Tick(t) != null) calls.Add(full.Seconds);
        Check(calls.SequenceEqual([1800,1200,600,180,120,5,4,3,2,1]), "all scheduled calls exactly once");
        Check(full.Finished && !full.CanStart(true,0) && full.Tick(1801000)==null,"manual finish");
        var shortRace = new PreRaceSequence(settings,true,0);
        Check(shortRace.Tick(0) == settings.Cues[3].Message && shortRace.Seconds == 180,"skip early calls");
        Check(shortRace.Tick(23)==null,"no duplicate initial message");
        var custom = settings with { CountdownSeconds=2, LeadSeconds=5, StartAtZero=true,
            Cues=[new(3,"Track open"),new(4,"Disabled",false)] };
        var sequence = new PreRaceSequence(custom,false,0);
        Check(sequence.Tick(0)==null && sequence.Tick(1000)==null,"disabled message");
        sequence.Hold();
        Check(sequence.Tick(50000)==null && sequence.Seconds==4,"hold");
        sequence.Resume(50000);
        Check(sequence.Tick(51000)=="Track open" && sequence.Tick(51500)==null,"resume");
        Check(sequence.Tick(52000)=="2" && sequence.Tick(53000)=="1" && !sequence.CanStart(true,0),"final countdown");
        sequence.Tick(54000);
        Check(sequence.CanStart(true,0) && !sequence.CanStart(false,0) && !sequence.CanStart(true,1),"automatic start guards");
        var extended = new PreRaceSequence(custom,false,0);
        extended.Tick(0);
        extended.Tick(1000);
        extended.Extend(5);
        extended.Extend(15);
        Check(extended.Seconds == 24, "extend custom sequence");
        extended.Hold();
        extended.Tick(30000);
        Check(extended.Seconds == 24, "held extension");
        extended.Resume(30000);
        for (int t=1;t<=20;t++) extended.Tick(30000+t*1000);
        Check(extended.Tick(51000)=="Track open","extended cue");
        var sleep = new PreRaceSequence(custom,false,0);
        Check(sleep.Tick(7000)==null && sleep.Paused && !sleep.CanStart(true,0),"hold after sleep");
        var silent = new PreRaceSequence(custom with { CountdownSeconds=0 },false,0);
        for (int i=0; i<4; i++) silent.Tick(i*1000);
        Check(silent.Tick(4000)==null,"silent final");
        Check(PreRaceSequence.Expand("{race} in {time}. {drivers}",61,"S1","Pat, Alex")=="S1 in 1 minute 1 second. Pat, Alex","custom template");
        Check(PreRaceSettings.TryTime("30:00",out int lead) && lead==1800 && PreRaceSettings.Clock(lead)=="30:00","minutes");
        Check(!PreRaceSettings.TryTime("01:60",out _) && !PreRaceSettings.TryTime("0",out _) && !PreRaceSettings.TryTime("-1",out _),"invalid times");
        Check((custom with { Cues=[new(3,"One"),new(3,"Two")] }).Error()!=null,"duplicate cue");
        Check((custom with { Cues=[new(2,"One")] }).Error()!=null,"count overlap");
        Check((custom with { Cues=[new(3,"")] }).Error()!=null,"empty message");
        var saved = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(new AppSettings { PreRace=custom }))!.PreRace;
        Check(saved.StartAtZero && saved.Cues.SequenceEqual(custom.Cues) && saved.LeadSeconds==5,"persist");
        return count;
    }
}
