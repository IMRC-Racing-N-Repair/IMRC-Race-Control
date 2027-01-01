using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using IMRCRaceControl.Services;
namespace IMRCRaceControl;
public partial class MainWindow
{
    private void DataProtection_Click(object sender,RoutedEventArgs e)
    {
        if (!ApplicationUpdateAllowed)
        { MessageBox.Show(this,"Finish the race or practice session before managing database backups.","Saved data"); return; }
        var dialog = new Window { Owner=this,Title="Race data and backups",Width=660,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin=new Thickness(20) };
        panel.Children.Add(new TextBlock { Text="SAVED RACE DATA",FontSize=22,FontWeight=FontWeights.Bold });
        panel.Children.Add(new TextBlock { Text="All Race Control files share one parent. Program files are separate from Data and Logs so repairs and updates cannot replace your race database.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,10) });
        panel.Children.Add(new TextBox { Text=ApplicationDataPaths.Root,IsReadOnly=true });
        var openRoot=new Button { Content="OPEN RACE CONTROL FOLDER",HorizontalAlignment=HorizontalAlignment.Left };
        openRoot.Click+=(_,_)=>{Directory.CreateDirectory(ApplicationDataPaths.Root);Process.Start(new ProcessStartInfo(ApplicationDataPaths.Root){UseShellExecute=true});};
        panel.Children.Add(openRoot);
        string? actualProgramRoot=null;
        try { actualProgramRoot=Velopack.Locators.VelopackLocator.Current.RootAppDir; } catch { }
        if(!string.IsNullOrWhiteSpace(actualProgramRoot) &&
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(actualProgramRoot)).Equals(
                ApplicationDataPaths.LegacyProgramDirectory,StringComparison.OrdinalIgnoreCase))
            panel.Children.Add(new TextBlock { Text="The program is still in the old installation folder. Run the current installer once, with Race Control closed, to complete the move.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5) });
        panel.Children.Add(new TextBlock { Text="Current database",FontWeight=FontWeights.Bold });
        panel.Children.Add(new TextBox { Text=ApplicationDataPaths.DatabasePath,IsReadOnly=true });
        panel.Children.Add(new TextBlock { Text="PREVIOUS DATABASE BACKUP",FontWeight=FontWeights.Bold,Margin=new Thickness(0,14,0,5) });
        panel.Children.Add(new TextBox { Text=ApplicationDataPaths.PreviousDatabasePath,IsReadOnly=true });
        panel.Children.Add(new TextBlock { Text="One rolling previous snapshot is kept. Back Up Now replaces it after validation; manually exported files elsewhere are never purged.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0) });
        var actions = new WrapPanel { Margin=new Thickness(0,14,0,0) };
        var backup = new Button { Content="BACK UP NOW" };
        backup.Click += async (_,_) => {
            backup.IsEnabled=false;
            try { await CaptureAndSaveSettingsAsync(true); var path=await DataProtectionService.BackupAsync(ApplicationDataPaths.DatabasePath,ApplicationDataPaths.BackupDirectory,true); MessageBox.Show(dialog,"Backup created:\n"+path,"Database backup"); }
            catch(Exception ex) { MessageBox.Show(dialog,ex.Message,"Backup could not be completed"); }
            finally { backup.IsEnabled=true; }
        };
        var open = new Button { Content="OPEN BACKUPS" };
        open.Click += (_,_) => { Directory.CreateDirectory(ApplicationDataPaths.BackupDirectory); Process.Start(new ProcessStartInfo(ApplicationDataPaths.BackupDirectory) { UseShellExecute=true }); };
        var restore = new Button { Content="RESTORE DATABASE…" };
        restore.Click += async (_,_) => {
            var picker=new OpenFileDialog { Title="Select a Race Control database backup",Filter="Race Control database (*.db)|*.db",InitialDirectory=ApplicationDataPaths.BackupDirectory };
            if (picker.ShowDialog(dialog)!=true) return;
            if (MessageBox.Show(dialog,"Restore this database on the next launch? The current database will also be backed up before it is replaced.","Restore saved race data",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes) return;
            try { await CaptureAndSaveSettingsAsync(true); await DataProtectionService.QueueRestoreAsync(picker.FileName,ApplicationDataPaths.BackupDirectory); MessageBox.Show(dialog,"Restore queued. Close and reopen Race Control to apply it.","Database restore"); }
            catch(Exception ex) { MessageBox.Show(dialog,ex.Message,"Database was not restored"); }
        };
        var detected = new Button { Content="IMPORT RACE DATA…" };
        detected.Click += (_,_) => OpenDetectedRaceImport(dialog);
        // One import entry point automatically identifies LiveTime, RCSP and Race Control.
        actions.Children.Add(backup); actions.Children.Add(open); actions.Children.Add(restore); actions.Children.Add(detected); panel.Children.Add(actions);
        panel.Children.Add(new TextBlock { Text="MANAGE SAVED EVENTS",FontWeight=FontWeights.Bold,Margin=new Thickness(0,14,0,5) });
        panel.Children.Add(new TextBlock { Text="Remove selected race events and their results from this local database. A recovery backup is created automatically.",TextWrapping=TextWrapping.Wrap });
        var deleteEvents = new Button { Content="DELETE SAVED EVENTS…",HorizontalAlignment=HorizontalAlignment.Left };
        deleteEvents.Click += (_,_) => OpenEventDeletion(dialog);
        panel.Children.Add(deleteEvents);
        panel.Children.Add(new TextBlock { Text="If an older repair already removed the old database, a surviving database or backup is needed to recover those records. An installer cannot recreate deleted results.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0) });
        dialog.Content=panel; dialog.ShowDialog();
    }
}
