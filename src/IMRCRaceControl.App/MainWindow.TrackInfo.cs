using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using IMRCRaceControl.Core;
using IMRCRaceControl.Controls;
using IMRCRaceControl.Services;
using IMRCRaceControl.Models;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private void LoadTrackInfo()
    {
        RefreshPhysicalTrackTabs();
        TrackRecordsPanel.Configure(() => (_settings.Track, _settings.ImportedTracks.Concat(_settings.ConfiguredTracks.Where(t => t.Id != _settings.Track.Id)).DistinctBy(t => t.Id).ToList(), Events.ToList(), Classes.ToList()), () => _settings.AllowMainsTrackRecords,
            () => _settings.OnlinePublishing.IsConfiguredForTrack(_settings.Track.Id), AssignHistoricalTrackEvents, ManageTrackLayouts);
        var track = _settings.Track;
        TrackIdText.Text = track.Id;
        LoadStreamFields();
        TrackTimeZoneCombo.ItemsSource = TimeZoneInfo.GetSystemTimeZones();
        TrackTimeZoneCombo.SelectedValue = track.TimeZoneId;
        TrackNameText.Text = track.Name;
        TrackAddressText.Text = track.Address;
        TrackCityText.Text = track.City;
        TrackRegionText.Text = track.Region;
        TrackPostalCodeText.Text = track.PostalCode;
        TrackCountryText.Text = track.Country;
        TrackTrackTypeText.Text = track.TrackType;
        TrackSurfaceText.Text = track.Surface;
        TrackWebsiteText.Text = track.Website;
        TrackPublicEmailText.Text = track.PublicEmail;
        TrackPublicPhoneText.Text = track.PublicPhone;
        TrackNotesText.Text = track.Notes;
    }

    private async void SaveTrackInfo_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TrackNameText.Text))
        {
            MessageBox.Show(this, "Enter a track name.", "Track information");
            TrackNameText.Focus(); return;
        }
        var website = TrackWebsiteText.Text.Trim();
        if (website.Length > 0 && (!Uri.TryCreate(website, UriKind.Absolute, out var url) ||
            (url.Scheme != "https" && url.Scheme != "http")))
        {
            MessageBox.Show(this, "Enter a full website address beginning with https:// or http://.", "Track information");
            return;
        }
        if (TrackTimeZoneCombo.SelectedValue is not string zone)
        {
            MessageBox.Show(this, "Select the track time zone.", "Track information"); return;
        }
        var previous = _settings.Track;
        var track = previous.Snapshot();
        track.Name = TrackNameText.Text.Trim();
        track.Address = TrackAddressText.Text.Trim();
        track.City = TrackCityText.Text.Trim();
        track.Region = TrackRegionText.Text.Trim();
        track.PostalCode = TrackPostalCodeText.Text.Trim();
        track.Country = TrackCountryText.Text.Trim();
        track.TrackType = TrackTrackTypeText.Text.Trim();
        track.Surface = TrackSurfaceText.Text.Trim();
        track.Website = TrackWebsiteText.Text.Trim();
        track.PublicEmail = TrackPublicEmailText.Text.Trim();
        track.PublicPhone = TrackPublicPhoneText.Text.Trim();
        track.Notes = TrackNotesText.Text.Trim();
        track.TimeZoneId = zone;
        track.UpdatedAtUtc = DateTimeOffset.UtcNow;
        _settings.Track = track;
        try
        {
            await CaptureAndSaveSettingsAsync(reportFailureToCaller: true);
            RefreshPhysicalTrackTabs();
            TrackRecordsPanel.Refresh();
            TrackSaveStatusText.Text = $"Saved {track.Name}. New events will use this track.";
            if (TrackRecords.HistoricalAssignmentCandidates(track.Id,Events).Count>0)
                TrackSaveStatusText.Text += " For races imported before configuring this venue, use Track Records → Assign Historical Events.";
        }
        catch (Exception ex)
        {
            _settings.Track = previous;
            MessageBox.Show(this, $"Track information could not be saved: {ex.Message}", "Save failed");
        }
    }

    private bool _assigningHistoricalTrack;
    private sealed record HistoricalTrackRow(RaceDayEventDefinition Event, string Date, string Name, string Venue, string VenueId, int Qualifiers, int Mains);

    private async void AssignHistoricalTrackEvents()
    {
        var track = _settings.Track;
        if (_assigningHistoricalTrack || string.IsNullOrWhiteSpace(track.Name)) return;
        if (_resultAutoSaveInProgress || _raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired || _practiceActive)
        {
            MessageBox.Show(this, "Finish the current race or practice and let results save before assigning historical events.", "Track history");
            return;
        }
        var candidates = TrackRecords.HistoricalAssignmentCandidates(track.Id, Events)
            .Select(e => new HistoricalTrackRow(e, e.EventDate.ToString("MM/dd/yyyy"), e.Name,
                string.IsNullOrWhiteSpace(e.Track?.Name) ? "(No venue)" : e.Track.Name,
                e.Track?.Id ?? "", e.Sessions.Count(r => TrackRecords.HasSavedRaceData(r) && r.SessionType == SessionType.Qualifying),
                e.Sessions.Count(r => TrackRecords.HasSavedRaceData(r) && r.SessionType == SessionType.Race))).ToList();
        if (candidates.Count == 0)
        {
            MessageBox.Show(this, "No saved race results are assigned to other venues or missing a venue.", "Track history");
            return;
        }

        var dialog = new Window { Owner=this, Title="Assign historical events", Width=920, Height=610,
            MinWidth=620, MinHeight=380, WindowStartupLocation=WindowStartupLocation.CenterOwner };
        dialog.SetResourceReference(BackgroundProperty,"PageBrush");
        dialog.SetResourceReference(ForegroundProperty,"TextBrush");
        var root = new DockPanel { Margin=new Thickness(16) };
        dialog.Content = root;
        var header = new StackPanel { Margin=new Thickness(0,0,0,10) };
        DockPanel.SetDock(header,Dock.Top); root.Children.Add(header);
        header.Children.Add(new TextBlock { FontSize=19, FontWeight=FontWeights.Bold, Text=$"Assign results to {track.Name}" });
        header.Children.Add(new TextBlock { Text="Select only events held at this physical track. This updates their stored venue and can publish their results as well as track records. Other venues are not changed. Use Ctrl/Shift to select multiple events.",
            TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,6,0,8) });
        var filter = new ComboBox { MinWidth=230, HorizontalAlignment=HorizontalAlignment.Left };
        var choices = new[] { (Id:(string?)null, Label:"All venues") }.Concat(candidates.GroupBy(r=>r.VenueId)
            .Select(g=>(Id:(string?)g.Key, Label:g.First().Venue + (g.Key.Length == 0 ? "" : " (…" + g.Key.Substring(Math.Max(0,g.Key.Length-8)) + ")")))).ToList();
        // Tuple fields are not WPF properties; use explicit display strings.
         filter.ItemsSource = choices.Select(c=>c.Label).ToList(); filter.SelectedIndex=0;
        var dateFilters=new WrapPanel();
        dateFilters.Children.Add(filter);
        var fromDate=new UsDatePicker {Width=125,Margin=new Thickness(8,0,4,0)};
        var throughDate=new UsDatePicker {Width=125,Margin=new Thickness(8,0,0,0)};
        dateFilters.Children.Add(new TextBlock {Text="From",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,0,0)});dateFilters.Children.Add(fromDate);
        dateFilters.Children.Add(new TextBlock {Text="Through",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,0,0)});dateFilters.Children.Add(throughDate);
        header.Children.Add(dateFilters);
        var dateError=new TextBlock { TextWrapping=TextWrapping.Wrap, Foreground=System.Windows.Media.Brushes.IndianRed };
        header.Children.Add(dateError);
        var actions = new WrapPanel { HorizontalAlignment=HorizontalAlignment.Right, Margin=new Thickness(0,12,0,0) };
        DockPanel.SetDock(actions,Dock.Bottom); root.Children.Add(actions);
        var selectAll = new Button { Content="SELECT ALL SHOWN", Margin=new Thickness(0,0,8,0) };
        var assign = new Button { Content="ASSIGN SELECTED", IsEnabled=false, Margin=new Thickness(0,0,8,0) };
        var cancel = new Button { Content=Localization.UiLanguage.T("CANCEL"), IsCancel=true };
        actions.Children.Add(selectAll); actions.Children.Add(assign); actions.Children.Add(cancel);
        var grid = new DataGrid { AutoGenerateColumns=false, IsReadOnly=true, CanUserAddRows=false, CanUserDeleteRows=false,
            SelectionMode=DataGridSelectionMode.Extended, SelectionUnit=DataGridSelectionUnit.FullRow, ItemsSource=candidates };
        void Column(string heading, string property, DataGridLength width) =>
            grid.Columns.Add(new DataGridTextColumn { Header=heading, Binding=new Binding(property), Width=width });
        Column("DATE",nameof(HistoricalTrackRow.Date),112);
        Column("EVENT",nameof(HistoricalTrackRow.Name),new DataGridLength(2,DataGridLengthUnitType.Star));
        Column("CURRENT VENUE",nameof(HistoricalTrackRow.Venue),new DataGridLength(1,DataGridLengthUnitType.Star));
        Column("QUALS",nameof(HistoricalTrackRow.Qualifiers),75);
        Column("MAINS",nameof(HistoricalTrackRow.Mains),75);
        root.Children.Add(grid);
        bool ValidRange() => fromDate.IsInputValid && throughDate.IsInputValid &&
            (fromDate.SelectedDate is not DateTime first || throughDate.SelectedDate is not DateTime last || first<=last);
        void ApplyFilters()
        {
            if (!ValidRange())
            {
                dateError.Text="Enter valid dates (MM/DD/YYYY), with From on or before Through.";
                selectAll.IsEnabled=false; assign.IsEnabled=false;
                return;
            }
            dateError.Text=string.Empty; selectAll.IsEnabled=true;
            var id = choices[Math.Max(0,filter.SelectedIndex)].Id;
            grid.UnselectAll();
            grid.ItemsSource = candidates.Where(r=>(id is null || string.Equals(r.VenueId,id,StringComparison.OrdinalIgnoreCase)) &&
                TrackRecords.InDateRange(r.Event.EventDate,fromDate.SelectedDate,throughDate.SelectedDate)).ToList();
        }
        filter.SelectionChanged += (_,_) => ApplyFilters();
        fromDate.SelectedDateChanged += (_,_)=>ApplyFilters();
        throughDate.SelectedDateChanged += (_,_)=>ApplyFilters();
        fromDate.ValidationFailed += (_,_)=>ApplyFilters();
        throughDate.ValidationFailed += (_,_)=>ApplyFilters();
        grid.SelectionChanged += (_,_) => { assign.IsEnabled=ValidRange() && grid.SelectedItems.Count>0; assign.Content=$"ASSIGN SELECTED ({grid.SelectedItems.Count})"; };
        selectAll.Click += (_,_) => grid.SelectAll();
        assign.Click += (_,_) => { if(fromDate.Commit() && throughDate.Commit() && ValidRange() && grid.SelectedItems.Count>0) dialog.DialogResult=true; };
        if (dialog.ShowDialog() != true) return;
        var chosen = grid.SelectedItems.Cast<HistoricalTrackRow>().Select(r=>r.Event).ToList();
        if (chosen.Count == 0 || MessageBox.Show(this,
            $"Assign {chosen.Count} selected historical event(s) to {track.Name}? Their original race data will be retained, but their stored venue will change. Only confirm if these races were run at this track.",
            "Confirm track history assignment", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (_onlinePolicySaving || _onlineConnecting || _resultAutoSaveInProgress || _raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired || _practiceActive ||
            !ReferenceEquals(track,_settings.Track))
        {
            MessageBox.Show(this,"Finish the current race, connection test or track settings change first.","Track history");
            return;
        }

        _assigningHistoricalTrack = true;
        IsEnabled=false;
        bool saved=false;
        Exception? failure=null;
        var previous = chosen.Select(e=>(Event:e, Track:e.Track)).ToList();
        try
        {
            // Stop the automatic timer from beginning another upload. Drain the
            // one already running before editing event objects; do not require
            // the operator to race the one-second publishing timer.
            TrackSaveStatusText.Text="Waiting for any current website upload to finish…";
            FooterStatusText.Text="Saving track history; website publishing will resume automatically.";
            TrackRecordsSyncStatus.Text="Saving historical event assignments; publishing will resume automatically.";
            await WaitForTrackHistoryUploadAsync();
            // Backup before altering venue metadata; retain all laps and results.
            if (!_previewOnly)
                await DataProtectionService.BackupAsync(_database.DatabasePath, ApplicationDataPaths.BackupDirectory, force:true);
            if (_resultAutoSaveInProgress || _raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired || _practiceActive ||
                !ReferenceEquals(track,_settings.Track))
                throw new InvalidOperationException("The current race or track changed. Try again when timing is idle.");
            foreach (var item in chosen) item.Track=track.Snapshot();
            await CaptureAndSaveSettingsAsync(reportFailureToCaller:true);
            saved=true;
        }
        catch (Exception ex)
        {
            foreach (var item in previous) item.Event.Track=item.Track;
            failure=ex;
            TrackRecordsSyncStatus.Text="Historical assignment was not saved. Website publishing will resume.";
        }
        finally { _assigningHistoricalTrack=false; IsEnabled=true; }
        TrackRecordsPanel.Refresh();
        if (saved)
        {
            TrackSaveStatusText.Text=$"Assigned {chosen.Count} historical event(s) to {track.Name}.";
            FooterStatusText.Text=TrackSaveStatusText.Text;
            // The regular publishing timer sends changed records after the database save.
            QueueAssignedTrackRecords();
        }
        else MessageBox.Show(this,$"Historical track assignment could not be saved: {failure?.Message}","Save failed");
    }

    private async void ManageTrackLayouts()
    {
        var track=_settings.Track;
        if (_assigningHistoricalTrack || string.IsNullOrWhiteSpace(track.Name) || _resultAutoSaveInProgress ||
            _raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired || _practiceActive)
        {
            MessageBox.Show(this,"Save track details and finish the current timing session before changing layouts.","Track layouts");
            return;
        }
        var drafts=(track.RecordLayouts ?? []).OrderBy(x=>x.EffectiveDate.Date).ToList();
        var dialog=new Window { Owner=this, Title="Track layouts", Width=620, Height=490, MinWidth=480, MinHeight=390,
            WindowStartupLocation=WindowStartupLocation.CenterOwner };
        dialog.SetResourceReference(BackgroundProperty,"PageBrush"); dialog.SetResourceReference(ForegroundProperty,"TextBrush");
        var root=new DockPanel { Margin=new Thickness(16) }; dialog.Content=root;
        var top=new StackPanel(); DockPanel.SetDock(top,Dock.Top); root.Children.Add(top);
        top.Children.Add(new TextBlock { Text=$"Layout history — {track.Name}", FontSize=20,FontWeight=FontWeights.Bold });
        top.Children.Add(new TextBlock { Text="Layout names and effective dates are optional shortcuts for filtering historical results. A layout change does not reset records or create another venue. IMRC Live always publishes records across all dates.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,10) });
        var grid=new DataGrid { AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,CanUserDeleteRows=false,
            SelectionMode=DataGridSelectionMode.Single,SelectionUnit=DataGridSelectionUnit.FullRow,ItemsSource=drafts };
        grid.Columns.Add(new DataGridTextColumn { Header="LAYOUT",Binding=new Binding(nameof(TrackRecordLayout.Name)),Width=new DataGridLength(1,DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header="EFFECTIVE DATE",Binding=new Binding(nameof(TrackRecordLayout.EffectiveDate)){StringFormat="MM/dd/yyyy"},Width=150 });
        var edit=new StackPanel { Margin=new Thickness(0,12,0,0) }; DockPanel.SetDock(edit,Dock.Bottom); root.Children.Add(edit);
        var inputs=new WrapPanel(); edit.Children.Add(inputs);
        var name=new TextBox { Width=230,Margin=new Thickness(0,0,8,0) };
        var date=new UsDatePicker { Width=145,SelectedDate=TrackRecords.TodayAt(track) };
        void Field(string label,FrameworkElement input)
        {
            var group=new StackPanel(); group.Children.Add(new TextBlock {Text=label});group.Children.Add(input);inputs.Children.Add(group);
        }
        Field("Layout name",name); Field("Effective date (MM/DD/YYYY)",date);
        var message=new TextBlock { TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,4) };edit.Children.Add(message);
        var buttons=new WrapPanel(); edit.Children.Add(buttons);
        var add=new Button {Content="ADD / UPDATE",Margin=new Thickness(0,0,6,0)};
        var remove=new Button {Content="REMOVE BOUNDARY",IsEnabled=false,Margin=new Thickness(0,0,6,0)};
        var fresh=new Button {Content="NEW",Margin=new Thickness(0,0,6,0)};
        var save=new Button {Content=Localization.UiLanguage.T("SAVE"),IsDefault=true,Margin=new Thickness(0,0,6,0)};
        var cancel=new Button {Content=Localization.UiLanguage.T("CANCEL"),IsCancel=true};
        buttons.Children.Add(add);buttons.Children.Add(remove);buttons.Children.Add(fresh);buttons.Children.Add(save);buttons.Children.Add(cancel);
        root.Children.Add(grid);
        string? editingId=null;
        void RefreshDrafts()
        {
            grid.ItemsSource=null;grid.ItemsSource=drafts.OrderBy(x=>x.EffectiveDate.Date).ToList();
            editingId=null;remove.IsEnabled=false;name.Clear();date.SelectedDate=TrackRecords.TodayAt(track);
        }
        grid.SelectionChanged+=(_,_)=>{
            var selected=grid.SelectedItem as TrackRecordLayout;
            editingId=selected?.Id;remove.IsEnabled=selected is not null;
            if(selected is not null){name.Text=selected.Name;date.SelectedDate=selected.EffectiveDate.Date;}
        };
        fresh.Click+=(_,_)=>{grid.UnselectAll();editingId=null;remove.IsEnabled=false;name.Clear();date.SelectedDate=TrackRecords.TodayAt(track);};
        add.Click+=(_,_)=>{
            var nextName=name.Text.Trim();
            if (nextName.Length == 0 || !date.Commit() || date.SelectedDate is not DateTime effective || effective.Date<=DateTime.MinValue.Date)
            {message.Text="Enter a layout name and a valid effective date (MM/DD/YYYY).";return;}
            if (drafts.Any(x=>x.Id!=editingId && x.EffectiveDate.Date==effective.Date))
            {message.Text="Only one layout can start on a given date.";return;}
            var id=editingId ?? Guid.NewGuid().ToString("N");
            drafts.RemoveAll(x=>x.Id==id);
            drafts.Add(new(id,nextName,effective.Date));
            RefreshDrafts();message.Text="Layout staged. Save to apply.";
        };
        remove.Click+=(_,_)=>{
            if(editingId is null)return;
            drafts.RemoveAll(x=>x.Id==editingId);
            RefreshDrafts();message.Text="Boundary removed from the draft. Race results are retained.";
        };
        save.Click+=(_,_)=>{
            if (!date.Commit()) { message.Text="Enter a valid effective date (MM/DD/YYYY).";return; }
            var selected=drafts.FirstOrDefault(x=>x.Id==editingId);
            if ((!string.IsNullOrWhiteSpace(name.Text) && selected is null) ||
                (selected is not null && (selected.Name!=name.Text.Trim() || selected.EffectiveDate.Date!=date.SelectedDate?.Date)))
            {message.Text="Click ADD / UPDATE to include the edited layout before saving, or click NEW to clear the input.";return;}
            dialog.DialogResult=true;
        };
        if (dialog.ShowDialog()!=true) return;
        var updated=drafts.OrderBy(x=>x.EffectiveDate.Date).ToList();
        if (updated.SequenceEqual((track.RecordLayouts ?? []).OrderBy(x=>x.EffectiveDate.Date))) return;
        if (MessageBox.Show(this,"Save these layout date filters? The venue ID, saved races, and all-time records will not change.",
            "Confirm layout history",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        if (_assigningHistoricalTrack || _onlinePolicySaving || _onlineConnecting || _resultAutoSaveInProgress ||
            _raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired || _practiceActive || !ReferenceEquals(track,_settings.Track)) return;
        var next=track.Snapshot();next.RecordLayouts=updated;
        _assigningHistoricalTrack=true;IsEnabled=false;
        Exception? error=null;
        try
        {
            await WaitForTrackHistoryUploadAsync();
            if (!_previewOnly) await DataProtectionService.BackupAsync(_database.DatabasePath,ApplicationDataPaths.BackupDirectory,force:true);
            if (_closing || _resultAutoSaveInProgress || _raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired || _practiceActive)
                throw new InvalidOperationException("Timing is active. No layout changes saved.");
            _settings.Track=next;
            await CaptureAndSaveSettingsAsync(reportFailureToCaller:true);
        }
        catch(Exception ex){_settings.Track=track;error=ex;}
        finally{_assigningHistoricalTrack=false;IsEnabled=true;}
        TrackRecordsPanel.Refresh(resetLayoutFilter:true);
        if(error is null) { FooterStatusText.Text="Track layout date filters saved. All-time records are unchanged."; }
        else MessageBox.Show(this,$"Could not save layout history: {error.Message}","Track layouts");
    }

    private async Task WaitForTrackHistoryUploadAsync()
    {
        var deadline=DateTimeOffset.UtcNow.AddSeconds(60);
        while (_onlineBusy && !_closing && DateTimeOffset.UtcNow < deadline) await Task.Delay(100);
        if (_onlineBusy || _closing)
            throw new InvalidOperationException("The website upload is still finishing. No venue changes were saved; try again shortly.");
    }

    private void QueueAssignedTrackRecords()
    {
        _nextTrackRecordsAttempt=DateTimeOffset.MinValue;
        _onlineSchedule.RequestSnapshot();
        if (_settings.OnlinePublishing.Enabled && _settings.OnlinePublishing.IsConfiguredForTrack(_settings.Track.Id))
            TrackRecordsSyncStatus.Text="Track assignment saved. Updated track records queued automatically.";
    }

    private async void AssignTrackToEvent_Click(object sender, RoutedEventArgs e)
    {
        var ev = _activeEvent;
        if (ev is null || string.IsNullOrWhiteSpace(_settings.Track.Name))
        {
            MessageBox.Show(this, "Save track information and select an event in Event Setup first.", "Track information"); return;
        }
        if (MessageBox.Show(this, $"Assign {_settings.Track.Name} to '{ev.Name}'? This replaces this event's stored track information.",
            "Assign event track", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var previous = ev.Track;
        ev.Track = _settings.Track.Snapshot();
        try
        {
            await CaptureAndSaveSettingsAsync(reportFailureToCaller: true);
            TrackRecordsPanel.Refresh();
            TrackSaveStatusText.Text = $"Assigned {ev.Track.Name} to {ev.Name}.";
            QueueAssignedTrackRecords();
        }
        catch (Exception ex)
        {
            ev.Track = previous;
            MessageBox.Show(this, $"Event track could not be saved: {ex.Message}", "Save failed");
        }
    }
}
