using System.Windows;
using IMRCRaceControl.Dialogs;
using IMRCRaceControl.Models;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private ClassDefinition? ShowClassEditor(ClassDefinition? existing = null, Window? owner = null,
        IReadOnlyList<ClassDefinition>? stagedNewClasses = null)
    {
        while (true)
        {
            var dialog = new ClassEditorDialog(existing) { Owner = owner ?? this };
            if (dialog.ShowDialog() != true)
                return null;

            var duplicate = CurrentTrackClasses().Concat(stagedNewClasses ?? []).Any(c => c != existing &&
                string.Equals(c.Name, dialog.ClassName, StringComparison.OrdinalIgnoreCase));
            if (duplicate)
            {
                MessageBox.Show(owner ?? this, $"A class named '{dialog.ClassName}' already exists.",
                    "Class", MessageBoxButton.OK, MessageBoxImage.Information);
                continue;
            }

            var item = existing ?? new ClassDefinition { TrackId = _settings.Track.Id };
            item.Name = dialog.ClassName;
            item.PrintColor = dialog.PrintColor;
            var qualifyingRuleChanged = item.QualifyingCountBest != dialog.QualifyingCountBest;
            item.QualifyingCountBest = dialog.QualifyingCountBest;
            item.Seeding = dialog.Seeding;
            item.RaceFormat = dialog.RaceFormat;
            item.MainRaceFormat = dialog.MainRaceFormat;
            item.MainRaceMinutes = dialog.MainRaceMinutes;
            item.MainTargetLaps = dialog.MainTargetLaps;
            item.RaceMinutes = dialog.RaceMinutes;
            item.TargetLaps = dialog.TargetLaps;
            item.MinimumLapSeconds = dialog.MinimumLapSeconds;
            item.MaxRacersPerHeat = dialog.RacersPerHeat;
            item.MaxRacersPerMain = dialog.RacersPerMain;
            item.MainRules = dialog.MainRules.Select(r => r.Clone()).ToList();
            item.CallGridPositions = dialog.CallGridPositions;
            item.CallStaggeredNames = dialog.CallStaggeredNames;
            item.StaggerSeconds = dialog.StaggerSeconds;
            item.QualStartStyle = dialog.QualStartStyle;
            item.RaceStartStyle = dialog.RaceStartStyle;

            // A class created within an event dialog is staged until that dialog is confirmed.
            if (stagedNewClasses is not null && existing is null) return item;
            if (existing is null)
                Classes.Add(item);

            foreach (var ev in CurrentTrackEvents())
            {
                foreach (var session in ev.Sessions.Where(s => s.ClassId == item.Id))
                {
                    if (qualifyingRuleChanged && ev.Status == EventStatus.Active && session.SessionType == SessionType.Qualifying)
                        session.QualifyingCountBest = item.QualifyingCountBest;
                    if (session.ProgressStatus != EventSessionStatus.Planned) continue;
                    session.ClassName = item.Name;
                    if (session.SessionType == SessionType.ClassPractice) continue;
                    if (session.SessionType != SessionType.Seeding || session.SeedingRules == null)
                    {
                        session.RaceFormat = item.FormatFor(session.SessionType);
                        session.TargetLaps = item.LapsFor(session.SessionType);
                    }
                    session.StartStyle = session.SessionType is SessionType.Seeding or SessionType.Qualifying
                        ? item.QualStartStyle
                        : item.RaceStartStyle;
                }
            }

            if (qualifyingRuleChanged && _activeEvent?.Status == EventStatus.Active)
            {
                RecalculateEventRankings();
                RefreshEventRankings();
                RefreshRoundProjection();
            }
            ClassGrid.Items.Refresh();
            RaceClassCombo.Items.Refresh();
            RefreshAssignmentRows();
            RefreshEventClassChoices();
            UpdateClassDetail(item);
            return item;
        }
    }

    private ClassDefinition? CreateStagedEventClass(Window owner, IReadOnlyList<ClassDefinition> staged) =>
        ShowClassEditor(owner: owner, stagedNewClasses: staged);

    private DriverProfile? ShowDriverEditor(DriverProfile? existing = null)
    {
        var dialog = new DriverEditorDialog(existing, _settings) { Owner = this };
        if (dialog.ShowDialog() != true)
            return null;

        var driver = existing ?? new DriverProfile();
        driver.FirstName = dialog.FirstName;
        driver.LastName = dialog.LastName;
        driver.Nickname = dialog.Nickname;
        driver.PhoneticName = dialog.PhoneticName;
        driver.SyncLegacyName();

        if (existing is null)
            Drivers.Add(driver);

        foreach (var ev in Events)
        {
            foreach (var entrant in ev.Sessions.SelectMany(s => s.Entrants).Where(e => e.DriverId == driver.Id))
            {
                entrant.DriverName = driver.FullName;
                entrant.Nickname = driver.Nickname;
            }
        }

        DriverGrid.Items.Refresh();
        UpdateDriverProfileDetail(driver);
        RefreshEventDriverChoices(driver.Id);
        return driver;
    }

    private void UpdateClassDetail(ClassDefinition? selected)
    {
        if (selected is null)
        {
            ClassDetailNameText.Text = Localization.UiLanguage.T("Select a class");
            ClassDetailMinutesText.Text = "—";
            ClassDetailMinLapText.Text = "—";
            ClassDetailHeatText.Text = "—";
            ClassDetailQualText.Text = "—";
            ClassDetailRaceText.Text = "—";
            return;
        }

        ClassDetailNameText.Text = selected.Name;
        ClassDetailMinutesText.Text = selected.RaceLengthDisplay;
        ClassDetailMinLapText.Text = $"{selected.MinimumLapSeconds:0.###} seconds";
        ClassDetailHeatText.Text = $"{selected.MaxRacersPerHeat} / heat • {selected.MaxRacersPerMain} default / main";
        ClassDetailQualText.Text = selected.QualStartStyle.ToDisplay();
        ClassDetailRaceText.Text = $"{selected.RaceStartStyle.ToDisplay()}\n{selected.MainRuleSummary}";
    }

    private void UpdateDriverProfileDetail(DriverProfile? driver)
    {
        if (driver is null)
        {
            DriverProfileUuidText.Text = "";
            DriverProfileTitleText.Text = Localization.UiLanguage.T("Select a driver");
            DriverProfileFirstNameText.Text = "—";
            DriverProfileLastNameText.Text = "—";
            DriverProfileNicknameText.Text = "—";
            return;
        }

        DriverProfileUuidText.Text = driver.Uuid;
        DriverProfileTitleText.Text = driver.DisplayName;
        DriverProfileFirstNameText.Text = string.IsNullOrWhiteSpace(driver.FirstName) ? "—" : driver.FirstName;
        DriverProfileLastNameText.Text = string.IsNullOrWhiteSpace(driver.LastName) ? "—" : driver.LastName;
        DriverProfileNicknameText.Text = string.IsNullOrWhiteSpace(driver.Nickname) ? "—" : driver.Nickname;
    }
}
