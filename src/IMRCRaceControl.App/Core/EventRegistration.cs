using IMRCRaceControl.Models;
namespace IMRCRaceControl.Core;
public sealed record EventRegistrationSummary(int Drivers, int Entries, int MissingTransponders, int ScheduledRaces);

public static class EventRegistration
{
    // Count distinct drivers and driver/class entries, rather than profile defaults
    // or race lineups (which can be out of date while registrations are edited).
    public static EventRegistrationSummary Summarize(RaceDayEventDefinition? ev)
    {
        if(ev is null) return new(0,0,0,0);
        var entries = ev.DriverAssignments
            .GroupBy(a=>((a.DriverId??"").ToUpperInvariant(),(a.ClassId??"").ToUpperInvariant()))
            .ToList();
        return new(entries.Select(g=>g.Key.Item1).Distinct(StringComparer.Ordinal).Count(),entries.Count,
            entries.Count(g=>g.All(a=>string.IsNullOrWhiteSpace(a.TransponderId))),ev.Sessions.Count);
    }

    public static int DriverClassCount(RaceDayEventDefinition? ev,string driverId) =>
        ev?.DriverAssignments.Where(a=>string.Equals(a.DriverId,driverId,StringComparison.OrdinalIgnoreCase))
            .Select(a=>a.ClassId).Distinct(StringComparer.OrdinalIgnoreCase).Count() ?? 0;

    public static int ClassEntryCount(RaceDayEventDefinition? ev,string classId) =>
        ev?.DriverAssignments.Where(a=>string.Equals(a.ClassId,classId,StringComparison.OrdinalIgnoreCase))
            .Select(a=>a.DriverId).Distinct(StringComparer.OrdinalIgnoreCase).Count() ?? 0;

    // Legacy imports may contain registrations or races before their class ID
    // list was populated. Retain those classes rather than hiding saved history.
    public static List<string> ClassIdsForEvent(RaceDayEventDefinition? ev) =>
        ev is null ? [] : ev.ClassIds.Concat(ev.DriverAssignments.Select(a => a.ClassId))
            .Concat(ev.Sessions.Select(s => s.ClassId))
            .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static List<ClassDefinition> ClassesForEvent(RaceDayEventDefinition? ev, IEnumerable<ClassDefinition> definitions)
    {
        var ids = ClassIdsForEvent(ev).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return definitions.Where(c => ids.Contains(c.Id)).DistinctBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // The last race day is the default, but any completed event can be used.
    public static List<RaceDayEventDefinition> CopySources(IEnumerable<RaceDayEventDefinition> events) =>
        events.Where(ev => ev.Status == EventStatus.Completed)
            .OrderByDescending(ev => ev.EventDate.Date).ThenByDescending(ev => ev.CreatedAt)
            .ThenBy(ev => ev.Id, StringComparer.Ordinal).ToList();

    public static List<string> OrderCopiedClasses(RaceDayEventDefinition? source, IEnumerable<string> selected)
    {
        var ids = selected.Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(id => id, StringComparer.OrdinalIgnoreCase);
        return ClassIdsForEvent(source).Where(ids.ContainsKey).Select(id => ids[id])
            .Concat(ids.Values).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // Only current driver/class IDs are accepted. Duplicate source entries cannot
    // produce duplicate registrations, and no historical sessions are copied.
    private static IEnumerable<(EventDriverAssignment Entry, string DriverId, string ClassId)> CopyEligible(
        RaceDayEventDefinition? source, IEnumerable<string> selectedClasses, IEnumerable<DriverProfile> drivers)
    {
        if (source is null) yield break;
        var classes = selectedClasses.Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(id => id, StringComparer.OrdinalIgnoreCase);
        var roster = drivers.Where(d => !string.IsNullOrWhiteSpace(d.Id)).Select(d => d.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(id => id, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<(string, string)>();
        foreach (var entry in source.DriverAssignments)
            if (classes.TryGetValue(entry.ClassId ?? "", out var cls) &&
                roster.TryGetValue(entry.DriverId ?? "", out var driver) && seen.Add((driver, cls)))
                yield return (entry, driver, cls);
    }

    public static int CountCopyEntries(RaceDayEventDefinition? source, IEnumerable<string> selectedClasses,
        IEnumerable<DriverProfile> drivers) => CopyEligible(source, selectedClasses, drivers).Count();

    public static List<EventDriverAssignment> CopyEntries(RaceDayEventDefinition? source, IEnumerable<string> selectedClasses,
        IEnumerable<DriverProfile> drivers) => CopyEligible(source, selectedClasses, drivers)
        .Select(row => new EventDriverAssignment
        {
            DriverId = row.DriverId, ClassId = row.ClassId,
            TransponderId = row.Entry.TransponderId, SeedRank = row.Entry.SeedRank
        }).ToList();

    // Append without altering the existing order, entered drivers or saved races.
    public static int AddClasses(RaceDayEventDefinition ev, IEnumerable<string> requested)
    {
        if (ev.Status != EventStatus.Active) throw new InvalidOperationException("Reopen this event before adding classes.");
        var existing = ClassIdsForEvent(ev).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var id in requested.Where(id => !string.IsNullOrWhiteSpace(id)))
            if (existing.Add(id)) { ev.ClassIds.Add(id); added++; }
        return added;
    }

    public static bool Set(RaceDayEventDefinition ev, string driverId, string classId, bool included, string transponder, int seed = 0)
    {
        if (ev.Status != EventStatus.Active) throw new InvalidOperationException("Reopen this event before changing registrations.");
        if (string.IsNullOrWhiteSpace(driverId) || string.IsNullOrWhiteSpace(classId)) throw new InvalidOperationException("Select a driver and class.");
        var existing=ev.DriverAssignments.FirstOrDefault(a=>a.DriverId==driverId && a.ClassId==classId);
        var changed=included != (existing is not null);
        if(included)
        {
            if(!ev.ClassIds.Contains(classId))ev.ClassIds.Add(classId);
            if(existing is null) { existing=new EventDriverAssignment { DriverId=driverId,ClassId=classId,SeedRank=seed };ev.DriverAssignments.Add(existing); }
            existing.TransponderId=transponder.Trim();
        }
        else if(existing is not null)ev.DriverAssignments.Remove(existing);
        // Registration never removes or rebuilds saved races or changes results.
        return changed && ev.Sessions.Any(s=>s.ClassId==classId);
    }
}
