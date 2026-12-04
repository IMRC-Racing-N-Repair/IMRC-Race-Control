using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IMRCRaceControl.Models;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private void CheckDriverProfilesPreview(string output)
    {
        // The previous compact dashboard check applies a simulated DPI transform.
        // Reset it for a normal Windows operator layout.
        MainDpiRoot.LayoutTransform = Transform.Identity;
        Width = 1280; Height = 760;
        var names = new[] { "Richard Faulkner", "John Faulkner", "Scotty Page", "Mike Gibson", "Aaron Patterson", "Benton", "Joshua Charles", "Chris Miller" };
        var samples = names.Select(n => new DriverProfile
        {
            FirstName=n.Split(' ')[0],LastName=string.Join(" ",n.Split(' ').Skip(1))
        }).ToArray();
        foreach (var driver in samples) { driver.SyncLegacyName(); Drivers.Add(driver); }
        var cls = new ClassDefinition { Name="Losi Nascar" };
        var sprint = new ClassDefinition { Name="Losi Sprint" };
        Classes.Add(cls);Classes.Add(sprint);
        _driverAssignments.Add(new DriverClassAssignment { DriverId=samples[0].Id,ClassId=cls.Id,TransponderId="1002702" });
        _driverAssignments.Add(new DriverClassAssignment { DriverId=samples[0].Id,ClassId=sprint.Id,TransponderId="7368232" });
        var ev = new RaceDayEventDefinition { Name="Ratings preview" };
        EventSessionDefinition CreateRatedMain(ClassDefinition cls, int number)
        {
            var session = new EventSessionDefinition { ClassId=cls.Id,ClassName=cls.Name,RaceNumber=number,
                SessionType=SessionType.Race,ProgressStatus=EventSessionStatus.Completed,StartedAt=DateTimeOffset.Now };
            for(var i=0;i<2;i++)
            {
                session.Entrants.Add(new SessionEntrant { CarNumber=i+1,DriverId=samples[i].Id,DriverName=samples[i].DisplayName });
                session.Results.Add(new StandingRow { CarNumber=i+1,Position=i+1,DriverName=samples[i].DisplayName,Laps=12,TotalTime="2:00.000" });
            }
            return session;
        }
        ev.Sessions.Add(CreateRatedMain(cls,1));ev.Sessions.Add(CreateRatedMain(sprint,2));Events.Add(ev);
        MainTabs.SelectedItem=DriversTab;DriverAreaTabs.SelectedIndex=0;
        DriverDirectorySearchText.Clear();DriverGrid.SelectedItem=samples[0];
        DriverGrid.ScrollIntoView(samples[0]);

        void Layout() { Dispatcher.Invoke(()=>{},DispatcherPriority.Loaded);UpdateLayout(); }
        void Capture(string name)
        {
            Layout();
            var image=new RenderTargetBitmap((int)Math.Ceiling(ActualWidth),(int)Math.Ceiling(ActualHeight),96,96,PixelFormats.Pbgra32);
            image.Render(this);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
            using var file=File.Create(Path.Combine(output,name));encoder.Save(file);
        }
        Layout();
        if (DriverGrid.ItemContainerGenerator.ContainerFromItem(samples[0]) is not ListBoxItem row ||
            row.ActualHeight>34 || DriverGrid.ActualWidth>290 || AssignmentRows.Count!=2 ||
            AssignmentGrid.ActualHeight>160 || RemoveAssignmentButton.IsEnabled)
            throw new InvalidDataException("Driver directory or assignment table is not compact.");
        Capture("Drivers-Profiles-1280.png");
        AssignmentGrid.SelectedIndex=0;
        Layout();
        if (!RemoveAssignmentButton.IsEnabled || AssignmentGrid.SelectedItem is not AssignmentViewRow selected ||
            selected.TransponderId != "1002702" ||
            TryUpdateAssignmentValue(selected,true,"-1",out _) ||
            !TryUpdateAssignmentValue(selected,true,"3",out _) || selected.SeedRank != 3 ||
            !TryUpdateAssignmentValue(selected,false," 1002702 ",out _) || selected.TransponderId != "1002702")
            throw new InvalidDataException("Inline assignment editing failed validation or persistence.");
        if(ProfileRatingHistory.Count!=1 || ProfileRatingHistory[0].ClassId!=cls.Id)
            throw new InvalidDataException("Profile history did not select the correct driver-class mains.");
        Capture("Drivers-History-1280.png");
        AssignmentGrid.SelectedIndex=1;
        Layout();
        if(ProfileRatingHistory.Count!=1 || ProfileRatingHistory[0].ClassId!=sprint.Id)
            throw new InvalidDataException("Changing class must refresh the driver history.");
        var breakdown=new Dialogs.RaceRatingDetailsDialog(ev,ev.Sessions[1],_ratingResult!.ForRace(ev.Id,ev.Sessions[1]),samples[0].Id);
        try
        {
            if(breakdown.RaceGrid.Items.Count!=2 || breakdown.RaceGrid.Columns.Count<15 || !breakdown.CalculationDetail.Text.Contains("Rolling window:"))
                throw new InvalidDataException("Race details must contain both starters and full rating/safety columns.");
        }
        finally { breakdown.Close(); }
        ClearAssignmentSelection();
        if(RemoveAssignmentButton.IsEnabled || AssignmentGrid.SelectedItem is not null)
            throw new InvalidDataException("Clearing selection must disable remove.");
        Width=980;Height=620;
        Capture("Drivers-Profiles-980.png");
        File.WriteAllText(Path.Combine(output,"Drivers-Layout-Checks.txt"),
            "PASS: compact real Windows directory rows and assignment table; class-specific history, inline edit validation, full race calculation details; normal and compact screenshots.");
    }
}
