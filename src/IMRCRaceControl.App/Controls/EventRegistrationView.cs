using System.Windows;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Data;
using System.Windows.Media;
using IMRCRaceControl.Models;
using IMRCRaceControl.Core;
namespace IMRCRaceControl.Controls;
public sealed class EventRegistrationView : UserControl
{
    private readonly DataGrid _drivers = new() { AutoGenerateColumns=false, IsReadOnly=true, CanUserAddRows=false, CanUserDeleteRows=false, SelectionMode=DataGridSelectionMode.Single, CanUserResizeRows=false, HeadersVisibility=DataGridHeadersVisibility.Column };
    private string _driverSort = nameof(DriverRow.First);
    private ListSortDirection _driverSortDirection = ListSortDirection.Ascending;
    private int _filterIndex;
    private readonly List<Button> _filterButtons = [];
    private readonly TextBlock _searchHint = new() { Text="Search drivers", IsHitTestVisible=false, VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(8,0,0,0), FontSize=11 };
    private readonly TextBlock _autoSave = new() { Text="✓ Auto-save", FontSize=11, VerticalAlignment=VerticalAlignment.Center };
    private readonly TextBlock _driverCount = new() { FontSize = 11, Margin = new Thickness(0,5,0,0) };
    private readonly TextBlock _entryCount = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8,0,0,0) };
    private readonly Grid _workspace = new();
    private readonly Border _idle = new() { Visibility = Visibility.Collapsed };
    private readonly TextBox _search = new();
    private const int DefaultClassZoom = 5;
    private readonly WrapPanel _classes = new() { ItemWidth=174, Orientation=Orientation.Horizontal };
    private readonly ScrollViewer _classScroll = new() { VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
    private readonly Slider _classZoom = new() { Minimum=0, Maximum=10, Value=DefaultClassZoom, TickFrequency=1,
        IsSnapToTickEnabled=true, SmallChange=1, LargeChange=1, Width=130, VerticalAlignment=VerticalAlignment.Center };
    private readonly TextBlock _classZoomLabel = new() { Width=48, VerticalAlignment=VerticalAlignment.Center };
    private readonly List<ClassTile> _classTiles = [];
    private sealed record ClassTile(Border Border, Grid Grid, CheckBox Check, DockPanel Transponder, TextBlock Count, ComboBox Number, TextBlock TxStatus, TextBlock TxHint, TextBlock TxStar, List<string> Choices)
    {
        public string DisplayedNumber { get; set; } = "";
        public string StoredTags { get; set; } = "";
        public string? LastRecordedTag { get; init; }
        public string? LastSavedTag { get; set; }
        public string? PendingChoice { get; set; }
        public bool UpdatingOptions { get; set; }
        public string? SavingTag { get; set; }
    }
    private readonly TextBlock _selected = new() { FontSize=17,FontWeight=FontWeights.SemiBold };
    private readonly TextBlock _status = new() { TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,0) };
    private readonly Button _newDriver = new() { Content="+ NEW DRIVER", MinHeight=25, Padding=new Thickness(7,3,7,3), Margin=new Thickness(3,0,0,0) };
    private readonly Button _addClass = new() { Content="+ Add class", MinHeight=25, Padding=new Thickness(7,3,7,3), Margin=new Thickness(5,0,0,0) };
    private RaceDayEventDefinition? _event;
    private List<DriverProfile> _profiles=[]; private List<ClassDefinition> _definitions=[]; private List<DriverClassAssignment> _defaults=[];
    private List<RaceDayEventDefinition> _events=[];
    private List<string> _allDriverTransponders=[];
    private Func<string,string,string,bool,string,Task>? _save;
    private bool _refreshing, _changingTileState;
    private sealed class DriverRow(string id, string first, string last, int count) : INotifyPropertyChanged
    {
        public string Id { get; } = id;
        public string First { get; } = first;
        public string Last { get; } = last;
        private int _count = count;
        public int Count
        {
            get => _count;
            set { if(_count==value)return; _count=value; PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Count))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private void ApplyDriverSort()
    {
        if (_drivers.ItemsSource is null) return;
        var view=CollectionViewSource.GetDefaultView(_drivers.ItemsSource);
        using(view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            view.SortDescriptions.Add(new SortDescription(_driverSort,_driverSortDirection));
            view.SortDescriptions.Add(new SortDescription(_driverSort==nameof(DriverRow.First)?nameof(DriverRow.Last):nameof(DriverRow.First),ListSortDirection.Ascending));
        }
        foreach(var column in _drivers.Columns)
            column.SortDirection=column.SortMemberPath==_driverSort?_driverSortDirection:null;
    }

    private int DriverClassCount(string driverId) => EventRegistration.DriverClassCount(_event,driverId);
    private int ClassRacerCount(string classId) => EventRegistration.ClassEntryCount(_event,classId);

    // Only update the affected labels: no list reset, control disabling, or tile regeneration.
    private void UpdateLiveRegistrationCounts(string driverId, string classId)
    {
        if (_event is null) return;
        var profile = _profiles.FirstOrDefault(x => x.Id == driverId);
        var selectedRow = _drivers.Items.Cast<DriverRow>().FirstOrDefault(x => x.Id == driverId);
        if (profile is not null && selectedRow is not null)
        {
            var count = DriverClassCount(driverId);
            selectedRow.Count = count;
        }

        var classTile = _classTiles.FirstOrDefault(t =>
            string.Equals(t.Check.Tag as string, classId, StringComparison.OrdinalIgnoreCase));
        if (classTile is not null)
            classTile.Count.Text = $"({ClassRacerCount(classId)})";
        if((_drivers.SelectedItem as DriverRow)?.Id != driverId) return;
        _entryCount.Text = $"{DriverClassCount(driverId)} entered classes";
        if((_filterIndex==1 && DriverClassCount(driverId)==0) || (_filterIndex==2 && DriverClassCount(driverId)>0))
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>
            {
                if((_drivers.SelectedItem as DriverRow)?.Id==driverId) RefreshDrivers();
            }));
    }
    public EventRegistrationView()
    {
        var root=_workspace;
        root.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(.36,GridUnitType.Star), MinWidth=250, MaxWidth=365 });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(10) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1,GridUnitType.Star) });
        var left=new DockPanel();var top=new StackPanel { Margin=new Thickness(7,6,7,5) };
        var leftHeading = new DockPanel();
        DockPanel.SetDock(_newDriver,Dock.Right);leftHeading.Children.Add(_newDriver);
        leftHeading.Children.Add(new TextBlock { Text="01 · REGISTER DRIVERS",FontSize=13,FontWeight=FontWeights.Bold,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap });
        top.Children.Add(leftHeading);
        top.Children.Add(MutedText("Choose a driver to manage entries."));
        _search.ToolTip="Search drivers by name or nickname";
        _search.Margin=new Thickness(0,5,0,3);
        var searchBox=new Grid();
        searchBox.Children.Add(_search);searchBox.Children.Add(_searchHint);
        _searchHint.SetResourceReference(TextBlock.ForegroundProperty,"MutedBrush");
        top.Children.Add(searchBox);
        var filterRow=new System.Windows.Controls.Primitives.UniformGrid { Columns=3, Margin=new Thickness(0,2,0,3) };
        foreach(var (caption,index) in new[] { ("All",0),("Registered",1),("Not entered",2) })
        {
            var button=new Button { Content=caption, FontSize=11, MinHeight=24, Padding=new Thickness(2,2,2,2),Margin=new Thickness(1) };
            button.Click+=(_,_)=>SetFilter(index); _filterButtons.Add(button);filterRow.Children.Add(button);
        }
        top.Children.Add(filterRow);
        UpdateFilterButtons();
        DockPanel.SetDock(top,Dock.Top);left.Children.Add(top);
        _drivers.Margin=new Thickness(8,0,8,8);
        _drivers.Columns.Add(new DataGridTextColumn { Header="FIRST NAME",Binding=new Binding(nameof(DriverRow.First)),SortMemberPath=nameof(DriverRow.First),Width=new DataGridLength(1,DataGridLengthUnitType.Star) });
        _drivers.Columns.Add(new DataGridTextColumn { Header="LAST NAME",Binding=new Binding(nameof(DriverRow.Last)),SortMemberPath=nameof(DriverRow.Last),Width=new DataGridLength(1,DataGridLengthUnitType.Star) });
        _drivers.Columns.Add(new DataGridTextColumn { Header="CLASSES",Binding=new Binding(nameof(DriverRow.Count)),Width=57,CanUserSort=false });
        _drivers.RowHeight=24;
        _drivers.ToolTip=Localization.UiLanguage.T("Double-click a driver to edit their details");
        _drivers.PreviewMouseLeftButtonDown+=(_,e)=>
        {
            if(e.ClickCount==2 && TryEditDriverFromRow(e.OriginalSource as DependencyObject))
                e.Handled=true;
        };
        _drivers.Sorting+=(_,e)=>
        {
            e.Handled=true;
            if(e.Column.SortMemberPath!=nameof(DriverRow.First) && e.Column.SortMemberPath!=nameof(DriverRow.Last)) return;
            var selectedDriver=(_drivers.SelectedItem as DriverRow)?.Id;
            _driverSortDirection=_driverSort==e.Column.SortMemberPath && _driverSortDirection==ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            _driverSort=e.Column.SortMemberPath;
            _refreshing=true;
            try { ApplyDriverSort();_drivers.SelectedItem=_drivers.Items.Cast<DriverRow>().FirstOrDefault(x=>x.Id==selectedDriver); }
            finally { _refreshing=false; }
        };
        var directoryFooter = new Border { Padding=new Thickness(8,4,8,4), Child=_driverCount, BorderThickness=new Thickness(0,1,0,0) };
        directoryFooter.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        DockPanel.SetDock(directoryFooter,Dock.Bottom);left.Children.Add(directoryFooter);
        left.Children.Add(_drivers);root.Children.Add(RegistrationPanel(left));
        var right=new DockPanel();
        var rightPanel=RegistrationPanel(right);Grid.SetColumn(rightPanel,2);root.Children.Add(rightPanel);
        var header=new StackPanel { Margin=new Thickness(7,6,7,0) };
        var sectionHeader=new DockPanel();
        DockPanel.SetDock(_addClass,Dock.Right);sectionHeader.Children.Add(_addClass);
        DockPanel.SetDock(_autoSave,Dock.Right);sectionHeader.Children.Add(_autoSave);
        sectionHeader.Children.Add(new TextBlock { Text="02 · CLASSES & TRANSPONDERS",FontSize=13,FontWeight=FontWeights.Bold });
        header.Children.Add(sectionHeader);
        header.Children.Add(MutedText(Localization.UiLanguage.T("Toggle an event class for the selected driver.")));
        _addClass.Content = Localization.UiLanguage.T("+ Add class");
        AutomationProperties.SetName(_addClass, "Add class to event");
        _addClass.Click += (_, _) => AddClass?.Invoke();
        _autoSave.SetResourceReference(TextBlock.ForegroundProperty,"GoodBrush");
        var heading=new DockPanel { Margin=new Thickness(0,5,0,3) };
        DockPanel.SetDock(_entryCount,Dock.Right);heading.Children.Add(_entryCount);
        var selectedDriverHeading=new StackPanel();
        selectedDriverHeading.Children.Add(MutedText("SELECTED DRIVER"));
        _selected.TextWrapping=TextWrapping.Wrap;_selected.FontSize=20;
        selectedDriverHeading.Children.Add(_selected);heading.Children.Add(selectedDriverHeading);
        header.Children.Add(heading);
        var zoom = new WrapPanel();
        zoom.Children.Add(new TextBlock { Text="Class size", VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(0,0,5,0) });
        var smaller = new Button { Content="−", MinWidth=24, MinHeight=23, Padding=new Thickness(4,1,4,1), Margin=new Thickness(2,0,2,0), ToolTip="Smaller class cards; fully left switches to list" };
        var larger = new Button { Content="+", MinWidth=24, MinHeight=23, Padding=new Thickness(4,1,4,1), Margin=new Thickness(2,0,2,0), ToolTip="Larger class cards" };
        AutomationProperties.SetName(smaller,"Zoom out class cards");
        AutomationProperties.SetName(larger,"Zoom in class cards");
        AutomationProperties.SetName(_classZoom,"Class and transponder display size");
        _classZoom.ToolTip = "Drag all the way left for a compact list. The default card size is 100%.";
        zoom.Children.Add(smaller); zoom.Children.Add(_classZoom); zoom.Children.Add(_classZoomLabel); zoom.Children.Add(larger);
        zoom.HorizontalAlignment=HorizontalAlignment.Right;
        smaller.Click+=(_,_)=>_classZoom.Value--;
        larger.Click+=(_,_)=>_classZoom.Value++;
        _classZoom.ValueChanged+=(_,_)=> { ApplyClassLayout(); smaller.IsEnabled=_classZoom.Value>0; larger.IsEnabled=_classZoom.Value<_classZoom.Maximum; };
        DockPanel.SetDock(header,Dock.Top);right.Children.Add(header);
        var footer=new DockPanel { Margin=new Thickness(7,3,7,3) };
        DockPanel.SetDock(zoom,Dock.Right);footer.Children.Add(zoom);footer.Children.Add(_status);
        _status.FontSize=10;_status.VerticalAlignment=VerticalAlignment.Center;_status.Margin=new Thickness(0);
        DockPanel.SetDock(footer,Dock.Bottom);right.Children.Add(footer);
        _classScroll.Margin=new Thickness(8,0,4,0);
        _classScroll.Content=_classes;
        _classScroll.SizeChanged+=(_,_)=>ApplyClassLayout();
        _classScroll.ScrollChanged+=(_,e)=> { if (e.ViewportWidthChange!=0) ApplyClassLayout(); };
        right.Children.Add(_classScroll);
        ApplyClassLayout();

        _driverCount.Margin=new Thickness(0);
        _status.SetResourceReference(TextBlock.ForegroundProperty,"MutedBrush");
        _driverCount.SetResourceReference(TextBlock.ForegroundProperty,"MutedBrush");
        _entryCount.SetResourceReference(TextBlock.ForegroundProperty,"MutedBrush");
        _idle.SetResourceReference(Border.BackgroundProperty,"PanelBrush");
        _idle.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        _idle.BorderThickness=new Thickness(1);_idle.CornerRadius=new CornerRadius(5);
        var idleText=new StackPanel { VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(20) };
        idleText.Children.Add(new TextBlock { Text="Ready when you are",FontSize=21,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center });
        var hint=new TextBlock { Text="Create or select an event above to register drivers, assign classes and build rounds.",TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,MaxWidth=420,Margin=new Thickness(0,9,0,0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty,"MutedBrush");idleText.Children.Add(hint);_idle.Child=idleText;
        var container=new Grid();container.Children.Add(root);container.Children.Add(_idle);Content=container;
        _search.TextChanged+=(_,_)=> { _searchHint.Visibility=string.IsNullOrEmpty(_search.Text)?Visibility.Visible:Visibility.Collapsed;RefreshDrivers(); };_drivers.SelectionChanged+=(_,_)=> { if(!_refreshing)RefreshClasses(); };
    }
    private static TextBlock MutedText(string text)
    {
        var label=new TextBlock { Text=text,FontSize=11,Margin=new Thickness(0,2,0,2),TextWrapping=TextWrapping.Wrap };
        label.SetResourceReference(TextBlock.ForegroundProperty,"MutedBrush");
        return label;
    }
    private void UpdateFilterButtons()
    {
        for(var i=0;i<_filterButtons.Count;i++)
        {
            var button=_filterButtons[i];
            button.SetResourceReference(Control.BackgroundProperty,i==_filterIndex?"PanelHoverBrush":"InputBrush");
            button.SetResourceReference(Control.BorderBrushProperty,i==_filterIndex?"AccentBrush":"BorderBrush");
            AutomationProperties.SetItemStatus(button,i==_filterIndex?"Selected":"");
        }
    }
    private void SetFilter(int index)
    {
        _filterIndex=index;UpdateFilterButtons();RefreshDrivers();
    }
    private static Border RegistrationPanel(UIElement content)
    {
        var border=new Border { Child=content,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(4) };
        border.SetResourceReference(Border.BackgroundProperty,"PanelBrush");
        border.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        return border;
    }

    public void Configure(RaceDayEventDefinition? ev,IEnumerable<DriverProfile> drivers,IEnumerable<ClassDefinition> classes,IEnumerable<DriverClassAssignment> defaults,
        Func<string,string,string,bool,string,Task> save,Action newDriver,Action? addClass = null,
        IEnumerable<RaceDayEventDefinition>? events = null, Action<string>? editDriver = null)
    {
        _event=ev;_profiles=drivers.ToList();_definitions=classes.ToList();_defaults=defaults.ToList();_save=save;
        _events=(events ?? (ev is null ? [] : [ev])).ToList();
        _newDriver.Command=null;
        NewDriver=newDriver;
        AddClass=addClass;
        EditDriver=editDriver;
        _addClass.IsEnabled=ev?.Status==EventStatus.Active && addClass is not null;
        if(!_wired) { _wired=true;_newDriver.Click+=(_,_)=>NewDriver?.Invoke(); }
        _newDriver.IsEnabled=ev?.Status==EventStatus.Active;
        _autoSave.Text=ev?.Status==EventStatus.Active?"✓ Auto-save":"Read only";
        _workspace.Visibility=ev is null ? Visibility.Collapsed : Visibility.Visible;
        _idle.Visibility=ev is null ? Visibility.Visible : Visibility.Collapsed;
        RefreshDrivers();
    }
    private bool _wired;private Action? NewDriver;private Action? AddClass;
    private Action<string>? EditDriver;

    private bool TryEditDriverFromRow(DependencyObject? source)
    {
        // Headers, empty space and other controls must never invoke the editor.
        if(_event?.Status!=EventStatus.Active || EditDriver is null || source is null ||
            ItemsControl.ContainerFromElement(_drivers,source) is not DataGridRow { Item: DriverRow driver }) return false;
        _drivers.SelectedItem=driver;
        EditDriver(driver.Id);
        return true;
    }

    // Preserve sort/filter/search whenever the edited name still matches.
    // If the rename invalidated the search, clear just the search and reselect.
    public void ReselectEditedDriver(string id)
    {
        var row=_drivers.Items.Cast<DriverRow>().FirstOrDefault(x=>x.Id==id);
        if(row is null && !string.IsNullOrWhiteSpace(_search.Text))
        {
            _search.Clear();
            row=_drivers.Items.Cast<DriverRow>().FirstOrDefault(x=>x.Id==id);
        }
        if(row is null)return;
        _drivers.SelectedItem=row;
        _drivers.ScrollIntoView(row);
    }
    public void SelectDriver(string id) { SetFilter(0);_search.Clear();_drivers.SelectedItem=_drivers.Items.Cast<DriverRow>().FirstOrDefault(x=>x.Id==id); if(_drivers.SelectedItem is { } row) _drivers.ScrollIntoView(row); }
    private void RefreshDrivers()
    {
        var selected=(_drivers.SelectedItem as DriverRow)?.Id;
        _refreshing=true;
        var query=_search.Text.Trim();
        _drivers.ItemsSource=_profiles.Where(d=>(d.DisplayName+" "+d.FullName).Contains(query,StringComparison.OrdinalIgnoreCase))
            .Where(d=>_filterIndex!=1 || DriverClassCount(d.Id)>0)
            .Where(d=>_filterIndex!=2 || DriverClassCount(d.Id)==0)
            .Select(d=>new DriverRow(d.Id,string.IsNullOrWhiteSpace(d.FirstName)&&string.IsNullOrWhiteSpace(d.LastName)?d.DisplayName:d.FirstName,d.LastName,DriverClassCount(d.Id))).ToList();
        ApplyDriverSort();
        _drivers.SelectedItem=_drivers.Items.Cast<DriverRow>().FirstOrDefault(x=>x.Id==selected) ?? _drivers.Items.Cast<DriverRow>().FirstOrDefault();
        _driverCount.Text=$"{_drivers.Items.Count} of {_profiles.Count} drivers";
        if(_drivers.SelectedItem is { } row) _drivers.ScrollIntoView(row);
        _refreshing=false;RefreshClasses();
    }
    private void RefreshClasses()
    {
        _classes.Children.Clear();
        _classTiles.Clear();
        _allDriverTransponders.Clear();
        var driver=_drivers.SelectedItem as DriverRow;
        _selected.Text=driver is null ? "Select a driver" : _profiles.First(d=>d.Id==driver.Id).DisplayName;
        _entryCount.Text=driver is null ? "" : $"{DriverClassCount(driver.Id)} entered classes";
        if (_event is null) return;
        var eventClasses = EventRegistration.ClassesForEvent(_event,_definitions);
        if (eventClasses.Count == 0)
        {
            _status.Text = Localization.UiLanguage.T("No classes selected. Use Add Class to choose classes for this event.");
            return;
        }
        if (driver is null)
        {
            _status.Text = Localization.UiLanguage.T("Select a driver");
            return;
        }
        var eventId=_event.Id;
        var recent=EventRegistration.RecentTransponders(driver.Id,_events,_defaults,out _allDriverTransponders,out var recordedByClass);
        foreach(var cls in eventClasses.OrderBy(c=>c.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var assignment=_event.DriverAssignments.FirstOrDefault(a=>a.DriverId==driver.Id && a.ClassId==cls.Id);
            var prior = recent.GetValueOrDefault(cls.Id) ?? [];
            var activeTags = EventRegistration.TransponderTags(assignment?.TransponderId);
            var preferred = assignment is null ? prior.FirstOrDefault() ?? "" :
                (assignment.TransponderHistory ?? []).Concat(prior).FirstOrDefault(t=>activeTags.Contains(t,StringComparer.OrdinalIgnoreCase))
                ?? activeTags.FirstOrDefault() ?? "";
            var choices=EventRegistration.MergeTransponderChoices(new[]{preferred}.Concat(activeTags)
                .Concat(assignment?.TransponderHistory ?? []).Concat(prior));
            var row=new Grid { Margin=new Thickness(6,3,6,3),MinHeight=39 };
            row.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });row.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(0) });
            var check=new CheckBox { Content=new TextBlock { Text=cls.Name,TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold },Tag=cls.Id,IsChecked=assignment is not null,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,0,2) };
            var classCount = new TextBlock { Text=$"({ClassRacerCount(cls.Id)})", HorizontalAlignment=HorizontalAlignment.Right, VerticalAlignment=VerticalAlignment.Center, FontWeight=FontWeights.SemiBold, FontSize=11, Margin=new Thickness(3,0,0,2), ToolTip="Number of racers assigned to this class in the current event" };
            Grid.SetColumn(classCount,1);row.Children.Add(classCount);
            var number=new ComboBox { IsEditable=true,IsTextSearchEnabled=false,StaysOpenOnEdit=true,Text=preferred,Tag="CompactTransponder",
                ToolTip="Type a transponder number or select a saved number",Margin=new Thickness(0),MinHeight=22,
                Padding=new Thickness(3,1,2,1),MaxDropDownHeight=224 };
            AutomationProperties.SetName(number,"Transponder number for "+cls.Name);
            SetTransponderState(number,assignment is not null);
            var field=new DockPanel();var label=MutedText("TX #");label.Width=30;label.VerticalAlignment=VerticalAlignment.Center;
            DockPanel.SetDock(label,Dock.Left);field.Children.Add(label);
            var txStatus=new TextBlock { Width=15,TextAlignment=TextAlignment.Center,VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.Bold,FontSize=12 };
            DockPanel.SetDock(txStatus,Dock.Right);field.Children.Add(txStatus);
            var txStar=new TextBlock { Text="★",Width=14,FontSize=12,FontWeight=FontWeights.Bold,VerticalAlignment=VerticalAlignment.Center,
                TextAlignment=TextAlignment.Center,IsHitTestVisible=false,Visibility=Visibility.Collapsed };
            txStar.SetResourceReference(TextBlock.ForegroundProperty,"WarnBrush");
            DockPanel.SetDock(txStar,Dock.Right);field.Children.Add(txStar);
            var txHint=MutedText("");txHint.IsHitTestVisible=false;txHint.VerticalAlignment=VerticalAlignment.Center;txHint.Margin=new Thickness(5,0,0,0);txHint.TextTrimming=TextTrimming.CharacterEllipsis;
            var txField=new Grid();txField.Children.Add(number);txField.Children.Add(txHint);field.Children.Add(txField);
            Grid.SetRow(field,1);row.Children.Add(check);row.Children.Add(field);row.IsEnabled=_event.Status==EventStatus.Active;
            var color=new SolidColorBrush((Color)ColorConverter.ConvertFromString(cls.PrintColor));
            if(check.Content is TextBlock className) className.Foreground=color;
            var border=new Border { Child=row,BorderBrush=color,BorderThickness=assignment is not null ? new Thickness(4,1,1,1) : new Thickness(2,1,1,1),CornerRadius=new CornerRadius(4),Margin=new Thickness(0,2,5,3) };
            _classes.Children.Add(border);
            var tile=new ClassTile(border,row,check,field,classCount,number,txStatus,txHint,txStar,choices)
            { DisplayedNumber=preferred, StoredTags=assignment?.TransponderId ?? preferred,
                LastRecordedTag=recordedByClass.GetValueOrDefault(cls.Id),
                LastSavedTag=prior.FirstOrDefault() ?? activeTags.FirstOrDefault() };
            _classTiles.Add(tile);UpdateTileAppearance(tile,assignment is not null);
            PopulateTransponderDropdown(tile);
            number.DropDownOpened+=(_,_)=>PopulateTransponderDropdown(tile);
            number.SelectionChanged+=async(_,_) =>
            {
                if(_changingTileState || tile.UpdatingOptions) return;
                if(number.IsDropDownOpen)
                {
                    tile.PendingChoice=(number.SelectedItem as ComboBoxItem)?.Tag as string;
                    return;
                }
                if(number.SelectedItem is ComboBoxItem item && item.Tag is string tag)
                    await CommitTransponder(tile,eventId,driver.Id,cls.Id,tag,true);
            };
            number.DropDownClosed+=async(_,_) =>
            {
                var chosen=tile.PendingChoice;
                tile.PendingChoice=null;
                if(chosen is not null && number.SelectedItem is ComboBoxItem item && Equals(item.Tag,chosen))
                    await CommitTransponder(tile,eventId,driver.Id,cls.Id,chosen,true);
            };
            number.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
                new TextChangedEventHandler((_,_)=>UpdateTxFeedback(tile,check.IsChecked==true)),true);
            check.Click+=async(_,_)=>await Save(eventId,driver.Id,cls.Id,check.IsChecked==true,TagsForSave(tile));
            if (_event.Status == EventStatus.Active) border.Cursor = System.Windows.Input.Cursors.Hand;
            border.MouseLeftButtonUp += async (_,e) =>
            {
                if (!row.IsEnabled || e.OriginalSource is not DependencyObject source) return;
                // The dropdown/entry is independent of the class checkbox.
                if (number.IsDropDownOpen || ReferenceEquals(source,number) || number.IsAncestorOf(source) ||
                    ReferenceEquals(source,check) || check.IsAncestorOf(source)) return;
                e.Handled = true;
                await Save(eventId,driver.Id,cls.Id,check.IsChecked!=true,TagsForSave(tile));
            };
            number.PreviewKeyDown+=async(_,e)=>
            {
                if(e.Key!=System.Windows.Input.Key.Enter || number.IsDropDownOpen || !number.IsEnabled)return;
                e.Handled=true;
                await CommitTransponder(tile,eventId,driver.Id,cls.Id,number.Text,false);
            };
            number.LostKeyboardFocus+=async(_,e)=>
            {
                if(_changingTileState || tile.UpdatingOptions || number.IsDropDownOpen || tile.PendingChoice is not null ||
                    !number.IsEnabled || (e.NewFocus is DependencyObject next && (ReferenceEquals(next,number) || number.IsAncestorOf(next))))return;
                await CommitTransponder(tile,eventId,driver.Id,cls.Id,number.Text,false);
            };
        }
        ApplyClassLayout();
        _status.Text=_event.Status==EventStatus.Completed ? "Completed event: use Reopen Event to edit registrations." : Localization.UiLanguage.T("Colored classes · (count) = entries · Type or choose a transponder.");
        _status.ToolTip="Saved races stay in place. Update affected lineups in Open Rounds / Mains, then reprint.";
    }
    private void ApplyClassLayout()
    {
        var list = _classZoom.Value == 0;
        var scale = (50 + _classZoom.Value * 10) / 100;
        _classZoomLabel.Text = list ? "List" : $"{scale:P0}";
        var viewport = _classScroll.ViewportWidth;
        var available = Math.Max(90, (double.IsFinite(viewport) && viewport > 0 ? viewport : _classScroll.ActualWidth) - 2);
        var columns = Math.Max(1,(int)Math.Floor(available/(190*scale)));
        _classes.ItemWidth = list ? available : available/columns;
        foreach (var (border, grid, check, transponder, count, number, txStatus, txHint, txStar, choices) in _classTiles)
        {
            border.LayoutTransform = list ? Transform.Identity : new ScaleTransform(scale,scale);
            grid.MinHeight = list ? 25 : 39;
            grid.Margin = list ? new Thickness(6,2,6,2) : new Thickness(6,3,6,3);
            Grid.SetColumnSpan(check,1);
            count.Visibility = Visibility.Visible;
            grid.ColumnDefinitions[2].Width = list ? GridLength.Auto : new GridLength(0);
            Grid.SetRow(transponder,list ? 0 : 1);
            Grid.SetColumn(transponder,list ? 2 : 0);
            Grid.SetColumnSpan(transponder,list ? 1 : 3);
            transponder.Width = list ? Math.Clamp(available * .42,100,220) : double.NaN;
            transponder.Margin = list ? new Thickness(6,0,0,0) : new Thickness(0);
        }
    }

    private static void UpdateTxFeedback(ClassTile tile,bool included)
    {
        var missing=string.IsNullOrWhiteSpace(tile.Number.Text);
        tile.TxHint.Text=included?"Enter TX":"Not entered";
        tile.TxHint.Visibility=missing?Visibility.Visible:Visibility.Collapsed;
        tile.TxStatus.Text=included?(missing?"!":"✓"):"";
        tile.TxStatus.SetResourceReference(TextBlock.ForegroundProperty,missing?"WarnBrush":"GoodBrush");
        tile.TxStatus.ToolTip=included?(missing?"Transponder missing":"Transponder assigned"):null;
        SetTransponderState(tile.Number,included);
        var options = EventRegistration.MergeTransponderChoices(EventRegistration.TransponderTags(tile.Number.Text).Concat(tile.Choices));
        tile.TxStar.Visibility=!missing && options.Count>1 ? Visibility.Visible : Visibility.Collapsed;
        tile.Border.ToolTip=null;
        tile.Number.ToolTip=Localization.UiLanguage.T("Type a transponder number or choose from the dropdown");
    }

    // Untouched, legacy multi-tag registrations keep their existing routing
    // values. Display-only text must never implicitly replace the stored tags.
    private static string TagsForSave(ClassTile tile) =>
        tile.Number.Text.Trim()==tile.DisplayedNumber ? tile.StoredTags : tile.Number.Text.Trim();

    // This is a normal editable ComboBox: raw numbers only, no headings or dates.
    // Keep the most recent recorded class tag at the top in the theme's green.
    private void PopulateTransponderDropdown(ClassTile tile)
    {
        var number=tile.Number;
        var text=number.Text;
        var highlight=tile.LastRecordedTag ?? tile.LastSavedTag;
        var classOptions=EventRegistration.MergeTransponderChoices(new[]{highlight ?? ""}
            .Concat(tile.Choices).Concat(EventRegistration.TransponderTags(text)));
        var tags=EventRegistration.MergeTransponderChoices(classOptions.Concat(_allDriverTransponders));
        tile.UpdatingOptions=true;
        try
        {
            tile.PendingChoice=null;
            number.Items.Clear();
            foreach(var tag in tags)
            {
                var item=new ComboBoxItem { Content=tag,Tag=tag,Padding=new Thickness(5,2,5,2) };
                if(string.Equals(tag,highlight,StringComparison.OrdinalIgnoreCase))
                {
                    item.SetResourceReference(Control.ForegroundProperty,"GoodBrush");
                    item.FontWeight=FontWeights.SemiBold;
                    item.ToolTip=Localization.UiLanguage.T(tile.LastRecordedTag is not null ?
                        "Last used for this class" : "Most recent saved number for this class");
                }
                number.Items.Add(item);
            }
            // Opening the list must not replace a typed value or narrow legacy multi-tag routing.
            number.SelectedIndex=-1;
            number.Text=text;
        }
        finally { tile.UpdatingOptions=false; }
    }

    private async Task CommitTransponder(ClassTile tile,string eventId,string driver,string cls,string raw,bool explicitChoice)
    {
        if(_changingTileState || tile.UpdatingOptions || _event?.Id!=eventId || _event.Status!=EventStatus.Active ||
            (explicitChoice && !_classTiles.Contains(tile))) return;
        var tag=raw.Trim();
        // A click on a saved number is explicit. Merely leaving the edit box is not.
        if(!explicitChoice && tag==tile.DisplayedNumber) return;
        if(tile.SavingTag==tag) return;
        if(tile.Check.IsChecked==true)
        {
            if(tag==tile.StoredTags) return;
            tile.SavingTag=tag;
            try { await Save(eventId,driver,cls,true,tag); }
            finally { if(tile.SavingTag==tag)tile.SavingTag=null; }
        }
        else
        {
            // Stage the number without entering the class. Checking the class saves it.
            _changingTileState=true;
            try { SetTileNumber(tile,tag,false); }
            finally { _changingTileState=false; }
        }
    }

    private static void SetTileNumber(ClassTile tile,string stored,bool included,EventDriverAssignment? assignment=null)
    {
        var active=EventRegistration.TransponderTags(stored);
        var preferred=active.Contains(tile.DisplayedNumber,StringComparer.OrdinalIgnoreCase)
            ? tile.DisplayedNumber : active.FirstOrDefault() ?? "";
        var options=EventRegistration.MergeTransponderChoices(new[]{preferred}.Concat(active)
            .Concat(assignment?.TransponderHistory ?? []).Concat(tile.Choices));
        tile.Choices.Clear();
        tile.Choices.AddRange(options);
        tile.DisplayedNumber=preferred;
        tile.StoredTags=stored;
        tile.Number.Text=preferred;
        UpdateTileAppearance(tile,included);
    }

    private static void UpdateTileAppearance(ClassTile tile,bool included)
    {
        var color=((SolidColorBrush)tile.Border.BorderBrush).Color;
        var baseBrush=tile.Border.TryFindResource("InputBrush") as SolidColorBrush;
        var baseColor=baseBrush?.Color??Color.FromRgb(12,25,36);
        var ratio=included ? 0.17 : 0.045;
        byte Mix(byte a,byte b)=>(byte)Math.Round(a+(b-a)*ratio);
        tile.Border.Background=new SolidColorBrush(Color.FromRgb(Mix(baseColor.R,color.R),Mix(baseColor.G,color.G),Mix(baseColor.B,color.B)));
        tile.Border.BorderThickness=included?new Thickness(4,1,1,1):new Thickness(2,1,1,1);
        UpdateTxFeedback(tile,included);
    }
    private static void SetTransponderState(ComboBox number,bool included)
    {
        var missing = included && string.IsNullOrWhiteSpace(number.Text);
        number.SetResourceReference(Control.BorderBrushProperty,missing ? "WarnBrush" : "BorderBrush");
        number.ToolTip = missing ? "Missing transponder for this entered class" : "Transponder number for this driver and class (optional)";
    }

    private async Task Save(string eventId,string driver,string cls,bool included,string number)
    {
        // Keep the driver/class grid interactive while a change is queued.
        // Never disable the whole control or rebuild every visual tile per click.
        if(_save is null)return;
        // A previous field can lose focus as a different driver is selected.
        // Save its model change, but never mutate the newly selected driver's tiles.
        var tile=(_drivers.SelectedItem as DriverRow)?.Id==driver
            ? _classTiles.FirstOrDefault(t=>t.Check.Tag is string id && id==cls) : null;
        if(tile is not null)
        {
            _changingTileState=true;
            try
            {
                tile.Check.IsChecked=included;
                UpdateTileAppearance(tile,included);
            }
            finally { _changingTileState=false; }
        }
        try
        {
            await _save(eventId,driver,cls,included,number);
            if (_event?.Id == eventId)
            {
                if(tile is not null && _classTiles.Contains(tile) && (_drivers.SelectedItem as DriverRow)?.Id==driver)
                {
                    var assignment=_event.DriverAssignments.FirstOrDefault(a=>a.DriverId==driver && a.ClassId==cls);
                    _changingTileState=true;
                    try
                    {
                        SetTileNumber(tile,assignment?.TransponderId ?? number,included,assignment);
                        if(included)
                        {
                            tile.LastSavedTag=EventRegistration.TransponderTags(assignment?.TransponderId ?? number).FirstOrDefault() ?? tile.LastSavedTag;
                            _allDriverTransponders=EventRegistration.MergeTransponderChoices(
                                EventRegistration.TransponderTags(assignment?.TransponderId ?? number).Concat(_allDriverTransponders));
                        }
                    }
                    finally { _changingTileState=false; }
                }
                UpdateLiveRegistrationCounts(driver,cls);
            }
        }
        catch(Exception ex)
        {
            // Reconcile only if the edit failed. A successful edit must not
            // tear down the grid or interrupt the next click.
            _status.Text="Could not save registration: "+ex.Message;
            RefreshDrivers();
        }
    }
    internal static void ExportPreview(string output)
    {
        var driver=new DriverProfile { FirstName="Alex",LastName="Rivera" };
        var second=new DriverProfile { FirstName="Jordan",LastName="Lee" };
        var classes=new[] { new ClassDefinition { Id="stock",Name="21.5 Stock",PrintColor="#009FE3" },new ClassDefinition { Id="mod",Name="Modified Touring",PrintColor="#EF5350" },new ClassDefinition { Id="novice",Name="Novice",PrintColor="#24BD60" },new ClassDefinition { Id="truck",Name="25.5 Foam Tire Truck",PrintColor="#ED54A4" },new ClassDefinition { Id="open",Name="Open",PrintColor="#F2D000" },new ClassDefinition { Id="nascar",Name="Losi NASCAR",PrintColor="#F58A1F" } };
        var ev=new RaceDayEventDefinition { Name="Club Racing",ClassIds=["stock","mod"],DriverAssignments=[new() { DriverId=driver.Id,ClassId="stock",TransponderId="1000001;1000002" },new() { DriverId=driver.Id,ClassId="mod",TransponderId="6001201" },new() { DriverId=second.Id,ClassId="stock",TransponderId="" }] };
        var view=new EventRegistrationView();
        string? editRequested=null;
        bool acceptEdit=false;
        void EditPreviewDriver(string id)
        {
            editRequested=id;
            if(!acceptEdit)return;
            var profile=new[]{driver,second}.Single(d=>d.Id==id);
            profile.FirstName="Jamie";
            profile.SyncLegacyName();
            Configure();
            view.ReselectEditedDriver(id);
        }
        void Configure() => view.Configure(ev,[driver,second],classes,[],
            (eventId,d,c,i,t)=> { IMRCRaceControl.Core.EventRegistration.Set(ev,d,c,i,t);return Task.CompletedTask; },()=>{},
            () => { EventRegistration.AddClasses(ev,["novice"]); Configure(); }, editDriver:EditPreviewDriver);
        Configure();
        var window=new Window { Width=1100,Height=560,Content=view };window.Show();
        void Layout() { window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);window.UpdateLayout(); }
        void Capture(string name)
        {
            Layout();
            var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(view);
            var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            using var file=System.IO.File.Create(System.IO.Path.Combine(output,name));png.Save(file);
        }
        try
        {
        Layout();
        if(view._drivers.Columns.Count!=3 || view._drivers.Items.Cast<DriverRow>().First().First!="Alex")
            throw new InvalidOperationException("Registration must show separate alphabetical first/last name columns.");
        view._driverSortDirection=ListSortDirection.Descending;view.ApplyDriverSort();
        if(view._drivers.Items.Cast<DriverRow>().First().First!="Jordan") throw new InvalidOperationException("Descending first-name sorting failed.");
        view._driverSort=nameof(DriverRow.Last);view._driverSortDirection=ListSortDirection.Ascending;
        view.ApplyDriverSort();
        if(view._drivers.Items.Cast<DriverRow>().First().Last!="Lee") throw new InvalidOperationException("Last-name sorting failed.");
        view._driverSortDirection=ListSortDirection.Descending;view.ApplyDriverSort();
        if(view._drivers.Items.Cast<DriverRow>().First().Last!="Rivera") throw new InvalidOperationException("Descending last-name sorting failed.");
        view._driverSort=nameof(DriverRow.First);view._driverSortDirection=ListSortDirection.Ascending;view.ApplyDriverSort();view.SelectDriver(driver.Id);
        if(view._classTiles.Count!=2 || !view._classTiles.Select(t=>(string)t.Check.Tag).ToHashSet().SetEquals(ev.ClassIds) || view._classTiles.Any(t=>t.Count.Visibility!=Visibility.Visible))
            throw new InvalidOperationException("Only selected event classes and their counts must be displayed.");
        if(view._classTiles.Single(t=>(string)t.Check.Tag=="stock").Count.Text!="(2)")
            throw new InvalidOperationException("Class counts must include every driver in the event.");
        if(view._filterButtons.Count!=3 || view._autoSave.Text!="✓ Auto-save" || view._searchHint.Visibility!=Visibility.Visible)
            throw new InvalidOperationException("Floot registration navigation and autosave feedback must be visible.");
        view.SetFilter(1);
        if(view._drivers.Items.Count!=2)throw new InvalidOperationException("Registered filter failed.");
        view.SetFilter(2);
        if(view._drivers.Items.Count!=0)throw new InvalidOperationException("Not entered filter failed.");
        view.SelectDriver(second.Id);
        var missing=view._classTiles.Single(t=>(string)t.Check.Tag=="stock");
        if(missing.TxStatus.Text!="!" || missing.TxHint.Text!="Enter TX" || missing.TxHint.Visibility!=Visibility.Visible)
            throw new InvalidOperationException("Missing TX must show warning and input hint.");
        view.SelectDriver(driver.Id);
        var ready=view._classTiles.Single(t=>(string)t.Check.Tag=="stock");
        if(ready.TxStatus.Text!="✓" || ready.TxHint.Visibility!=Visibility.Collapsed)
            throw new InvalidOperationException("Assigned TX must show the ready indicator.");
        if(ready.Number.Text!="1000001" || ready.TxStar.Visibility!=Visibility.Visible ||
            TagsForSave(ready)!="1000001;1000002" || ev.DriverAssignments[0].TransponderId!="1000001;1000002")
            throw new InvalidOperationException("Only the primary tag and a separate star should be displayed; legacy routing must stay unchanged.");
        view.PopulateTransponderDropdown(ready);
        var numericItems=ready.Number.Items.OfType<ComboBoxItem>().ToList();
        if(!ready.Number.IsEditable || ready.Border.ContextMenu is not null ||
            !numericItems.Select(m=>(string)m.Tag).SequenceEqual(new[]{"1000001","1000002","6001201"}) ||
            numericItems.Any(m=>!Equals(m.Content,m.Tag)) ||
            !Equals(numericItems[0].Foreground,Application.Current.FindResource("GoodBrush")) ||
            Equals(numericItems[1].Foreground,Application.Current.FindResource("GoodBrush")) ||
            ev.DriverAssignments[0].TransponderId!="1000001;1000002")
            throw new InvalidOperationException("Editable dropdown must contain raw numbers, highlight the class preference and preserve legacy routing.");
        ready.Number.SelectedItem=numericItems[1];
        if(ready.Number.Text!="1000002" || ready.TxStar.Visibility!=Visibility.Visible ||
            ev.DriverAssignments[0].TransponderId!="1000002" ||
            !ev.DriverAssignments[0].TransponderHistory.Contains("1000001"))
            throw new InvalidOperationException("Selecting an alternative must update the active number, retain the old one, and never store the star.");
        view.PopulateTransponderDropdown(ready);
        if((string)ready.Number.Items.OfType<ComboBoxItem>().First().Tag!="1000002")
            throw new InvalidOperationException("The selected tag must become the most recent saved class option when no race use is known.");
        ready.Number.Text="1000999";
        view.CommitTransponder(ready,ev.Id,driver.Id,"stock",ready.Number.Text,false).GetAwaiter().GetResult();
        if(ev.DriverAssignments[0].TransponderId!="1000999" || ready.Number.Text!="1000999" ||
            !ev.DriverAssignments[0].TransponderHistory.Contains("1000002"))
            throw new InvalidOperationException("Typing a new transponder must save the raw number and retain prior choices.");
        view.PopulateTransponderDropdown(ready);
        if(!ready.Number.Items.OfType<ComboBoxItem>().Any(m=>Equals(m.Tag,"1000999")) ||
            !ready.Number.Items.OfType<ComboBoxItem>().Any(m=>Equals(m.Tag,"1000002")))
            throw new InvalidOperationException("A new number and previous alternatives must be available next time the dropdown opens.");
        var stockColor=((SolidColorBrush)ready.Border.BorderBrush).Color;
        view._addClass.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(view._classTiles.Count!=3 || ev.DriverAssignments.Count!=3 || (view._drivers.SelectedItem as DriverRow)?.Id!=driver.Id ||
           view._classTiles.Any(t=>(string)t.Check.Tag=="truck"))
            throw new InvalidOperationException("Adding an existing class must show only that new card and preserve registrations and selected driver.");
        var novice=view._classTiles.Single(t=>(string)t.Check.Tag=="novice");
        if(novice.Number.Text!="" || novice.TxStar.Visibility!=Visibility.Collapsed)
            throw new InvalidOperationException("Unassigned classes must not guess a tag from another class.");
        view.PopulateTransponderDropdown(novice);
        var crossClass=novice.Number.Items.OfType<ComboBoxItem>().Single(m=>(string)m.Tag=="6001201");
        novice.Number.SelectedItem=crossClass;
        if(novice.Number.Text!="6001201" || novice.Check.IsChecked==true ||
            ev.DriverAssignments.Any(a=>a.DriverId==driver.Id && a.ClassId=="novice"))
            throw new InvalidOperationException("Selecting an all-driver tag for an unentered class must stage the number without registering.");
        view.Save(ev.Id,driver.Id,"novice",true,TagsForSave(novice)).GetAwaiter().GetResult();
        if(ev.DriverAssignments.Single(a=>a.DriverId==driver.Id && a.ClassId=="novice").TransponderId!="6001201")
            throw new InvalidOperationException("Cross-class transponder selection must become active on registration.");
        if(ev.DriverAssignments.Single(a=>a.DriverId==driver.Id && a.ClassId=="mod").TransponderId!="6001201")
            throw new InvalidOperationException("Choosing a tag for another class must not change the source class.");
        if(!novice.Number.IsEnabled || novice.Count.Text!="(1)" || novice.Check.IsChecked!=true || novice.TxStatus.Text!="✓")
            throw new InvalidOperationException("Class toggle did not enable TX or update count.");
        view.Save(ev.Id,driver.Id,"novice",false,TagsForSave(novice)).GetAwaiter().GetResult();
        if(!novice.Number.IsEnabled || novice.Count.Text!="(0)" || novice.Check.IsChecked!=false || novice.TxStatus.Text!="")
            throw new InvalidOperationException("Class removal must update count but keep the dropdown available to stage another number.");
        novice.Number.Text="1000888";
        view.CommitTransponder(novice,ev.Id,driver.Id,"novice",novice.Number.Text,false).GetAwaiter().GetResult();
        if(novice.Number.Text!="1000888" || novice.Check.IsChecked==true ||
            ev.DriverAssignments.Any(a=>a.DriverId==driver.Id && a.ClassId=="novice"))
            throw new InvalidOperationException("Typing a new number for an unentered class must stage without registering.");
        Capture("Event-Driver-Registration.png");
        if(view._drivers.RowHeight>26 || view._classTiles.Any(t=>t.Border.ActualHeight>90))
            throw new InvalidOperationException("Registration rows or class tiles are too tall.");
        view._classZoom.Value=0;
        window.Width=980;window.Height=520;
        Layout();
        if(view._classTiles.Any(t=>t.Count.Visibility!=Visibility.Visible || t.Border.ActualHeight>44) ||
           ((SolidColorBrush)view._classTiles.Single(t=>(string)t.Check.Tag=="stock").Border.BorderBrush).Color!=stockColor ||
           view._classZoomLabel.Text!="List")
            throw new InvalidOperationException("Compact list must retain class colors, counts and tight rows.");
        Capture("Event-Driver-Registration-List.png");

        // Use a realized WPF row, rather than a selected-item fallback, to verify
        // that only an actual driver row invokes the editor with the stable ID.
        view.SetFilter(1);view._search.Text="Jordan";Layout();
        var editRow=view._drivers.ItemContainerGenerator.ContainerFromItem(view._drivers.Items.Cast<DriverRow>().Single()) as DataGridRow;
        if(editRow is null || view.TryEditDriverFromRow(view._drivers) || !view.TryEditDriverFromRow(editRow) ||
            editRequested!=second.Id || second.FirstName!="Jordan")
            throw new InvalidOperationException("Double-click editing must target the clicked driver and leave canceled edits unchanged.");
        var assignmentsBefore=ev.DriverAssignments.Select(a=>(a.Id,a.DriverId,a.ClassId,a.TransponderId)).ToArray();
        acceptEdit=true;
        if(!view.TryEditDriverFromRow(editRow) || second.FirstName!="Jamie" || view._search.Text!="" ||
            view._filterIndex!=1 || (view._drivers.SelectedItem as DriverRow)?.Id!=second.Id ||
            view._selected.Text!="Jamie Lee" ||
            !ev.DriverAssignments.Select(a=>(a.Id,a.DriverId,a.ClassId,a.TransponderId)).SequenceEqual(assignmentsBefore))
            throw new InvalidOperationException("Renaming a driver must refresh/reselect by ID without changing registrations, filters or transponders.");
        ev.Status=EventStatus.Completed;Configure();Layout();
        var completedRow=view._drivers.ItemContainerGenerator.ContainerFromItem(view._drivers.SelectedItem) as DataGridRow;
        if(completedRow is null || view.TryEditDriverFromRow(completedRow) || view._classTiles.Any(t=>t.Number.IsEnabled))
            throw new InvalidOperationException("Completed event registration must remain read-only.");
        System.IO.File.WriteAllText(System.IO.Path.Combine(output,"Event-Registration-Checks.txt"),
            "PASS: only selected event classes displayed, late class addition, class toggles and live counts, TX editability, first and last name sorting A–Z and Z–A, colored compact list at minimum class size, two window sizes; persistent filter buttons, selected driver header, auto-save, missing and assigned TX indicators, independent multi-tag star, compact editable dropdown, class preference highlight, new number entry, unentered number staging and all-driver transponder selection, legacy routing preserved until explicit selection; double-click driver editing targets the clicked row, preserves registration IDs and transponders, retains filters and selection, honors cancel and completed-event read-only mode.");
        }
        finally { window.Close(); }
    }
}
