using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IMRCRaceControl.Dialogs;
using IMRCRaceControl.Models;
using IMRCRaceControl.Core;
using IMRCRaceControl.Services;

namespace IMRCRaceControl.Controls;
public sealed partial class TrackRecordsView
{
    internal static void ExportPreview(string output)
    {
        var track=new TrackProfile { Name="Riverside Raceway" };
        var classes=new List<ClassDefinition> { new() { Id="stock",Name="Slash Pro Stock",PrintColor="#EF5350" },new() { Id="truck",Name="25.5 Foam Tire Truck",PrintColor="#009FE3" } };
        var ev=new RaceDayEventDefinition { Track=track,Name="Saturday Club Racing",EventDate=new DateTime(2026,10,24) };
        string[] names=["Alex Rivera","Jordan Lee","Taylor Smith","Sam Miller","Riley Jones","Casey Wilson","Morgan Davis","Jamie Parker","Drew Thomas","Cameron Adams","Charlie Brown","Robin Scott"];
        foreach(var cls in classes)
        {
            var session=new EventSessionDefinition { ClassId=cls.Id,ClassName=cls.Name,ProgressStatus=EventSessionStatus.Completed, RaceMinutesOverride=5 };
            for(int i=0;i<names.Length;i++)
            {
                session.Entrants.Add(new() { CarNumber=i+1,DriverId="driver"+i,DriverName=names[i] });
                session.Laps.Add(new(i+1,i+1,names[i],1,TimeSpan.FromSeconds(5.121+i*0.123),TimeSpan.FromSeconds(5.121+i*0.123),DateTimeOffset.UtcNow,"decoder",false));
            }
            ev.Sessions.Add(session);
        }
        void Save(Visual visual,int width,int height,string name)
        {
            var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32); image.Render(visual);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
            using var file=File.Create(Path.Combine(output,name+".png"));encoder.Save(file);
        }
        foreach(var theme in Enum.GetValues<AppTheme>())
        {
            ThemeService.Apply(theme);
            var view=new TrackRecordsView();view.Configure(()=>(track,Array.Empty<TrackProfile>(),new List<RaceDayEventDefinition>{ev},classes));
            var window=new Window { Width=900,Height=740,Content=view };window.Show();window.UpdateLayout();
            if(view._report?.Sections.Count!=2 || view._report.Sections.Any(s=>s.Rows.Count!=10))throw new InvalidDataException("Track records did not default to all classes/top ten.");
            if(view._fromDate.SelectedDate!=ev.EventDate.Date || view._throughDate.SelectedDate!=TrackRecords.TodayAt(track))
                throw new InvalidDataException("Default date range must be first result through today.");
            view._fromDate.IsDropDownOpen=true;
            window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var calendarStyle=view._fromDate.CalendarStyle;
            if(calendarStyle is null || !calendarStyle.Setters.OfType<Setter>().Any(s=>s.Property==System.Windows.Controls.Calendar.CalendarDayButtonStyleProperty))
                throw new InvalidDataException("Date picker is missing the readable calendar style.");
            view._fromDate.IsDropDownOpen=false;
            if (view._fromDate.Input.Text != "10/24/2026") throw new InvalidDataException("Date field did not display MM/DD/YYYY.");
            view._fromDate.Input.Text="02/30/2026";
            if (view._fromDate.Commit() || view._print.IsEnabled || view._report is not null)
                throw new InvalidDataException("Invalid typed date permitted a stale print.");
            view._fromDate.Input.Text="10/25/2026";
            if(!view._fromDate.Commit() || view._fromDate.SelectedDate!=ev.EventDate.AddDays(1))
                throw new InvalidDataException("Typed date did not commit.");
            if(view._report.Sections.Any(x=>x.Rows.Count!=0))throw new InvalidDataException("Date filter did not exclude prior events.");
            view._fromDate.Input.Text="10/24/2026";
            if(!view._fromDate.Commit())throw new InvalidDataException("Valid date was rejected.");
            view._throughDate.IsDropDownOpen=true;
            view._throughDate.CalendarControl.SelectedDate=ev.EventDate;
            view._throughDate.IsDropDownOpen=false;
            if(view._throughDate.Input.Text!="10/24/2026")throw new InvalidDataException("Calendar did not format its selected date.");
            if(view._report.Sections.Any(x=>x.Rows.Count!=10))throw new InvalidDataException("Inclusive date filter failed.");
            view._fromDate.SelectedDate=ev.EventDate;view._throughDate.SelectedDate=TrackRecords.TodayAt(track);
            view._count.Text="5";
            if(view._report.Sections.Any(s=>s.Rows.Count!=5))throw new InvalidDataException("Track records top five did not update immediately.");
            window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);window.UpdateLayout();
            Save(view,(int)Math.Ceiling(view.ActualWidth),(int)Math.Ceiling(view.ActualHeight),"Track-Records-"+theme);
            var dialog=new ReportPrintDialog(view._report);
            var doc=dialog.BuildDocument(816,1056);
            var paginator=((IDocumentPaginatorSource)doc).DocumentPaginator;paginator.ComputePageCount();
            if(paginator.PageCount<1)throw new InvalidDataException("Track record print produced no pages.");
            if(theme==AppTheme.Light)
                for(int i=0;i<paginator.PageCount;i++) Save(paginator.GetPage(i).Visual,816,1056,"Track-Records-Print-"+(i+1));
            view._classes.SelectedIndex=1;
            if(view._report?.Sections.Count!=1 || view._report.Sections[0].Rows.Count!=5)throw new InvalidDataException("Track record class filter did not update.");
            view._count.Text="0";
            if(view._print.IsEnabled || view._report is not null)throw new InvalidDataException("Invalid count could still print stale records.");
            dialog.Close();window.Close();
        }
        // A connected Race Control can hold records for multiple imported
        // venues. The default must represent the registered track, even if
        // another venue has more history. Browsing other venues stays local.
        var home = new TrackProfile { Name="Registered test track" };
        var history = new List<RaceDayEventDefinition> { ev };
        var onlineView = new TrackRecordsView();
        var assignmentClicked=false;
        onlineView.Configure(()=>(home,new[] { track },history,classes), onlineTrackConfigured:()=>true, assignHistoricalEvents:()=>assignmentClicked=true);
        if (onlineView._assignHistory.Visibility != Visibility.Visible || !onlineView._status.Text.Contains("assigned to other venues"))
            throw new InvalidDataException("Missing historical assignment action or venue diagnostics.");
        onlineView._assignHistory.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if (!assignmentClicked) throw new InvalidDataException("Historical event assignment action not wired.");
        if ((onlineView._tracks.SelectedItem as TrackProfile)?.Id != home.Id ||
            !onlineView._status.Text.Contains("0 podium record(s)") ||
            onlineView._showOnlineTrack.Visibility != Visibility.Collapsed)
            throw new InvalidDataException("Online track must be the default even when another venue has history.");
        onlineView._tracks.SelectedItem = track;
        if (!onlineView._status.Text.Contains("Local historical venue") ||
            onlineView._showOnlineTrack.Visibility != Visibility.Visible)
            throw new InvalidDataException("Imported venue must be clearly identified as local-only.");
        onlineView._showOnlineTrack.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if ((onlineView._tracks.SelectedItem as TrackProfile)?.Id != home.Id ||
            !onlineView._status.Text.Contains("0 podium record(s)"))
            throw new InvalidDataException("Show online track did not select registered venue.");
        var historical=new RaceDayEventDefinition {Track=home,EventDate=ev.EventDate,Name="Original layout race",Sessions=ev.Sessions};
        history.Add(historical);
        home.RecordLayouts=[new("new","New layout",ev.EventDate.AddDays(1))];
        onlineView.Refresh(resetLayoutFilter:true);
        if((onlineView._layouts.SelectedItem as TrackRecordPeriod)?.Id!="all-layouts" ||
            !onlineView._status.Text.Contains("6 podium record(s)") || onlineView._report.Sections.Sum(x=>x.Rows.Count)==0)
            throw new InvalidDataException("Default combined records or online podium changed after new layout.");
        onlineView._layouts.SelectedItem=onlineView._layouts.Items.Cast<TrackRecordPeriod>().Single(x=>x.Id=="new");
        if(onlineView._report.Sections.Sum(x=>x.Rows.Count)!=0 || !onlineView._status.Text.Contains("6 podium record(s)"))
            throw new InvalidDataException("Optional layout date filter altered online all-time count.");
        onlineView._layouts.SelectedItem=onlineView._layouts.Items.Cast<TrackRecordPeriod>().Single(x=>x.Id=="original");
        if(onlineView._report.Sections.Sum(x=>x.Rows.Count)==0 || !onlineView._status.Text.Contains("6 podium record(s)"))
            throw new InvalidDataException("Previous layout date filter did not retain historical results.");
        File.WriteAllText(Path.Combine(output,"Track-Records-Checks.txt"),"PASS: all themes; all classes/top ten default; immediate top five and class filter; invalid count disables printing; print pagination renders; registered venue default, local historical venue distinction, historical assignment action and diagnostic; typed US dates, invalid date protection, calendar selection, inclusive date filters and previous layout browsing.");
    }
}

