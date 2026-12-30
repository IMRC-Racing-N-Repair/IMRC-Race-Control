using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IMRCRaceControl.Models;
using IMRCRaceControl.Services;

namespace IMRCRaceControl;

public partial class SpectatorDashboardWindow
{
    internal static void ExportClassSectionsPreview(string output)
    {
        var settings = SettingsService.CreateDefaults();
        settings.WebShowOverallPosition = true;
        settings.SpectatorVisibleColumns = ["LAPS", "LAST LAP", "BEST LAP", "CLOCK", "PACE"];
        void Stage(string name) => File.AppendAllText(Path.Combine(output, "RentalPreviewProgress.txt"),
            $"{DateTimeOffset.UtcNow:O} | SPECTATOR-{name}{Environment.NewLine}");
        var race = new MainWindow(settings,
            new SettingsService(Path.Combine(output, "preview-settings.json")),
            new RaceControlDatabaseService(Path.Combine(output, "preview.db")),
            previewOnly: true, previewTrace: Stage);
        var drivers = new[]
        {
            (Name:"Riley Jones",Class:"Grom Off-Road",Color:"#FFD600",Position:1),
            (Name:"Casey Lane",Class:"GT12 - On-Road",Color:"#00C6C6",Position:1),
            (Name:"Avery Brooks",Class:"Grom Off-Road",Color:"#FFD600",Position:2)
        };
        for(var i=0;i<drivers.Length;i++)
        {
            var driver=drivers[i];
            race.Standings.Add(new StandingRow
            {
                CarNumber=i+1,Position=driver.Position,DriverName=driver.Name,ClassName=driver.Class,
                ClassColor=driver.Color,ScoringGroupId=driver.Class,IsCheckedIn=i!=2,Clock="4:52.0"
            });
            race.RoundProjectionRows.Add(new RoundProjectionRow
            {
                Key=driver.Name,DriverName=driver.Name,ClassName=driver.Class,ClassColor=driver.Color,
                ProjectedPosition=driver.Position,PaceFinish="36/5:03.140"
            });
        }
        var screen=new SpectatorDashboardWindow(race) {Width=1300,Height=650,ShowInTaskbar=false};
        try
        {
            Stage("SHOW");
            screen.Show();
            screen.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Loaded);
            Stage("SHOWN");
            screen.UpdateLayout();
            static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
            {
                for(var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
                {
                    var child=VisualTreeHelper.GetChild(parent,i);
                    yield return child;
                    foreach(var nested in Descendants(child))yield return nested;
                }
            }
            foreach(var grid in new[]{screen.SpectatorStandingsGrid,screen.SpectatorProjectionGrid})
            {
                var names=Descendants(grid).OfType<TextBlock>().Select(t=>t.Text).ToList();
                foreach(var group in drivers.Select(d=>d.Class).Distinct())
                    if(names.Count(n=>n==group)!=1)throw new InvalidDataException("Class must appear once as a section heading.");
                if(drivers.Any(d=>!names.Contains(d.Name) || names.Contains(d.Name+" • "+d.Class)))
                    throw new InvalidDataException("Driver cells should contain only driver names.");
            }
            var headerWidth = screen.Width;
            screen._refreshTimer.Stop();
            if (screen.RaceHeaderText.FontSize < screen.MasterClockText.FontSize * 1.5)
                throw new InvalidDataException("Spectator class name must be substantially larger than the clock.");
            screen.RaceHeaderText.Text = "2wd Sct — Long Class Name";
            screen.RaceSubheaderText.Text = "";
            screen.RaceSubheaderText.Visibility = Visibility.Collapsed;
            screen.SpectatorRoundText.Text = "Q1";
            screen.SpectatorHeatText.Text = "HEAT 1";
            screen.SpectatorRaceNumberText.Text = "RACE #2";
            screen.SpectatorTopLabels.Visibility = Visibility.Visible;
            screen.SpectatorRaceNumberText.Visibility = Visibility.Visible;
            screen.ClockCaptionText.Text = "LAP PROGRESS";
            screen.MasterClockText.Text = "Laps 999/999";
            foreach (var width in new[] { 1600d, 1050d })
            foreach (var zoom in new[] { 1d, 1.5d })
            {
                screen.Width = width;
                screen.SpectatorHeader.LayoutTransform = new ScaleTransform(zoom, zoom);
                screen.UpdateLayout();
                var header = screen.SpectatorHeader;
                Rect Bounds(FrameworkElement element) =>
                    element.TransformToAncestor(header).TransformBounds(new Rect(element.RenderSize));
                var identity = Bounds(screen.RaceHeaderText);
                var clock = Bounds(screen.MasterClockText);
                var round = Bounds(screen.SpectatorRoundText);
                var heat = Bounds(screen.SpectatorHeatText);
                var raceNumber = Bounds(screen.SpectatorRaceNumberText);
                var middle = header.ActualWidth / 2;
                if (identity.IsEmpty || clock.IsEmpty || identity.Left < 0 || identity.Right > middle + 1 ||
                    clock.Left < middle - 1 || clock.Right > header.ActualWidth + 1 || header.ActualHeight > 120 ||
                    Math.Abs((identity.Left + identity.Right) / 2 - header.ActualWidth / 4) > 12 ||
                    Math.Abs((clock.Left + clock.Right) / 2 - header.ActualWidth * 3 / 4) > 12 ||
                    round.Left > 12 || round.Bottom > identity.Top + 1 ||
                    Math.Abs((heat.Left + heat.Right) / 2 - middle) > 2 || heat.Bottom > identity.Top + 1 ||
                    raceNumber.Right < header.ActualWidth - 12 || raceNumber.Top < clock.Bottom - 1)
                    throw new InvalidDataException("Spectator class, clock, round, heat and race number must fit their respective header positions.");
            }
            screen.Width = headerWidth;
            screen.SpectatorHeader.LayoutTransform = Transform.Identity;
            screen.RefreshHeader();
            screen.UpdateLayout();
            var shot=new RenderTargetBitmap((int)Math.Ceiling(screen.ActualWidth),(int)Math.Ceiling(screen.ActualHeight),96,96,PixelFormats.Pbgra32);
            shot.Render(screen);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(shot));
            using (var file=File.Create(Path.Combine(output,"Combined-Class-Displays.png"))) png.Save(file);
            race.CheckSpectatorPracticeTransition(screen);
            Stage("PRACTICE-TRANSITION-PASSED");
        }
        finally {screen.Close(); race.Close();}
    }
}
