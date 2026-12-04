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
            AssignmentEditorPanel.Visibility!=Visibility.Collapsed || AssignmentGrid.ActualHeight>160)
            throw new InvalidDataException("Driver directory or assignment table is not compact.");
        Capture("Drivers-Profiles-1280.png");
        NewAssignment_Click(this,new RoutedEventArgs());
        Layout();
        if(AssignmentEditorPanel.Visibility!=Visibility.Visible || RemoveAssignmentButton.Visibility!=Visibility.Collapsed)
            throw new InvalidDataException("New assignment must open the compact editor.");
        Capture("Drivers-Assignment-1280.png");
        CancelAssignment_Click(this,new RoutedEventArgs());
        AssignmentGrid.SelectedIndex=0;
        Layout();
        if(AssignmentEditorPanel.Visibility!=Visibility.Visible || RemoveAssignmentButton.Visibility!=Visibility.Visible ||
           AssignmentTransponderText.Text!="1002702")
            throw new InvalidDataException("Selecting an assignment must populate its edit fields.");
        CancelAssignment_Click(this,new RoutedEventArgs());
        if(AssignmentEditorPanel.Visibility!=Visibility.Collapsed || AssignmentGrid.SelectedItem is not null)
            throw new InvalidDataException("Cancel must close the assignment editor.");
        Width=980;Height=620;
        Capture("Drivers-Profiles-980.png");
        File.WriteAllText(Path.Combine(output,"Drivers-Layout-Checks.txt"),
            "PASS: compact real Windows directory rows and assignment table; new, select/edit, and cancel editor states; normal and compact screenshots.");
    }
}
