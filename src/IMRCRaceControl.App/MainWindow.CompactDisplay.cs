using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using IMRCRaceControl.Core;
using IMRCRaceControl.Services;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private bool _compactDesktopLayout;
    internal bool IsPreviewOnly => _previewOnly;

    private void InitializeDesktopDisplay()
    {
        if (!_previewOnly)
            DesktopWindowScale.Attach(this, MainDpiRoot, ApplyCompactDesktopLayout);
    }

    private void ApplyCompactDesktopLayout(bool compact)
    {
        if (_compactDesktopLayout == compact) return;
        _compactDesktopLayout = compact;
        HeaderBrandLogo.Width = compact ? 145 : 165;
        HeaderBrandLogo.Height = compact ? 48 : 64;
        RaceSelectorPanel.Width = compact ? 350 : 365;
        RaceClockColumn.Width = new GridLength(compact ? 120 : 145);
        DashboardRaceHeader.Padding = new Thickness(compact ? 6 : 9);
        RaceSidePanelContentHost.Width = compact ? 310 : 390;
        foreach (var button in RaceSideTabs.Children.OfType<Button>())
            button.Height = compact ? 42 : 62;
        RefreshLapCorrectionAvailability();
    }

    // A real WPF measure/arrange pass at the equivalent of a 720p client
    // area under 150% desktop scaling. The Windows release workflow runs it.
    private void CheckCompactDisplayPreview(string output)
    {
        var layout = DesktopDisplayLayout.Resolve(1.5, 1.5, 1245, 620);
        MainDpiRoot.LayoutTransform = new ScaleTransform(layout.ScaleX, layout.ScaleY);
        ApplyCompactDesktopLayout(layout.Compact);
        MainTabs.SelectedItem = RaceTab;
        RaceNoEventMessage.Visibility = Visibility.Collapsed;
        RaceDashboardContent.Visibility = Visibility.Visible;
        MainNextRaceStrip.PreviewProvider = () => new NextRacePreview("NEXT UP · Race 2 · 2wd Sct · Q1, Heat 1/1", "1  Benton     •     2  Aaron Patterson") { RaceNumber=2, ClassName="2wd Sct" };
        QueueCurrentStatusText.Text = "Current: Losi Nascar";
        QueueCompactNextText.Text = "Next Up: 2wd Sct";
        QueueCompactNextText.Visibility = Visibility.Visible;
        FastestSessionText.Text = "Fastest: 5.251 Joshua Charles (L3)";
        MinWidth = 0;
        MinHeight = 0;
        Width = 1245d / 1.5 + 16;
        Height = 620d / 1.5 + 40;
        ShowInTaskbar = false;
        Show();
        Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
        UpdateLayout();
        if (RaceSidePanelContentHost.Width != 310 || DriverLapCorrectionPanel.Visibility != Visibility.Collapsed ||
            StandingsGrid.ActualWidth < 550 || DriverLapGrid.ActualHeight < 75 ||
            RaceSideTabs.Children.OfType<Button>().Any(button => button.ActualHeight > 43))
            throw new InvalidDataException("Compact 720p dashboard is not providing usable race, lap and control space.");
        var lastButton = RaceSideTabs.Children.OfType<Button>().Last();
        var lastBounds = lastButton.TransformToAncestor(RaceSideTabs).TransformBounds(new Rect(lastButton.RenderSize));
        if (lastBounds.Bottom > RaceSidePanelHost.ActualHeight + 1)
            throw new InvalidDataException("Compact dashboard clips the REPORTS button.");
        if (QueueCompactNextText.Foreground is not SolidColorBrush nextBrush ||
            FastestSessionText.Foreground is not SolidColorBrush fastestBrush || nextBrush.Color != fastestBrush.Color)
            throw new InvalidDataException("Compact next race must use the fastest-lap warning color.");
        var originalClock = RaceClockText.Text;
        foreach (var clock in new[] { "Laps 0/50", "Laps 999/999", "COMPLETE", "-120", "4:52.0" })
        {
            RaceClockText.Text = clock;
            UpdateLayout();
            var textBounds = RaceClockText.TransformToAncestor(RaceClockFit).TransformBounds(new Rect(RaceClockText.RenderSize));
            if (textBounds.IsEmpty || textBounds.Left < -1 || textBounds.Right > RaceClockFit.ActualWidth + 1 ||
                RaceClockFit.ActualWidth > RaceClockColumn.ActualWidth + 1)
                throw new InvalidDataException($"Compact race clock clips '{clock}'.");
        }
        RaceClockText.Text = originalClock;
        UpdateLayout();
        File.WriteAllText(Path.Combine(output,"Compact-720p-Layout-Checks.txt"),
            "PASS: compact physical-pixel display at 720p / 150%, usable standings and driver lap table, all four side controls, matching warning color, uncut lap progress and clock states.");
    }
}
