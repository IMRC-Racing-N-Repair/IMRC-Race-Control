using IMRCRaceControl.Core;
using IMRCRaceControl.Models;
internal static class NextRaceChecks
{
    public static int Run()
    {
        int count=0;
        void Check(bool v,string label){if(!v)throw new Exception("Next race: "+label);count++;}
        var current=new EventSessionDefinition{Id="a",QueueOrder=1,ClassId="stock",RaceNumber=1,Heat=1};
        var skipped=new EventSessionDefinition{Id="b",QueueOrder=2,ProgressStatus=EventSessionStatus.Skipped};
        var next=new EventSessionDefinition{Id="c",QueueOrder=3,ClassId="stock",ClassName="Stock",RaceNumber=2,Heat=2,Entrants=[new(){CarNumber=2,DriverName="Mike"},new(){CarNumber=1,DriverName="Josh",Nickname="Yoshi"}]};
        var races=new[]{next,skipped,current};
        var preview=NextRacePreview.Build(races,"a");
        Check(preview.Heading.Contains("Race 2 · Stock · Q1, Heat 2/2"),"queue order and skipped races");
        Check(preview.CompactHeading=="Next Up: Race 2","compact summary uses the same actual next race number");
        Check(preview.Names.StartsWith("1  Yoshi")&&preview.Names.EndsWith("2  Mike"),"car order and display names");
        current.ProgressStatus=EventSessionStatus.Completed;
        Check(NextRacePreview.Build(races,"a")==preview,"finished screen retains upcoming lineup");
        next.Entrants[0].Nickname="Speedy";
        Check(NextRacePreview.Build(races,"a").Names.Contains("Speedy"),"lineup edits refreshed");
        Check(NextRacePreview.Build(races,"c").Names.Contains("Final race"),"last race message");
        Check(NextRacePreview.Build(races,"c").CompactHeading=="","last race has no bogus upcoming number");
        Check(NextRacePreview.Build([],null).CompactHeading=="","empty schedule hides compact next race");
        Check(NextRacePreview.Build([],null).Names=="No races scheduled","empty schedule");
        Check(NextRacePreview.Build(races,null).Heading.Contains("Race 2"),"no selected race uses first pending");
        next.SessionType=SessionType.Race;next.MainLeg=2;next.MainRunCount=3;next.Heat=1;next.Entrants.Clear();
        var main=NextRacePreview.Build(races,"a");
        Check(main.Heading.Contains("M2, A-Main 2/3"),"main labels and round transition");
        Check(main.Names=="Lineup pending","unfilled main");
        Check(main.CompactHeading=="Next Up: Race 2","compact next race follows mains");

        var first = new StandingRow { DriverName="Joshua Charles", BestLap="5.251", BestLapNumber="3", IsFastestLap=true };
        var second = new StandingRow { DriverName="Benton", BestLap="5.251", BestLapNumber="7", IsFastestLap=true };
        var slower = new StandingRow { DriverName="Aaron", BestLap="5.500", IsFastestLap=false };
        Check(RaceSummaryDisplay.Fastest([])=="Fastest: —","empty race fastest summary");
        Check(RaceSummaryDisplay.Fastest([slower,first])=="Fastest: 5.251 Joshua Charles (L3)","fastest time first then driver");
        Check(RaceSummaryDisplay.Fastest([first,second])=="Fastest: 5.251 Joshua Charles (L3) / 5.251 Benton (L7)","tied fastest drivers retained");

        // Match physical 720p client area at 100%, 150% and 200% Windows DPI.
        foreach (var dpi in new[] {1d, 1.25, 1.5, 2d})
        {
            var small = DesktopDisplayLayout.Resolve(dpi,dpi,1245,620);
            Check(small.Compact && Math.Abs(small.ScaleX*dpi-1)<0.000001 && Math.Abs(small.ScaleY*dpi-1)<0.000001,
                "720p uses compact physical-pixel layout regardless of Windows scale");
            var large = DesktopDisplayLayout.Resolve(dpi,dpi,1920,1030);
            Check(!large.Compact && Math.Abs(large.ScaleX*dpi-1)<0.000001,"normal-size dashboard remains unchanged");
        }
        var undersized = DesktopDisplayLayout.Resolve(1.5,1.5,1000,500);
        Check(undersized.Compact && undersized.ScaleX*1.5 < 1 && undersized.ScaleX == undersized.ScaleY,"exceptionally small screen fits uniformly");
        Check(Math.Abs(DesktopDisplayLayout.WindowDips(1360,1280,1.5)-1280d/1.5)<0.000001,
            "initial window fits 720p monitor in physical pixels");
        Check(DesktopDisplayLayout.WindowDips(620,660,1.5)*1.5==620,"minimum window height does not grow with DPI");
        return count;
    }
}
