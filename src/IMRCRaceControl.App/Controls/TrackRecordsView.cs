using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Input;
using IMRCRaceControl.Core;
using IMRCRaceControl.Dialogs;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Controls;

public sealed partial class TrackRecordsView : UserControl
{
    private sealed record Choice(string? Id, string Name);
    private readonly ComboBox _tracks = new() { DisplayMemberPath=nameof(TrackProfile.Name), MinWidth=200, MaxWidth=320 };
    private readonly ComboBox _layouts = new() { DisplayMemberPath=nameof(TrackRecordPeriod.Name), MinWidth=155, MaxWidth=280 };
    private readonly UsDatePicker _fromDate = new() { Width=125 };
    private readonly UsDatePicker _throughDate = new() { Width=125 };
    private readonly Button _manageLayouts = new() { Content=Localization.UiLanguage.T("MANAGE LAYOUTS"), VerticalAlignment=VerticalAlignment.Bottom, Margin=new Thickness(0,0,8,8), Visibility=Visibility.Collapsed };
    private Action? _editLayouts;
    private int? _cachedOnlineCount;
    private DateTime? _cachedFrom, _cachedThrough, _defaultFrom, _defaultThrough;
    private readonly ComboBox _classes = new() { DisplayMemberPath="Name", MinWidth=200, MaxWidth=320 };
    private readonly TextBox _count = new() { Text="10", Width=64, VerticalContentAlignment=VerticalAlignment.Center };
    private readonly StackPanel _records = new() { Background=Brushes.Transparent };
    private readonly ScrollViewer _recordScroll = new() { VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
    private readonly TextBlock _status = new() { TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,8,0,12) };
    private readonly Button _print = new() { Content=Localization.UiLanguage.T("PRINT / PDF") };
    private Func<(TrackProfile Track, IReadOnlyList<TrackProfile> ImportedTracks, List<RaceDayEventDefinition> Events, List<ClassDefinition> Classes)>? _source;
    private Func<bool> _includeMains = () => false;
    private Func<bool> _onlineTrackConfigured = () => false;
    private readonly Button _showOnlineTrack = new() { Content=Localization.UiLanguage.T("SHOW ONLINE TRACK"), Visibility=Visibility.Collapsed, VerticalAlignment=VerticalAlignment.Bottom, Margin=new Thickness(0,0,8,8) };
    private readonly Button _assignHistory = new() { Content=Localization.UiLanguage.T("ASSIGN HISTORICAL EVENTS"), Visibility=Visibility.Collapsed, VerticalAlignment=VerticalAlignment.Bottom, Margin=new Thickness(0,0,8,8) };
    private Action? _assignHistoricalEvents;
    private RaceReport? _report;
    private bool _refreshing;
    // Cache the ranked records per venue. Changing the class filter or print
    // limit reuses the same results instead of rescanning all imported laps.
    private string? _cachedTrackId;
    private int _cachedCount;
    private List<TrackRecordClass>? _cachedRecords;

    private List<TrackRecordClass> GetRecords(TrackProfile track,
        (TrackProfile Track, IReadOnlyList<TrackProfile> ImportedTracks,
            List<RaceDayEventDefinition> Events, List<ClassDefinition> Classes) data,
        int count)
    {
        var wanted = Math.Max(10,count);
        var (from,through) = SelectedDateRange();
        if (_cachedFrom != from || _cachedThrough != through) _cachedRecords=null;
        if (_cachedRecords is null || _cachedCount < wanted ||
            !string.Equals(_cachedTrackId,track.Id,StringComparison.OrdinalIgnoreCase))
        {
            _cachedRecords = TrackRecords.Calculate(track,data.Events,data.Classes,wanted,
                includeUnracedClasses:track.Id==data.Track.Id, includeMains:_includeMains(), from:from, through:through);
            _cachedFrom=from;
            _cachedThrough=through;
            _cachedTrackId = track.Id;
            _cachedCount = wanted;
        }
        return _cachedRecords;
    }

    private (DateTime? From, DateTime? Through) SelectedDateRange()
    {
        var period=_layouts.SelectedItem as TrackRecordPeriod;
        DateTime? from=period?.From, through=period?.Through;
        if (_fromDate.SelectedDate is DateTime first && (from is null || first.Date>from.Value.Date)) from=first.Date;
        if (_throughDate.SelectedDate is DateTime last && (through is null || last.Date<through.Value.Date)) through=last.Date;
        return (from,through);
    }

    private void RefreshPeriods(bool resetFilter)
    {
        if (_source is null) return;
        var data=_source();
        var track=_tracks.SelectedItem as TrackProfile ?? data.Track;
        var prior=(_layouts.SelectedItem as TrackRecordPeriod)?.Id;
        var periods=TrackRecords.LayoutPeriods(track).ToList();
        if(periods.Count==1) periods.Clear();
        periods.Insert(0,new("all-layouts",Localization.UiLanguage.T("All dates / layouts"),null,null));
        _refreshing=true;
        _layouts.ItemsSource=periods;
        _layouts.SelectedItem=periods.FirstOrDefault(p=>p.Id==(resetFilter ? "all-layouts" : prior)) ?? periods[0];
        var today=TrackRecords.TodayAt(track);
        var first=TrackRecords.FirstRecordDate(track,data.Events,_includeMains())??today;
        if(resetFilter||_fromDate.SelectedDate is null||_fromDate.SelectedDate==_defaultFrom)_fromDate.SelectedDate=first;
        if(resetFilter||_throughDate.SelectedDate is null||_throughDate.SelectedDate==_defaultThrough)_throughDate.SelectedDate=today;
        _defaultFrom=first;_defaultThrough=today;
        _fromDate.DisplayDate=_fromDate.SelectedDate??first;_throughDate.DisplayDate=_throughDate.SelectedDate??today;
        _refreshing=false;
        RefreshClasses();
    }

    private int OnlineCount(TrackProfile track,(TrackProfile Track,IReadOnlyList<TrackProfile> ImportedTracks,List<RaceDayEventDefinition> Events,List<ClassDefinition> Classes) data)
    {
        if (_cachedOnlineCount is int cached) return cached;
        var rows=TrackRecords.Calculate(track,data.Events,data.Classes,3,includeUnracedClasses:false,includeMains:_includeMains());
        _cachedOnlineCount=rows.Sum(c=>c.Records.Count);
        return _cachedOnlineCount.Value;
    }

    public TrackRecordsView()
    {
        var root = new DockPanel { Margin=new Thickness(18) }; Content=root;
        var top = new StackPanel(); DockPanel.SetDock(top,Dock.Top); root.Children.Add(top);
        top.Children.Add(new TextBlock { Text=Localization.UiLanguage.T("TRACK RECORDS"), FontSize=24, FontWeight=FontWeights.Bold });
        top.Children.Add(new TextBlock { Text=Localization.UiLanguage.T("Records use each driver's best completed laps/time, grouped by class, race format and the selected layout/date range."), TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,6,0,12) });
        var filters = new WrapPanel(); top.Children.Add(filters);
        void Field(string title,FrameworkElement control)
        {
            var field=new StackPanel { Margin=new Thickness(0,0,12,8) };
            field.Children.Add(new TextBlock { Text=Localization.UiLanguage.T(title), Margin=new Thickness(0,0,0,4) }); field.Children.Add(control); filters.Children.Add(field);
        }
        Field("Track / venue",_tracks); Field("Layout date filter",_layouts); Field("From date",_fromDate); Field("Through date",_throughDate);
        Field("Class",_classes); Field("Top per class",_count);
        var clearDates=new Button { Content=Localization.UiLanguage.T("RESET DATES"),VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0,0,8,8) };
        clearDates.Click+=(_,_)=>{_refreshing=true;_fromDate.SelectedDate=_defaultFrom;_throughDate.SelectedDate=_defaultThrough;_refreshing=false;RefreshClasses();};
        filters.Children.Add(clearDates);
        var refresh=new Button { Content=Localization.UiLanguage.T("REFRESH"), VerticalAlignment=VerticalAlignment.Bottom, Margin=new Thickness(0,0,8,8) };
        filters.Children.Add(refresh); filters.Children.Add(_showOnlineTrack); filters.Children.Add(_assignHistory); filters.Children.Add(_manageLayouts); _print.VerticalAlignment=VerticalAlignment.Bottom; _print.Margin=new Thickness(0,0,0,8); filters.Children.Add(_print);
        top.Children.Add(_status);
        _recordScroll.Content=_records;
        root.Children.Add(_recordScroll);
        _tracks.SelectionChanged+=(_,_)=> { if (!_refreshing) { _cachedOnlineCount=null; RefreshPeriods(resetFilter:true); } };
        _layouts.SelectionChanged+=(_,_)=> { if (!_refreshing) RefreshClasses(); };
        _fromDate.SelectedDateChanged+=(_,_)=> { if (!_refreshing) RefreshClasses(); };
        _throughDate.SelectedDateChanged+=(_,_)=> { if (!_refreshing) RefreshClasses(); };
        _fromDate.ValidationFailed+=(_,_)=>Render();
        _throughDate.ValidationFailed+=(_,_)=>Render();
        _manageLayouts.Click+=(_,_)=>_editLayouts?.Invoke();
        _classes.SelectionChanged+=(_,_)=>Render(); _count.TextChanged+=(_,_)=>Render(); refresh.Click+=(_,_)=> { if (_fromDate.Commit() && _throughDate.Commit()) Refresh(); };
        Loaded+=(_,_)=> { if (_tracks.Items.Count == 0) Refresh(); };
        _print.Click+=(_,_)=> { if(_fromDate.Commit() && _throughDate.Commit() && _report is not null) new ReportPrintDialog(_report) { Owner=Window.GetWindow(this) }.ShowDialog(); };
        _assignHistory.Click+=(_,_)=>_assignHistoricalEvents?.Invoke();
        _showOnlineTrack.Click+=(_,_)=> { if(_source is null) return; var home=_source().Track;
            _refreshing=true;_fromDate.SelectedDate=null;_throughDate.SelectedDate=null;
            _tracks.SelectedItem=_tracks.Items.Cast<TrackProfile>().FirstOrDefault(t=>SameTrack(t.Id,home.Id));
            _refreshing=false;Refresh(resetLayoutFilter:true); };
    
    }
    private static bool SameTrack(string? a, string? b) => string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    private static string ShortId(string id) => id.Length>8 ? id[^8..] : id;
    public void Configure(Func<(TrackProfile Track,IReadOnlyList<TrackProfile> ImportedTracks,List<RaceDayEventDefinition> Events,List<ClassDefinition> Classes)> source, Func<bool>? includeMains = null, Func<bool>? onlineTrackConfigured = null, Action? assignHistoricalEvents = null, Action? editLayouts = null)
    {
        _source=source; _includeMains=includeMains ?? (() => false); _onlineTrackConfigured=onlineTrackConfigured ?? (() => false); _assignHistoricalEvents=assignHistoricalEvents; _editLayouts=editLayouts; Refresh();
    }
    public void Refresh(bool resetLayoutFilter=false)
    {
        if(_source is null) return;
        // Refresh is explicit: current race data may have changed since the
        // last snapshot. Ordinary tab navigation never clears this cache.
        _cachedTrackId = null;
        _cachedRecords = null;
        _cachedOnlineCount=null;
        var data = _source();
        var previous = _tracks.SelectedItem as TrackProfile;
        var wasOnlyTrack = _tracks.Items.Count <= 1;
        var venueEvents = data.Events.Where(e => e.Track is not null).ToList();
        var tracks = new[] { data.Track }.Concat(data.ImportedTracks).Concat(venueEvents.Select(e => e.Track!))
            .DistinctBy(t => t.Id, StringComparer.OrdinalIgnoreCase).ToList();
        if (string.IsNullOrWhiteSpace(data.Track.Name) && tracks.Count > 1 &&
            !venueEvents.Any(e => e.Track?.Id == data.Track.Id))
            tracks.Remove(data.Track);
        var withRecords = venueEvents.Where(e => e.Sessions.Any(s => s.ProgressStatus == EventSessionStatus.Completed && s.Laps.Count > 0))
            .GroupBy(e => e.Track!.Id).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
        var preferred = tracks.FirstOrDefault(t => SameTrack(t.Id,previous?.Id));
        // Do not silently select a different imported venue on a registered
        // track. That can make local podiums look like the online track records
        // even when the online track has no assigned history. An explicit
        // historical venue selection is still retained for browsing/printing.
        if (_onlineTrackConfigured() && (preferred is null || wasOnlyTrack))
            preferred = tracks.FirstOrDefault(t=>SameTrack(t.Id,data.Track.Id));
        if (preferred is null || (!_onlineTrackConfigured() && wasOnlyTrack && !withRecords.Contains(preferred.Id)))
            preferred = tracks.FirstOrDefault(t => t.Id == withRecords.FirstOrDefault()) ?? tracks[0];
        _refreshing = true;
        _tracks.ItemsSource = tracks;
        _tracks.SelectedItem = preferred;
        _refreshing = false;
        RefreshPeriods(resetLayoutFilter || previous is null || !SameTrack(previous.Id,preferred.Id));
    }

    private void RefreshClasses()
    {
        if (_source is null) return;
        var data = _source();
        var track = _tracks.SelectedItem as TrackProfile ?? data.Track;
        var selected = (_classes.SelectedItem as Choice)?.Id;
        _refreshing = true;
        var choices = new List<Choice> { new(null,Localization.UiLanguage.T("All classes")) };
        choices.AddRange(data.Classes.Select(c=>new Choice(c.Id,c.Name))
            .Concat(data.Events.Where(e=>SameTrack(e.Track?.Id,track.Id)).SelectMany(e=>e.Sessions)
                .Where(s=>!string.IsNullOrWhiteSpace(s.ClassId)).Select(s=>new Choice(s.ClassId,s.ClassName)))
            .DistinctBy(c=>c.Id,StringComparer.OrdinalIgnoreCase).OrderBy(c=>c.Name));
        _classes.ItemsSource=choices; _classes.SelectedItem=choices.FirstOrDefault(c=>c.Id==selected)??choices[0];
        _refreshing = false;
        Render();
    }
    private void Render()
    {
        if(_refreshing || _source is null) return;
        _records.Children.Clear(); _report=null; _print.IsEnabled=false;
        if (!_fromDate.IsInputValid || !_throughDate.IsInputValid)
        { _status.Text=Localization.UiLanguage.T("Enter a valid date (MM/DD/YYYY) or leave it blank."); return; }
        if(!int.TryParse(_count.Text,out var count) || count<1) { _status.Text=Localization.UiLanguage.T("Enter a whole number of at least 1 for the records per class."); return; }
        if (_fromDate.SelectedDate is DateTime fromDate && _throughDate.SelectedDate is DateTime throughDate && fromDate.Date>throughDate.Date)
        { _status.Text=Localization.UiLanguage.T("From date must be before or equal to Through date."); return; }
        var data=_source();
        var track = _tracks.SelectedItem as TrackProfile ?? data.Track;
        var selectedClassId = (_classes.SelectedItem as Choice)?.Id;
        var classes=GetRecords(track,data,count)
            .Where(c => selectedClassId is null || string.Equals(c.Id,selectedClassId,StringComparison.OrdinalIgnoreCase))
            .Select(c => new TrackRecordClass(c.Id,c.Name,c.Color,c.Records.Take(count).ToList(),c.Format))
            .ToList();
        var period=_layouts.SelectedItem as TrackRecordPeriod ?? new TrackRecordPeriod("all-layouts","All dates / layouts",null,null);
        var (from,through)=SelectedDateRange();
        var filteredPeriod=new TrackRecordPeriod(period.Id,period.Name,from,through);
        _report=TrackRecords.Report($"{track.Name} • {period.Name} • {filteredPeriod.DateLabel}",classes,count); _print.IsEnabled=classes.Count>0;
        var candidates = TrackRecords.HistoricalAssignmentCandidates(data.Track.Id, data.Events);
        var onlineConfigured = _onlineTrackConfigured();
        var viewingOnlineTrack = SameTrack(track.Id,data.Track.Id);
        _showOnlineTrack.Visibility=onlineConfigured && !viewingOnlineTrack ? Visibility.Visible : Visibility.Collapsed;
        _manageLayouts.Visibility=_editLayouts is not null && viewingOnlineTrack && !string.IsNullOrWhiteSpace(data.Track.Name) ? Visibility.Visible : Visibility.Collapsed;
        _assignHistory.Visibility = _assignHistoricalEvents is not null && !string.IsNullOrWhiteSpace(data.Track.Name) && candidates.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        _status.Text=$"{(string.IsNullOrWhiteSpace(track.Name)?"Your track":track.Name)} • {period.Name} • {filteredPeriod.DateLabel} • {data.Events.Count(e => SameTrack(e.Track?.Id,track.Id) && TrackRecords.InDateRange(e.EventDate,from,through)):N0} events • {classes.Sum(c=>c.Records.Count)} records • Top 3 shown per class • Top {count} available for print/PDF"+
            (onlineConfigured ? viewingOnlineTrack
                ? $"\nIMRC Live: {OnlineCount(track,data)} podium record(s) for {data.Track.Name} (ID …{ShortId(data.Track.Id)}) across all dates. Local layout, class, date and print filters do not affect publishing."
                : $"\nLocal historical venue (ID …{ShortId(track.Id)}). IMRC Live publishes only {data.Track.Name} (ID …{ShortId(data.Track.Id)}). Select SHOW ONLINE TRACK to see its records." : "")+
            "\n" + TrackRecords.DescribeHistory(track.Id,data.Events,_includeMains(),from,through) +
            (candidates.Count > 0 && _assignHistoricalEvents is not null
                ? $"\nUse ASSIGN HISTORICAL EVENTS to link only results that actually belong to {data.Track.Name}." : "");
        if(classes.Count==0) _records.Children.Add(new TextBlock { Text=Localization.UiLanguage.T("No completed races recorded at this track yet."), TextWrapping=TextWrapping.Wrap });
        foreach(var c in classes)
        {
            var heading=new TextBlock { Text=c.Name.ToUpperInvariant()+(string.IsNullOrEmpty(c.Format) ? "" : " • "+c.Format), FontSize=18, FontWeight=FontWeights.Bold, Margin=new Thickness(10,4,0,4) };
            _records.Children.Add(new Border { Child=heading, BorderThickness=new Thickness(5,0,0,0), BorderBrush=(Brush)new BrushConverter().ConvertFromString(c.Color)!, Margin=new Thickness(0,12,0,8) });
            if(c.Records.Count==0) { _records.Children.Add(new TextBlock { Text=Localization.UiLanguage.T("No completed race results recorded at this track yet."), Margin=new Thickness(10,0,0,16) }); continue; }
            // Show only the podium on-screen. The full selected top-N remains in
            // _report for printing/PDF, so historical records are never discarded.
            var grid=new DataGrid { ItemsSource=c.Records.Take(3).ToList(), AutoGenerateColumns=false, IsReadOnly=true, CanUserAddRows=false, CanUserSortColumns=false, CanUserReorderColumns=false, HeadersVisibility=DataGridHeadersVisibility.Column, GridLinesVisibility=DataGridGridLinesVisibility.Horizontal, Margin=new Thickness(0,0,0,16) };
            // A DataGrid has its own ScrollViewer and consumes the wheel even
            // when its rows fit. Route wheel input to the containing records page.
            grid.PreviewMouseWheel += (_, e) =>
            {
                e.Handled = true;
                _recordScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                    { RoutedEvent = Mouse.MouseWheelEvent, Source = _recordScroll });
            };
            grid.SetResourceReference(BackgroundProperty,"PageBrush"); grid.SetResourceReference(ForegroundProperty,"TextBrush");
            grid.SetResourceReference(DataGrid.RowBackgroundProperty,"PageBrush"); grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty,"PanelAltBrush");
            void Col(string title,string path,DataGridLength width)=>grid.Columns.Add(new DataGridTextColumn { Header=title, Binding=new Binding(path), Width=width });
            Col("#","Rank",45); Col("DRIVER","Driver",new DataGridLength(2,DataGridLengthUnitType.Star));
            Col("LAPS / TIME","LapsTimeDisplay",145); Col("EVENT DATE","DateDisplay",110); Col("EVENT","Event",new DataGridLength(2,DataGridLengthUnitType.Star));
            _records.Children.Add(grid);
        }
    }
}

