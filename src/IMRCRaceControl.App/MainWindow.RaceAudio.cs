using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private StartCalls? _startCalls;

    private void UpdateStartCalls()
    {
        if (_startCalls is null) return;
        if (_recallMode || _raceEngine.StartStyle != StartStyle.IndividualCrossing ||
            _raceEngine.State is not (RaceState.Armed or RaceState.Running) || _endTonePlayed)
        {
            _startCalls = null;
            return;
        }
        var name = _startCalls.Take(Environment.TickCount64, _lapSpeech.IsSpeakingAnnouncement, _raceEngine.HasStarted);
        if (name != null)
        {
            if (!SpeechCalloutQueue.PreservesQueuedLaps(_settings.LapSpeechBusyMode)) _lapSpeech.StopLaps();
            if (!_lapSpeech.Enqueue(name, _settings.NameSpeechRate, _settings.LapSpeechVolume, _settings.LapSpeechVoice))
            {
                _startCalls = null;
                FooterStatusText.Text = _lapSpeech.LastError ?? "Unable to announce staggered names.";
                return;
            }
        }
        if (!_startCalls.Pending && !_lapSpeech.IsSpeakingAnnouncement) _startCalls = null;
    }

    private readonly RaceAudioSchedule _raceAudio = new();
    private void UpdateMasterEndTone(DateTimeOffset now)
    {
        if (_recallMode || _endTonePlayed || _raceEngine.PracticeMode || _raceEngine.IsLappedRace ||
            _raceEngine.MasterStartedAt is null ||
            (_raceEngine.State is not (RaceState.Armed or RaceState.Running or RaceState.TimeExpired) && _raceEngine.SessionType != SessionType.ClassPractice) ||
            _raceEngine.GetRemaining(now) > TimeSpan.Zero) return;
        _endTonePlayed = true;
        _lapSpeech.StopNonFinish();
        _toneService.Play(_settings.EndTone, _settings.EndToneLength, _settings.EndToneFile);
    }

    private void UpdateRaceAudio(DateTimeOffset now)
    {
        if (_recallMode || _raceEngine.PracticeMode || _raceEngine.MasterStartedAt is null ||
            _raceEngine.State is not (RaceState.Armed or RaceState.Running or RaceState.TimeExpired)) return;
        var standings = _raceEngine.GetStandings(now);
        var cues = _raceAudio.Advance(_raceEngine.GetMasterElapsed(now).TotalSeconds,
            _raceEngine.Duration.TotalSeconds, _raceEngine.IsLappedRace,
            standings.Select(r => r.Laps).DefaultIfEmpty().Max(), _raceEngine.TargetLaps, _settings);
        if (_startCalls != null) return;
        if (cues.Contains("halfway"))
            _toneService.Play(_settings.HalfwayTone, _settings.HalfwayToneLength, _settings.HalfwayToneFile);
        var clockCues = cues.Where(c => c != "leaders" && (c != "halfway" || _settings.RaceHalfwayToneEnabled)).Select(c => c == "halfway" ? "Halfway" : c).ToArray();
        if (clockCues.Length > 0)
        {
            // FIFO queue modes let the current lap finish, then prioritizes the
            // announcement without erasing the accepted-lap backlog.
            if (!SpeechCalloutQueue.PreservesQueuedLaps(_settings.LapSpeechBusyMode)) _lapSpeech.StopNonFinish();
            var text = string.Join(". ", clockCues);
            _lapSpeech.Enqueue(text, clockCues.Any(c => int.TryParse(c, out _)) ? Math.Max(2, _settings.RaceAnnouncementRate) : _settings.RaceAnnouncementRate,
                _settings.LapSpeechVolume, _settings.LapSpeechVoice);
            return;
        }
        if (!cues.Contains("leaders") || _lapSpeech.IsSpeakingAnnouncement) return;
        if (!SpeechCalloutQueue.PreservesQueuedLaps(_settings.LapSpeechBusyMode)) _lapSpeech.StopLaps();
        string Names(IEnumerable<StandingRow> rows) => RaceAudioSchedule.LeaderText(rows.OrderBy(r=>r.Position).Select(r=>
        {
            var entrant=SessionRacers.FirstOrDefault(e=>e.Enabled && e.CarNumber==r.CarNumber);
            return Drivers.FirstOrDefault(d=>d.Id==entrant?.DriverId)?.SpokenName ?? r.DriverName;
        }),_settings.RaceLeaderCount);
        var leaderAnnouncement = _loadedSession is {IsCombinedRace:true}
            ? string.Join(". ",standings.GroupBy(r=>r.ScoringGroupId).Select(g=>$"{g.First().ClassName}. {Names(g)}"))
            : Names(standings);
        _lapSpeech.Enqueue(leaderAnnouncement,_settings.RaceAnnouncementRate,_settings.LapSpeechVolume,_settings.LapSpeechVoice);
    }
}
