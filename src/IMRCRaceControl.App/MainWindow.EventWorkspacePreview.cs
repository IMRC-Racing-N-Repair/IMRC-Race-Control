using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IMRCRaceControl.Models;

namespace IMRCRaceControl;

public partial class MainWindow
{
    /// <summary>Exercise the actual event shell, not a separate replica of it.</summary>
    private void CheckEventWorkspacePreview(string output)
    {
        var colors = ClassPrintColors.Choices;
        var classNames = new[] { "2WD SCT", "EDM Stock", "Grom MT", "Grom Truck", "Grom Typhon", "IMCA Modified",
            "Legends", "Losi Mini B", "Losi NASCAR", "Losi Sprint", "Micro B", "Street Stock" };
        var classes = classNames.Select((name,i)=>new ClassDefinition { Name=name,PrintColor=colors[i%colors.Length].Hex }).ToArray();
        foreach(var cls in classes) Classes.Add(cls);
        var names = new[] { ("Alex","Morgan"),("Ben","Carter"),("Chris","Walker"),("Drew","Martin"),
            ("Elliot","Hall"),("Finn","Davis"),("Gabe","Miller"),("Harper","Ross"),("Jamie","Clark"),("Jordan","Bell") };
        var drivers = names.Select(n=>new DriverProfile { FirstName=n.Item1,LastName=n.Item2 }).ToArray();
        foreach(var driver in drivers) { driver.SyncLegacyName();Drivers.Add(driver); }
        var ev = new RaceDayEventDefinition { Name="Event layout demo",ClassIds=classes.Take(4).Select(c=>c.Id).ToList() };
        for(var i=0;i<9;i++)
            ev.DriverAssignments.Add(new EventDriverAssignment { DriverId=drivers[i].Id,ClassId=classes[i%4].Id,
                TransponderId=i==1?"":(1000000+i).ToString() });
        ev.DriverAssignments.Add(new EventDriverAssignment { DriverId=drivers[0].Id,ClassId=classes[1].Id,TransponderId="1234567" });
        foreach(var (cls,i) in classes.Take(4).Select((c,i)=>(c,i)))
            ev.Sessions.Add(new EventSessionDefinition { ClassId=cls.Id,ClassName=cls.Name,Name=$"Q1 • {cls.Name}",
                SessionType=SessionType.Qualifying,Round=1,Heat=1,QueueOrder=i+1,ProgressStatus=EventSessionStatus.Planned,
                Entrants=ev.DriverAssignments.Where(a=>a.ClassId==cls.Id).Select((a,j)=>new SessionEntrant {
                    DriverId=a.DriverId,DriverName=drivers.Single(d=>d.Id==a.DriverId).DisplayName,CarNumber=j+1,TransponderId=a.TransponderId }).ToList() });

        void Layout() { Dispatcher.Invoke(()=>{},DispatcherPriority.Loaded);UpdateLayout(); }
        void Capture(string name)
        {
            Layout();
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(ActualWidth),(int)Math.Ceiling(ActualHeight),96,96,PixelFormats.Pbgra32);
            bitmap.Render(this);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=File.Create(Path.Combine(output,name));encoder.Save(file);
        }

        MainDpiRoot.LayoutTransform=Transform.Identity;
        Width=1280;Height=760;
        // Open the actual New Event dialog; simulated clicks must configure a
        // subset, keep hidden selections across search, and stage new classes.
        var staged = new ClassDefinition { Name="Late-arriving class",PrintColor="#EF5350" };
        var picker = new Dialogs.EventEditorDialog(classes, (_,_) => staged) { Owner=this };
        picker.ClassCards.Children.OfType<ToggleButton>().Single(c=>ReferenceEquals(c.Tag,classes[0])).IsChecked=true;
        picker.ClassCards.Children.OfType<ToggleButton>().Single(c=>ReferenceEquals(c.Tag,classes[2])).IsChecked=true;
        picker.ClassSearchText.Text="Grom";
        if(picker.SelectedClassIds.Count!=2) throw new InvalidDataException("Search must not discard selected event classes.");
        picker.NewClassButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(picker.SelectedNewClasses.Single()!=staged || Classes.Contains(staged) || picker.SelectedClassIds.Count!=3)
            throw new InvalidDataException("New event class must be selected but staged until confirmation.");
        picker.Loaded += (_,_) => picker.Dispatcher.BeginInvoke(new Action(() =>
        {
            picker.UpdateLayout();
            var image=new RenderTargetBitmap((int)Math.Ceiling(picker.ActualWidth),(int)Math.Ceiling(picker.ActualHeight),96,96,PixelFormats.Pbgra32);
            image.Render(picker);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
            using(var file=File.Create(Path.Combine(output,"Event-Workspace-NewEvent.png")))encoder.Save(file);
            picker.AcceptButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }), DispatcherPriority.ApplicationIdle);
        if(picker.ShowDialog()!=true || !picker.SelectedClassIds.ToHashSet().SetEquals(new[]{classes[0].Id,classes[2].Id,staged.Id}))
            throw new InvalidDataException("New event confirmation did not return exactly the selected class IDs.");
        // Test the actual Copy controls and a real confirmation without touching the old event.
        var older = new RaceDayEventDefinition { Name="Older event", EventDate=DateTime.Today.AddDays(-14),
            Status=EventStatus.Completed,ClassIds=[classes[4].Id] };
        var last = new RaceDayEventDefinition { Name="Last event", EventDate=DateTime.Today.AddDays(-7),
            Status=EventStatus.Completed, ClassIds=[classes[2].Id,classes[0].Id], DriverAssignments=[
                new(){DriverId=drivers[0].Id,ClassId=classes[2].Id,TransponderId="1234567",SeedRank=1},
                new(){DriverId=drivers[1].Id,ClassId=classes[0].Id,TransponderId="2345678"},
                new(){DriverId="deleted-driver",ClassId=classes[0].Id,TransponderId="7654321"}],
            Sessions=[new(){ClassId=classes[0].Id,ProgressStatus=EventSessionStatus.Completed}] };
        var copyPicker = new Dialogs.EventEditorDialog(classes, (_,_)=>staged, previousEvents:[older,last], drivers:drivers) { Owner=this };
        if(copyPicker.CopyEventCombo.SelectedIndex!=0 || copyPicker.CopyEventCheck.IsChecked==true || copyPicker.SelectedClassIds.Count!=0)
            throw new InvalidDataException("Copy should be optional with the latest event preselected.");
        var manualCard = copyPicker.ClassCards.Children.OfType<ToggleButton>().Single(c=>ReferenceEquals(c.Tag,classes[5]));
        manualCard.IsChecked=true;
        copyPicker.CopyEventCheck.IsChecked=true;
        if(!copyPicker.SelectedClassIds.SequenceEqual(last.ClassIds) || copyPicker.SelectedCopiedEntries.Count!=2)
            throw new InvalidDataException("Copy must preselect the last event classes and current driver entries.");
        var copiedCard=copyPicker.ClassCards.Children.OfType<ToggleButton>().Single(c=>ReferenceEquals(c.Tag,classes[0]));
        copiedCard.IsChecked=false;
        if(copyPicker.SelectedCopiedEntries.Count!=1)throw new InvalidDataException("Deselecting a copied class must exclude its entries.");
        copiedCard.IsChecked=true;
        copyPicker.CopyDriversCheck.IsChecked=false;
        if(copyPicker.SelectedCopiedEntries.Count!=0 || copyPicker.SelectedClassIds.Count!=2)
            throw new InvalidDataException("Classes-only copy must not copy driver entries.");
        copyPicker.CopyDriversCheck.IsChecked=true;
        copyPicker.CopyEventCombo.SelectedIndex=1;
        if(!copyPicker.SelectedClassIds.SequenceEqual(older.ClassIds) || copyPicker.SelectedCopiedEntries.Count!=0)
            throw new InvalidDataException("Choosing an older event must update selected classes and entry preview.");
        copyPicker.CopyEventCheck.IsChecked=false;
        if(!copyPicker.SelectedClassIds.SequenceEqual(new[]{classes[5].Id}))
            throw new InvalidDataException("Disabling copy must restore the manual class selection.");
        copyPicker.CopyEventCombo.SelectedIndex=0;
        copyPicker.CopyEventCheck.IsChecked=true;
        copyPicker.NewClassButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(!copyPicker.SelectedClassIds.SequenceEqual(last.ClassIds.Append(staged.Id)) || copyPicker.SelectedCopiedEntries.Count!=2)
            throw new InvalidDataException("A new class can be staged in addition to copied classes.");
        copyPicker.EventNameText.Text="Fresh race day";
        copyPicker.Loaded += (_,_)=>copyPicker.Dispatcher.BeginInvoke(new Action(()=>
        {
            copyPicker.UpdateLayout();
            var image=new RenderTargetBitmap((int)Math.Ceiling(copyPicker.ActualWidth),(int)Math.Ceiling(copyPicker.ActualHeight),96,96,PixelFormats.Pbgra32);
            image.Render(copyPicker);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
            using(var file=File.Create(Path.Combine(output,"Event-Workspace-CopyEvent.png")))encoder.Save(file);
            copyPicker.AcceptButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }),DispatcherPriority.ApplicationIdle);
        if(copyPicker.ShowDialog()!=true || copyPicker.EventName!="Fresh race day" || copyPicker.EventDate!=DateTime.Today ||
            copyPicker.SelectedCopiedEntries.Count!=2 || last.DriverAssignments.Count!=3 || last.Sessions.Count!=1 ||
            copyPicker.SelectedCopiedEntries.Any(a=>last.DriverAssignments.Any(old=>old.Id==a.Id)))
            throw new InvalidDataException("Copy confirmation must use a new event name/date and fresh registrations without modifying history.");
        var addPicker = new Dialogs.EventEditorDialog(classes.Skip(4), (_,_)=>staged, addOnly:true) { Owner=this };
        if(addPicker.AcceptButton.IsEnabled)throw new InvalidDataException("Adding classes requires at least one selection.");
        addPicker.ClassCards.Children.OfType<ToggleButton>().First().IsChecked=true;
        if(!addPicker.AcceptButton.IsEnabled || addPicker.SelectedClassIds.Count!=1)
            throw new InvalidDataException("Additional-class picker must allow selecting an unused class.");
        addPicker.Loaded+=(_,_)=>addPicker.Dispatcher.BeginInvoke(new Action(()=>addPicker.DialogResult=false),DispatcherPriority.ApplicationIdle);
        if(addPicker.ShowDialog()==true || Classes.Contains(staged))
            throw new InvalidDataException("Canceled class picker must not modify global class definitions.");
        _settings.EventRegistrationDriverFirst=true;
        Events.Add(ev);_activeEvent=ev;
        _suppressUiEvents=true;
        try { EventSelectCombo.SelectedItem=ev; }
        finally { _suppressUiEvents=false; }
        LoadEventToEditor(ev);
        MainTabs.SelectedItem=EventTab;DriverRegistrationView.SelectDriver(drivers[0].Id);
        Layout();
        Capture("Event-Workspace-1280.png");
        // Verify the actual visible count and caption controls independently.
        void CheckSummary(System.Windows.Controls.TextBlock count,System.Windows.Controls.TextBlock label,string expected,string caption)
        {
            if(count.Text!=expected || label.Text!=caption || count.Visibility!=Visibility.Visible || label.Visibility!=Visibility.Visible)
                throw new InvalidDataException($"Event summary {caption}: expected {expected}, actual number '{count.Text}', label '{label.Text}', visible={count.IsVisible}/{label.IsVisible}.");
        }
        if(EventClassChoices.Count!=4 || EventSelectedClasses.Count!=4 || EventClassChoices.Any(c=>!ev.ClassIds.Contains(c.ClassId)))
            throw new InvalidDataException("Class-first registration must list only selected event classes.");
        CheckSummary(EventRegisteredCount,EventRegisteredCountLabel,"9","Registered drivers");
        CheckSummary(EventEntryCount,EventEntryCountLabel,"10","Class entries");
        CheckSummary(EventMissingTxCount,EventMissingTxCountLabel,"1","Missing transponders");
        CheckSummary(EventScheduledCount,EventScheduledCountLabel,"4","Scheduled races");
        if(EventSummaryPanel.Visibility!=Visibility.Visible ||
           !RoundMainBuilderButton.IsEnabled || PlannedSessions.Count!=4 ||
           EventRoundsTitle.Text!="03 · ROUNDS / MAINS  (4)" || EventNoScheduledRaces.Visibility!=Visibility.Collapsed)
            throw new InvalidDataException($"Event workspace visibility={EventSummaryPanel.Visibility}, builder enabled={RoundMainBuilderButton.IsEnabled}, planned={PlannedSessions.Count}, rounds title='{EventRoundsTitle.Text}', empty state={EventNoScheduledRaces.Visibility}.");
        Width=980;Height=620;
        Capture("Event-Workspace-980.png");
        if(DriverRegistrationView.ActualWidth<=0 || PlannedSessionGrid.ActualHeight<=35 ||
           EventSummaryPanel.ActualWidth<=0 || EventRoundsSection.Visibility!=Visibility.Visible)
            throw new InvalidDataException("Compact event workspace must retain registration, summary and rounds.");
        _activeEvent=null;
        _suppressUiEvents=true;
        try { EventSelectCombo.SelectedItem=null; }
        finally { _suppressUiEvents=false; }
        LoadEventToEditor(null);Layout();
        if(EventSummaryPanel.Visibility!=Visibility.Collapsed || EventRoundsSection.Visibility!=Visibility.Collapsed ||
           RoundMainBuilderButton.IsEnabled)
            throw new InvalidDataException("No-event state must hide event counts and inactive rounds.");
        Capture("Event-Workspace-NoEvent.png");
        File.WriteAllText(Path.Combine(output,"Event-Workspace-Checks.txt"),
            "PASS: New Event card selection, filtered selections, staged new class, confirmed/canceled class picker and class-first scope; actual event page summary, selected event and planned rounds; compact 980px view; explicit no-event state.");
    }
}
