using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using IMRCRaceControl.Core;
using IMRCRaceControl.Localization;

namespace IMRCRaceControl;

public partial class MainWindow
{
    public ObservableCollection<InactiveDriverRow> InactiveDrivers { get; } = new();

    private void RefreshSelectedDriverArea()
    {
        if (DriverAreaTabs.SelectedItem == InactiveDriversTab)
        {
            if (string.IsNullOrWhiteSpace(InactiveDriverCutoffText.Text))
                InactiveDriverCutoffText.Text = UsDateText.Format(DateTime.Today.AddMonths(-6));
            RefreshInactiveDrivers();
        }
        else RefreshDriverRatings();
    }

    private void InactiveDriverPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out var months))
        {
            InactiveDriverCutoffText.Text = UsDateText.Format(DateTime.Today.AddMonths(-months));
            RefreshInactiveDrivers();
        }
    }

    private void RunInactiveDriverReport_Click(object sender, RoutedEventArgs e) => RefreshInactiveDrivers();

    private void InactiveDriverCutoff_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        RefreshInactiveDrivers();
    }

    private void RefreshInactiveDrivers()
    {
        var today = DateTime.Today;
        InactiveDrivers.Clear();
        if (!UsDateText.TryParse(InactiveDriverCutoffText.Text, out var cutoff) ||
            cutoff is null || cutoff.Value.Date > today)
        {
            InactiveDriverSummaryText.Text = UiLanguage.T("Enter a valid cutoff date on or before today (MM/DD/YYYY).");
            return;
        }

        InactiveDriverCutoffText.Text = UsDateText.Format(cutoff);
        foreach (var row in DriverInactivityReport.Find(Drivers, Events, cutoff.Value, today))
            InactiveDrivers.Add(row);
        InactiveDriverSummaryText.Text = string.Format(
            UiLanguage.T("{0} inactive driver(s) • Last raced before {1} • All saved tracks"),
            InactiveDrivers.Count, UsDateText.Format(cutoff));
    }
}
