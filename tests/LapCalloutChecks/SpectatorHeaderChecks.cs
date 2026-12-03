using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

internal static class SpectatorHeaderChecks
{
    internal static int Run()
    {
        var count = 0;
        void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException(message);
            count++;
        }

        var race = new EventSessionDefinition { ClassName = "2wd Sct", Name = "2wd Sct Q1", Round = 1, Heat = 1, RaceNumber = 2 };
        var qual = SpectatorHeaderDetails.ForSession(race);
        Assert(qual == new SpectatorHeaderDetails("2wd Sct", "", "Q1", "HEAT 1", "RACE #2"), "Qualifier header uses independent display labels.");
        race.Name = "Special Trophy Qualifier";
        Assert(SpectatorHeaderDetails.ForSession(race).Detail == race.Name, "Custom session names are retained.");
        race.SessionType = SessionType.Race;
        race.MainLeg = 3; race.MainRunCount = 3; race.Heat = 2; race.RaceNumber = 8; race.Name = "2wd Sct B Main 3";
        var main = SpectatorHeaderDetails.ForSession(race);
        Assert(main == new SpectatorHeaderDetails("2wd Sct", "", "M3", "B-MAIN", "RACE #8"), "Main header retains leg and main letter.");
        Assert(qual.Round == "Q1" && qual.RaceNumber == "RACE #2", "Captured identity does not follow later changes to a session.");
        race.CombinedMembers = [new(), new()]; race.ClassName = "2wd Sct + Grom"; race.Name = "Race #8 — Combined Classes: 2wd Sct + Grom";
        Assert(SpectatorHeaderDetails.ForSession(race).ClassName == "2wd Sct + Grom", "Combined class names remain visible.");
        Assert(SpectatorHeaderDetails.ForSession(null) == new SpectatorHeaderDetails("NO RACE SELECTED", "Load a race from Race Control", "", "", ""), "No race selected has no stale race labels.");
        Assert(SpectatorHeaderDetails.Practice(5) == new SpectatorHeaderDetails("PRACTICE", "5 active drivers", "", "", ""), "Practice retains active driver count and no race labels.");
        return count;
    }
}
