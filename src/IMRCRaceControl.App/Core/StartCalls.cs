using IMRCRaceControl.Models;

namespace IMRCRaceControl.Core;

public sealed class StartCalls
{
    public sealed record Driver(int Car, string Name, bool IncludePosition, int GapSeconds);
    private readonly Queue<Driver> _pending;
    private long _next;

    public static List<Driver> Roster(IEnumerable<RacerEntry> racers, IEnumerable<DriverProfile> drivers,
        IEnumerable<ClassDefinition> classes, ClassDefinition? fallback)
    {
        return racers.Where(r => r.Enabled).OrderBy(r => r.CarNumber).Select(r =>
        {
            var cls = classes.FirstOrDefault(c => c.Id == r.ClassId) ?? fallback;
            var name = drivers.FirstOrDefault(d => d.Id == r.DriverId)?.SpokenName;
            return new Driver(r.CarNumber, string.IsNullOrWhiteSpace(name) ? r.DisplayName : name,
                cls?.CallGridPositions == true, cls?.CallStaggeredNames == true ? Math.Clamp(cls.StaggerSeconds, 1, 30) : 0);
        }).ToList();
    }

    public static string Lineup(IEnumerable<Driver> drivers, bool forcePositions = false) =>
        string.Join(". ", drivers.Select((d, i) => forcePositions || d.IncludePosition
            ? $"Position {i + 1}, {d.Name}" : d.Name));

    public StartCalls(IEnumerable<Driver> drivers, StartStyle style, long now)
    {
        _pending = new(drivers.Where(d => style == StartStyle.IndividualCrossing && d.GapSeconds > 0));
        _next = now + 1000;
    }

    public bool Pending => _pending.Count > 0;

    public string? Take(long now, bool speaking, Func<int, bool> started)
    {
        while (_pending.TryPeek(out var entry) && started(entry.Car)) _pending.Dequeue();
        if (!Pending || speaking || now < _next) return null;
        var driver = _pending.Dequeue();
        _next = now + driver.GapSeconds * 1000L;
        return driver.Name;
    }
}
