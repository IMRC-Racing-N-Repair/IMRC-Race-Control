using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using IMRCRaceControl.Models;
namespace IMRCRaceControl.Dialogs;
public partial class RoundMainBuilderDialog
{
    private sealed record SavedRoundChoice(int Round, string Label, int? MainLeg = null, SessionType Stage = SessionType.Qualifying); // -1 all, 0 mains
    private bool _loadingSavedFilters;
    private bool _browsingSavedLineups;
    private string? _lineupSnapshot;
    private SavedRoundChoice? _priorSavedRound;
    private ClassChoice? _priorSavedClass;
    private void RememberLineup() => _lineupSnapshot = JsonSerializer.Serialize(HeatPlans);
    private void InitializeSavedFilters()
    {
        _loadingSavedFilters = true;
        var rounds = new List<SavedRoundChoice> { new(-1,"ALL ROUNDS / MAINS") };
        rounds.AddRange(PreviewSessions.Where(s=>s.SessionType==SessionType.ClassPractice).Select(s=>s.Round).Distinct().Order()
            .Select(n=>new SavedRoundChoice(n,$"Practice round {n}",Stage:SessionType.ClassPractice)));
        rounds.AddRange(PreviewSessions.Where(s=>s.SessionType==SessionType.Seeding).Select(s=>s.Round).Distinct().Order()
            .Select(n=>new SavedRoundChoice(n,$"Seeding round {n}",Stage:SessionType.Seeding)));
        rounds.AddRange(PreviewSessions.Where(s=>s.SessionType==SessionType.Qualifying).Select(s=>s.Round).Distinct().Order().Select(n=>new SavedRoundChoice(n,$"Qualifying round {n}")));
        if (PreviewSessions.Any(s=>s.SessionType==SessionType.Race)) rounds.Add(new(0,"Mains"));
        rounds.AddRange(PreviewSessions.Where(s=>s.SessionType==SessionType.Race).Select(s=>s.MainLeg).Distinct().Order().Select(n=>new SavedRoundChoice(0,$"Mains round {n}",n)));
        SavedRoundFilter.ItemsSource = rounds; SavedRoundFilter.SelectedIndex = 0;
        SavedClassFilter.ItemsSource = ClassCombo.ItemsSource; SavedClassFilter.SelectedIndex = 0;
        _priorSavedRound = SavedRoundFilter.SelectedItem as SavedRoundChoice;
        _priorSavedClass = SavedClassFilter.SelectedItem as ClassChoice;
        _loadingSavedFilters = false;
    }
    private void SyncSavedFilters(SavedSessionRow row)
    {
        _loadingSavedFilters = true;
        SavedRoundFilter.SelectedItem = ((IEnumerable<SavedRoundChoice>)SavedRoundFilter.ItemsSource).FirstOrDefault(r=>r.Round==(row.SessionType==SessionType.Race ? 0 : row.Round) && (r.Round==0 || r.Stage==row.SessionType));
        SavedClassFilter.SelectedItem = ((IEnumerable<ClassChoice>)SavedClassFilter.ItemsSource).FirstOrDefault(c=>c.ClassId==row.ClassId);
        _priorSavedRound = SavedRoundFilter.SelectedItem as SavedRoundChoice;
        _priorSavedClass = SavedClassFilter.SelectedItem as ClassChoice;
        _loadingSavedFilters = false;
    }
    private void SavedLineupFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSavedFilters || !IsLoaded) return;
        StageCurrentLineup();
        _lineupSnapshot=null;
        _priorSavedRound=SavedRoundFilter.SelectedItem as SavedRoundChoice;
        _priorSavedClass=SavedClassFilter.SelectedItem as ClassChoice;
        ShowSavedLineups();
    }
    private void ShowSavedLineups()
    {
        var round=SavedRoundFilter.SelectedItem as SavedRoundChoice;
        var cls=SavedClassFilter.SelectedItem as ClassChoice;
        var sessions=PreviewSessions.Where(s=>s.SessionType is SessionType.ClassPractice or SessionType.Seeding or SessionType.Qualifying or SessionType.Race)
            .Where(s=>round is null || round.Round==-1 || round.Round==0 && s.SessionType==SessionType.Race || round.Round>0 && s.SessionType==round.Stage && s.Round==round.Round)
            .Where(s=>round?.MainLeg is null || s.MainLeg==round.MainLeg)
            .Where(s=>cls is null || cls.AllClasses || s.ClassId==cls.ClassId).OrderBy(s=>s.QueueOrder).ToList();
        _overviewEditing = true;
        _browsingSavedLineups=true; _editingExistingScope=false; _lineupSnapshot=null;
        _loadingSavedFilters = true;
        try { LoadExisting(sessions); } finally { _loadingSavedFilters = false; }
        // Make all-round rows unambiguous without repeating the class in Session.

        HeatGrid.Items.Refresh();
        ClassCombo.IsEnabled=false; ModeCombo.IsEnabled=false; SortPanel.IsEnabled=false; GenerateButton.IsEnabled=false;
        BuildOptionsPanel.Visibility=Visibility.Collapsed; GenerateButton.Visibility=Visibility.Collapsed;
        SaveButton.IsEnabled=HasPendingEdits; SaveButton.Content="SAVE CHANGES"; RosterEditActions.IsEnabled=false;
        HeatGrid.SelectedItem=null;
        BuilderStatusText.Text=$"Showing {sessions.Count} saved lineups. Select a race to edit its lineup, or choose a specific round and class above.";
        if (round is { Round: >=0 } && cls is { AllClasses:false } && sessions.Count>0)
            OpenSavedLineup(sessions[0].Id);
    }
    private void OpenSavedLineup(string id)
    {
        RefreshSavedSessions();
        SavedSessionGrid.SelectedItem=SavedSessions.FirstOrDefault(s=>s.SessionId==id);
        LoadSavedSession_Click(this,new RoutedEventArgs());
    }
    private void EditBrowsedLineup_Click(object sender, RoutedEventArgs e)
    {
        if (HeatGrid.SelectedItem is HeatPlan { SourceSessionId.Length: >0 } plan) OpenSavedLineup(plan.SourceSessionId);
        else MessageBox.Show(this,"Select a saved race first.","Lineup");
    }
}
