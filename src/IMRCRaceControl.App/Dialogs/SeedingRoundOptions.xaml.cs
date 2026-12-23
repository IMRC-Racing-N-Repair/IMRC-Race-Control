using System.Windows;
using System.Windows.Controls;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Dialogs;

public partial class SeedingRoundOptions : UserControl
{
    private readonly SeedingSettings Seeding;
    public bool Included => SeedEnabled.IsChecked == true;

    public SeedingRoundOptions(ClassDefinition cls, SeedingSettings rules, bool include, bool continuing)
    {
        InitializeComponent();
        Seeding = rules;
        SeedEnabled.Content = cls.Name;
        SeedEnabled.IsChecked = include;
        // All rounds of a class share one scoring method for overall results.
        if (continuing) SettingsPanel.IsEnabled = false;
        SeedFormat.SelectedIndex = (int)Seeding.Format;
        SeedRanking.ItemsSource = Enum.GetValues<SeedMetric>().Select(SeedingSettings.Label).ToList();
        SeedAverageLaps.Text = Seeding.AverageLaps.ToString();
        SeedRanking.SelectedIndex = (int)Seeding.Metric;
        SeedMinutes.Text = Seeding.Minutes.ToString("0.###");
        SeedLaps.Text = Seeding.TargetLaps.ToString();
        SeedCapacity.Text = Seeding.Capacity.ToString();
        SeedRounds.Text = Seeding.Rounds.ToString();
        SeedBest.Text = Seeding.CountBest.ToString();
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

    private void RaceFormatCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SeedTimePanel.Visibility = SeedFormat.SelectedIndex == 1 ? Visibility.Collapsed : Visibility.Visible;
        SeedLapPanel.Visibility = SeedFormat.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    public SeedingSettings? ReadSettings()
    {
        var metric = (SeedMetric)SeedRanking.SelectedIndex;
        var timed = SeedFormat.SelectedIndex == 0;
        if (!int.TryParse(SeedRounds.Text, out var rounds) || rounds is < 1 or > 99 ||
            !int.TryParse(SeedBest.Text, out var best) || best < 1 || best > rounds ||
            !int.TryParse(SeedCapacity.Text, out var capacity) || capacity is < 1 or > 30)
        {
            MessageBox.Show(Window.GetWindow(this), "Choose 1–99 seeding rounds, count at least one and no more than the total, and enter 1–30 drivers per heat.");
            return null;
        }
        int averageLaps = Seeding.AverageLaps;
        if (metric == SeedMetric.AverageBest &&
            (!int.TryParse(SeedAverageLaps.Text,out averageLaps) || averageLaps is < 2 or > 10000))
        {
            MessageBox.Show(Window.GetWindow(this),"Choose 2–10000 fastest laps to average.");
            return null;
        }
        var min = SeedingSettings.RequiredLaps(metric,averageLaps);
        var timeOk = double.TryParse(SeedMinutes.Text, out var duration) && duration is > 0 and <= 1440;
        var lapsOk = int.TryParse(SeedLaps.Text, out var laps) && laps >= min && laps <= 10000;
        if (timed ? !timeOk : !lapsOk)
        {
            MessageBox.Show(Window.GetWindow(this), timed ? "Enter a positive seeding duration up to 1440 minutes." : $"Enter {min}–10000 laps for the selected ranking method.");
            return null;
        }
        return Seeding with { Enabled = true, Format = (RaceFormat)SeedFormat.SelectedIndex, Metric = metric, AverageLaps = averageLaps,
            Minutes = timeOk ? duration : Seeding.Minutes, TargetLaps = lapsOk ? laps : Seeding.TargetLaps,
            Capacity = capacity, Rounds = rounds, CountBest = best };
    }
}
