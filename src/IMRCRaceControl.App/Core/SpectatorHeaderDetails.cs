using IMRCRaceControl.Models;

namespace IMRCRaceControl.Core;

// Keep the display fields separate so the desktop and LAN scoreboard share the same
// race identity without parsing a formatted heading or losing a custom session name.
internal sealed record SpectatorHeaderDetails(string ClassName, string Detail, string Round, string Heat, string RaceNumber)
{
    internal static SpectatorHeaderDetails ForSession(EventSessionDefinition? session)
    {
        if (session is null)
            return new("NO RACE SELECTED", "Load a race from Race Control", "", "", "");

        var className = string.IsNullOrWhiteSpace(session.ClassName) ? session.Name : session.ClassName;
        var heat = session.SessionType == SessionType.Race ? $"{session.HeatMainDisplay}-MAIN" : $"HEAT {session.Heat}";
        var mainName = $"{className} {session.HeatMainDisplay} Main";
        var redundantName = session.Name == className || session.Name == $"{className} {session.RoundLabel}" ||
            (session.SessionType == SessionType.Race && (session.Name == mainName || session.Name == $"{mainName} {session.MainLeg}")) ||
            session.IsCombinedRace;
        return new(className, redundantName ? "" : session.Name, session.RoundLabel, heat, $"RACE #{session.RaceNumber}");
    }

    internal static SpectatorHeaderDetails Practice(int active) => new("PRACTICE", $"{active} active drivers", "", "", "");
}
