using System.Windows;
using System.Windows.Threading;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private List<StartCalls.Driver> StartingDrivers() => StartCalls.Roster(SessionRacers, Drivers, Classes,
        Classes.FirstOrDefault(c => c.Id == _loadedSession?.ClassId) ?? RaceClassCombo.SelectedItem as ClassDefinition);

    private void CallLineup_Click(object sender, RoutedEventArgs e)
    {
        if (!CanPrepareRace || InFinalCount || _loadedSession?.SessionType == SessionType.ClassPractice)
        {
            FooterStatusText.Text = "Load a race with a starting grid before calling the lineup. Calls are disabled during the final countdown.";
            return;
        }
        _lapSpeech.Stop();
        if (!_lapSpeech.Enqueue(StartCalls.Lineup(StartingDrivers(), true), _settings.NameSpeechRate,
                _settings.LapSpeechVolume, _settings.LapSpeechVoice))
            FooterStatusText.Text = _lapSpeech.LastError ?? "Check speech settings.";
        ReturnFocusToRaceDashboard();
    }

    private PreRaceSequence? _preRace;
    private DispatcherTimer? _preTimer;
    private EventSessionDefinition? _preSession;
    private RaceDayEventDefinition? _preEvent;
    private bool InFinalCount => _preRace is { Paused:false } run && run.Seconds <= run.Settings.CountdownSeconds;

    private bool CanPrepareRace => !_previewOnly && !_practiceActive && !_resultAutoSaveInProgress && !_recallMode &&
        _activeEvent?.Status == EventStatus.Active && _loadedSession is { ProgressStatus: EventSessionStatus.Loaded } &&
        _loadedSession.SessionType != SessionType.Practice && StartRaceButton.IsEnabled &&
        _raceEngine.State is RaceState.Ready or RaceState.FalseStart && SessionRacers.Any(r => r.Enabled);

    private void BeginPreRace(bool betweenHeats)
    {
        if (!CanPrepareRace)
        {
            FooterStatusText.Text = "Load an unrun race with drivers before starting pre-race announcements.";
            return;
        }
        CancelPreRace();
        CancelRaceDirectorCountdown();
        _preSession = _loadedSession;
        _preEvent = _activeEvent;
        _preRace = new PreRaceSequence(_settings.PreRace,betweenHeats,Environment.TickCount64);
        _preTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        _preTimer.Tick += PreRaceTick;
        _preTimer.Start();
        UpdateRaceDirectorControls();
        CancelPreButton.Visibility = Visibility.Visible;
        PreRaceTick(null,EventArgs.Empty);
    }

    private void PreRace_Click(object sender,RoutedEventArgs e)
    {
        if (_preRace == null) BeginPreRace(false);
        else if (_preRace.Paused)
        {
            _preRace.Resume(Environment.TickCount64);
            ShowPreRace();
        }
        else HoldPreRace();
        ReturnFocusToRaceDashboard();
    }

    private void HoldPreRace()
    {
        if (_preRace == null) return;
        _preRace.Hold();
        _lapSpeech.Stop();
        ShowPreRace();
    }

    private void ShowPreRace()
    {
        if (_preRace is not { } run) return;
        RaceClockText.Text = RaceDirectorDisplayClock();
        PreRaceButton.Content = run.Paused ? "RESUME" : "HOLD";
        var action = run.Settings.StartAtZero ? "Automatic start if checked in" : "Press START at zero";
        PreRaceStatus.Text = $"{(run.Paused ? "ON HOLD" : "PRE-RACE")}   {PreRaceSettings.Clock(run.Seconds)}   •   {action}";
    }

    private void CancelPre_Click(object sender,RoutedEventArgs e)
    {
        CancelPreRace();
        ReturnFocusToRaceDashboard();
    }

    private void CancelPreRace()
    {
        if (_preTimer != null)
        {
            RaceClockText.Text = _loadedSession?.RaceFormat == RaceFormat.Laps
                ? $"Laps 0/{Math.Max(1, _loadedSession.TargetLaps)}"
                : RaceEngine.FormatClock(TimeSpan.FromMinutes(ParseRaceMinutesOrDefault()));
            _preTimer.Stop();
            _preTimer.Tick -= PreRaceTick;
            _preTimer = null;
            _lapSpeech.Stop();
        }
        _preRace = null;
        UpdateRaceDirectorControls();
        _preEvent = null;
        _preSession = null;
        PreRaceButton.Content = "PRE-RACE";
        CancelPreButton.Visibility = Visibility.Collapsed;
        PreRaceStatus.Text = "";
    }

    private void PreRaceTick(object? sender, EventArgs e)
    {
        if (_preRace is not { } run) return;
        if (!CanPrepareRace || _preSession != _loadedSession || _preEvent != _activeEvent)
        {
            CancelPreRace();
            return;
        }
        if (run.Paused) return;
        if (!IsEnabled || Application.Current.Windows.OfType<Window>().Any(w =>
            w != this && w.IsVisible && w is not SpectatorDashboardWindow))
        {
            HoldPreRace();
            return;
        }
        var message = run.Tick(Environment.TickCount64);
        if (run.Paused) { HoldPreRace(); return; }
        ShowPreRace();
        if (run.Finished)
        {
            CancelPreRace();
            var missing = _loadedSession?.SessionType == SessionType.ClassPractice ? 0 : _raceCheckIn.MissingNames(SessionRacers).Count;
            bool ready = MainTabs.SelectedItem == RaceTab && WindowState != WindowState.Minimized &&
                !CurrentRaceCombo.IsDropDownOpen && !DashboardRoundCombo.IsDropDownOpen &&
                _raceCheckIn.SessionId == _loadedSession!.Id && _lapSpeech.LastError == null;
            if (run.CanStart(ready, missing))
            {
                StartRaceButton_Click(StartRaceButton,new RoutedEventArgs());
                return;
            }
            PreRaceStatus.Text = missing > 0
                ? $"Waiting for {missing} check-in(s). Press START when ready."
                : "Countdown complete. Press START when ready.";
            _lapSpeech.Enqueue(missing > 0 ? "Start held. Waiting for driver check-in." : "Ready. Waiting for the race director.",
                _settings.RaceAnnouncementRate,_settings.LapSpeechVolume,_settings.LapSpeechVoice);
            return;
        }
        if (message == null) return;
        var drivers = StartingDrivers();
        var practice = _loadedSession!.SessionType == SessionType.ClassPractice;
        var names = practice ? string.Join(", ", drivers.Select(d => d.Name)) : StartCalls.Lineup(drivers);
        var text = PreRaceSequence.Expand(message,run.Seconds,_loadedSession.Name,names,
            practice ? names : StartCalls.Lineup(drivers, true));
        _lapSpeech.Stop();
        var rate = InFinalCount ? Math.Max(2,_settings.RaceAnnouncementRate) : _settings.RaceAnnouncementRate;
        if (!_lapSpeech.Enqueue(text,rate,_settings.LapSpeechVolume,_settings.LapSpeechVoice))
        {
            HoldPreRace();
            FooterStatusText.Text = _lapSpeech.LastError ?? "Pre-race announcements paused. Check the speech settings.";
        }
    }
}
