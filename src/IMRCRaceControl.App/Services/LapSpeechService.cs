using System.Speech.Synthesis;
using System.Windows.Threading;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Services;

/// <summary>UI-dispatcher-owned, asynchronous local Windows speech.</summary>
public sealed class LapSpeechService : IDisposable
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly SpeechCalloutQueue _pending = new();
    private readonly LapSpeechSpacing _spacing = new();
    private readonly DispatcherTimer _pauseTimer;
    private int _currentLapPauseMilliseconds;

    public LapSpeechService()
    {
        _pauseTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher);
        _pauseTimer.Tick += PauseTimer_Tick;
    }

    private void PauseTimer_Tick(object? sender, EventArgs e)
    {
        _pauseTimer.Stop();
        Pump();
    }
    private SpeechSynthesizer? _synth;
    private Prompt? _current;
    private bool _currentIsLap;
    private bool _currentIsIntermission;
    private bool _currentIsDriverFinish;
    private string _defaultVoice = string.Empty;
    private AnnouncerVoice[] _voices = [];
    private bool _disposed;
    private long _lapStartedAt;
    private long _completedLapMilliseconds;
    private int _completedLapCount;
    public int StartedLapCount { get; private set; }
    public int SkippedLapCount => _pending.SkippedLaps;
    public int PendingLapCount => _pending.PendingLaps;
    public bool HasPendingLapSpeech => PendingLapCount > 0 || (_current is not null && _currentIsLap);
    public double AverageLapSpeechMilliseconds => _completedLapCount == 0 ? 0
        : (double)_completedLapMilliseconds / _completedLapCount;
    public void ResetStatistics()
    {
        StartedLapCount = 0;
        _completedLapMilliseconds = 0;
        _completedLapCount = 0;
        _pending.ResetStatistics();
    }
    public bool IsSpeakingAnnouncement => _current is not null && !_currentIsLap;
    public string? LastError { get; private set; }

    public bool Enqueue(string text, int rate = 2, int volume = 100, string voice = "")
        => EnqueueCore(text, rate, volume, isLap: false, voice, LapSpeechBusyMode.LatestOnly, 500);

    // Keep countdown prompts separate so an extension or race selection can
    // cancel obsolete reminders without discarding custom messages/check-ins.
    public bool EnqueueIntermission(string text, int rate, int volume, string voice)
    {
        StopIntermission();
        return EnqueueCore(text, rate, volume, false, voice, LapSpeechBusyMode.LatestOnly, 2000, true);
    }

    public bool EnqueueLap(string time, int rate = 2, int volume = 100, string voice = "",
        LapSpeechBusyMode busyMode = LapSpeechBusyMode.LatestOnly, int maxAgeMilliseconds = 500,
        int pauseMilliseconds = 0)
        => EnqueueCore(time, rate, volume, isLap: true, voice, busyMode, maxAgeMilliseconds,
            pauseMilliseconds: pauseMilliseconds);

    public bool EnqueueDriverFinish(string text, int rate, int volume, string voice) =>
        EnqueueCore(text, rate, volume, isLap: false, voice, LapSpeechBusyMode.LatestOnly, 500, isDriverFinish: true);

    public IReadOnlyList<AnnouncerVoice> GetVoices() => EnsureVoice() ? _voices : [];

    // Recreate the synthesizer after Windows voice installation or a saved
    // settings change, so both the live announcer and preview see fresh voices.
    public void RefreshVoices()
    {
        Stop();
        if (_synth is not null)
        {
            _synth.SpeakCompleted -= SpeakCompleted;
            try { _synth.Dispose(); } catch { }
            _synth = null;
        }
        _voices = [];
        _defaultVoice = string.Empty;
        LastError = null;
    }

    private bool EnqueueCore(string text, int rate, int volume, bool isLap, string voice,
        LapSpeechBusyMode busyMode, int maxAgeMilliseconds, bool isIntermission = false,
        int pauseMilliseconds = 0, bool isDriverFinish = false)
    {
        if (_disposed || string.IsNullOrWhiteSpace(text)) return false;
        if (!EnsureVoice()) return false;
        var now = Environment.TickCount64;
        _pending.Enqueue(new SpeechCallout(text, Math.Clamp(rate, -10, 10), Math.Clamp(volume, 0, 100),
            now, isLap, voice, Math.Clamp(maxAgeMilliseconds, SpeechCalloutQueue.MinimumAgeMilliseconds, isIntermission ? 2000 : SpeechCalloutQueue.MaximumAgeMilliseconds), isIntermission,
            LapSpeechSpacing.Clamp(pauseMilliseconds), isDriverFinish),
            _current is not null || (isLap && _spacing.RemainingMilliseconds(now) > 0), busyMode);
        Pump();
        return LastError is null;
    }

    private bool EnsureVoice()
    {
        if (_synth is not null) return true;
        if (LastError is not null) return false;
        try
        {
            _synth = new SpeechSynthesizer();
            _synth.SetOutputToDefaultAudioDevice();
            _defaultVoice = _synth.Voice.Name;
            _voices = _synth.GetInstalledVoices().Where(v => v.Enabled)
                .Select(v => new AnnouncerVoice(v.VoiceInfo.Name, v.VoiceInfo.Culture.Name, v.VoiceInfo.Gender.ToString()))
                .DistinctBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            _synth.SpeakCompleted += SpeakCompleted;
            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            Fail(ex);
            return false;
        }
    }

    private void Pump()
    {
        _pauseTimer.Stop();
        if (_disposed || _current is not null || _synth is null) return;
        var now = Environment.TickCount64;
        var remaining = _spacing.RemainingMilliseconds(now);
        // A lap-to-lap gap never delays higher-priority announcements. Keep queued
        // laps in place until the gap ends; in bounded modes the age check then applies.
        if (_pending.TryDequeue(now, out var callout, allowLaps: remaining == 0))
        {
            try
            {
                _synth.Rate = callout.Rate;
                _synth.Volume = callout.Volume;
                var voice = AnnouncerVoiceCatalog.Resolve(callout.Voice, _voices, _defaultVoice);
                if (!string.Equals(_synth.Voice.Name, voice, StringComparison.Ordinal))
                    _synth.SelectVoice(voice);
                _currentIsLap = callout.IsLap;
                _currentIsIntermission = callout.IsIntermission;
                _currentIsDriverFinish = callout.IsDriverFinish;
                if (callout.IsLap)
                {
                    // One prompt, separate cardinal numbers, explicitly no
                    // prosodic break: "fourthree", never "forty-three" or "point".
                    var prompt = new PromptBuilder(_synth.Voice.Culture);
                    var parts = callout.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    for (var i = 0; i < parts.Length; i++)
                    {
                        if (i > 0) prompt.AppendBreak(PromptBreak.None);
                        prompt.AppendTextWithHint(parts[i], SayAs.NumberCardinal);
                    }
                    _currentLapPauseMilliseconds = callout.PauseAfterMilliseconds;
                    _lapStartedAt = Environment.TickCount64;
                    _current = _synth.SpeakAsync(prompt);
                    StartedLapCount++;
                }
                else _current = _synth.SpeakAsync(callout.Text);
            }
            catch (Exception ex) { Fail(ex); }
        }
        else if (remaining > 0 && _pending.PendingLaps > 0)
        {
            _pauseTimer.Interval = TimeSpan.FromMilliseconds(remaining);
            _pauseTimer.Start();
        }
    }

    private void SpeakCompleted(object? sender, SpeakCompletedEventArgs e)
    {
        if (_dispatcher.HasShutdownStarted) return;
        _ = _dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed || !ReferenceEquals(_current, e.Prompt)) return;
            if (_currentIsLap && !e.Cancelled && e.Error is null)
            {
                var completedAt = Environment.TickCount64;
                _completedLapMilliseconds += completedAt - _lapStartedAt;
                _completedLapCount++;
                _spacing.Complete(completedAt, _currentLapPauseMilliseconds);
            }
            _current = null;
            if (e.Error is not null) Fail(e.Error);
            else Pump();
        }));
    }

    public void ResetFailure() => LastError = null;

    public void StopLaps()
    {
        _pauseTimer.Stop();
        _spacing.Reset();
        _pending.ClearLaps();
        if (_current is not null && _currentIsLap)
        {
            _current = null;
            try { _synth?.SpeakAsyncCancelAll(); }
            catch (Exception ex) { Fail(ex); }
        }
        Pump();
    }

    public void StopIntermission()
    {
        _pending.ClearIntermission();
        if (_current is not null && _currentIsIntermission)
        {
            _current = null;
            _currentIsIntermission = false;
            try { _synth?.SpeakAsyncCancelAll(); }
            catch (Exception ex) { Fail(ex); }
        }
        Pump();
    }

    // Routine clock prompts may interrupt other speech, but never erase an
    // already accepted driver finish. Explicit race reset/stop still clears all.
    public void StopNonFinish()
    {
        _pauseTimer.Stop();
        _spacing.Reset();
        _pending.ClearNonFinish();
        if (_current is not null && !_currentIsDriverFinish)
        {
            _current = null;
            try { _synth?.SpeakAsyncCancelAll(); }
            catch (Exception ex) { Fail(ex); }
        }
        Pump();
    }

    public void Stop()
    {
        _pauseTimer.Stop();
        _spacing.Reset();
        _pending.Clear();
        _current = null;
        try { _synth?.SpeakAsyncCancelAll(); }
        catch (Exception ex) { Fail(ex); }
    }

    private void Fail(Exception ex)
    {
        LastError = "Windows speech is unavailable. Check your Windows voice and audio output.";
        _pauseTimer.Stop();
        _spacing.Reset();
        _pending.Clear();
        _current = null;
        if (_synth is not null)
        {
            _synth.SpeakCompleted -= SpeakCompleted;
            try { _synth.Dispose(); } catch { }
            _synth = null;
        }
        try { AppCrashLogger.Log("Lap speech", ex); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _pauseTimer.Tick -= PauseTimer_Tick;
        if (_synth is not null)
        {
            _synth.SpeakCompleted -= SpeakCompleted;
            try { _synth.Dispose(); } catch { }
            _synth = null;
        }
    }
}
