using IMRCRaceControl.Models;

namespace IMRCRaceControl.Core;

public sealed record SpeechCallout(string Text, int Rate, int Volume, long QueuedAt,
    bool IsLap, string Voice, int MaxAgeMilliseconds = 500, bool IsIntermission = false,
    int PauseAfterMilliseconds = 0, bool IsDriverFinish = false);

/// <summary>Lap queue policy; names and race announcements remain separate and take priority.</summary>
public sealed class SpeechCalloutQueue
{
    private readonly Queue<SpeechCallout> _names = new();
    // Accepted finishing crossings have priority over routine speech and laps.
    private readonly Queue<SpeechCallout> _finishNames = new();
    private readonly Queue<SpeechCallout> _laps = new();
    private LapSpeechBusyMode _lapMode;
    public const int MinimumAgeMilliseconds = 250;
    public const int MaximumAgeMilliseconds = 10000;
    public static int WaitingLimit(LapSpeechBusyMode mode) => mode switch
    {
        LapSpeechBusyMode.SkipWhenBusy => 0,
        LapSpeechBusyMode.KeepTwo => 2,
        LapSpeechBusyMode.KeepThree => 3,
        LapSpeechBusyMode.KeepAll => int.MaxValue,
        _ => 1
    };
    public static bool PreservesQueuedLaps(LapSpeechBusyMode mode) =>
        mode is LapSpeechBusyMode.KeepTwo or LapSpeechBusyMode.KeepThree or LapSpeechBusyMode.KeepAll;
    public int PendingLaps => _laps.Count;
    public int SkippedLaps { get; private set; }

    public void Enqueue(SpeechCallout callout, bool isSpeaking, LapSpeechBusyMode mode)
    {
        if (!callout.IsLap)
        {
            if (callout.IsDriverFinish)
            {
                _finishNames.Enqueue(callout);
                return;
            }
            if (callout.IsIntermission) ClearIntermission();
            while (_names.Count >= 64) _names.Dequeue();
            _names.Enqueue(callout);
            return;
        }

        // Changing queue policies must not leave old unlimited entries exempt from age.
        if (_lapMode != mode) ClearLaps();
        _lapMode = mode;
        if (mode == LapSpeechBusyMode.KeepAll)
        {
            _laps.Enqueue(callout);
            return;
        }

        if (mode == LapSpeechBusyMode.SkipWhenBusy)
        {
            ClearLaps();
            if (isSpeaking || _names.Count > 0 || _finishNames.Count > 0)
            {
                SkippedLaps++;
                return;
            }
        }
        else if (mode == LapSpeechBusyMode.LatestOnly)
        {
            // Preserve the original latest-only mode: a new lap replaces the waiting one.
            ClearLaps();
        }
        else
        {
            // Two/three-lap queues preserve the oldest waiting calls, but expired
            // entries must not occupy a slot and cause a fresh lap to be skipped.
            while (_laps.TryPeek(out var oldest) && callout.QueuedAt - oldest.QueuedAt > oldest.MaxAgeMilliseconds)
            {
                _laps.Dequeue();
                SkippedLaps++;
            }
            if (_laps.Count >= WaitingLimit(mode))
            {
                SkippedLaps++;
                return;
            }
        }
        _laps.Enqueue(callout);
    }

    public bool TryDequeue(long now, out SpeechCallout callout, bool allowLaps = true)
    {
        if (_finishNames.TryDequeue(out var finish))
        {
            callout = finish;
            return true;
        }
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
                if (_lapMode == LapSpeechBusyMode.KeepAll || now - lap.QueuedAt <= lap.MaxAgeMilliseconds)
                {
                    callout = lap;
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

    public void ClearNonFinish() { ClearLaps(); _names.Clear(); }
    public void Clear() { ClearNonFinish(); _finishNames.Clear(); }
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
