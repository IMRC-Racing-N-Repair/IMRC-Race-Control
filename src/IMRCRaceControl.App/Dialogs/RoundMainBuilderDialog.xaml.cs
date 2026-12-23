using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using IMRCRaceControl.Models;
using IMRCRaceControl.Core;

namespace IMRCRaceControl.Dialogs;

public partial class RoundMainBuilderDialog : Window
{
    private enum BuildMode
    {
        Practice,
        Seeding,
        QualifyingRound,
        Mains
    }

    private sealed record Choice<T>(T Value, string Label);
    private sealed record ClassChoice(string ClassId, string Label, bool AllClasses);

    private sealed record QualifyingRoundScore(
        int Position,
        double Elapsed,
        double BestLap);

    private sealed class QualifyingRankAggregate
    {
        public required string DriverId { get; init; }
        public required string DriverName { get; init; }
        public List<QualifyingRoundScore> Rounds { get; } = [];
    }

    public sealed class SavedSessionRow
    {
        public string SessionId { get; init; } = string.Empty;
        public SessionType SessionType { get; init; }
        public int Round { get; init; }
        public string ClassId { get; init; } = string.Empty;
        public string ClassName { get; init; } = string.Empty;
        public string SessionName { get; init; } = string.Empty;
        public string SessionDisplay { get; init; } = string.Empty;
        public int RaceNumber { get; init; }
        public string Status { get; init; } = string.Empty;
        public int RacerCount { get; init; }
        public string SortDisplay { get; init; } = string.Empty;
        public string DriverSummary { get; init; } = string.Empty;

        public string TypeDisplay => SessionType == SessionType.ClassPractice ? "PRACTICE" : SessionType == SessionType.Seeding ? "SEED" : SessionType == SessionType.Qualifying ? "QUAL" : "MAIN";
        public string RoundDisplay => SessionType == SessionType.ClassPractice ? $"P{Round}" : SessionType == SessionType.Seeding ? $"S{Round}" : SessionType == SessionType.Qualifying ? $"Q{Round}" : "—";
    }

    public sealed class HeatPlan
    {
        public bool IsCombinedHeader { get; init; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsCombinedChild { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public string CombinationId { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore]
        public string ClassDisplay => IsCombinedChild ? "    ↳ " + ClassName : ClassName;
        public string SourceSessionId { get; set; } = string.Empty;
        public bool IsLocked { get; init; }
        public string EditStatus => IsLocked ? "READ ONLY — Restart this race on the dashboard to change its lineup." : "EDITABLE";
        public string StatusDisplay { get; init; } = "PLANNED";
        public string RoundCode => $"{(SessionType == SessionType.ClassPractice ? "P" : SessionType == SessionType.Seeding ? "S" : "Q")}{Round}";
        public string RoundGroup => SessionType == SessionType.ClassPractice ? $"PRACTICE ROUND {Round}" : SessionType == SessionType.Seeding ? $"SEEDING ROUND {Round}" : SessionType == SessionType.Qualifying ? $"QUALIFYING ROUND {Round}" : "MAINS";
        public int Order { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public int RaceNumber { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool ManualDraftOrder { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public string RaceNumberDisplay => IsCombinedChild ? "" : RaceNumber.ToString();
        internal IReadOnlyList<HeatPlan> CombinedChildren { get; init; } = [];
        internal int HiddenCombinedRacerCount { get; init; }
        public string ClassId { get; init; } = string.Empty;
        public string ClassName { get; init; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string SessionDisplay { get; set; } = string.Empty;
        public SessionType SessionType { get; init; }
        public int Round { get; init; }
        public StartStyle StartStyle { get; init; }
        public QualificationOrder QualificationOrder { get; set; }
        public int? PracticeSourceRound { get; set; }
        public SeedingSettings? PracticeRanking { get; init; }
        public MainSortOrder MainSortOrder { get; init; } = global::IMRCRaceControl.Models.MainSortOrder.QualifyingRank;
        public RaceFormat RaceFormat { get; init; } = RaceFormat.Timed;
        public int TargetLaps { get; init; } = 50;

        public int MainOrder { get; set; }
        public int MainLeg { get; set; } = 1;
        public int MainRunCount { get; set; } = 1;
        public int MainCountBest { get; set; } = 1;
        public int MainCapacity { get; set; }
        public int BumpInCount { get; set; }
        public int BumpUpCount { get; set; }
        public string MainRuleDisplay
        {
            get
            {
                if (SessionType != SessionType.Race)
                    return "—";

                var scoring = MainRunCount > 1
                    ? $"best {MainCountBest}/{MainRunCount} • "
                    : string.Empty;

                var fieldRule = BumpInCount > 0
                    ? $"{Math.Max(0, MainCapacity - BumpInCount)} direct + {BumpInCount} bump / {MainCapacity}"
                    : $"{MainCapacity} max";

                return scoring + fieldRule;
            }
        }

        public ObservableCollection<SessionEntrant> Entrants { get; } = [];
        public int RacerCount => IsCombinedHeader ? HiddenCombinedRacerCount + CombinedChildren.Sum(h=>h.Entrants.Count) : Entrants.Count;
    }

    private readonly RaceDayEventDefinition _raceEvent;
    private readonly IReadOnlyList<ClassDefinition> _classes;
    private readonly IReadOnlyList<DriverProfile> _drivers;
    private bool _loadingOptions;
    internal bool SuppressAutomatedPreviewPrompts { get; set; }
    private bool _editingExistingScope;
    private readonly HashSet<string> _deletedSessionIds =
        new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<HeatPlan> HeatPlans { get; } = new();
    public ObservableCollection<SavedSessionRow> SavedSessions { get; } = new();

    public IReadOnlyList<EventSessionDefinition> BuiltSessions { get; private set; } = [];
    public IReadOnlyCollection<string> DeletedSessionIds => _deletedSessionIds;
    public bool HasDirectEventChanges => _deletedSessionIds.Count > 0;

    public RoundMainBuilderDialog(
        RaceDayEventDefinition raceEvent,
        IReadOnlyList<ClassDefinition> classes,
        IReadOnlyList<DriverProfile> drivers,
        string? preferredClassId = null,
        string? editSessionId = null,
        AppSettings? settings = null, bool createNew = false)
    {
        InitializeComponent();
        DataContext = this;
        PreviewKeyDown += CombineKeyDown; PreviewKeyUp += CombineKeyUp;
        Deactivated += (_,_)=>CancelCombineSelection();

        _raceEvent = raceEvent;
        _classes = classes;
        _drivers = drivers;
        _speechSettings = settings ?? new AppSettings();

        _loadingOptions = true;
        try
        {
            ModeCombo.ItemsSource = new[]
            {
                new Choice<BuildMode>(BuildMode.QualifyingRound, "Qualifying round"),
                new Choice<BuildMode>(BuildMode.Practice, "Practice round"),
                new Choice<BuildMode>(BuildMode.Seeding, "Seeding round"),
                new Choice<BuildMode>(BuildMode.Mains, "Mains")
            };
            ModeCombo.DisplayMemberPath = nameof(Choice<BuildMode>.Label);
            ModeCombo.SelectedValuePath = nameof(Choice<BuildMode>.Value);
            ModeCombo.SelectedValue = BuildMode.QualifyingRound;

            var eventClasses = _raceEvent.ClassIds
                .Select(id => _classes.FirstOrDefault(c => c.Id == id))
                .Where(c => c is not null)
                .Cast<ClassDefinition>()
                .ToList();

            var classChoices = new List<ClassChoice>
            {
                new(string.Empty, "ALL EVENT CLASSES", true)
            };
            classChoices.AddRange(eventClasses.Select(c => new ClassChoice(c.Id, c.Name, false)));
            ClassCombo.ItemsSource = classChoices;
            ClassCombo.DisplayMemberPath = nameof(ClassChoice.Label);

            // The normal race-day workflow builds every event class together.
            // Individual classes remain selectable, but the dialog always opens
            // on ALL EVENT CLASSES.
            ClassCombo.SelectedItem = classChoices[0];

            ConfigureSortOptions(BuildMode.QualifyingRound);
            RoundText.Text = "1";
        }
        finally
        {
            _loadingOptions = false;
        }

        Closing += (_, e) =>
        {
            if (SuppressAutomatedPreviewPrompts) return;
            if (!IsEnabled || (DialogResult != true && HasPendingEdits &&
                MessageBox.Show(this,"Discard all unsaved lineup changes?","Unsaved lineup",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)) e.Cancel = true;
        };
        Loaded += (_, _) =>
        {
            UpdateGenerateButtonLabel();
            UpdateModeSpecificControls();
            RefreshSavedSessions();
            InitializeSavedFilters();
            if (SuppressAutomatedPreviewPrompts) return;
            if (!string.IsNullOrEmpty(editSessionId))
            {
                var saved = SavedSessions.FirstOrDefault(s => s.SessionId == editSessionId);
                if (saved is not null)
                {
                    SavedSessionGrid.SelectedItem = saved;
                    LoadSavedSession_Click(this, new RoutedEventArgs());
                    return;
                }
            }
            if (createNew) { Title = "New Round / Mains"; NewRoundButton.Visibility = Visibility.Collapsed; BeginNewRound(); }
            else if (SavedSessions.Count > 0) ShowSavedLineups();
            else
            {
                ShowSavedLineups();
                if (_raceEvent.ClassIds.Count > 0)
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!SuppressAutomatedPreviewPrompts && IsVisible) OpenCompactGenerator();
                    }));
            }
        };
    }

    private BuildMode CurrentMode =>
        ModeCombo.SelectedValue is BuildMode mode ? mode : BuildMode.QualifyingRound;

    private static SessionType Stage(BuildMode mode) => mode switch
    {
        BuildMode.Practice => SessionType.ClassPractice,
        BuildMode.Seeding => SessionType.Seeding,
        BuildMode.Mains => SessionType.Race,
        _ => SessionType.Qualifying
    };
    private SessionType CurrentStage => Stage(CurrentMode);

    private QualificationOrder CurrentQualSort =>
        SortCombo.SelectedValue is QualificationOrder sort ? sort : QualificationOrderExtensions.DefaultForRound(CurrentRound());

    private MainSortOrder CurrentMainSort =>
        SortCombo.SelectedValue is MainSortOrder sort ? sort : MainSortOrder.OverallRoundResults;

    private void ConfigureSortOptions(BuildMode mode)
    {
        if (mode == BuildMode.Mains)
        {
            var sorts = Enum.GetValues<MainSortOrder>()
                .Select(v => new Choice<MainSortOrder>(v, v.ToDisplay()))
                .ToList();

            SortCombo.ItemsSource = sorts;
            SortCombo.DisplayMemberPath = nameof(Choice<MainSortOrder>.Label);
            SortCombo.SelectedValuePath = nameof(Choice<MainSortOrder>.Value);
            SortCombo.SelectedValue = global::IMRCRaceControl.Models.MainSortOrder.OverallRoundResults;
        }
        else
        {
            var sorts = Enum.GetValues<QualificationOrder>()
                .Select(v => new Choice<QualificationOrder>(
                    v,
                    v == QualificationOrder.PreviousRound
                        ? "Previous Round Results"
                        : v.ToDisplay()))
                .ToList();

            SortCombo.ItemsSource = sorts;
            SortCombo.DisplayMemberPath = nameof(Choice<QualificationOrder>.Label);
            SortCombo.SelectedValuePath = nameof(Choice<QualificationOrder>.Value);
            SortCombo.SelectedValue = QualificationOrderExtensions.DefaultForRound(CurrentRound());
        }
    }

    private IReadOnlyList<ClassDefinition> SelectedClasses()
    {
        if (ClassCombo.SelectedItem is not ClassChoice selected)
            return [];

        if (selected.AllClasses)
            return BuilderClassIds()
                .Select(id => _classes.FirstOrDefault(c => c.Id == id))
                .Where(c => c is not null)
                .Cast<ClassDefinition>()
                .Where(c => CurrentMode != BuildMode.Practice || _practice.ContainsKey(c.Id))
                .Where(c => CurrentMode != BuildMode.Seeding || _generatedSeeds.ContainsKey(c.Id))
                .Where(c => CurrentMode != BuildMode.QualifyingRound || CurrentRound() != 1 ||
                    _roundOrders.Count == 0 || _roundOrders.ContainsKey(c.Id))
                .ToList();

        var cls = _classes.FirstOrDefault(c => c.Id == selected.ClassId);
        return cls is null ? [] : [cls];
    }

    private int CurrentRound()
    {
        if (CurrentMode == BuildMode.Mains)
            return 1;
        return int.TryParse(RoundText.Text.Trim(), out var round) && round > 0 ? round : 1;
    }

    private void ModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingOptions)
            return;

        var mains = CurrentMode == BuildMode.Mains;
        UpdateGenerateButtonLabel();
        UpdateModeSpecificControls();
        RoundPanel.IsEnabled = !mains;
        SortPanel.IsEnabled = true;

        _editingExistingScope = false;

        _loadingOptions = true;
        try
        {
            ConfigureSortOptions(CurrentMode);
        }
        finally
        {
            _loadingOptions = false;
        }

        if (mains)
        {
            BuilderStatusText.Text =
                "Generate the mains, then select A/B/C/etc below to set RUNS and COUNT BEST. Lower mains are auto-sorted first; A Mains are last.";
        }
        else
        {
            ApplyAutomaticNextRound();
        }

        LoadExistingOrGenerate();
    }

    private void BuilderOption_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingOptions)
            return;

        // Changing class/sort means the operator is designing a new preview.
        // Existing saved races remain isolated in the bottom list until
        // LOAD / EDIT SELECTED is explicitly used.
        _editingExistingScope = false;

        if (ReferenceEquals(sender, ClassCombo) &&
            CurrentMode != BuildMode.Mains)
        {
            ApplyAutomaticNextRound();
        }

        LoadExistingOrGenerate();
    }

    private void BuilderOption_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!_loadingOptions)
            LoadExistingOrGenerate();
    }

    private void Generate_Click(object sender, RoutedEventArgs e)
    {
        if (HasLockedPlans) { ShowLockedStructureMessage(); return; }
        _editingExistingScope = false;
        GenerateFromRoster(force: true);
    }

    private void UpdateGenerateButtonLabel()
    {
        if (GenerateButton is null)
            return;

        GenerateButton.Content = CurrentMode == BuildMode.Mains
            ? "GENERATE MAINS"
            : "GENERATE ROUND";
    }

    private void UpdateModeSpecificControls()
    {
        var mains = CurrentMode == BuildMode.Mains;

        if (MainSeriesSettingsPanel is not null)
            MainSeriesSettingsPanel.Visibility = mains ? Visibility.Visible : Visibility.Collapsed;

        if (AutoSortMainsButton is not null)
            AutoSortMainsButton.Visibility = mains ? Visibility.Visible : Visibility.Collapsed;

        if (HeatUpButton is not null)
            HeatUpButton.Content = mains ? "RACE UP" : "HEAT UP";

        if (HeatDownButton is not null)
            HeatDownButton.Content = mains ? "RACE DOWN" : "HEAT DOWN";

        if (AddHeatButton is not null)
            AddHeatButton.Content = mains ? "+ EMPTY LOWER MAIN" : "+ EMPTY HEAT";

        RefreshSelectedMainSeriesEditor(HeatGrid?.SelectedItem as HeatPlan);
    }

    private void LoadSavedSession_Click(object sender, RoutedEventArgs e)
    {
        if(_openingSavedLineup)return;
        var visible=HeatGrid.Items.OfType<HeatPlan>().Where(h=>h.SourceSessionId.Length>0).ToList();
        _selectionOrder=visible.Select((h,i)=>(h.SourceSessionId,i)).ToDictionary(x=>x.SourceSessionId,x=>x.i,StringComparer.OrdinalIgnoreCase);
        _selectionRaceNumbers=visible.ToDictionary(h=>h.SourceSessionId,h=>h.RaceNumber,StringComparer.OrdinalIgnoreCase);
        _openingSavedLineup=true;
        try { LoadSavedRoster(); }
        finally
        {
            _openingSavedLineup=false;
            _selectionOrder=null;
            _selectionRaceNumbers=null;
        }
    }

    private void LoadSavedRoster()
    {
        if (SavedSessionGrid.SelectedItem is not SavedSessionRow saved)
        {
            MessageBox.Show(this,
                "Select a saved heat/main first.",
                "Saved rounds / mains",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        StageCurrentLineup();

        var classChoice = (ClassCombo.ItemsSource as IEnumerable<ClassChoice>)?
            .FirstOrDefault(c => !c.AllClasses &&
                                 string.Equals(c.ClassId, saved.ClassId, StringComparison.OrdinalIgnoreCase));

        _loadingOptions = true;
        try
        {
            var targetMode = saved.SessionType == SessionType.ClassPractice ? BuildMode.Practice
                : saved.SessionType == SessionType.Seeding ? BuildMode.Seeding
                : saved.SessionType == SessionType.Qualifying ? BuildMode.QualifyingRound
                : BuildMode.Mains;
            ModeCombo.SelectedValue = targetMode;
            ConfigureSortOptions(targetMode);

            if (classChoice is not null)
                ClassCombo.SelectedItem = classChoice;

            var source = PreviewSessions.FirstOrDefault(s => s.Id == saved.SessionId);
            if (saved.SessionType != SessionType.Race)
            {
                RoundText.Text = saved.Round.ToString();
                if (source is not null)
                    SortCombo.SelectedValue = source.QualificationOrder;
            }
            else if (source is not null)
            {
                SortCombo.SelectedValue = source.MainSortOrder;
            }
        }
        finally
        {
            _loadingOptions = false;
        }

        _overviewEditing = true;
        _browsingSavedLineups = false;
        _editingExistingScope = true;
        // Row selection edits its scope without changing the overview filters.
        var mains = CurrentMode == BuildMode.Mains;
        RoundPanel.IsEnabled = !mains;
        SortPanel.IsEnabled = false;
        ClassCombo.IsEnabled = false;
        ModeCombo.IsEnabled = false;
        GenerateButton.IsEnabled = false;
        BuildOptionsPanel.Visibility = Visibility.Collapsed;
        GenerateButton.Visibility = Visibility.Collapsed;
        SaveButton.Content = "SAVE CHANGES";
        UpdateGenerateButtonLabel();
        UpdateModeSpecificControls();
        _loadingSavedFilters = true;
        try { LoadExistingOrGenerate(); } finally { _loadingSavedFilters = false; }
        RefreshLineupOverview();
        HeatGrid.SelectedItem = HeatPlans.FirstOrDefault(h => h.SourceSessionId == saved.SessionId)
            ?? HeatPlans.FirstOrDefault();
        UpdateSelectedLineup();
        RememberLineup();
    }

    private void DeleteSavedSession_Click(object sender, RoutedEventArgs e)
    {
        if (SavedSessionGrid.SelectedItem is not SavedSessionRow saved)
        {
            MessageBox.Show(this,
                "Select a saved race first.",
                "Delete race",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var session = _raceEvent.Sessions.FirstOrDefault(s =>
            string.Equals(s.Id, saved.SessionId, StringComparison.OrdinalIgnoreCase));

        if (session is null)
        {
            RefreshSavedSessions();
            return;
        }

        if (!SavedRoundEditor.CanDelete(session))
        {
            MessageBox.Show(this,
                "Completed or running races cannot be deleted. Restart the race from the dashboard before changing its lineup.",
                "Delete race",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var warning = session.ProgressStatus == EventSessionStatus.Completed
            ? $"Delete {session.Name}?\n\nThis race has completed results. Its laps, result, and contribution to event rankings will be removed."
            : $"Delete {session.Name}?\n\nThis removes the saved race from the event.";

        if (MessageBox.Show(this,
                warning,
                "Delete saved race",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        _raceEvent.Sessions.Remove(session);
        _deletedSessionIds.Add(session.Id);

        if (_editingExistingScope)
            RemoveMatchingPreviewPlan(session);

        NormalizeSavedMainSeriesAfterDelete(session);
        NormalizeSavedQueueNumbers();

        RefreshSavedSessions();
        HeatGrid.Items.Refresh();
        RefreshTargetHeats();

        if (_editingExistingScope)
        {
            // A loaded/editing scope should immediately reflect the remaining
            // saved races and unlock itself once its completed races are gone.
            LoadExistingOrGenerate();
        }
        else
        {
            SaveButton.IsEnabled = HeatPlans.Count > 0;
            BuilderStatusText.Text =
                $"{session.Name} deleted from the saved event. The preview above is unchanged.";
        }
    }

    private void RemoveMatchingPreviewPlan(EventSessionDefinition session)
    {
        var match = HeatPlans.FirstOrDefault(h =>
            h.SessionType == session.SessionType &&
            string.Equals(h.ClassId, session.ClassId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(h.Name, session.Name, StringComparison.OrdinalIgnoreCase));

        if (match is null)
            return;

        HeatPlans.Remove(match);

        if (session.SessionType == SessionType.Race)
        {
            var siblings = HeatPlans
                .Where(h =>
                    h.SessionType == SessionType.Race &&
                    string.Equals(h.ClassId, session.ClassId, StringComparison.OrdinalIgnoreCase) &&
                    h.MainOrder == session.Heat)
                .OrderBy(h => h.MainLeg)
                .ToList();

            if (siblings.Count > 0)
            {
                var countBest = Math.Clamp(
                    siblings[0].MainCountBest,
                    1,
                    siblings.Count);

                for (var i = 0; i < siblings.Count; i++)
                {
                    siblings[i].MainLeg = i + 1;
                    siblings[i].MainRunCount = siblings.Count;
                    siblings[i].MainCountBest = countBest;
                }
            }
        }

        ReorderNumbers();
        HeatGrid.SelectedItem = HeatPlans.FirstOrDefault();
        RefreshSelectedMainSeriesEditor(HeatGrid.SelectedItem as HeatPlan);
    }

    private void NormalizeSavedMainSeriesAfterDelete(EventSessionDefinition deleted)
    {
        if (deleted.SessionType != SessionType.Race)
        {
            RefreshSavedBumpTargets();
            return;
        }

        var siblings = PreviewSessions
            .Where(s =>
                s.SessionType == SessionType.Race &&
                string.Equals(s.ClassId, deleted.ClassId, StringComparison.OrdinalIgnoreCase) &&
                s.Heat == deleted.Heat)
            .OrderBy(s => s.MainLeg)
            .ThenBy(s => s.QueueOrder)
            .ToList();

        if (siblings.Count > 0)
        {
            var countBest = Math.Clamp(
                siblings[0].MainCountBest,
                1,
                siblings.Count);

            for (var i = 0; i < siblings.Count; i++)
            {
                var session = siblings[i];
                session.MainLeg = i + 1;
                session.MainRunCount = siblings.Count;
                session.MainCountBest = countBest;

                var mainLabel = MainLetter(Math.Max(0, session.Heat - 1));
                session.Name = siblings.Count > 1
                    ? $"{session.ClassName} {mainLabel} Main {i + 1}"
                    : $"{session.ClassName} {mainLabel} Main";
            }
        }

        RefreshSavedBumpTargets();
    }

    private void RefreshSavedBumpTargets()
    {
        foreach (var lower in PreviewSessions.Where(s =>
                     s.SessionType == SessionType.Race &&
                     s.BumpUpCount > 0))
        {
            var upper = PreviewSessions
                .Where(s =>
                    s.SessionType == SessionType.Race &&
                    string.Equals(s.ClassId, lower.ClassId, StringComparison.OrdinalIgnoreCase) &&
                    s.Heat == lower.Heat - 1)
                .OrderBy(s => s.MainLeg)
                .FirstOrDefault();

            lower.BumpTargetSessionId = upper?.Id ?? string.Empty;
        }
    }

    private void NormalizeSavedQueueNumbers()
    {
        var order = 1;
        foreach (var session in PreviewSessions
                     .OrderBy(s => s.QueueOrder > 0 ? s.QueueOrder : int.MaxValue)
                     .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            session.QueueOrder = order++;
        }
    }

    private void ApplyAutomaticNextRound()
    {
        if (CurrentMode == BuildMode.Mains)
            return;

        var classIds = SelectedClasses()
            .Select(c => c.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var highestSavedRound = PreviewSessions
            .Where(s => s.SessionType == CurrentStage &&
                        classIds.Contains(s.ClassId))
            .Select(s => s.Round)
            .DefaultIfEmpty(0)
            .Max();

        RoundText.Text = Math.Max(1, highestSavedRound + 1).ToString();
        var wasLoading = _loadingOptions;
        _loadingOptions = true;
        try { SortCombo.SelectedValue = QualificationOrderExtensions.DefaultForRound(CurrentRound()); }
        finally { _loadingOptions = wasLoading; }
        UpdateNextRoundGuidance();
    }

    private void UpdateNextRoundGuidance()
    {
        if (CurrentMode == BuildMode.Mains)
            return;

        var round = CurrentRound();
        if (CurrentMode == BuildMode.Seeding)
        {
            BuilderStatusText.Text = "Configure seeding and ranking in Class Settings.";
            return;
        }
        if (round <= 1)
        {
            BuilderStatusText.Text =
                "Q1 can use completed seeding results. Later rounds default to Overall Results.";
            return;
        }

        var selectedClassIds = SelectedClasses()
            .Select(c => c.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var previous = PreviewSessions
            .Where(s => s.SessionType == SessionType.Qualifying &&
                        s.Round == round - 1 &&
                        selectedClassIds.Contains(s.ClassId))
            .ToList();

        if (previous.Count > 0 &&
            previous.All(s => s.ProgressStatus == EventSessionStatus.Completed))
        {
            BuilderStatusText.Text =
                $"Q{round} defaults to Overall Results (best completed run across earlier rounds). Previous Round Results is also available.";
        }
        else
        {
            BuilderStatusText.Text =
                $"Q{round} defaults to Overall Results using completed earlier runs. Previous Round Results requires all Q{round - 1} heats to finish.";
        }
    }

    private void RefreshSavedSessions()
    {
        RaceSchedule.AssignRaceNumbers(PreviewSessions);
        SavedSessions.Clear();

        foreach (var session in PreviewSessions
                     .OrderBy(s => s.QueueOrder > 0 ? s.QueueOrder : int.MaxValue)
                     .ThenBy(s => s.ScheduleStageOrder)
                     .ThenBy(s => s.Round)
                     .ThenBy(s => EventClassOrder(s.ClassId))
                     .ThenBy(s => s.SessionType == SessionType.Race ? -s.Heat : s.Heat)
                     .ThenBy(s => s.MainLeg))
        {
            SavedSessions.Add(new SavedSessionRow
            {
                SessionId = session.Id,
                SessionType = session.SessionType,
                Round = session.Round,
                ClassId = session.ClassId,
                ClassName = session.ClassName,
                SessionName = session.Name,
                SessionDisplay = BuildCompactSessionDisplay(session),
                RaceNumber = session.RaceNumber,
                Status = session.StatusDisplay,
                RacerCount = session.RacerCount,
                SortDisplay = session.SessionType != SessionType.Race
                    ? (session.QualificationOrder == QualificationOrder.PreviousRound
                        ? "Previous Results"
                        : session.QualificationOrderDisplay)
                    : session.MainSortOrder.ToDisplay(),
                DriverSummary = BuildSavedSessionSummary(session)
            });
        }

        SavedSessionGrid?.Items.Refresh();
    }

    private string BuildCompactSessionDisplay(EventSessionDefinition session)
    {
        if (session.SessionType != SessionType.Race)
        {
            var heats = PreviewSessions
                .Where(s =>
                    s.SessionType == session.SessionType &&
                    string.Equals(s.ClassId, session.ClassId, StringComparison.OrdinalIgnoreCase) &&
                    s.Round == session.Round)
                .OrderBy(s => s.Heat)
                .ThenBy(s => s.QueueOrder)
                .ToList();

            if (heats.Count <= 1)
                return session.RoundLabel;

            var heatIndex = heats.FindIndex(s =>
                string.Equals(s.Id, session.Id, StringComparison.OrdinalIgnoreCase));

            return $"{session.RoundLabel} • Heat {Math.Max(1, heatIndex + 1)}/{heats.Count}";
        }

        var mainLabel = MainLetter(Math.Max(0, session.Heat - 1));

        return session.MainRunCount > 1
            ? $"{mainLabel}-Main {Math.Max(1, session.MainLeg)}/{Math.Max(1, session.MainRunCount)}"
            : $"{mainLabel}-Main";
    }

    private int EventClassOrder(string classId)
    {
        for (var i = 0; i < _raceEvent.ClassIds.Count; i++)
        {
            if (string.Equals(_raceEvent.ClassIds[i], classId, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return int.MaxValue;
    }

    private static string BuildSavedSessionSummary(EventSessionDefinition session)
    {
        if (session.ProgressStatus == EventSessionStatus.Completed && session.Results.Count > 0)
        {
            var winner = session.Results
                .OrderBy(r => r.Position)
                .First();

            return $"1st: {winner.DriverName} • {winner.Laps} laps • Best {winner.BestLap}";
        }

        var names = session.Entrants
            .OrderBy(e => e.CarNumber)
            .Select(e => e.DisplayName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList();

        return names.Count == 0
            ? "No drivers"
            : string.Join(", ", names);
    }

    private void LoadExistingOrGenerate()
    {
        if (!IsLoaded && !HeatPlans.Any())
            return;

        RefreshSavedSessions();

        var classes = SelectedClasses();
        if (classes.Count == 0)
        {
            HeatPlans.Clear();
            BuilderStatusText.Text = "Add at least one class to the event first.";
            return;
        }

        var round = CurrentRound();
        if (CurrentMode != BuildMode.Mains && (round < 1 || round > 99))
        {
            BuilderStatusText.Text = "Round must be from 1 to 99.";
            return;
        }

        // The top half is a BUILD PREVIEW. Saved/raced sessions live only in
        // the bottom list unless the operator explicitly chooses LOAD / EDIT.
        if (!_editingExistingScope)
        {
            SaveButton.IsEnabled = true;
            GenerateFromRoster(force: true);

            if (CurrentMode == BuildMode.Mains)
            {
                BuilderStatusText.Text =
                    $"Previewing {HeatPlans.Count} main race(s). Existing saved/ran races remain listed below until SAVE / REBUILD.";
            }
            else
            {
                BuilderStatusText.Text =
                    $"Previewing {(CurrentMode == BuildMode.Practice ? "P" : CurrentMode == BuildMode.Seeding ? "S" : "Q")}{round}: {HeatPlans.Count} heat(s). Existing saved/ran races remain listed below.";
            }

            return;
        }

        var classIds = classes
            .Select(c => c.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var existing = PreviewSessions
            .Where(s => classIds.Contains(s.ClassId) &&
                        ((CurrentMode != BuildMode.Mains &&
                          s.SessionType == CurrentStage &&
                          s.Round == round) ||
                         (CurrentMode == BuildMode.Mains &&
                          s.SessionType == SessionType.Race)))
            .OrderBy(s => s.QueueOrder)
            .ThenBy(s => s.ClassName)
            .ThenBy(s => s.SessionType == SessionType.Race ? -s.Heat : s.Heat)
            .ThenBy(s => s.MainLeg)
            .ToList();

        if (existing.Count == 0)
        {
            _editingExistingScope = false;
            GenerateFromRoster(force: true);
            BuilderStatusText.Text = "That saved scope no longer exists. A new preview was generated instead.";
            return;
        }

        LoadExisting(existing);

        if (existing.All(s => s.ProgressStatus == EventSessionStatus.Completed))
        {
            SaveButton.IsEnabled = false;
            BuilderStatusText.Text =
                "All races in this selection are completed and locked. Select another saved round to edit unrun races.";
            return;
        }

        SaveButton.IsEnabled = true;
        BuilderStatusText.Text =
            CurrentMode != BuildMode.Mains
                ? $"Editing saved {(CurrentMode == BuildMode.Practice ? "P" : CurrentMode == BuildMode.Seeding ? "S" : "Q")}{round}. Add/remove racers or adjust lineups, then SAVE CHANGES. Completed heats stay locked."
                : $"Editing {existing.Count} saved main race(s). SAVE CHANGES updates this class; completed mains stay locked.";
    }

    private void LoadExisting(IReadOnlyList<EventSessionDefinition> sessions)
    {
        HeatPlans.Clear();
        foreach (var session in sessions
                     .OrderBy(s => _browsingSavedLineups ? s.QueueOrder : s.SessionType == SessionType.Race ? -s.Heat : s.QueueOrder)
                     .ThenBy(s => s.SessionType == SessionType.Race ? s.MainLeg : s.Heat)
                     .ThenBy(s => s.QueueOrder))
        {
            var plan = new HeatPlan
            {
                SourceSessionId = session.Id,
                IsLocked = session.ProgressStatus is EventSessionStatus.Completed or EventSessionStatus.Running,
                StatusDisplay = session.ProgressStatus.ToString().ToUpperInvariant(),
                Order = HeatPlans.Count + 1,
                RaceNumber = session.RaceNumber,
                ClassId = session.ClassId,
                ClassName = session.ClassName,
                Name = session.Name,
                SessionType = session.SessionType,
                Round = session.Round,
                StartStyle = session.StartStyle,
                QualificationOrder = session.QualificationOrder,
                PracticeRanking = session.PracticeRanking,
                PracticeSourceRound = session.PracticeSourceRound,
                MainSortOrder = session.MainSortOrder,
                RaceFormat = session.RaceFormat,
                TargetLaps = session.TargetLaps,
                MainOrder = session.SessionType == SessionType.Race ? Math.Max(1, session.Heat) : 0,
                MainLeg = Math.Max(1, session.MainLeg),
                MainRunCount = Math.Max(1, session.MainRunCount),
                MainCountBest = Math.Clamp(session.MainCountBest, 1, Math.Max(1, session.MainRunCount)),
                MainCapacity = session.MainCapacity,
                BumpInCount = session.BumpInCount,
                BumpUpCount = session.BumpUpCount
            };

            foreach (var entrant in session.Entrants.OrderBy(e => e.CarNumber))
                plan.Entrants.Add(CloneEntrant(entrant));

            HeatPlans.Add(plan);
        }

        foreach (var classId in HeatPlans
                     .Select(h => h.ClassId)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            RenameClassPlans(classId);
        }

        RefreshPreviewRaceNumbers();
        HeatGrid.Items.Refresh();
        HeatGrid.SelectedItem = HeatPlans.FirstOrDefault();
        RefreshSelectedMainSeriesEditor(HeatGrid.SelectedItem as HeatPlan);
    }

    private void GenerateFromRoster(bool force)
    {
        try
        {
            var classes = SelectedClasses();
            if (classes.Count == 0)
                throw new InvalidOperationException("Add and select at least one event class.");

            var round = CurrentRound();
            if (CurrentMode != BuildMode.Mains && (round < 1 || round > 99))
                throw new InvalidOperationException("Round must be from 1 to 99.");

            if (!force && HeatPlans.Count > 0)
                return;

            HeatPlans.Clear();
            foreach (var cls in classes)
            {
                var entrants = BuildEntrants(cls.Id);
                if (entrants.Count == 0)
                    continue;

                var order = _roundOrders.GetValueOrDefault(cls.Id, CurrentQualSort);
                var seed = CurrentStage == SessionType.Seeding ? _generatedSeeds.GetValueOrDefault(cls.Id, cls.Seeding) : null;
                if (CurrentMode != BuildMode.Mains)
                {
                    if (order is (QualificationOrder.SeedingResults or QualificationOrder.PracticeResults) && !_reviewedSeeds.ContainsKey(cls.Id))
                        order = QualificationOrder.Random;
                    entrants = SortQualifying(cls.Id, entrants, round, order);
                }
                else
                    entrants = SortForMains(cls.Id, entrants, CurrentMainSort);

                if (CurrentMode != BuildMode.Mains)
                {
                    var practice = CurrentMode == BuildMode.Practice;
                    List<List<SessionEntrant>> groups = practice ? [entrants] :
                        OverallQualifyingSeed.SplitHeats(entrants, seed?.Capacity ?? cls.MaxRacersPerHeat, OverallQualifyingSeed.IsRanked(order));
                    foreach (var heat in groups)
                    {
                        var group = heat.Select(CloneEntrant).ToList();
                        Renumber(group);

                        var plan = new HeatPlan
                        {
                            Order = HeatPlans.Count + 1,
                            ClassId = cls.Id,
                            ClassName = cls.Name,
                            SessionType = CurrentStage,
                            Round = round,
                            StartStyle = practice ? StartStyle.Tone : cls.QualStartStyle,
                            QualificationOrder = order,
                            PracticeRanking = practice ? _practice[cls.Id].Ranking : null,
                            PracticeSourceRound = order == QualificationOrder.PracticeResults ? _practiceSources[cls.Id] : null,
                            RaceFormat = practice ? RaceFormat.Timed : seed?.Format ?? cls.FormatFor(CurrentStage),
                            TargetLaps = seed?.TargetLaps ?? cls.LapsFor(CurrentStage)
                        };

                        foreach (var entrant in group)
                            plan.Entrants.Add(entrant);

                        HeatPlans.Add(plan);
                    }
                }
                else
                {
                    GenerateMainsForClass(cls, entrants);
                }

                RenameClassPlans(cls.Id);
                RefreshMainPlanLinks(cls.Id);
            }

            if (CurrentMode == BuildMode.Mains)
                AutoSortMainPlans();
            else
                ReorderNumbers();

            HeatGrid.Items.Refresh();
            HeatGrid.SelectedItem = HeatPlans.FirstOrDefault();
            SaveButton.IsEnabled = HasPendingEdits;
            BuilderStatusText.Text = HeatPlans.Count == 0
                ? "No drivers are checked into the selected class scope."
                : CurrentMode != BuildMode.Mains
                    ? $"Generated {(CurrentMode == BuildMode.Practice ? "P" : CurrentMode == BuildMode.Seeding ? "S" : "Q")}{round}: {HeatPlans.Count} heat(s). Earlier rounds remain saved."
                    : $"Generated {HeatPlans.Count} main race(s), automatically ordered from the lowest main up to A Main. Select any main below to change RUNS / COUNT BEST.";
        }
        catch (Exception ex)
        {
            HeatPlans.Clear();
            BuilderStatusText.Text = ex.Message;
            SaveButton.IsEnabled = HasPendingEdits;
        }
    }

    private void GenerateMainsForClass(
        ClassDefinition cls,
        IReadOnlyList<SessionEntrant> rankedEntrants)
    {
        var rules = (cls.MainRules ?? [])
            .OrderBy(r => r.Order)
            .Select(r => r.Clone())
            .ToList();

        if (rules.Count == 0)
        {
            rules.Add(new MainRuleDefinition
            {
                Order = 1,
                MaxRacers = Math.Clamp(cls.MaxRacersPerMain, 1, 30),
                BumpInsFromLower = 0,
                RunCount = 1,
                CountBest = 1
            });
        }

        foreach (var rule in rules)
        {
            rule.RunCount = Math.Clamp(rule.RunCount, 1, 10);
            rule.CountBest = Math.Clamp(rule.CountBest, 1, rule.RunCount);
        }

        // Add automatic lower-main rules only if the configured list cannot hold
        // the complete field. This prevents a large class roster from losing
        // racers while still honoring explicitly configured A/B/C/etc rules.
        while (MainFieldCapacity(rules, rules.Count) < rankedEntrants.Count)
        {
            rules.Add(new MainRuleDefinition
            {
                Order = rules.Count + 1,
                MaxRacers = Math.Clamp(cls.MaxRacersPerMain, 1, 30),
                BumpInsFromLower = 0,
                RunCount = 1,
                CountBest = 1
            });

            if (rules.Count >= 26)
                break;
        }

        var usedCount = 1;
        for (; usedCount <= rules.Count; usedCount++)
        {
            if (MainFieldCapacity(rules, usedCount) >= rankedEntrants.Count)
                break;
        }

        usedCount = Math.Min(usedCount, rules.Count);
        var usedRules = rules.Take(usedCount).ToList();

        var entrantIndex = 0;
        for (var mainIndex = 0; mainIndex < usedRules.Count; mainIndex++)
        {
            var rule = usedRules[mainIndex];
            var mainOrder = mainIndex + 1;
            var hasLowerMain = mainIndex < usedRules.Count - 1;
            var bumpIn = hasLowerMain
                ? Math.Clamp(rule.BumpInsFromLower, 0, Math.Max(0, rule.MaxRacers - 1))
                : 0;

            var directSlots = hasLowerMain
                ? Math.Max(1, rule.MaxRacers - bumpIn)
                : rule.MaxRacers;

            var directQualifiers = rankedEntrants
                .Skip(entrantIndex)
                .Take(directSlots)
                .Select(CloneEntrant)
                .ToList();

            entrantIndex += directQualifiers.Count;
            Renumber(directQualifiers);

            for (var leg = 1; leg <= rule.RunCount; leg++)
            {
                var plan = new HeatPlan
                {
                    Order = HeatPlans.Count + 1,
                    ClassId = cls.Id,
                    ClassName = cls.Name,
                    SessionType = SessionType.Race,
                    Round = 1,
                    StartStyle = cls.RaceStartStyle,
                    QualificationOrder = QualificationOrder.Ranked,
                    MainSortOrder = CurrentMainSort,
                    RaceFormat = cls.FormatFor(SessionType.Race),
                    TargetLaps = cls.LapsFor(SessionType.Race),
                    MainOrder = mainOrder,
                    MainLeg = leg,
                    MainRunCount = rule.RunCount,
                    MainCountBest = rule.CountBest,
                    MainCapacity = rule.MaxRacers,
                    BumpInCount = bumpIn
                };

                foreach (var entrant in directQualifiers.Select(CloneEntrant))
                    plan.Entrants.Add(entrant);

                Renumber(plan.Entrants);
                HeatPlans.Add(plan);
            }
        }

        // Safety fallback for an exceptionally large field after the configured
        // A-Z rule list is exhausted. These extra lower mains use one run each.
        if (entrantIndex < rankedEntrants.Count)
        {
            var remaining = rankedEntrants.Skip(entrantIndex).Select(CloneEntrant).ToList();
            var nextMainOrder = usedRules.Count + 1;

            foreach (var chunk in remaining.Chunk(Math.Clamp(cls.MaxRacersPerMain, 1, 30)))
            {
                var group = chunk.ToList();
                Renumber(group);

                var plan = new HeatPlan
                {
                    Order = HeatPlans.Count + 1,
                    ClassId = cls.Id,
                    ClassName = cls.Name,
                    SessionType = SessionType.Race,
                    Round = 1,
                    StartStyle = cls.RaceStartStyle,
                    QualificationOrder = QualificationOrder.Ranked,
                    MainSortOrder = CurrentMainSort,
                    RaceFormat = cls.FormatFor(SessionType.Race),
                    TargetLaps = cls.LapsFor(SessionType.Race),
                    MainOrder = nextMainOrder++,
                    MainLeg = 1,
                    MainRunCount = 1,
                    MainCountBest = 1,
                    MainCapacity = Math.Clamp(cls.MaxRacersPerMain, 1, 30),
                    BumpInCount = 0
                };

                foreach (var entrant in group)
                    plan.Entrants.Add(entrant);

                HeatPlans.Add(plan);
            }
        }
    }

    private static int MainFieldCapacity(
        IReadOnlyList<MainRuleDefinition> rules,
        int usedCount)
    {
        if (rules.Count == 0 || usedCount <= 0)
            return 0;

        usedCount = Math.Min(usedCount, rules.Count);
        var capacity = 0;

        for (var i = 0; i < usedCount; i++)
        {
            var rule = rules[i];
            var max = Math.Clamp(rule.MaxRacers, 1, 30);
            var hasLower = i < usedCount - 1;

            capacity += hasLower
                ? Math.Max(1, max - Math.Clamp(rule.BumpInsFromLower, 0, Math.Max(0, max - 1)))
                : max;
        }

        return capacity;
    }

    private void RefreshMainPlanLinks(string classId)
    {
        var mainGroups = HeatPlans
            .Where(h => h.ClassId == classId && h.SessionType == SessionType.Race)
            .GroupBy(h => h.MainOrder)
            .OrderBy(g => g.Key)
            .ToList();

        for (var groupIndex = 0; groupIndex < mainGroups.Count; groupIndex++)
        {
            var group = mainGroups[groupIndex].OrderBy(h => h.MainLeg).ToList();
            var bumpUpCount = groupIndex == 0
                ? 0
                : Math.Clamp(
                    mainGroups[groupIndex - 1].First().BumpInCount,
                    0,
                    Math.Max(0, mainGroups[groupIndex - 1].First().MainCapacity - 1));

            foreach (var plan in group)
                plan.BumpUpCount = bumpUpCount;
        }
    }

    private List<SessionEntrant> BuildEntrants(string classId)
    {
        var result = new List<SessionEntrant>();
        foreach (var assignment in _raceEvent.DriverAssignments
                     .Where(a => a.ClassId == classId)
                     .GroupBy(a => a.DriverId, StringComparer.OrdinalIgnoreCase)
                     .Select(g => g.First()))
        {
            var driver = _drivers.FirstOrDefault(d => d.Id == assignment.DriverId);
            if (driver is null)
                continue;

            result.Add(new SessionEntrant
            {
                DriverId = driver.Id,
                DriverName = driver.FullName,
                Nickname = driver.Nickname,
                TransponderId = assignment.TransponderId,
                SeedRank = assignment.SeedRank
            });
        }

        return result;
    }

    private List<SessionEntrant> SortQualifying(
        string classId,
        List<SessionEntrant> entrants,
        int round,
        QualificationOrder order)
    {
        return order switch
        {
            QualificationOrder.SeedingResults or QualificationOrder.PracticeResults => _reviewedSeeds[classId],
            QualificationOrder.Random => entrants.OrderBy(_ => Random.Shared.Next()).ToList(),
            QualificationOrder.Ranked => entrants
                .OrderBy(e => e.SeedRank <= 0 ? int.MaxValue : e.SeedRank)
                .ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            QualificationOrder.Manual => entrants
                .OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            QualificationOrder.PreviousRound => SortByPreviousRound(classId, entrants, round),
            QualificationOrder.OverallRoundResults => OverallQualifyingSeed.SortEntrants(PreviewSessions, classId, entrants, round),
            _ => entrants
        };
    }

    private List<SessionEntrant> SortByPreviousRound(
        string classId,
        List<SessionEntrant> entrants,
        int round)
    {
        if (round <= 1)
            throw new InvalidOperationException("Previous Round sorting requires Q2 or later.");

        var prior = PreviewSessions
            .Where(s => s.ClassId == classId &&
                        s.SessionType == SessionType.Qualifying &&
                        s.Round == round - 1)
            .ToList();

        if (prior.Count == 0 || prior.Any(s => s.ProgressStatus != EventSessionStatus.Completed))
            throw new InvalidOperationException($"Complete all Q{round - 1} heats before using Previous Round sorting.");

        return OverallQualifyingSeed.SortEntrants(prior, classId, entrants, onlyRound: round - 1);
    }

    private List<SessionEntrant> SortForMains(
        string classId,
        List<SessionEntrant> entrants,
        MainSortOrder sortOrder)
    {
        if (sortOrder == MainSortOrder.Random)
            return entrants.OrderBy(_ => Random.Shared.Next()).ToList();

        if (sortOrder == MainSortOrder.DriverSeed)
        {
            return entrants
                .OrderBy(e => e.SeedRank <= 0 ? int.MaxValue : e.SeedRank)
                .ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        if (sortOrder == MainSortOrder.RegistrationOrder)
        {
            var registrationOrder = _raceEvent.DriverAssignments
                .Where(a => string.Equals(a.ClassId, classId, StringComparison.OrdinalIgnoreCase))
                .Select((a, index) => new { a.DriverId, index })
                .GroupBy(x => x.DriverId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Min(x => x.index), StringComparer.OrdinalIgnoreCase);

            return entrants
                .OrderBy(e => registrationOrder.TryGetValue(e.DriverId, out var index) ? index : int.MaxValue)
                .ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        if (sortOrder == MainSortOrder.OverallRoundResults)
            return OverallQualifyingSeed.SortEntrants(PreviewSessions, classId, entrants);

        // Default / IFMAR-style main seeding: calculate directly from the
        // qualifying sessions that still exist in this event. This means a
        // race deleted from the bottom list is immediately removed from main
        // seeding without requiring the builder to close/reopen first.
        var qualifyingOrder = GetCurrentQualifyingRankOrder(classId)
            .Select((driverId, index) => new { driverId, index })
            .ToDictionary(x => x.driverId, x => x.index, StringComparer.OrdinalIgnoreCase);

        return entrants
            .OrderBy(e => qualifyingOrder.TryGetValue(e.DriverId, out var index) ? index : int.MaxValue)
            .ThenBy(e => e.SeedRank <= 0 ? int.MaxValue : e.SeedRank)
            .ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private List<string> GetCurrentQualifyingRankOrder(string classId)
    {
        if (OverallQualifyingSeed.CountBest(PreviewSessions,classId) > 1)
            return OverallQualifyingSeed.BestRunOrder(PreviewSessions,classId);
        var completed = PreviewSessions
            .Where(s =>
                s.SessionType == SessionType.Qualifying &&
                string.Equals(s.ClassId, classId, StringComparison.OrdinalIgnoreCase) &&
                s.ProgressStatus == EventSessionStatus.Completed &&
                s.Results.Count > 0)
            .ToList();

        if (completed.Count == 0)
            return [];

        var aggregates = new Dictionary<string, QualifyingRankAggregate>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var roundGroup in completed.GroupBy(s => s.Round).OrderBy(g => g.Key))
        {
            var ordered = OverallQualifyingSeed.BestRuns(roundGroup, classId);
            for (var i = 0; i < ordered.Count; i++)
            {
                var performance = ordered[i];

                if (!aggregates.TryGetValue(performance.DriverId, out var aggregate))
                {
                    aggregate = new QualifyingRankAggregate
                    {
                        DriverId = performance.DriverId,
                        DriverName = performance.Name
                    };

                    aggregates.Add(performance.DriverId, aggregate);
                }

                aggregate.Rounds.Add(new QualifyingRoundScore(
                    i + 1,
                    performance.Elapsed,
                    performance.BestLap));
            }
        }

        var ranked = aggregates.Values.ToList();
        ranked.Sort(CompareQualifyingRankAggregate);

        return ranked
            .Select(aggregate => aggregate.DriverId)
            .ToList();
    }

    private static int CompareQualifyingRankAggregate(
        QualifyingRankAggregate left,
        QualifyingRankAggregate right)
    {
        var leftPositions = left.Rounds
            .Select(r => r.Position)
            .OrderBy(position => position)
            .ToList();

        var rightPositions = right.Rounds
            .Select(r => r.Position)
            .OrderBy(position => position)
            .ToList();

        var count = Math.Max(leftPositions.Count, rightPositions.Count);

        for (var i = 0; i < count; i++)
        {
            var leftPosition = i < leftPositions.Count
                ? leftPositions[i]
                : int.MaxValue;

            var rightPosition = i < rightPositions.Count
                ? rightPositions[i]
                : int.MaxValue;

            var compare = leftPosition.CompareTo(rightPosition);
            if (compare != 0)
                return compare;
        }

        var leftBest = left.Rounds
            .OrderBy(r => r.Position)
            .ThenBy(r => r.Elapsed)
            .ThenBy(r => r.BestLap)
            .First();

        var rightBest = right.Rounds
            .OrderBy(r => r.Position)
            .ThenBy(r => r.Elapsed)
            .ThenBy(r => r.BestLap)
            .First();

        var elapsedCompare = leftBest.Elapsed.CompareTo(rightBest.Elapsed);
        if (elapsedCompare != 0)
            return elapsedCompare;

        var bestLapCompare = leftBest.BestLap.CompareTo(rightBest.BestLap);
        if (bestLapCompare != 0)
            return bestLapCompare;

        return string.Compare(
            left.DriverName,
            right.DriverName,
            StringComparison.OrdinalIgnoreCase);
    }

    private void HeatGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingOverview || _holdingCombine || _loadingSavedFilters || _loadingOptions || _openingSavedLineup) return;
        var selected = HeatGrid.SelectedItem as HeatPlan;
        if (!_refreshingOverview && !_loadingSavedFilters && IsLoaded && selected is { SourceSessionId.Length: > 0 } && (_browsingSavedLineups || !HeatPlans.Contains(selected)))
        {
            OpenSavedLineup(selected.SourceSessionId);
            return;
        }
        UpdateSelectedLineup();
    }

    private void UpdateSelectedLineup()
    {
        var selected = HeatGrid.SelectedItem as HeatPlan;
        if(selected?.IsCombinedHeader==true)selected=null;
        UpdateSeedColumn(selected);
        EntrantGrid.ItemsSource = selected?.Entrants;
        SelectedHeatTitle.Text = selected is null
            ? "SELECT A RACE"
            : $"{selected.ClassName.ToUpperInvariant()} • {selected.SessionDisplay}";

        RefreshTargetHeats();
        RefreshSelectedMainSeriesEditor(selected);
        if (RosterEditActions is not null) RosterEditActions.IsEnabled = CurrentMode != BuildMode.Practice && selected is { IsLocked: false } && !_browsingSavedLineups;
        var structureEnabled = selected is { IsLocked: false } && !HasLockedPlans;
        // Reordering a single unrun race does not edit the class's completed
        // lineups. Structural changes still require the entire scope unlocked.
        var reorderEnabled=selected is {IsLocked:false,IsCombinedHeader:false,IsCombinedChild:false};
        HeatUpButton.IsEnabled=HeatDownButton.IsEnabled=reorderEnabled;
        RemoveHeatButton.IsEnabled = structureEnabled;
        AddHeatButton.IsEnabled = structureEnabled && CurrentMode != BuildMode.Practice;
        ReseedButton.Visibility = structureEnabled && selected is { SessionType: SessionType.Qualifying, Round: 1 } &&
            PreviewSessions.Any(s => s.ClassId == selected.ClassId && s.SessionType == SessionType.Seeding && s.ProgressStatus == EventSessionStatus.Completed) ? Visibility.Visible : Visibility.Collapsed;
        AutoSortMainsButton.IsEnabled = structureEnabled;
        MainSeriesSettingsPanel.IsEnabled = structureEnabled;
        SaveButton.IsEnabled = HasPendingEdits || !_browsingSavedLineups && (selected is {IsLocked:false} || HeatPlans.Count==0 && _editingExistingScope);
    }

    private void RefreshSelectedMainSeriesEditor(HeatPlan? selected)
    {
        if (SelectedMainSeriesText is null ||
            SelectedMainRunsText is null ||
            SelectedMainCountBestText is null)
        {
            return;
        }

        if (CurrentMode != BuildMode.Mains ||
            selected is null ||
            selected.SessionType != SessionType.Race)
        {
            SelectedMainSeriesText.Text = "SELECT A MAIN";
            SelectedMainRunsText.Text = "1";
            SelectedMainCountBestText.Text = "1";
            return;
        }

        var group = HeatPlans
            .Where(h =>
                h.SessionType == SessionType.Race &&
                string.Equals(h.ClassId, selected.ClassId, StringComparison.OrdinalIgnoreCase) &&
                h.MainOrder == selected.MainOrder)
            .OrderBy(h => h.MainLeg)
            .ToList();

        var first = group.FirstOrDefault() ?? selected;
        var mainLabel = MainLetter(Math.Max(0, selected.MainOrder - 1));

        SelectedMainSeriesText.Text =
            $"{selected.ClassName.ToUpperInvariant()} • {mainLabel} MAIN SERIES";

        SelectedMainRunsText.Text =
            Math.Max(1, first.MainRunCount).ToString();

        SelectedMainCountBestText.Text =
            Math.Clamp(first.MainCountBest, 1, Math.Max(1, first.MainRunCount)).ToString();
    }

    private void ApplySelectedMainSeries_Click(object sender, RoutedEventArgs e)
    {
        if (HasLockedPlans) { ShowLockedStructureMessage(); return; }
        if (CurrentMode != BuildMode.Mains ||
            HeatGrid.SelectedItem is not HeatPlan selected ||
            selected.SessionType != SessionType.Race)
        {
            MessageBox.Show(this,
                "Select a main first.",
                "Main runs",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (!int.TryParse(SelectedMainRunsText.Text.Trim(), out var runCount) ||
            runCount is < 1 or > 10)
        {
            MessageBox.Show(this,
                "RUNS must be from 1 to 10.",
                "Main runs",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            SelectedMainRunsText.Focus();
            return;
        }

        if (!int.TryParse(SelectedMainCountBestText.Text.Trim(), out var countBest) ||
            countBest < 1 ||
            countBest > runCount)
        {
            MessageBox.Show(this,
                $"COUNT BEST must be from 1 to RUNS ({runCount}).",
                "Main runs",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            SelectedMainCountBestText.Focus();
            return;
        }

        var group = HeatPlans
            .Where(h =>
                h.SessionType == SessionType.Race &&
                string.Equals(h.ClassId, selected.ClassId, StringComparison.OrdinalIgnoreCase) &&
                h.MainOrder == selected.MainOrder)
            .OrderBy(h => h.MainLeg)
            .ToList();

        if (group.Count == 0)
            return;

        var prototype = group[0];

        // Remove extra legs from the bottom when reducing the run count.
        foreach (var extra in group.Where(h => h.MainLeg > runCount).ToList())
            HeatPlans.Remove(extra);

        group = HeatPlans
            .Where(h =>
                h.SessionType == SessionType.Race &&
                string.Equals(h.ClassId, selected.ClassId, StringComparison.OrdinalIgnoreCase) &&
                h.MainOrder == selected.MainOrder)
            .OrderBy(h => h.MainLeg)
            .ToList();

        // Add any missing leg numbers by cloning the current main roster/rule.
        var existingLegs = HeatPlans
            .Where(h =>
                h.SessionType == SessionType.Race &&
                string.Equals(h.ClassId, selected.ClassId, StringComparison.OrdinalIgnoreCase) &&
                h.MainOrder == selected.MainOrder)
            .Select(h => h.MainLeg)
            .ToHashSet();

        for (var leg = 1; leg <= runCount; leg++)
        {
            if (existingLegs.Contains(leg))
                continue;

            var plan = new HeatPlan
            {
                Order = HeatPlans.Count + 1,
                ClassId = prototype.ClassId,
                ClassName = prototype.ClassName,
                SessionType = SessionType.Race,
                Round = prototype.Round,
                StartStyle = prototype.StartStyle,
                QualificationOrder = prototype.QualificationOrder,
                MainSortOrder = prototype.MainSortOrder,
                RaceFormat = prototype.RaceFormat,
                TargetLaps = prototype.TargetLaps,
                MainOrder = prototype.MainOrder,
                MainLeg = leg,
                MainRunCount = runCount,
                MainCountBest = countBest,
                MainCapacity = prototype.MainCapacity,
                BumpInCount = prototype.BumpInCount,
                BumpUpCount = prototype.BumpUpCount
            };

            foreach (var entrant in prototype.Entrants.Select(CloneEntrant))
                plan.Entrants.Add(entrant);

            Renumber(plan.Entrants);
            HeatPlans.Add(plan);
        }

        foreach (var leg in HeatPlans.Where(h =>
                     h.SessionType == SessionType.Race &&
                     string.Equals(h.ClassId, selected.ClassId, StringComparison.OrdinalIgnoreCase) &&
                     h.MainOrder == selected.MainOrder))
        {
            leg.MainRunCount = runCount;
            leg.MainCountBest = countBest;
        }

        RenameClassPlans(selected.ClassId);
        RefreshMainPlanLinks(selected.ClassId);
        AutoSortMainPlans();

        var reselect = HeatPlans.FirstOrDefault(h =>
            h.SessionType == SessionType.Race &&
            string.Equals(h.ClassId, selected.ClassId, StringComparison.OrdinalIgnoreCase) &&
            h.MainOrder == selected.MainOrder &&
            h.MainLeg == Math.Min(selected.MainLeg, runCount));

        HeatGrid.Items.Refresh();
        HeatGrid.SelectedItem = reselect;
        RefreshSelectedMainSeriesEditor(reselect);

        var mainLabel = MainLetter(Math.Max(0, selected.MainOrder - 1));
        BuilderStatusText.Text =
            $"{selected.ClassName} {mainLabel} Main now has {runCount} run(s); best {countBest} count.";
    }

    private void AutoSortMains_Click(object sender, RoutedEventArgs e)
    {
        if (HasLockedPlans) { ShowLockedStructureMessage(); return; }
        if (CurrentMode != BuildMode.Mains)
            return;

        var selected = HeatGrid.SelectedItem as HeatPlan;
        AutoSortMainPlans();
        HeatGrid.Items.Refresh();

        if (selected is not null && HeatPlans.Contains(selected))
            HeatGrid.SelectedItem = selected;

        BuilderStatusText.Text =
            "Mains auto-sorted: lowest mains first, A Mains last.";
    }

    private void AutoSortMainPlans()
    {
        if (HeatPlans.Count <= 1)
        {
            ReorderNumbers();
            return;
        }

        var classOrder = _raceEvent.ClassIds
            .Select((id, index) => new { id, index })
            .ToDictionary(x => x.id, x => x.index, StringComparer.OrdinalIgnoreCase);

        var ordered = HeatPlans
            .OrderByDescending(h => h.SessionType == SessionType.Race ? h.MainOrder : 0)
            .ThenBy(h => classOrder.TryGetValue(h.ClassId, out var index) ? index : int.MaxValue)
            .ThenBy(h => h.SessionType == SessionType.Race ? h.MainLeg : h.Order)
            .ThenBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        for (var targetIndex = 0; targetIndex < ordered.Count; targetIndex++)
        {
            var plan = ordered[targetIndex];
            var currentIndex = HeatPlans.IndexOf(plan);

            if (currentIndex >= 0 && currentIndex != targetIndex)
                HeatPlans.Move(currentIndex, targetIndex);
        }

        ReorderNumbers();
    }

    private void RefreshTargetHeats()
    {
        if (HeatGrid.SelectedItem is not HeatPlan selected)
        {
            TargetHeatCombo.ItemsSource = null;
            return;
        }

        TargetHeatCombo.ItemsSource = HeatPlans
            .Where(h => !h.IsLocked && h != selected && h.ClassId == selected.ClassId &&
                (selected.SessionType != SessionType.Race || h.MainLeg == selected.MainLeg))
            .OrderBy(h => h.Order)
            .ToList();
        TargetHeatCombo.SelectedIndex = TargetHeatCombo.Items.Count > 0 ? 0 : -1;
    }

    private void HeatUp_Click(object sender, RoutedEventArgs e) => MoveHeat(-1);
    private void HeatDown_Click(object sender, RoutedEventArgs e) => MoveHeat(1);

    private void MoveHeat(int offset)
    {
        if (HeatGrid.SelectedItem is not HeatPlan {IsLocked:false,IsCombinedHeader:false,IsCombinedChild:false} selected)
            return;

        if (selected.SourceSessionId.Length>0 && PreviewSessions.Any(s=>s.Id==selected.SourceSessionId))
        {
            var rows=HeatGrid.Items.Cast<HeatPlan>().Where(h=>!h.IsCombinedHeader && !h.IsCombinedChild).ToList();
            var current=rows.IndexOf(selected);
            var next=current+offset;
            if(current>=0 && next>=0 && next<rows.Count)
                StageRaceMove(selected.SourceSessionId,rows[next].SourceSessionId,offset>0);
            return;
        }
        var index = HeatPlans.IndexOf(selected);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= HeatPlans.Count)
            return;

        if(!CanReorderPreviewHeat(selected,HeatPlans[target]))return;
        HeatPlans.Move(index, target);
        MarkManualDraftOrder();
        ReorderNumbers();
        HeatGrid.SelectedItem = selected;
        HeatGrid.Items.Refresh();
    }

    private void AddHeat_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentMode == BuildMode.Practice) return;
        if (HasLockedPlans) { ShowLockedStructureMessage(); return; }
        var selected = HeatGrid.SelectedItem as HeatPlan;
        var cls = selected is null ? SelectedClasses().FirstOrDefault() : _classes.FirstOrDefault(c => c.Id == selected.ClassId);
        if (cls is null)
            return;

        var plan = new HeatPlan
        {
            Order = HeatPlans.Count + 1,
            ClassId = cls.Id,
            ClassName = cls.Name,
            SessionType = CurrentStage,
            Round = CurrentMode != BuildMode.Mains ? CurrentRound() : 1,
            StartStyle = CurrentMode != BuildMode.Mains ? cls.QualStartStyle : cls.RaceStartStyle,
            QualificationOrder = CurrentMode != BuildMode.Mains ? CurrentQualSort : QualificationOrder.Ranked,
            MainSortOrder = CurrentMode == BuildMode.Mains ? CurrentMainSort : MainSortOrder.QualifyingRank,
            RaceFormat = CurrentStage == SessionType.Seeding ? SeedRules(cls.Id).Format : cls.FormatFor(CurrentStage),
            TargetLaps = CurrentStage == SessionType.Seeding ? SeedRules(cls.Id).TargetLaps : cls.LapsFor(CurrentStage),
            MainOrder = CurrentMode == BuildMode.Mains
                ? HeatPlans.Where(h => h.ClassId == cls.Id && h.SessionType == SessionType.Race)
                    .Select(h => h.MainOrder)
                    .DefaultIfEmpty(0)
                    .Max() + 1
                : 0,
            MainLeg = 1,
            MainRunCount = 1,
            MainCountBest = 1,
            MainCapacity = CurrentMode == BuildMode.Mains ? Math.Clamp(cls.MaxRacersPerMain, 1, 30) : 0,
            BumpInCount = 0
        };

        HeatPlans.Add(plan);
        RenameClassPlans(cls.Id);
        RefreshMainPlanLinks(cls.Id);

        if (CurrentMode == BuildMode.Mains)
            AutoSortMainPlans();
        else
            ReorderNumbers();

        HeatGrid.SelectedItem = plan;
        HeatGrid.Items.Refresh();
    }

    private void RemoveHeat_Click(object sender, RoutedEventArgs e)
    {
        if (HasLockedPlans) { ShowLockedStructureMessage(); return; }
        if (HeatGrid.SelectedItem is not HeatPlan selected)
            return;

        if (selected.Entrants.Count > 0)
        {
            if (!ResolveHeatDrivers(selected)) return;
        }

        var classId = selected.ClassId;
        HeatPlans.Remove(selected);
        RenameClassPlans(classId);
        RefreshMainPlanLinks(classId);

        if (CurrentMode == BuildMode.Mains)
            AutoSortMainPlans();
        else
            ReorderNumbers();

        HeatGrid.Items.Refresh();
        HeatGrid.SelectedItem = HeatPlans.FirstOrDefault();
    }

    private void DriverUp_Click(object sender, RoutedEventArgs e) => MoveDriverOrder(-1);
    private void DriverDown_Click(object sender, RoutedEventArgs e) => MoveDriverOrder(1);

    private void MoveDriverOrder(int offset)
    {
        if (HeatGrid.SelectedItem is not HeatPlan heat ||
            EntrantGrid.SelectedItem is not SessionEntrant entrant)
            return;

        if (heat.IsLocked || _browsingSavedLineups) return;

        var index = heat.Entrants.IndexOf(entrant);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= heat.Entrants.Count)
            return;

        heat.Entrants.Move(index, target);
        Renumber(heat.Entrants);
        EntrantGrid.Items.Refresh();
        EntrantGrid.SelectedItem = entrant;
    }

    private void MoveDriver_Click(object sender, RoutedEventArgs e)
    {
        if (HeatGrid.SelectedItem is not HeatPlan source ||
            EntrantGrid.SelectedItem is not SessionEntrant entrant ||
            TargetHeatCombo.SelectedItem is not HeatPlan target ||
            source.ClassId != target.ClassId)
            return;

        MoveLineupDriver(source,target,entrant);
    }

    public Func<Task<bool>>? SaveRequested { get; set; }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        PrepareSaveBatch();
        if (!HasPendingEdits) return;
        if (BuiltSessions.Any(s => s.SessionType != SessionType.ClassPractice && s.Entrants.Count > 30))
        {
            MessageBox.Show(this,"A race roster is full. Split the field into another heat/main.","Rounds / mains");
            return;
        }
        if (!ConfirmConsecutiveRaceDrivers(out var suggestedOrderApplied))
        {
            BuilderStatusText.Text = suggestedOrderApplied ? "Suggested order applied to preview. Review it and press SAVE CHANGES to confirm." :
                "Consecutive-race conflicts need review. Adjust the lineup, then SAVE again to recheck.";
            return;
        }
        if (SaveRequested is null) { DialogResult = true; return; }
        IsEnabled = false;
        var savedSuccessfully = false;
        try
        {
            if (!await SaveRequested()) return;
            savedSuccessfully = true;
            _stagedLineups.Clear(); _pendingRaceOrder.Clear(); _pendingCombinedRaces.Clear();
            _deletedSessionIds.Clear(); _lineupSnapshot = null;
            RefreshPlaceholderClassChoices();
            InitializeSavedFilters(); ShowSavedLineups();
            BuilderStatusText.Text = "All lineup changes saved.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,"Could not finish saving: " + ex.Message,"Save lineup",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        finally { OrderOnlySave = false; IsEnabled = true; }
        if (savedSuccessfully && CloseAfterSave) DialogResult = true;
    }

    private bool ConfirmConsecutiveRaceDrivers(out bool suggestedOrderApplied)
    {
        suggestedOrderApplied = false;
        // StageCurrentLineup has already supplied a detached preview. Inspect the
        // proposed race order without mutating completed/saved event sessions.
        var sorted = ProposedRaceOrder();
        var conflicts = ConsecutiveRaceDetector.Find(sorted);
        if (conflicts.Count == 0) return true;
        var selectedRound=SavedRoundFilter.SelectedItem as SavedRoundChoice;
        var rounds=sorted.Where(s=>s.SessionType is SessionType.ClassPractice or SessionType.Seeding or SessionType.Qualifying or SessionType.Race)
            .Select(DashboardRoundChoice.From).Distinct()
            .Where(r=>selectedRound is null || selectedRound.Round<0 ||
                (selectedRound.Round>0 && r.Type==selectedRound.Stage && r.Number==selectedRound.Round) ||
                (selectedRound.Round==0 && r.Type==SessionType.Race && (selectedRound.MainLeg is null || selectedRound.MainLeg==r.Number)))
            .ToList();
        var suggestions = rounds.SelectMany(round=>RaceOrderAssistant.Find(sorted,round))
            .Where(s => PhysicalIds(ProposedRaceOrder(SuggestedPositions(sorted,s.Order))).SequenceEqual(PhysicalIds(s.Order)))
            .ToList();
        var applied = false;
        var popup = UpdateAndLineupDialogs.CreateConsecutiveWarning(this, conflicts, sorted, suggestions,
            suggestion =>
            {
                foreach(var pair in SuggestedPositions(sorted,suggestion.Order)) _pendingRaceOrder[pair.Key]=pair.Value;
                ShowSavedLineups();
                SaveButton.IsEnabled=HasPendingEdits;
                applied = true;
            });
        var confirmed=popup.ShowDialog() == true;
        suggestedOrderApplied=applied;
        return confirmed;
    }

    private List<EventSessionDefinition> ProposedRaceOrder(IReadOnlyDictionary<string,int>? overrideOrder = null)
    {
        var proposed = PreviewSessions
            .Select(s=>new EventSessionDefinition
            {
                Id=s.Id,Name=s.Name,ClassId=s.ClassId,ClassName=s.ClassName,Round=s.Round,Heat=s.Heat,
                SessionType=s.SessionType,MainLeg=s.MainLeg,QueueOrder=s.QueueOrder,RaceNumber=s.RaceNumber,
                ProgressStatus=s.ProgressStatus,Entrants=s.Entrants,BumpTargetSessionId=s.BumpTargetSessionId,
                CombinedRaceId=GroupFor(s.Id),
                LineupOrder=overrideOrder is not null && overrideOrder.TryGetValue(s.Id,out var replacement)?replacement:
                    _pendingRaceOrder.TryGetValue(s.Id,out var custom)?custom:s.LineupOrder
            }).ToList();
        if (_stagedLineups.Count>0)
        {
            var classIds=_raceEvent.ClassIds.Concat(proposed.Select(p=>p.ClassId)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            RaceLineupOrder.RebuildRemainingQueue(proposed,classIds);
        }
        else RaceLineupOrder.Apply(proposed);
        return proposed.Where(s=>s.ProgressStatus!=EventSessionStatus.Skipped)
            .OrderBy(s=>s.QueueOrder>0?s.QueueOrder:int.MaxValue).ToList();
    }

    private static IEnumerable<string> PhysicalIds(IEnumerable<EventSessionDefinition> order) =>
        order.GroupBy(s=>string.IsNullOrEmpty(s.CombinedRaceId)?"session:"+s.Id:"combined:"+s.CombinedRaceId,
            StringComparer.OrdinalIgnoreCase).Select(g=>g.Key);

    private static Dictionary<string,int> SuggestedPositions(IReadOnlyList<EventSessionDefinition> before,IReadOnlyList<EventSessionDefinition> after)
    {
        var pending=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach(var group in after.GroupBy(RaceLineupOrder.GroupKey))
        {
            var prior=before.Where(s=>RaceLineupOrder.GroupKey(s)==group.Key).Select(s=>s.Id);
            if(prior.SequenceEqual(group.Select(s=>s.Id)))continue;
            var position=0;
            foreach(var session in group.Where(RaceLineupOrder.Movable))
                pending[session.Id]=++position;
        }
        return pending;
    }

    private SeedingSettings SeedRules(string classId) =>
        !_editingExistingScope && _generatedSeeds.TryGetValue(classId, out var rules) ? rules :
            SeedingResults.RulesFor(PreviewSessions, _classes.First(c => c.Id == classId));

    private List<EventSessionDefinition> BuildCurrentLineup()
    {
        var result = new List<EventSessionDefinition>();
        foreach (var plan in HeatPlans)
        {
            if (plan.IsLocked)
            {
                result.Add(PreviewSessions.Single(s => s.Id == plan.SourceSessionId));
                continue;
            }
            var original = PreviewSessions.FirstOrDefault(s => s.Id == plan.SourceSessionId);
            var seed = plan.SessionType == SessionType.Seeding ? original?.SeedingRules ?? SeedRules(plan.ClassId) : null;
            if (plan.SourceSessionId.Length == 0) plan.SourceSessionId = Guid.NewGuid().ToString("N");
            var entrants = plan.Entrants.Select(CloneEntrant).ToList();
            Renumber(entrants);

            result.Add(new EventSessionDefinition
            {
                Id = plan.SourceSessionId,
                QueueOrder = original?.QueueOrder ?? 0,
                LineupOrder = plan.ManualDraftOrder ? plan.Order : original?.LineupOrder,
                CombinedRaceId = original?.CombinedRaceId ?? "", CombinedRaceOrder = original?.CombinedRaceOrder ?? 0,
                RaceMinutesOverride = original?.RaceMinutesOverride ?? (plan.SessionType == SessionType.ClassPractice
                    ? _practice.GetValueOrDefault(plan.ClassId)?.Minutes ?? 5 : seed?.Minutes),
                MinimumLapSecondsOverride = original?.MinimumLapSecondsOverride,
                RaceNumber = plan.RaceNumber,
                Name = plan.Name,
                ClassId = plan.ClassId,
                ClassName = plan.ClassName,
                SessionType = plan.SessionType,
                QualifyingCountBest = plan.SessionType == SessionType.Qualifying
                    ? original?.QualifyingCountBest ?? _classes.First(c => c.Id == plan.ClassId).QualifyingCountBest : 1,
                SeedingRules = seed,
                StartStyle = plan.StartStyle,
                RaceFormat = plan.RaceFormat,
                TargetLaps = plan.TargetLaps,
                QualificationOrder = plan.QualificationOrder,
                PracticeRanking = plan.PracticeRanking,
                PracticeSourceRound = plan.PracticeSourceRound,
                MainSortOrder = plan.MainSortOrder,
                Round = plan.Round,
                Heat = GetHeatIndex(plan),
                MainCapacity = plan.MainCapacity,
                MainLeg = plan.MainLeg,
                MainRunCount = plan.MainRunCount,
                MainCountBest = plan.MainCountBest,
                BumpInCount = plan.BumpInCount,
                BumpUpCount = plan.BumpUpCount,
                ProgressStatus = original?.ProgressStatus ?? EventSessionStatus.Planned,
                Entrants = entrants
            });
        }

        foreach (var lower in result.Where(s =>
                     s.SessionType == SessionType.Race &&
                     s.ProgressStatus != EventSessionStatus.Completed &&
                     s.BumpUpCount > 0))
        {
            var upper = result
                .Where(s =>
                    s.SessionType == SessionType.Race &&
                    s.ClassId == lower.ClassId &&
                    s.Heat == lower.Heat - 1)
                .OrderBy(s => s.MainLeg)
                .FirstOrDefault();

            lower.BumpTargetSessionId = upper?.Id ?? string.Empty;
        }

        return result;
    }

    private int GetHeatIndex(HeatPlan plan)
    {
        if (plan.SessionType == SessionType.Race)
            return Math.Max(1, plan.MainOrder);

        // Completed heats retain their saved heat numbers and results.
        var inRound = HeatPlans
            .Where(h => h.ClassId == plan.ClassId && h.Round == plan.Round && h.SessionType == plan.SessionType)
            .OrderBy(h => h.Order).ToList();
        var reserved = inRound.Where(h => h.IsLocked)
            .Select(h => PreviewSessions.FirstOrDefault(s => s.Id == h.SourceSessionId)?.Heat ?? 0)
            .Where(n => n > 0).ToHashSet();
        if (plan.IsLocked)
            return PreviewSessions.FirstOrDefault(s => s.Id == plan.SourceSessionId)?.Heat ?? 1;
        var availableNumber = 1;
        foreach (var heat in inRound.Where(h => !h.IsLocked))
        {
            while (reserved.Contains(availableNumber))
                availableNumber++;
            if (ReferenceEquals(heat, plan))
                return availableNumber;
            availableNumber++;
        }
        return availableNumber;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void RenameClassPlans(string classId)
    {
        foreach (var roundGroup in HeatPlans.Where(h => h.ClassId == classId && h.SessionType != SessionType.Race).GroupBy(h => (h.SessionType, h.Round)))
        {
        var qualifying = roundGroup
            .OrderBy(h => h.Order)
            .ToList();

        for (var i = 0; i < qualifying.Count; i++)
        {
            var plan = qualifying[i];
            if (plan.IsLocked) continue;
            var heatNumber = GetHeatIndex(plan);
            plan.Name = qualifying.Count == 1
                ? $"{plan.ClassName} {plan.RoundCode}"
                : $"{plan.ClassName} {plan.RoundCode} Heat {heatNumber}";
            plan.SessionDisplay = $"{plan.RoundCode} • Heat {heatNumber}/{qualifying.Count}";
            if (plan.SessionType == SessionType.ClassPractice)
            {
                plan.Name = $"{plan.ClassName} Practice {plan.Round}";
                plan.SessionDisplay = $"{plan.RoundCode} • Open practice";
            }
        }

        }

        var mains = HeatPlans
            .Where(h => h.ClassId == classId && h.SessionType == SessionType.Race)
            .OrderBy(h => h.MainOrder)
            .ThenBy(h => h.MainLeg)
            .ToList();

        foreach (var plan in mains)
        {
            if (plan.IsLocked) continue;
            var mainLabel = MainLetter(Math.Max(0, plan.MainOrder - 1));

            plan.Name = plan.MainRunCount > 1
                ? $"{plan.ClassName} {mainLabel} Main {plan.MainLeg}"
                : $"{plan.ClassName} {mainLabel} Main";

            plan.SessionDisplay = plan.MainRunCount > 1
                ? $"{mainLabel}-Main {plan.MainLeg}/{plan.MainRunCount}"
                : $"{mainLabel}-Main";
        }
    }

    private void MarkManualDraftOrder()
    {
        foreach(var plan in HeatPlans.Where(h=>!h.IsLocked && !h.IsCombinedHeader && !h.IsCombinedChild))
            plan.ManualDraftOrder=true;
    }

    private void ReorderNumbers()
    {
        for (var i = 0; i < HeatPlans.Count; i++)
            HeatPlans[i].Order = i + 1;

        foreach (var classId in HeatPlans.Select(h => h.ClassId).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            RenameClassPlans(classId);
            RefreshMainPlanLinks(classId);
        }
        RefreshPreviewRaceNumbers();
    }

    private void RefreshPreviewRaceNumbers()
    {
        // Number a detached preview. Cancelling edits must not alter saved races.
        var existing = PreviewSessions.Select(session => new EventSessionDefinition {
            ClassId=session.ClassId, ClassName=session.ClassName, SessionType=session.SessionType,
            Round=session.Round, Heat=session.Heat, MainLeg=session.MainLeg,
            QueueOrder=session.QueueOrder, RaceNumber=session.RaceNumber }).ToList();
        var nextQueue = existing.Select(s=>s.QueueOrder).DefaultIfEmpty(0).Max();
        var previews = HeatPlans.Select(plan => new EventSessionDefinition {
            ClassId=plan.ClassId, ClassName=plan.ClassName, SessionType=plan.SessionType,
            Round=plan.Round, Heat=GetHeatIndex(plan), MainLeg=plan.MainLeg,
            QueueOrder=nextQueue+plan.Order,LineupOrder=plan.ManualDraftOrder?plan.Order:null,
            RaceNumber=PreviewSessions.FirstOrDefault(s=>s.Id==plan.SourceSessionId)?.RaceNumber ?? 0 }).ToList();
        RaceSchedule.AssignRaceNumbers(existing.Concat(previews));
        for (var i=0;i<HeatPlans.Count;i++) HeatPlans[i].RaceNumber=previews[i].RaceNumber;
        RefreshLineupOverview();
    }

    private static string MainLetter(int index)
    {
        if (index is >= 0 and < 26)
            return ((char)('A' + index)).ToString();
        return (index + 1).ToString();
    }

    private static SessionEntrant CloneEntrant(SessionEntrant source) => new()
    {
        CarNumber = source.CarNumber,
        DriverId = source.DriverId,
        DriverName = source.DriverName,
        Nickname = source.Nickname,
        TransponderId = source.TransponderId,
        SeedingPosition = source.SeedingPosition,
        SeedRank = source.SeedRank
    };

    private static void Renumber(IList<SessionEntrant> entrants)
    {
        for (var i = 0; i < entrants.Count; i++)
            entrants[i].CarNumber = i + 1;
    }
}
