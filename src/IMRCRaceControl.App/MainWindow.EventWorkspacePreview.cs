using System.IO;
using System.Windows;
using System.Windows.Media;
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
        _settings.EventRegistrationDriverFirst=true;
        Events.Add(ev);_activeEvent=ev;
        _suppressUiEvents=true;
        try { EventSelectCombo.SelectedItem=ev; }
        finally { _suppressUiEvents=false; }
        LoadEventToEditor(ev);
        MainTabs.SelectedItem=EventTab;DriverRegistrationView.SelectDriver(drivers[0].Id);
        Layout();
        if(EventSummaryPanel.Visibility!=Visibility.Visible ||
           !EventRegisteredCount.Text.StartsWith("9  ") || !EventEntryCount.Text.StartsWith("10  ") ||
           !EventMissingTxCount.Text.StartsWith("1  ") || !EventScheduledCount.Text.StartsWith("4  ") ||
           !RoundMainBuilderButton.IsEnabled || PlannedSessions.Count!=4 ||
           EventRoundsTitle.Text!="03 · ROUNDS / MAINS  (4)" || EventNoScheduledRaces.Visibility!=Visibility.Collapsed)
            throw new InvalidDataException("Event workspace summary and saved rounds must reflect the selected event.");
        Capture("Event-Workspace-1280.png");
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
            "PASS: actual event page summary, selected event and planned rounds; compact 980px view; explicit no-event state.");
    }
}
