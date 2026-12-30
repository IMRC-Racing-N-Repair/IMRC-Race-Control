using System.Collections.ObjectModel;
using System.Text.Json;
using IMRCRaceControl.Models;
using IMRCRaceControl.Core;

namespace IMRCRaceControl;

public partial class MainWindow
{
    // Spectator output stays independent of operator navigation until NEXT RACE or open practice.
    private sealed record FinishedSpectatorFrame(string Header, string Subheader, SpectatorHeaderDetails Details, string Event, SessionType Type,
        string Clock, string State, string Fastest, string Projection, string TrackRecord,
        ObservableCollection<StandingRow> Rows, ObservableCollection<RoundProjectionRow> Positions,
        string WebJson);
    private FinishedSpectatorFrame? _finishedSpectatorFrame;

    private void HoldFinishedSpectatorFrame()
    {
        if (_finishedSpectatorFrame is not null || _recallMode || _practiceActive ||
            _raceEngine.PracticeMode || _raceEngine.State != RaceState.Complete) return;
        // Deep copies prevent later timing, practice and highlight updates changing the results.
        var rows = JsonSerializer.Deserialize<ObservableCollection<StandingRow>>(JsonSerializer.Serialize(Standings))!;
        var positions = JsonSerializer.Deserialize<ObservableCollection<RoundProjectionRow>>(JsonSerializer.Serialize(RoundProjectionRows))!;
        Services.RaceClassSections.Attach(rows);
        Services.RaceClassSections.Attach(positions);
        _finishedSpectatorFrame = new(SpectatorRaceHeader, SpectatorRaceSubheader, SpectatorHeader, SpectatorEventText, _raceEngine.SessionType,
            SpectatorMasterClock, SpectatorRaceState, SpectatorFastestText, SpectatorProjectionText, SpectatorTrackRecordNotice,
            rows, positions, BuildWebSnapshot());
    }

    private void ReleaseFinishedSpectatorFrame()
    {
        _finishedSpectatorFrame = null;
        _trackRecordRace = null;
        DashboardTrackRecordStrip.Show(null);
    }
}
