using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;
using IMRCRaceControl.Services;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private CancellationTokenSource? _lanStop;
    private Task? _lanTask;
    private string _lanStatus = "Local database only.";
    private bool _lanApplying;
    private bool LanTimingBusy => _practiceActive || _resultAutoSaveInProgress ||
        _raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired;

    private IEnumerable<ClassDefinition> CurrentTrackClasses() => Classes.Where(c =>
        string.IsNullOrWhiteSpace(c.TrackId) || c.TrackId == _settings.Track.Id);
    private IEnumerable<RaceDayEventDefinition> CurrentTrackEvents() => Events.Where(e =>
        e.Track?.Id == _settings.Track.Id || (e.Track is null && _settings.Track.Id == _settings.LegacyTrackId));

    private void NormalizeTrackCatalog()
    {
        _settings.ConfiguredTracks ??= [];
        _settings.TrackOnlinePublishing ??= new();
        _settings.LanConnection ??= new();
        if (string.IsNullOrWhiteSpace(_settings.LegacyTrackId)) _settings.LegacyTrackId = _settings.Track.Id;
        if (!Guid.TryParse(_settings.LanConnection.NodeId, out _)) _settings.LanConnection.NodeId = Guid.NewGuid().ToString("N");
        var i = _settings.ConfiguredTracks.FindIndex(t => t.Id == _settings.Track.Id);
        if (i < 0) _settings.ConfiguredTracks.Add(_settings.Track.Snapshot());
        else _settings.ConfiguredTracks[i] = _settings.Track.Snapshot();
        foreach (var cls in _settings.Classes.Where(c => string.IsNullOrWhiteSpace(c.TrackId)))
            cls.TrackId = _settings.LegacyTrackId;
        _settings.TrackOnlinePublishing[_settings.Track.Id] = _settings.OnlinePublishing;
    }

    private void ApplyPhysicalTrackFilters()
    {
        CollectionViewSource.GetDefaultView(Classes).Filter = o => o is ClassDefinition c &&
            (string.IsNullOrWhiteSpace(c.TrackId) || c.TrackId == _settings.Track.Id);
        CollectionViewSource.GetDefaultView(Events).Filter = o => o is RaceDayEventDefinition e &&
            (e.Track?.Id == _settings.Track.Id || (e.Track is null && _settings.Track.Id == _settings.LegacyTrackId));
    }

    private void RefreshPhysicalTrackTabs()
    {
        PhysicalTracksPanel.Children.Clear();
        foreach (var track in _settings.ConfiguredTracks)
        {
            var id = track.Id;
            var button = new Button
            {
                Content = string.IsNullOrWhiteSpace(track.Name) ? "Home track" : track.Name,
                Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(12, 5, 12, 5),
                FontWeight = id == _settings.Track.Id ? FontWeights.Bold : FontWeights.Normal,
                ToolTip = $"Physical track UUID: {id}"
            };
            if (id == _settings.Track.Id) button.BorderBrush = new SolidColorBrush(Color.FromRgb(71, 162, 232));
            button.Click += async (_, _) => await SwitchPhysicalTrackAsync(id);
            PhysicalTracksPanel.Children.Add(button);
        }
        if (_settings.ConfiguredTracks.Count < 5 && _settings.LanConnection.Mode != "Client")
        {
            var add = new Button { Content = "+ Track", Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(12, 5, 12, 5) };
            add.Click += async (_, _) =>
            {
                if (!CanSwitchPhysicalTrack()) return;
                var box = new TextBox { Margin = new Thickness(0, 6, 0, 10), MinWidth = 270 };
                var ok = new Button { Content = "Add track", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
                var panel = new StackPanel { Margin = new Thickness(16) };
                panel.Children.Add(new TextBlock { Text = "Name of physical track" }); panel.Children.Add(box); panel.Children.Add(ok);
                var dialog = new Window { Owner = this, Title = "Add physical track", SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel };
                ok.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(box.Text)) dialog.DialogResult = true; };
                if (dialog.ShowDialog() != true || _settings.ConfiguredTracks.Count >= 5) return;
                if (_settings.ConfiguredTracks.Any(t => string.Equals(t.Name, box.Text.Trim(), StringComparison.OrdinalIgnoreCase))) { MessageBox.Show(this, "That track name already exists."); return; }
                var track = new TrackProfile { Name = box.Text.Trim() };
                _settings.ConfiguredTracks.Add(track);
                await SwitchPhysicalTrackAsync(track.Id);
            };
            PhysicalTracksPanel.Children.Add(add);
        }
    }

    private bool CanSwitchPhysicalTrack()
    {
        if (LanTimingBusy || _onlineBusy || _lanApplying || _activeEvent?.Status == EventStatus.Active)
        {
            MessageBox.Show(this, "Finish the active event, practice and outstanding uploads before changing physical tracks.", "Switch physical track");
            return false;
        }
        return true;
    }

    private async Task SwitchPhysicalTrackAsync(string id)
    {
        if (id == _settings.Track.Id || !CanSwitchPhysicalTrack()) return;
        var next = _settings.ConfiguredTracks.FirstOrDefault(t => t.Id == id);
        if (next is null) return;
        await CaptureAndSaveSettingsAsync(reportFailureToCaller: true);
        _settings.Track = next.Snapshot();
        _settings.OnlinePublishing = _settings.TrackOnlinePublishing.GetValueOrDefault(id) ?? new OnlinePublishingSettings();
        _activeEvent = null; _loadedSession = null; _recallMode = false;
        _raceEngine.Reset(); SessionRacers.Clear(); Standings.Clear(); RecentLaps.Clear(); ClearBreakoutNotices();
        _suppressUiEvents = true;
        try
        {
            ApplyPhysicalTrackFilters();
            _activeEvent = CurrentTrackEvents().FirstOrDefault(e => e.Status == EventStatus.Active);
            EventSelectCombo.SelectedItem = _activeEvent;
            RaceClassCombo.SelectedItem = CurrentTrackClasses().FirstOrDefault();
        }
        finally { _suppressUiEvents = false; }
        LoadTrackInfo(); ReadSavedOnlineSettingsIntoPanel(); UpdateWebsiteIndicator();
        LoadEventToEditor(_activeEvent); UpdateRaceDashboardAvailability(); RebuildSessionQueueOrder(); RefreshRaceDayFlow();
        RefreshAssignmentRows();
        await CaptureAndSaveSettingsAsync(reportFailureToCaller: true);
        TrySaveOnlineRecovery();
    }

    private void SetLanStatus(string message, string state)
    {
        _lanStatus = message;
        HeaderLanButton.ToolTip = message;
        HeaderLanLabel.Text = _settings.LanConnection.Mode switch { "Host" => "DB HOST", "Client" => "DB CLIENT", _ => "DB LOCAL" };
        HeaderLanIcon.BeginAnimation(UIElement.OpacityProperty, null);
        HeaderLanIcon.Opacity = 1;
        HeaderLanIcon.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(state switch
        {
            "Current" => "#35C76F", "Transfer" => "#F2C84B", "Error" => "#E53B3B", _ => "#808080"
        }));
        if (state == "Transfer")
            HeaderLanIcon.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, .28, TimeSpan.FromMilliseconds(400))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
    }

    private async void HeaderLanButton_Click(object sender, RoutedEventArgs e)
    {
        var settings = _settings.LanConnection;
        var panel = new StackPanel { Margin = new Thickness(18), Width = 510 };
        var status = new TextBlock { Text = _lanStatus, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,12) };
        var mode = new ComboBox { ItemsSource = new[] { "Standalone", "Host", "Client" }, SelectedItem = settings.Mode, Margin = new Thickness(0,4,0,8) };
        var name = new TextBlock { Text = "Host discovery (local network only)" };
        var hosts = new ComboBox { DisplayMemberPath = "Name", Margin = new Thickness(0,4,0,4) };
        var scan = new Button { Content = "Find hosts automatically", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,0,0,8) };
        var address = new TextBox { Text = settings.HostAddress, Margin = new Thickness(0,4,0,8) };
        var key = new TextBox { Text = "", Margin = new Thickness(0,4,0,8), TextWrapping = TextWrapping.Wrap };
        var instruction = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,4,0,12),
            Text = "Host: keep Race Control open and allow Windows Firewall on private networks. Client: paste the host pairing code once. A saved host is automatically rediscovered when its IP changes. Manual IP is available if discovery broadcasts are blocked." };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var save = new Button { Content = "Apply", IsDefault = true, Margin = new Thickness(0,0,8,0) };
        var cancel = new Button { Content = "Close", IsCancel = true };
        buttons.Children.Add(save); buttons.Children.Add(cancel);
        foreach (var child in new UIElement[] { status, new TextBlock { Text = "Database mode" }, mode, name, hosts, scan,
            new TextBlock { Text = "Manual host IPv4 (optional)" }, address,
            new TextBlock { Text = "Host pairing code (copy from host; leave blank to retain saved code)" }, key, instruction, buttons })
            panel.Children.Add(child);
        var dialog = new Window { Owner = this, Title = "Local network database", SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel };
        string? generatedHostKey = null;
        void ShowHostCode()
        {
            if ((string?)mode.SelectedItem != "Host") { key.Clear(); return; }
            try
            {
                generatedHostKey ??= settings.Mode == "Host" && settings.ProtectedPairingKey.Length > 0 ?
                    OnlineSecret.Unprotect(settings.ProtectedPairingKey) : LanDatabaseHost.CreatePairingKey();
                key.Text = settings.NodeId + ":" + generatedHostKey;
            }
            catch { status.Text = "E-02 - Unable to read the saved pairing key."; }
        }
        mode.SelectionChanged += (_, _) => ShowHostCode();
        if (settings.Mode == "Host") ShowHostCode();
        hosts.SelectionChanged += (_, _) =>
        {
            if (hosts.SelectedItem is LanHostAdvertisement selected) address.Text = selected.Address;
        };
        async Task Discover()
        {
            scan.IsEnabled = false; status.Text = "Searching your local network...";
            try
            {
                var list = await LanHostDiscovery.FindAsync(TimeSpan.FromSeconds(2));
                hosts.ItemsSource = list;
                hosts.SelectedItem = list.FirstOrDefault(h=>h.HostId==settings.HostId) ?? (list.Count==1 ? list[0] : null);
                status.Text = list.Count == 0 ? "E-01 - No host found. Check firewall/private network or enter the host IP." : $"{list.Count} host computer(s) found. Select the correct host.";
            }
            catch (Exception ex) { status.Text = "E-01 - Discovery failed: " + ex.Message; }
            finally { scan.IsEnabled = true; }
        }
        scan.Click += async (_, _) => await Discover();
        dialog.Loaded += async (_, _) => { if (settings.Mode != "Host") await Discover(); };
        save.Click += (_, _) =>
        {
            if (LanTimingBusy || _lanApplying || _activeEvent?.Status==EventStatus.Active) { status.Text = "Finish the current event or practice before changing database mode."; return; }
            var nextMode = (string?)mode.SelectedItem ?? "Standalone";
            try
            {
                string hostId = settings.HostId, pair = "";
                int port = LanHostDiscovery.DatabasePort;
                var hostAddress = address.Text.Trim();
                if (nextMode == "Host")
                {
                    hostId = settings.NodeId;
                    pair = generatedHostKey ?? throw new ArgumentException("Generate the host pairing code.");
                    hostAddress = "127.0.0.1";
                }
                else if (nextMode == "Client")
                {
                    if (key.Text.Trim().Length > 0)
                    {
                        var parts = key.Text.Trim().Split(':', 2);
                        if (parts.Length != 2 || !Guid.TryParse(parts[0], out _)) throw new ArgumentException("Paste the complete host pairing code.");
                        hostId = parts[0]; pair = parts[1];
                    }
                    else if (settings.Mode == "Client" && settings.ProtectedPairingKey.Length > 0)
                        pair = OnlineSecret.Unprotect(settings.ProtectedPairingKey);
                    else throw new ArgumentException("Paste the pairing code from the host.");
                    if (hosts.SelectedItem is LanHostAdvertisement advert && advert.HostId == hostId)
                    { hostAddress = advert.Address; port = advert.Port; }
                    if (hostAddress.Length > 0 && (!IPAddress.TryParse(hostAddress,out var ip) || !LanHostDiscovery.IsPrivateIPv4(ip)))
                        throw new ArgumentException("Enter a private local IPv4 address (or leave blank for auto-detection).");
                }
                if (nextMode != "Standalone")
                {
                    _ = LanDatabaseHost.ValidateKey(pair);
                    if (!Guid.TryParse(hostId,out _)) throw new ArgumentException("Host identity missing.");
                    // Joining merges UUID-keyed data. A conflicting same-UUID edit is never overwritten.
                    if (nextMode=="Client" && settings.Mode!="Client" &&
                        MessageBox.Show(dialog,"Pair with this host and merge saved roster and race records by UUID? Back up both databases first. Conflicting records will stop synchronization without overwriting either copy.", "Connect local database",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                }
                settings.Mode=nextMode; settings.HostId=hostId; settings.HostAddress=hostAddress; settings.HostPort=port;
                if (nextMode!="Standalone") settings.ProtectedPairingKey=OnlineSecret.Protect(pair);
                dialog.DialogResult=true;
            }
            catch (Exception ex) { status.Text="E-02 - "+ex.Message; }
        };
        if (dialog.ShowDialog()!=true) return;
        await StopLanConnectionAsync();
        try { await CaptureAndSaveSettingsAsync(reportFailureToCaller:true); StartLanConnection(); RefreshPhysicalTrackTabs(); }
        catch (Exception ex) { SetLanStatus("E-09 - Could not save connection: "+ex.Message,"Error"); }
    }

    private void StartLanConnection()
    {
        if (_previewOnly || _closing) return;
        var settings = _settings.LanConnection;
        if (settings.Mode=="Standalone") { SetLanStatus("Local database only. Click to configure Host or Client.", "Local"); return; }
        var config = JsonSerializer.Deserialize<LanConnectionSettings>(JsonSerializer.Serialize(settings))!;
        _lanStop=new CancellationTokenSource();
        SetLanStatus("Connecting to local database host...", "Transfer");
        var token=_lanStop.Token;
        _lanTask=Task.Run(()=>RunLanConnectionAsync(config,token));
    }

    private async Task StopLanConnectionAsync()
    {
        var stop=_lanStop; var task=_lanTask; _lanStop=null; _lanTask=null;
        if (stop is null) return;
        stop.Cancel();
        try { if(task is not null) await task; }
        catch(OperationCanceledException) { }
        finally { stop.Dispose(); }
    }

    private async Task RunLanConnectionAsync(LanConnectionSettings config, CancellationToken token)
    {
        LanDatabaseHost? host=null; LanHostDiscovery? discovery=null;
        async Task Status(string message,string state)
        {
            if (!token.IsCancellationRequested) await Dispatcher.InvokeAsync(()=>SetLanStatus(message,state));
        }
        try
        {
            var pair=OnlineSecret.Unprotect(config.ProtectedPairingKey);
            var replica=new LanLocalReplica(_database.DatabasePath,config.HostId,config.Mode=="Host");
            replica.Initialize();
            if(config.Mode=="Host")
            {
                var store=new LanDatabaseStore(Path.Combine(Path.GetDirectoryName(_database.DatabasePath)!,"LanShared-"+config.HostId+".db"),config.HostId);
                host=new LanDatabaseHost(store,pair);
                discovery=new LanHostDiscovery(config.HostId,Environment.MachineName,host.Port);
                config.HostAddress="127.0.0.1"; config.HostPort=host.Port;
            }
            var address=config.HostAddress; int port=config.HostPort;
            bool discoverFirst=config.Mode=="Client";
            while(!token.IsCancellationRequested)
            {
                try
                {
                    if (discoverFirst)
                    {
                        var candidates=await LanHostDiscovery.FindAsync(TimeSpan.FromSeconds(2),token);
                        var found=candidates.FirstOrDefault(h=>h.HostId==config.HostId);
                        if(found is not null) { address=found.Address; port=found.Port; }
                        discoverFirst=false;
                    }
                    if(!IPAddress.TryParse(address,out var ip) || !LanHostDiscovery.IsPrivateIPv4(ip))
                        throw new IOException("No connection to Host Computer. Waiting for auto-discovery.");
                    var trackId=await Dispatcher.InvokeAsync(()=>string.IsNullOrWhiteSpace(_settings.Track.Name)?"":_settings.Track.Id);
                    var pending=replica.PendingChanges();
                    if(pending.Length>0) await Status("Sending database changes to host...","Transfer");
                    var reply=await LanDatabaseHost.ExchangeAsync(ip,port,pair,new LanRequest(config.HostId,config.NodeId,trackId,replica.Cursor(),pending.Select(p=>p.Change).ToArray()),token);
                    if(reply.Error is not null) { await Status(reply.Error,"Error"); await Task.Delay(3000,token); continue; }
                    replica.Acknowledge(pending,reply.Accepted);
                    var incoming=replica.PrepareIncoming(reply);
                    if(incoming.Length>0)
                    {
                        await Status("Receiving database changes. Waiting for a safe point between races...","Transfer");
                        var apply=await Dispatcher.InvokeAsync(()=>ApplyLanIncomingAsync(incoming));
                        if(!await apply) { await Task.Delay(2000,token); continue; }
                    }
                    replica.FinishIncoming(reply);
                    if(pending.Length>0||reply.Changes.Length>0) await Status("Synchronizing saved database changes...","Transfer");
                    else await Status($"Database current • {DateTime.Now:T} • {address}","Current");
                    await Task.Delay(pending.Length>0||incoming.Length>0?350:3000,token);
                }
                catch(OperationCanceledException) when(token.IsCancellationRequested) { break; }
                catch(Exception ex)
                {
                    // Local timing never waits for a remote connection.
                    var message=ex.Message.StartsWith("E-",StringComparison.Ordinal) ? ex.Message :
                        ex is CryptographicException ? "E-02 - Pairing key or host identity is incorrect." :
                        "E-01 - No connection to Host Computer. "+ex.Message;
                    await Status(message,"Error"); discoverFirst=config.Mode=="Client";
                    await Task.Delay(3000,token);
                }
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception ex) { await Status(ex.Message.StartsWith("E-")?ex.Message:"E-09 - LAN database could not start: "+ex.Message,"Error"); }
        finally
        {
            if(discovery is not null) await discovery.DisposeAsync();
            if(host is not null) await host.DisposeAsync();
        }
    }

    private async Task<bool> ApplyLanIncomingAsync(LanLocalReplica.Incoming[] incoming)
    {
        if(_closing || _lanApplying || LanTimingBusy || !IsEnabled || IsEditingText() ||
            _coalescedSaveTimer?.IsEnabled==true || _settingsSaveGate.CurrentCount==0 || _onlineBusy) return false;
        var changes=incoming.Select(x=>x.Change).ToArray();
        if(_activeEvent?.Status==EventStatus.Active) return false;
        // Compare the live in-memory record as well as the committed SQLite row.
        // An edit queued just before the network reply must not be overwritten.
        foreach(var item in incoming)
        {
            var ch=item.Change;
            object? live=ch.Kind switch
            {
                "Drivers"=>Drivers.FirstOrDefault(d=>d.Id==ch.Id),
                "Classes"=>Classes.FirstOrDefault(d=>d.Id==ch.Id),
                "DriverClassAssignments"=>_driverAssignments.FirstOrDefault(d=>d.Id==ch.Id),
                "Events"=>Events.FirstOrDefault(d=>d.Id==ch.Id),
                "Series"=>SeriesDefinitions.FirstOrDefault(d=>d.Id==ch.Id),
                "Tracks"=>_settings.ConfiguredTracks.FirstOrDefault(d=>d.Id==ch.Id),
                _=>null
            };
            if(LanLocalReplica.Hash(live is null?null:JsonSerializer.Serialize(live,live.GetType()))!=item.LocalHash) return false;
        }
        // Never replace the selected event while it is in use, even between heats.
        if(changes.Any(c=>c.Kind=="Events" && c.Id==_activeEvent?.Id)) return false;
        // During startup/first join, track catalog entries are accepted separately
        // from the locally selected decoder/website configuration.
        if(changes.Any(c=>c.Kind=="Tracks" && c.Json is null)) return false;
        _lanApplying=true; IsEnabled=false;
        var oldSuppress=_suppressUiEvents; _suppressUiEvents=true;
        try
        {
            static void Merge<T>(IList<T> list,LanChange ch,Func<T,string> id) where T : class
            {
                var old=list.FirstOrDefault(v=>id(v)==ch.Id);
                var index=old is null?-1:list.IndexOf(old);
                if(ch.Json is null) { if(index>=0) list.RemoveAt(index); return; }
                var item=JsonSerializer.Deserialize<T>(ch.Json) ?? throw new InvalidDataException("Invalid LAN record.");
                if(id(item)!=ch.Id) throw new InvalidDataException("LAN record UUID mismatch.");
                if(index>=0) list[index]=item; else list.Add(item);
            }
            // Decode and validate the complete batch before changing any live model.
            foreach(var c in changes.Where(c=>c.Json is not null))
            {
                _=c.Kind switch
                {
                    "Drivers" => (object?)JsonSerializer.Deserialize<DriverProfile>(c.Json!),
                    "Classes" => JsonSerializer.Deserialize<ClassDefinition>(c.Json!),
                    "DriverClassAssignments" => JsonSerializer.Deserialize<DriverClassAssignment>(c.Json!),
                    "Events" => JsonSerializer.Deserialize<RaceDayEventDefinition>(c.Json!),
                    "Series" => JsonSerializer.Deserialize<RaceSeriesDefinition>(c.Json!),
                    "Tracks" => JsonSerializer.Deserialize<TrackProfile>(c.Json!),
                    _=>null
                } ?? throw new InvalidDataException("Invalid LAN record.");
            }
            foreach(var c in changes)
            {
                switch(c.Kind)
                {
                    case "Drivers": Merge(Drivers,c,d=>d.Id); break;
                    case "Classes": Merge(Classes,c,d=>d.Id); break;
                    case "DriverClassAssignments": Merge(_driverAssignments,c,d=>d.Id); break;
                    case "Events": Merge(Events,c,d=>d.Id); break;
                    case "Series": Merge(SeriesDefinitions,c,d=>d.Id); break;
                    case "Tracks":
                        Merge(_settings.ConfiguredTracks,c,d=>d.Id);
                        if(c.Id==_settings.Track.Id) _settings.Track=_settings.ConfiguredTracks.First(t=>t.Id==c.Id).Snapshot();
                        break;
                }
            }
            // A fresh client can adopt the first host track without creating an unrelated sixth track.
            if(_settings.LanConnection.Mode=="Client" && string.IsNullOrWhiteSpace(_settings.Track.Name) && Classes.All(c=>c.TrackId!=_settings.Track.Id) && Events.All(e=>e.Track?.Id!=_settings.Track.Id) && _settings.ConfiguredTracks.Any(t=>t.Id!=_settings.Track.Id))
            {
                var placeholder=_settings.Track.Id;
                var first=_settings.ConfiguredTracks.First(t=>t.Id!=placeholder);
                _settings.ConfiguredTracks.RemoveAll(t=>t.Id==placeholder);
                _settings.Track=first.Snapshot();
                _settings.OnlinePublishing=_settings.TrackOnlinePublishing.GetValueOrDefault(first.Id)??new OnlinePublishingSettings();
                LoadTrackInfo(); ReadSavedOnlineSettingsIntoPanel(); UpdateWebsiteIndicator();
            }
            ApplyPhysicalTrackFilters();
            RefreshPhysicalTrackTabs(); RefreshAssignmentRows(); RefreshEventSetupCollections();
            await CaptureAndSaveSettingsAsync(reportFailureToCaller:true);
            return true;
        }
        finally { _suppressUiEvents=oldSuppress; IsEnabled=true; _lanApplying=false; }
    }
}
