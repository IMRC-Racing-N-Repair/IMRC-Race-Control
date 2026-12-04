using System.IO;
using System.Windows;
using IMRCRaceControl.Core;
using System.Windows.Controls;
using IMRCRaceControl.Models;
using IMRCRaceControl.Services;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private void OpenEventDeletion(Window owner)
    {
        if (!ApplicationUpdateAllowed) return;
        var window = new Window { Owner=owner,Title="Delete saved race events",Width=760,Height=530,MinWidth=580,MinHeight=380,WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var layout = new DockPanel { Margin=new Thickness(16) };
        var header = new StackPanel { Margin=new Thickness(0,0,0,10) };
        header.Children.Add(new TextBlock { Text="DELETE SAVED RACE EVENTS",FontSize=20,FontWeight=FontWeights.Bold });
        header.Children.Add(new TextBlock { Text="Select individual events to delete, including completed or imported events. Hold Ctrl or Shift to select multiple. Two confirmations and a verified database backup are required. Drivers, classes and practice history are retained.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,8) });
        header.Children.Add(new TextBlock { Text="This removes local event results, laps, lineups and related series entries. Previously exported archives and online results are not deleted.",TextWrapping=TextWrapping.Wrap,Foreground=(System.Windows.Media.Brush)FindResource("MutedBrush") });
        DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);
        var footer=new DockPanel { Margin=new Thickness(0,10,0,0) };
        var buttons=new StackPanel { Orientation=Orientation.Horizontal };
        var delete=new Button { Content="DELETE SELECTED EVENTS…",IsEnabled=false };
        var close=new Button { Content="CLOSE" };
        buttons.Children.Add(delete);buttons.Children.Add(close);
        DockPanel.SetDock(buttons,Dock.Right);footer.Children.Add(buttons);
        var status=new TextBlock { Text="Select an event",VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap };
        footer.Children.Add(status);DockPanel.SetDock(footer,Dock.Bottom);layout.Children.Add(footer);
        var grid=new DataGrid { IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Extended,SelectionUnit=DataGridSelectionUnit.FullRow };
        grid.Columns.Add(new DataGridTextColumn { Header="DATE",Binding=new System.Windows.Data.Binding("EventDate") { StringFormat="MM/dd/yyyy" },Width=105 });
        grid.Columns.Add(new DataGridTextColumn { Header="EVENT",Binding=new System.Windows.Data.Binding("Name"),Width=new DataGridLength(1,DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header="STATUS",Binding=new System.Windows.Data.Binding("StatusDisplay"),Width=95 });
        grid.Columns.Add(new DataGridTextColumn { Header="RACES",Binding=new System.Windows.Data.Binding("Sessions.Count"),Width=65 });
        void Refresh() { grid.ItemsSource=Events.OrderByDescending(ev=>ev.EventDate).ThenBy(ev=>ev.Name).ToList(); }
        grid.SelectionChanged+=(_,_)=>{delete.IsEnabled=grid.SelectedItems.Count>0;status.Text=$"{grid.SelectedItems.Count} selected · {Events.Count} saved events";};
        Refresh();status.Text=$"{Events.Count} saved events";
        layout.Children.Add(grid);
        var busy=false;
        close.Click+=(_,_)=>window.Close();
        window.Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        delete.Click+=async (_,_)=>{
            var selected=grid.SelectedItems.OfType<RaceDayEventDefinition>().ToArray();
            if(selected.Length==0 || busy)return;
            busy=true;layout.IsEnabled=false;
            try
            {
                if(await ConfirmAndDeleteEventsAsync(window,selected)) Refresh();
            }
            finally {busy=false;layout.IsEnabled=true;delete.IsEnabled=grid.SelectedItems.Count>0;status.Text=$"{grid.SelectedItems.Count} selected · {Events.Count} saved events";}
        };
        window.Content=layout;window.ShowDialog();
    }

    private async Task<bool> ConfirmAndDeleteEventsAsync(Window owner,IReadOnlyList<RaceDayEventDefinition> selected)
    {
        if(!ApplicationUpdateAllowed)
        {MessageBox.Show(owner,"Finish the race or practice session before deleting saved events.","Delete saved events");return false;}
        var ids=selected.Select(ev=>ev.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(ids.Count==0)return false;
        var names=string.Join("\n",selected.Take(10).Select(ev=>$"• {ev.EventDate:MM/dd/yyyy} — {ev.Name}"));
        if(selected.Count>10)names+=$"\n… and {selected.Count-10} more";
        if(MessageBox.Show(owner,$"Permanently remove {selected.Count} selected event(s) from the local database?\n\n{names}\n\nAll saved races, laps, lineups and associated series points will be removed. A backup is required before deletion. Existing archive files and published online results are unchanged.\n\nContinue?",
            "Confirm event deletion — step 1 of 2",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return false;

        var confirmation=new Dialogs.EventDeletionConfirmationDialog(selected) { Owner=owner };
        if(confirmation.ShowDialog()!=true || !confirmation.IsExactConfirmation)return false;

        string? backup=null;
        try
        {
            await CaptureAndSaveSettingsAsync(reportFailureToCaller:true);
            backup=await DataProtectionService.BackupAsync(_database.DatabasePath,ApplicationDataPaths.BackupDirectory,true);
            if(string.IsNullOrEmpty(backup))throw new IOException("The live database could not be backed up.");
        }
        catch(Exception ex)
        {
            MessageBox.Show(owner,"No events were deleted. Backup failed: "+ex.Message,"Delete saved events",MessageBoxButton.OK,MessageBoxImage.Error);
            return false;
        }
        if(!ApplicationUpdateAllowed)return false;
        var previousEvents=Events.ToList();
        var previousActive=_activeEvent;
        var previousSeries=SeriesDefinitions.Select(s=>(Series:s, EventIds:s.EventIds.ToList(), Adjustments:s.Adjustments.ToList())).ToList();
        var previousReviews=_settings.DriverRatingReviews.ToList();
        var previousBests=_settings.DriverPersonalBests.ToList();
        var activeDeleted=previousActive is not null && ids.Contains(previousActive.Id);

        void SelectEvent(RaceDayEventDefinition? ev)
        {
            CancelRaceDirectorCountdown();ReleaseFinishedSpectatorFrame();
            _activeEvent=ev;_loadedSession=null;_recallMode=false;
            _lapSpeech.Stop();_raceEngine.Reset();
            SessionRacers.Clear();Standings.Clear();RecentLaps.Clear();ClearBreakoutNotices();
            EventSelectCombo.SelectedItem=ev;
        }
        void RefreshViews()
        {
            LoadEventToEditor(_activeEvent);UpdateRaceDashboardAvailability();RebuildSessionQueueOrder();RefreshRaceDayFlow();
            RefreshSeriesEventChoices();RefreshSeriesClassChoices();RecalculateSeriesStandings();RefreshDriverRatings();
        }
        try
        {
            _suppressUiEvents=true;
            try
            {
                if(activeDeleted)SelectEvent(null);
                foreach(var ev in previousEvents.Where(ev=>ids.Contains(ev.Id)))Events.Remove(ev);
                EventSelectCombo.SelectedItem=_activeEvent;
                foreach(var series in SeriesDefinitions)
                {
                    series.EventIds.RemoveAll(ids.Contains);
                    series.Adjustments.RemoveAll(a=>ids.Contains(a.EventId));
                }
                _settings.DriverRatingReviews.RemoveAll(r=>ids.Contains(r.EventId));
                _settings.DriverPersonalBests=PersonalBests.FromEvents(Events,Classes);
            }
            finally{_suppressUiEvents=false;}
            if(activeDeleted)RefreshViews();
            await CaptureAndSaveSettingsAsync(reportFailureToCaller:true);
        }
        catch(Exception ex)
        {
            // A failed SQLite transaction retains the original data. Restore the
            // in-memory references too, so a later automatic save cannot delete them.
            _suppressUiEvents=true;
            try
            {
                Events.Clear();foreach(var ev in previousEvents)Events.Add(ev);
                foreach(var old in previousSeries){old.Series.EventIds=old.EventIds;old.Series.Adjustments=old.Adjustments;}
                _settings.DriverRatingReviews=previousReviews;
                _settings.DriverPersonalBests=previousBests;
                if(activeDeleted)SelectEvent(previousActive);
                EventSelectCombo.SelectedItem=previousActive;
                _settings.Events=previousEvents;
            }
            finally{_suppressUiEvents=false;}
            RefreshViews();
            MessageBox.Show(owner,"Events could not be deleted. The pre-deletion backup is available at:\n"+backup+"\n\n"+ex.Message,"Delete saved events",MessageBoxButton.OK,MessageBoxImage.Error);
            return false;
        }
        // UI refresh cannot undo a committed database transaction.
        if(!activeDeleted)
        {
            RefreshSeriesEventChoices();RefreshSeriesClassChoices();RecalculateSeriesStandings();RefreshDriverRatings();
        }
        FooterStatusText.Text=$"Deleted {ids.Count} saved event(s). Backup created.";
        MessageBox.Show(owner,$"Deleted {ids.Count} event(s).\n\nRecovery backup:\n{backup}","Saved events deleted");
        return true;
    }
}
