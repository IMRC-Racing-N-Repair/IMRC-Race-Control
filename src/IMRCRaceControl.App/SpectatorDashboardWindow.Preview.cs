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
            var originalTitle = screen.RaceHeaderText.Text;
            var originalSubtitle = screen.RaceSubheaderText.Text;
            var originalClock = screen.MasterClockText.Text;
            screen._refreshTimer.Stop();
            screen.RaceHeaderText.Text = "Q1  •  RACE 2  •  HEAT 1";
            screen.RaceSubheaderText.Text = "2wd Sct Q1 — Long Class Name";
            screen.ClockCaptionText.Text = "LAP PROGRESS";
            screen.MasterClockText.Text = "Laps 999/999";
            foreach (var width in new[] { 1600d, 1050d })
            foreach (var zoom in new[] { 1d, 1.5d })
            {
                screen.Width = width;
                screen.SpectatorHeader.LayoutTransform = new ScaleTransform(zoom, zoom);
                screen.UpdateLayout();
                var header = screen.SpectatorHeader;
                var identity = screen.RaceHeaderText.TransformToAncestor(header).TransformBounds(new Rect(screen.RaceHeaderText.RenderSize));
                var clock = screen.MasterClockText.TransformToAncestor(header).TransformBounds(new Rect(screen.MasterClockText.RenderSize));
                if (identity.IsEmpty || clock.IsEmpty || identity.Left < 0 || identity.Right > clock.Left ||
                    clock.Right > header.ActualWidth + 1 || header.ActualHeight > 100)
                    throw new InvalidDataException("Spectator header does not fit both race identity and clock in a compact row.");
            }
            screen.Width = headerWidth;
            screen.SpectatorHeader.LayoutTransform = Transform.Identity;
            screen.RaceHeaderText.Text = originalTitle;
            screen.RaceSubheaderText.Text = originalSubtitle;
            screen.MasterClockText.Text = originalClock;
            screen.RefreshHeader();
            screen.UpdateLayout();
            var shot=new RenderTargetBitmap((int)Math.Ceiling(screen.ActualWidth),(int)Math.Ceiling(screen.ActualHeight),96,96,PixelFormats.Pbgra32);
            shot.Render(screen);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(shot));
            using var file=File.Create(Path.Combine(output,"Combined-Class-Displays.png"));
            png.Save(file);
        }
        finally {screen.Close(); race.Close();}
    }
}
