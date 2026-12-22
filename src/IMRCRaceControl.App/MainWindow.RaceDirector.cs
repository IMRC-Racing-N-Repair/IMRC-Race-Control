using System.Windows;
using System.Windows.Threading;
using IMRCRaceControl.Models;
using IMRCRaceControl.Core;
using IMRCRaceControl.Localization;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private DispatcherTimer? _raceDirectorTimer;
    private string? _raceDirectorSessionId;
    private string? _raceDirectorEventId;
    private RaceDirectorCountdown? _betweenRaceCountdown;
    private bool _directorNextLoaded;

    private void BeginRaceDirectorCountdown(DateTimeOffset now)
    {
        CancelRaceDirectorCountdown();
        if (_previewOnly || _practiceActive || _raceEngine.PracticeMode || _recallMode ||
            _activeEvent?.Status != EventStatus.Active || _loadedSession is null ||
            !_settings.AutoAdvanceRaceEnabled)
            return;

        _raceDirectorSessionId = _loadedSession.Id;
        _raceDirectorEventId = _activeEvent.Id;
        if (NextDirectorRace() is null) { CancelRaceDirectorCountdown(); return; }
        _betweenRaceCountdown = new RaceDirectorCountdown(Environment.TickCount64, _settings.AutoAdvanceRaceSeconds);
        UpdateRaceDirectorControls();
        _raceDirectorTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _raceDirectorTimer.Tick += RaceDirectorTick;
        _raceDirectorTimer.Start();
    }

    private string RaceDirectorDisplayClock() => RaceDirectorCountdown.Clock(
        _preRace?.Seconds ?? _betweenRaceCountdown?.RemainingSeconds(Environment.TickCount64) ?? 0);

    private bool IsDirectorContext => !_recallMode && !_practiceActive && !_raceEngine.PracticeMode &&
        _activeEvent?.Status == EventStatus.Active && _activeEvent.Id == _raceDirectorEventId &&
        _loadedSession is not null && _loadedSession.Id == _raceDirectorSessionId &&
        (_directorNextLoaded
            ? _raceEngine.State == RaceState.Ready && _loadedSession.ProgressStatus == EventSessionStatus.Loaded
            : _raceEngine.State == RaceState.Complete);

    private EventSessionDefinition? NextDirectorRace() => _raceDirectorSessionId is { } id
        ? RaceDirectorAdvance.NextPending(GetQueueSessions(), id) : null;

    private void UpdateRaceDirectorControls()
    {
        if (BetweenRaceButtons is null) return;
        var visible = _preRace != null || _betweenRaceCountdown is not null && IsDirectorContext && _settings.AutoAdvanceRaceEnabled;
        var enabled = visible && (_preRace?.Seconds ?? _betweenRaceCountdown?.RemainingSeconds(Environment.TickCount64) ?? 0) > 0;
        BetweenRaceButtons.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        BetweenRacePlus5.IsEnabled = BetweenRacePlus15.IsEnabled = enabled;
        RaceClockLabel.Text = UiLanguage.T(visible ? "NEXT RACE IN" : "RACE CLOCK");
    }

    private void ExtendBetweenRace(int seconds)
    {
        if (_preRace != null)
        {
            _preRace.Extend(seconds);
            _lapSpeech.Stop();
            ShowPreRace();
            ReturnFocusToRaceDashboard();
            return;
        }
        if (!IsDirectorContext || !_settings.AutoAdvanceRaceEnabled ||
            (!_directorNextLoaded && NextDirectorRace() is null) ||
            _betweenRaceCountdown is not { } countdown ||
            !countdown.TryExtend(Environment.TickCount64, seconds)) return;
        _lapSpeech.StopIntermission();
        RaceClockText.Text = RaceDirectorDisplayClock();
        UpdateRaceDirectorControls();
        ReturnFocusToRaceDashboard();
    }

    private void BetweenRacePlus5_Click(object sender, RoutedEventArgs e) => ExtendBetweenRace(5);
    private void BetweenRacePlus15_Click(object sender, RoutedEventArgs e) => ExtendBetweenRace(15);

    private void CancelRaceDirectorCountdown()
    {
        if (_raceDirectorTimer is not null)
        {
            _raceDirectorTimer.Stop();
            _raceDirectorTimer.Tick -= RaceDirectorTick;
            _raceDirectorTimer = null;
        }
        if (_betweenRaceCountdown is not null)
        {
            _lapSpeech.StopIntermission();
            // Restore the upcoming race's normal clock on manual takeover or zero.
            if (_directorNextLoaded && _raceEngine.State == RaceState.Ready)
                RaceClockText.Text = _loadedSession?.RaceFormat == RaceFormat.Laps
                    ? $"Laps 0/{Math.Max(1, _loadedSession.TargetLaps)}"
                    : RaceEngine.FormatClock(TimeSpan.FromMinutes(ParseRaceMinutesOrDefault()));
            else if (_raceEngine.State == RaceState.Complete)
                RaceClockText.Text = "0:00";
        }
        _betweenRaceCountdown = null;
        _directorNextLoaded = false;
        _raceDirectorSessionId = null;
        _raceDirectorEventId = null;
        UpdateRaceDirectorControls();
    }

    private bool DirectorOperatorAvailable => IsEnabled &&
        !Application.Current.Windows.OfType<Window>().Any(w => w != this && w.IsVisible && w is not SpectatorDashboardWindow);

    private void RaceDirectorTick(object? sender, EventArgs e)
    {
        if (!IsDirectorContext || !_settings.AutoAdvanceRaceEnabled ||
            _betweenRaceCountdown is not { } countdown)
        {
            CancelRaceDirectorCountdown();
            return;
        }

        var now = Environment.TickCount64;
        var remaining = countdown.RemainingSeconds(now);
        RaceClockText.Text = RaceDirectorCountdown.Clock(remaining);
        UpdateRaceDirectorControls();
        if (!_directorNextLoaded)
        {
            var next = NextDirectorRace();
            if (next is null)
            {
                CancelRaceDirectorCountdown();
                RaceClockText.Text = "0:00";
                return;
            }
            // In custom mode load the roster before the first spoken cue.
            if (_settings.PreRace.AfterAutoLoad || RaceDirectorCountdown.ShouldPreload(remaining, _directorNextLoaded))
            {
                if (_resultAutoSaveInProgress || !_resultAutoSaved ||
                    _loadedSession?.ProgressStatus != EventSessionStatus.Completed ||
                    !DirectorOperatorAvailable)
                {
                    // Never start/replace a race while saving or in a dialog.
                    // Re-establish a check-in window if preload was delayed.
                    _lapSpeech.StopIntermission();
                    return;
                }

                ReleaseFinishedSpectatorFrame();
                var expected = CombinedRaces.Run(_activeEvent!.Sessions, next).Id;
                LoadSessionIntoRaceControl(next, preserveRaceDirector: true);
                if (_loadedSession?.Id != expected || _raceEngine.State != RaceState.Ready)
                {
                    CancelRaceDirectorCountdown();
                    return;
                }
                if (_settings.PreRace.AfterAutoLoad)
                {
                    CancelRaceDirectorCountdown();
                    BeginPreRace(true);
                    return;
                }
                _directorNextLoaded = true;
                _raceDirectorSessionId = _loadedSession.Id;
                now = Environment.TickCount64;
                countdown.EnsurePreloadWindow(now);
                remaining = countdown.RemainingSeconds(now);
                RaceClockText.Text = RaceDirectorCountdown.Clock(remaining);
                UpdateRaceDirectorControls();
            }
        }

        if (!_settings.BetweenRaceAnnouncementsEnabled || remaining == 0)
            _lapSpeech.StopIntermission();
        if (countdown.AdvanceAnnouncement(now, _settings.BetweenRaceAnnouncementSeconds,
            _settings.BetweenRaceAnnouncementsEnabled, _settings.BetweenRaceAnnounceInitial) is int callout)
            _lapSpeech.EnqueueIntermission(RaceDirectorCountdown.Announcement(callout, _settings.AutoStartNextRaceEnabled),
                _settings.RaceAnnouncementRate, _settings.LapSpeechVolume, _settings.LapSpeechVoice);

        if (remaining > 0 || !_directorNextLoaded || !DirectorOperatorAvailable) return;
        var start = _settings.AutoStartNextRaceEnabled;
        CancelRaceDirectorCountdown();
        // Reuse the exact operator START path; validation and check-in prompts
        // remain intact. If declined or invalid, leave the race ready.
        if (start && StartRaceButton.IsEnabled)
            StartRaceButton_Click(StartRaceButton, new RoutedEventArgs());
    }
}
