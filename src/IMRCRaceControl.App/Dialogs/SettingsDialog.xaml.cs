using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using IMRCRaceControl.Models;
using IMRCRaceControl.Core;
using IMRCRaceControl.Localization;
using IMRCRaceControl.Services;

namespace IMRCRaceControl.Dialogs;

public partial class SettingsDialog : Window
{
    // The main window owns the uploader and its single live settings panel.
    public FrameworkElement? WebsiteConnectionContent
    {
        get => WebsiteConnectionHost.Content as FrameworkElement;
        set => WebsiteConnectionHost.Content = value;
    }
    public void SelectWebsiteConnection() => WebsiteConnectionTab.IsSelected = true;

    public enum ApplicationAction { None, CheckUpdates, ManageData, TrackInfo }
    public ApplicationAction RequestedApplicationAction { get; private set; }
    public bool ApplicationToolsEnabled
    {
        set { CheckUpdatesButton.IsEnabled = value; ManageDataButton.IsEnabled = value; }
    }
    private void CheckUpdates_Click(object sender, RoutedEventArgs e) => OpenApplicationTool(ApplicationAction.CheckUpdates,sender,e);
    private void OpenUpdateLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ApplicationDiagnostics.CaptureInstallation("opened update logs");
            Directory.CreateDirectory(ApplicationDiagnostics.DirectoryPath);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ApplicationDiagnostics.DirectoryPath) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"Update logs",MessageBoxButton.OK,MessageBoxImage.Information); }
    }
    private void ManageData_Click(object sender, RoutedEventArgs e) => OpenApplicationTool(ApplicationAction.ManageData,sender,e);
    private void TrackInfo_Click(object sender, RoutedEventArgs e) => OpenApplicationTool(ApplicationAction.TrackInfo, sender, e);
    private void OpenApplicationTool(ApplicationAction action,object sender,RoutedEventArgs e)
    {
        RequestedApplicationAction = action;
        Save_Click(sender,e);
        if (DialogResult != true) RequestedApplicationAction = ApplicationAction.None;
    }

    private sealed record Choice<T>(T Value, string Label);

    private readonly ToneService _toneService = new();
    private readonly AppTheme _originalTheme;
    private readonly AppSettings _sourceSettings;
    private bool _saved;
    private bool _dashboardColorsFollowTheme;
    private AppTheme _dashboardPreviewTheme;

    public List<string> SpectatorVisibleColumns => SpectatorColumnChecks.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
    public bool AutoAdvanceRaceEnabled => AutoAdvanceRaceCheck.IsChecked == true;
    public int AutoAdvanceRaceSeconds { get; private set; } = 120;
    public bool AllowMainsTrackRecords => AllowMainsTrackRecordsCheck.IsChecked == true;
    public int RaceFinishGraceSeconds => (int)RaceFinishGraceSlider.Value;
    public bool SpectatorShowHeader => SpectatorHeaderCheck.IsChecked == true;
    public bool SpectatorShowClock => SpectatorClockCheck.IsChecked == true;
    public bool SpectatorShowNextUp => SpectatorNextCheck.IsChecked == true;
    public Action? OpenWeb { get; set; }
    public bool WebShowOverallPosition => WebOverallCheck.IsChecked == true;
    private void OpenWeb_Click(object sender, RoutedEventArgs e) => OpenWeb?.Invoke();
    public string DriverCrossingStyle { get; private set; } = "Box";
    public string DriverCrossingColor { get; private set; } = "#35C76F";
    public string FinishedDriverStyle { get; private set; } = "Row";
    public string FinishedDriverColor { get; private set; } = "#808080";
    private void FinishedColorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button) FinishedDriverColorText.Text = button.Tag?.ToString() ?? "#808080";
    }
    public ObservableCollection<DashboardColumnOption> DashboardColumnOptions { get; } = new();
    public ObservableCollection<PracticeStatOption> PracticeStatOptions { get; } = new();

    public string SelectedUiLanguage { get; private set; } = "en";
    public AppTheme SelectedTheme { get; private set; }
    public TonePattern StartTone { get; private set; }
    public ToneLength StartLength { get; private set; }
    public TonePattern MinimumTone { get; private set; }
    public ToneLength MinimumLength { get; private set; }
    public TonePattern EndTone { get; private set; }
    public ToneLength EndLength { get; private set; }
    public TonePattern PassingTone { get; private set; }
    public ToneLength PassingLength { get; private set; }

    public string StartToneFile { get; private set; } = string.Empty;
    public string MinimumToneFile { get; private set; } = string.Empty;
    public string EndToneFile { get; private set; } = string.Empty;
    public string PassingToneFile { get; private set; } = string.Empty;

    public IReadOnlyList<string> VisibleDashboardColumns =>
        DashboardColumnOptions.Where(c => c.IsVisible).Select(c => c.Id).ToList();

    public IReadOnlyList<string> VisiblePracticeStats =>
        PracticeStatOptions.Where(c => c.IsVisible).Select(c => c.Id).ToList();

    public int PracticeCardsPerRow { get; private set; } = 5;

    public string DashboardBackgroundColor { get; private set; } = string.Empty;
    public string DashboardPanelColor { get; private set; } = string.Empty;
    public string DashboardRowColor { get; private set; } = string.Empty;
    public bool DashboardAlternateRowsEnabled { get; private set; } = true;
    public string DashboardAlternateRowColor { get; private set; } = string.Empty;
    public string DashboardTextColor { get; private set; } = string.Empty;
    public string DashboardHighlightColor { get; private set; } = string.Empty;
    public string DashboardFastestLapHighlightColor { get; private set; } = string.Empty;
    public string DashboardNewBestLapHighlightColor { get; private set; } = string.Empty;
    public string DashboardRacePersonalBestColor { get; private set; } = "#39FF65";
    public string DashboardNextRaceHeadingColor { get; private set; } = AppSettings.DefaultNextRaceHeadingColor;
    public string DashboardCheckInGlowColor { get; private set; } = string.Empty;
    public string DashboardMinimumLapGlowColor { get; private set; } = string.Empty;
    public double DashboardMinimumLapGlowSeconds { get; private set; } = 1.0;
    public string DashboardPositionUpColor { get; private set; } = string.Empty;
    public string DashboardPositionDownColor { get; private set; } = string.Empty;
    public string DashboardPositionSameColor { get; private set; } = string.Empty;
    public bool DashboardColorsFollowTheme { get; private set; } = true;

    public bool EventRegistrationDriverFirst => ClassFirstRegistrationCheck.IsChecked != true;

    public SettingsDialog(AppSettings settings)
    {
        InitializeComponent();
        InitializeLapSpeech(settings);
        // Both pages edit the same preference, even when one tab is not loaded.
        PracticeLapSpeechMirrorCheck.IsChecked = PracticeLapSpeechEnabledCheck.IsChecked;
        PracticeLapSpeechEnabledCheck.Checked += (_, _) => PracticeLapSpeechMirrorCheck.IsChecked = true;
        PracticeLapSpeechEnabledCheck.Unchecked += (_, _) => PracticeLapSpeechMirrorCheck.IsChecked = false;
        PracticeLapSpeechMirrorCheck.Checked += (_, _) => PracticeLapSpeechEnabledCheck.IsChecked = true;
        PracticeLapSpeechMirrorCheck.Unchecked += (_, _) => PracticeLapSpeechEnabledCheck.IsChecked = false;
        InitializeRaceAudio(settings);
        DataContext = this;

        _sourceSettings = settings;
        SelectedUiLanguage = UiLanguage.Normalize(settings.UiLanguageCode);
        UiLanguageCombo.ItemsSource = UiLanguage.Options;
        UiLanguageCombo.SelectedValue = SelectedUiLanguage;
        LoadPreRace(settings.PreRace);
        AutoAdvanceRaceCheck.IsChecked = settings.AutoAdvanceRaceEnabled;
        AllowMainsTrackRecordsCheck.IsChecked = settings.AllowMainsTrackRecords;
        RaceFinishGraceSlider.Value = Math.Clamp(settings.RaceFinishGraceSeconds, 5, 60);
        AutoAdvanceRaceSecondsText.Text = RaceDirectorCountdown.Clock(Math.Clamp(settings.AutoAdvanceRaceSeconds, 15, 600));
        RaceStartShortcutText.Text = string.IsNullOrWhiteSpace(settings.RaceStartShortcut) ? "S" : settings.RaceStartShortcut;
        RaceFalseStartShortcutText.Text = string.IsNullOrWhiteSpace(settings.RaceFalseStartShortcut) ? "F" : settings.RaceFalseStartShortcut;
        for (var i = 1; i <= 5; i++)
            CustomAnnouncementFields[i - 1].Text = settings.CustomAnnouncement(i);
        PracticeIdleMultiplierText.Text = settings.PracticeIdleLapMultiplier.ToString("0.##", CultureInfo.InvariantCulture);
        ClassFirstRegistrationCheck.IsChecked = !settings.EventRegistrationDriverFirst;
        WebOverallCheck.IsChecked = settings.WebShowOverallPosition;
        SpectatorHeaderCheck.IsChecked = settings.SpectatorShowHeader;
        SpectatorClockCheck.IsChecked = settings.SpectatorShowClock;
        SpectatorNextCheck.IsChecked = settings.SpectatorShowNextUp;
        var spectatorColumns = settings.SpectatorVisibleColumns ?? settings.DashboardVisibleColumns;
        foreach (var id in DashboardColumnCatalog.OptionalColumns.Where(c => c != "MANUAL"))
            SpectatorColumnChecks.Children.Add(new CheckBox { Content = UiLanguage.T(id == "GAP BEHIND" ? "GAP AHEAD" : id), Tag = id, Width = 170, Margin = new Thickness(0,4,0,4), IsChecked = spectatorColumns.Contains(id) });
        _originalTheme = settings.Theme;
        SelectedTheme = settings.Theme;
        StartTone = settings.StartTone;
        StartLength = settings.StartToneLength;
        MinimumTone = settings.MinimumLapTone;
        MinimumLength = settings.MinimumLapToneLength;
        EndTone = settings.EndTone;
        EndLength = settings.EndToneLength;
        PassingTone = settings.PassingTone;
        PassingLength = settings.PassingToneLength;

        StartToneFile = settings.StartToneFile;
        MinimumToneFile = settings.MinimumLapToneFile;
        EndToneFile = settings.EndToneFile;
        PassingToneFile = settings.PassingToneFile;

        StartFileText.Text = StartToneFile;
        MinimumFileText.Text = MinimumToneFile;
        EndFileText.Text = EndToneFile;
        PassingFileText.Text = PassingToneFile;

        _dashboardColorsFollowTheme = settings.DashboardColorsFollowTheme;
        _dashboardPreviewTheme = settings.Theme;
        DashboardAlternateRowsCheck.IsChecked = settings.DashboardAlternateRowsEnabled;

        if (_dashboardColorsFollowTheme)
        {
            SetDashboardColorFields(ThemeService.GetDashboardDefaults(settings.Theme));
        }
        else
        {
            DashboardBackgroundText.Text = settings.DashboardBackgroundColor;
            DashboardPanelText.Text = settings.DashboardPanelColor;
            DashboardRowText.Text = settings.DashboardRowColor;
            DashboardAlternateRowText.Text = settings.DashboardAlternateRowColor;
            DashboardTextText.Text = settings.DashboardTextColor;
            DashboardHighlightText.Text = settings.DashboardPassingHighlightColor;
            DashboardFastestLapText.Text = settings.DashboardFastestLapHighlightColor;
            DashboardNewBestLapText.Text = settings.DashboardNewBestLapHighlightColor;

            DashboardCheckInGlowText.Text = settings.DashboardCheckInGlowColor;
            DashboardMinimumLapGlowText.Text = settings.DashboardMinimumLapGlowColor;
            DashboardPositionUpText.Text = settings.DashboardPositionUpColor;
            DashboardPositionDownText.Text = settings.DashboardPositionDownColor;
            DashboardPositionSameText.Text = settings.DashboardPositionSameColor;
        }

        DashboardRacePersonalBestText.Text =
            ThemeService.IsValidColor(settings.DashboardRacePersonalBestColor)
                ? settings.DashboardRacePersonalBestColor : "#39FF65";
        DashboardNextRaceHeadingText.Text =
            ThemeService.IsValidColor(settings.DashboardNextRaceHeadingColor)
                ? settings.DashboardNextRaceHeadingColor : AppSettings.DefaultNextRaceHeadingColor;
        CrossingStyleCombo.SelectedIndex = settings.DriverCrossingStyle == "Underline" ? 1 : 0;
        DriverCrossingColorText.Text = settings.DriverCrossingColor;
        FinishedStyleCombo.SelectedIndex = settings.FinishedDriverStyle == "Text" ? 1 : settings.FinishedDriverStyle == "None" ? 2 : 0;
        FinishedDriverColorText.Text = settings.FinishedDriverColor;
        DashboardMinimumLapGlowSecondsText.Text =
            settings.DashboardMinimumLapGlowSeconds.ToString("0.###", CultureInfo.InvariantCulture);

        var visible = settings.DashboardVisibleColumns.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var id in DashboardColumnCatalog.OptionalColumns)
        {
            DashboardColumnOptions.Add(new DashboardColumnOption
            {
                Id = id,
                Label = UiLanguage.T(id == "GAP BEHIND" ? "GAP AHEAD" : id),
                IsVisible = visible.Contains(id)
            });
        }

        var visiblePracticeStats = settings.PracticeVisibleStats
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var id in PracticeStatCatalog.All)
        {
            PracticeStatOptions.Add(new PracticeStatOption
            {
                Id = id,
                Label = UiLanguage.T(id),
                IsVisible = visiblePracticeStats.Contains(id)
            });
        }

        var practiceCardChoices = new[]
        {
            new Choice<int>(4, "4 cards per row • 8 full-size cards"),
            new Choice<int>(5, "5 cards per row • 10 full-size cards"),
            new Choice<int>(6, "6 cards per row • 12 full-size cards")
        }.ToList();
        SetupCombo(
            PracticeCardsPerRowCombo,
            practiceCardChoices,
            settings.PracticeCardsPerRow is >= 4 and <= 6 ? settings.PracticeCardsPerRow : 5);

        var themes = Enum.GetValues<AppTheme>()
            .Select(v => new Choice<AppTheme>(v, v.ToDisplay()))
            .ToList();
        var tones = Enum.GetValues<TonePattern>()
            .Select(v => new Choice<TonePattern>(v, v.ToDisplay()))
            .ToList();
        var lengths = Enum.GetValues<ToneLength>()
            .Select(v => new Choice<ToneLength>(v, v.ToDisplay()))
            .ToList();

        SetupCombo(ThemeCombo, themes, settings.Theme);
        SetupCombo(StartToneCombo, tones, settings.StartTone);
        SetupCombo(MinimumToneCombo, tones, settings.MinimumLapTone);
        SetupCombo(EndToneCombo, tones, settings.EndTone);
        SetupCombo(PassingToneCombo, tones, settings.PassingTone);
        SetupCombo(StartLengthCombo, lengths, settings.StartToneLength);
        SetupCombo(MinimumLengthCombo, lengths, settings.MinimumLapToneLength);
        SetupCombo(EndLengthCombo, lengths, settings.EndToneLength);
        SetupCombo(PassingLengthCombo, lengths, settings.PassingToneLength);
        InitializeExtraTones(settings, tones, lengths);

        Closed += (_, _) =>
        {
            if (!_saved)
            {
                ThemeService.Apply(_originalTheme);
                ThemeService.ApplyDashboard(_sourceSettings);
            }
        };
    }

    private static void SetupCombo<T>(ComboBox combo, IReadOnlyList<Choice<T>> items, T selected)
    {
        combo.ItemsSource = items.Select(x => new Choice<T>(x.Value, UiLanguage.T(x.Label))).ToArray();
        combo.DisplayMemberPath = nameof(Choice<T>.Label);
        combo.SelectedValuePath = nameof(Choice<T>.Value);
        combo.SelectedValue = selected;
    }

    private static T Selected<T>(ComboBox combo, T fallback) =>
        combo.SelectedValue is T value ? value : fallback;

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var theme = Selected(ThemeCombo, _originalTheme);

        // If the operator is still using theme defaults, changing the application
        // theme also changes the dashboard palette immediately. Custom dashboard
        // colors remain custom until RESET TO THEME DEFAULTS is pressed.
        if (_dashboardColorsFollowTheme || CurrentFieldsMatchThemeDefaults(_dashboardPreviewTheme))
        {
            _dashboardColorsFollowTheme = true;
            SetDashboardColorFields(ThemeService.GetDashboardDefaults(theme));
        }

        _dashboardPreviewTheme = theme;
        ThemeService.Apply(theme);
        ApplyDashboardPreview(theme);
    }

    private void BrowseStart_Click(object sender, RoutedEventArgs e) => BrowseAudio(StartFileText, "start");
    private void BrowseMinimum_Click(object sender, RoutedEventArgs e) => BrowseAudio(MinimumFileText, "minimum_lap");
    private void BrowseEnd_Click(object sender, RoutedEventArgs e) => BrowseAudio(EndFileText, "end");
    private void BrowsePassing_Click(object sender, RoutedEventArgs e) => BrowseAudio(PassingFileText, "passing");

    private void ClearStart_Click(object sender, RoutedEventArgs e) => StartFileText.Clear();
    private void ClearMinimum_Click(object sender, RoutedEventArgs e) => MinimumFileText.Clear();
    private void ClearEnd_Click(object sender, RoutedEventArgs e) => EndFileText.Clear();
    private void ClearPassing_Click(object sender, RoutedEventArgs e) => PassingFileText.Clear();

    private void BrowseAudio(TextBox target, string cueName)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose race audio",
            Filter = "Supported audio (*.wav;*.mp3;*.wma)|*.wav;*.mp3;*.wma|WAV (*.wav)|*.wav|MP3 (*.mp3)|*.mp3|WMA (*.wma)|*.wma",
            CheckFileExists = true,
            Multiselect = false
        };

        var existing = target.Text.Trim();
        if (File.Exists(existing)) dialog.InitialDirectory = Path.GetDirectoryName(existing);
        else if (Directory.Exists(ApplicationDataPaths.SoundsDirectory)) dialog.InitialDirectory = ApplicationDataPaths.SoundsDirectory;
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            target.Text = ToneService.ImportCustomTone(dialog.FileName, cueName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not copy the selected sound. The previous selection was not changed.\n\n{ex.Message}",
                "Custom audio", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenSoundsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ApplicationDataPaths.SoundsDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ApplicationDataPaths.SoundsDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Sounds folder", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void TestStart_Click(object sender, RoutedEventArgs e) =>
        _toneService.Play(Selected(StartToneCombo, StartTone), Selected(StartLengthCombo, StartLength), StartFileText.Text.Trim());

    private void TestMinimum_Click(object sender, RoutedEventArgs e) =>
        _toneService.Play(Selected(MinimumToneCombo, MinimumTone), Selected(MinimumLengthCombo, MinimumLength), MinimumFileText.Text.Trim());

    private void TestEnd_Click(object sender, RoutedEventArgs e) =>
        _toneService.Play(Selected(EndToneCombo, EndTone), Selected(EndLengthCombo, EndLength), EndFileText.Text.Trim());

    private void TestPassing_Click(object sender, RoutedEventArgs e) =>
        _toneService.Play(Selected(PassingToneCombo, PassingTone), Selected(PassingLengthCombo, PassingLength), PassingFileText.Text.Trim());

    private void ResetDashboardColors_Click(object sender, RoutedEventArgs e)
    {
        var theme = Selected(ThemeCombo, _originalTheme);
        _dashboardColorsFollowTheme = true;
        _dashboardPreviewTheme = theme;
        DashboardAlternateRowsCheck.IsChecked = true;
        SetDashboardColorFields(ThemeService.GetDashboardDefaults(theme));
        DashboardRacePersonalBestText.Text = "#39FF65";
        DashboardNextRaceHeadingText.Text = AppSettings.DefaultNextRaceHeadingColor;
        ThemeService.Apply(theme);
        ApplyDashboardPreview(theme);
    }

    private void DashboardColorPreview_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;

        _dashboardColorsFollowTheme = false;
        ApplyDashboardPreview(Selected(ThemeCombo, _dashboardPreviewTheme));
    }

    private void DashboardRacePersonalBestColor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded && ThemeService.IsValidColor(DashboardRacePersonalBestText.Text))
            ThemeService.SetRacePersonalBestColor(DashboardRacePersonalBestText.Text);
    }

    private void DashboardNextRaceHeadingColor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded && ThemeService.IsValidColor(DashboardNextRaceHeadingText.Text))
            ThemeService.SetNextRaceHeadingColor(DashboardNextRaceHeadingText.Text);
    }

    private void NextRaceHeadingColorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is string color)
            DashboardNextRaceHeadingText.Text = color;
    }

    private void DashboardColorPreview_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded)
            return;

        _dashboardColorsFollowTheme = false;
        ApplyDashboardPreview(Selected(ThemeCombo, _dashboardPreviewTheme));
    }

    private void SetDashboardColorFields(DashboardThemeColors colors)
    {
        DashboardBackgroundText.Text = colors.Background;
        DashboardPanelText.Text = colors.Panel;
        DashboardRowText.Text = colors.Row;
        DashboardAlternateRowText.Text = colors.AlternateRow;
        DashboardTextText.Text = colors.Text;
        DashboardHighlightText.Text = colors.PassingHighlight;
        DashboardFastestLapText.Text = colors.FastestLapHighlight;
        DashboardNewBestLapText.Text = colors.NewBestLapHighlight;

        DashboardCheckInGlowText.Text = colors.CheckInGlow;
        DashboardMinimumLapGlowText.Text = colors.MinimumLapGlow;
        DashboardPositionUpText.Text = colors.PositionUp;
        DashboardPositionDownText.Text = colors.PositionDown;
        DashboardPositionSameText.Text = colors.PositionSame;
    }

    private DashboardThemeColors ReadDashboardColorFields(AppTheme theme)
    {
        var defaults = ThemeService.GetDashboardDefaults(theme);
        return new DashboardThemeColors(
            ThemeService.IsValidColor(DashboardBackgroundText.Text) ? DashboardBackgroundText.Text.Trim() : defaults.Background,
            ThemeService.IsValidColor(DashboardPanelText.Text) ? DashboardPanelText.Text.Trim() : defaults.Panel,
            ThemeService.IsValidColor(DashboardRowText.Text) ? DashboardRowText.Text.Trim() : defaults.Row,
            ThemeService.IsValidColor(DashboardAlternateRowText.Text) ? DashboardAlternateRowText.Text.Trim() : defaults.AlternateRow,
            ThemeService.IsValidColor(DashboardTextText.Text) ? DashboardTextText.Text.Trim() : defaults.Text,
            ThemeService.IsValidColor(DashboardHighlightText.Text) ? DashboardHighlightText.Text.Trim() : defaults.PassingHighlight,
            ThemeService.IsValidColor(DashboardFastestLapText.Text) ? DashboardFastestLapText.Text.Trim() : defaults.FastestLapHighlight,
            ThemeService.IsValidColor(DashboardNewBestLapText.Text) ? DashboardNewBestLapText.Text.Trim() : defaults.NewBestLapHighlight,
            ThemeService.IsValidColor(DashboardCheckInGlowText.Text) ? DashboardCheckInGlowText.Text.Trim() : defaults.CheckInGlow,
            ThemeService.IsValidColor(DashboardMinimumLapGlowText.Text) ? DashboardMinimumLapGlowText.Text.Trim() : defaults.MinimumLapGlow,
            ThemeService.IsValidColor(DashboardPositionUpText.Text) ? DashboardPositionUpText.Text.Trim() : defaults.PositionUp,
            ThemeService.IsValidColor(DashboardPositionDownText.Text) ? DashboardPositionDownText.Text.Trim() : defaults.PositionDown,
            ThemeService.IsValidColor(DashboardPositionSameText.Text) ? DashboardPositionSameText.Text.Trim() : defaults.PositionSame);
    }

    private void ApplyDashboardPreview(AppTheme theme)
    {
        var colors = ReadDashboardColorFields(theme);
        if (DashboardAlternateRowsCheck.IsChecked != true)
            colors = colors with { AlternateRow = colors.Row };

        ThemeService.ApplyDashboardColors(colors);
        ThemeService.SetRacePersonalBestColor(DashboardRacePersonalBestText.Text);
        ThemeService.SetNextRaceHeadingColor(DashboardNextRaceHeadingText.Text);
    }

    private bool CurrentFieldsMatchThemeDefaults(AppTheme theme) =>
        ThemeService.DashboardColorsMatchDefaults(
            theme,
            DashboardBackgroundText.Text,
            DashboardPanelText.Text,
            DashboardRowText.Text,
            DashboardAlternateRowText.Text,
            DashboardTextText.Text,
            DashboardHighlightText.Text,
            DashboardFastestLapText.Text,
            DashboardNewBestLapText.Text,
            DashboardCheckInGlowText.Text,
            DashboardMinimumLapGlowText.Text,
            DashboardPositionUpText.Text,
            DashboardPositionDownText.Text,
            DashboardPositionSameText.Text);

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!RaceDirectorCountdown.TryParseDelay(AutoAdvanceRaceSecondsText.Text, out var seconds))
        {
            MessageBox.Show(this, "Enter a between-race delay from 0:15 to 10:00, or 15 to 600 seconds.", "Race Director");
            return;
        }
        if (!ReadPreRace()) return;
        AutoAdvanceRaceSeconds = seconds;
        if (!RaceDirectorCountdown.TryParseMilestones(BetweenRaceMilestonesText.Text, out _))
        {
            MessageBox.Show(this, UiLanguage.T("Enter callout times from 1 to 600 seconds, separated by commas."), UiLanguage.T("Race announcements"));
            return;
        }
        if (!ThemeService.IsValidColor(DriverCrossingColorText.Text.Trim()) || !ThemeService.IsValidColor(FinishedDriverColorText.Text.Trim()))
        {
            MessageBox.Show(this, "Enter valid crossing and finished-driver colors (for example #35C76F or #808080).", "Dashboard colors");
            return;
        }
        DriverCrossingStyle = CrossingStyleCombo.SelectedIndex == 1 ? "Underline" : "Box";
        DriverCrossingColor = DriverCrossingColorText.Text.Trim();
        FinishedDriverStyle = FinishedStyleCombo.SelectedIndex == 1 ? "Text" : FinishedStyleCombo.SelectedIndex == 2 ? "None" : "Row";
        FinishedDriverColor = FinishedDriverColorText.Text.Trim();
        var customPaths = new[]
        {
            StartFileText.Text.Trim(),
            MinimumFileText.Text.Trim(),
            EndFileText.Text.Trim(),
            PassingFileText.Text.Trim(),
            FirstCrossingFileText.Text.Trim(),
            DriverFinishFileText.Text.Trim(),
            HalfwayFileText.Text.Trim()
        };

        foreach (var path in customPaths.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            if (!File.Exists(path))
            {
                MessageBox.Show(this, $"Audio file not found:\n{path}", "Audio cues",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!ToneService.IsSupportedFile(path))
            {
                MessageBox.Show(this, "Custom audio must be WAV, MP3, or WMA.", "Audio cues",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
        }

        var dashboardColors = new[]
        {
            DashboardBackgroundText.Text.Trim(),
            DashboardPanelText.Text.Trim(),
            DashboardRowText.Text.Trim(),
            DashboardAlternateRowText.Text.Trim(),
            DashboardTextText.Text.Trim(),
            DashboardHighlightText.Text.Trim(),
            DashboardFastestLapText.Text.Trim(),
            DashboardNewBestLapText.Text.Trim(),
            DashboardCheckInGlowText.Text.Trim(),
            DashboardMinimumLapGlowText.Text.Trim(),
            DashboardPositionUpText.Text.Trim(),
            DashboardPositionDownText.Text.Trim(),
            DashboardPositionSameText.Text.Trim()
        };
        if (!ThemeService.IsValidColor(DashboardRacePersonalBestText.Text.Trim()))
        {
            MessageBox.Show(this, "Enter a valid new race PB text color (example: #39FF65).", "Dashboard colors", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!ThemeService.IsValidColor(DashboardNextRaceHeadingText.Text.Trim()))
        {
            MessageBox.Show(this, "Enter a valid NEXT UP heading color (example: #FFE066).", "Dashboard colors", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (dashboardColors.Any(c => !ThemeService.IsValidColor(c)))
        {
            MessageBox.Show(this,
                "Dashboard colors must be valid colors such as #0B2030 or #FFD54F. Use RESET TO THEME DEFAULTS to restore the selected theme's palette.",
                "Dashboard colors", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!double.TryParse(
                DashboardMinimumLapGlowSecondsText.Text.Trim(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var minimumLapGlowSeconds) ||
            minimumLapGlowSeconds < 0.1 ||
            minimumLapGlowSeconds > 30.0)
        {
            MessageBox.Show(this,
                "Below-minimum glow duration must be between 0.1 and 30 seconds.",
                "Dashboard glow duration",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            SelectedTheme = Selected(ThemeCombo, SelectedTheme);
            StartTone = Selected(StartToneCombo, StartTone);
            MinimumTone = Selected(MinimumToneCombo, MinimumTone);
            EndTone = Selected(EndToneCombo, EndTone);
            PassingTone = Selected(PassingToneCombo, PassingTone);
            StartLength = Selected(StartLengthCombo, StartLength);
            MinimumLength = Selected(MinimumLengthCombo, MinimumLength);
            EndLength = Selected(EndLengthCombo, EndLength);
            PassingLength = Selected(PassingLengthCombo, PassingLength);
            PracticeCardsPerRow = Selected(PracticeCardsPerRowCombo, PracticeCardsPerRow);
            PracticeCardsPerRow = Math.Clamp(PracticeCardsPerRow, 4, 6);

            StartToneFile = ImportIfSelected(customPaths[0], "start");
            MinimumToneFile = ImportIfSelected(customPaths[1], "minimum_lap");
            EndToneFile = ImportIfSelected(customPaths[2], "end");
            PassingToneFile = ImportIfSelected(customPaths[3], "passing");
            SaveExtraTones(customPaths);

            DashboardBackgroundColor = dashboardColors[0];
            DashboardPanelColor = dashboardColors[1];
            DashboardRowColor = dashboardColors[2];
            DashboardAlternateRowsEnabled = DashboardAlternateRowsCheck.IsChecked == true;
            DashboardAlternateRowColor = dashboardColors[3];
            DashboardTextColor = dashboardColors[4];
            DashboardHighlightColor = dashboardColors[5];
            DashboardFastestLapHighlightColor = dashboardColors[6];
            DashboardNewBestLapHighlightColor = dashboardColors[7];
            DashboardRacePersonalBestColor = DashboardRacePersonalBestText.Text.Trim();
            DashboardNextRaceHeadingColor = DashboardNextRaceHeadingText.Text.Trim();
            DashboardCheckInGlowColor = dashboardColors[8];
            DashboardMinimumLapGlowColor = dashboardColors[9];
            DashboardPositionUpColor = dashboardColors[10];
            DashboardPositionDownColor = dashboardColors[11];
            DashboardPositionSameColor = dashboardColors[12];
            DashboardMinimumLapGlowSeconds = minimumLapGlowSeconds;
            DashboardColorsFollowTheme = ThemeService.DashboardColorsMatchDefaults(
                SelectedTheme,
                DashboardBackgroundColor,
                DashboardPanelColor,
                DashboardRowColor,
                DashboardAlternateRowColor,
                DashboardTextColor,
                DashboardHighlightColor,
                DashboardFastestLapHighlightColor,
                DashboardNewBestLapHighlightColor,
                DashboardCheckInGlowColor,
                DashboardMinimumLapGlowColor,
                DashboardPositionUpColor,
                DashboardPositionDownColor,
                DashboardPositionSameColor);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Save settings", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var startKey = RaceStartShortcutText.Text.Trim().ToUpperInvariant();
        var falseKey = RaceFalseStartShortcutText.Text.Trim().ToUpperInvariant();
        if (startKey.Length != 1 || falseKey.Length != 1 ||
            startKey[0] is < 'A' or > 'Z' ||
            falseKey[0] is < 'A' or > 'Z' || startKey == falseKey)
        {
            MessageBox.Show(this, "Choose two different A–Z keys for Start and False Start.", "Race keybinds", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!double.TryParse(PracticeIdleMultiplierText.Text.Trim(),
            NumberStyles.Float, CultureInfo.InvariantCulture, out var idleMultiple) ||
            idleMultiple is < 2 or > 60)
        {
            MessageBox.Show(this, "Enter a practice idle multiplier between 2 and 60.", "Practice settings", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _sourceSettings.RaceStartShortcut = startKey;
        _sourceSettings.RaceFalseStartShortcut = falseKey;
        _sourceSettings.PracticeIdleLapMultiplier = idleMultiple;

        SelectedUiLanguage = UiLanguage.Normalize(UiLanguageCombo.SelectedValue as string);
        _saved = true;
        ThemeService.Apply(SelectedTheme);

        var savedPreview = new DashboardThemeColors(
            DashboardBackgroundColor,
            DashboardPanelColor,
            DashboardRowColor,
            DashboardAlternateRowsEnabled ? DashboardAlternateRowColor : DashboardRowColor,
            DashboardTextColor,
            DashboardHighlightColor,
            DashboardFastestLapHighlightColor,
            DashboardNewBestLapHighlightColor,
            DashboardCheckInGlowColor,
            DashboardMinimumLapGlowColor,
            DashboardPositionUpColor,
            DashboardPositionDownColor,
            DashboardPositionSameColor);
        ThemeService.ApplyDashboardColors(savedPreview);
        ThemeService.SetRacePersonalBestColor(DashboardRacePersonalBestColor);
        ThemeService.SetNextRaceHeadingColor(DashboardNextRaceHeadingColor);

        DialogResult = true;
    }

    private static string EffectiveToneKey(string customPath, TonePattern pattern) =>
        string.IsNullOrWhiteSpace(customPath)
            ? $"builtin:{pattern}"
            : $"file:{Path.GetFullPath(customPath)}";

    private static string ImportIfSelected(string path, string cueName) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : ToneService.ImportCustomTone(path, cueName);

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        ThemeService.Apply(_originalTheme);
        ThemeService.ApplyDashboard(_sourceSettings);
        DialogResult = false;
    }
}
