using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Media;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;
using IMRCRaceControl.Services;
using IMRCRaceControl.Transport;

namespace IMRCRaceControl;

public partial class MainWindow : Window
{
    private readonly RaceEngine _raceEngine = new();
    private readonly SettingsService _settingsService;
    private readonly RaceControlDatabaseService _database;
    private readonly string? _startupWarning;
    private readonly bool _previewOnly;
    private readonly RaceResultService _resultService = new();
    private readonly EventArchiveService _eventArchiveService = new();
    private readonly ConnectionController _connection = new();
    private readonly SemaphoreSlim _settingsSaveGate = new(1, 1);
    private readonly BackgroundRaceStateWriter _stateWriter;
    private readonly TrafficLogService _trafficLogger = new();
    private readonly DecoderIngressService _decoderIngress = new();
    private int _trackmateUnrecognizedPackets;
    // Each active breakout remains visible until its driver records a valid lap.
    // Derive from engine history so undo/redo and multiple consecutive breakouts are safe.
    private readonly ObservableCollection<string> _activeBreakoutNotices = new();
    private readonly DispatcherTimer _raceTimer;
    private readonly ObservableCollection<DriverClassAssignment> _driverAssignments = new();

    private AppSettings _settings;
    private System.ComponentModel.ICollectionView? _driverDirectoryView;
    private string _driverDirectorySort = nameof(DriverProfile.DirectoryFirstName);
    private System.ComponentModel.ListSortDirection _driverDirectorySortDirection = System.ComponentModel.ListSortDirection.Ascending;
    private GridLength _eventRoundsHeight = new(1, GridUnitType.Star);
    private ClassDefinition? _editingClass;
    private DriverProfile? _editingDriver;
    private RaceDayEventDefinition? _activeEvent;
    private EventSessionDefinition? _loadedSession;
    private long _chunkCount;
    private long _byteCount;
    private bool _closing;
    private bool _resultAutoSaved;
    private bool _resultAutoSaveInProgress;
    private bool _suppressUiEvents;
    private bool _recallMode;
    private RaceState _lastRenderedRaceState = RaceState.Ready;

    private Point _heatDragStartPoint;
    private SessionEntrant? _draggedHeatEntrant;
    private EventSessionDefinition? _dragSourceHeat;
    private Point _sessionDragStartPoint;
    private EventSessionDefinition? _draggedSession;
    private const string HeatEntrantDragFormat = "IMRCRaceControl.SessionEntrant";
    private const string HeatSessionDragFormat = "IMRCRaceControl.EventSession";

    public ObservableCollection<ClassDefinition> Classes { get; } = new();
    public ObservableCollection<DriverProfile> Drivers { get; } = new();
    public ObservableCollection<AssignmentViewRow> AssignmentRows { get; } = new();
    public ObservableCollection<RaceDayEventDefinition> Events { get; } = new();
    public ObservableCollection<EventClassChoice> EventClassChoices { get; } = new();
    public ObservableCollection<EventClassRow> EventSelectedClasses { get; } = new();
    public BulkObservableCollection<EventDriverChoice> EventDriverChoices { get; } = new();
    public ObservableCollection<EventRosterRow> EventRosterRows { get; } = new();
    public ObservableCollection<DriverProfile> AvailableEventDrivers { get; } = new();
    public ObservableCollection<EventRunRow> PlannedSessions { get; } = new();
    public ObservableCollection<EventSessionDefinition> RaceDashboardSessions { get; } = new();
    public ObservableCollection<SessionEntrant> SelectedHeatEntrants { get; } = new();
    public ObservableCollection<EventRankingEntry> EventRankings { get; } = new();
    public ObservableCollection<RacerEntry> SessionRacers { get; } = new();
    public ObservableCollection<StandingRow> Standings { get; } = new();
    public ObservableCollection<RoundProjectionRow> RoundProjectionRows { get; } = new();
    public ObservableCollection<DriverLapViewRow> DriverLapRows { get; } = new();
    public ObservableCollection<LapRecord> RecentLaps { get; } = new();
    public ObservableCollection<TrafficRow> Traffic { get; } = new();

    public MainWindow(AppSettings settings, SettingsService settingsService,
        RaceControlDatabaseService database, string? startupWarning = null,
        bool previewOnly = false, Action<string>? previewTrace = null)
    {
        _previewOnly = previewOnly;
        previewTrace?.Invoke("CONSTRUCTOR-BEGIN");
        _settings = settings;
        if (!_settings.Trackmate9600MigrationApplied)
        {
            if (_settings.LastTrackmateBaudRate == 115200)
                _settings.LastTrackmateBaudRate = TrackmateProtocol.BaudRate;
            _settings.Trackmate9600MigrationApplied = true;
        }
        // Rebuild historical PBs from the saved race results, including older
        // native backups that predate the dedicated personal-best index.
        _settings.DriverPersonalBests = PersonalBests.FromEvents(_settings.Events, _settings.Classes);
        _settingsService = settingsService;
        _database = database;
        _stateWriter = new BackgroundRaceStateWriter(database.SaveApplicationStateAsync, settingsService.SaveAsync, database.UpdateEventClassIdsAsync, database.UpdateEventRegistrationAsync);
        _startupWarning = startupWarning;
        previewTrace?.Invoke("XAML-BEGIN");
        InitializeComponent();
        InitializeDesktopDisplay();
        previewTrace?.Invoke("XAML-DONE");
        RestoreEventRoundsDivider();
        BreakoutNoticesItems.ItemsSource = _activeBreakoutNotices;
        ConfigureDriverDirectorySearch();
        RaceClassSections.Attach(Standings);
        RaceClassSections.Attach(RoundProjectionRows);
        DataContext = this;
        previewTrace?.Invoke("BINDINGS-DONE");
        InitializePracticeSeriesInfrastructure();

        _raceTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _raceTimer.Tick += RaceTimer_Tick;

        _connection.BytesReceived += Connection_BytesReceived;
        _connection.StatusChanged += Connection_StatusChanged;
        _decoderIngress.PacketFormatted += DecoderIngress_PacketFormatted;

        if (!_previewOnly)
        {
            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
            Closed += MainWindow_Closed;
        }
        previewTrace?.Invoke("CONSTRUCTOR-DONE");
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupWarning is not null)
            MessageBox.Show(this, _startupWarning, "Database startup warning",
                MessageBoxButton.OK, MessageBoxImage.Warning);

        ApplyLapSpeechControls();
        ThemeService.ApplyDashboard(_settings);
        PromptForDashboardLayoutUpgrade();
        ApplyDashboardPreferences();
        ApplyPracticeLayoutPreferences();
        NormalizeTrackCatalog();
        LoadSettingsIntoCollections();
        ApplyPhysicalTrackFilters();
        RefreshRentalContext();
        LoadSeriesFromSettings();
        LoadTrackInfo();
        InitializeOnlinePublishing();
        MainNextRaceStrip.PreviewProvider = GetNextRacePreview;

        try
        {
            await InitializePracticeDatabaseAsync();
        }
        catch (Exception ex)
        {
            AppCrashLogger.Log("Practice database initialization", ex);
            FooterStatusText.Text = $"Practice database warning: {ex.Message}";
        }

        ApplyConnectionSettings();
        RefreshPorts();

        _suppressUiEvents = true;
        try
        {
            RaceClassCombo.SelectedItem = CurrentTrackClasses().FirstOrDefault(c => c.Id == _settings.LastClassId) ?? CurrentTrackClasses().FirstOrDefault();
            SelectComboByText(SessionTypeCombo, _settings.LastSessionType.ToString());

            // Only restore an active race day on startup. Completed/imported events remain
            // available in Event history but must never appear as the live event.
            var selectedEvent = CurrentTrackEvents().FirstOrDefault(e => e.Status == EventStatus.Active && e.Id == _settings.LastEventId)
                ?? CurrentTrackEvents().FirstOrDefault(e => e.Status == EventStatus.Active);
            EventSelectCombo.SelectedItem = selectedEvent;
            _activeEvent = selectedEvent;
        }
        finally
        {
            _suppressUiEvents = false;
        }

        LoadEventToEditor(_activeEvent);
        UpdateRaceDashboardAvailability();
        RebuildSessionQueueOrder();
        RefreshRaceDayFlow();

        if (_activeEvent is not null)
        {
            UpdateRaceDefaultsFromClass();
            HeaderMessageText.Text = $"Event ready: {_activeEvent.Name}";
            RefreshRaceUi(DateTimeOffset.Now);
        }

        FooterStatusText.Text = _activeEvent is null
            ? "Create a race-day event first. Then add classes, drivers, and build rounds or mains."
            : "Event ready. Build rounds/mains in Event Setup or run the current heat.";

        if (_activeEvent is not null && MainTabs.SelectedItem == RaceTab)
            EnsureCurrentSessionLoadedForDashboard();

        await RestoreDecoderConnectionAsync();
        StartLanConnection();
    }

    private async Task RestoreDecoderConnectionAsync()
    {
        var mode = _settings.LastConnectionType;
        if (mode.StartsWith("Simulator", StringComparison.OrdinalIgnoreCase)) return;
        var serial = mode.StartsWith("USB", StringComparison.OrdinalIgnoreCase) ||
                     mode.StartsWith("I-Lap", StringComparison.OrdinalIgnoreCase) ||
                     mode.StartsWith("Trackmate", StringComparison.OrdinalIgnoreCase) || AmbRcStartup.IsProfile(mode) || Rc4UsbProfile.IsProfile(mode);
        if (serial && string.IsNullOrWhiteSpace(_settings.LastComPort)) return;
        try
        {
            if (serial && !PortCombo.Items.Contains(_settings.LastComPort))
                PortCombo.Items.Add(_settings.LastComPort);
            if (serial) PortCombo.SelectedItem = _settings.LastComPort;
            ConnectButton.IsEnabled = false;
            await _connection.StartAsync(BuildTransportFactory(), autoReconnect: true);
            DisconnectButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            DecoderDiagnostics.Write("AUTO CONNECT ERROR", "Startup decoder connection failed", ex);
            HeaderDecoderIcon.Foreground = new SolidColorBrush(Color.FromRgb(255, 149, 50));
            HeaderDecoderButton.ToolTip = "Decoder error: " + ex.Message;
            ConnectButton.IsEnabled = true;
            DisconnectButton.IsEnabled = false;
        }
    }

    private void HeaderDecoderButton_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedItem = DecoderTab;

    private void LoadSettingsIntoCollections()
    {
        Classes.Clear();
        foreach (var item in _settings.Classes)
            Classes.Add(item);

        Drivers.Clear();
        foreach (var item in _settings.Drivers)
            Drivers.Add(item);

        _driverAssignments.Clear();
        foreach (var item in _settings.DriverClassAssignments)
            _driverAssignments.Add(item);

        Events.Clear();
        foreach (var item in _settings.Events)
            Events.Add(item);

        RefreshAssignmentRows();
    }

    private void ApplyConnectionSettings()
    {
        ApplyScreenZoom();
        AutoReconnectCheck.IsChecked = true;
        HostText.Text = _settings.LastHost;
        TcpPortText.Text = _settings.LastTcpPort.ToString();
        OpenStintHostText.Text = _settings.OpenStintHost;
        OpenStintPortText.Text = _settings.OpenStintPort.ToString();
        SelectComboByText(ConnectionTypeCombo, _settings.LastConnectionType);
        var mode = SelectedText(ConnectionTypeCombo);
        var rc4 = Rc4UsbProfile.IsProfile(mode);
        BaudCombo.Text = (TrackmateProtocol.IsProfile(mode) ? PreferredTrackmateBaudRate() :
            AmbRcStartup.IsProfile(mode) ? _settings.LastAmbRcBaudRate ?? AmbRcStartup.BaudRate :
            rc4 ? Rc4UsbProfile.ResolveBaudRate(_settings.LastRc4BaudRate) : _settings.LastBaudRate).ToString();
        SelectComboByText(DataBitsCombo, rc4 ? "8" : _settings.LastDataBits);
        SelectComboByText(ParityCombo, rc4 ? "None" : _settings.LastParity);
        SelectComboByText(StopBitsCombo, rc4 ? "1" : _settings.LastStopBits);
        SelectComboByText(HandshakeCombo, rc4 ? "None" : _settings.LastHandshake);
        UpdateConnectionPanelVisibility();
    }

    // User changes update the in-memory model immediately. Disk persistence is
    // coalesced after a quiet period so repeated clicks never await a SQLite write.
    // Important actions (reportFailureToCaller=true) still flush synchronously.
    private DispatcherTimer? _coalescedSaveTimer;
    private Task CaptureAndSaveSettingsAsync(bool reportFailureToCaller = false, bool backgroundWrite = true)
    {
        if (_previewOnly) return Task.CompletedTask;
        if (reportFailureToCaller || _closing)
        {
            _coalescedSaveTimer?.Stop();
            return PersistSettingsNowAsync(reportFailureToCaller: true, backgroundWrite: true);
        }
        _coalescedSaveTimer ??= CreateCoalescedSaveTimer();
        _coalescedSaveTimer.Stop();
        _coalescedSaveTimer.Start();
        return Task.CompletedTask;
    }

    private DispatcherTimer CreateCoalescedSaveTimer()
    {
        // Run noncritical snapshot capture only after the operator has been
        // idle. Input/rendering take priority; rapid class clicks restart this
        // timer instead of interrupting the next click with large JSON work.
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            try { await PersistSettingsNowAsync(backgroundWrite: true); }
            catch (Exception ex) { AppCrashLogger.Log("Deferred database save", ex); }
        };
        return timer;
    }

    private async Task PersistSettingsNowAsync(bool reportFailureToCaller = false, bool backgroundWrite = true)
    {
        await _settingsSaveGate.WaitAsync();
        try
        {
            SyncCombinedRun();
            NormalizeTrackCatalog();
            foreach (var cls in Classes.Where(c => string.IsNullOrWhiteSpace(c.TrackId))) cls.TrackId = _settings.Track.Id;
            _settings.Classes = Classes.ToList();
            _settings.Drivers = Drivers.ToList();
            _settings.DriverClassAssignments = _driverAssignments.ToList();
            _settings.Events = Events.ToList();
            RequestLineupSnapshotIfChanged();
            RequestTrackRecordsCheck();
            // Rebuild the historical PB index on the dedicated background writer.
            _settings.Series = SeriesDefinitions.ToList();
            _settings.LastSeriesId = _activeSeries?.Id ?? string.Empty;
            _settings.LastClassId = (RaceClassCombo.SelectedItem as ClassDefinition)?.Id ?? _settings.LastClassId;
            _settings.LastEventId = _activeEvent?.Id ?? string.Empty;
            _settings.LastSessionType = GetSelectedSessionType();
            _settings.EventName = RaceEventText.Text.Trim();
            _settings.ClassName = (RaceClassCombo.SelectedItem as ClassDefinition)?.Name ?? _settings.ClassName;

            if (double.TryParse(RaceMinutesText.Text, out var minutes) && minutes > 0)
                _settings.RaceMinutes = minutes;
            if (double.TryParse(MinimumLapText.Text, out var minLap) && minLap >= 0)
                _settings.MinimumLapSeconds = minLap;

            _settings.AutoReconnect = true;
            _settings.LastConnectionType = SelectedText(ConnectionTypeCombo);
            _settings.LastComPort = PortCombo.SelectedItem?.ToString() ?? _settings.LastComPort;
            if (int.TryParse(EditableComboText(BaudCombo), out var baud) && baud > 0)
            {
                if (TrackmateProtocol.IsProfile(_settings.LastConnectionType))
                    _settings.LastTrackmateBaudRate = baud;
                else if (AmbRcStartup.IsProfile(_settings.LastConnectionType))
                    _settings.LastAmbRcBaudRate = baud;
                else if (Rc4UsbProfile.IsProfile(_settings.LastConnectionType))
                    _settings.LastRc4BaudRate = baud;
                else if (_settings.LastConnectionType.StartsWith("USB", StringComparison.OrdinalIgnoreCase) ||
                         _settings.LastConnectionType.StartsWith("I-Lap", StringComparison.OrdinalIgnoreCase))
                    _settings.LastBaudRate = baud;
            }
            if (!Rc4UsbProfile.IsProfile(_settings.LastConnectionType))
            {
                _settings.LastDataBits = SelectedText(DataBitsCombo);
                _settings.LastParity = SelectedText(ParityCombo);
                _settings.LastStopBits = SelectedText(StopBitsCombo);
                _settings.LastHandshake = SelectedText(HandshakeCombo);
            }
            _settings.OpenStintHost = OpenStintHostText.Text.Trim();
            if (int.TryParse(OpenStintPortText.Text, out var openStintPort) && openStintPort is >= 1 and <= 65535)
                _settings.OpenStintPort = openStintPort;
            _settings.LastHost = HostText.Text.Trim();
            if (int.TryParse(TcpPortText.Text, out var port) && port is >= 1 and <= 65535)
                _settings.LastTcpPort = port;

            try
            {
                // Capture only a stable immutable snapshot on the dispatcher.
                // JSON decoding, per-class PB calculations, SQLite transactions,
                // historical-row reconciliation, and recovery backup I/O are
                // processed in order by a separate thread-pool worker.
                var snapshotJson = System.Text.Json.JsonSerializer.Serialize(_settings);
                await _stateWriter.WriteAsync(snapshotJson);
            }
            catch (Exception ex)
            {
                AppCrashLogger.Log("Application state save", ex);
                FooterStatusText.Text =
                    $"Database save warning: {ex.Message} • details: {AppCrashLogger.LogDirectory}";
                if (reportFailureToCaller) throw;
            }
        }
        finally
        {
            _settingsSaveGate.Release();
        }
    }

    private async Task SaveSettingsSafelyAsync()
    {
        try
        {
            await CaptureAndSaveSettingsAsync();
        }
        catch (Exception ex)
        {
            FooterStatusText.Text = $"Settings save warning: {ex.Message}";
        }
    }

    // -----------------------------
    // Class setup
    // -----------------------------

    private void ClassGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _editingClass = ClassGrid.SelectedItems.Count == 1 ? ClassGrid.SelectedItem as ClassDefinition : null;
        UpdateClassDetail(_editingClass);
    }

    private async void NewClass_Click(object sender, RoutedEventArgs e)
    {
        var item = ShowClassEditor();
        if (item is null)
            return;

        _editingClass = item;
        ClassGrid.SelectedItem = item;
        if (RaceClassCombo.SelectedItem is null)
            RaceClassCombo.SelectedItem = item;
        UpdateRaceDefaultsFromClass();
        await CaptureAndSaveSettingsAsync();
        FooterStatusText.Text = $"Class '{item.Name}' created.";
    }

    private async void EditClass_Click(object sender, RoutedEventArgs e)
    {
        var selected = ClassGrid.SelectedItems.Count == 1 ? ClassGrid.SelectedItem as ClassDefinition : null;
        if (selected is null)
        {
            FooterStatusText.Text = "Select one class to edit.";
            return;
        }

        var item = ShowClassEditor(selected);
        if (item is null)
            return;

        _editingClass = item;
        ClassGrid.SelectedItem = item;
        ClassGrid.Items.Refresh();
        RefreshEventClassRows(item.Id);
        RefreshPlannedSessions();
        UpdateRaceDefaultsFromClass();
        await CaptureAndSaveSettingsAsync();
        FooterStatusText.Text = $"Class '{item.Name}' updated.";
    }

    private async void DeleteClass_Click(object sender, RoutedEventArgs e)
    {
        var selected = ClassGrid.SelectedItems.OfType<ClassDefinition>().ToList();
        if (selected.Count == 0 || !ApplicationUpdateAllowed)
            return;
        if (selected.Count >= CurrentTrackClasses().Count())
        {
            MessageBox.Show(this, "At least one class must remain.", "Class setup", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var description = selected.Count == 1 ? $"class '{selected[0].Name}'" : $"{selected.Count} classes";
        if (MessageBox.Show(this, $"Delete {description}, their driver assignments, and unrun sessions? Completed race history will be kept.", "Delete classes",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var ids = selected.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var loadedId = _loadedSession is { ProgressStatus: EventSessionStatus.Planned or EventSessionStatus.Loaded } loaded &&
            (ids.Contains(loaded.ClassId) || loaded.CombinedMembers.Any(m => ids.Contains(m.ClassId))) ? loaded.Id : null;
        foreach (var assignment in _driverAssignments.Where(a => ids.Contains(a.ClassId)).ToList())
            _driverAssignments.Remove(assignment);
        foreach (var ev in Events.Where(e => e.Status == EventStatus.Active))
        {
            ev.Sessions.RemoveAll(s => ids.Contains(s.ClassId) && s.ProgressStatus is EventSessionStatus.Planned or EventSessionStatus.Loaded);
            foreach (var group in ev.Sessions.Where(s => !string.IsNullOrEmpty(s.CombinedRaceId)).GroupBy(s => s.CombinedRaceId))
                if (group.Count() == 1 && group.Single().ProgressStatus is EventSessionStatus.Planned or EventSessionStatus.Loaded)
                    group.Single().CombinedRaceId = "";
            var historical = ev.Sessions.Select(s => s.ClassId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            ev.ClassIds.RemoveAll(id => ids.Contains(id) && !historical.Contains(id));
            ev.DriverAssignments.RemoveAll(a => ids.Contains(a.ClassId));
        }
        foreach (var item in selected) Classes.Remove(item);
        _editingClass = null;
        if (RaceClassCombo.SelectedItem is null)
            RaceClassCombo.SelectedItem = CurrentTrackClasses().FirstOrDefault();
        RefreshLoadedAfterRosterDeletion(loadedId);
        UpdateClassDetail(null);
        RefreshAssignmentRows();
        RefreshEventClassChoices();
        RefreshPlannedSessions();
        await CaptureAndSaveSettingsAsync();
        FooterStatusText.Text = $"Deleted {description}.";
    }

    // -----------------------------
    // Drivers and class/transponder assignments
    // -----------------------------

    private void ConfigureDriverDirectorySearch()
    {
        // A private view keeps the search from filtering event and race pickers.
        var source = new System.Windows.Data.CollectionViewSource { Source = Drivers };
        _driverDirectoryView = source.View;
        _driverDirectoryView.Filter = item =>
        {
            if (item is not DriverProfile driver) return false;
            var name = $"{driver.FullName} {driver.DisplayName} {driver.Nickname}";
            return DriverDirectorySearchText.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .All(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));
        };
        DriverGrid.ItemsSource = _driverDirectoryView;
        ApplyDriverDirectorySort();
    }

    private void DriverDirectoryFirstNameSort_Click(object sender, RoutedEventArgs e) =>
        ToggleDriverDirectorySort(nameof(DriverProfile.DirectoryFirstName));

    private void DriverDirectoryLastNameSort_Click(object sender, RoutedEventArgs e) =>
        ToggleDriverDirectorySort(nameof(DriverProfile.LastName));

    private void ToggleDriverDirectorySort(string property)
    {
        _driverDirectorySortDirection = _driverDirectorySort == property && _driverDirectorySortDirection == System.ComponentModel.ListSortDirection.Ascending
            ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending;
        _driverDirectorySort = property;
        ApplyDriverDirectorySort();
    }

    private void ApplyDriverDirectorySort()
    {
        if (_driverDirectoryView is null) return;
        var selected = DriverGrid.SelectedItems.OfType<DriverProfile>().ToArray();
        using (_driverDirectoryView.DeferRefresh())
        {
            _driverDirectoryView.SortDescriptions.Clear();
            _driverDirectoryView.SortDescriptions.Add(new(_driverDirectorySort, _driverDirectorySortDirection));
            _driverDirectoryView.SortDescriptions.Add(new(_driverDirectorySort == nameof(DriverProfile.LastName)
                ? nameof(DriverProfile.DirectoryFirstName) : nameof(DriverProfile.LastName), System.ComponentModel.ListSortDirection.Ascending));
            _driverDirectoryView.SortDescriptions.Add(new(nameof(DriverProfile.Id), System.ComponentModel.ListSortDirection.Ascending));
        }
        foreach (var driver in selected)
            if (DriverGrid.Items.Contains(driver) && !DriverGrid.SelectedItems.Contains(driver)) DriverGrid.SelectedItems.Add(driver);
        if (selected.Length == 1 && DriverGrid.SelectedItem is { } row) DriverGrid.ScrollIntoView(row);
        var arrow = _driverDirectorySortDirection == System.ComponentModel.ListSortDirection.Ascending ? " ▲" : " ▼";
        DriverFirstNameSortButton.Content = Localization.UiLanguage.T("First name") + (_driverDirectorySort == nameof(DriverProfile.DirectoryFirstName) ? arrow : "");
        DriverLastNameSortButton.Content = Localization.UiLanguage.T("Last name") + (_driverDirectorySort == nameof(DriverProfile.LastName) ? arrow : "");
    }

    private void DriverDirectorySearchText_Changed(object sender, TextChangedEventArgs e) =>
        _driverDirectoryView?.Refresh();

    private void DriverGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DriverGrid.SelectedItems.Count != 1 || DriverGrid.SelectedItem is not DriverProfile selected)
        {
            _editingDriver = null;
            UpdateDriverProfileDetail(null);
            AssignmentPanel.Visibility = Visibility.Collapsed;
            AssignmentEmptyPrompt.Visibility = Visibility.Visible;
            AssignmentRows.Clear();
            ClearAssignmentSelection();
            return;
        }

        _editingDriver = selected;
        UpdateDriverProfileDetail(selected);

        AssignmentEmptyPrompt.Visibility = Visibility.Collapsed;
        AssignmentPanel.Visibility = Visibility.Visible;
        SelectedDriverAssignmentsTitleText.Text = Localization.UiLanguage.T("CLASS / TRANSPONDER ASSIGNMENTS");
        ClearAssignmentSelection();
        RefreshAssignmentRows();
    }

    private async void NewDriver_Click(object sender, RoutedEventArgs e)
    {
        var driver = ShowDriverEditor();
        if (driver is null)
            return;

        DriverDirectorySearchText.Clear();
        _editingDriver = driver;
        DriverGrid.SelectedItem = driver;
        AssignmentEmptyPrompt.Visibility = Visibility.Collapsed;
        AssignmentPanel.Visibility = Visibility.Visible;
        SelectedDriverAssignmentsTitleText.Text = Localization.UiLanguage.T("CLASS / TRANSPONDER ASSIGNMENTS");
        RefreshAssignmentRows();
        await CaptureAndSaveSettingsAsync();
        FooterStatusText.Text = $"Driver '{driver.DisplayName}' created.";
    }

    private async void EditDriver_Click(object sender, RoutedEventArgs e)
    {
        var driver = DriverGrid.SelectedItems.Count == 1 ? DriverGrid.SelectedItem as DriverProfile : null;
        if (driver is null)
        {
            FooterStatusText.Text = "Select one driver to edit.";
            return;
        }

        if (ShowDriverEditor(driver) is null)
            return;

        DriverDirectorySearchText.Clear();
        DriverGrid.SelectedItem = driver;
        DriverGrid.Items.Refresh();
        SelectedDriverAssignmentsTitleText.Text = Localization.UiLanguage.T("CLASS / TRANSPONDER ASSIGNMENTS");
        RefreshAssignmentRows();
        await CaptureAndSaveSettingsAsync();
        FooterStatusText.Text = $"Driver '{driver.DisplayName}' updated.";
    }

    private async void DeleteDriver_Click(object sender, RoutedEventArgs e)
    {
        var selected = DriverGrid.SelectedItems.OfType<DriverProfile>().ToList();
        if (selected.Count == 0 || !ApplicationUpdateAllowed)
            return;

        var description = selected.Count == 1 ? $"driver '{selected[0].DisplayName}'" : $"{selected.Count} drivers";
        if (MessageBox.Show(this,
                $"Delete {description} and remove their assignments and entries in unrun races? Completed race history will be kept.",
                "Delete drivers", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var ids = selected.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var loadedId = _loadedSession is { ProgressStatus: EventSessionStatus.Planned or EventSessionStatus.Loaded } loaded &&
            loaded.Entrants.Any(e => ids.Contains(e.DriverId)) ? loaded.Id : null;
        foreach (var assignment in _driverAssignments.Where(a => ids.Contains(a.DriverId)).ToList())
            _driverAssignments.Remove(assignment);

        foreach (var ev in Events.Where(e => e.Status == EventStatus.Active))
        {
            ev.DriverAssignments.RemoveAll(a => ids.Contains(a.DriverId));
            foreach (var session in ev.Sessions.Where(s => s.ProgressStatus is EventSessionStatus.Planned or EventSessionStatus.Loaded))
                session.Entrants.RemoveAll(ent => ids.Contains(ent.DriverId));
        }

        foreach (var item in selected) Drivers.Remove(item);
        RefreshLoadedAfterRosterDeletion(loadedId);
        if (_loadedSession is null)
        {
            foreach (var racer in SessionRacers.Where(r => ids.Contains(r.DriverId)).ToList())
                SessionRacers.Remove(racer);
            UpdateSessionRosterText();
        }
        _editingDriver = null;
        DriverGrid.SelectedItem = null;
        UpdateDriverProfileDetail(null);
        AssignmentPanel.Visibility = Visibility.Collapsed;
        AssignmentEmptyPrompt.Visibility = Visibility.Visible;
        AssignmentRows.Clear();
        ClearAssignmentSelection();
        RefreshEventDriverChoices();
        RefreshPlannedSessions();

        await CaptureAndSaveSettingsAsync();
        FooterStatusText.Text = $"Deleted {description}.";
    }

    private void RefreshLoadedAfterRosterDeletion(string? loadedId)
    {
        if (loadedId is null) return;
        var replacement = GetQueueSessions().FirstOrDefault(s => s.Id == loadedId);
        _loadedSession = null;
        if (replacement is not null)
        {
            LoadSessionIntoRaceControl(replacement, saveSettings: false);
            return;
        }
        SessionRacers.Clear();
        UpdateSessionRosterText();
    }

    private async void NewAssignment_Click(object sender, RoutedEventArgs e)
    {
        if (_editingDriver is not DriverProfile driver)
        {
            FooterStatusText.Text = "Select a driver before adding a class assignment.";
            return;
        }
        var dialog = new Dialogs.ClassAssignmentDialog(CurrentTrackClasses().ToList(), (cls, tx) =>
            _driverAssignments.Any(a => a.DriverId == driver.Id && a.ClassId == cls.Id &&
                string.Equals(a.TransponderId.Trim(), tx, StringComparison.OrdinalIgnoreCase)))
            { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedClass is not ClassDefinition selectedClass) return;
        var item = new DriverClassAssignment { DriverId = driver.Id, ClassId = selectedClass.Id,
            TransponderId = dialog.Transponder, SeedRank = dialog.Seed };
        _driverAssignments.Add(item);
        RefreshAssignmentRows();
        AssignmentGrid.SelectedItem = AssignmentRows.FirstOrDefault(r => r.AssignmentId == item.Id);
        await CaptureAndSaveSettingsAsync();
        FooterStatusText.Text = $"Saved {driver.DisplayName}'s {selectedClass.Name} assignment.";
    }

    private void AssignmentGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RemoveAssignmentButton is not null)
            RemoveAssignmentButton.IsEnabled = AssignmentGrid.SelectedItem is AssignmentViewRow;
        RefreshProfileRatingHistory();
    }

    private bool _allowAssignmentCellEdit;
    private void AssignmentGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source ||
            FindVisualParent<DataGridCell>(source) is not DataGridCell cell ||
            (cell.Column != AssignmentTxColumn && cell.Column != AssignmentSeedColumn) ||
            cell.DataContext is not AssignmentViewRow row || cell.IsEditing) return;
        AssignmentGrid.SelectedItem = row;
        AssignmentGrid.CurrentCell = new DataGridCellInfo(row, cell.Column);
        _allowAssignmentCellEdit = true;
        try { e.Handled = AssignmentGrid.BeginEdit(e); }
        finally { _allowAssignmentCellEdit = false; }
    }

    private void AssignmentGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        if ((e.Column != AssignmentTxColumn && e.Column != AssignmentSeedColumn) ||
            (!_allowAssignmentCellEdit && e.EditingEventArgs is not KeyEventArgs { Key: Key.F2 }))
            e.Cancel = true;
    }

    private bool TryUpdateAssignmentValue(AssignmentViewRow row, bool isSeed, string value, out string error)
    {
        error = "";
        var item = _driverAssignments.FirstOrDefault(a => a.Id == row.AssignmentId && a.DriverId == _editingDriver?.Id);
        if (item is null) { error = "Assignment no longer exists."; return false; }
        if (isSeed)
        {
            if (!int.TryParse(value, out var seed) || seed < 0)
            { error = "Seed must be 0 or a positive whole number."; return false; }
            item.SeedRank = row.SeedRank = seed;
        }
        else
        {
            var tx = value.Trim();
            if (_driverAssignments.Any(a => a.Id != item.Id && a.DriverId == item.DriverId &&
                a.ClassId == item.ClassId && string.Equals(a.TransponderId.Trim(), tx, StringComparison.OrdinalIgnoreCase)))
            { error = "That class/transponder assignment already exists for this driver."; return false; }
            item.TransponderId = row.TransponderId = tx;
        }
        return true;
    }

    private async void AssignmentGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit || e.Row.Item is not AssignmentViewRow row ||
            e.EditingElement is not TextBox editor) return;
        var isSeed = e.Column == AssignmentSeedColumn;
        if (!TryUpdateAssignmentValue(row, isSeed, editor.Text, out var error))
        {
            e.Cancel = true;
            FooterStatusText.Text = error + " Correct the value or press Esc.";
            return;
        }
        editor.Text = isSeed ? row.SeedRank.ToString() : row.TransponderId;
        editor.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        await CaptureAndSaveSettingsAsync();
        FooterStatusText.Text = $"Saved {row.Driver}'s {row.ClassName} assignment.";
    }

    private async void RemoveAssignment_Click(object sender, RoutedEventArgs e)
    {
        if (_editingDriver is null || AssignmentGrid.SelectedItem is not AssignmentViewRow row)
        {
            FooterStatusText.Text = "Select one of this driver's assignments to remove it.";
            return;
        }

        var item = _driverAssignments.FirstOrDefault(a =>
            a.Id == row.AssignmentId && a.DriverId == _editingDriver.Id);
        if (item is null)
            return;

        if (MessageBox.Show(this,
                $"Remove {_editingDriver.DisplayName}'s {row.ClassName} assignment?",
                "Remove assignment",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _driverAssignments.Remove(item);
        RefreshAssignmentRows();
        ClearAssignmentSelection();
        await CaptureAndSaveSettingsAsync();
        FooterStatusText.Text = $"Removed {_editingDriver.DisplayName}'s {row.ClassName} assignment.";
    }

    private void ClearAssignmentSelection()
    {
        if (AssignmentGrid is null) return;
        AssignmentGrid.SelectedItem = null;
        RefreshProfileRatingHistory();
    }

    private void RefreshAssignmentRows(DriverRatingResult? ratingResult = null)
    {
        AssignmentRows.Clear();

        if (_editingDriver is null)
        {
            RefreshProfileRatingHistory();
            return;
        }

        _ratingResult = ratingResult ?? DriverRatingCalculator.Calculate(Events, Drivers, _settings.DriverRatingSettings, _settings.DriverRatingReviews);
        var ratings = _ratingResult.Standings.Where(row => row.DriverId == _editingDriver.Id).ToDictionary(row => row.ClassId);
        var dates = EventRegistration.TransponderUsageDates(Events,_editingDriver.Id,_practiceTransponderDates.Values);
        var rows = _driverAssignments
            .Where(a => a.DriverId == _editingDriver.Id)
            .Select(a =>
            {
                var cls = CurrentTrackClasses().FirstOrDefault(c => c.Id == a.ClassId);
                if (cls is null)
                    return null;

                return new AssignmentViewRow
                {
                    AssignmentId = a.Id,
                    DriverId = _editingDriver.Id,
                    Driver = _editingDriver.DisplayName,
                    ClassId = cls.Id,
                    ClassName = cls.Name,
                    TransponderId = a.TransponderId,
                    LastUsedDisplay = EventRegistration.TransponderDatesDisplay(a.TransponderId,dates),
                    RatingDisplay = ratings.GetValueOrDefault(cls.Id)?.RatingDisplay ?? "1500",
                    SofDisplay = ratings.TryGetValue(cls.Id, out var rating) ? rating.LastStrengthOfField.ToString("0") : "—",
                    SafetyDisplay = ratings.GetValueOrDefault(cls.Id)?.SafetyDisplay ?? "3.00",
                    SeedRank = a.SeedRank
                };
            })
            .Where(r => r is not null)
            .Cast<AssignmentViewRow>()
            .OrderBy(r => r.ClassName)
            .ThenBy(r => r.SeedRank <= 0 ? int.MaxValue : r.SeedRank)
            .ToList();

        foreach (var row in rows)
            AssignmentRows.Add(row);

        AssignmentGrid.Items.Refresh();
        RefreshProfileRatingHistory();
    }

    // -----------------------------
    // Race day event / qualifier builder
    // -----------------------------

    private void EventSelectCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_resultAutoSaveInProgress)
        {
            _suppressUiEvents = true;
            try { EventSelectCombo.SelectedItem = _activeEvent; }
            finally { _suppressUiEvents = false; }
            FooterStatusText.Text = "Wait for the completed race result to finish saving before switching events.";
            return;
        }

        if (_suppressUiEvents)
            return;

        if (_raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired)
        {
            MessageBox.Show(this, "End or reset the live session before switching events.", "Switch event",
                MessageBoxButton.OK, MessageBoxImage.Information);

            _suppressUiEvents = true;
            try { EventSelectCombo.SelectedItem = _activeEvent; }
            finally { _suppressUiEvents = false; }
            return;
        }

        _activeEvent = EventSelectCombo.SelectedItem as RaceDayEventDefinition;
        _loadedSession = null;
        _recallMode = false;
        _lapSpeech.Stop();
        _raceEngine.Reset();
        SessionRacers.Clear();
        Standings.Clear();
        RecentLaps.Clear();
        ClearBreakoutNotices();

        LoadEventToEditor(_activeEvent);
        UpdateRaceDashboardAvailability();
        RebuildSessionQueueOrder();
        RefreshRaceDayFlow();
    }

    private void LoadEventToEditor(RaceDayEventDefinition? ev)
    {
        SelectedHeatEntrants.Clear();
        SelectedHeatTitleText.Text = "HEAT EDITOR";
        SelectedHeatInfoText.Text = "Select a qualification heat.";

        if (ev is null)
        {
            EventNameEditor.Text = string.Empty;
            EventDateTextBox.Text = DateTime.Today.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
            EventStatusText.Text = "—";
            RaceEventText.Text = "No Event";
            RefreshEventSetupCollections();
            RefreshPlannedSessions();
            UpdateEventEditorAvailability();
            return;
        }

        EventNameEditor.Text = ev.Name;
        EventDateTextBox.Text = ev.EventDate.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
        EventStatusText.Text = ev.StatusDisplay;
        RaceEventText.Text = ev.Name;

        var nextRound = ev.Sessions
            .Where(s => s.SessionType == SessionType.Qualifying)
            .Select(s => s.Round)
            .DefaultIfEmpty(0)
            .Max() + 1;
        QualRoundText.Text = Math.Max(1, nextRound).ToString();
        SelectComboByText(QualRoundOrderCombo, ev.QualificationOrder.ToDisplay());

        RefreshEventSetupCollections();
        RefreshPlannedSessions();
        UpdateEventEditorAvailability();
    }

    private void UpdateRaceDashboardAvailability()
    {
        var available = _activeEvent is not null;
        RaceTab.IsEnabled = !_practiceActive;
        RaceDashboardContent.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        RaceNoEventMessage.Visibility = available ? Visibility.Collapsed : Visibility.Visible;

        if (!available)
        {
            RaceEventText.Text = "No Event";
            RaceSessionText.Text = "Create an event first";
            if (!_practiceActive)
            {
                HeaderRaceStateText.Text = "NO EVENT";
                HeaderMessageText.Text = "Create a race-day event in the Event tab.";
            }
        }
        else
        {
            RaceEventText.Text = _activeEvent!.Name;
            if (!_practiceActive)
            {
                HeaderMessageText.Text = _activeEvent.Status == EventStatus.Completed
                    ? $"Recalled completed event: {_activeEvent.Name}"
                    : $"Race day event: {_activeEvent.Name}";
            }
        }

        UpdateEventEditorAvailability();
        RefreshRaceDayQueue();
    }

    private void UpdateEventEditorAvailability()
    {
        var hasEvent = _activeEvent is not null;
        var editable = hasEvent && _activeEvent!.Status == EventStatus.Active;

        // Never disable the whole display panels. WPF propagates the disabled
        // visual state to every child and makes completed-event data difficult
        // to read. Completed events remain fully visible and browsable.
        EventSetupPanel.IsEnabled = true;
        EventClassesPanel.IsEnabled = true;
        EventRosterPanel.IsEnabled = true;

        // Only controls that can change event data are disabled.
        QualRoundBuilderPanel.IsEnabled = editable;
        EndEventButton.IsEnabled = hasEvent;
        EndEventButton.Content = _activeEvent?.Status == EventStatus.Completed ? "REOPEN EVENT" : "END CURRENT EVENT";
        RefreshEventRegistrationView();
        EventNewClassButton.IsEnabled = editable;
        EventClassUpButton.IsEnabled = editable;
        EventClassDownButton.IsEnabled = editable;
        EventNewDriverButton.IsEnabled = editable;
        RoundMainBuilderButton.IsEnabled = editable;
        var roundsVisible = _activeEvent?.Status == EventStatus.Active;
        if (!roundsVisible && EventRoundsSection.Visibility != Visibility.Collapsed)
            _eventRoundsHeight = EventRoundsRow.Height;
        EventRoundsSection.Visibility = EventRoundsSplitter.Visibility = roundsVisible ? Visibility.Visible : Visibility.Collapsed;
        EventRoundsSplitterRow.Height = new GridLength(roundsVisible ? 10 : 0);
        EventRoundsRow.MinHeight = roundsVisible ? 150 : 0;
        if (!roundsVisible)
            EventRoundsRow.Height = new GridLength(0);
        else if (EventRoundsRow.Height.Value == 0)
            EventRoundsRow.Height = _eventRoundsHeight;

        // Browsing remains available for completed events.
        EventRosterClassCombo.IsEnabled = hasEvent && (_activeEvent?.ClassIds.Count ?? 0) > 0;
        EventDriverSearchText.IsEnabled = hasEvent;

        EventStatusText.Text = hasEvent ? _activeEvent!.StatusDisplay : "NO ACTIVE EVENT";

        // Rebuild row-level editability immediately when the event lifecycle changes.
        RefreshEventClassRows(_eventRosterClassId);
    }

    private void RefreshEventClassChoices()
    {
        RefreshEventClassRows(_eventRosterClassId);
    }

    private EventSessionDefinition? SelectedPlannedSession =>
        (PlannedSessionGrid?.SelectedItem as EventRunRow)?.Session;

    private void RefreshPlannedSessions(string? selectSessionId = null)
    {
        var currentId = selectSessionId ?? SelectedPlannedSession?.Id;
        var keepHeader = selectSessionId is null && PlannedSessionGrid?.SelectedItem is EventRunRow { IsCombinedHeader: true };

        PlannedSessions.Clear();
        if (_activeEvent is { Status: EventStatus.Active })
        {
            RaceSchedule.AssignRaceNumbers(_activeEvent.Sessions);
            foreach (var session in EventRunRow.Build(RaceSchedule.DisplayOrder(_activeEvent.Sessions)))
            {
                PlannedSessions.Add(session);
            }
        }

        ApplyEventSessionSort();
        PlannedSessionGrid?.Items.Refresh();

        if (!string.IsNullOrWhiteSpace(currentId))
        {
            var selected = PlannedSessions.FirstOrDefault(s => s.IsCombinedHeader == keepHeader && s.Session.Id == currentId)
                ?? PlannedSessions.FirstOrDefault(s => s.Session.Id == currentId);
            if (selected is not null && PlannedSessionGrid is not null)
                PlannedSessionGrid.SelectedItem = selected;
        }

        if (SelectedPlannedSession is null)
            LoadSelectedHeatEditor(null);

        RefreshRaceDayQueue();
        RefreshEventSummary();
    }

    private async void NewEvent_Click(object sender, RoutedEventArgs e)
    {
        var existingActiveEvent = CurrentTrackEvents().FirstOrDefault(ev => ev.Status == EventStatus.Active);
        if (existingActiveEvent is not null)
        {
            _activeEvent = existingActiveEvent;
            _suppressUiEvents = true;
            try { EventSelectCombo.SelectedItem = existingActiveEvent; }
            finally { _suppressUiEvents = false; }

            LoadEventToEditor(existingActiveEvent);
            UpdateRaceDashboardAvailability();

            MessageBox.Show(this,
                $"'{existingActiveEvent.Name}' is still the current active event. End the current event before creating another race day.",
                "Current event still active",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (_raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired)
        {
            MessageBox.Show(this,
                "Finish or reset the live race before creating another event.",
                "Race in progress",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var dialog = new Dialogs.EventEditorDialog(CurrentTrackClasses().ToList(), CreateStagedEventClass, previousEvents: CurrentTrackEvents().ToList(), drivers: Drivers) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;

        var ev = new RaceDayEventDefinition
        {
            Track = _settings.Track.Snapshot(),
            Name = dialog.EventName,
            EventDate = dialog.EventDate,
            CreatedAt = DateTimeOffset.Now,
            Status = EventStatus.Active,
            QualificationOrder = QualificationOrder.Random,
            ClassIds = dialog.SelectedClassIds.ToList(),
            DriverAssignments = dialog.SelectedCopiedEntries.ToList()
        };

        foreach (var cls in dialog.SelectedNewClasses) Classes.Add(cls);
        Events.Add(ev);
        _activeEvent = ev;
        _recallMode = false;

        _suppressUiEvents = true;
        try { EventSelectCombo.SelectedItem = ev; }
        finally { _suppressUiEvents = false; }

        LoadEventToEditor(ev);
        UpdateRaceDashboardAvailability();
        RebuildSessionQueueOrder();
        RefreshRaceDayFlow();
        await CaptureAndSaveSettingsAsync();

        FooterStatusText.Text = $"Created '{ev.Name}' with {ev.ClassIds.Count} selected classes and {ev.DriverAssignments.Count} copied entries. Review registrations, then build rounds or mains.";
    }

    private async void SaveEvent_Click(object sender, RoutedEventArgs e)
    {
        if (_activeEvent is null || _activeEvent.Status == EventStatus.Completed)
            return;

        SaveEventEditorToModel();
        RebuildSessionQueueOrder();
        EventSelectCombo.Items.Refresh();
        RaceEventText.Text = _activeEvent.Name;
        RefreshRaceDayFlow();
        await CaptureAndSaveSettingsAsync();
        FooterStatusText.Text = $"Event '{_activeEvent.Name}' saved.";
    }

    private void SaveEventEditorToModel()
    {
        if (_activeEvent?.Status == EventStatus.Completed || _activeEvent is null)
            return;

        var name = EventNameEditor.Text.Trim();
        _activeEvent.Name = string.IsNullOrWhiteSpace(name) ? "Race Day" : name;

        if (TryParseEventDate(EventDateTextBox.Text, out var eventDate))
            _activeEvent.EventDate = eventDate;
        else
            EventDateTextBox.Text = _activeEvent.EventDate.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);

        // Membership is updated directly when classes are added, removed or reordered.
        // Do not rebuild it from visible rows (historical classes may no longer have definitions).
    }

    private async void DeleteEvent_Click(object sender, RoutedEventArgs e)
    {
        if (_activeEvent is not null)
            await ConfirmAndDeleteEventsAsync(this, new[] { _activeEvent });
    }

    private async void BuildQualifiers_Click(object sender, RoutedEventArgs e)
    {
        if (_raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired)
        {
            MessageBox.Show(this, "Finish or reset the live race before changing the race-day structure.", "Race in progress",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_activeEvent?.Status == EventStatus.Completed)
        {
            MessageBox.Show(this, "This event is completed. Reopen it before changing qualification rounds.", "Completed event",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_activeEvent is null)
            return;

        SaveEventEditorToModel();

        if (_activeEvent.ClassIds.Count == 0)
        {
            MessageBox.Show(
                this,
                "Add at least one class to this event first.",
                "Create qualifying round",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(QualRoundText.Text.Trim(), out var round) || round is < 1 or > 99)
        {
            MessageBox.Show(this, "Qualification round must be from 1 to 99.", "Create qualifying round",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var order = QualificationOrderExtensions.FromDisplay(SelectedText(QualRoundOrderCombo));

        if (order == QualificationOrder.PreviousRound && round <= 1)
        {
            MessageBox.Show(this, "Previous Round sorting can only be used for Q2 or later.", "Create qualifying round",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (order == QualificationOrder.PreviousRound)
        {
            var priorSessions = _activeEvent.Sessions
                .Where(s => s.SessionType == SessionType.Qualifying &&
                            s.Round == round - 1 &&
                            _activeEvent.ClassIds.Contains(s.ClassId))
                .ToList();

            if (priorSessions.Count == 0 ||
                priorSessions.Any(s => s.ProgressStatus != EventSessionStatus.Completed))
            {
                MessageBox.Show(this,
                    $"Complete every Q{round - 1} heat before building Q{round} with Previous Round sorting. " +
                    "That keeps the new heats based on actual prior-round results rather than the old planned order.",
                    "Previous Round results required",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }
        }

        var existing = _activeEvent.Sessions
            .Where(s => s.SessionType == SessionType.Qualifying && s.Round == round)
            .ToList();

        if (existing.Any(s => s.ProgressStatus == EventSessionStatus.Completed))
        {
            MessageBox.Show(
                this,
                $"Q{round} contains completed race results and is locked to protect event history. " +
                "Create another qualifying round instead. A dedicated result-correction workflow can be added later.",
                $"Q{round} is locked",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (existing.Count > 0)
        {
            var answer = MessageBox.Show(
                this,
                $"Q{round} already has {existing.Count} heat(s). Rebuilding Q{round} will replace the current heat layout and any manual moves. Continue?",
                $"Rebuild Q{round}",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (answer != MessageBoxResult.Yes)
                return;

            foreach (var session in existing)
                _activeEvent.Sessions.Remove(session);
        }

        _activeEvent.QualificationOrder = order;
        var skipped = new List<string>();
        var builtCount = 0;

        foreach (var classId in _activeEvent.ClassIds)
        {
            var cls = Classes.FirstOrDefault(c => c.Id == classId);
            if (cls is null)
                continue;

            var entrants = BuildEntrantsForClass(cls.Id);
            if (entrants.Count == 0)
            {
                skipped.Add(cls.Name);
                continue;
            }

            entrants = ArrangeQualifyingEntrants(cls.Id, entrants, round, order);

            var groups = OverallQualifyingSeed.SplitHeats(entrants, cls.MaxRacersPerHeat,
                OverallQualifyingSeed.IsRanked(order));
            var heatCount = groups.Count;
            for (var heat = 1; heat <= heatCount; heat++)
            {
                var group = groups[heat - 1];

                RenumberEntrants(group);

                var session = new EventSessionDefinition
                {
                    ClassId = cls.Id,
                    ClassName = cls.Name,
                    SessionType = SessionType.Qualifying,
                    StartStyle = cls.QualStartStyle,
                    QualifyingCountBest = cls.QualifyingCountBest,
                    RaceFormat = cls.RaceFormat,
                    TargetLaps = cls.TargetLaps,
                    QualificationOrder = order,
                    Round = round,
                    Heat = heat,
                    ProgressStatus = EventSessionStatus.Planned,
                    Entrants = group
                };
                session.Name = BuildHeatName(session, heatCount);

                _activeEvent.Sessions.Add(session);
                builtCount++;
            }
        }

        RebuildSessionQueueOrder();
        RefreshPlannedSessions();
        RefreshEventRankings();
        EventSelectCombo.Items.Refresh();
        RefreshRaceDayQueue();
        await CaptureAndSaveSettingsAsync();

        FooterStatusText.Text = skipped.Count == 0
            ? $"Q{round} created: {builtCount} heat(s), sorted {order.ToDisplay()}."
            : $"Q{round} created. No drivers were assigned to: {string.Join(", ", skipped)}.";
    }

    private List<SessionEntrant> ArrangeQualifyingEntrants(
        string classId,
        List<SessionEntrant> entrants,
        int round,
        QualificationOrder order)
    {
        return order switch
        {
            QualificationOrder.Random => entrants.OrderBy(_ => Random.Shared.Next()).ToList(),

            QualificationOrder.Ranked => entrants
                .OrderBy(e => e.SeedRank <= 0 ? int.MaxValue : e.SeedRank)
                .ThenBy(e => DisplayName(e), StringComparer.OrdinalIgnoreCase)
                .ToList(),

            QualificationOrder.PreviousRound => ArrangeFromPreviousRound(classId, entrants, round),

            QualificationOrder.OverallRoundResults => OverallQualifyingSeed.SortEntrants(_activeEvent!.Sessions, classId, entrants, round),

            QualificationOrder.Manual => entrants
                .OrderBy(e => DisplayName(e), StringComparer.OrdinalIgnoreCase)
                .ToList(),

            _ => entrants
        };
    }

    private List<SessionEntrant> ArrangeFromPreviousRound(
        string classId,
        List<SessionEntrant> entrants,
        int round)
    {
        if (_activeEvent is null || round <= 1)
            return entrants;

        var resultOrder = GetCompletedRoundDriverOrder(classId, round - 1);
        if (resultOrder.Count > 0)
        {
            var resultIndex = resultOrder
                .Select((driverId, index) => new { driverId, index })
                .ToDictionary(x => x.driverId, x => x.index, StringComparer.OrdinalIgnoreCase);

            return entrants
                .OrderBy(e => resultIndex.TryGetValue(e.DriverId, out var index) ? index : int.MaxValue)
                .ThenBy(e => DisplayName(e), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // Fallback when the prior round has not been run yet: retain the planned
        // prior-round order rather than inventing a result.
        var priorOrder = _activeEvent.Sessions
            .Where(s => s.SessionType == SessionType.Qualifying &&
                        s.ClassId == classId &&
                        s.Round == round - 1)
            .OrderBy(s => s.Heat)
            .SelectMany(s => s.Entrants.OrderBy(e => e.CarNumber))
            .Select((entrant, index) => new { entrant.DriverId, index })
            .GroupBy(x => x.DriverId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Min(x => x.index), StringComparer.OrdinalIgnoreCase);

        if (priorOrder.Count == 0)
            return entrants.OrderBy(e => DisplayName(e), StringComparer.OrdinalIgnoreCase).ToList();

        return entrants
            .OrderBy(e => priorOrder.TryGetValue(e.DriverId, out var index) ? index : int.MaxValue)
            .ThenBy(e => DisplayName(e), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async void DeleteQualRound_Click(object sender, RoutedEventArgs e)
    {
        if (_raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired)
        {
            MessageBox.Show(this, "Finish or reset the live race before changing the race-day structure.", "Race in progress",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_activeEvent is null)
            return;

        if (!int.TryParse(QualRoundText.Text.Trim(), out var round) || round < 1)
        {
            MessageBox.Show(this, "Enter the qualification round number to delete.", "Delete round",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var sessions = _activeEvent.Sessions
            .Where(s => s.SessionType == SessionType.Qualifying && s.Round == round)
            .ToList();

        if (sessions.Count == 0)
        {
            MessageBox.Show(this, $"Q{round} does not exist.", "Delete round",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (sessions.Any(s => s.ProgressStatus == EventSessionStatus.Completed))
        {
            MessageBox.Show(
                this,
                $"Q{round} contains completed results and cannot be deleted from the event history.",
                "Completed round is locked",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (MessageBox.Show(
                this,
                $"Delete Q{round} and all {sessions.Count} of its heat(s)?",
                $"Delete Q{round}",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        foreach (var session in sessions)
            _activeEvent.Sessions.Remove(session);

        RebuildSessionQueueOrder();
        RefreshPlannedSessions();
        RefreshEventRankings();
        RefreshRaceDayQueue();
        await CaptureAndSaveSettingsAsync();
        FooterStatusText.Text = $"Q{round} deleted.";
    }

    private void PlannedSessionGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        LoadSelectedHeatEditor(SelectedPlannedSession);
    }


    private void PlannedSessionGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _sessionDragStartPoint = e.GetPosition(null);
        _draggedSession = (FindVisualParent<DataGridRow>(e.OriginalSource as DependencyObject)?.Item as EventRunRow)?.Session;
        if (_draggedSession?.ProgressStatus is EventSessionStatus.Completed or EventSessionStatus.Skipped)
            _draggedSession = null;
    }

    private void PlannedSessionGrid_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedSession is null || _activeEvent?.Status != EventStatus.Active)
            return;

        var current = e.GetPosition(null);
        if (Math.Abs(current.X - _sessionDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _sessionDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var data = new DataObject(HeatSessionDragFormat, _draggedSession);
        DragDrop.DoDragDrop(PlannedSessionGrid, data, DragDropEffects.Move);
        _draggedSession = null;
    }

    private void LoadSelectedHeatEditor(EventSessionDefinition? session)
    {
        SelectedHeatEntrants.Clear();

        if (session is null)
        {
            SelectedHeatTitleText.Text = "HEAT EDITOR";
            SelectedHeatInfoText.Text = "Select a qualification heat.";
            return;
        }

        foreach (var entrant in session.Entrants.OrderBy(e => e.CarNumber))
            SelectedHeatEntrants.Add(entrant);

        var cls = Classes.FirstOrDefault(c => c.Id == session.ClassId);
        var target = cls?.MaxRacersPerHeat ?? 19;

        SelectedHeatTitleText.Text = $"{session.ClassName} • Q{session.Round} • Heat {session.Heat}";
        SelectedHeatInfoText.Text =
            $"{session.StatusDisplay} • {session.Entrants.Count} racer(s) • automatic build target {target}. " +
            "Manual moves may exceed the target.";
    }

    private void HeatEntrantGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_activeEvent?.Status == EventStatus.Completed ||
            SelectedPlannedSession is EventSessionDefinition { ProgressStatus: EventSessionStatus.Completed or EventSessionStatus.Skipped })
        {
            _draggedHeatEntrant = null;
            _dragSourceHeat = null;
            return;
        }

        _heatDragStartPoint = e.GetPosition(null);
        _draggedHeatEntrant = FindVisualParent<DataGridRow>(e.OriginalSource as DependencyObject)?.Item as SessionEntrant;
        _dragSourceHeat = SelectedPlannedSession;
    }

    private void HeatEntrantGrid_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            _draggedHeatEntrant is null ||
            _dragSourceHeat is null)
            return;

        var current = e.GetPosition(null);
        if (Math.Abs(current.X - _heatDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _heatDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var data = new DataObject(HeatEntrantDragFormat, _draggedHeatEntrant);
        DragDrop.DoDragDrop(HeatEntrantGrid, data, DragDropEffects.Move);

        _draggedHeatEntrant = null;
        _dragSourceHeat = null;
    }

    private void PlannedSessionGrid_DragOver(object sender, DragEventArgs e)
    {
        var target = (FindVisualParent<DataGridRow>(e.OriginalSource as DependencyObject)?.Item as EventRunRow)?.Session;

        if (e.Data.GetDataPresent(HeatSessionDragFormat))
        {
            e.Effects = _draggedSession is not null && target is not null && target != _draggedSession &&
                        target.ProgressStatus is not EventSessionStatus.Completed and not EventSessionStatus.Skipped
                ? DragDropEffects.Move
                : DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = IsValidHeatMoveTarget(_dragSourceHeat, target) &&
                    e.Data.GetDataPresent(HeatEntrantDragFormat)
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void PlannedSessionGrid_Drop(object sender, DragEventArgs e)
    {
        if (_raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired)
        {
            FooterStatusText.Text = "Heat editing is locked while a race is live.";
            return;
        }

        if (_activeEvent?.Status != EventStatus.Active)
        {
            FooterStatusText.Text = "Completed events are read-only.";
            return;
        }

        var target = (FindVisualParent<DataGridRow>(e.OriginalSource as DependencyObject)?.Item as EventRunRow)?.Session;

        if (e.Data.GetDataPresent(HeatSessionDragFormat) &&
            e.Data.GetData(HeatSessionDragFormat) is EventSessionDefinition moved &&
            target is not null && moved != target &&
            moved.ProgressStatus is not EventSessionStatus.Completed and not EventSessionStatus.Skipped &&
            target.ProgressStatus is not EventSessionStatus.Completed and not EventSessionStatus.Skipped)
        {
            var movable = _activeEvent.Sessions
                .Where(s => s.ProgressStatus is not EventSessionStatus.Completed and not EventSessionStatus.Skipped)
                .OrderBy(s => s.QueueOrder)
                .ToList();
            movable.Remove(moved);
            var targetIndex = movable.IndexOf(target);
            if (targetIndex < 0) targetIndex = movable.Count;
            movable.Insert(targetIndex, moved);
            ApplyRemainingQueueOrder(movable);
            RefreshPlannedSessions(moved.Id);
            await CaptureAndSaveSettingsAsync();
            FooterStatusText.Text = $"Moved {moved.Name} in the race-day run order.";
            return;
        }

        if (!IsValidHeatMoveTarget(_dragSourceHeat, target) ||
            e.Data.GetData(HeatEntrantDragFormat) is not SessionEntrant entrant ||
            _dragSourceHeat is null || target is null)
            return;

        var source = _dragSourceHeat;
        if (!source.Entrants.Remove(entrant))
            return;

        target.Entrants.Add(entrant);
        RenumberEntrants(source.Entrants);
        RenumberEntrants(target.Entrants);
        var targetId = target.Id;

        if (source.Entrants.Count == 0)
        {
            var remove = MessageBox.Show(this,
                $"{source.Name} now has no drivers. Remove this empty heat?",
                "Empty heat", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (remove == MessageBoxResult.Yes)
            {
                _activeEvent.Sessions.Remove(source);
                ResequenceHeats(target.ClassId, target.Round);
            }
        }

        RebuildSessionQueueOrder();
        RefreshPlannedSessions(targetId);
        RefreshRaceDayQueue();
        LoadSelectedHeatEditor(target);
        await CaptureAndSaveSettingsAsync();
        FooterStatusText.Text = $"{DisplayName(entrant)} moved to {target.ClassName} Q{target.Round} Heat {target.Heat}.";
    }

    private void HeatEntrantGrid_DragOver(object sender, DragEventArgs e)
    {
        var selectedHeat = SelectedPlannedSession;
        e.Effects = selectedHeat is not null &&
                    selectedHeat == _dragSourceHeat &&
                    e.Data.GetDataPresent(HeatEntrantDragFormat)
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void HeatEntrantGrid_Drop(object sender, DragEventArgs e)
    {
        if (_raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired)
        {
            FooterStatusText.Text = "Heat editing is locked while a race is live.";
            return;
        }

        if (_activeEvent?.Status == EventStatus.Completed)
        {
            FooterStatusText.Text = "Completed events are read-only. Reopen the event to edit heat assignments.";
            return;
        }

        var heat = SelectedPlannedSession;
        if (heat is null ||
            heat != _dragSourceHeat ||
            e.Data.GetData(HeatEntrantDragFormat) is not SessionEntrant entrant)
            return;

        var targetEntrant = FindVisualParent<DataGridRow>(e.OriginalSource as DependencyObject)?.Item as SessionEntrant;
        var oldIndex = heat.Entrants.IndexOf(entrant);
        if (oldIndex < 0)
            return;

        heat.Entrants.RemoveAt(oldIndex);

        var newIndex = targetEntrant is null ? heat.Entrants.Count : heat.Entrants.IndexOf(targetEntrant);
        if (newIndex < 0)
            newIndex = heat.Entrants.Count;

        heat.Entrants.Insert(newIndex, entrant);
        RenumberEntrants(heat.Entrants);
        LoadSelectedHeatEditor(heat);
        HeatEntrantGrid.SelectedItem = entrant;

        await CaptureAndSaveSettingsAsync();
        FooterStatusText.Text = $"{DisplayName(entrant)} reordered in {heat.Name}.";
    }

    private async void MoveHeatEntrantUp_Click(object sender, RoutedEventArgs e)
    {
        if (_raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired)
        {
            FooterStatusText.Text = "Heat editing is locked while a race is live.";
            return;
        }

        if (_activeEvent?.Status == EventStatus.Completed)
        {
            FooterStatusText.Text = "Completed events are read-only. Reopen the event to edit heat assignments.";
            return;
        }

        await MoveSelectedHeatEntrantAsync(-1);
    }

    private async void MoveHeatEntrantDown_Click(object sender, RoutedEventArgs e)
    {
        if (_raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired)
        {
            FooterStatusText.Text = "Heat editing is locked while a race is live.";
            return;
        }

        if (_activeEvent?.Status == EventStatus.Completed)
        {
            FooterStatusText.Text = "Completed events are read-only. Reopen the event to edit heat assignments.";
            return;
        }

        await MoveSelectedHeatEntrantAsync(1);
    }

    private async Task MoveSelectedHeatEntrantAsync(int offset)
    {
        var heat = SelectedPlannedSession;
        var entrant = HeatEntrantGrid.SelectedItem as SessionEntrant;
        if (heat is null || entrant is null)
            return;

        if (heat.ProgressStatus is EventSessionStatus.Completed or EventSessionStatus.Skipped)
        {
            FooterStatusText.Text = "Completed/skipped heats are locked to preserve event history.";
            return;
        }

        var index = heat.Entrants.IndexOf(entrant);
        var newIndex = index + offset;
        if (index < 0 || newIndex < 0 || newIndex >= heat.Entrants.Count)
            return;

        heat.Entrants.RemoveAt(index);
        heat.Entrants.Insert(newIndex, entrant);
        RenumberEntrants(heat.Entrants);
        LoadSelectedHeatEditor(heat);
        HeatEntrantGrid.SelectedItem = entrant;
        await CaptureAndSaveSettingsAsync();
    }

    private static bool IsValidHeatMoveTarget(
        EventSessionDefinition? source,
        EventSessionDefinition? target)
    {
        return source is not null &&
               target is not null &&
               source != target &&
               source.ProgressStatus is not EventSessionStatus.Completed and not EventSessionStatus.Skipped &&
               target.ProgressStatus is not EventSessionStatus.Completed and not EventSessionStatus.Skipped &&
               source.SessionType == SessionType.Qualifying &&
               target.SessionType == SessionType.Qualifying &&
               source.Round == target.Round &&
               string.Equals(source.ClassId, target.ClassId, StringComparison.OrdinalIgnoreCase);
    }

    private void ResequenceHeats(string classId, int round)
    {
        if (_activeEvent is null)
            return;

        var heats = _activeEvent.Sessions
            .Where(s => s.SessionType == SessionType.Qualifying &&
                        s.ClassId == classId &&
                        s.Round == round)
            .OrderBy(s => s.Heat)
            .ToList();

        for (var i = 0; i < heats.Count; i++)
        {
            heats[i].Heat = i + 1;
            heats[i].Name = BuildHeatName(heats[i], heats.Count);
            RenumberEntrants(heats[i].Entrants);
        }
    }

    private static string BuildHeatName(EventSessionDefinition session, int heatCount)
    {
        return heatCount <= 1
            ? $"{session.ClassName} Q{session.Round}"
            : $"{session.ClassName} Q{session.Round} Heat {session.Heat}";
    }

    private static void RenumberEntrants(IList<SessionEntrant> entrants)
    {
        for (var i = 0; i < entrants.Count; i++)
            entrants[i].CarNumber = i + 1;
    }

    private static string DisplayName(SessionEntrant entrant)
    {
        return string.IsNullOrWhiteSpace(entrant.Nickname)
            ? entrant.DriverName
            : entrant.Nickname;
    }

    private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child is not null)
        {
            if (child is T match)
                return match;

            child = VisualTreeHelper.GetParent(child);
        }

        return null;
    }

    private void LoadSelectedSession_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPlannedSession is not EventSessionDefinition session)
        {
            MessageBox.Show(this, "Select a qualification heat first.", "Load heat",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        LoadSessionIntoRaceControl(session);
        MainTabs.SelectedItem = RaceTab;
    }

    private void LoadSessionIntoRaceControl(EventSessionDefinition session, bool saveSettings = true, bool preserveRaceDirector = false)
    {
        CancelPreRace();
        if (!preserveRaceDirector) CancelRaceDirectorCountdown();
        if (_activeEvent is not null) session = CombinedRaces.Run(_activeEvent.Sessions, session);
        _lapSpeech.Stop();
        if (_raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired)
        {
            MessageBox.Show(this, "End or reset the current race before loading another heat.", "Race in progress",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_resultAutoSaveInProgress)
        {
            FooterStatusText.Text = "Finishing the previous race result. Please wait a moment before loading another heat.";
            return;
        }

        if (_activeEvent is null)
        {
            MessageBox.Show(this, "Create or select a race-day event first.", "Race Dashboard",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (session.ProgressStatus == EventSessionStatus.Completed && session.Results.Count > 0)
        {
            LoadCompletedSessionForRecall(session);
            ReturnFocusToRaceDashboard();
            return;
        }

        if (_activeEvent.Status == EventStatus.Completed)
        {
            MessageBox.Show(this,
                "This event is completed. You can recall completed heats, or reopen the event before running another session.",
                "Completed event", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var cls = Classes.FirstOrDefault(c => c.Id == session.ClassId);
        if (cls is null)
            return;

        if (_loadedSession is null ||
            !string.Equals(_loadedSession.Id, session.Id, StringComparison.OrdinalIgnoreCase))
        {
            UnknownTransponderHits.Clear();
        }

        PrepareCheckInForSession(session.Id);
        _recallMode = false;
        _lapSpeech.Stop();
        _raceEngine.Reset();
        RecentLaps.Clear();
        ClearBreakoutNotices();
        Standings.Clear();

        foreach (var other in _activeEvent.Sessions.Where(s =>
                     s.ProgressStatus == EventSessionStatus.Loaded &&
                     !string.Equals(s.Id, session.Id, StringComparison.OrdinalIgnoreCase) &&
                     !(session.IsCombinedRace && session.CombinedMembers.Contains(s))))
        {
            other.ProgressStatus = EventSessionStatus.Planned;
        }

        session.ProgressStatus = EventSessionStatus.Loaded;
        _loadedSession = session;
        SessionRacers.Clear();

        foreach (var entrant in session.Entrants.OrderBy(e => e.CarNumber))
        {
            SessionRacers.Add(new RacerEntry
            {
                CarNumber = entrant.CarNumber,
                Enabled = true,
                DriverId = entrant.DriverId,
                DriverName = entrant.DriverName,
                Nickname = entrant.Nickname,
                ClassId = MemberFor(session,entrant)?.ClassId ?? cls.Id,
                ClassName = MemberFor(session,entrant)?.ClassName ?? cls.Name,
                ScoringGroupId = session.IsCombinedRace ? entrant.SourceSessionId : "",
                ClassColor = ColorFor(MemberFor(session,entrant)?.ClassId ?? cls.Id),
                MinimumLapSeconds = session.IsCombinedRace ? MinimumFor(session,entrant) : null,
                TransponderId = entrant.TransponderId
            });
        }

        _suppressUiEvents = true;
        try
        {
            RaceClassCombo.SelectedItem = cls;
            SelectComboByText(SessionTypeCombo, session.SessionType.ToString());
        }
        finally
        {
            _suppressUiEvents = false;
        }

        RaceEventText.Text = _activeEvent.Name;
        RaceSessionText.Text = session.Name;
        RaceMinutesText.Text = (_loadedSession?.RaceMinutesOverride ?? cls.MinutesFor(_loadedSession?.SessionType ?? GetSelectedSessionType())).ToString("0.###");
        MinimumLapText.Text = (_loadedSession?.MinimumLapSecondsOverride ?? cls.MinimumLapSeconds).ToString("0.###");
        StartStyleText.Text = session.StartStyle.ToDisplay();
        UpdateSessionRosterText();
        ShowLoadedRosterStandings(cls);
        if (session.RaceFormat == RaceFormat.Laps)
            RaceClockText.Text = $"Laps 0/{Math.Max(1, session.TargetLaps)}";
        ResetDriverLapPanelForSession();

        SetRaceSetupEnabled(true);
        StartRaceButton.IsEnabled = true;
        FalseStartButton.IsEnabled = false;
        StopRaceButton.IsEnabled = false;
        ResetRaceButton.IsEnabled = true;

        HeaderMessageText.Text = $"{_activeEvent.Name} • {session.Name}";
        FooterStatusText.Text = $"Loaded {session.Name} with {SessionRacers.Count} racers.";

        PlannedSessionGrid.Items.Refresh();
        SyncCombinedRun();
        RefreshRaceDayQueue();
        ReturnFocusToRaceDashboard();
        if (saveSettings)
            _ = SaveSettingsSafelyAsync();
    }

    private List<SessionEntrant> BuildEntrantsForClass(string classId)
    {
        if (_activeEvent is null)
            return [];

        var result = new List<SessionEntrant>();
        foreach (var assignment in _activeEvent.DriverAssignments
                     .Where(a => a.ClassId == classId)
                     .GroupBy(a => a.DriverId, StringComparer.OrdinalIgnoreCase)
                     .Select(g => g.First()))
        {
            var driver = Drivers.FirstOrDefault(d => d.Id == assignment.DriverId);
            if (driver is null)
                continue;

            result.Add(new SessionEntrant
            {
                DriverId = driver.Id,
                DriverName = driver.FullName,
                Nickname = driver.Nickname,
                TransponderId = assignment.TransponderId ?? string.Empty,
                SeedRank = assignment.SeedRank
            });
        }

        return result;
    }

    // -----------------------------
    // Race control
    // -----------------------------

    private void RaceClassCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents)
            return;
        _loadedSession = null;
        SessionRacers.Clear();
        UpdateSessionRosterText();
        UpdateRaceDefaultsFromClass();
    }

    private void SessionTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents)
            return;
        _loadedSession = null;
        UpdateRaceDefaultsFromClass(updateTiming: false);
    }

    private (bool IsLaps, int Target) SelectedPreStartLaps()
    {
        if (_loadedSession is { RaceFormat: RaceFormat.Laps } loaded)
            return (true, Math.Max(1, loaded.TargetLaps));
        if (_loadedSession is not null) return (false, 0);
        if (RaceClassCombo.SelectedItem is ClassDefinition cls)
        {
            var type = GetSelectedSessionType();
            if (type != SessionType.Practice && cls.FormatFor(type) == RaceFormat.Laps)
                return (true, Math.Max(1, cls.LapsFor(type)));
        }
        return (false, 0);
    }

    private void UpdateRaceDefaultsFromClass(bool updateTiming = true)
    {
        if (RaceClassCombo.SelectedItem is not ClassDefinition cls)
            return;
        var type = GetSelectedSessionType();
        if (updateTiming)
        {
            RaceMinutesText.Text = (_loadedSession?.RaceMinutesOverride ?? cls.MinutesFor(_loadedSession?.SessionType ?? GetSelectedSessionType())).ToString("0.###");
            MinimumLapText.Text = (_loadedSession?.MinimumLapSecondsOverride ?? cls.MinimumLapSeconds).ToString("0.###");
        }
        StartStyleText.Text = (_loadedSession?.StartStyle ?? GetConfiguredStartStyle(cls, type)).ToDisplay();
        if (!_recallMode && _raceEngine.State is RaceState.Ready or RaceState.FalseStart)
        {
            var (isLaps, target) = SelectedPreStartLaps();
            RaceClockText.Text = isLaps ? $"Laps 0/{target}"
                : RaceEngine.FormatClock(TimeSpan.FromMinutes(ParseRaceMinutesOrDefault()));
        }
        if (string.IsNullOrWhiteSpace(RaceSessionText.Text) || RaceSessionText.Text == "Ad Hoc Race")
            RaceSessionText.Text = $"{cls.Name} {type}";
    }

    private static StartStyle GetConfiguredStartStyle(ClassDefinition cls, SessionType type) => type switch
    {
        SessionType.Seeding or SessionType.Qualifying => cls.QualStartStyle,
        SessionType.Race => cls.RaceStartStyle,
        _ => StartStyle.Tone
    };

    private SessionType GetSelectedSessionType()
    {
        return Enum.TryParse<SessionType>(SelectedText(SessionTypeCombo), true, out var type) ? type : SessionType.Race;
    }

    private void LoadClassRacers_Click(object sender, RoutedEventArgs e) => LoadClassRacersInternal(showWarnings: true);

    private void LoadClassRacersInternal(bool showWarnings)
    {
        if (_raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired)
        {
            if (showWarnings)
                MessageBox.Show(this, "End or reset the current race before loading another roster.", "Race in progress",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_activeEvent is null || _activeEvent.Status == EventStatus.Completed)
        {
            if (showWarnings)
                MessageBox.Show(this, "Select an active race-day event first.", "Load racers",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _recallMode = false;

        if (RaceClassCombo.SelectedItem is not ClassDefinition cls)
            return;
        var entrants = BuildEntrantsForClass(cls.Id)
            .OrderBy(e => e.SeedRank <= 0 ? int.MaxValue : e.SeedRank)
            .ThenBy(e => string.IsNullOrWhiteSpace(e.Nickname) ? e.DriverName : e.Nickname)
            .ToList();

        if (entrants.Count == 0)
        {
            if (showWarnings)
                MessageBox.Show(this, $"No drivers are assigned to {cls.Name}. Add driver/class assignments first.", "Load racers",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var total = entrants.Count;
        entrants = entrants.Take(30).ToList();
        SessionRacers.Clear();
        for (var i = 0; i < entrants.Count; i++)
        {
            var entrant = entrants[i];
            SessionRacers.Add(new RacerEntry
            {
                CarNumber = i + 1,
                Enabled = true,
                DriverId = entrant.DriverId,
                DriverName = entrant.DriverName,
                Nickname = entrant.Nickname,
                ClassId = cls.Id,
                ClassName = cls.Name,
                TransponderId = entrant.TransponderId
            });
        }

        _loadedSession = null;
        RaceEventText.Text = _activeEvent?.Name ?? "Ad Hoc";
        RaceSessionText.Text = $"{cls.Name} {GetSelectedSessionType()}";
        UpdateRaceDefaultsFromClass();
        UpdateSessionRosterText();
        if (total > SessionRacers.Count)
            FooterStatusText.Text = $"Loaded the race roster for {cls.Name}. Additional class entries remain available when generating heats/mains.";
        else
            FooterStatusText.Text = $"Loaded {total} driver(s) for {cls.Name}.";
    }

    private void UpdateSessionRosterText()
    {
        SessionRosterText.Text = SessionRacers.Count == 0
            ? "No session roster loaded."
            : $"{SessionRacers.Count} racers • " + string.Join(" • ", SessionRacers.Take(5).Select(r => $"{r.CarNumber}:{r.DisplayName}")) +
              (SessionRacers.Count > 5 ? " …" : string.Empty);
    }

    private async void StartRaceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_directorNextLoaded && _betweenRaceCountdown is not null) CancelRaceDirectorCountdown();
        if (_preRace != null)
        {
            HoldPreRace();
            if (MessageBox.Show(this,"End the pre-race sequence and start now?", "Start early",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        }
        CancelPreRace();
        if (_practiceActive)
        {
            MessageBox.Show(this,
                "Practice is active. Stop Practice before starting a race.",
                "Race locked by Practice",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (_resultAutoSaveInProgress)
        {
            FooterStatusText.Text = "The completed result is still being saved. Please wait a moment.";
            return;
        }

        if (_loadedSession?.ProgressStatus == EventSessionStatus.Completed)
        {
            MessageBox.Show(this, "That heat is already complete. Load the Current Race from the event queue.", "Race Dashboard",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_recallMode)
        {
            MessageBox.Show(this, "This dashboard is showing a recalled result. Load a planned heat before starting.", "Race Dashboard",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_activeEvent is null || _activeEvent.Status == EventStatus.Completed)
        {
            MessageBox.Show(this, "Create/select an active race-day event before starting a race.", "Race Dashboard",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            if (SessionRacers.Count == 0)
                throw new InvalidOperationException("Load racers into the session before starting.");

            if (!double.TryParse(MinimumLapText.Text, out var minLapSeconds) || minLapSeconds < 0)
                throw new InvalidOperationException("Minimum lap time must be zero or greater.");

            var cls = RaceClassCombo.SelectedItem as ClassDefinition
                      ?? Classes.FirstOrDefault(c => c.Id == _loadedSession?.ClassId)
                      ?? throw new InvalidOperationException("Select a valid class before starting.");

            var raceFormat = _loadedSession?.RaceFormat ?? cls.FormatFor(GetSelectedSessionType());
            var targetLaps = _loadedSession?.TargetLaps > 0
                ? _loadedSession.TargetLaps
                : cls.LapsFor(GetSelectedSessionType());

            var minutes = cls.MinutesFor(GetSelectedSessionType());
            if (raceFormat == RaceFormat.Timed &&
                (!double.TryParse(RaceMinutesText.Text, out minutes) || minutes <= 0))
            {
                throw new InvalidOperationException("Enter a race duration greater than zero minutes.");
            }

            if (raceFormat == RaceFormat.Laps && targetLaps <= 0)
                throw new InvalidOperationException("The class must have a target lap count greater than zero.");

            var transponderOwners = SessionRacers
                .SelectMany(r => SplitTransponders(r.TransponderId).Select(t => new { Transponder = t, Racer = r.DisplayName }))
                .GroupBy(x => x.Transponder, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Select(x => x.Racer).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                .Select(g => g.Key)
                .ToArray();
            if (transponderOwners.Length > 0)
                throw new InvalidOperationException($"Duplicate transponder ID assigned to multiple racers: {string.Join(", ", transponderOwners)}");

            var sessionType = _loadedSession?.SessionType ?? GetSelectedSessionType();
            var startStyle = _loadedSession?.StartStyle ?? GetConfiguredStartStyle(cls, sessionType);

            var missingCheckIns = _raceCheckIn.MissingNames(SessionRacers);
            if (sessionType != SessionType.ClassPractice && missingCheckIns.Count > 0)
            {
                var message = RaceCheckInState.WarningMessage(missingCheckIns) +
                    "\n\nStart anyway? Choose No to wait for check-in.";
                var answer = MessageBox.Show(this, message, "Racers not checked in",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                ReturnFocusToRaceDashboard();
                if (answer != MessageBoxResult.Yes) return;
            }

            _raceAudio.Reset();
            if (_loadedSession is {IsCombinedRace:true}) CombinedRaces.Validate(_loadedSession.CombinedMembers,Classes.ToList());
            CancelRaceDirectorCountdown();
            BeginTrackRecordRace(cls, sessionType, raceFormat, minutes, targetLaps);
            var toneTime = DateTimeOffset.Now;
            _toneService.Play(_settings.StartTone, _settings.StartToneLength, _settings.StartToneFile);
            _endTonePlayed = false;
            _lapSpeech.Stop();
            _raceEngine.Start(
                SessionRacers,
                raceFormat == RaceFormat.Timed ? TimeSpan.FromMinutes(minutes) : TimeSpan.Zero,
                targetLaps,
                raceFormat,
                TimeSpan.FromSeconds(minLapSeconds),
                sessionType,
                startStyle,
                toneTime, _settings.RaceFinishGraceSeconds);
            _startCalls = startStyle == StartStyle.IndividualCrossing
                ? new StartCalls(StartingDrivers(), startStyle, Environment.TickCount64) : null;
            CaptureRacePersonalBestBaselines();

            if (_loadedSession is not null)
            {
                _loadedSession.ProgressStatus = EventSessionStatus.Running;
                _loadedSession.StartedAt = toneTime;
                _loadedSession.CompletedAt = null;
                _loadedSession.Results.Clear();
                _loadedSession.Laps.Clear();
                SyncCombinedRun();
                PlannedSessionGrid.Items.Refresh();
                RefreshRaceDayQueue();
            }

            RecentLaps.Clear();
            ClearDriverPassingHighlight();
        ClearBreakoutNotices();
            _resultAutoSaved = false;
            _resultAutoSaveInProgress = false;
            _lastRenderedRaceState = RaceState.Ready;
            _raceTimer.Start();
            SetRaceSetupEnabled(false);
            StartRaceButton.IsEnabled = false;
            FalseStartButton.IsEnabled = true;
            StopRaceButton.IsEnabled = true;

            await CaptureAndSaveSettingsAsync();
            RefreshRaceUi(DateTimeOffset.Now);
            LastPassingText.Text = startStyle switch
            {
                StartStyle.Tone => "Session started at the tone. Waiting for lap passings…",
                StartStyle.LeaderCrossing => $"Session armed. Car {_raceEngine.LeaderCarNumber} is the leader; all clocks start when that car crosses.",
                StartStyle.IndividualCrossing => "Session armed. Each racer's first crossing starts only that racer's clock.",
                _ => "Session started."
            };
            FooterStatusText.Text = LastPassingText.Text;
            ReturnFocusToRaceDashboard();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Cannot start session", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void FalseStartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_raceEngine.State is RaceState.Ready or RaceState.Complete)
            return;
        _lapSpeech.Stop();
        _raceEngine.FalseStart();
        if (_loadedSession is not null && _loadedSession.ProgressStatus == EventSessionStatus.Running)
            _loadedSession.ProgressStatus = EventSessionStatus.Loaded;
        SyncCombinedRun();
        PlannedSessionGrid.Items.Refresh();
        RefreshRaceDayQueue();
        _raceTimer.Stop();
        RecentLaps.Clear();
        Standings.Clear();
        ClearDriverPassingHighlight();
        ClearBreakoutNotices();
        _resultAutoSaved = false;
        _endTonePlayed = false;
        SetRaceSetupEnabled(true);
        StartRaceButton.IsEnabled = true;
        FalseStartButton.IsEnabled = false;
        StopRaceButton.IsEnabled = false;
        RefreshRaceUi(DateTimeOffset.Now);
        LastPassingText.Text = "FALSE START — all session timing and laps were cleared. Press START when ready to retry.";
        FooterStatusText.Text = LastPassingText.Text;
        ReturnFocusToRaceDashboard();
    }

    private async void StopRaceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_raceEngine.State is RaceState.Ready or RaceState.Complete)
            return;
        if (MessageBox.Show(this, "End the current race now? No more passings will be counted.", "End race",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _lapSpeech.Stop();
        _raceEngine.Stop(DateTimeOffset.Now);
        _raceTimer.Stop();
        RefreshRaceUi(DateTimeOffset.Now);
        SetRaceSetupEnabled(true);
        StartRaceButton.IsEnabled = _loadedSession is null && _activeEvent?.Status == EventStatus.Active;
        FalseStartButton.IsEnabled = false;
        StopRaceButton.IsEnabled = false;
        await AutoSaveCompletedRaceAsync();
    }

    private void ResetRaceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_resultAutoSaveInProgress)
        {
            FooterStatusText.Text = "The completed result is still being saved. Please wait a moment.";
            return;
        }

        if (_recallMode)
        {
            CancelPreRace();
            CancelRaceDirectorCountdown();
            _recallMode = false;
            _lapSpeech.Stop();
            _raceEngine.Reset();
            Standings.Clear();
            RecentLaps.Clear();
            RaceStateText.Text = Localization.UiLanguage.T("READY");
            RaceClockText.Text = _loadedSession?.RaceFormat == RaceFormat.Laps
                ? $"Laps 0/{Math.Max(1, _loadedSession.TargetLaps)}"
                : RaceEngine.FormatClock(TimeSpan.FromMinutes(ParseRaceMinutesOrDefault()));
            HeaderRaceStateText.Text = Localization.UiLanguage.T("READY");
            LastPassingText.Text = "Waiting for a passing…";
            StartRaceButton.IsEnabled = _activeEvent?.Status == EventStatus.Active &&
                                        _loadedSession is not null &&
                                        _loadedSession.ProgressStatus != EventSessionStatus.Completed;
            ResetRaceButton.IsEnabled = true;
            FooterStatusText.Text = "Recalled result cleared.";
            return;
        }

        if (_raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired)
        {
            if (MessageBox.Show(this, "Reset the current session and clear all timing?", "Reset",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
        }

        CancelPreRace();
        CancelRaceDirectorCountdown();
        _lapSpeech.Stop();
        _raceEngine.Reset();
        if (_loadedSession is not null &&
            _loadedSession.ProgressStatus is EventSessionStatus.Running or EventSessionStatus.Loaded)
        {
            _loadedSession.ProgressStatus = EventSessionStatus.Loaded;
            _loadedSession.StartedAt = null;
            _loadedSession.CompletedAt = null;
            _loadedSession.Results.Clear();
            _loadedSession.Laps.Clear();
            _loadedSession.Breakouts.Clear();
            SyncCombinedRun();
        }

        _raceTimer.Stop();
        RecentLaps.Clear();
        Standings.Clear();
        ClearDriverPassingHighlight();
        ClearBreakoutNotices();
        _resultAutoSaved = false;
        _endTonePlayed = false;
        SetRaceSetupEnabled(true);
        StartRaceButton.IsEnabled = _activeEvent?.Status == EventStatus.Active;
        FalseStartButton.IsEnabled = false;
        StopRaceButton.IsEnabled = false;
        _lastRenderedRaceState = RaceState.Ready;
        RefreshRaceUi(DateTimeOffset.Now);
        LastPassingText.Text = "Waiting for a passing…";
        PlannedSessionGrid.Items.Refresh();
        RefreshRaceDayQueue();
        FooterStatusText.Text = "Session reset.";
        _ = SaveSettingsSafelyAsync();
    }

    private void SetRaceSetupEnabled(bool enabled)
    {
        RaceSessionText.IsEnabled = enabled;
        RaceClassCombo.IsEnabled = enabled;
        SessionTypeCombo.IsEnabled = enabled;
        RaceMinutesText.IsEnabled = enabled;
        MinimumLapText.IsEnabled = enabled;
    }

    private void RaceTimer_Tick(object? sender, EventArgs e)
    {
        var now = DateTimeOffset.Now;
        _raceEngine.Tick(now);
        UpdateMasterEndTone(now);
        UpdateStartCalls();
        UpdateRaceAudio(now);
        RefreshRaceUi(now);
        if (_raceEngine.State == RaceState.Complete)
        {
            _raceTimer.Stop();
            _ = AutoSaveCompletedRaceAsync();
        }
    }

    private void RefreshRaceUi(DateTimeOffset now)
    {
        DashboardTrackRecordStrip?.Show(LiveTrackRecordNotice);
        if (_recallMode)
        {
            RenderRecalledRace();
            return;
        }

        var state = _raceEngine.State;
        if (state == RaceState.Complete && _lastRenderedRaceState != RaceState.Complete)
            BeginRaceDirectorCountdown(now);

        if (state == RaceState.Complete && _lastRenderedRaceState != RaceState.Complete && _raceEngine.AllDriversFinished)
        {
            _lapSpeech.StopLaps();
            _lapSpeech.Enqueue("All drivers are done.", _settings.RaceAnnouncementRate,
                _settings.LapSpeechVolume, _settings.LapSpeechVoice);
        }

        RaceStateText.Text = state switch
        {
            RaceState.Ready => "READY",
            RaceState.Armed => _raceEngine.StartStyle == StartStyle.LeaderCrossing ? "ARMED — WAITING LEADER" : "ARMED — INDIVIDUAL STARTS",
            RaceState.Running when _raceEngine.LapTargetReached => "FINISH — FINAL LAPS",
            RaceState.Running => _raceEngine.PracticeMode ? "PRACTICE" : "RACING",
            RaceState.TimeExpired => _raceEngine.StartStyle == StartStyle.IndividualCrossing ? "INDIVIDUAL CLOCKS — FINAL LAPS" : "TIME EXPIRED — FINAL LAP",
            RaceState.FalseStart => "FALSE START",
            RaceState.Complete => "COMPLETE",
            _ => state.ToString().ToUpperInvariant()
        };
        HeaderRaceStateText.Text = RaceStateText.Text;

        RaceClockText.Text = state switch
        {
            _ when SpectatorBetweenRaceCountdown => RaceDirectorDisplayClock(),
            RaceState.Complete => "0:00",
            RaceState.Ready or RaceState.FalseStart when SelectedPreStartLaps().IsLaps => $"Laps 0/{SelectedPreStartLaps().Target}",
            RaceState.Ready or RaceState.FalseStart => RaceEngine.FormatClock(TimeSpan.FromMinutes(ParseRaceMinutesOrDefault())),
            _ when _raceEngine.PracticeMode => "+" + RaceEngine.FormatClock(_raceEngine.GetMasterElapsed(now)),
            _ when _raceEngine.IsLappedRace => _raceEngine.LapsProgressDisplay,
            _ => RaceEngine.FormatMasterClock(_raceEngine.GetRemaining(now))
        };

        ReplaceStandings(_raceEngine.GetStandings(now));
        UpdateRacePersonalBestRows();
        RefreshRoundProjection();

        FastestSessionText.Text = RaceSummaryDisplay.Fastest(Standings);

        if (state == RaceState.Complete)
        {
            SetRaceSetupEnabled(true);
            StartRaceButton.IsEnabled = _activeEvent?.Status == EventStatus.Active && _loadedSession is null;
            FalseStartButton.IsEnabled = false;
            StopRaceButton.IsEnabled = false;
        }

        if (state != _lastRenderedRaceState)
        {
            HeaderMessageText.Text = state switch
            {
                RaceState.Ready => "Configure the session and press START.",
                RaceState.Armed when _raceEngine.StartStyle == StartStyle.LeaderCrossing => $"Waiting for leader Car {_raceEngine.LeaderCarNumber} to cross the line.",
                RaceState.Armed => "Each racer's first crossing starts that racer's own clock.",
                RaceState.Running when _raceEngine.StartStyle == StartStyle.IndividualCrossing => "Individual clocks are active; standings show each racer's own remaining time.",
                RaceState.Running => "Session is live.",
                RaceState.TimeExpired when _raceEngine.StartStyle == StartStyle.IndividualCrossing => "Racers finish only after their own clock expires and they cross again.",
                RaceState.TimeExpired => "Master clock expired. Each racer finishes on the next accepted pass.",
                RaceState.FalseStart => "False start — timing cleared.",
                RaceState.Complete => "Session complete. Additional passings are ignored.",
                _ => string.Empty
            };
            _lastRenderedRaceState = state;
        }
        HoldFinishedSpectatorFrame();
    }

    private void ReplaceStandings(IReadOnlyList<StandingRow> rows)
    {
        var now = DateTimeOffset.Now;

        var expired = _passingHighlightUntilByCar
            .Where(pair => now >= pair.Value)
            .Select(pair => pair.Key)
            .ToList();
        foreach (var carNumber in expired)
            _passingHighlightUntilByCar.Remove(carNumber);

        var incomingCars = rows.Select(r => r.CarNumber).ToHashSet();

        // Remove racers that are no longer in this heat.
        for (var i = Standings.Count - 1; i >= 0; i--)
        {
            if (!incomingCars.Contains(Standings[i].CarNumber))
                Standings.RemoveAt(i);
        }

        // Reuse the existing row object whenever possible. This is much faster
        // than clearing/recreating the DataGrid every 100 ms and allows the
        // crossing/new-best triggers to react immediately via INotifyPropertyChanged.
        for (var targetIndex = 0; targetIndex < rows.Count; targetIndex++)
        {
            var snapshot = rows[targetIndex];
            snapshot.ShowOverallQualifyingPosition = _loadedSession?.SessionType == SessionType.Qualifying;
            var existing = Standings.FirstOrDefault(r => r.CarNumber == snapshot.CarNumber);

            if (existing is null)
            {
                snapshot.IsLastPassing = IsPassingHighlightActive(snapshot.CarNumber, now);
                snapshot.IsMinimumLapViolationGlow = IsMinimumLapGlowActive(snapshot.CarNumber, now);
                snapshot.IsCheckedIn = _checkedInCars.Contains(snapshot.CarNumber);
                snapshot.ManualActionText =
                    _raceEngine.State is RaceState.Ready or RaceState.FalseStart
                        ? "CHECK IN"
                        : "PASS";
                Standings.Insert(Math.Min(targetIndex, Standings.Count), snapshot);
                existing = snapshot;
            }
            else
            {
                existing.CopyTimingFrom(snapshot);
                existing.ShowOverallQualifyingPosition = snapshot.ShowOverallQualifyingPosition;
                existing.IsLastPassing = IsPassingHighlightActive(existing.CarNumber, now);
                existing.IsMinimumLapViolationGlow = IsMinimumLapGlowActive(existing.CarNumber, now);
                existing.IsCheckedIn = _checkedInCars.Contains(existing.CarNumber);
                existing.ManualActionText =
                    _raceEngine.State is RaceState.Ready or RaceState.FalseStart
                        ? "CHECK IN"
                        : "PASS";

                var currentIndex = Standings.IndexOf(existing);
                if (currentIndex != targetIndex && currentIndex >= 0 && targetIndex < Standings.Count)
                    Standings.Move(currentIndex, targetIndex);
            }
        }

        if (_passingHighlightUntilByCar.Count == 0)
            _passingHighlightTimer?.Stop();
        if (_minimumLapGlowUntilByCar.Count == 0)
            _minimumLapGlowTimer?.Stop();
    }

    private void ManualCarButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: not null } button && int.TryParse(button.Tag.ToString(), out var carNumber))
            RegisterManualPassing(carNumber, "Manual Button");
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        // Manual announcements work anywhere in the main window, including
        // practice without an active race-day event. Never steal modified keys.
        var editingText = IsEditingText();
        if (TryGetCustomAnnouncement(_settings, key, modifiers, e.IsRepeat, editingText, out var announcement))
        {
            e.Handled = true;
            if (!SpeechCalloutQueue.PreservesQueuedLaps(_settings.LapSpeechBusyMode)) _lapSpeech.StopLaps();
            if (!_lapSpeech.Enqueue(announcement, _settings.RaceAnnouncementRate, _settings.LapSpeechVolume, _settings.LapSpeechVoice))
                FooterStatusText.Text = _lapSpeech.LastError ?? "Unable to play the custom announcement.";
            return;
        }
        if (e.IsRepeat || _activeEvent is null || MainTabs.SelectedItem != RaceTab || editingText)
            return;
        // Shortcut keys only apply on the race screen; never intercept typing or car-number hotkeys.
        if (modifiers == ModifierKeys.None && key.ToString().Equals(_settings.RaceStartShortcut, StringComparison.OrdinalIgnoreCase) &&
            StartRaceButton.IsEnabled && !_practiceActive && (_raceEngine.State is RaceState.Ready or RaceState.FalseStart))
        {
            e.Handled = true;
            StartRaceButton_Click(StartRaceButton, new RoutedEventArgs());
            return;
        }
        if (modifiers == ModifierKeys.None && key.ToString().Equals(_settings.RaceFalseStartShortcut, StringComparison.OrdinalIgnoreCase) &&
            FalseStartButton.IsEnabled && (_raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired))
        {
            e.Handled = true;
            FalseStartButton_Click(FalseStartButton, new RoutedEventArgs());
            return;
        }
        int? carNumber = null;

        if ((modifiers & ModifierKeys.Alt) == ModifierKeys.Alt &&
            (modifiers & (ModifierKeys.Control | ModifierKeys.Windows)) == ModifierKeys.None)
        {
            var digit = KeyToDigit(key);
            if (digit.HasValue && digit.Value is >= 0 and <= 9)
                carNumber = 10 + digit.Value;
        }
        else if (modifiers == ModifierKeys.None)
        {
            var digit = KeyToDigit(key);
            if (digit.HasValue && digit.Value is >= 1 and <= 9)
                carNumber = digit.Value;
        }

        if (carNumber is null)
            return;
        e.Handled = true;
        RegisterManualPassing(carNumber.Value, "Keyboard");
    }

    private void RegisterManualPassing(int carNumber, string source) =>
        RegisterPassingForCar(carNumber, source, DateTimeOffset.Now);

    private void RegisterPassingForCar(
        int carNumber,
        string source,
        DateTimeOffset timestamp)
    {
        if (_recallMode)
        {
            FooterStatusText.Text = "Recalled results are read-only. Load a planned heat to score a race.";
            return;
        }

        // Before START, the same manual PASS button / keyboard car number acts
        // as driver check-in. Decoder protocol parsers use this same car-detection
        // path once they resolve a transponder to a car number.
        if (_raceEngine.State is RaceState.Ready or RaceState.FalseStart)
        {
            if (MarkDriverCheckedIn(carNumber, source))
            {
                _toneService.Play(
                    _settings.PassingTone,
                    _settings.PassingToneLength,
                    _settings.PassingToneFile);

                Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
            }
            return;
        }

        UpdateMasterEndTone(timestamp);
        var lapTargetWasReached = _raceEngine.LapTargetReached;
        var result = _raceEngine.RegisterPassing(carNumber, source, timestamp);
        if (!lapTargetWasReached && _raceEngine.LapTargetReached && !_endTonePlayed)
        {
            _endTonePlayed = true;
            _lapSpeech.StopNonFinish();
            _toneService.Play(_settings.EndTone, _settings.EndToneLength, _settings.EndToneFile);
        }

        var shouldHighlightPassing = result.Code is PassingResultCode.StartCrossing or
            PassingResultCode.LapAccepted or
            PassingResultCode.MinimumLapRejected or
            PassingResultCode.PreStartRejected;

        // Check-in and visual passing feedback happen before the heavier standings
        // recalculation. This gives the operator an immediate response on the same
        // UI cycle as the crossing.
        if (shouldHighlightPassing)
        {
            MarkDriverCheckedIn(carNumber, source, announce: false);
            MarkDriverPassing(carNumber);
            ApplyImmediatePassingVisual(carNumber, result);
            Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
        }

        if (result.Code == PassingResultCode.MinimumLapRejected)
        {
            MarkMinimumLapViolation(carNumber);
            RefreshBreakoutNotices();
            RefreshDriverLapPanel();
            _toneService.Play(_settings.MinimumLapTone, _settings.MinimumLapToneLength, _settings.MinimumLapToneFile);
            Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
        }
        else if (result.Accepted || result.Code == PassingResultCode.PreStartRejected)
        {
            var firstCrossing = !_raceEngine.PracticeMode && result.Accepted && _raceAudio.FirstCrossing(carNumber);
            var spokeFinish = AnnounceDriverFinish(carNumber, result);
            if (result.DriverFinished && (_settings.RaceDriverFinishToneEnabled || spokeFinish))
            {
                if (_settings.RaceDriverFinishToneEnabled && (lapTargetWasReached || !_raceEngine.IsLappedRace))
                    _toneService.Play(_settings.DriverFinishTone, _settings.DriverFinishToneLength, _settings.DriverFinishToneFile);
                // The timed-race end cue belongs to master zero, not the final driver.
                if (_raceEngine.State == RaceState.Complete)
                {
                    if (_raceEngine.IsLappedRace) _endTonePlayed = true;
                    _lapSpeech.StopLaps();
                }
            }
            else if (firstCrossing && _settings.RaceFirstCrossingToneEnabled)
                _toneService.Play(_settings.FirstCrossingTone, _settings.FirstCrossingToneLength, _settings.FirstCrossingToneFile);
            else
            {
                var spokeLap = result.Code == PassingResultCode.LapAccepted && result.Lap is not null
                    && AnnounceRaceLap(result.Lap);
                if (!spokeLap)
                    _toneService.Play(_settings.PassingTone, _settings.PassingToneLength, _settings.PassingToneFile);
            }
        }

        if (!result.Accepted)
        {
            LastPassingText.Text = result.Message;
            FooterStatusText.Text = result.Message;
            RefreshRaceUi(DateTimeOffset.Now);
            return;
        }

        if (result.Lap is not null)
        {
            RefreshBreakoutNotices();
            RecentLaps.Insert(0, result.Lap);
            while (RecentLaps.Count > 250)
                RecentLaps.RemoveAt(RecentLaps.Count - 1);

            LastPassingText.Text = $"CAR {carNumber} • {result.Lap.DriverName} • LAP {result.Lap.LapNumber} • {RaceEngine.FormatLap(result.Lap.LapTime)}" +
                                   (result.Lap.Finished ? " • FINISHED" : string.Empty);
        }
        else
        {
            LastPassingText.Text = result.Message;
        }

        var trackRecord = TrackRecordOnFinish(result.Lap);
        FooterStatusText.Text = result.Message;
        RefreshDriverLapPanel();
        RefreshRaceUi(DateTimeOffset.Now);
        if (trackRecord is not null)
        {
            var driverId = SessionRacers.FirstOrDefault(r => r.CarNumber == carNumber)?.DriverId;
            var spokenName = Drivers.FirstOrDefault(d => d.Id == driverId)?.SpokenName ?? trackRecord.Driver;
            _lapSpeech.Enqueue(trackRecord.Announcement(spokenName), _settings.RaceAnnouncementRate,
                _settings.LapSpeechVolume, _settings.LapSpeechVoice);
        }

        // Force the final timing snapshot (position/gaps/averages) to paint now,
        // not on the next 100 ms dashboard timer tick.
        Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));

        if (_raceEngine.State == RaceState.Complete)
        {
            _raceTimer.Stop();
            _ = AutoSaveCompletedRaceAsync();
        }
    }

    private void UndoLastPassing_Click(object sender, RoutedEventArgs e)
    {
        if (_recallMode || _loadedSession?.ProgressStatus == EventSessionStatus.Completed)
        {
            FooterStatusText.Text = "Completed/recalled results are locked. Reopen and rerun the heat if a correction is required.";
            return;
        }

        _lapSpeech.Stop();
        var result = _raceEngine.UndoLastPassing(DateTimeOffset.Now);
        RecheckTrackRecords();
        FooterStatusText.Text = result.Message;
        LastPassingText.Text = result.Message;
        if (!result.Accepted)
            return;

        RebuildRecentLaps();
        RefreshBreakoutNotices();
        _resultAutoSaved = false;
        if (_raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired)
            _raceTimer.Start();
        RefreshRaceUi(DateTimeOffset.Now);
    }

    private void ClearBreakoutNotices()
    {
        _activeBreakoutNotices.Clear();
        BreakoutNoticePanel.Visibility = Visibility.Collapsed;
    }

    private void RefreshBreakoutNotices()
    {
        // Only a VALID scored crossing clears that driver's outstanding notices.
        // Keep each rejected crossing, including multiple breakouts by one driver.
        var latestValidByCar = _raceEngine.Laps
            .GroupBy(lap => lap.CarNumber)
            .ToDictionary(g => g.Key, g => g.Max(lap => lap.Timestamp));
        var active = _raceEngine.Breakouts
            .Where(b => !latestValidByCar.TryGetValue(b.CarNumber, out var validAt)
                        || b.Timestamp > validAt)
            .OrderBy(b => b.Timestamp)
            .ThenBy(b => b.Sequence)
            .Select(b => $"Breakout: {b.DriverName}  •  {b.LapTimeDisplay}")
            .ToArray();

        _activeBreakoutNotices.Clear();
        foreach (var notice in active)
            _activeBreakoutNotices.Add(notice);
        BreakoutNoticePanel.Visibility = active.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RebuildRecentLaps()
    {
        RecentLaps.Clear();
        foreach (var lap in _raceEngine.Laps.OrderByDescending(l => l.Sequence).Take(250))
            RecentLaps.Add(lap);
    }

    private async void SaveResults_Click(object sender, RoutedEventArgs e)
    {
        if (_resultAutoSaveInProgress)
        {
            FooterStatusText.Text = "The completed result is already being saved.";
            return;
        }

        if (_raceEngine.State == RaceState.Complete &&
            _loadedSession is not null &&
            _loadedSession.ProgressStatus != EventSessionStatus.Completed)
        {
            await PersistCompletedSessionAsync(_loadedSession);
        }

        var paths = await SaveResultsInternalAsync();
        if (paths is null)
            return;

        FooterStatusText.Text = $"Results saved: {Path.GetFileName(paths.Value.CsvPath)}";
        if (_raceEngine.State == RaceState.Complete)
            _resultAutoSaved = true;
    }

    private void OpenResults_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_resultService.ResultsDirectory);
        OpenFolder(_resultService.ResultsDirectory);
    }

    private async Task AutoSaveCompletedRaceAsync()
    {
        if (_resultAutoSaved || _resultAutoSaveInProgress || _raceEngine.State != RaceState.Complete)
            return;

        _resultAutoSaveInProgress = true;
        var completedSession = _loadedSession;

        try
        {
            // The event record is the primary historical record. Capture it first so a
            // slow CSV/JSON export cannot let the race director accidentally load the
            // next heat and redirect the finished result.
            if (completedSession is not null)
                await PersistCompletedSessionAsync(completedSession);

            var result = await SaveResultsInternalAsync();
            _resultAutoSaved = result is not null;
        }
        finally
        {
            _resultAutoSaveInProgress = false;
            RefreshRaceDayQueue();

            // Keep the completed heat on-screen until manual navigation or
            // the configured Race Director delay expires.
            RefreshDriverLapPanel();
        }
    }

    private async Task<(string JsonPath, string CsvPath)?> SaveResultsInternalAsync()
    {
        if (_recallMode && _loadedSession is not null && _activeEvent is not null)
        {
            try
            {
                var cls = Classes.FirstOrDefault(c => c.Id == _loadedSession.ClassId);
                var duration = (_loadedSession.RaceFormat == RaceFormat.Laps)
                    ? TimeSpan.Zero
                    : TimeSpan.FromMinutes(_loadedSession.RaceMinutesOverride ?? cls?.MinutesFor(_loadedSession.SessionType) ?? ParseRaceMinutesOrDefault());
                return await _resultService.SaveAsync(
                    _activeEvent.Name,
                    _loadedSession.ClassName,
                    _loadedSession.Name,
                    _loadedSession.SessionType,
                    _loadedSession.StartStyle,
                    _loadedSession.StartedAt,
                    duration,
                    _loadedSession.Results,
                    _loadedSession.Laps,
                    _loadedSession.Breakouts);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Save recalled results", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
        }

        try
        {
            var cls = RaceClassCombo.SelectedItem as ClassDefinition;
            var result = await _resultService.SaveAsync(
                RaceEventText.Text.Trim(),
                cls?.Name ?? "Class",
                RaceSessionText.Text.Trim(),
                _raceEngine.SessionType,
                _raceEngine.StartStyle,
                _raceEngine.StartedAt,
                _raceEngine.Duration,
                _raceEngine.GetStandings(DateTimeOffset.Now),
                _raceEngine.Laps,
                _raceEngine.Breakouts);
            return result;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Save results", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    private static IEnumerable<string> SplitTransponders(string? value) =>
        (value ?? string.Empty).Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // -----------------------------
    // Decoder / connection console
    // -----------------------------

    private int PreferredTrackmateBaudRate() => TrackmateProtocol.ResolveBaudRate(
        _settings.LastTrackmateBaudRate,
        TrackmateProtocol.IsProfile(_settings.LastConnectionType) ? _settings.LastBaudRate : null);

    private void ConnectionTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
            return;

        var wasTrackmate = e.RemovedItems.OfType<ComboBoxItem>()
            .Any(item => TrackmateProtocol.IsProfile(item.Content?.ToString() ?? string.Empty));
        var wasAmbRc = e.RemovedItems.OfType<ComboBoxItem>()
            .Any(item => AmbRcStartup.IsProfile(item.Content?.ToString() ?? string.Empty));
        var wasRc4 = e.RemovedItems.OfType<ComboBoxItem>()
            .Any(item => Rc4UsbProfile.IsProfile(item.Content?.ToString() ?? string.Empty));
        if (int.TryParse(EditableComboText(BaudCombo), out var previousBaud) && previousBaud > 0)
        {
            if (wasTrackmate) _settings.LastTrackmateBaudRate = previousBaud;
            if (wasAmbRc) _settings.LastAmbRcBaudRate = previousBaud;
            if (wasRc4) _settings.LastRc4BaudRate = previousBaud;
        }

        var mode = SelectedText(ConnectionTypeCombo);
        var isTrackmate = TrackmateProtocol.IsProfile(mode);
        var isAmbRc = AmbRcStartup.IsProfile(mode);
        var isRc4 = Rc4UsbProfile.IsProfile(mode);
        if (isTrackmate || isAmbRc || isRc4 || mode.StartsWith("I-Lap", StringComparison.Ordinal))
        {
            BaudCombo.Text = isTrackmate ? PreferredTrackmateBaudRate().ToString() :
                isAmbRc ? (_settings.LastAmbRcBaudRate ?? AmbRcStartup.BaudRate).ToString() :
                isRc4 ? Rc4UsbProfile.ResolveBaudRate(_settings.LastRc4BaudRate).ToString() : "9600";
            SelectComboByText(DataBitsCombo, "8");
            SelectComboByText(ParityCombo, "None");
            SelectComboByText(StopBitsCombo, "1");
            SelectComboByText(HandshakeCombo, "None");
        }
        else if (wasTrackmate || wasAmbRc || wasRc4)
        {
            BaudCombo.Text = _settings.LastBaudRate.ToString();
            if (wasRc4)
            {
                SelectComboByText(DataBitsCombo, _settings.LastDataBits);
                SelectComboByText(ParityCombo, _settings.LastParity);
                SelectComboByText(StopBitsCombo, _settings.LastStopBits);
                SelectComboByText(HandshakeCombo, _settings.LastHandshake);
            }
        }
        UpdateConnectionPanelVisibility();
    }

    private void UpdateConnectionPanelVisibility()
    {
        if (SerialGroup is null || LanGroup is null)
            return;
        var mode = SelectedText(ConnectionTypeCombo);
        SerialGroup.Visibility = (mode.StartsWith("USB", StringComparison.OrdinalIgnoreCase) || mode.StartsWith("I-Lap", StringComparison.Ordinal) || mode.StartsWith("Trackmate", StringComparison.Ordinal) || AmbRcStartup.IsProfile(mode) || Rc4UsbProfile.IsProfile(mode)) ? Visibility.Visible : Visibility.Collapsed;
        // RC4 uses the standard RS232 framing; a baud override remains available.
        var framingEditable = !Rc4UsbProfile.IsProfile(mode);
        DataBitsCombo.IsEnabled = ParityCombo.IsEnabled = StopBitsCombo.IsEnabled = HandshakeCombo.IsEnabled = framingEditable;
        OpenStintGroup.Visibility = mode.StartsWith("OpenStint", StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;
        LanGroup.Visibility = mode.StartsWith("LAN", StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshPorts_Click(object sender, RoutedEventArgs e) => RefreshPorts();

    private void RefreshPorts()
    {
        if (PortCombo is null)
            return;
        var wanted = PortCombo.SelectedItem?.ToString();
        if (string.IsNullOrWhiteSpace(wanted))
            wanted = _settings.LastComPort;

        PortCombo.Items.Clear();
        foreach (var port in PortDiscoveryService.GetPorts())
            PortCombo.Items.Add(port);

        if (!string.IsNullOrWhiteSpace(wanted) && PortCombo.Items.Contains(wanted))
            PortCombo.SelectedItem = wanted;
        else if (PortCombo.Items.Count > 0)
            PortCombo.SelectedIndex = 0;
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ConnectButton.IsEnabled = false;
            var factory = BuildTransportFactory();
            await _connection.StartAsync(factory, autoReconnect: true);
            DisconnectButton.IsEnabled = true;
            await CaptureAndSaveSettingsAsync();
        }
        catch (Exception ex)
        {
            DecoderDiagnostics.Write("CONNECT ERROR", "Connection request failed", ex);
            MessageBox.Show(this, ex.Message + "\n\nUse Decoder → OPEN LOGS for diagnostic details.", "Connection failed", MessageBoxButton.OK, MessageBoxImage.Warning);
            ConnectButton.IsEnabled = true;
            DisconnectButton.IsEnabled = false;
        }
    }

    private Func<IByteTransport> BuildTransportFactory()
    {
        var mode = SelectedText(ConnectionTypeCombo);
        if (mode.StartsWith("USB", StringComparison.OrdinalIgnoreCase) || mode.StartsWith("I-Lap", StringComparison.Ordinal) || mode.StartsWith("Trackmate", StringComparison.Ordinal) || AmbRcStartup.IsProfile(mode) || Rc4UsbProfile.IsProfile(mode))
        {
            var portName = PortCombo.SelectedItem?.ToString();
            if (string.IsNullOrWhiteSpace(portName))
                throw new InvalidOperationException("No COM port is selected. Connect the USB/serial device and press Refresh.");
            if (!int.TryParse(EditableComboText(BaudCombo), out var baud) || baud <= 0)
                throw new InvalidOperationException("Enter a valid baud rate.");
            if (!int.TryParse(SelectedText(DataBitsCombo), out var dataBits))
                throw new InvalidOperationException("Select valid data bits.");
            var parity = Enum.Parse<Parity>(SelectedText(ParityCombo), true);
            var stopBits = ParseStopBits(SelectedText(StopBitsCombo));
            var handshake = Enum.Parse<Handshake>(SelectedText(HandshakeCombo), true);
            return () => new SerialUsbTransport(portName, baud, dataBits, parity, stopBits, handshake, mode.StartsWith("I-Lap", StringComparison.Ordinal), mode.StartsWith("Trackmate", StringComparison.Ordinal), AmbRcStartup.IsProfile(mode), Rc4UsbProfile.IsProfile(mode));
        }

        if (mode.StartsWith("LAN", StringComparison.OrdinalIgnoreCase))
        {
            var host = HostText.Text.Trim();
            if (string.IsNullOrWhiteSpace(host))
                throw new InvalidOperationException("Enter the decoder IP address or host name.");
            if (!int.TryParse(TcpPortText.Text, out var port) || port is < 1 or > 65535)
                throw new InvalidOperationException("Enter a TCP port from 1 to 65535.");
            return () => new TcpTransport(host, port);
        }

        if (mode.StartsWith("OpenStint", StringComparison.Ordinal))
        {
            var host = OpenStintHostText.Text.Trim();
            if (string.IsNullOrWhiteSpace(host) || host.Any(char.IsWhiteSpace) || host.Contains('/') || host.Contains('*'))
                throw new InvalidOperationException("Enter the OpenStint decoder host name or IP address.");
            if (!int.TryParse(OpenStintPortText.Text, out var port) || port is < 1 or > 65535)
                throw new InvalidOperationException("Enter an OpenStint port from 1 to 65535 (default 5556).");
            return () => new OpenStintTransport(host, port);
        }
        return () => new SimulatorTransport();
    }

    private async void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        DisconnectButton.IsEnabled = false;
        await _connection.StopAsync();
        ConnectButton.IsEnabled = true;
    }

    private void Connection_StatusChanged(object? sender, TransportStatusEventArgs e)
    {
        if (e.State is TransportState.Connecting or TransportState.Disconnected or TransportState.Error)
        {
            _decoderIngress.ResetConnection();
            _trackmateUnrecognizedPackets = 0;
        }
        Dispatcher.Invoke(() =>
        {
            DecoderStatusText.Text = e.Message + (e.State == TransportState.Error ? " — see OPEN LOGS" : "");
            if (DecoderDiagnostics.LastWriteError is { } logError)
                FooterStatusText.Text = $"Unable to save decoder diagnostics: {logError}";
            if (e.State is TransportState.Connecting or TransportState.Disconnected)
                DecoderProtocolText.Text = "Protocol: Auto — waiting for data";
            DecoderStatusDot.Fill = e.State switch
            {
                TransportState.Connected => new SolidColorBrush(Color.FromRgb(53, 199, 111)),
                TransportState.Connecting => new SolidColorBrush(Color.FromRgb(234, 185, 72)),
                TransportState.Error => new SolidColorBrush(Color.FromRgb(229, 59, 59)),
                _ => new SolidColorBrush(Color.FromRgb(107, 114, 128))
            };

            HeaderDecoderIcon.Foreground = new SolidColorBrush(e.State switch
            {
                TransportState.Connected => Color.FromRgb(53, 199, 111),
                TransportState.Error => Color.FromRgb(255, 149, 50),
                _ => Color.FromRgb(229, 59, 59)
            });
            HeaderDecoderButton.ToolTip = "Decoder: " + e.Message;

            if (e.State == TransportState.Connected)
            {
                ConnectButton.IsEnabled = false;
                DisconnectButton.IsEnabled = true;
            }
            else if (e.State == TransportState.Disconnected && !_closing)
            {
                ConnectButton.IsEnabled = true;
                DisconnectButton.IsEnabled = false;
            }
        });
    }

    private void Connection_BytesReceived(object? sender, BytesReceivedEventArgs e)
    {
        // Timestamp immediately at ingress. Do not perform formatting, parsing,
        // file I/O, or UI work on the transport callback thread.
        var now = DateTimeOffset.Now;
        var transportName = _connection.CurrentTransport?.DisplayName ?? "Unknown";

        _trafficLogger.AppendReceived(transportName, e.Data, now);
        _decoderIngress.Enqueue(transportName, e.Data, now);
    }

    private void DecoderIngress_PacketFormatted(DecoderIngressService.FormattedPacket packet)
    {
        // Scoring has normal dispatcher priority; traffic rendering stays lower.
        if (packet.Passings.Count > 0)
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closing) return;
                foreach (var passing in packet.Passings)
                    ObserveDecoderPassing(passing, $"{packet.Transport} • {passing.Protocol}");
            }));
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            // Trackmate's physical serial baud must match the decoder output. Receiving bytes
            // does not mean that a valid crossing was decoded or counted as a lap.
            if (packet.Transport.StartsWith("Trackmate ", StringComparison.OrdinalIgnoreCase))
            {
                if (packet.Passings.Count > 0)
                    _trackmateUnrecognizedPackets = 0;
                else if (packet.DecodeSummary.Contains("Invalid Trackmate", StringComparison.OrdinalIgnoreCase))
                    _trackmateUnrecognizedPackets++;

                DecoderProtocolText.Text = _trackmateUnrecognizedPackets >= 5
                    ? "Trackmate: invalid passing data — check selected baud matches decoder serial output; see OPEN LOGS"
                    : $"Protocol: {packet.Protocol}";
            }
            else
            {
                _trackmateUnrecognizedPackets = 0;
                DecoderProtocolText.Text = $"Protocol: {packet.Protocol}";
            }
            _chunkCount++;
            _byteCount += packet.Bytes;
            Traffic.Add(new TrafficRow
            {
                Time = packet.Timestamp.ToString("HH:mm:ss.fff"),
                Transport = packet.Transport,
                Bytes = packet.Bytes,
                Hex = packet.Hex,
                Ascii = packet.Ascii,
                DecodeSummary = packet.DecodeSummary
            });

            while (Traffic.Count > 1000)
                Traffic.RemoveAt(0);

            ChunkCountText.Text = $"Chunks: {_chunkCount:N0}";
            ByteCountText.Text = $"Bytes: {_byteCount:N0}";
            if (!string.IsNullOrWhiteSpace(_trafficLogger.JsonLogPath))
                LogPathText.Text = _trafficLogger.JsonLogPath;
            if (Traffic.Count > 0)
                TrafficGrid.ScrollIntoView(Traffic[^1]);
        }));
    }

    private async Task LogTrafficAsync(string transportName, byte[] data, DateTimeOffset timestamp)
    {
        try
        {
            await _trafficLogger.AppendReceivedAsync(transportName, data, timestamp);
        }
        catch (Exception ex)
        {
            _ = Dispatcher.BeginInvoke(new Action(() => FooterStatusText.Text = $"Decoder logging error: {ex.Message}"));
        }
    }

    private void ClearTraffic_Click(object sender, RoutedEventArgs e)
    {
        Traffic.Clear();
        _chunkCount = 0;
        _byteCount = 0;
        ChunkCountText.Text = "Chunks: 0";
        ByteCountText.Text = "Bytes: 0";
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        var path = _trafficLogger.SessionDirectory;
        if (string.IsNullOrWhiteSpace(path))
        {
            path = ApplicationDataPaths.LogDirectory;
            Directory.CreateDirectory(path);
        }
        OpenFolder(path);
    }

    // -----------------------------
    // Helpers / close
    // -----------------------------

    private bool _closeFlushComplete;
    private bool _closeFlushInProgress;

    private async void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_closeFlushComplete) return;
        e.Cancel = true;
        if (_closeFlushInProgress) return;
        _closeFlushInProgress = true;
        _coalescedSaveTimer?.Stop();
        IsEnabled = false;
        try
        {
            // Closing must not destroy the process before a queued write finishes.
            await PersistSettingsNowAsync(reportFailureToCaller: true);
            _closeFlushComplete = true;
            Close();
        }
        catch (Exception ex)
        {
            AppCrashLogger.Log("Final database flush", ex);
            if (MessageBox.Show(this,
                    "Race Control could not finish saving. Exit anyway? Recent changes may be lost.\n\n" + ex.Message,
                    "Database save before exit", MessageBoxButton.YesNo, MessageBoxImage.Error,
                    MessageBoxResult.No) == MessageBoxResult.Yes)
            {
                _closeFlushComplete = true;
                Close();
            }
            else
                IsEnabled = true;
        }
        finally { _closeFlushInProgress = false; }
    }

    private async void MainWindow_Closed(object? sender, EventArgs e)
    {
        CancelPreRace();
        CancelRaceDirectorCountdown();
        _closing = true;
        await StopLanConnectionAsync();
        _localBoard?.Dispose();
        StopOnlinePublishing();
        _lapSpeech.Dispose();
        _raceTimer.Stop();
        try { await FinalizeAllPracticeOnCloseAsync(); } catch { }
        // The Closing handler flushed all queued UI changes before shutdown.
        await _stateWriter.DisposeAsync();
        await _connection.DisposeAsync();
        await _decoderIngress.DisposeAsync();
        await _trafficLogger.DisposeAsync();
    }

    private bool IsEditingText()
    {
        if (DashboardRoundCombo.IsDropDownOpen || CurrentRaceCombo.IsDropDownOpen ||
            DashboardRoundCombo.IsKeyboardFocusWithin || CurrentRaceCombo.IsKeyboardFocusWithin) return true;
        var focused = Keyboard.FocusedElement;
        return focused is TextBoxBase or ComboBox || (focused is DataGridCell cell && cell.IsEditing);
    }

    private static int? KeyToDigit(Key key) => key switch
    {
        Key.D0 or Key.NumPad0 => 0,
        Key.D1 or Key.NumPad1 => 1,
        Key.D2 or Key.NumPad2 => 2,
        Key.D3 or Key.NumPad3 => 3,
        Key.D4 or Key.NumPad4 => 4,
        Key.D5 or Key.NumPad5 => 5,
        Key.D6 or Key.NumPad6 => 6,
        Key.D7 or Key.NumPad7 => 7,
        Key.D8 or Key.NumPad8 => 8,
        Key.D9 or Key.NumPad9 => 9,
        _ => null
    };

    private double ParseRaceMinutesOrDefault() =>
        double.TryParse(RaceMinutesText.Text, out var minutes) && minutes > 0 ? minutes : 5;

    private static void OpenFolder(string path)
    {
        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
    }

    private static string SelectedText(ComboBox combo)
    {
        if (combo.SelectedItem is ComboBoxItem item)
            return item.Content?.ToString() ?? string.Empty;
        return combo.SelectedItem?.ToString() ?? combo.Text;
    }

    private static string EditableComboText(ComboBox combo) =>
        !string.IsNullOrWhiteSpace(combo.Text) ? combo.Text.Trim() : SelectedText(combo);

    private static void SelectComboByText(ComboBox combo, string text)
    {
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Content?.ToString(), text, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }

    private static StopBits ParseStopBits(string value) => value switch
    {
        "1" => StopBits.One,
        "1.5" => StopBits.OnePointFive,
        "2" => StopBits.Two,
        _ => throw new InvalidOperationException("Invalid stop bits setting.")
    };

    private static string FormatHex(ReadOnlySpan<byte> data)
    {
        const int maxShown = 256;
        var shown = data.Length > maxShown ? data[..maxShown] : data;
        var sb = new StringBuilder(shown.Length * 3);
        for (var i = 0; i < shown.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(shown[i].ToString("X2"));
        }
        if (data.Length > maxShown)
            sb.Append($" … (+{data.Length - maxShown} bytes)");
        return sb.ToString();
    }
}
