using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

internal static class DriverInactivityChecks
{
    public static int Run()
    {
        var today = new DateTime(2027, 1, 1);
        var cutoff = today.AddMonths(-6);
        var drivers = Enumerable.Range(0, 11).Select(i => new DriverProfile
        {
            Id = $"driver-{i}", FirstName = i is 0 or 1 ? "Alex" : $"Driver {i}", LastName = "Racer",
            Nickname = i == 0 ? "Speedy" : ""
        }).ToArray();
        var events = new List<RaceDayEventDefinition>();
        RaceDayEventDefinition Add(DateTime date, string name)
        {
            var ev = new RaceDayEventDefinition { EventDate = date, Name = name,
                CreatedAt = new DateTimeOffset(today, TimeSpan.Zero),
                Track = new TrackProfile { Name = "Test Raceway" } };
            events.Add(ev);
            return ev;
        }
        void Session(RaceDayEventDefinition ev, int i, SessionType type = SessionType.Race,
            EventSessionStatus status = EventSessionStatus.Completed, int laps = 5, string resultStatus = "",
            bool lapOnly = false)
        {
            var session = new EventSessionDefinition { Name = "Heat", ClassName = "Slash", SessionType = type,
                ProgressStatus = status };
            session.Entrants.Add(new SessionEntrant { CarNumber = 1, DriverId = drivers[i].Id,
                DriverName = drivers[i].FullName });
            if (lapOnly)
                session.Laps.Add(new LapRecord(1, 1, drivers[i].FullName, 1, TimeSpan.FromSeconds(5),
                    TimeSpan.FromSeconds(5), new DateTimeOffset(ev.EventDate, TimeSpan.Zero), "imported", false));
            else
                session.Results.Add(new StandingRow { CarNumber = 1, Laps = laps, Status = resultStatus });
            ev.Sessions.Add(session);
        }
        var old = Add(cutoff.AddDays(-15), "Old event");
        for (int i = 0; i < 9; i++) Session(old, i);
        var older = Add(cutoff.AddDays(-30), "Older event");
        Session(older, 0);
        Session(older, 10, SessionType.Seeding, lapOnly: true);
        var boundary = Add(cutoff, "Cutoff");
        Session(boundary, 2, SessionType.Qualifying);
        var recent = Add(today.AddDays(-7), "Recent event");
        Session(recent, 1, SessionType.Qualifying);
        Session(recent, 3, SessionType.Practice);
        Session(recent, 4, SessionType.ClassPractice);
        Session(recent, 5, laps: 0, resultStatus: "DNS");
        Session(recent, 6, status: EventSessionStatus.Planned);
        Session(recent, 7, resultStatus: "DNF");
        Session(recent, 9, laps: 0);
        Session(recent, 9, status: EventSessionStatus.Skipped);
        Session(recent, 9, status: EventSessionStatus.Loaded);
        Session(recent, 9, status: EventSessionStatus.Running);
        Session(Add(today.AddDays(1), "Future event"), 8);
        var rows = DriverInactivityReport.Find(drivers, events, cutoff, today);
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Inactive drivers: " + message);
            checks++;
        }
        Check(rows.Select(r => r.DriverId).ToHashSet().SetEquals(new[] {"driver-0", "driver-3",
            "driver-4", "driver-5", "driver-6", "driver-8", "driver-10"}),
            "includes only previously racing drivers without competition on or after cutoff");
        Check(rows[0].DriverId == "driver-10", "sorts oldest date first and includes lap-only seeding");
        var sameName = rows.Single(r => r.DriverId == "driver-0");
        Check(sameName.Nickname == "Speedy" && sameName.DriverName == "Alex Racer", "shows current driver identity");
        Check(sameName.LastRaced == cutoff.AddDays(-15) &&
            sameName.DaysInactive == (today - cutoff.AddDays(-15)).Days &&
            sameName.LastEvent == "Old event" && sameName.LastClass == "Slash" &&
            sameName.LastTrack == "Test Raceway", "original event date and last competition details");
        Check(sameName.LastRacedDisplay == UsDateText.Format(cutoff.AddDays(-15)), "US date format");
        Check(DriverInactivityReport.Find(drivers, events, cutoff.AddDays(-20), today)
            .Select(r => r.DriverId).SequenceEqual(new[] { "driver-10" }), "custom cutoff");
        Check(DriverInactivityReport.Find(drivers, events, cutoff.AddYears(-1), today).Count == 0, "empty report");
        try
        {
            DriverInactivityReport.Find(drivers, events, today.AddDays(1), today);
            throw new InvalidOperationException("Future cutoff accepted");
        }
        catch (ArgumentOutOfRangeException) { checks++; }
        return checks;
    }
}
