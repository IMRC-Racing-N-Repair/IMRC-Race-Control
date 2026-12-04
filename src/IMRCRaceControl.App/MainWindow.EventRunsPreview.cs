using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IMRCRaceControl.Models;
using IMRCRaceControl.Services;

namespace IMRCRaceControl;

public partial class MainWindow
{
    internal static void CheckDashboardStartupPreview(string output)
    {
        void Stage(string name) => File.AppendAllText(Path.Combine(output, "RentalPreviewProgress.txt"),
            $"{DateTimeOffset.UtcNow:O} | DASHBOARD-{name}{Environment.NewLine}");
        if (Application.Current.TryFindResource("DashboardCenteredCellTextStyle") is not Style sharedStyle ||
            sharedStyle.TargetType != typeof(TextBlock))
            throw new InvalidDataException("Dashboard text style must be accessible to both sibling tables.");
        var main = new MainWindow(SettingsService.CreateDefaults(),
            new SettingsService(Path.Combine(output, "preview-settings.json")),
            new RaceControlDatabaseService(Path.Combine(output, "preview.db")),
            previewOnly: true, previewTrace: Stage);
        try
        {
            var grid = main.FindName("RoundProjectionGrid") as DataGrid;
            // Inspect the actual projection columns rather than a duplicate test template.
            // Find the grid by its identifying headers if the XAML name changes.
            grid ??= FindProjectionGrid(main);
            var currentStyle = Application.Current.TryFindResource("ProjectionCurrentTextStyle") as Style;
            if (currentStyle is null || !ReferenceEquals(currentStyle.BasedOn, sharedStyle))
                throw new InvalidDataException("Projection text must use the shared centered style.");
            foreach (var name in new[] { "POS", "PACE / FINISH", "PACE GAP" })
            {
                if (grid.Columns.SingleOrDefault(c => Equals(c.Header, name)) is not DataGridTextColumn column)
                    throw new InvalidDataException($"Projection column {name} is missing.");
                var expected = name == "POS"
                    ? Application.Current.TryFindResource("ProjectionPositionTextStyle") as Style
                    : currentStyle;
                if (expected is null || !ReferenceEquals(column.ElementStyle, expected))
                    throw new InvalidDataException($"Projection column {name} does not use its shared centered style.");
                if (name == "POS" && (!ReferenceEquals(expected.BasedOn, currentStyle) || column.Width.Value < 48 ||
                    !expected.Setters.OfType<Setter>().Any(setter => setter.Property == TextBlock.FontSizeProperty && setter.Value is double size && size >= 16) ||
                    !expected.Setters.OfType<Setter>().Any(setter => setter.Property == FrameworkElement.MarginProperty && setter.Value is Thickness margin && margin.Left >= 3 && margin.Right >= 3)))
                    throw new InvalidDataException("Projection position must be larger, centered and padded.");
            }
            // A detached DataGridCell has no presentation resource scope and
            // does not reliably evaluate its style triggers. Test the actual
            // generated cells and text blocks in a hosted projection grid.
            var racer = new RoundProjectionRow { Key = "live", DriverName = "Hayden Johnson",
                ProjectedPosition = 1, PaceFinish = "8/0:54.021", PaceGapDisplay = "—", IsCurrentHeat = true };
            var historical = new RoundProjectionRow { Key = "past", DriverName = "Aaron Patterson",
                ProjectedPosition = 2, PaceFinish = "8/0:54.073", PaceGapDisplay = "+0.052" };
            ((Panel)grid.Parent).Children.Remove(grid);
            grid.DataContext = main;
            grid.ItemsSource = new[] { racer, historical };
            grid.EnableRowVirtualization = false;
            grid.EnableColumnVirtualization = false;
            var host = new Window { Width = 405, Height = 260, Content = grid, ShowInTaskbar = false };
            try
            {
                ThemeService.Apply(AppTheme.Thanksgiving);
                host.Show();
                void Layout()
                {
                    host.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.Loaded);
                    host.UpdateLayout();
                }
                Layout();
                CheckRow(racer, "WarnBrush");
                CheckRow(historical, "DashboardTextBrush");
                racer.IsCurrentHeat = false;
                historical.IsCurrentHeat = true;
                Layout();
                CheckRow(racer, "DashboardTextBrush");
                CheckRow(historical, "WarnBrush");

                // Exercise the original movement-number requirement in a narrow panel.
                historical.MovementState = "UP";
                historical.MovementDisplay = "UP 2";
                Layout();
                CheckMovement(historical, "+2", "DashboardPositionUpBrush");
                historical.MovementState = "DOWN";
                historical.MovementDisplay = "DOWN 2";
                Layout();
                CheckMovement(historical, "-2", "DashboardPositionDownBrush");
                var shot = new RenderTargetBitmap((int)Math.Ceiling(host.ActualWidth), (int)Math.Ceiling(host.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                shot.Render(host);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(shot));
                using (var file = File.Create(Path.Combine(output, "Live-Round-Position.png"))) png.Save(file);

                void CheckMovement(RoundProjectionRow item, string expectedBadge, string brush)
                {
                    var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(item);
                    var badge = Descendants(row).OfType<TextBlock>().Single(t => t.Name == "MovementBadgeText");
                    var name = Descendants(row).OfType<TextBlock>().Single(t => t.Name == "MovementDriverText");
                    var border = Descendants(row).OfType<Border>().Single(t => t.Name == "MovementNameHighlight");
                    if (badge.Visibility != Visibility.Visible || badge.Text != expectedBadge ||
                        badge.FontSize < 12 || badge.Margin.Top < 3 || badge.Margin.Right < 4 ||
                        border.Background is not SolidColorBrush actual ||
                        actual.Color != ((SolidColorBrush)host.FindResource(brush)).Color)
                        throw new InvalidDataException("Movement badge must be readable, inset and preserve its highlight.");
                    var nameEnd = name.TranslatePoint(new Point(name.ActualWidth, 0), border).X;
                    var badgeStart = badge.TranslatePoint(new Point(0, 0), border).X;
                    if (nameEnd > badgeStart + 1)
                        throw new InvalidDataException("Movement badge overlaps the driver name.");
                }

                void CheckRow(RoundProjectionRow item, string resource)
                {
                    if (grid.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row)
                        throw new InvalidDataException("Projection row was not realized: " + item.DriverName);
                    var expected = (SolidColorBrush)host.FindResource(resource);
                    var cells = Descendants(row).OfType<DataGridCell>().ToList();
                    if (cells.Count != 4)
                        throw new InvalidDataException("Projection row must contain four realized cells.");
                    foreach (var cell in cells)
                    {
                        var text = Descendants(cell).OfType<TextBlock>()
                            .FirstOrDefault(t => t.Visibility == Visibility.Visible && !string.IsNullOrEmpty(t.Text));
                        if (text is null || text.Foreground is not SolidColorBrush actual ||
                            actual.Color != expected.Color || text.VerticalAlignment != VerticalAlignment.Center)
                            throw new InvalidDataException($"Projection {item.DriverName} / {cell.Column.Header}: expected {expected.Color} and centered text, got {text?.Foreground} / {text?.VerticalAlignment}.");
                        var center = text.TranslatePoint(new Point(0, text.ActualHeight / 2), cell).Y;
                        if (Math.Abs(center - cell.ActualHeight / 2) > 3)
                            throw new InvalidDataException($"Projection {cell.Column.Header} text is not visually centered: {center} vs {cell.ActualHeight / 2}.");
                        if (Equals(cell.Column.Header, "DRIVER") &&
                            (text.Text != item.DriverName || text.TextTrimming != TextTrimming.None ||
                             !Descendants(cell).OfType<Viewbox>().Any(v => v.StretchDirection == StretchDirection.DownOnly)))
                            throw new InvalidDataException("Full driver names must fit without ellipsis.");
                    }
                }
            }
            finally { host.Close(); }
            main.CheckEventRoundsDivider();
            main.CheckPracticeCardLayout(output);
            main.CheckWebsiteConnectionPreview();
            CheckSettingsLayoutPreview(output);
            CheckThemedReleaseDialogs(output);
            main.CheckCompactDisplayPreview(output);
            main.CheckDriverProfilesPreview(output);
            CheckEventDeletionConfirmationPreview(output);
            main.CheckEventWorkspacePreview(output);
            File.WriteAllText(Path.Combine(output, "Dashboard-Startup-Checks.txt"),
                "PASS: real dashboard XAML initializes; centered and padded projection columns resolve; current-heat text follows the theme and resets for historical rows; Website Connection panel, Track Details registration shortcut, independent practice interval and pause, header indicator and custom announcement keybinds validated.");
        }
        finally { main.Close(); }
        Controls.NextRaceStrip.CheckResponsiveLayout(output);

        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var nested in Descendants(child)) yield return nested;
            }
        }

        static DataGrid FindProjectionGrid(DependencyObject root)
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                var item = queue.Dequeue();
                if (item is DataGrid data && data.Columns.Any(c => Equals(c.Header, "PACE GAP"))) return data;
                foreach (var child in LogicalTreeHelper.GetChildren(item).OfType<DependencyObject>())
                    queue.Enqueue(child);
            }
            throw new InvalidDataException("Qualifying projection grid was not found.");
        }
    }

    private static void CheckCustomAnnouncementsPreview(Dialogs.SettingsDialog dialog)
    {
        var saved = new AppSettings();
        var keys = new[] { System.Windows.Input.Key.F1, System.Windows.Input.Key.F2,
            System.Windows.Input.Key.F3, System.Windows.Input.Key.F4, System.Windows.Input.Key.F5 };
        for (var i = 0; i < keys.Length; i++)
        {
            if (dialog.FindName($"CustomAnnouncement{i + 1}Text") is not TextBox field)
                throw new InvalidDataException("Missing custom announcement field.");
            field.Text = $"  Message {i + 1}  ";
        }
        saved.CustomAnnouncementMessages = dialog.CustomAnnouncementMessages;
        for (var i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            if (!TryGetCustomAnnouncement(saved, key, System.Windows.Input.ModifierKeys.None, false, false, out var text) ||
                text != $"Message {i + 1}")
                throw new InvalidDataException("Incorrect custom announcement key mapping.");
            if (TryGetCustomAnnouncement(saved, key, System.Windows.Input.ModifierKeys.Control, false, false, out _) ||
                TryGetCustomAnnouncement(saved, key, System.Windows.Input.ModifierKeys.None, true, false, out _) ||
                TryGetCustomAnnouncement(saved, key, System.Windows.Input.ModifierKeys.None, false, true, out _))
                throw new InvalidDataException("Custom announcement must ignore modifiers, auto-repeat and editing.");
        }
        saved.CustomAnnouncementMessages[0] = " ";
        if (TryGetCustomAnnouncement(saved, keys[0], System.Windows.Input.ModifierKeys.None, false, false, out _) ||
            TryGetCustomAnnouncement(saved, System.Windows.Input.Key.S, System.Windows.Input.ModifierKeys.None, false, false, out _) ||
            TryGetCustomAnnouncement(saved, System.Windows.Input.Key.F6, System.Windows.Input.ModifierKeys.None, false, false, out _))
            throw new InvalidDataException("Blank messages or unrelated keys must not trigger speech.");
        // Opening Settings again restores all five persisted values.
        var reopened = new Dialogs.SettingsDialog(saved);
        try
        {
            if (!reopened.CustomAnnouncementMessages.SequenceEqual(saved.CustomAnnouncementMessages.Select(m => m.Trim())))
                throw new InvalidDataException("Custom announcements did not reload into settings.");
        }
        finally { reopened.Close(); }
    }

    // No real registrations, credentials, disk writes or HTTP calls in the UI check.
    private void CheckWebsiteConnectionPreview()
    {
        var oldSettings = _settings.OnlinePublishing;
        var oldPanel = _onlinePanel;
        var settings = new OnlinePublishingSettings { OnlineTrackId = "preview", ProtectedUploadKey = "preview-only",
            Enabled = true, UploadIntervalSeconds = 600, PublicTrackSlug = "preview-custom-slug" };
        var panel = new Controls.WebsiteConnectionPanel();
        var dialog = new Dialogs.SettingsDialog(_settings);
        try
        {
            _settings.OnlinePublishing = settings;
            _onlinePanel = panel;
            ReadSavedOnlineSettingsIntoPanel();
            dialog.WebsiteConnectionContent = panel;
            dialog.SelectWebsiteConnection();
            if (dialog.FindName("WebsiteConnectionTab") is not TabItem tab || !tab.IsSelected ||
                !ReferenceEquals(dialog.WebsiteConnectionContent, panel) ||
                panel.OnlineIntervalText.Text != "600" || panel.OnlineCompletedOnlyCheck.IsChecked == true || !panel.OnlineIntervalText.IsEnabled)
                throw new InvalidDataException("Website Connection must open directly in Settings with the saved interval.");
            if (dialog.FindName("OnlineTrackInfoButton") is not Button ||
                panel.FindName("OnlineRegisterButton") is not null ||
                panel.FindName("OnlineUploadKeyBox") is not null ||
                panel.FindName("OnlineEnableArchiveButton") is not null ||
                OnlineTrackPageText.Text != "https://live.shopimrc.com/preview-custom-slug" ||
                !OnlineTrackPageLink.IsEnabled || !OnlineTestConnectionButton.IsEnabled ||
                panel.OnlinePausePracticeCheck.IsChecked == true)
                throw new InvalidDataException("Track registration, public URL and practice pause must be separated from upload settings.");
            var previousMainTab = MainTabs.SelectedItem;
            var previousTrackTab = TrackInfoTabs.SelectedItem;
            OpenOnlineTrackDetails();
            if (MainTabs.SelectedItem != TrackInfoTab || TrackInfoTabs.SelectedItem != TrackDetailsTab)
                throw new InvalidDataException("Track Info shortcut must select Track Details.");
            MainTabs.SelectedItem = previousMainTab;
            TrackInfoTabs.SelectedItem = previousTrackTab;
            dialog.WebsiteConnectionContent = null;
            dialog.WebsiteConnectionContent = panel; // same panel may be opened repeatedly
            foreach (var value in new[] { "0", "601", "1.5", "" })
            {
                panel.OnlineIntervalText.Text = value;
                try { ReadOnlineDataOptions(settings); }
                catch (ArgumentException) { continue; }
                throw new InvalidDataException("Website upload interval accepted invalid input: " + value);
            }
            panel.OnlineIntervalText.Text = "1";
            ReadOnlineDataOptions(settings);
            if (settings.UploadIntervalSeconds != 1 || settings.CompletedRacesOnly)
                throw new InvalidDataException("One-second live upload choice was not applied.");
            panel.OnlineCompletedOnlyCheck.IsChecked = true;
            panel.OnlinePausePracticeCheck.IsChecked = true;
            panel.OnlineIntervalText.Text = "30";
            ReadOnlineDataOptions(settings);
            if (!settings.CompletedRacesOnly || !settings.PracticeUploadsPaused || !panel.OnlineIntervalText.IsEnabled || settings.UploadIntervalSeconds != 30)
                throw new InvalidDataException("Race results-only and a practice interval must work together.");
            panel.OnlineIntervalText.Text = "601";
            try { ReadOnlineDataOptions(settings); throw new InvalidDataException("Results-only mode accepted an invalid practice interval."); }
            catch (ArgumentException) { }
            ReadSavedOnlineSettingsIntoPanel();
            if (panel.OnlineCompletedOnlyCheck.IsChecked != true || panel.OnlinePausePracticeCheck.IsChecked != true || panel.OnlineIntervalText.Text != "30")
                throw new InvalidDataException("Both upload options must reload independently.");
            CheckCustomAnnouncementsPreview(dialog);
            if (dialog.FindName("PracticeLapSpeechMirrorCheck") is not CheckBox practice ||
                dialog.FindName("PracticeLapSpeechEnabledCheck") is not CheckBox audio ||
                dialog.FindName("RaceFinishGraceSlider") is not Slider grace ||
                dialog.FindName("AllowMainsTrackRecordsCheck") is not CheckBox mains)
                throw new InvalidDataException("Missing Race Director or synchronized practice controls.");
            practice.IsChecked = true;
            if (audio.IsChecked != true || !dialog.PracticeLapAnnouncementsEnabled)
                throw new InvalidDataException("Practice announcement setting did not synchronize to Audio.");
            audio.IsChecked = false;
            if (practice.IsChecked != false)
                throw new InvalidDataException("Audio announcement setting did not synchronize to Practice.");
            grace.Value = 60; mains.IsChecked = true;
            if (dialog.RaceFinishGraceSeconds != 60 || !dialog.AllowMainsTrackRecords || grace.Minimum != 5)
                throw new InvalidDataException("Race Director finish and record controls are not bound.");
            if (tab.Width < 175)
                throw new InvalidDataException("Settings navigation is too narrow for Website Connection.");
            void ColorIs(Color color, string state)
            {
                if (HeaderWebsiteIcon.Foreground is not SolidColorBrush brush || brush.Color != color)
                    throw new InvalidDataException("Website indicator color mismatch: " + state);
            }
            _onlineConnected = true;
            UpdateWebsiteIndicator();
            ColorIs(Color.FromRgb(53,199,111), "connected");
            SetOnlineTransferring(true);
            ColorIs(Color.FromRgb(53,199,111), "uploading");
            if (_headerWebsiteState != Core.WebsiteConnectionState.Uploading)
                throw new InvalidDataException("Upload indicator did not enter the pulsing state.");
            settings.Enabled = false;
            UpdateWebsiteIndicator();
            ColorIs(Color.FromRgb(255,149,50), "paused");
            if (HeaderWebsiteIcon.Opacity != 1)
                throw new InvalidDataException("Pause must stop the upload pulse.");
            _onlineConnected = false;
            _onlineTransferring = false;
            settings.Enabled = true;
            UpdateWebsiteIndicator();
            ColorIs(Color.FromRgb(229,59,59), "disconnected");
        }
        finally
        {
            dialog.WebsiteConnectionContent = null;
            dialog.Close();
            _settings.OnlinePublishing = oldSettings;
            _onlinePanel = oldPanel;
            _onlineConnected = false;
            _onlineTransferring = false;
            _onlineConnecting = false;
            _onlineConnectionFailed = false;
            UpdateWebsiteIndicator();
        }
    }

    internal static void CheckCompactRunRow(DataGrid grid, Func<object,bool> isRun, Func<object,bool> isSingle)
    {
        static IEnumerable<DataGridRow> Rows(DependencyObject parent)
        {
            for(var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {
                var child=VisualTreeHelper.GetChild(parent,i);
                if(child is DataGridRow row)yield return row;
                else foreach(var nested in Rows(child))yield return nested;
            }
        }

        var rows=Rows(grid).ToList();
        var run=rows.Single(r=>isRun(r.Item));
        var single=rows.First(r=>isSingle(r.Item));
        if(Math.Abs(run.ActualHeight-single.ActualHeight)>1)
            throw new InvalidDataException("Combined and regular race rows must have the same height.");
    }

    internal static void ExportEventRunsPreview(string output, RaceDayEventDefinition raceEvent)
    {
        void Stage(string name) => File.AppendAllText(Path.Combine(output, "RentalPreviewProgress.txt"),
            $"{DateTimeOffset.UtcNow:O} | EVENT-RUNS-{name}{Environment.NewLine}");
        Stage("CREATE-DASHBOARD");
        var main = new MainWindow(SettingsService.CreateDefaults(),
            new SettingsService(Path.Combine(output, "preview-settings.json")),
            new RaceControlDatabaseService(Path.Combine(output, "preview.db")),
            previewOnly: true, previewTrace: Stage) { _activeEvent = raceEvent };
        Stage("REFRESH-SCHEDULE");
        main.RefreshPlannedSessions();
        Stage("SCHEDULE-REFRESHED");
        var grid=main.PlannedSessionGrid;
        ((Panel)grid.Parent).Children.Remove(grid);
        grid.DataContext=main;
        var preview=new Window {Title="Event Rounds / Mains",Width=1024,Height=500,Content=grid,ShowInTaskbar=false};
        try
        {
            Stage("SHOW-GRID");
            preview.Show();
            preview.UpdateLayout();
            main.FitEventSessionColumns();
            preview.UpdateLayout();
            Stage("GRID-SHOWN");
            var classWidth = main.EventSessionClassColumn.Width;
            var nameWidth = main.EventSessionNameColumn.Width;
            main.FitEventSessionColumns();
            if (main.EventSessionClassColumn.Width != classWidth || main.EventSessionNameColumn.Width != nameWidth)
                throw new InvalidDataException("Repeated event column fitting did not converge.");
            foreach(var property in new[]{nameof(EventRunRow.RaceNumber),nameof(EventRunRow.RacerCount),nameof(EventRunRow.ClassDisplay)})
            {
                Stage("SORT-" + property);
                main._eventSessionSortProperty=property;
                main._eventSessionSortDirection=ListSortDirection.Descending;
                main.ApplyEventSessionSort();
                var rows=grid.Items.Cast<EventRunRow>().ToList();
                var index=rows.FindIndex(r=>r.IsCombinedHeader);
                if(index<0 || rows[index].RoundRaceCount!=1 ||
                    !rows.Skip(index+1).Take(2).All(r=>r.IsCombinedChild) ||
                    rows.Count(r=>r.IsCombinedChild)!=2 || rows[index].RacerCount!=2)
                    throw new InvalidDataException("Combined run must count once and remain next to its class rows when sorted.");
                grid.SelectedItem=rows[index+2];
                if(!ReferenceEquals(main.SelectedPlannedSession,rows[index+2].Session))
                    throw new InvalidDataException("Selecting an indented class must select its saved heat.");
            }
            main._eventSessionSortProperty=nameof(EventRunRow.RaceNumber);
            main._eventSessionSortDirection=ListSortDirection.Ascending;
            main.ApplyEventSessionSort();
            grid.SelectedItem=null;
            preview.UpdateLayout();
            CheckCompactRunRow(grid,item=>item is EventRunRow {IsCombinedHeader:true},
                item=>item is EventRunRow {IsCombinedHeader:false,IsCombinedChild:false});
            Stage("RENDER");
            var shot=new RenderTargetBitmap((int)Math.Ceiling(preview.ActualWidth),(int)Math.Ceiling(preview.ActualHeight),96,96,PixelFormats.Pbgra32);
            shot.Render(preview);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(shot));
            using var file=File.Create(Path.Combine(output,"Combined-Event-Rounds.png"));
            png.Save(file);
        }
        finally { preview.Close(); main.Close(); }
        Stage("DONE");
    }
}
