using System.Windows;
using System.Windows.Controls;
using IMRCRaceControl.Models;
using IMRCRaceControl.Core;
namespace IMRCRaceControl.Dialogs;
public partial class RoundMainBuilderDialog
{
    private sealed record GeneratorSort(object Value, string Label);
    private readonly Dictionary<string, SeedingSettings> _generatedSeeds = new();
    private Dictionary<string, QualificationOrder> _roundOrders = new();

    private sealed record PracticeSetup(double Minutes, SeedingSettings? Ranking);
    private Dictionary<string, PracticeSetup> _practice = new();
    private Dictionary<string, int> _practiceSources = new();

    private void OpenCompactGenerator()
    {
        var window = new Window { Owner = this, Title = "Generate Round / Mains", Width = 780,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "NEW ROUND / MAINS", FontSize = 22, FontWeight = FontWeights.Bold, Margin = new Thickness(0,0,0,16) });
        var grid = new Grid();
        foreach (var width in new[] { 170d, 220d, 75d, 245d }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        var mode = new ComboBox { ItemsSource = ModeCombo.ItemsSource, DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = BuildMode.QualifyingRound };
        var cls = new ComboBox { ItemsSource = ClassCombo.ItemsSource, DisplayMemberPath = "Label", SelectedIndex = 0 };
        var round = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4,8,0,0) };
        var sort = new ComboBox { DisplayMemberPath = "Label", SelectedValuePath = "Value" };
        void Field(int column, string label, UIElement control)
        {
            var field = new StackPanel { Margin = new Thickness(0,0,10,0) };
            field.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0,0,0,4) }); field.Children.Add(control);
            Grid.SetColumn(field,column); grid.Children.Add(field);
        }
        var details = new StackPanel();
        var hint = new TextBlock { Margin = new Thickness(0,10,0,0), TextWrapping = TextWrapping.Wrap };
        var practiceRows = new Dictionary<ClassDefinition, (CheckBox Include, TextBox Minutes, ComboBox Metric, TextBox Laps)>();
        var seedClasses = new Dictionary<ClassDefinition, CheckBox>();
        var choices = new Dictionary<ClassDefinition, (ComboBox Sort, TextBox Laps)>();
        var sessions = PreviewSessions;
        List<ClassDefinition> Scope()
        {
            var choice = cls.SelectedItem as ClassChoice;
            return _classes.Where(c => BuilderClassIds().Contains(c.Id) &&
                (choice is null || choice.AllClasses || c.Id == choice.ClassId) && BuildEntrants(c.Id).Count > 0).ToList();
        }
        int NextRound()
        {
            var ids = Scope().Select(c => c.Id).ToHashSet();
            var stage = Stage((BuildMode)mode.SelectedValue);
            if (stage == SessionType.Seeding)
            {
                return Scope().Select(c => SeedingResults.NextRound(sessions, c))
                    .Where(n => n.HasValue).Select(n => n.GetValueOrDefault()).DefaultIfEmpty(100).Min();
            }
            if (stage == SessionType.Qualifying && ids.Any(id => !sessions.Any(s =>
                s.ClassId == id && s.SessionType == SessionType.Qualifying))) return 1;
            return sessions.Where(s => s.SessionType == stage && ids.Contains(s.ClassId))
                .Select(s => s.Round).DefaultIfEmpty(0).Max()+1;
        }
        void UpdateMode()
        {
            practiceRows.Clear();
            seedClasses.Clear();
            choices.Clear();
            details.Children.Clear();
            hint.Text = "";
            sort.IsEnabled = true;
            var next = NextRound();
            if (mode.SelectedValue is BuildMode.Mains)
            {
                round.Text = "Mains";
                sort.ItemsSource = Enum.GetValues<MainSortOrder>().Select(v => new GeneratorSort(v,v.ToDisplay())).ToList();
                sort.SelectedValue = MainSortOrder.OverallRoundResults;
                return;
            }
            round.Text = next > 99 ? "—" : next.ToString();
            if (mode.SelectedValue is BuildMode.Practice)
            {
                sort.IsEnabled = false;
                sort.ItemsSource = new[] { new GeneratorSort(QualificationOrder.Manual, "Open • entire class") };
                sort.SelectedIndex = 0;
                hint.Text = "Check the classes to run. None records laps for controlled practice. Ranked sessions can set the starting order for seeding or qualifying.";
                var metrics = Enum.GetValues<SeedMetric>().Select(m => new GeneratorSort(m, SeedingSettings.Label(m))).ToList();
                metrics.Insert(0, new GeneratorSort("none", "None – controlled practice"));
                foreach (var c in Scope())
                {
                    var previous = sessions.Where(s => s.ClassId == c.Id && s.SessionType == SessionType.ClassPractice).MaxBy(s => s.Round);
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,10,0,0) };
                    var include = new CheckBox { IsChecked = true, Width = 220, VerticalAlignment = VerticalAlignment.Center,
                        Content = new TextBlock { Text = $"{c.Name} ({BuildEntrants(c.Id).Count})", Width = 180, TextWrapping = TextWrapping.Wrap } };
                    row.Children.Add(include);
                    StackPanel Input(string caption, Control control, int width)
                    {
                        var field = new StackPanel { Width = width, Margin = new Thickness(0,0,8,0) };
                        field.Children.Add(new TextBlock { Text = caption });
                        field.Children.Add(control);
                        include.Unchecked += (_, _) => field.IsEnabled = false;
                        include.Checked += (_, _) => field.IsEnabled = true;
                        row.Children.Add(field);
                        return field;
                    }
                    var minutes = new TextBox { Text = (previous?.RaceMinutesOverride ?? 5).ToString("0.###") };
                    var metric = new ComboBox { ItemsSource = metrics, SelectedValuePath = "Value", DisplayMemberPath = "Label", SelectedIndex = 0 };
                    var laps = new TextBox { Text = "5" };
                    Input("Minutes", minutes, 85);
                    Input("Ranked by", metric, 265);
                    var custom = Input("Best laps", laps, 80);
                    custom.Visibility = Visibility.Collapsed;
                    metric.SelectionChanged += (_, _) => custom.Visibility = metric.SelectedValue is SeedMetric.AverageBest ? Visibility.Visible : Visibility.Collapsed;
                    practiceRows.Add(c, (include, minutes, metric, laps));
                    details.Children.Add(row);
                }
                return;
            }
            var seeding = mode.SelectedValue is BuildMode.Seeding;
            var scope = Scope();
            var options = Enum.GetValues<QualificationOrder>()
                .Where(v => v is not (QualificationOrder.SeedingResults or QualificationOrder.PracticeResults))
                .Where(v => !seeding && next > 1 || v is QualificationOrder.Random or QualificationOrder.Manual or QualificationOrder.Ranked)
                .Select(v => new GeneratorSort(v, v switch
                {
                    QualificationOrder.PreviousRound => "Previous Round Results",
                    QualificationOrder.Ranked => "Ranked (manual seeds)",
                    _ => v.ToDisplay()
                })).ToList();
            sort.ItemsSource = options;
            sort.SelectedValue = seeding ? QualificationOrder.Random : QualificationOrderExtensions.DefaultForRound(next);
            if (seeding)
            {
                hint.Text = next > 99 ? "No seeding rounds available. Check registration and Enable seeding in Class Settings." :
                    "Choose classes for this round. Sort sets the starting order. Set the format and ranking in Class Settings.";
                foreach (var c in scope.Where(c => SeedingResults.NextRound(sessions, c) == next))
                {
                    var rules = SeedingResults.RulesFor(sessions, c);
                    var length = rules.Format == RaceFormat.Timed ? $"{rules.Minutes:0.###} min" : $"{rules.TargetLaps} laps";
                    var include = new CheckBox { IsChecked = true, Margin = new Thickness(0,10,0,0),
                        Content = new TextBlock { TextWrapping = TextWrapping.Wrap,
                            Text = $"{c.Name} • {length} • {rules.RankingLabel()} • Best {rules.CountBest} of {rules.Rounds}" } };
                    seedClasses.Add(c, include);
                    details.Children.Add(include);
                }
                scope = seedClasses.Keys.ToList();
            }
            var q1 = !seeding && next == 1;
            if (q1) scope.RemoveAll(c => sessions.Any(s => s.ClassId == c.Id && s.SessionType == SessionType.Qualifying));
            foreach (var c in scope)
            {
                var drivers = BuildEntrants(c.Id);
                var rules = SeedingResults.RulesFor(sessions, c);
                var available = q1 && SeedingResults.HasScoresForRoster(sessions, c, drivers);
                var sources = SeedingResults.PracticeSources(sessions, c.Id, drivers).ToList();
                if (sources.Count == 0 && !available && !(q1 && drivers.Any(d => d.SeedRank > 0))) continue;
                var items = q1 ? new List<GeneratorSort>(options) : new List<GeneratorSort> { new("default", "Use sort above") };
                foreach (var source in sources)
                    items.Add(new GeneratorSort(source, $"Practice {source.RoundLabel} • {source.PracticeRanking!.RankingLabel()}"));
                if (available)
                {
                    items.Insert(0, new GeneratorSort(QualificationOrder.SeedingResults, $"Seeding results • {rules.RankingLabel()}"));
                    foreach (var metric in Enum.GetValues<SeedMetric>().Where(m => m != rules.Metric))
                        items.Add(new GeneratorSort(metric, $"Recalculate • {SeedingSettings.Label(metric)}"));
                }
                var row = new DockPanel { Margin = new Thickness(0,10,0,0) };
                row.Children.Add(new TextBlock { Text = c.Name, Width = 230, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                var choice = new ComboBox { ItemsSource = items, DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedIndex = q1 ? -1 : 0 };
                var laps = new TextBox { Text = rules.AverageLaps.ToString(), Width = 75, ToolTip = "Number of fastest laps to average", Visibility = Visibility.Collapsed };
                choice.SelectionChanged += (_, _) => laps.Visibility = choice.SelectedValue is SeedMetric.AverageBest ? Visibility.Visible : Visibility.Collapsed;
                DockPanel.SetDock(laps, Dock.Right);
                row.Children.Add(laps);
                row.Children.Add(choice);
                if (seeding)
                {
                    seedClasses[c].Checked += (_, _) => row.IsEnabled = true;
                    seedClasses[c].Unchecked += (_, _) => row.IsEnabled = false;
                }
                choices.Add(c, (choice, laps));
                details.Children.Add(row);
            }
            if (!q1 && choices.Count > 0)
                hint.Text += " Choose a completed practice below to override Sort for that class.";
            if (q1 && choices.Count > 0)
            {
                sort.IsEnabled = choices.Count < scope.Count;
                if (!sort.IsEnabled)
                {
                    sort.ItemsSource = new[] { new GeneratorSort(QualificationOrder.Random, "Choose by class below") };
                    sort.SelectedIndex = 0;
                }
                hint.Text = "Choose a Q1 sort for each class below. Recalculating affects Q1 only. " +
                    (sort.IsEnabled ? "Sort above applies to the other classes." : "Review the seed order after Generate.");
            }
        }
        mode.SelectionChanged += (_, _) => UpdateMode();
        cls.SelectionChanged += (_, _) => UpdateMode();
        Field(0,"Build",mode); Field(1,"Class",cls); Field(2,"Round #",round); Field(3,"Sort",sort); panel.Children.Add(grid);
        panel.Children.Add(hint);
        panel.Children.Add(new ScrollViewer { Content = details, MaxHeight = Math.Max(140, Math.Min(420, SystemParameters.WorkArea.Height - 340)),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,18,0,0) };
        var cancel = new Button { Content = "CANCEL", IsCancel = true };
        var generate = new Button { Content = "GENERATE", IsDefault = true, Padding = new Thickness(22,8,22,8) };
        generate.SetResourceReference(BackgroundProperty,"AccentBrush"); generate.Foreground = System.Windows.Media.Brushes.White;
        generate.Click += (_, _) => {
            if (cls.SelectedItem is null || _raceEvent.ClassIds.Count == 0) { MessageBox.Show(window,"Add a class to the event before generating a round."); return; }
            if (NextRound() > 99 && mode.SelectedValue is BuildMode.QualifyingRound) { MessageBox.Show(window,"The maximum qualifying round is 99."); return; }
            if (mode.SelectedValue is BuildMode.Seeding && NextRound() > 99)
            {
                MessageBox.Show(window,"No seeding round is available. Check registration, Enable seeding and the round count in Class Settings.");
                return;
            }
            var practice = new Dictionary<string, PracticeSetup>();
            if (mode.SelectedValue is BuildMode.Practice && (!practiceRows.Values.Any(row => row.Include.IsChecked == true) || NextRound() > 99))
            {
                MessageBox.Show(window, "Check at least one registered class. Practice supports up to 99 rounds.");
                return;
            }
            foreach (var (c, row) in practiceRows.Where(p => p.Value.Include.IsChecked == true))
            {
                var input = row.Minutes;
                if (!double.TryParse(input.Text, out var minutes) || !(minutes >= 0.01 && minutes <= 1440))
                {
                    MessageBox.Show(window, $"Enter 0.01–1440 practice minutes for {c.Name}.");
                    input.Focus();
                    return;
                }
                SeedingSettings? ranking = null;
                if (row.Metric.SelectedValue is SeedMetric metric)
                {
                    var count = 5;
                    if (metric == SeedMetric.AverageBest && (!int.TryParse(row.Laps.Text, out count) || count is < 2 or > 10000))
                    {
                        MessageBox.Show(window, $"Choose 2–10000 fastest laps for {c.Name}.");
                        row.Laps.Focus();
                        return;
                    }
                    ranking = new SeedingSettings { Enabled = true, Metric = metric, AverageLaps = count, Rounds = 1, Minutes = minutes };
                }
                practice.Add(c.Id, new PracticeSetup(minutes, ranking));
            }
            var settings = seedClasses.Where(pair => pair.Value.IsChecked == true)
                .ToDictionary(pair => pair.Key.Id, pair => SeedingResults.RulesFor(sessions, pair.Key));
            if (mode.SelectedValue is BuildMode.Seeding && settings.Count == 0)
            {
                MessageBox.Show(window, "Select at least one class for seeding.");
                return;
            }
            foreach (var (c, choice) in choices)
                if (choice.Sort.SelectedIndex < 0)
                {
                    MessageBox.Show(window, $"Choose the Q1 sort for {c.Name}.");
                    choice.Sort.Focus();
                    return;
                }
            if (Scope().Count == 0 && mode.SelectedValue is BuildMode.QualifyingRound)
            {
                MessageBox.Show(window, "Register drivers before generating qualifying heats.");
                return;
            }
            _reviewedSeeds.Clear();
            var orders = new Dictionary<string, QualificationOrder>();
            var sources = new Dictionary<string, int>();
            foreach (var (c, choice) in choices)
            {
                if (choice.Sort.SelectedValue is "default" || mode.SelectedValue is BuildMode.Seeding && !settings.ContainsKey(c.Id)) continue;
                if (choice.Sort.SelectedValue is EventSessionDefinition source)
                {
                    var target = (mode.SelectedValue is BuildMode.Seeding ? "S" : "Q") + NextRound();
                    if (!ReviewSeeds(window, c, practice: source, target: target)) return;
                    if (_reviewedSeeds.ContainsKey(c.Id))
                    {
                        orders[c.Id] = QualificationOrder.PracticeResults;
                        sources[c.Id] = source.Round;
                    }
                    else orders[c.Id] = QualificationOrder.Random;
                    continue;
                }
                if (choice.Sort.SelectedValue is QualificationOrder order && order != QualificationOrder.SeedingResults)
                {
                    orders[c.Id] = order;
                    continue;
                }
                var rules = SeedingResults.RulesFor(sessions, c);
                if (choice.Sort.SelectedValue is SeedMetric metric)
                {
                    var count = rules.AverageLaps;
                    if (metric == SeedMetric.AverageBest && (!int.TryParse(choice.Laps.Text, out count) || count is < 2 or > 10000))
                    {
                        MessageBox.Show(window, $"Choose 2–10000 fastest laps for {c.Name}.");
                        return;
                    }
                    rules = rules with { Metric = metric, AverageLaps = count };
                }
                if (!ReviewSeeds(window, c, ranking: rules)) return;
                orders[c.Id] = _reviewedSeeds.ContainsKey(c.Id) ? QualificationOrder.SeedingResults : QualificationOrder.Random;
            }
            if (mode.SelectedValue is BuildMode.QualifyingRound && NextRound() == 1)
                foreach (var c in Scope().Where(c => !sessions.Any(s => s.ClassId == c.Id && s.SessionType == SessionType.Qualifying)))
                    orders.TryAdd(c.Id, sort.SelectedValue is QualificationOrder fallback ? fallback : QualificationOrder.Random);
            _practice = practice;
            _practiceSources = sources;
            _roundOrders = orders;
            _generatedSeeds.Clear();
            foreach (var (id, rules) in settings) _generatedSeeds.Add(id, rules);
            window.DialogResult = true;
        };
        buttons.Children.Add(cancel); buttons.Children.Add(generate); panel.Children.Add(buttons); window.Content = panel; UpdateMode();
        if (window.ShowDialog() != true) return;
        _loadingOptions = true;
        try
        {
            ModeCombo.SelectedValue = mode.SelectedValue;
            ClassCombo.SelectedItem = cls.SelectedItem;
            ConfigureSortOptions(CurrentMode); SortCombo.SelectedValue = sort.SelectedValue ?? QualificationOrder.Random;
            RoundText.Text = NextRound().ToString();
        }
        finally { _loadingOptions = false; }
        _overviewEditing = true; _browsingSavedLineups = false; _editingExistingScope = false; _lineupSnapshot = null;
        ClassCombo.IsEnabled = ModeCombo.IsEnabled = SortPanel.IsEnabled = true;
        BuildOptionsPanel.Visibility = Visibility.Collapsed; GenerateButton.Visibility = Visibility.Collapsed;
        SaveButton.Content = "SAVE CHANGES";
        UpdateModeSpecificControls(); GenerateFromRoster(force: true); RememberLineup();
        if (HeatPlans.Count > 0) BuilderStatusText.Text = $"Generated {HeatPlans.Count} race(s). Review the lineup below and click SAVE CHANGES when finished.";
    }
}
