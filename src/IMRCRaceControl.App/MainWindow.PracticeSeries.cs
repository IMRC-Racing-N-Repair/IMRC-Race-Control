using IMRCRaceControl.Core;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using IMRCRaceControl.Models;
using IMRCRaceControl.Services;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private readonly PracticeHistoryService _practiceHistoryService = new();
    private readonly Dictionary<(string Driver,string Tag),TransponderPracticeUse> _practiceTransponderDates = new();

    private void RememberPracticeTransponder(TransponderPracticeUse use)
    {
        var key=(use.DriverId,use.TransponderId);
        if(!_practiceTransponderDates.TryGetValue(key,out var old) || use.Date>old.Date)
            _practiceTransponderDates[key]=use;
    }
    private readonly DispatcherTimer _practiceTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(500)
    };

    private bool _practiceActive;
    private bool _practiceTimerBusy;
    private RaceSeriesDefinition? _activeSeries;

    public ObservableCollection<PracticeCardViewModel> PracticeCards { get; } = new();
    public ObservableCollection<PracticeCardViewModel> VisiblePracticeCards { get; } = new();
    public ObservableCollection<PracticeHistoryRow> PracticeHistory { get; } = new();
    public ObservableCollection<PracticeHistoryLapRow> PracticeHistoryLaps { get; } = new();

    public ObservableCollection<RaceSeriesDefinition> SeriesDefinitions { get; } = new();
    public ObservableCollection<SeriesEventChoice> SeriesEventChoices { get; } = new();
    public ObservableCollection<SeriesClassChoice> SeriesClassChoices { get; } = new();
    public ObservableCollection<SeriesStandingRow> SeriesStandings { get; } = new();

    private void InitializePracticeSeriesInfrastructure()
    {
        _practiceTimer.Tick += PracticeTimer_Tick;
    }

    private async Task InitializePracticeDatabaseAsync()
    {
        try
        {
            await _practiceHistoryService.InitializeAsync();
            foreach(var use in await Task.Run(_practiceHistoryService.LoadTransponderUsageDatesAsync))
                RememberPracticeTransponder(use);
            RefreshRentalContext();
        }
        catch (Exception ex)
        {
            FooterStatusText.Text = $"Practice database warning: {ex.Message}";
        }
    }

    private void ApplyPracticeStatPreferences()
    {
        foreach (var card in PracticeCards)
            card.SetVisibleStats(_settings.PracticeVisibleStats);
    }

    private const int MaximumVisiblePracticeCards = 36;

    private void ApplyPracticeLayoutPreferences()
    {
        RefreshVisiblePracticeCards();
    }

    private void RefreshVisiblePracticeCards()
    {
        var desired = PracticeCards
            .Take(MaximumVisiblePracticeCards)
            .ToList();

        // Avoid rebuilding the card visuals when the visible set has not changed.
        var same =
            VisiblePracticeCards.Count == desired.Count &&
            VisiblePracticeCards.Select(c => c.StintId)
                .SequenceEqual(desired.Select(c => c.StintId), StringComparer.OrdinalIgnoreCase);

        if (!same)
        {
            VisiblePracticeCards.Clear();
            foreach (var card in desired)
                VisiblePracticeCards.Add(card);
        }

        var visibleCount = Math.Min(PracticeCards.Count, MaximumVisiblePracticeCards);
        PracticeGridColumns = Math.Clamp(_settings.PracticeCardsPerRow, 4, 6);
        PracticeGridRows = Math.Max(
            1,
            (int)Math.Ceiling(Math.Max(1, visibleCount) / (double)Math.Max(1, PracticeGridColumns)));

        if (PracticeLayoutStatusText is not null)
        {
            PracticeLayoutStatusText.Text =
                PracticeCards.Count > MaximumVisiblePracticeCards
                    ? $"Showing {MaximumVisiblePracticeCards} of {PracticeCards.Count} active racers • {PracticeGridColumns} per row"
                    : $"{PracticeCards.Count} active racer{(PracticeCards.Count == 1 ? string.Empty : "s")} • {PracticeGridColumns} per row • {PracticeGridRows} row{(PracticeGridRows == 1 ? string.Empty : "s")}";
        }
    }

    // -----------------------------------------------------------------
    // Practice
    // -----------------------------------------------------------------

    private async void PracticeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_practiceActive)
        {
            await StopPracticeAsync();
            return;
        }

        if (_resultAutoSaveInProgress)
        {
            FooterStatusText.Text = "Wait for the completed race result to finish saving before enabling Practice.";
            return;
        }

        if (_raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired)
        {
            MessageBox.Show(this,
                "End, false-start, or restart the current race before enabling Practice.",
                "Practice",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        _lapSpeech.Stop();
        CancelPreRace();
        CancelRaceDirectorCountdown();
        _practiceRentalAssignments.Clear();
        _practiceActive = true;
        // Open practice replaces held finished results immediately.
        ReleaseFinishedSpectatorFrame();
        PracticeToggleButton.Content = "STOP PRACTICE";
        PracticeToggleButton.SetResourceReference(Control.BackgroundProperty, "AccentDarkBrush");
        PracticeToggleButton.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        PracticeManualDriverCombo.IsEnabled = true;
        PracticeManualPassButton.IsEnabled = true;
        PracticeStatusText.Text = "PRACTICE ACTIVE • race sessions locked";
        HeaderRaceStateText.Text = "PRACTICE";
        HeaderMessageText.Text = "Practice active • waiting for transponder crossings.";
        ApplyPracticeLayoutPreferences();
        _practiceTimer.Start();

        UpdateRaceDashboardAvailability();
        _spectatorDashboardWindow?.RefreshHeader();
        FooterStatusText.Text = "Practice started. Driver cards appear on their first crossing.";
    }

    private void EndPracticeTimingAndShowNextRace()
    {
        // Stop receiving practice laps before storage or loading another race.
        // Read the lineup now: it may have been edited during practice.
        _practiceActive = false;
        _lapSpeech.Stop();
        _practiceTimer.Stop();
        ReleaseFinishedSpectatorFrame();
        var next = _activeEvent?.Status == EventStatus.Active
            ? RaceSchedule.NextAfterPractice(GetQueueSessions()) : null;
        if (next is not null)
            LoadSessionIntoRaceControl(next);
        // Loading prepares timing and the roster without navigating or starting.
        // With no unfinished races, retain the existing operator selection.
        RefreshCompactNextRaceLabel();
        _spectatorDashboardWindow?.RefreshHeader();
    }

    private async Task StopPracticeAsync()
    {
        PracticeToggleButton.IsEnabled = false;
        try
        {
            EndPracticeTimingAndShowNextRace();
            foreach (var card in PracticeCards.ToList())
                await FinalizePracticeCardAsync(card, DateTimeOffset.Now);

            PracticeToggleButton.Content = "START PRACTICE";
            PracticeToggleButton.SetResourceReference(Control.BackgroundProperty, "GoodBrush");
            PracticeToggleButton.Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(16, 19, 24));
            PracticeManualDriverCombo.IsEnabled = false;
            PracticeManualPassButton.IsEnabled = false;
            PracticeStatusText.Text = "Practice is off";

            UpdateRaceDashboardAvailability();
            HeaderRaceStateText.Text = _activeEvent is null ? "NO EVENT" : "READY";
            HeaderMessageText.Text = _activeEvent is null
                ? "Create an event and build a race-day schedule."
                : $"Event ready: {_activeEvent.Name}";

            await RefreshPracticeHistoryAsync();
            FooterStatusText.Text = "Practice stopped. Active practice stints were saved locally.";
        }
        finally
        {
            PracticeToggleButton.IsEnabled = true;
        }
    }

    private void PracticeManualPass_Click(object sender, RoutedEventArgs e)
    {
        if (!_practiceActive)
            return;

        if (PracticeManualDriverCombo.SelectedItem is not DriverProfile driver)
        {
            FooterStatusText.Text = "Select a driver for manual practice simulation.";
            return;
        }

        var assignment = _driverAssignments.FirstOrDefault(a => a.DriverId == driver.Id);
        RegisterPracticeCrossing(
            driver,
            SplitTransponders(assignment?.TransponderId).FirstOrDefault() ?? "MANUAL",
            "Manual Practice",
            DateTimeOffset.Now,
            Classes.FirstOrDefault(c => c.Id == assignment?.ClassId));
    }

    private void RegisterPracticeTransponder(string transponderId, string source, DateTimeOffset timestamp)
    {
        if (!_practiceActive || string.IsNullOrWhiteSpace(transponderId))
            return;

        var normalized = transponderId.Trim();
        if (_practiceCardBeingAssigned is { } pending &&
            string.Equals(pending.TransponderId, normalized, StringComparison.OrdinalIgnoreCase) &&
            pending.DriverId == PracticeTracker.UnknownId(normalized))
        {
            RegisterPracticeCrossing(null, normalized, source, timestamp);
            return;
        }

        var eventAssignment = PracticeEventAssignments.FirstOrDefault(a => HasPracticeTag(a.TransponderId, normalized));
        var assignment = _driverAssignments.FirstOrDefault(a => HasPracticeTag(a.TransponderId, normalized));
        var driverId = eventAssignment?.DriverId ?? assignment?.DriverId;
        var classId = eventAssignment?.ClassId ?? assignment?.ClassId;
        if (_practiceRentalAssignments.TryGetValue(normalized, out var rental))
            (driverId, classId) = rental;
        var driver = Drivers.FirstOrDefault(d => d.Id == driverId);
        RegisterPracticeCrossing(driver, normalized, source, timestamp, Classes.FirstOrDefault(c => c.Id == classId));
    }

    private void RegisterPracticeCrossing(
        DriverProfile? driver, string transponderId, string source, DateTimeOffset timestamp, ClassDefinition? cls = null)
    {
        if (!_practiceActive) return;
        var crossing = PracticeTracker.Record(PracticeCards, driver, transponderId, source, timestamp, cls?.Name, cls?.Id, cls?.PrintColor);
        var card = crossing.Card;
        card.IdleLapMultiplier = _settings.PracticeIdleLapMultiplier;
        if (crossing.Created || crossing.LapAdded) card.IsLastPassing = true;
        if (crossing.Created)
        {
            card.TrackId=_settings.Track.Id;
            try { card.PracticeDate=OnlineSnapshotBuilder.PracticeDate(_settings.Track,card.StartedAt); }
            catch (TimeZoneNotFoundException) { card.PracticeDate=card.StartedAt.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture); }
            catch (InvalidTimeZoneException) { card.PracticeDate=card.StartedAt.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture); }
            card.SetVisibleStats(_settings.PracticeVisibleStats);
            RefreshVisiblePracticeCards();
        }
        if (crossing.DriverResolved && driver is not null) AnnounceCheckInName(driver.SpokenName);
        if (crossing.LapAdded && _settings.PracticeLapCalloutsEnabled)
            AnnounceLapTime(card.Laps[^1].LapTime);
        FooterStatusText.Text = crossing.Created
            ? $"{card.DriverName} • Transponder {transponderId} entered Practice."
            : $"{card.DriverName} • Practice Lap {card.LapCount} • {card.LastLapDisplay}";
    }

    private async void PracticeTimer_Tick(object? sender, EventArgs e)
    {
        if (!_practiceActive || _practiceTimerBusy)
            return;

        _practiceTimerBusy = true;
        try
        {
            var now = DateTimeOffset.Now;
            foreach (var card in PracticeCards)
            {
                card.IsLastPassing = now - card.LastCrossingAt < PassingHighlightDuration;
                card.IdleLapMultiplier = _settings.PracticeIdleLapMultiplier;
                card.SetVisibleStats(_settings.PracticeVisibleStats);
            }

            var inactive = PracticeCards
                .Where(card => !card.IsSaving && card != _practiceCardBeingAssigned && now - card.LastCrossingAt >= card.InactivityTimeout)
                .ToList();

            foreach (var card in inactive)
                await FinalizePracticeCardAsync(card, now);
        }
        finally
        {
            _practiceTimerBusy = false;
        }
    }

    private async Task FinalizePracticeCardAsync(PracticeCardViewModel card, DateTimeOffset endedAt)
    {
        if (card.IsSaving || card == _practiceCardBeingAssigned)
            return;

        card.IsSaving = true;
        try
        {
            await _practiceHistoryService.SaveStintAsync(card, endedAt);
            if(card.LapCount>0 && !string.IsNullOrWhiteSpace(card.TransponderId))
            {
                var date=DateTime.TryParseExact(card.PracticeDate,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var practiceDate)
                    ? practiceDate : card.StartedAt.Date;
                RememberPracticeTransponder(new(card.DriverId,card.TransponderId,date));
            }
        }
        catch (Exception ex)
        {
            FooterStatusText.Text = $"Practice save warning: {ex.Message}";
            card.IsSaving = false;
            return;
        }

        PracticeCards.Remove(card);
        RefreshVisiblePracticeCards();
    }

    private async Task FinalizeAllPracticeOnCloseAsync()
    {
        _practiceTimer.Stop();
        _practiceActive = false;

        foreach (var card in PracticeCards.ToList())
            await FinalizePracticeCardAsync(card, DateTimeOffset.Now);
    }

    private async void PracticeViewTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != PracticeViewTabs || !IsLoaded)
            return;

        if (PracticeViewTabs.SelectedIndex == 1)
            await RefreshPracticeHistoryAsync();
    }

    private int _practiceHistorySearchVersion;
    private async void PracticeHistorySearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        var version = ++_practiceHistorySearchVersion;
        await Task.Delay(250);
        if (version == _practiceHistorySearchVersion) await RefreshPracticeHistoryAsync();
    }

    private async Task RefreshPracticeHistoryAsync()
    {
        try
        {
            var version = ++_practiceHistorySearchVersion;
            var rows = await _practiceHistoryService.LoadRecentStintsAsync(search: PracticeHistorySearch?.Text);
            if (version != _practiceHistorySearchVersion) return;

            PracticeHistory.Clear();
            foreach (var row in rows)
                PracticeHistory.Add(row);

            PracticeHistoryLaps.Clear();
            PracticeHistoryLapTitle.Text = PracticeHistory.Count == 0
                ? "NO MATCHING PRACTICE SESSIONS"
                : "SELECT A PRACTICE STINT";
        }
        catch (Exception ex)
        {
            FooterStatusText.Text = $"Practice history warning: {ex.Message}";
        }
    }

    private async void PracticeHistoryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PracticeHistoryGrid.SelectedItem is not PracticeHistoryRow selected)
            return;

        try
        {
            var laps = await _practiceHistoryService.LoadLapsAsync(selected.StintId);
            if (PracticeHistoryGrid.SelectedItem != selected) return;
            PracticeHistoryLaps.Clear();
            foreach (var lap in laps)
                PracticeHistoryLaps.Add(lap);

            PracticeHistoryLapTitle.Text =
                $"{selected.DriverName.ToUpperInvariant()} • {selected.ClassName} • {selected.DateDisplay} • {selected.LapCount} LAPS";
        }
        catch (Exception ex)
        {
            FooterStatusText.Text = $"Practice lap history warning: {ex.Message}";
        }
    }

    // -----------------------------------------------------------------
    // Series
    // -----------------------------------------------------------------

}
