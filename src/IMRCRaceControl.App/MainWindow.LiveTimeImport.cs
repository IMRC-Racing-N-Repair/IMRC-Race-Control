using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Input;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using IMRCRaceControl.Services;
using IMRCRaceControl.Models;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private sealed record LiveTimeReviewChoice(LiveTimeDecision Decision, bool ForAll);

    private void OpenLiveTimeImport(Window owner, string? initialPath = null, bool rcsp = false)
    {
        var dialog=new Window
        {
            Owner=owner,Title=rcsp ? "Import RC Scoring Pro data" : "Import LiveTime data",Width=Math.Min(700, SystemParameters.WorkArea.Width * 0.95),SizeToContent=SizeToContent.Height,MaxHeight=SystemParameters.WorkArea.Height*0.90,
            WindowStartupLocation=WindowStartupLocation.CenterOwner
        };
        var panel=new StackPanel {Margin=new Thickness(20)};
        var content = new Grid();
        content.Children.Add(new ScrollViewer { Content=panel, VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
        dialog.Content = content;
        panel.Children.Add(new TextBlock {Text=rcsp ? "IMPORT RC SCORING PRO" : "IMPORT LIVETIME DATA",FontSize=22,FontWeight=FontWeights.Bold});
        panel.Children.Add(new TextBlock
        {
            Text=rcsp ? "Select the tracks, drivers, classes, transponders, completed races and scored laps to import. RCSP history is reconstructed from Advantage ADT tables and reviewed before saving." : "Open a LiveTime backup, then select the categories you want to import. The buttons show how many records are in the backup.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,12)
        });

        string? sourcePath=null, referencePath=null;
        LiveTimeImportSource? source=null, scoped=null;
        HashSet<string> selectedVenues = new(StringComparer.OrdinalIgnoreCase);
        HashSet<long>? selectedDrivers = null, selectedClasses = null;
        List<TrackProfile> venuePlan = [];
        List<RaceDayEventDefinition> eventPlan = [];
        List<LiveTimeEventUpdate> historyUpdates = [];
        LiveTimeImportReview? importReview = null;
        LiveTimeHistoryReview? preparedHistory = null;
        CancellationTokenSource? workCancellation = null;
        bool retryPreviewNeeded = false;
        var reviewChoices = new Dictionary<string,LiveTimeDecision>(StringComparer.OrdinalIgnoreCase);
        LiveTimeRosterPlan? plan=null;
        var choices=new WrapPanel();
        var select=new Button {Content=rcsp ? "CHOOSE RCSP BACKUP ZIP…" : "CHOOSE LIVETIME DATABASE…"};
        var reference=new Button {Content="REFERENCE FOR OLDER BACKUPS…", Visibility=rcsp ? Visibility.Collapsed : Visibility.Visible};
        choices.Children.Add(select);choices.Children.Add(reference);panel.Children.Add(choices);
        var sourceLabel=new TextBlock {Text="No backup selected.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,9,0,4)};
        var status=new TextBlock {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,8)};
        panel.Children.Add(sourceLabel);
        var unlockPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 4) };
        var passwordBox = new PasswordBox { MaxLength = 512, MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Stretch };
        unlockPanel.Children.Add(new Label { Content = "Backup password or _unlock key", Target = passwordBox });
        var unlockRow = new DockPanel { LastChildFill = true };
        var unlock = new Button { Content = "UNLOCK & PREVIEW", Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(unlock, Dock.Right);
        unlockRow.Children.Add(unlock);
        unlockRow.Children.Add(passwordBox);
        unlockPanel.Children.Add(unlockRow);
        var unlockFile = new Button { Content = "CHOOSE UNLOCK KEY FILE…", HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 5, 0, 0) };
        unlockPanel.Children.Add(unlockFile);
        unlockPanel.Children.Add(new TextBlock
        {
            Text = "Race Control does not save your password or create a decrypted copy on disk.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0)
        });
        panel.Children.Add(unlockPanel);
        var scopeLabel = new TextBlock { TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,8,0,4) };
        var scopeButtons = new WrapPanel { Margin=new Thickness(0,0,0,4) };
        var chooseTracks = new Button { Content="CHOOSE TRACKS…", Visibility=Visibility.Collapsed };
        var chooseDrivers = new Button { Content="CHOOSE DRIVERS…", Visibility=Visibility.Collapsed };
        var chooseClasses = new Button { Content="CHOOSE CLASSES…", Visibility=Visibility.Collapsed };
        scopeButtons.Children.Add(chooseTracks);
        scopeButtons.Children.Add(chooseDrivers);
        scopeButtons.Children.Add(chooseClasses);
        panel.Children.Add(scopeLabel);
        panel.Children.Add(scopeButtons);
        var categories = new WrapPanel { Margin = new Thickness(0, 8, 0, 4), IsEnabled = false };
        var toggles = new[]
        {
            AddCategory("Drivers", LiveTimeRosterSelection.Drivers),
            AddCategory("Classes", LiveTimeRosterSelection.Classes),
            AddCategory("Class assignments", LiveTimeRosterSelection.ClassAssignments),
            AddCategory("Personal transponders", LiveTimeRosterSelection.Transponders),
            AddCategory("Class settings", LiveTimeRosterSelection.ClassSettings),
            AddCategory("Events & races", LiveTimeRosterSelection.None)
        };
        var eventToggle = toggles[^1].Control;
        var eventList = new ListBox { SelectionMode = SelectionMode.Multiple, DisplayMemberPath = nameof(LiveTimeEventHistory.Label),
            MaxHeight = 175 };
        var eventSelector = new Expander { Content = eventList, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 8) };
        var optionsHint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) };
        optionsHint.Text = "Enable Events & races to import completed results and track records. Driver and class choices affect the roster; saved race results keep their original lineups.";
        panel.Children.Add(categories);
        panel.Children.Add(optionsHint);
        panel.Children.Add(eventSelector);
        var assignHome = new CheckBox { Visibility=Visibility.Collapsed, Margin=new Thickness(0,4,0,8) };
        var destinationHint = new TextBlock { Visibility=Visibility.Collapsed, TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,0,8) };
        panel.Children.Add(assignHome); panel.Children.Add(destinationHint);
        panel.Children.Add(status);

        (ToggleButton Control, TextBlock Count, string Label, LiveTimeRosterSelection Option) AddCategory(
            string label, LiveTimeRosterSelection option)
        {
            var count = new TextBlock { Text = "—", FontSize = 21, FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center };
            var content = new StackPanel();
            content.Children.Add(count);
            content.Children.Add(new TextBlock { Text = label, TextAlignment = TextAlignment.Center });
            var button = new ToggleButton { Content = content, IsEnabled = false };
            button.SetResourceReference(FrameworkElement.StyleProperty, "ImportCategoryButtonStyle");
            AutomationProperties.SetName(button, label);
            categories.Children.Add(button);
            return (button, count, label, option);
        }

        void SetCategoryCounts(bool resetEvents)
        {
            var import = scoped;
            var roster = import is null ? null : LiveTimeVenueSelection.FilterRoster(import.Roster, selectedDrivers, selectedClasses);
            int[] counts = roster is null ? [] : [
                roster.Drivers.Count, roster.Classes.Count, roster.Entries.Count,
                LiveTimeRosterMerge.CountPersonalTransponders(roster),
                roster.Classes.Count(c => c.MinimumLapSeconds.HasValue || c.Timing is not null),
                import!.History.Count];
            for (var i = 0; i < toggles.Length; i++)
            {
                var (control, count, label, _) = toggles[i];
                count.Text = roster is null ? "—" : counts[i].ToString("N0");
                control.IsEnabled = roster is not null && counts[i] > 0;
                if (resetEvents) control.IsChecked = roster is not null && counts[i] > 0 && i < 4;
                AutomationProperties.SetName(control, roster is null ? label : $"{label}: {count.Text} available");
            }
            if (!resetEvents) return;
            eventList.ItemsSource = import?.History;
            eventList.SelectAll();
            eventSelector.IsExpanded = false;
            eventSelector.Visibility = Visibility.Collapsed;
        }
        var actions=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
        var commit=new Button {Content="IMPORT SELECTED",IsEnabled=false};
        var close=new Button {Content="CLOSE",IsCancel=true};
        var retryPreview = new Button { Content="RETRY PREVIEW", Visibility=Visibility.Collapsed };
        actions.Children.Add(retryPreview);actions.Children.Add(commit);actions.Children.Add(close);panel.Children.Add(actions);
        var stageText = new TextBlock { Margin=new Thickness(0,8,0,12), TextWrapping=TextWrapping.Wrap };
        var progress = new ProgressBar { Height=8 };
        AutomationProperties.SetName(progress, "LiveTime import progress");
        var progressContent = new StackPanel();
        progressContent.Children.Add(new TextBlock { Text="LIVETIME IMPORT", FontSize=18, FontWeight=FontWeights.Bold });
        progressContent.Children.Add(stageText);
        progressContent.Children.Add(progress);
        var cancelWork = new Button { Content="CANCEL", Visibility=Visibility.Collapsed, Margin=new Thickness(0,12,0,0), HorizontalAlignment=HorizontalAlignment.Right };
        progressContent.Children.Add(cancelWork);
        cancelWork.Click += (_, _) =>
        {
            if (workCancellation is { } active)
            {
                cancelWork.IsEnabled = false;
                stageText.Text = "Canceling…";
                active.Cancel();
            }
        };
        var progressCard = new Border { Child=progressContent, Padding=new Thickness(20), Margin=new Thickness(20),
            Width=320, HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Center,
            BorderThickness=new Thickness(1), CornerRadius=new CornerRadius(6) };
        progressCard.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        progressCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        var progressOverlay = new Border { Background=new SolidColorBrush(Color.FromArgb(150,0,0,0)),
            Child=progressCard, Visibility=Visibility.Collapsed };
        content.Children.Add(progressOverlay);

        var busy=false;
        bool HasImportChanges() => plan?.HasChanges == true || eventPlan.Count > 0 || historyUpdates.Count > 0 ||
            venuePlan.Count > 0 || importReview?.Links.Count > 0;
        bool HasPendingReview() => importReview?.Pending.Count > 0;
        void SetBusy(bool value, string stage = "")
        {
            stageText.Text = stage;
            progress.IsIndeterminate = value;
            progressOverlay.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            busy=value;select.IsEnabled=reference.IsEnabled=close.IsEnabled=unlock.IsEnabled=unlockFile.IsEnabled=passwordBox.IsEnabled=!value;
            categories.IsEnabled=!value && scoped is not null;
            chooseTracks.IsEnabled = !value;
            chooseDrivers.IsEnabled = !value && scoped?.Roster.Drivers.Count > 0;
            chooseClasses.IsEnabled = !value && scoped?.Roster.Classes.Count > 0;
            eventSelector.IsEnabled = !value;
            assignHome.IsEnabled = !value;
            retryPreview.Visibility = retryPreviewNeeded && scoped is not null && !value ? Visibility.Visible : Visibility.Collapsed;
            cancelWork.Visibility = value && workCancellation is not null ? Visibility.Visible : Visibility.Collapsed;
            cancelWork.IsEnabled = workCancellation?.IsCancellationRequested == false;
            commit.IsEnabled=!value && (HasImportChanges() || HasPendingReview());
            commit.Content = HasPendingReview() ? "REVIEW MATCHES & IMPORT…" : "IMPORT SELECTED";
        }
        dialog.Closing+=(_,e)=>{if(busy)e.Cancel=true;else passwordBox.Clear();};

        string? Pick(string title)
        {
            var picker=new OpenFileDialog {Title=title,Filter=rcsp ? "RC Scoring Pro backup ZIP (*.zip)|*.zip|All files (*.*)|*.*" : "LiveTime database or backup (*.db;*.bak;*.sqlite)|*.db;*.bak;*.sqlite|All files (*.*)|*.*"};
            return picker.ShowDialog(dialog)==true ? picker.FileName : null;
        }

        async Task UpdatePreviewAsync(bool keepDecisions = false)
        {
            if (busy || scoped is not { } import) return;
            var driverSelection = selectedDrivers;
            var classSelection = selectedClasses;
            var selection = toggles.Where(t => t.Control.IsEnabled && t.Control.IsChecked == true)
                .Aggregate(LiveTimeRosterSelection.None, (selected, toggle) => selected | toggle.Option);
            var includeHistory = eventToggle.IsEnabled && eventToggle.IsChecked == true;
            eventSelector.Visibility = includeHistory ? Visibility.Visible : Visibility.Collapsed;
            var chosen = includeHistory ? eventList.SelectedItems.OfType<LiveTimeEventHistory>().ToList() : [];
            var chosenIds = chosen.Select(e => e.SourceId).ToList();
            var drivers = Drivers.ToList();
            var classes = Classes.ToList();
            var assignments = _driverAssignments.ToList();
            var events = Events.ToList();
            var rentalNumbers = _settings.RentalTransponders.Inventory.Select(t => t.Number).ToList();
            var savedTrack = _settings.Track;
            var canAssignHome = includeHistory && !string.IsNullOrWhiteSpace(savedTrack.Name);
            assignHome.Content=$"Assign selected events to {savedTrack.Name} (my configured track)";
            assignHome.Visibility=destinationHint.Visibility=canAssignHome ? Visibility.Visible : Visibility.Collapsed;
            var useHome=canAssignHome && assignHome.IsChecked==true;
            destinationHint.Text=useHome ? "Selected race history will use the configured track ID. Only continue if those races took place at this physical track." :
                "Keep the source venues separate. Their records will not publish as the configured online track unless assigned to it later.";
            if (!keepDecisions) reviewChoices.Clear();
            var knownTracks = _settings.ImportedTracks.Append(savedTrack).Concat(events.Select(e => e.Track).OfType<TrackProfile>()).ToList();
            var review = new LiveTimeImportReview(reviewChoices.ToDictionary(), _settings.LiveTimeImportLinks.ToDictionary());
            var venues = useHome ? chosen.Select(e=>e.Track?.Id ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase) : selectedVenues.ToHashSet(StringComparer.OrdinalIgnoreCase);
            retryPreviewNeeded = false;
            preparedHistory = null;
            plan = null; eventPlan = []; historyUpdates = []; venuePlan = []; importReview = null;
            using var cancellation = new CancellationTokenSource();
            workCancellation = cancellation;
            SetBusy(true, "Preparing the import preview…");
            var reporter = new Progress<string>(message =>
            {
                if (ReferenceEquals(workCancellation, cancellation) && !cancellation.IsCancellationRequested) stageText.Text = message;
            });
            Action<string> report = message => ((IProgress<string>)reporter).Report(message);
            try
            {
                var (rosterPlan, historyPlan, newVenues, lapCount, mergedLapCount) = await Task.Run(() =>
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    var rosterSelection = LiveTimeVenueSelection.FilterRoster(import.Roster, driverSelection, classSelection);
                    var roster = LiveTimeRosterMerge.PreviewReviewed(rosterSelection, drivers, classes, assignments, rentalNumbers,
                        selection, resolveForHistory: chosenIds.Count > 0, review, cancellation.Token, report);
                    var (newTracks, trackMap) = LiveTimeReviewedHistory.Tracks(import, venues, knownTracks, review, useHome ? savedTrack : null);
                    var history = LiveTimeReviewedHistory.Events(import, chosenIds, events, roster, trackMap, savedTrack, review,
                        assignToSavedTrack:useHome, deferLaps:true, cancellationToken:cancellation.Token, report:report);
                    var count = history.LapCount(history.Events.SelectMany(e => e.Sessions));
                    var mergeCount = history.LapCount(history.Updates.SelectMany(e => e.Sessions));
                    cancellation.Token.ThrowIfCancellationRequested();
                    return (roster, history, newTracks, count, mergeCount);
                });
                cancellation.Token.ThrowIfCancellationRequested();
                plan = rosterPlan;
                preparedHistory = historyPlan;
                eventPlan = historyPlan.Events;
                historyUpdates = historyPlan.Updates;
                venuePlan = newVenues;
                importReview = review;
                if (includeHistory)
                    eventSelector.Header = $"Choose events ({chosen.Count:N0} selected • {chosen.Sum(e => e.RaceCount):N0} completed races)";
                status.Text = review.Pending.Count > 0 ? $"{review.Pending.Count:N0} possible matches to review before importing." :
                    HasImportChanges() ? "Ready to import." :
                    selection == LiveTimeRosterSelection.None && !includeHistory ? "Select the categories to import." : "No new records to import with this selection.";
                if (rcsp && import.ImportWarnings.Count > 0)
                    status.Text += "\nRCSP DATA COVERAGE: " + string.Join(" ", import.ImportWarnings);
                if (venuePlan.Count > 0)
                    status.Text += $" Add {venuePlan.Count:N0} tracks to Track Info.";
                if (plan.ClassUpdates.Count > 0)
                    status.Text += $" Update settings on {plan.ClassUpdates.Count:N0} existing classes.";
                if (includeHistory)
                    status.Text += $" Add {eventPlan.Count:N0} events, {eventPlan.Sum(e => e.Sessions.Count):N0} completed races and {lapCount:N0} scored laps.";
                if (historyUpdates.Count > 0)
                    status.Text += $" Merge missing races or venue information into {historyUpdates.Count:N0} saved events ({mergedLapCount:N0} additional scored laps).";
                if (plan.SkippedMissingAssignments > 0)
                    status.Text += $" {plan.SkippedMissingAssignments:N0} assignments are missing a matching driver, class or existing assignment.";
                if (plan.Issues.Count > 0)
                    status.Text += $" {plan.Issues.Count:N0} conflicts or skipped items.";
            }
            catch (Exception ex)
            {
                plan = null;
                eventPlan = [];
                historyUpdates = [];
                importReview = null;
                venuePlan = [];
                preparedHistory = null;
                retryPreviewNeeded = true;
                status.Text = ex is OperationCanceledException ? "Preview canceled. No records were imported. Select Retry Preview to try again." : "Could not prepare the preview: " + ex.Message;
            }
            finally { workCancellation = null; SetBusy(false); }
        }

        retryPreview.Click += async (_, _) => await UpdatePreviewAsync(keepDecisions: true);
        foreach (var (control, _, _, _) in toggles)
        {
            control.Checked += async (_, _) => await UpdatePreviewAsync();
            control.Unchecked += async (_, _) => await UpdatePreviewAsync();
        }

        assignHome.Checked+=async (_,_)=>await UpdatePreviewAsync();
        assignHome.Unchecked+=async (_,_)=>await UpdatePreviewAsync();

        // Selecting many event rows in a large imported archive can produce dozens
        // of changes. Coalesce them into one background reconciliation pass.
        var eventPreviewDelay = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(220)
        };
        eventPreviewDelay.Tick += async (_, _) =>
        {
            eventPreviewDelay.Stop();
            await UpdatePreviewAsync();
        };
        eventList.SelectionChanged += (_, _) =>
        {
            eventPreviewDelay.Stop();
            if (!busy) eventPreviewDelay.Start();
        };
        dialog.Closed += (_, _) => eventPreviewDelay.Stop();

        void UpdateScopeLabels()
        {
            chooseTracks.Visibility = source?.Venues.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            chooseDrivers.Visibility = chooseClasses.Visibility = scoped is not null ? Visibility.Visible : Visibility.Collapsed;
            chooseDrivers.Content = selectedDrivers is null ? "CHOOSE DRIVERS…" : $"DRIVERS: {selectedDrivers.Count:N0} SELECTED…";
            chooseClasses.Content = selectedClasses is null ? "CHOOSE CLASSES…" : $"CLASSES: {selectedClasses.Count:N0} SELECTED…";
            var names = source?.Venues.Where(v => selectedVenues.Contains(v.Id)).Select(v => v.Name).ToList() ?? [];
            scopeLabel.Text = names.Count > 0 ? $"Tracks: {string.Join(", ", names)}" :
                source?.Venues.Count > 0 ? "Choose which tracks to import." : "";
        }

        async Task ApplyVenueSelectionAsync(HashSet<string> ids)
        {
            if (source is not { } import) return;
            selectedVenues = ids;
            selectedDrivers = selectedClasses = null;
            scoped = null;
            preparedHistory = null;
            retryPreviewNeeded = false;
            plan = null;
            eventPlan = [];
            historyUpdates = [];
            importReview = null;
            venuePlan = [];
            SetBusy(true, "Finding records for the selected tracks…");
            try
            {
                scoped = await Task.Run(() => LiveTimeVenueSelection.Scope(import, ids));
                // Keep backup venue identity unless the operator explicitly
                // chooses to assign selected historical events to the home track.
                assignHome.IsChecked=false;
                UpdateScopeLabels();
                SetCategoryCounts(resetEvents: true);
            }
            catch (Exception ex)
            {
                scoped = null;
                UpdateScopeLabels();
                SetCategoryCounts(resetEvents: true);
                status.Text = "Could not prepare the track selection: " + ex.Message;
            }
            finally { SetBusy(false); }
            await UpdatePreviewAsync();
        }

        async Task ChooseTracksAsync()
        {
            if (busy || source is not { } import) return;
            var checkedIds = scoped is null ? import.Venues.Select(v => v.Id) : selectedVenues;
            var title = import.Venues.Count(v => v.Track is not null) > 1 ? "Multiple Tracks Found" : "Choose Tracks";
            var chosen = PickLiveTimeItems(dialog, title,
                "Click a row to select or clear a track. The next screen shows only the selected tracks’ drivers, classes, and events.",
                import.Venues.Select(v => (v.Id, v.Label)), checkedIds, requireSelection: true);
            if (chosen is not null) await ApplyVenueSelectionAsync(chosen);
        }

        chooseTracks.Click += async (_, _) => await ChooseTracksAsync();
        chooseDrivers.Click += async (_, _) =>
        {
            if (busy || scoped is not { } import) return;
            var rows = import.Roster.Drivers.Select(d => (d.LocalId, $"{d.FirstName} {d.LastName}".Trim() +
                (string.IsNullOrWhiteSpace(d.Nickname) ? "" : $" ({d.Nickname})"))).OrderBy(x => x.Item2);
            var chosen = PickLiveTimeItems(dialog, "Choose Drivers", "Click a row to select or clear a driver for the roster.",
                rows, selectedDrivers ?? import.Roster.Drivers.Select(d => d.LocalId).ToHashSet());
            if (chosen is null) return;
            selectedDrivers = chosen;
            UpdateScopeLabels();
            SetCategoryCounts(resetEvents: false);
            await UpdatePreviewAsync();
        };
        chooseClasses.Click += async (_, _) =>
        {
            if (busy || scoped is not { } import) return;
            var chosen = PickLiveTimeItems(dialog, "Choose Classes", "Click a row to select or clear a class and its assignments and settings.",
                import.Roster.Classes.Select(c => (c.LocalId, c.Name)).OrderBy(x => x.Name),
                selectedClasses ?? import.Roster.Classes.Select(c => c.LocalId).ToHashSet());
            if (chosen is null) return;
            selectedClasses = chosen;
            UpdateScopeLabels();
            SetCategoryCounts(resetEvents: false);
            await UpdatePreviewAsync();
        };

        async Task PreviewAsync(byte[]? password = null)
        {
            if(sourcePath is not { } path)return;
            source=scoped=null;plan=null;eventPlan=[];historyUpdates=[];venuePlan=[];importReview=null;preparedHistory=null;retryPreviewNeeded=false;
            selectedVenues = new(StringComparer.OrdinalIgnoreCase);
            selectedDrivers = selectedClasses = null;
            SetBusy(true, password is null ? "Reading the backup…" : "Unlocking and reading the backup…");
            UpdateScopeLabels();
            SetCategoryCounts(resetEvents: true);
            if (password is null)
            {
                unlockPanel.Visibility = Visibility.Collapsed;
                passwordBox.Clear();
            }
            status.Text=password is null ? "Reading backup…" : "Unlocking and reading backup…";
            if (!rcsp && File.Exists(path) && new FileInfo(path).Length > LiveTimeBackupReader.MaxEncodedBytes)
                status.Text = $"Reading and checking large backup ({new FileInfo(path).Length / (1024d * 1024d):N0} MiB)… This can take several minutes. The source stays read-only.";
            sourceLabel.Text=Path.GetFileName(sourcePath)+(referencePath is null ? "" : $" • Reference: {Path.GetFileName(referencePath)}");
            try
            {
                source=await Task.Run(()=>rcsp ? RcspImportReader.ReadImport(path)
                    : password is null ? LiveTimeBackupReader.ReadImport(path,referencePath)
                    : LiveTimeBackupReader.ReadEncryptedImport(path,password));
                unlockPanel.Visibility = Visibility.Collapsed;
                UpdateScopeLabels();
            }
            catch (LiveTimeBackupPasswordRequiredException ex)
            {
                unlockPanel.Visibility = Visibility.Visible;
                status.Text = ex.Message;
            }
            catch(Exception ex) {status.Text=ex.Message;}
            finally
            {
                SetBusy(false);
                if (unlockPanel.Visibility == Visibility.Visible) passwordBox.Focus();
            }
            if (source is not { } import) return;
            if (import.Venues.Count > 1)
            {
                status.Text = "Choose tracks to see their import options.";
                await ChooseTracksAsync();
            }
            else
                await ApplyVenueSelectionAsync(import.Venues.Select(v => v.Id).ToHashSet(StringComparer.OrdinalIgnoreCase));
        }

        async Task UnlockAsync()
        {
            if (busy || sourcePath is null) return;
            using var secure = passwordBox.SecurePassword;
            if (secure.Length == 0) { status.Text = "Enter the backup password or unlock key."; return; }
            var pointer = Marshal.SecureStringToGlobalAllocUnicode(secure);
            var characters = new char[secure.Length];
            byte[]? key = null;
            try
            {
                Marshal.Copy(pointer, characters, 0, characters.Length);
                key = Encoding.UTF8.GetBytes(characters);
            }
            finally
            {
                Array.Clear(characters);
                Marshal.ZeroFreeGlobalAllocUnicode(pointer);
                passwordBox.Clear();
            }
            try { await PreviewAsync(key); }
            finally { if (key is not null) CryptographicOperations.ZeroMemory(key); }
        }
        unlock.Click += async (_, _) => await UnlockAsync();
        unlockFile.Click += async (_, _) =>
        {
            if (busy || sourcePath is null) return;
            var picker = new OpenFileDialog { Title = "Choose the unlock key for this backup",
                Filter = "LiveTime unlock key (*.livetime-key)|*.livetime-key|All files (*.*)|*.*" };
            if (picker.ShowDialog(dialog) != true) return;
            var key = new byte[99];
            try
            {
                using (var file = File.OpenRead(picker.FileName))
                {
                    if (file.Length != key.Length)
                        throw new InvalidDataException("Choose a valid LiveTime unlock key file.");
                    file.ReadExactly(key);
                }
                if (key[0] != (byte)'x' || key[1] != (byte)'\'' || key[^1] != (byte)'\'' ||
                    key.Skip(2).Take(96).Any(c => !Uri.IsHexDigit((char)c)))
                    throw new InvalidDataException("Choose a valid LiveTime unlock key file.");
                passwordBox.Clear();
                await PreviewAsync(key);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { status.Text = ex.Message; }
            finally { CryptographicOperations.ZeroMemory(key); }
        };
        passwordBox.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await UnlockAsync();
        };
        select.Click+=async (_,_)=>{if(Pick(rcsp ? "Select an RC Scoring Pro backup ZIP" : "Select a LiveTime database or backup") is { } path){sourcePath=path;referencePath=null;await PreviewAsync();}};
        reference.Click+=async (_,_)=>{if(Pick("Select an older backup from the same LiveTime installation") is { } path){referencePath=path;await PreviewAsync();}};
        commit.Click+=async (_,_) =>
        {
            if (busy || plan is null || !ApplicationUpdateAllowed) return;
            if (assignHome.Visibility==Visibility.Visible && assignHome.IsChecked==true &&
                MessageBox.Show(dialog,$"Import selected historical events into {_settings.Track.Name}? Confirm only if the selected races took place at this physical track. Matching events can be updated without duplicating races.",
                    "Confirm import destination",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            LiveTimeConflictAction? bulk = null;
            if (HasPendingReview())
            {
                while (importReview is { Pending.Count: > 0 } pending)
                {
                    var batch = pending.Pending.ToList();
                    for (int i = 0; i < batch.Count; i++)
                    {
                        var match = batch[i];
                        var eligible = match.Matches.Where(m => m.CanMerge).ToList();
                        if (bulk == LiveTimeConflictAction.Discard)
                            reviewChoices[match.Key] = new(LiveTimeConflictAction.Discard);
                        else if (bulk == LiveTimeConflictAction.Merge && eligible.Count == 1)
                            reviewChoices[match.Key] = new(LiveTimeConflictAction.Merge,eligible[0].Id);
                        else
                        {
                            var answer = ReviewLiveTimeConflict(dialog,match,i + 1,batch.Count);
                            if (answer is null)
                            {
                                await UpdatePreviewAsync();
                                status.Text = "Review canceled. No records were imported.";
                                return;
                            }
                            reviewChoices[match.Key] = answer.Decision;
                            if (answer.ForAll) bulk = answer.Decision.Action;
                        }
                    }
                    await UpdatePreviewAsync(keepDecisions:true);
                }
            }
            if (plan is not { } additions || !HasImportChanges() || !ApplicationUpdateAllowed) return;
            if (rcsp && source is { ImportWarnings.Count: > 0 } rcspSource &&
                MessageBox.Show(dialog,
                    "RC Scoring Pro backup coverage limitations:\n\n" +
                    string.Join("\n\n",rcspSource.ImportWarnings) +
                    "\n\nImport only the selected data with these limitations? A Race Control database backup will be created first.",
                    "Review RCSP import limitations",MessageBoxButton.YesNo,MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            if (preparedHistory is { DeferredLaps.Count: > 0 } historyToSave)
            {
                using var cancellation = new CancellationTokenSource();
                workCancellation = cancellation;
                SetBusy(true, "Preparing selected scored laps…");
                var reporter = new Progress<string>(message =>
                {
                    if (ReferenceEquals(workCancellation, cancellation) && !cancellation.IsCancellationRequested) stageText.Text = message;
                });
                try
                {
                    await Task.Run(() => historyToSave.MaterializeDeferredLaps(cancellation.Token,
                        message => ((IProgress<string>)reporter).Report(message)));
                    if (cancellation.IsCancellationRequested)
                    {
                        foreach (var session in historyToSave.DeferredLaps.Keys) session.Laps = [];
                        cancellation.Token.ThrowIfCancellationRequested();
                    }
                }
                catch (Exception ex)
                {
                    status.Text = ex is OperationCanceledException ? "Import canceled. No records were saved." : "Could not prepare scored laps: " + ex.Message;
                    return;
                }
                finally { workCancellation = null; SetBusy(false); }
            }
            var importedEvents = eventPlan;
            var mergedEvents = historyUpdates;
            var newVenues = venuePlan;
            var oldLinks = _settings.LiveTimeImportLinks;
            var updatedDrivers = new List<LiveTimeDriverUpdate>();
            var updatedEvents = new List<(LiveTimeEventUpdate Update, TrackProfile? OldTrack, List<string> OldClasses)>();
            SetBusy(true, "Saving the current race data…");
            _assigningHistoricalTrack=true;
            var applied=false;
            var updated = new List<(DriverClassAssignment Assignment, string PreviousTags)>();
            try
            {
                await WaitForTrackHistoryUploadAsync();
                await CaptureAndSaveSettingsAsync(true, backgroundWrite: true);
                stageText.Text = "Creating a backup of your Race Control data…";
                await Task.Run(() => DataProtectionService.BackupAsync(ApplicationDataPaths.DatabasePath,ApplicationDataPaths.BackupDirectory,true));
                stageText.Text = "Applying the selected records…";
                await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                applied=true;
                _settings.ImportedTracks.AddRange(newVenues);
                foreach(var driver in additions.Drivers)Drivers.Add(driver);
                foreach (var change in additions.DriverUpdates)
                {
                    updatedDrivers.Add(LiveTimeDriverUpdate.Snapshot(change.Driver));
                    change.Apply();
                }
                foreach(var cls in additions.Classes)Classes.Add(cls);
                foreach (var change in additions.ClassUpdates) change.After.ApplyTo(change.Class);
                foreach (var item in importedEvents) Events.Add(item);
                foreach (var change in mergedEvents)
                {
                    var ev = change.Event;
                    updatedEvents.Add((change,ev.Track,ev.ClassIds.ToList()));
                    ev.Track = change.Track;
                    ev.Sessions.AddRange(change.Sessions);
                    foreach (var cls in change.Sessions.Select(r => r.ClassId).Distinct())
                        if (!ev.ClassIds.Contains(cls)) ev.ClassIds.Add(cls);
                }
                _settings.LiveTimeImportLinks = new(oldLinks,StringComparer.OrdinalIgnoreCase);
                if (importReview is { } approvedReview)
                    foreach (var (key,id) in approvedReview.Links) _settings.LiveTimeImportLinks[key] = id;
                foreach(var assignment in additions.Assignments)_driverAssignments.Add(assignment);
                foreach (var fill in additions.TagFills)
                {
                    var assignment = _driverAssignments.FirstOrDefault(a => a.Id == fill.AssignmentId);
                    if (assignment is null)
                        throw new InvalidOperationException("An assignment changed after the preview. Reopen the import to preview it again.");
                    updated.Add((assignment, assignment.TransponderId));
                    assignment.TransponderId = fill.Transponders;
                }
                stageText.Text = "Saving the imported records…";
                await CaptureAndSaveSettingsAsync(true, backgroundWrite: true);
            }
            catch(Exception ex)
            {
                if(applied)
                {
                    foreach (var venue in newVenues) _settings.ImportedTracks.Remove(venue);
                    foreach (var change in updatedDrivers) change.Apply();
                    foreach(var driver in additions.Drivers)Drivers.Remove(driver);
                    foreach(var cls in additions.Classes)Classes.Remove(cls);
                    foreach (var change in additions.ClassUpdates) change.Before.ApplyTo(change.Class);
                    foreach (var item in importedEvents) Events.Remove(item);
                    foreach (var (change,oldTrack,oldClasses) in updatedEvents)
                    {
                        change.Event.Track = oldTrack;
                        change.Event.ClassIds = oldClasses;
                        foreach (var race in change.Sessions) change.Event.Sessions.Remove(race);
                    }
                    _settings.LiveTimeImportLinks = oldLinks;
                    _settings.Events = Events.ToList();
                    foreach(var assignment in additions.Assignments)_driverAssignments.Remove(assignment);
                    foreach (var (assignment, previous) in updated) assignment.TransponderId = previous;
                    _settings.Drivers=Drivers.ToList();_settings.Classes=Classes.ToList();
                    _settings.DriverClassAssignments=_driverAssignments.ToList();
                }
                if (preparedHistory is { } failedHistory)
                    foreach (var session in failedHistory.DeferredLaps.Keys) session.Laps = [];
                status.Text="Import did not complete: "+ex.Message;
                SetBusy(false);
                return;
            }
            finally { _assigningHistoricalTrack=false; }
            try
            {
                stageText.Text = "Refreshing the race and track views…";
                await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                DriverGrid.Items.Refresh();
                ClassGrid.Items.Refresh();
                UpdateClassDetail(_editingClass);
                RefreshAssignmentRows();
                RefreshEventSetupCollections();
                TrackRecordsPanel.Refresh();
                QueueAssignedTrackRecords();
            }
            finally { SetBusy(false); }
            await UpdatePreviewAsync();
            status.Text=$"Imported {additions.Drivers.Count} drivers, {additions.Classes.Count} classes and {additions.Assignments.Count} assignments. Updated transponders on {additions.TagFills.Count} existing assignments. Updated {additions.ClassUpdates.Count} existing class settings. Added {importedEvents.Count} events and {importedEvents.Sum(e => e.Sessions.Count)} completed races. Added {newVenues.Count} tracks. Merged {mergedEvents.Count} saved events and added {mergedEvents.Sum(e => e.Sessions.Count)} missing races.";
            FooterStatusText.Text=rcsp ? "Selected RC Scoring Pro data imported." : "Selected LiveTime data imported.";
        };
        if (initialPath is not null)
            dialog.Loaded += async (_, _) => { sourcePath = initialPath; await PreviewAsync(); };
        dialog.ShowDialog();
    }

    private static LiveTimeReviewChoice? ReviewLiveTimeConflict(Window owner, LiveTimeConflict conflict, int number, int count)
    {
        var dialog = new Window { Owner=owner, Title="Review LiveTime Match", SizeToContent=SizeToContent.Height,
            MaxHeight=SystemParameters.WorkArea.Height * .88, Width=Math.Min(640, SystemParameters.WorkArea.Width * .92),
            WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin=new Thickness(18) };
        dialog.Content = new ScrollViewer { Content=panel, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        panel.Children.Add(new TextBlock { Text=$"REVIEW LIVETIME MATCH  {number:N0} / {count:N0}", FontSize=20, FontWeight=FontWeights.Bold });
        panel.Children.Add(new TextBlock { Text=$"Incoming {conflict.Kind.ToLowerInvariant()}: {conflict.Incoming}",
            FontSize=15, TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,8,0,6) });
        panel.Children.Add(new TextBlock { Text=conflict.Detail, TextWrapping=TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text="Saved record", Margin=new Thickness(0,10,0,3) });
        var target = new ComboBox { ItemsSource=conflict.Matches, DisplayMemberPath=nameof(LiveTimeMatch.Label) };
        if (conflict.Matches.Count == 1) target.SelectedIndex=0;
        panel.Children.Add(target);
        panel.Children.Add(new TextBlock { Text="Discard incoming leaves saved records in place. No changes are saved until review is complete.",
            TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,8,0,8) });
        LiveTimeReviewChoice? answer = null;
        var actions = new WrapPanel();
        var batch = new WrapPanel();
        panel.Children.Add(actions);
        panel.Children.Add(batch);
        Button AddButton(WrapPanel row,string text,Action click)
        {
            var button = new Button { Content=text };
            button.Click += (_,_) => click();
            row.Children.Add(button);
            return button;
        }
        void Choose(LiveTimeConflictAction action,bool all=false)
        {
            answer=new(new(action,action == LiveTimeConflictAction.Merge ? (target.SelectedItem as LiveTimeMatch)?.Id : null),all);
            dialog.DialogResult=true;
        }
        var merge = AddButton(actions,"MERGE",() => Choose(LiveTimeConflictAction.Merge));
        var copy = AddButton(actions,"KEEP BOTH",() => Choose(LiveTimeConflictAction.Copy));
        copy.IsEnabled = conflict.CanCopy;
        AddButton(actions,"DISCARD INCOMING",() => Choose(LiveTimeConflictAction.Discard));
        var yesAll = AddButton(batch,"YES FOR ALL (MERGE)",() => Choose(LiveTimeConflictAction.Merge,true));
        AddButton(batch,"NO FOR ALL (DISCARD)",() => Choose(LiveTimeConflictAction.Discard,true));
        batch.Children.Add(new Button { Content="CANCEL IMPORT", IsCancel=true });
        void Refresh() => merge.IsEnabled = yesAll.IsEnabled = target.SelectedItem is LiveTimeMatch { CanMerge:true };
        target.SelectionChanged += (_,_) => Refresh();
        Refresh();
        return dialog.ShowDialog()==true ? answer : null;
    }

    private sealed record LiveTimePickerRow<T>(T Id, string Label);

    private static HashSet<T>? PickLiveTimeItems<T>(Window owner, string title, string instructions,
        IEnumerable<(T Id, string Label)> items, IEnumerable<T> initiallySelected, bool requireSelection = false) where T : notnull
    {
        var dialog = new Window { Owner=owner, Title=title, Width=Math.Min(560, SystemParameters.WorkArea.Width * .9),
            Height=Math.Min(480, SystemParameters.WorkArea.Height * .8), WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var rows = items.Select(r => new LiveTimePickerRow<T>(r.Id,r.Label)).ToList();
        var selected = initiallySelected.ToHashSet();
        var root = new DockPanel { Margin=new Thickness(18) };
        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text=title, FontSize=20, FontWeight=FontWeights.Bold });
        top.Children.Add(new TextBlock { Text=instructions, TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,6,0,8) });
        var search = new TextBox { Margin=new Thickness(0,0,0,6), ToolTip="Search this list" };
        AutomationProperties.SetName(search,"Search " + title);
        top.Children.Add(search);
        DockPanel.SetDock(top,Dock.Top);
        root.Children.Add(top);
        var buttons = new WrapPanel { Margin=new Thickness(0,8,0,0) };
        var selectAll = new Button { Content="SELECT SHOWN" };
        var clear = new Button { Content="CLEAR SHOWN" };
        var cancel = new Button { Content="CANCEL", IsCancel=true };
        var accept = new Button { Content="CONTINUE", IsDefault=true };
        var count = new TextBlock { VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(6,0,0,0) };
        foreach (UIElement element in new UIElement[] { selectAll, clear, count, cancel, accept }) buttons.Children.Add(element);
        DockPanel.SetDock(buttons,Dock.Bottom);
        root.Children.Add(buttons);
        var list = new ListBox { SelectionMode=SelectionMode.Multiple, DisplayMemberPath=nameof(LiveTimePickerRow<T>.Label) };
        AutomationProperties.SetName(list,title);
        root.Children.Add(list);
        dialog.Content=root;
        bool refreshing=false;

        void UpdateCount()
        {
            count.Text=$"{selected.Count:N0} selected";
            accept.IsEnabled=!requireSelection || selected.Count>0;
        }
        void Refresh()
        {
            refreshing=true;
            var query=search.Text.Trim();
            var shown=rows.Where(r => r.Label.Contains(query,StringComparison.CurrentCultureIgnoreCase)).ToList();
            list.ItemsSource=shown;
            foreach (var row in shown.Where(r => selected.Contains(r.Id))) list.SelectedItems.Add(row);
            refreshing=false;
            UpdateCount();
        }
        list.SelectionChanged += (_,e) =>
        {
            if (refreshing) return;
            foreach (var row in e.RemovedItems.OfType<LiveTimePickerRow<T>>()) selected.Remove(row.Id);
            foreach (var row in e.AddedItems.OfType<LiveTimePickerRow<T>>()) selected.Add(row.Id);
            UpdateCount();
        };
        search.TextChanged += (_,_) => Refresh();
        selectAll.Click += (_,_) => { selected.UnionWith(list.Items.Cast<LiveTimePickerRow<T>>().Select(r => r.Id)); Refresh(); };
        clear.Click += (_,_) => { selected.ExceptWith(list.Items.Cast<LiveTimePickerRow<T>>().Select(r => r.Id)); Refresh(); };
        accept.Click += (_,_) => dialog.DialogResult=true;
        Refresh();
        return dialog.ShowDialog()==true ? selected : null;
    }
}
