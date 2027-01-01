using System.Globalization;
using System.Windows;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;
using IMRCRaceControl.Services;
using System.Windows.Threading;
using BusyMode = IMRCRaceControl.Models.LapSpeechBusyMode;

namespace IMRCRaceControl.Dialogs;

public partial class SettingsDialog
{
    private readonly LapSpeechService _speechPreview = new();
    private readonly DispatcherTimer _busyTrackTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private int _busySampleCount;
    public bool LapAnnouncementsEnabled => LapSpeechEnabledCheck.IsChecked == true;
    public bool PracticeLapAnnouncementsEnabled => PracticeLapSpeechEnabledCheck.IsChecked == true;
    public string LapSpeechVoice => LapSpeechVoiceCombo.SelectedValue as string ?? string.Empty;
    public bool LapAnnouncementsTenthsOnly => LapSpeechTenthsCheck.IsChecked == true;
    public bool AnnounceCheckInNames => LapSpeechNameCheck.IsChecked == true;
    public int LapSpeechRate => (int)LapSpeechRateSlider.Value;
    public int NameSpeechRate => (int)NameSpeechRateSlider.Value;
    public BusyMode LapSpeechBusyMode => Selected(LapSpeechBusyCombo, BusyMode.LatestOnly);
    public int LapSpeechMaxAgeMilliseconds => Math.Clamp((int)Math.Round(LapSpeechAgeSlider.Value * 1000),
        SpeechCalloutQueue.MinimumAgeMilliseconds, SpeechCalloutQueue.MaximumAgeMilliseconds);
    public int LapSpeechPauseMilliseconds => LapSpeechSpacing.Clamp((int)Math.Round(LapSpeechPauseSlider.Value * 1000));
    public int LapSpeechVolume => (int)LapSpeechVolumeSlider.Value;

    private void InitializeLapSpeech(AppSettings settings)
    {
        LapSpeechEnabledCheck.IsChecked = settings.LapAnnouncementsEnabled;
        PracticeLapSpeechEnabledCheck.IsChecked = settings.PracticeLapCalloutsEnabled;
        PopulateAnnouncerVoices(settings.LapSpeechVoice);
        LapSpeechTenthsCheck.IsChecked = settings.LapAnnouncementsTenthsOnly;
        LapSpeechNameCheck.IsChecked = settings.AnnounceCheckInNames;
        LapSpeechRateSlider.Value = Math.Clamp(settings.LapSpeechRate, -10, 10);
        NameSpeechRateSlider.Value = Math.Clamp(settings.NameSpeechRate, -10, 10);
        LapSpeechAgeSlider.Value = Math.Clamp(settings.LapSpeechMaxAgeMilliseconds,
            SpeechCalloutQueue.MinimumAgeMilliseconds, SpeechCalloutQueue.MaximumAgeMilliseconds) / 1000.0;
        LapSpeechPauseSlider.Value = LapSpeechSpacing.Clamp(settings.LapSpeechPauseMilliseconds) / 1000.0;
        SetupCombo(LapSpeechBusyCombo, new[] {
            new Choice<BusyMode>(BusyMode.SkipWhenBusy, "None — skip while busy"),
            new Choice<BusyMode>(BusyMode.LatestOnly, "Latest lap only — keep at most one waiting"),
            new Choice<BusyMode>(BusyMode.KeepTwo, "Keep 2 waiting laps — skip new when full"),
            new Choice<BusyMode>(BusyMode.KeepThree, "Keep 3 waiting laps — skip new when full"),
            new Choice<BusyMode>(BusyMode.KeepAll, "Keep All — queue every lap call")
        }, settings.LapSpeechBusyMode);
        LapSpeechBusyCombo.SelectionChanged += (_, _) => UpdateLapSpeechAgeControl();
        UpdateLapSpeechAgeControl();
        LapSpeechVolumeSlider.Value = Math.Clamp(settings.LapSpeechVolume, 0, 100);
        _busyTrackTimer.Tick += BusyTrackTimer_Tick;
        Closed += (_, _) => { _busyTrackTimer.Stop(); _speechPreview.Dispose(); };
    }

    private void UpdateLapSpeechAgeControl()
    {
        var keepAll = LapSpeechBusyMode == BusyMode.KeepAll;
        var noWaiting = LapSpeechBusyMode == BusyMode.SkipWhenBusy;
        var ageApplies = !keepAll && !noWaiting;
        LapSpeechAgePanel.IsEnabled = ageApplies;
        LapSpeechAgePanel.Opacity = ageApplies ? 1 : 0.45;
        LapSpeechKeepAllNote.Visibility = keepAll ? Visibility.Visible : Visibility.Collapsed;
        LapSpeechNoWaitingNote.Visibility = noWaiting ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PopulateAnnouncerVoices(string? selected)
    {
        var installed = _speechPreview.GetVoices();
        var options = AnnouncerVoiceCatalog.Choices(installed, selected);
        var saved = options.FirstOrDefault(v => v.Value.Equals(selected, StringComparison.OrdinalIgnoreCase))?.Value ?? "";
        SetupCombo(LapSpeechVoiceCombo, options.Select(v => new Choice<string>(v.Value, v.Label)).ToList(), saved);
        LapSpeechTestResult.Text = _speechPreview.LastError ??
            $"{installed.Count} compatible Windows voice(s) available. Missing regional voices use the Windows default until installed.";
    }

    private void RefreshAnnouncerVoices_Click(object sender, RoutedEventArgs e)
    {
        var selected = LapSpeechVoice;
        StopBusyTrackTest();
        _speechPreview.RefreshVoices();
        PopulateAnnouncerVoices(selected);
    }

    private void InstallAnnouncerVoices_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:speech") { UseShellExecute = true }); }
        catch (Exception) { MessageBox.Show(this, "Open Windows Settings > Time & language > Speech, then Add voices.", "Install Windows voices"); }
    }

    private void TestLapSpeech_Click(object sender, RoutedEventArgs e)
    {
        StopBusyTrackTest();
        if (!decimal.TryParse(LapSpeechTestText.Text, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var seconds) || seconds <= 0 || seconds > 86400)
        {
            MessageBox.Show(this, "Enter a lap time between 0 and 86400 seconds, such as 4.339.",
                "Test lap callout");
            return;
        }

        var time = LapAnnouncementFormatter.Format(
            TimeSpan.FromTicks((long)(seconds * TimeSpan.TicksPerSecond)), LapAnnouncementsTenthsOnly);
        LapSpeechTestResult.Text = $"Says: {time} (continuous digits; {LapSpeechPauseMilliseconds / 1000.0:0.0}s between lap calls in the busy-track test).";
        _speechPreview.Stop();
        _speechPreview.ResetFailure();
        if (!_speechPreview.EnqueueLap(time, LapSpeechRate, LapSpeechVolume, LapSpeechVoice,
                LapSpeechBusyMode, LapSpeechMaxAgeMilliseconds, LapSpeechPauseMilliseconds))
            LapSpeechTestResult.Text = _speechPreview.LastError ?? "Unable to play the test.";
    }

    private void TestNameSpeed_Click(object sender, RoutedEventArgs e)
    {
        StopBusyTrackTest();
        _speechPreview.Stop();
        _speechPreview.ResetFailure();
        LapSpeechTestResult.Text = "Name-speed test: Driver checked in";
        if (!_speechPreview.Enqueue("Driver checked in", NameSpeechRate, LapSpeechVolume, LapSpeechVoice))
            LapSpeechTestResult.Text = _speechPreview.LastError ?? "Unable to play the test.";
    }

    private void BusyTrackTest_Click(object sender, RoutedEventArgs e)
    {
        if (_busyTrackTimer.IsEnabled) { StopBusyTrackTest(); return; }
        _speechPreview.Stop();
        _speechPreview.ResetFailure();
        _speechPreview.ResetStatistics();
        _busySampleCount = 0;
        BusyTrackTestButton.Content = "STOP BUSY-TRACK TEST";
        _busyTrackTimer.Start();
        AddBusyTrackSample();
    }

    private void BusyTrackTimer_Tick(object? sender, EventArgs e)
    {
        if (_speechPreview.LastError is not null)
        {
            StopBusyTrackTest();
            LapSpeechTestResult.Text = _speechPreview.LastError;
            return;
        }
        if (_busySampleCount < 16) AddBusyTrackSample();
        else if (!_speechPreview.HasPendingLapSpeech) { StopBusyTrackTest(completed: true); return; }
        if (!_busyTrackTimer.IsEnabled) return;
        UpdateBusyTrackSummary("Testing");
    }

    private void AddBusyTrackSample()
    {
        var time = LapAnnouncementFormatter.Format(TimeSpan.FromMilliseconds(4000 + (_busySampleCount % 10) * 37),
            LapAnnouncementsTenthsOnly);
        _busySampleCount++;
        if (!_speechPreview.EnqueueLap(time, LapSpeechRate, LapSpeechVolume, LapSpeechVoice,
                LapSpeechBusyMode, LapSpeechMaxAgeMilliseconds, LapSpeechPauseMilliseconds))
        {
            StopBusyTrackTest();
            LapSpeechTestResult.Text = _speechPreview.LastError ?? "Unable to play the test.";
            return;
        }
        UpdateBusyTrackSummary("Testing");
    }

    private void StopBusyTrackTest(bool completed = false)
    {
        if (!_busyTrackTimer.IsEnabled) return;
        _busyTrackTimer.Stop();
        _speechPreview.Stop();
        BusyTrackTestButton.Content = "TEST 8 CARS / 4-SECOND LAPS";
        UpdateBusyTrackSummary(completed ? "Test complete" : "Test stopped");
    }

    private void UpdateBusyTrackSummary(string status)
    {
        var average = _speechPreview.AverageLapSpeechMilliseconds;
        var timing = average > 0 ? $" Average completed call: {average:0} ms." : "";
        LapSpeechTestResult.Text = $"{status}: {_busySampleCount} offered, {_speechPreview.StartedLapCount} started, " +
            $"{_speechPreview.SkippedLapCount} skipped, {_speechPreview.PendingLapCount} waiting.{timing}";
    }
}
