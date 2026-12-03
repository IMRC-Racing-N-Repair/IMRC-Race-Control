using System.Windows;
using System.Windows.Threading;
using IMRCRaceControl.Models;
using IMRCRaceControl.Core;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private DispatcherTimer? _raceDirectorTimer;
    private DateTimeOffset? _raceDirectorCompletedAt;
    private string? _raceDirectorSessionId;
    private string? _raceDirectorEventId;

    private void BeginRaceDirectorCountdown(DateTimeOffset now)
    {
        CancelRaceDirectorCountdown();
        if (_previewOnly || _practiceActive || _raceEngine.PracticeMode || _recallMode ||
            _activeEvent?.Status != EventStatus.Active || _loadedSession is null)
            return;

        _raceDirectorCompletedAt = now;
        _raceDirectorSessionId = _loadedSession.Id;
        _raceDirectorEventId = _activeEvent.Id;
        _raceDirectorTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(200)
        };
        _raceDirectorTimer.Tick += RaceDirectorTick;
        _raceDirectorTimer.Start();
    }

    private int? RaceDirectorElapsedSeconds(DateTimeOffset now) =>
        _raceDirectorCompletedAt is { } completed
            ? RaceDirectorAdvance.ElapsedSeconds(completed, now) : null;

    private void CancelRaceDirectorCountdown()
    {
        if (_raceDirectorTimer is not null)
        {
            _raceDirectorTimer.Stop();
            _raceDirectorTimer.Tick -= RaceDirectorTick;
            _raceDirectorTimer = null;
        }
        _raceDirectorCompletedAt = null;
        _raceDirectorSessionId = null;
        _raceDirectorEventId = null;
    }

    private void RaceDirectorTick(object? sender, EventArgs e)
    {
        if (_raceEngine.State != RaceState.Complete || _recallMode || _practiceActive ||
            _activeEvent?.Status != EventStatus.Active || _activeEvent.Id != _raceDirectorEventId ||
            _loadedSession?.Id != _raceDirectorSessionId)
        {
            CancelRaceDirectorCountdown();
            return;
        }

        if (RaceDirectorElapsedSeconds(DateTimeOffset.Now) is not int seconds) return;
        RaceClockText.Text = $"-{seconds}";
        if (!RaceDirectorAdvance.IsDue(seconds, _settings.AutoAdvanceRaceEnabled, _settings.AutoAdvanceRaceSeconds) ||
            _resultAutoSaveInProgress || !_resultAutoSaved || _loadedSession?.ProgressStatus != EventSessionStatus.Completed ||
            !IsEnabled || Application.Current.Windows.OfType<Window>().Any(w => w != this && w.IsVisible && w is not SpectatorDashboardWindow))
            return;

        var next = RaceDirectorAdvance.NextPending(GetQueueSessions(), _raceDirectorSessionId!);
        if (next is null) return;

        CancelRaceDirectorCountdown();
        ReleaseFinishedSpectatorFrame();
        LoadSessionIntoRaceControl(next);
    }
}
