using IMRCRaceControl.Models;

namespace IMRCRaceControl.Core;

public sealed record SpeechCallout(string Text, int Rate, int Volume, long QueuedAt,
    bool IsLap, string Voice, int MaxAgeMilliseconds = 500, bool IsIntermission = false,
    int PauseAfterMilliseconds = 0);

/// <summary>Lap queue policy; names and race announcements remain separate and take priority.</summary>
public sealed class SpeechCalloutQueue
{
    private readonly Queue<SpeechCallout> _names = new();
    private readonly Queue<(SpeechCallout Callout, bool KeepAll)> _laps = new();
    public int PendingLaps => _laps.Count;
    public int SkippedLaps { get; private set; }

    public void Enqueue(SpeechCallout callout, bool isSpeaking, LapSpeechBusyMode mode)
    {
        if (!callout.IsLap)
        {
            if (callout.IsIntermission) ClearIntermission();
            while (_names.Count >= 64) _names.Dequeue();
            _names.Enqueue(callout);
            return;
        }

        if (mode == LapSpeechBusyMode.KeepAll)
        {
            _laps.Enqueue((callout, true));
            return;
        }

        // Latest-only and skip modes retain the previous one-waiting-lap limit.
        // If the operator changes modes, discard any old waiting backlog.
        ClearLaps();
        if (mode == LapSpeechBusyMode.SkipWhenBusy && (isSpeaking || _names.Count > 0))
        {
            SkippedLaps++;
            return;
        }
        _laps.Enqueue((callout, false));
    }

    public bool TryDequeue(long now, out SpeechCallout callout, bool allowLaps = true)
    {
        while (_names.TryDequeue(out var name))
        {
            if (name.IsIntermission && now - name.QueuedAt > name.MaxAgeMilliseconds) continue;
            callout = name;
            return true;
        }
        if (allowLaps)
        {
            while (_laps.TryDequeue(out var lap))
            {
                if (lap.KeepAll || now - lap.Callout.QueuedAt <= lap.Callout.MaxAgeMilliseconds)
                {
                    callout = lap.Callout;
                    return true;
                }
                SkippedLaps++;
            }
        }
        callout = null!;
        return false;
    }

    public void ClearLaps()
    {
        SkippedLaps += _laps.Count;
        _laps.Clear();
    }

    public void ClearIntermission()
    {
        var count = _names.Count;
        for (int i = 0; i < count; i++)
        {
            var item = _names.Dequeue();
            if (!item.IsIntermission) _names.Enqueue(item);
        }
    }

    public void Clear() { ClearLaps(); _names.Clear(); }
    public void ResetStatistics() => SkippedLaps = 0;
}

/// <summary>Monotonic gap measured from completion of one spoken lap, not from its arrival.</summary>
public sealed class LapSpeechSpacing
{
    public const int MaximumPauseMilliseconds = 2000;
    private long? _resumeAt;
    public static int Clamp(int milliseconds) => Math.Clamp(milliseconds, 0, MaximumPauseMilliseconds);
    public void Complete(long now, int pauseMilliseconds) => _resumeAt = now + Clamp(pauseMilliseconds);
    public int RemainingMilliseconds(long now) => _resumeAt is long until
        ? (int)Math.Clamp(until - now, 0L, MaximumPauseMilliseconds) : 0;
    public void Reset() => _resumeAt = null;
}
