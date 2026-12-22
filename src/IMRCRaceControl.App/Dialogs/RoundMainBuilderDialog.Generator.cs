using System.Windows;
using System.Windows.Controls;
using IMRCRaceControl.Models;
using IMRCRaceControl.Core;
namespace IMRCRaceControl.Dialogs;
public partial class RoundMainBuilderDialog
{
    private sealed record GeneratorSort(object Value, string Label);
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
        List<ClassDefinition> Scope()
        {
            var choice = cls.SelectedItem as ClassChoice;
            return _classes.Where(c => BuilderClassIds().Contains(c.Id) &&
                (choice is null || choice.AllClasses || c.Id == choice.ClassId) &&
                (mode.SelectedValue is not BuildMode.Seeding || c.Seeding.Enabled)).ToList();
        }
        int NextRound()
        {
            var ids = Scope().Select(c => c.Id).ToHashSet();
            var stage = Stage((BuildMode)mode.SelectedValue);
            if (stage == SessionType.Seeding)
            {
                // Catch up a class added after other classes already have S1.
                return Scope().Where(c => BuildEntrants(c.Id).Count > 0).Select(c => new { Class = c, Next = PreviewSessions
                    .Where(s => s.SessionType == stage && s.ClassId == c.Id)
                    .Select(s => s.Round).DefaultIfEmpty(0).Max()+1 })
                    .Where(x => x.Next <= x.Class.Seeding.Rounds).Select(x => x.Next).DefaultIfEmpty(100).Min();
            }
            return PreviewSessions.Where(s => s.SessionType == stage && ids.Contains(s.ClassId))
                .Select(s => s.Round).DefaultIfEmpty(0).Max()+1;
        }
        bool HasScores(ClassDefinition c) => c.Seeding.Enabled && SeedingResults.Rank(PreviewSessions,c.Id,c.Seeding).Count > 0;
        void UpdateMode()
        {
            var next = NextRound();
            if (mode.SelectedValue is BuildMode.Mains)
            {
                round.Text = "Mains";
                sort.ItemsSource = Enum.GetValues<MainSortOrder>().Select(v => new GeneratorSort(v,v.ToDisplay())).ToList();
                sort.SelectedValue = MainSortOrder.OverallRoundResults;
                return;
            }
            round.Text = next > 99 ? "—" : next.ToString();
            var seeding = mode.SelectedValue is BuildMode.Seeding;
            var scope = Scope();
            var scored = !seeding && next == 1 ? scope.Where(HasScores).ToList() : [];
            var options = Enum.GetValues<QualificationOrder>()
                .Where(v => v != QualificationOrder.SeedingResults || scored.Count > 0)
                .Where(v => !seeding || v is QualificationOrder.Random or QualificationOrder.Manual or QualificationOrder.Ranked)
                .Select(v => new GeneratorSort(v,v == QualificationOrder.PreviousRound ? "Previous Round Results" : v.ToDisplay())).ToList();
            var useDefaults = scored.Any(c => c.Seeding.DefaultForQ1);
            var mixed = useDefaults && scored.Any(c => !c.Seeding.DefaultForQ1);
            if (mixed) options.Insert(0,new GeneratorSort("default","Class defaults"));
            sort.ItemsSource = options;
            sort.SelectedValue = mixed ? "default" : useDefaults ? QualificationOrder.SeedingResults :
                seeding ? QualificationOrder.Random : QualificationOrderExtensions.DefaultForRound(next);
        }
        mode.SelectionChanged += (_, _) => UpdateMode();
        cls.SelectionChanged += (_, _) => UpdateMode();
        Field(0,"Build",mode); Field(1,"Class",cls); Field(2,"Round #",round); Field(3,"Sort",sort); panel.Children.Add(grid);
        panel.Children.Add(new TextBlock { Margin = new Thickness(0,10,0,0), TextWrapping = TextWrapping.Wrap,
            Text = "Seeding rounds include enabled classes only. Seeding Results opens a Q1 review for each scored class. Classes without scores use Random." });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,18,0,0) };
        var cancel = new Button { Content = "CANCEL", IsCancel = true };
        var generate = new Button { Content = "GENERATE", IsDefault = true, Padding = new Thickness(22,8,22,8) };
        generate.SetResourceReference(BackgroundProperty,"AccentBrush"); generate.Foreground = System.Windows.Media.Brushes.White;
        generate.Click += (_, _) => {
            if (cls.SelectedItem is null || _raceEvent.ClassIds.Count == 0) { MessageBox.Show(window,"Add a class to the event before generating a round."); return; }
            if (NextRound() > 99 && mode.SelectedValue is BuildMode.QualifyingRound) { MessageBox.Show(window,"The maximum qualifying round is 99."); return; }
            if (mode.SelectedValue is BuildMode.Seeding && NextRound() > 99)
            {
                MessageBox.Show(window,"No seeding round is available. Check class registration, Enable seeding and the number of rounds.");
                return;
            }
            _reviewedSeeds.Clear();
            if (sort.SelectedValue is QualificationOrder.SeedingResults or "default")
            {
                foreach (var c in Scope().Where(HasScores))
                    if ((sort.SelectedValue is not "default" || c.Seeding.DefaultForQ1) && !ReviewSeeds(window,c)) return;
            }
            window.DialogResult = true;
        };
        buttons.Children.Add(cancel); buttons.Children.Add(generate); panel.Children.Add(buttons); window.Content = panel; UpdateMode();
        if (window.ShowDialog() != true) return;
        _loadingOptions = true;
        try
        {
            ModeCombo.SelectedValue = mode.SelectedValue;
            ClassCombo.SelectedItem = cls.SelectedItem;
            ConfigureSortOptions(CurrentMode); SortCombo.SelectedValue = sort.SelectedValue is "default" ? QualificationOrder.SeedingResults : sort.SelectedValue;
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
