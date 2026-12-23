using IMRCRaceControl.Models;

namespace IMRCRaceControl.Core;

// The caller supplies a monotonic clock. A pause freezes the remaining time.
public sealed class PreRaceSequence
{
    private readonly Dictionary<int,string> _messages;
    private long _lastTick;
    private long _remaining;
    private int _lastSecond;
    public PreRaceSettings Settings { get; }
    public bool Paused { get; private set; }
    public int Seconds => (int)((_remaining + 999) / 1000);
    public bool Finished => _remaining == 0;

    public PreRaceSequence(PreRaceSettings settings, bool betweenHeats, long now)
    {
        if (settings.Error() is string error) throw new ArgumentException(error);
        Settings = settings;
        _lastTick = now;
        _remaining = (betweenHeats ? settings.BetweenHeatSeconds : settings.LeadSeconds) * 1000L;
        _lastSecond = Seconds + 1;
        _messages = settings.Cues.Where(c => c.Enabled).ToDictionary(c => c.Seconds,c => c.Message);
    }

    public bool CanStart(bool dashboardReady, int missingDrivers) =>
        Finished && !Paused && Settings.StartAtZero && dashboardReady && missingDrivers == 0;

    public void Extend(int seconds)
    {
        if (Finished || seconds is not (5 or 15)) return;
        _remaining += seconds * 1000L;
        _lastSecond = Seconds + 1;
    }

    public void Hold() => Paused = true;
    public void Resume(long now)
    {
        _lastTick = now;
        Paused = false;
    }

    public string? Tick(long now)
    {
        if (Paused || Finished) return null;
        long elapsed = Math.Max(0,now - _lastTick);
        _lastTick = now;
        // Don't start a race or play stale cues after a suspended computer or a blocked UI.
        if (elapsed > 2000) { Hold(); return null; }
        _remaining = Math.Max(0,_remaining - elapsed);
        int previous = _lastSecond;
        _lastSecond = Seconds;
        if (Finished || Seconds == previous) return null;
        if (Seconds <= Settings.CountdownSeconds) return Seconds.ToString();
        for (int second = Seconds; second < previous; second++)
            if (_messages.TryGetValue(second, out var message)) return message;
        return null;
    }

    public static string Expand(string message, int seconds, string race, string drivers, string? lineup = null)
    {
        static string Unit(int value, string unit) => $"{value} {unit}" + (value == 1 ? "" : "s");
        var time = string.Join(" ", new[] { seconds >= 60 ? Unit(seconds / 60,"minute") : "",
            seconds % 60 > 0 ? Unit(seconds % 60,"second") : "" }.Where(s => s.Length > 0));
        return message.Replace("{time}",time).Replace("{race}",race).Replace("{drivers}",drivers).Replace("{lineup}",lineup ?? drivers);
    }
}
