using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using IMRCRaceControl.Controls;
using IMRCRaceControl.Core;
using System.Collections.ObjectModel;
using System.Text.Json;
using IMRCRaceControl.Models;

namespace IMRCRaceControl;

public partial class MainWindow
{
    // Test the real second-screen window, practice toggle, held result and
    // updated lineup in the same isolated application used by the UI checks.
    internal void CheckSpectatorPracticeTransition(SpectatorDashboardWindow screen)
    {
        void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException("Spectator practice transition: " + message);
        }
        var completedClass = new ClassDefinition { Name = "Finished stock" };
        var firstClass = new ClassDefinition { Name = "Original next" };
        var changedClass = new ClassDefinition { Name = "Reordered next" };
        foreach (var cls in new[] { completedClass, firstClass, changedClass }) Classes.Add(cls);
        EventSessionDefinition Session(ClassDefinition cls, int order, EventSessionStatus progress) => new()
        {
            ClassId = cls.Id, ClassName = cls.Name, Name = cls.Name + " Q1",
            SessionType = SessionType.Qualifying, Round = 1, Heat = 1,
            QueueOrder = order, RaceNumber = order, ProgressStatus = progress,
            Entrants = [new SessionEntrant { CarNumber = 1, DriverId = "practice-check-"+order, DriverName = cls.Name+" driver" }]
        };
        var completed = Session(completedClass, 1, EventSessionStatus.Completed);
        var skipped = Session(completedClass, 2, EventSessionStatus.Skipped);
        var originalNext = Session(firstClass, 3, EventSessionStatus.Planned);
        var reordered = Session(changedClass, 4, EventSessionStatus.Planned);
        var ev = new RaceDayEventDefinition { Name = "Practice display test",
            ClassIds = [completedClass.Id, firstClass.Id, changedClass.Id],
            Sessions = [completed, skipped, originalNext, reordered] };
        Events.Add(ev);
        _activeEvent = ev;
        _loadedSession = completed;
        _spectatorDashboardWindow = screen;
        MainTabs.SelectedItem = EventTab;
        try
        {
            var snapshot = BuildWebSnapshot();
            _finishedSpectatorFrame = new(SpectatorRaceHeader, SpectatorRaceSubheader,
                SpectatorHeaderDetails.ForSession(completed), ev.Name, SessionType.Qualifying,
                "0:00", "COMPLETE", "", "", "",
                new ObservableCollection<StandingRow>(Standings),
                new ObservableCollection<RoundProjectionRow>(RoundProjectionRows), snapshot);
            screen.RefreshHeader();
            Assert(screen.RaceHeaderText.Text == completedClass.Name && screen.RaceBoard.Visibility == Visibility.Visible,
                "completed results remain held before practice");
            _betweenRaceCountdown = new RaceDirectorCountdown(Environment.TickCount64, 120);
            PracticeToggleButton_Click(PracticeToggleButton, new RoutedEventArgs());
            Assert(_practiceActive && _finishedSpectatorFrame is null && _betweenRaceCountdown is null,
                "starting open practice clears held results and cancels the countdown");
            Assert(screen.SpectatorPracticeCards.Visibility == Visibility.Visible &&
                screen.RaceBoard.Visibility == Visibility.Collapsed && screen.RaceHeaderText.Text == "PRACTICE" &&
                screen.PracticeEmptyText.Visibility == Visibility.Visible,
                "open practice appears immediately, even without drivers");
            Assert(MainTabs.SelectedItem == EventTab && QualRoundBuilderPanel.IsEnabled && !RaceTab.IsEnabled,
                "the director remains on the event page and can edit the lineup");
            PracticeCards.Add(new PracticeCardViewModel { DriverName = "Practice driver" });
            RefreshVisiblePracticeCards();
            originalNext.QueueOrder = 4;
            reordered.QueueOrder = 3;
            reordered.Entrants[0].DriverName = "Edited lineup driver";
            RefreshRaceDayQueue();
            screen.RefreshHeader();
            Assert(screen.RaceHeaderText.Text == "PRACTICE" && screen.PracticeEmptyText.Visibility == Visibility.Collapsed,
                "lineup edits and a practice card do not switch away from practice");
            using (var web = JsonDocument.Parse(BuildWebSnapshot()))
                Assert(web.RootElement.GetProperty("practice").GetBoolean() &&
                    web.RootElement.GetProperty("className").GetString() == "PRACTICE",
                    "LAN board prioritizes practice");
            EndPracticeTimingAndShowNextRace();
            Assert(!_practiceActive && _loadedSession?.Id == reordered.Id && _raceEngine.State == RaceState.Ready &&
                reordered.ProgressStatus == EventSessionStatus.Loaded && completed.ProgressStatus == EventSessionStatus.Completed &&
                skipped.ProgressStatus == EventSessionStatus.Skipped,
                "practice stop prepares the new first pending race without starting it or altering finished results");
            Assert(screen.RaceBoard.Visibility == Visibility.Visible &&
                screen.SpectatorPracticeCards.Visibility == Visibility.Collapsed && screen.RaceHeaderText.Text == changedClass.Name &&
                Standings.Any(row => row.DriverName == "Edited lineup driver") && MainTabs.SelectedItem == EventTab,
                "second screen immediately shows edited lineup while director stays on event page");
            using (var web = JsonDocument.Parse(BuildWebSnapshot()))
                Assert(!web.RootElement.GetProperty("practice").GetBoolean() &&
                    web.RootElement.GetProperty("className").GetString() == changedClass.Name,
                    "LAN board follows stop transition");
        }
        finally
        {
            _practiceTimer.Stop();
            _practiceActive = false;
            PracticeCards.Clear();
            RefreshVisiblePracticeCards();
            _spectatorDashboardWindow = null;
        }
    }

    private void CheckPracticeCardLayout(string output)
    {
        var originalColumns = _settings.PracticeCardsPerRow;
        try
        {
            foreach (var columns in new[] { 4, 5, 6 })
            {
                _settings.PracticeCardsPerRow = columns;
                PracticeCards.Clear();
                for (var i = 0; i < columns; i++) PracticeCards.Add(new PracticeCardViewModel());
                RefreshVisiblePracticeCards();
                if (PracticeGridColumns != columns || PracticeGridRows != 1)
                    throw new InvalidDataException("Practice must use full height for one row.");
                PracticeCards.Add(new PracticeCardViewModel());
                RefreshVisiblePracticeCards();
                if (PracticeGridRows != 2)
                    throw new InvalidDataException("Practice must add a row at the selected column limit.");
                PracticeCards.RemoveAt(PracticeCards.Count - 1);
                RefreshVisiblePracticeCards();
                if (PracticeGridRows != 1)
                    throw new InvalidDataException("Practice must restore full height after a driver leaves.");
            }
        }
        finally
        {
            PracticeCards.Clear();
            _settings.PracticeCardsPerRow = originalColumns;
            RefreshVisiblePracticeCards();
        }

        var card = new PracticeCardViewModel { DriverName = "Practice test" };
        card.ResolveDriver("practice-driver", "Practice test", "Red Stock", "stock", "#EF5350");
        for (var i = 1; i <= 30; i++)
            card.AddLap(new PracticeLapEntry { LapNumber = i, LapTime = TimeSpan.FromSeconds(5) });
        var template = (DataTemplate)Application.Current.FindResource("SharedPracticeCardTemplate");
        var content = new ContentControl { Content = card, ContentTemplate = template,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        var host = new Window { Width = 390, Height = 650, Content = content, ShowInTaskbar = false };
        try
        {
            host.Show();
            void Layout()
            {
                host.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.Loaded);
                host.UpdateLayout();
            }
            Layout();
            var surface = Visuals(content).OfType<PracticeCardSurface>().Single();
            var scroll = Visuals(surface).OfType<ScrollViewer>().Single(v => v.Name == "PracticeLapScroll");
            var last = Visuals(surface).OfType<TextBlock>().Single(t=>t.Name=="PracticeLastValue");
            if(last.FontSize<36)throw new InvalidDataException("Practice LAST timing is not prominent.");
            var classLabel = Visuals(surface).OfType<TextBlock>().Single(t => t.Name == "PracticeClassName");
            if (classLabel.Text != "Red Stock" || classLabel.FontSize != 17 || classLabel.TextAlignment != TextAlignment.Center || Grid.GetColumnSpan(classLabel) != 2)
                throw new InvalidDataException("Practice card class must be visible, centered across the entire header and readable.");
            card.ResolveDriver("", "Unknown driver");
            Layout();
            if (classLabel.Text != "Unknown") throw new InvalidDataException("Unassigned practice card must show Unknown.");
            card.ResolveDriver("practice-driver", "Practice test", "Red Stock", "stock", "#EF5350");
            Layout();
            if (classLabel.Text != "Red Stock") throw new InvalidDataException("Class label did not update after driver assignment.");
            var name = Visuals(surface).OfType<TextBlock>().Single(t=>t.Name=="PracticeDriverName");
            var outline = Visuals(surface).OfType<Border>().Single(b=>b.Name=="PracticeNameOutline");
            var glow = Visuals(content).OfType<Border>().Single(b=>b.Name=="PracticeGlowLayer");
            if (glow.Effect is not System.Windows.Media.Effects.DropShadowEffect)
                throw new InvalidDataException("Class glow must be isolated in a static layer.");
            for (DependencyObject? node = name; node is not null; node = VisualTreeHelper.GetParent(node))
                if (node is UIElement el && el.Effect is not null)
                    throw new InvalidDataException("Practice text is being rasterized by an ancestor effect.");
            card.IsLastPassing = false;
            Layout();
            var origin = name.TranslatePoint(new Point(0, 0), surface);
            var nameSize = name.RenderSize;
            var thickness = outline.BorderThickness;
            if (outline.Opacity != 0)
                throw new InvalidDataException("Inactive crossing outline must be invisible.");
            card.IsLastPassing = true;
            Layout();
            var moved = (name.TranslatePoint(new Point(0, 0), surface) - origin).Length;
            var resized = Math.Max(Math.Abs(name.RenderSize.Width - nameSize.Width), Math.Abs(name.RenderSize.Height - nameSize.Height));
            if (outline.Opacity != 1 || outline.BorderBrush is not SolidColorBrush crossing || crossing.Color.A == 0 ||
                outline.BorderThickness != thickness || resized > 0.01 || moved > 0.01 || name.Text != "Practice test")
                throw new InvalidDataException($"Crossing cue: opacity={outline.Opacity}, brush={outline.BorderBrush}, size={nameSize}->{name.RenderSize}, moved={moved}, text={name.Text}.");
            card.IsLastPassing = false;
            Layout();
            if (outline.Opacity != 0 || Math.Abs(name.RenderSize.Width - nameSize.Width) > 0.01 ||
                Math.Abs(name.RenderSize.Height - nameSize.Height) > 0.01)
                throw new InvalidDataException("Crossing outline did not clear without a layout shift.");
            if (card.VisibleStats.Single(s=>s.Label==PracticeStatCatalog.Top2Consecutive).Value != 10.0.ToString("0.000"))
                throw new InvalidDataException("Top 2 must show the sum only, not the lap-number suffix.");

            var full = scroll.ViewportHeight;
            if (full < 260) throw new InvalidDataException($"Full practice card has insufficient lap history space: {full}.");
            host.Height = 330;
            Layout();
            var shortHeight = scroll.ViewportHeight;
            if (shortHeight >= full - 100) throw new InvalidDataException("Practice history did not shorten when another row was needed.");
            host.Height = 650;
            Layout();
            if (Math.Abs(scroll.ViewportHeight - full) > 3) throw new InvalidDataException("Practice history did not restore its full height.");
            var items = Visuals(scroll).OfType<ItemsControl>().First();
            var lapTexts=Visuals(items).OfType<TextBlock>().ToList();
            if(!lapTexts.Any(t=>t.Text=="Lap 30" && t.FontSize>=15) ||
               !lapTexts.Any(t=>t.Text=="5.000" && t.FontSize>=17))
                throw new InvalidDataException("Practice lap history is not using larger readable text.");
            if (items.Items[0] is not PracticeLapEntry newest || newest.LapNumber != 30 ||
                items.Items[29] is not PracticeLapEntry oldest || oldest.LapNumber != 1)
                throw new InvalidDataException("Practice card must display newest laps first.");
            card.AddLap(new PracticeLapEntry { LapNumber = 31, LapTime = TimeSpan.FromSeconds(4) });
            Layout();
            if (items.Items[0] is not PracticeLapEntry latest || latest.LapNumber != 31)
                throw new InvalidDataException("New practice lap did not appear at the top.");
            SavePracticeCardPreview(output, template);
            File.WriteAllText(Path.Combine(output,"Practice-Layout-Checks.txt"),
                "PASS: 4/5/6-column thresholds, one/two/one row, full-height history, compact history, centered live class label, isolated class glow, fixed name outline, combined Top 2 without lap suffix, and live newest-first laps.");
        }
        finally { host.Close(); }

        static IEnumerable<DependencyObject> Visuals(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var nested in Visuals(child)) yield return nested;
            }
        }
    }


    private static void SavePracticeCardPreview(string output, DataTemplate template)
    {
        // Render the actual shared WPF template, not a design mockup.
        var preview = new UniformGrid { Rows = 1, Columns = 5, Width = 1231, Height = 354 };
        preview.SetResourceReference(Panel.BackgroundProperty, "DashboardBackgroundBrush");
        var samples = new[]
        {
            ("Aaron Patterson", "2wd Sct", "#B078E8", new[]{3.565,3.591,3.510,3.502}),
            ("Benton", "Edm Stock", "#00BFAE", new[]{3.556,3.537,3.507,3.502}),
            ("Billy", "Sportsman", "#EF5350", new[]{3.576,3.537,3.533,3.503}),
            ("Unknown driver", "", "", new[]{3.598,3.506,3.506}),
            ("Unknown driver", "", "", new[]{3.595,3.506,3.507})
        };
        for (var i = 0; i < samples.Length; i++)
        {
            var item = samples[i];
            var card = new PracticeCardViewModel { DriverName = item.Item1 };
            card.ResolveDriver(i < 3 ? "practice-preview-" + i : "", item.Item1, item.Item2, i < 3 ? "preview-class-" + i : null, item.Item3);
            for (var j = 0; j < item.Item4.Length; j++)
                card.AddLap(new PracticeLapEntry { LapNumber = j+1, LapTime = TimeSpan.FromSeconds(item.Item4[j]) });
            card.IsLastPassing = i < 2;
            preview.Children.Add(new ContentControl { Content = card, ContentTemplate = template,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch });
        }
        preview.Measure(new Size(1231, 354));
        preview.Arrange(new Rect(0, 0, 1231, 354));
        preview.UpdateLayout();
        var bitmap = new RenderTargetBitmap(2462, 708, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(preview);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(output, "Practice-Cards-Preview.png"));
        encoder.Save(stream);
    }
}
