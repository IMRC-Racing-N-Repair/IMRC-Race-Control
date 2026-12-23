using System.Windows;
using System.Windows.Controls;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Dialogs;

public partial class SettingsDialog
{
    public PreRaceSettings PreRace { get; private set; } = new();

    private void LoadPreRace(PreRaceSettings settings)
    {
        PreLead.Text = PreRaceSettings.Clock(settings.LeadSeconds);
        PreBetween.Text = PreRaceSettings.Clock(settings.BetweenHeatSeconds);
        PreCount.Text = settings.CountdownSeconds.ToString();
        PreAfter.IsChecked = settings.AfterAutoLoad;
        PreStart.IsChecked = settings.StartAtZero;
        foreach (var cue in settings.Cues.OrderByDescending(c => c.Seconds)) AddRow(cue);
    }

    private void AddPreCue(object sender, RoutedEventArgs e) => AddRow(new(60,""));

    private void AddRow(PreRaceCue cue)
    {
        var row = new DockPanel { Margin = new Thickness(0,2,0,2) };
        var enabled = new CheckBox { IsChecked = cue.Enabled, VerticalAlignment = VerticalAlignment.Center,
            Width = 30, ToolTip = "Include this announcement" };
        var time = new TextBox { Width = 78, Text = PreRaceSettings.Clock(cue.Seconds), ToolTip = "Minutes:seconds before start" };
        var remove = new Button { Content = "×", ToolTip = "Remove announcement", Padding = new Thickness(7,2,7,2) };
        remove.Click += (_,_) => PreRows.Children.Remove(row);
        DockPanel.SetDock(remove,Dock.Right);
        var text = new TextBox { Text = cue.Message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6,0,4,0) };
        var test = new Button { Content = "TEST", ToolTip = "Hear this call with a sample race and drivers",
            Padding = new Thickness(7,2,7,2) };
        test.Click += (_,_) =>
        {
            if (PreRaceSettings.TryTime(time.Text,out var seconds) && !string.IsNullOrWhiteSpace(text.Text))
                PreviewRaceTime(Core.PreRaceSequence.Expand(text.Text,seconds,"Stock heat one","Alex, Jordan, Sam","Position 1, Alex. Position 2, Jordan. Position 3, Sam"));
            else MessageBox.Show(this,"Enter the time and announcement to test this call.");
        };
        DockPanel.SetDock(test,Dock.Right);
        row.Tag = (enabled,time,text);
        row.Children.Add(enabled);
        row.Children.Add(time);
        row.Children.Add(remove);
        row.Children.Add(test);
        row.Children.Add(text);
        PreRows.Children.Add(row);
        if (cue.Message.Length == 0) { text.Focus(); text.BringIntoView(); }
    }

    private bool ReadPreRace()
    {
        bool Invalid(string error)
        {
            DirectorTab.IsSelected = true;
            PreRows.BringIntoView();
            MessageBox.Show(this,error,"Pre-race announcements");
            return false;
        }
        if (!PreRaceSettings.TryTime(PreLead.Text,out var lead) || !PreRaceSettings.TryTime(PreBetween.Text,out var between))
            return Invalid("Enter durations in minutes:seconds, from 00:01 to 1440:00.");
        if (!int.TryParse(PreCount.Text,out var count))
            return Invalid("Enter the final count as a whole number of seconds.");
        var cues = new List<PreRaceCue>();
        foreach (DockPanel row in PreRows.Children)
        {
            var (enabled,time,text) = ((CheckBox,TextBox,TextBox))row.Tag;
            if (!PreRaceSettings.TryTime(time.Text,out var seconds))
                return Invalid($"Enter a time from 00:01 to 1440:00 for “{text.Text}”.");
            cues.Add(new(seconds,text.Text.Trim(),enabled.IsChecked == true));
        }
        PreRace = new() { LeadSeconds = lead, BetweenHeatSeconds = between, CountdownSeconds = count,
            AfterAutoLoad = PreAfter.IsChecked == true, StartAtZero = PreStart.IsChecked == true, Cues = cues };
        if (PreRace.Error() is string error) return Invalid(error);
        if (PreRace.AfterAutoLoad && !AutoAdvanceRaceEnabled)
            return Invalid("Enable the between-race countdown above or turn off the custom sequence between races.");
        return true;
    }
}
