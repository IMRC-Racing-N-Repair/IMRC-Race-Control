using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using IMRCRaceControl.Core;
using IMRCRaceControl.Services;
using IMRCRaceControl.Models;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private void LoadTrackInfo()
    {
        TrackRecordsPanel.Configure(() => (_settings.Track, _settings.ImportedTracks, Events.ToList(), Classes.ToList()), () => _settings.AllowMainsTrackRecords,
            () => _settings.OnlinePublishing.IsConfiguredForTrack(_settings.Track.Id), AssignHistoricalTrackEvents);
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
            TrackRecordsPanel.Refresh();
            TrackSaveStatusText.Text = $"Saved {track.Name}. New events will use this track.";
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
        header.Children.Add(filter);
        var actions = new WrapPanel { HorizontalAlignment=HorizontalAlignment.Right, Margin=new Thickness(0,12,0,0) };
        DockPanel.SetDock(actions,Dock.Bottom); root.Children.Add(actions);
        var selectAll = new Button { Content="SELECT ALL SHOWN", Margin=new Thickness(0,0,8,0) };
        var assign = new Button { Content="ASSIGN SELECTED", IsEnabled=false, Margin=new Thickness(0,0,8,0) };
        var cancel = new Button { Content="CANCEL", IsCancel=true };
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
        filter.SelectionChanged += (_,_) =>
        {
            var id = choices[Math.Max(0,filter.SelectedIndex)].Id;
            grid.UnselectAll();
            grid.ItemsSource = candidates.Where(r=>id is null || string.Equals(r.VenueId,id,StringComparison.OrdinalIgnoreCase)).ToList();
        };
        grid.SelectionChanged += (_,_) => { assign.IsEnabled=grid.SelectedItems.Count>0; assign.Content=$"ASSIGN SELECTED ({grid.SelectedItems.Count})"; };
        selectAll.Click += (_,_) => grid.SelectAll();
        assign.Click += (_,_) => { if(grid.SelectedItems.Count>0) dialog.DialogResult=true; };
        if (dialog.ShowDialog() != true) return;
        var chosen = grid.SelectedItems.Cast<HistoricalTrackRow>().Select(r=>r.Event).ToList();
        if (chosen.Count == 0 || MessageBox.Show(this,
            $"Assign {chosen.Count} selected historical event(s) to {track.Name}? Their original race data will be retained, but their stored venue will change. Only confirm if these races were run at this track.",
            "Confirm track history assignment", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (_onlineBusy || _resultAutoSaveInProgress || _raceEngine.State is RaceState.Armed or RaceState.Running or RaceState.TimeExpired || _practiceActive ||
            !ReferenceEquals(track,_settings.Track))
        {
            MessageBox.Show(this,"Wait until the current race, upload or track settings change has finished and try again.","Track history");
            return;
        }

        _assigningHistoricalTrack = true;
        IsEnabled=false;
        bool saved=false;
        Exception? failure=null;
        var previous = chosen.Select(e=>(Event:e, Track:e.Track)).ToList();
        try
        {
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
        }
        finally { _assigningHistoricalTrack=false; IsEnabled=true; }
        TrackRecordsPanel.Refresh();
        if (saved)
        {
            TrackSaveStatusText.Text=$"Assigned {chosen.Count} historical event(s) to {track.Name}.";
            // The regular publishing timer sends changed records after the database save.
            QueueAssignedTrackRecords();
        }
        else MessageBox.Show(this,$"Historical track assignment could not be saved: {failure?.Message}","Save failed");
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
