using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Dialogs;

public partial class ClassEditorDialog : Window
{
    public string PrintColor => (ClassColorCombo.SelectedItem as ClassPrintColor)?.Hex ?? ClassPrintColors.Choices[0].Hex;
    public string ClassName => ClassNameText.Text.Trim();
    public RaceFormat RaceFormat { get; private set; } = global::IMRCRaceControl.Models.RaceFormat.Timed;
    public int QualifyingCountBest { get; private set; } = 1;
    public SeedingSettings Seeding { get; private set; } = new();
    public RaceFormat MainRaceFormat { get; private set; }
    public double MainRaceMinutes { get; private set; }
    public int MainTargetLaps { get; private set; }
    public double RaceMinutes { get; private set; }
    public int TargetLaps { get; private set; }
    public double MinimumLapSeconds { get; private set; }
    public int RacersPerHeat { get; private set; }
    public int RacersPerMain { get; private set; }
    public ObservableCollection<MainRuleDefinition> MainRules { get; } = [];

    public StartStyle QualStartStyle => StartStyleExtensions.FromDisplay(SelectedText(QualStyleCombo));
    public StartStyle RaceStartStyle => StartStyleExtensions.FromDisplay(SelectedText(RaceStyleCombo));

    public ClassEditorDialog(ClassDefinition? cls = null)
    {
        InitializeComponent();
        DataContext = this;
        ClassColorCombo.ItemsSource = ClassPrintColors.Choices;
        ClassColorCombo.SelectedItem = ClassPrintColors.Choices.First(c => c.Hex == ClassPrintColors.Safe(cls?.PrintColor));

        if (cls is null)
        {
            DialogTitleText.Text = Localization.UiLanguage.T("CREATE CLASS");
            SelectComboByText(RaceFormatCombo, global::IMRCRaceControl.Models.RaceFormat.Timed.ToDisplay());
            SelectComboByText(QualStyleCombo, StartStyle.IndividualCrossing.ToDisplay());
            SelectComboByText(RaceStyleCombo, StartStyle.Tone.ToDisplay());

            MainRules.Add(new MainRuleDefinition
            {
                Order = 1,
                MaxRacers = 19,
                BumpInsFromLower = 0,
                RunCount = 1,
                CountBest = 1
            });
        }
        else
        {
            DialogTitleText.Text = $"EDIT CLASS • {cls.Name}";
            ClassNameText.Text = cls.Name;
            RaceMinutesText.Text = cls.RaceMinutes.ToString("0.###");
            TargetLapsText.Text = cls.TargetLaps.ToString();
            MinimumLapText.Text = cls.MinimumLapSeconds.ToString("0.###");
            RacersPerHeatText.Text = cls.MaxRacersPerHeat.ToString();
            RacersPerMainText.Text = cls.MaxRacersPerMain.ToString();

            SelectComboByText(RaceFormatCombo, cls.RaceFormat.ToDisplay());
            SelectComboByText(QualStyleCombo, cls.QualStartStyle.ToDisplay());
            SelectComboByText(RaceStyleCombo, cls.RaceStartStyle.ToDisplay());

            foreach (var rule in (cls.MainRules ?? [])
                         .OrderBy(r => r.Order)
                         .Take(26))
            {
                MainRules.Add(rule.Clone());
            }

            if (MainRules.Count == 0)
            {
                MainRules.Add(new MainRuleDefinition
                {
                    Order = 1,
                    MaxRacers = cls.MaxRacersPerMain,
                    BumpInsFromLower = 0,
                    RunCount = 1,
                    CountBest = 1
                });
            }
        }

        CombineQualifiers.IsChecked = cls?.QualifyingCountBest > 1;
        QualCount.Text = Math.Max(2,cls?.QualifyingCountBest ?? 2).ToString();
        Seeding = cls?.Seeding ?? new();
        SeedEnabled.IsChecked = Seeding.Enabled;
        SeedDefault.IsChecked = Seeding.DefaultForQ1;
        SeedFormat.SelectedIndex = (int)Seeding.Format;
        SeedRanking.ItemsSource = Enum.GetValues<SeedMetric>().Select(SeedingSettings.Label).ToList();
        SeedAverageLaps.Text = Seeding.AverageLaps.ToString();
        SeedRanking.SelectedIndex = (int)Seeding.Metric;
        SeedMinutes.Text = Seeding.Minutes.ToString("0.###");
        SeedLaps.Text = Seeding.TargetLaps.ToString();
        SeedCapacity.Text = Seeding.Capacity.ToString();
        SeedRounds.Text = Seeding.Rounds.ToString();
        SeedBest.Text = Seeding.CountBest.ToString();
        SelectComboByText(MainRaceFormatCombo, (cls?.FormatFor(SessionType.Race) ?? global::IMRCRaceControl.Models.RaceFormat.Timed).ToDisplay());
        MainMinutesText.Text = (cls?.MinutesFor(SessionType.Race) ?? 5).ToString("0.###");
        MainLapsText.Text = (cls?.LapsFor(SessionType.Race) ?? 50).ToString();
        RenumberMainRules();
        UpdateRaceFormatVisibility();

        Loaded += (_, _) => ClassNameText.Focus();
    }

    private void SeedRanking_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var metric = (SeedMetric)SeedRanking.SelectedIndex;
        SeedAveragePanel.Visibility = metric == SeedMetric.AverageBest ? Visibility.Visible : Visibility.Collapsed;
        SeedRankHelp.Text = metric switch
        {
            SeedMetric.Average3 or SeedMetric.Average5 or SeedMetric.AverageBest =>
                "Average the fastest laps in one run. They can be separated by slower laps.",
            SeedMetric.AverageAll => "Average every valid lap in the run, including slower laps.",
            SeedMetric.FastestLap => "Use the quickest single valid lap.",
            SeedMetric.LapsTime => "Most laps wins. Lower elapsed time breaks ties.",
            _ => "Use the quickest continuous sequence of laps in one run, ranked by total time."
        };
    }

    private void RaceFormatCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateRaceFormatVisibility();

    private void UpdateRaceFormatVisibility()
    {
        if (TimedLengthPanel is null || LapLengthPanel is null || MainMinutesPanel is null || MainLapsPanel is null) return;
        SeedTimePanel.Visibility = SeedFormat.SelectedIndex == 1 ? Visibility.Collapsed : Visibility.Visible;
        SeedLapPanel.Visibility = SeedFormat.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        var qualLaps = SelectedText(RaceFormatCombo) == global::IMRCRaceControl.Models.RaceFormat.Laps.ToDisplay();
        var mainLaps = SelectedText(MainRaceFormatCombo) == global::IMRCRaceControl.Models.RaceFormat.Laps.ToDisplay();
        TimedLengthPanel.Visibility = qualLaps ? Visibility.Collapsed : Visibility.Visible;
        LapLengthPanel.Visibility = qualLaps ? Visibility.Visible : Visibility.Collapsed;
        MainMinutesPanel.Visibility = mainLaps ? Visibility.Collapsed : Visibility.Visible;
        MainLapsPanel.Visibility = mainLaps ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddMainRule_Click(object sender, RoutedEventArgs e)
    {
        if (MainRules.Count >= 26)
        {
            MessageBox.Show(this, "A maximum of 26 mains (A–Z) can be configured.",
                "Main rules", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var size = int.TryParse(RacersPerMainText.Text, out var parsed)
            ? Math.Clamp(parsed, 1, 30)
            : 19;

        MainRules.Add(new MainRuleDefinition
        {
            Order = MainRules.Count + 1,
            MaxRacers = size,
            BumpInsFromLower = 0,
            RunCount = 1,
            CountBest = 1
        });

        RenumberMainRules();
        MainRulesGrid.Items.Refresh();
        MainRulesGrid.SelectedIndex = MainRules.Count - 1;
    }

    private void RemoveMainRule_Click(object sender, RoutedEventArgs e)
    {
        if (MainRules.Count <= 1)
        {
            MessageBox.Show(this, "At least A Main must remain in the class.",
                "Main rules", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        MainRules.RemoveAt(MainRules.Count - 1);
        RenumberMainRules();
        MainRulesGrid.Items.Refresh();
    }

    private void ApplyMainSize_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(RacersPerMainText.Text, out var size) || size is < 1 or > 30)
        {
            MessageBox.Show(this, "Default racers per main must be from 1 to 30.",
                "Main rules", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        foreach (var rule in MainRules)
            rule.MaxRacers = size;

        MainRulesGrid.Items.Refresh();
    }

    private void RenumberMainRules()
    {
        for (var i = 0; i < MainRules.Count; i++)
        {
            MainRules[i].Order = i + 1;
            MainRules[i].RunCount = Math.Clamp(MainRules[i].RunCount, 1, 10);
            MainRules[i].CountBest = Math.Clamp(
                MainRules[i].CountBest,
                1,
                MainRules[i].RunCount);
        }

        if (MainRules.Count > 0)
            MainRules[^1].BumpInsFromLower = 0;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ClassName))
        {
            MessageBox.Show(this, "Enter a class name.", "Class", MessageBoxButton.OK, MessageBoxImage.Information);
            ClassNameText.Focus();
            return;
        }

        RaceFormat = string.Equals(
            SelectedText(RaceFormatCombo),
            global::IMRCRaceControl.Models.RaceFormat.Laps.ToDisplay(),
            StringComparison.OrdinalIgnoreCase)
            ? global::IMRCRaceControl.Models.RaceFormat.Laps
            : global::IMRCRaceControl.Models.RaceFormat.Timed;

        MainRaceFormat = SelectedText(MainRaceFormatCombo) == global::IMRCRaceControl.Models.RaceFormat.Laps.ToDisplay()
            ? global::IMRCRaceControl.Models.RaceFormat.Laps : global::IMRCRaceControl.Models.RaceFormat.Timed;

        if (!double.TryParse(RaceMinutesText.Text, out var minutes) || minutes <= 0)
        {
            if (RaceFormat == global::IMRCRaceControl.Models.RaceFormat.Timed)
            {
                MessageBox.Show(this, "Timed race length must be greater than zero minutes.",
                    "Class", MessageBoxButton.OK, MessageBoxImage.Information);
                RaceMinutesText.Focus();
                return;
            }

            minutes = 5;
        }

        if (!int.TryParse(TargetLapsText.Text, out var targetLaps) || targetLaps is < 1 or > 10000)
        {
            if (RaceFormat == global::IMRCRaceControl.Models.RaceFormat.Laps)
            {
                MessageBox.Show(this, "Target laps must be from 1 to 10,000.",
                    "Class", MessageBoxButton.OK, MessageBoxImage.Information);
                TargetLapsText.Focus();
                return;
            }

            targetLaps = 50;
        }

        if (!double.TryParse(MinimumLapText.Text, out var minLap) || minLap < 0)
        {
            MessageBox.Show(this, "Minimum lap must be zero or greater.",
                "Class", MessageBoxButton.OK, MessageBoxImage.Information);
            MinimumLapText.Focus();
            return;
        }

        if (!int.TryParse(RacersPerHeatText.Text, out var heat) || heat is < 1 or > 30)
        {
            MessageBox.Show(this, "Racers per qualifying heat must be from 1 to 30.",
                "Class", MessageBoxButton.OK, MessageBoxImage.Information);
            RacersPerHeatText.Focus();
            return;
        }

        if (!int.TryParse(RacersPerMainText.Text, out var main) || main is < 1 or > 30)
        {
            MessageBox.Show(this, "Default racers per main must be from 1 to 30.",
                "Class", MessageBoxButton.OK, MessageBoxImage.Information);
            RacersPerMainText.Focus();
            return;
        }

        if (MainRules.Count == 0)
        {
            MessageBox.Show(this, "At least A Main must be configured.",
                "Class", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        RenumberMainRules();

        foreach (var rule in MainRules)
        {
            if (rule.MaxRacers is < 1 or > 30)
            {
                MessageBox.Show(this, $"{rule.MainName} maximum racers must be from 1 to 30.",
                    "Main rules", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (rule.BumpInsFromLower < 0 || rule.BumpInsFromLower >= rule.MaxRacers)
            {
                MessageBox.Show(this,
                    $"{rule.MainName} bump-ins must be from 0 to {Math.Max(0, rule.MaxRacers - 1)}.",
                    "Main rules", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (rule.RunCount is < 1 or > 10)
            {
                MessageBox.Show(this, $"{rule.MainName} runs must be from 1 to 10.",
                    "Main rules", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (rule.CountBest < 1 || rule.CountBest > rule.RunCount)
            {
                MessageBox.Show(this,
                    $"{rule.MainName} COUNT BEST must be from 1 to its RUNS value ({rule.RunCount}).",
                    "Main rules", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
        }

        // No lower main exists beneath the final configured rule.
        MainRules[^1].BumpInsFromLower = 0;

        var mainTimed = MainRaceFormat == global::IMRCRaceControl.Models.RaceFormat.Timed;
        var validMinutes = double.TryParse(MainMinutesText.Text, out var mainMinutes) && double.IsFinite(mainMinutes) && mainMinutes > 0 && mainMinutes <= 1440;
        var validLaps = int.TryParse(MainLapsText.Text, out var mainLaps) && mainLaps >= 1 && mainLaps <= 10000;
        if ((mainTimed && !validMinutes) || (!mainTimed && !validLaps))
        { MessageBox.Show(this, "Enter valid mains minutes (up to 1440) or target laps (1–10000)."); return; }
        int count = 1;
        if (CombineQualifiers.IsChecked == true && (!int.TryParse(QualCount.Text,out count) || count is < 2 or > 99))
        {
            MessageBox.Show(this,"Choose 2–99 qualifying rounds to combine.");
            return;
        }
        QualifyingCountBest = count;
        Seeding = Seeding with { Enabled = SeedEnabled.IsChecked == true };
        if (Seeding.Enabled)
        {
            var metric = (SeedMetric)SeedRanking.SelectedIndex;
            var timed = SeedFormat.SelectedIndex == 0;
            if (!int.TryParse(SeedRounds.Text, out var rounds) || rounds is < 1 or > 99 ||
                !int.TryParse(SeedBest.Text, out var best) || best < 1 || best > rounds ||
                !int.TryParse(SeedCapacity.Text, out var capacity) || capacity is < 1 or > 30)
            {
                MessageBox.Show(this, "Choose 1–99 seeding rounds, count at least one and no more than the total, and enter 1–30 drivers per heat.");
                return;
            }
            int averageLaps = Seeding.AverageLaps;
            if (metric == SeedMetric.AverageBest &&
                (!int.TryParse(SeedAverageLaps.Text,out averageLaps) || averageLaps is < 2 or > 10000))
            {
                MessageBox.Show(this,"Choose 2–10000 fastest laps to average.");
                return;
            }
            var min = SeedingSettings.RequiredLaps(metric,averageLaps);
            var timeOk = double.TryParse(SeedMinutes.Text, out var duration) && duration is > 0 and <= 1440;
            var lapsOk = int.TryParse(SeedLaps.Text, out var laps) && laps >= min && laps <= 10000;
            if (timed ? !timeOk : !lapsOk)
            {
                MessageBox.Show(this, timed ? "Enter a positive seeding duration up to 1440 minutes." : $"Enter {min}–10000 laps for the selected ranking method.");
                return;
            }
            Seeding = Seeding with { Format = (RaceFormat)SeedFormat.SelectedIndex, Metric = metric, AverageLaps = averageLaps,
                Minutes = timeOk ? duration : Seeding.Minutes, TargetLaps = lapsOk ? laps : Seeding.TargetLaps,
                Capacity = capacity, Rounds = rounds, CountBest = best, DefaultForQ1 = SeedDefault.IsChecked == true };
        }
        MainRaceMinutes = validMinutes ? mainMinutes : 5;
        MainTargetLaps = validLaps ? mainLaps : 50;
        RaceMinutes = minutes;
        TargetLaps = targetLaps;
        MinimumLapSeconds = minLap;
        RacersPerHeat = heat;
        RacersPerMain = main;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private static string SelectedText(ComboBox combo)
    {
        if (combo.SelectedItem is ComboBoxItem item)
            return item.Content?.ToString() ?? string.Empty;
        return combo.SelectedItem?.ToString() ?? combo.Text;
    }

    private static void SelectComboByText(ComboBox combo, string text)
    {
        foreach (var item in combo.Items)
        {
            if (item is ComboBoxItem cbi &&
                string.Equals(cbi.Content?.ToString(), text, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = cbi;
                return;
            }
        }
    }
}
