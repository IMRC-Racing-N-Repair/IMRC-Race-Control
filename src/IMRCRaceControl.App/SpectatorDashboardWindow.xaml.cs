using System.Windows;
using System.Windows.Threading;

namespace IMRCRaceControl;

public partial class SpectatorDashboardWindow : Window
{
    private readonly MainWindow _raceControl;
    private readonly DispatcherTimer _refreshTimer;

    public SpectatorDashboardWindow(MainWindow raceControl)
    {
        InitializeComponent();

        _raceControl = raceControl;
        if (!raceControl.IsPreviewOnly)
            Services.DesktopWindowScale.Attach(this, SpectatorDpiRoot);
        PopoutZoomSlider.Value = _raceControl.PopoutZoom * 100;
        SpectatorNextRaceStrip.PreviewProvider = _raceControl.GetNextRacePreview;
        SpectatorStandingsGrid.ItemsSource = _raceControl.SpectatorStandings;
        SpectatorProjectionGrid.ItemsSource = _raceControl.SpectatorRoundPositions;
        SpectatorPracticeCards.DataContext = _raceControl;
        SpectatorPracticeCards.ItemsSource = _raceControl.VisiblePracticeCards;

        _refreshTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _refreshTimer.Tick += (_, _) => RefreshHeader();

        Loaded += (_, _) =>
        {
            RefreshHeader();
            _refreshTimer.Start();
        };

        Closed += (_, _) => _refreshTimer.Stop();
    }

    private void PopoutZoom_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_raceControl is null || !IsLoaded) return;
        _raceControl.SetPopoutZoom(e.NewValue);
        RefreshHeader();
    }
    private void PopoutHeaderZoom_Click(object sender, RoutedEventArgs e) { _raceControl.SetPopoutHeaderZoom(PopoutHeaderZoom.IsChecked == true); RefreshHeader(); }
    private void PopoutZoomSliderOut_Click(object sender, RoutedEventArgs e) => PopoutZoomSlider.Value -= 5;
    private void PopoutZoomSliderIn_Click(object sender, RoutedEventArgs e) => PopoutZoomSlider.Value += 5;

    internal void RefreshHeader()
    {
        SpectatorStandingsGrid.ItemsSource = _raceControl.SpectatorStandings;
        SpectatorProjectionGrid.ItemsSource = _raceControl.SpectatorRoundPositions;
        PopoutScreenRoot.LayoutTransform = System.Windows.Media.Transform.Identity;
        var z = _raceControl.PopoutZoom;
        SpectatorStandingsGrid.LayoutTransform = new System.Windows.Media.ScaleTransform(z,z);
        SpectatorProjectionGrid.LayoutTransform = new System.Windows.Media.ScaleTransform(z,z);
        SpectatorPracticeCards.LayoutTransform = new System.Windows.Media.ScaleTransform(z,z);
        var hz = _raceControl.IncludePopoutHeader ? z : 1;
        SpectatorHeader.LayoutTransform = new System.Windows.Media.ScaleTransform(hz,hz);
        PopoutHeaderZoom.IsChecked = _raceControl.IncludePopoutHeader;
        SpectatorNextRaceStrip.ShowStrip = _raceControl.ShowSpectatorNext;
        SpectatorOverallColumn.Width = new GridLength(_raceControl.ShowSpectatorOverall ? 390 : 0);
        var selectedColumns = _raceControl.SpectatorColumns;
        foreach (var col in SpectatorStandingsGrid.Columns)
        {
            var id = Models.DashboardColumnCatalog.ColumnId(col.Header?.ToString() ?? "");
            col.Visibility = selectedColumns.Contains(id) ? Visibility.Visible : Visibility.Collapsed;
            if (selectedColumns.Contains(id)) col.DisplayIndex = selectedColumns.ToList().IndexOf(id);
        }
        if (PopoutZoomSlider.Value != _raceControl.PopoutZoom * 100) PopoutZoomSlider.Value = _raceControl.PopoutZoom * 100;
        var practice = _raceControl.SpectatorIsPractice;
        SpectatorTrackRecordStrip.Show(practice ? null : _raceControl.SpectatorTrackRecordNotice);
        RaceBoard.Visibility = practice ? Visibility.Collapsed : Visibility.Visible;
        SpectatorPracticeCards.Visibility = practice ? Visibility.Visible : Visibility.Collapsed;
        PracticeEmptyText.Visibility = practice && _raceControl.VisiblePracticeCards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var showIdentity = _raceControl.ShowSpectatorHeader;
        var showClock = !practice && _raceControl.ShowSpectatorClock;
        SpectatorHeader.Visibility = showIdentity || showClock ? Visibility.Visible : Visibility.Collapsed;
        SpectatorIdentityPanel.Visibility = showIdentity ? Visibility.Visible : Visibility.Collapsed;
        SpectatorClockPanel.Visibility = showClock ? Visibility.Visible : Visibility.Collapsed;
        SpectatorIdentityColumn.Width = new GridLength(showIdentity ? 1 : 0, GridUnitType.Star);
        SpectatorClockColumn.Width = new GridLength(showClock ? 1 : 0, GridUnitType.Star);
        SpectatorClockPanel.BorderThickness = new Thickness(showIdentity && showClock ? 1 : 0, 0, 0, 0);
        var details = _raceControl.SpectatorHeader;
        RaceHeaderText.Text = details.ClassName;
        RaceSubheaderText.Text = details.Detail;
        RaceSubheaderText.Visibility = string.IsNullOrEmpty(details.Detail) ? Visibility.Collapsed : Visibility.Visible;
        SpectatorRoundText.Text = details.Round;
        SpectatorHeatText.Text = details.Heat;
        SpectatorRaceNumberText.Text = details.RaceNumber;
        SpectatorTopLabels.Visibility = showIdentity && !string.IsNullOrEmpty(details.Round) ? Visibility.Visible : Visibility.Collapsed;
        SpectatorRaceNumberText.Visibility = showIdentity && !string.IsNullOrEmpty(details.RaceNumber) ? Visibility.Visible : Visibility.Collapsed;
        if (practice) return;
        ClockCaptionText.Text = _raceControl.SpectatorBetweenRaceCountdown ? Localization.UiLanguage.T("NEXT RACE IN") : _raceControl.SpectatorShowsLapProgress ? "LAP PROGRESS" : "MASTER CLOCK";
        MasterClockText.Text = _raceControl.SpectatorMasterClock;
        ProjectionInfoText.Text = _raceControl.SpectatorProjectionText;
    }
}
