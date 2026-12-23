using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using IMRCRaceControl.Models;
using IMRCRaceControl.Core;

namespace IMRCRaceControl.Dialogs;
public partial class RoundMainBuilderDialog
{
    private bool _overviewEditing;
    private bool _refreshingOverview;
    private bool _openingSavedLineup;
    private Dictionary<string,int>? _selectionOrder;
    private Dictionary<string,int>? _selectionRaceNumbers;
    private void RefreshLineupOverview()
    {
        if (HeatGrid is null) return;
        var selected=HeatGrid.SelectedItem as HeatPlan;
        _refreshingOverview=true;
        try
        {
            var list=HeatPlans.ToList();
            if (_overviewEditing && !_browsingSavedLineups)
            {
                var round=SavedRoundFilter.SelectedItem as SavedRoundChoice;
                var cls=SavedClassFilter.SelectedItem as ClassChoice;
                var scopeClasses=SelectedClasses().Select(c=>c.Id).ToHashSet();
                foreach(var s in PreviewSessions.Where(s=>s.SessionType is SessionType.ClassPractice or SessionType.Seeding or SessionType.Qualifying or SessionType.Race))
                {
                    bool inScope=scopeClasses.Contains(s.ClassId) && (CurrentMode==BuildMode.Mains ? s.SessionType==SessionType.Race : s.SessionType==CurrentStage && s.Round==CurrentRound());
                    if(inScope || (round?.MainLeg is not null && s.MainLeg!=round.MainLeg) || (cls is {AllClasses:false} && cls.ClassId!=s.ClassId) ||
                        (round is {Round:>=0} && !(round.Round==0 ? s.SessionType==SessionType.Race : s.SessionType==round.Stage && s.Round==round.Round))) continue;
                    var plan=new HeatPlan { SourceSessionId=s.Id, ClassId=s.ClassId,ClassName=s.ClassName,Name=s.Name,
                        SessionType=s.SessionType,Round=s.Round,MainLeg=s.MainLeg,RaceNumber=s.RaceNumber,Order=s.QueueOrder,
                        SessionDisplay=$"{s.RoundLabel} • {s.HeatMainDisplay}",StatusDisplay=s.ProgressStatus.ToString().ToUpperInvariant(),IsLocked=s.ProgressStatus is EventSessionStatus.Completed or EventSessionStatus.Running };
                    foreach(var e in s.Entrants)plan.Entrants.Add(CloneEntrant(e));
                    list.Add(plan);
                }
                list=list.OrderBy(h=>PreviewSessions.FirstOrDefault(s=>s.Id==h.SourceSessionId)?.QueueOrder ?? int.MaxValue).ThenBy(h=>h.Order).ToList();
            }
            foreach(var plan in list.Where(h=>h.SessionType!=SessionType.Race))
            {
                var saved=PreviewSessions.FirstOrDefault(s=>s.Id==plan.SourceSessionId);
                var heat=HeatPlans.Contains(plan) ? GetHeatIndex(plan) : saved?.Heat ?? 1;
                var total=list.Count(h=>h.ClassId==plan.ClassId && h.Round==plan.Round && h.SessionType==plan.SessionType);
                plan.SessionDisplay=$"{plan.RoundCode} • Heat {heat}/{total}";
            }
            if (_overviewEditing && SavedRoundFilter.SelectedItem is SavedRoundChoice {MainLeg:int leg})list=list.Where(p=>p.SessionType==SessionType.Race && p.MainLeg==leg).ToList();
            list=OrderOverview(list);
            if (_selectionOrder is not null)
            {
                // Opening a roster is a read/selection operation, not a sort.
                // Preserve the exact visible order and race labels through the rebuild.
                list=list.OrderBy(h=>_selectionOrder.GetValueOrDefault(h.SourceSessionId,int.MaxValue)).ToList();
                foreach(var plan in list)
                    if(_selectionRaceNumbers!.TryGetValue(plan.SourceSessionId,out var number))
                        plan.RaceNumber=number;
            }
            list=GroupCombinedOverview(list);
            var view=new System.Windows.Data.ListCollectionView(list);
            view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(HeatPlan.RoundGroup)));
            HeatGrid.ItemsSource=view;
            ClearHeatSelection();
            HeatGrid.SelectedItem=selected is null ? null : list.FirstOrDefault(h=>ReferenceEquals(h,selected)) ?? list.FirstOrDefault(h=>h.SourceSessionId==selected.SourceSessionId && selected.SourceSessionId.Length>0);
        }
        finally { _refreshingOverview=false; }
        UpdateSelectedLineup();
    }
    private void HeatGrid_RightClick(object sender,MouseButtonEventArgs e)
    {
        if(e.OriginalSource is not DependencyObject source || ItemsControl.ContainerFromElement(HeatGrid,source) is not DataGridRow row) return;
        if(row.Item is HeatPlan plan) SelectRaceForRoster(plan);
    }
    private void SelectRaceForRoster(HeatPlan row)
    {
        if(_holdingCombine || _openingSavedLineup)return;
        var current=HeatGrid.Items.OfType<HeatPlan>().FirstOrDefault(h=>ReferenceEquals(h,row))
            ?? HeatGrid.Items.OfType<HeatPlan>().FirstOrDefault(h=>row.SourceSessionId.Length>0 && h.SourceSessionId==row.SourceSessionId);
        if(current is null)return;
        _refreshingOverview=true;
        try
        {
            ClearHeatSelection();
            HeatGrid.SelectedItem=current;
        }
        finally {_refreshingOverview=false;}
        if(current.SourceSessionId.Length>0 && (_browsingSavedLineups || !HeatPlans.Contains(current)))
            OpenSavedLineup(current.SourceSessionId);
        else UpdateSelectedLineup();
    }

    private bool ResolveHeatDrivers(HeatPlan source)
    {
        var targets=HeatPlans.Where(h=>h!=source && !h.IsLocked && h.ClassId==source.ClassId && h.SessionType==source.SessionType && h.Round==source.Round && (source.SessionType!=SessionType.Race || h.MainLeg==source.MainLeg)).ToList();
        var dialog=new Window {Title="Remove heat / main",Width=540,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,Owner=this,ResizeMode=ResizeMode.NoResize};
        var panel=new StackPanel {Margin=new Thickness(18)};dialog.Content=panel;
        panel.Children.Add(new TextBlock {Text=$"{source.Name} contains {source.Entrants.Count} drivers.",FontSize=17,FontWeight=FontWeights.Bold,TextWrapping=TextWrapping.Wrap});
        var remove=new RadioButton {Content="Remove all drivers from this heat",IsChecked=true,Margin=new Thickness(0,16,0,8)};
        var move=new RadioButton {Content="Move all drivers to another race",IsEnabled=targets.Count>0};
        var picker=new ComboBox {ItemsSource=targets,DisplayMemberPath="Name",SelectedIndex=targets.Count>0?0:-1,Margin=new Thickness(0,8,0,8)};
        panel.Children.Add(remove); panel.Children.Add(move);panel.Children.Add(picker);
        panel.Children.Add(new TextBlock {Text="Drivers stay registered in the event. Save lineup changes and reprint after removing the heat.",TextWrapping=TextWrapping.Wrap});
        var error=new TextBlock {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};panel.Children.Add(error);
        var buttons=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};panel.Children.Add(buttons);
        var cancel=new Button {Content="CANCEL",IsCancel=true};var apply=new Button {Content="REMOVE HEAT"};buttons.Children.Add(cancel);buttons.Children.Add(apply);
        apply.Click+=(_,_)=>
        {
            if(move.IsChecked==true)
            {
                if(picker.SelectedItem is not HeatPlan target)return;
                try { HeatDriverTransfer.Validate(source.Entrants.ToList(),target.Entrants.ToList(),target.SessionType==SessionType.Race && target.MainCapacity>0 ? Math.Min(30,target.MainCapacity):30); }
                catch(InvalidOperationException ex){error.Text=ex.Message;return;}
                foreach(var driver in source.Entrants)target.Entrants.Add(driver);
                Renumber(target.Entrants);
            }
            source.Entrants.Clear();dialog.DialogResult=true;
        };
        return dialog.ShowDialog()==true;
    }
}

public partial class RoundMainBuilderDialog
{
    internal static void ExportOverviewPreview(string output)
    {
        void Stage(string name) => System.IO.File.AppendAllText(
            System.IO.Path.Combine(output, "RentalPreviewProgress.txt"),
            $"{DateTimeOffset.UtcNow:O} | LINEUP-{name}{Environment.NewLine}");
        Stage("CONSTRUCT-SAVED");
        var classes=new[]{new ClassDefinition {Name="Slash Pro Stock"},new ClassDefinition {Name="25.5 Foam Tire Truck"}};
        var ev=new RaceDayEventDefinition {Name="Lineup editing checks",ClassIds=classes.Select(c=>c.Id).ToList()};
        foreach(var cls in classes)
            foreach(var round in new[]{1,2})
                for(int heat=1;heat<=(round==1?2:1);heat++)ev.Sessions.Add(new EventSessionDefinition { ClassId=cls.Id,ClassName=cls.Name,Round=round,Heat=heat,QueueOrder=ev.Sessions.Count+1,RaceNumber=heat,
                    Entrants=[new SessionEntrant {DriverId=Guid.NewGuid().ToString(),DriverName="Sample Racer",CarNumber=1}] });
        ev.Sessions[0].ProgressStatus=EventSessionStatus.Completed;
        var originalCompleted=System.Text.Json.JsonSerializer.Serialize(ev.Sessions[0]);
        var dialog=new RoundMainBuilderDialog(ev,classes,[]);dialog.Show();dialog.UpdateLayout();
        Stage("SAVED-SHOWN");
        dialog.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Loaded);
        if(dialog.HeatGrid.Items.Count!=6)throw new InvalidOperationException("Saved lineup overview did not show all six races.");
        var initialOrder=dialog.HeatGrid.Items.Cast<HeatPlan>().Select(h=>h.SourceSessionId).ToArray();
        foreach(var id in initialOrder)
        {
            dialog.HeatGrid.SelectedItem=dialog.HeatGrid.Items.Cast<HeatPlan>().Single(h=>h.SourceSessionId==id);
            if(dialog.HeatGrid.SelectedItems.Count!=1 ||
               !initialOrder.SequenceEqual(dialog.HeatGrid.Items.Cast<HeatPlan>().Select(h=>h.SourceSessionId)) ||
               dialog._pendingRaceOrder.Count!=0 || dialog._stagedLineups.Count!=0)
                throw new InvalidOperationException("Selecting a different race must not move races, stage edits or select two rows.");
        }
        // Repeated clicks use the same entry point as PreviewMouseLeftButtonDown.
        // Use a non-default saved order, then verify that selecting every roster
        // leaves both the order and the visible race numbers intact.
        var clickOrder=dialog.HeatGrid.Items.Cast<HeatPlan>().Select(h=>(h.SourceSessionId,h.RaceNumber)).ToArray();
        for(var pass=0;pass<3;pass++)
        foreach(var entry in clickOrder.Reverse())
        {
            var row=dialog.HeatGrid.Items.Cast<HeatPlan>().Single(h=>h.SourceSessionId==entry.SourceSessionId);
            dialog.SelectRaceForRoster(row);
            dialog.UpdateLayout();
            if(dialog.HeatGrid.SelectedItems.Count!=1 ||
               (dialog.HeatGrid.SelectedItem as HeatPlan)?.SourceSessionId!=entry.SourceSessionId ||
               !clickOrder.SequenceEqual(dialog.HeatGrid.Items.Cast<HeatPlan>().Select(h=>(h.SourceSessionId,h.RaceNumber))) ||
               dialog._pendingRaceOrder.Count!=0 || dialog._stagedLineups.Count!=0)
                throw new InvalidOperationException("Repeated roster clicks changed selection, race order, numbers or staged edits.");
            if(dialog.EntrantGrid.Items.Count!=1)throw new InvalidOperationException("Race click did not display its roster.");
            var selectedContainers=dialog.HeatGrid.Items.Cast<HeatPlan>()
                .Select(h=>dialog.HeatGrid.ItemContainerGenerator.ContainerFromItem(h) as DataGridRow)
                .Count(r=>r?.IsSelected==true);
            if(selectedContainers!=1)throw new InvalidOperationException("More than one visible race row is selected.");
        }
        var first=dialog.HeatGrid.Items.Cast<HeatPlan>().First();var label=first.SessionDisplay;dialog.HeatGrid.SelectedItem=first;
        if(dialog.EntrantGrid.Items.Count!=1 || dialog.SelectedHeatTitle.Text=="SELECT A RACE")throw new InvalidOperationException("Completed race selection did not display its drivers immediately.");
        if(dialog.RosterEditActions.IsEnabled || dialog.RemoveHeatButton.IsEnabled || dialog.AddHeatButton.IsEnabled || dialog.HeatUpButton.IsEnabled)throw new InvalidOperationException("Completed race editing controls remain enabled.");
        if(((HeatPlan)dialog.HeatGrid.SelectedItem).SessionDisplay!=label || label!="Q1 • Heat 1/2")throw new InvalidOperationException("Session label changed on selection.");
        if(dialog.SavedSessionGrid.IsVisible)throw new InvalidOperationException("Duplicate lower race list is still visible.");
        if(dialog.HeatGrid.Items.Count!=6 || dialog._browsingSavedLineups || dialog.HeatPlans.Count!=2)throw new InvalidOperationException($"Selecting a race narrowed the overview or failed to open its roster: visible={dialog.HeatGrid.Items.Count}, browsing={dialog._browsingSavedLineups}, editing={dialog.HeatPlans.Count}.");
        var other=dialog.HeatGrid.Items.Cast<HeatPlan>().First(h=>h.ClassId==classes[1].Id && h.Round==2);dialog.HeatGrid.SelectedItem=other;
        if(dialog.HeatGrid.Items.Count!=6 || dialog.HeatPlans.Count!=1 || dialog.HeatPlans[0].Round!=2)throw new InvalidOperationException("Changing class/round hid the lineup.");
        if(dialog.EntrantGrid.Items.Count!=1 || !dialog.RosterEditActions.IsEnabled)throw new InvalidOperationException("Unrun race selection did not display editable drivers immediately.");
        Stage("ADD-EMPTY-HEAT");
        dialog.AddHeat_Click(dialog,new RoutedEventArgs());
        if(dialog.HeatGrid.Items.Count!=7 || dialog.HeatPlans.Count!=2 || dialog.HeatPlans.Any(h=>h.ClassId!=classes[1].Id || h.Round!=2))throw new InvalidOperationException("Add heat used the wrong class/round.");
        Stage("REMOVE-EMPTY-HEAT");
        if (dialog.HeatGrid.SelectedItem is not HeatPlan empty || empty.Entrants.Count != 0)
            throw new InvalidOperationException("Adding an empty heat did not select that heat for removal.");
        dialog.RemoveHeat_Click(dialog,new RoutedEventArgs());
        if(dialog.HeatGrid.Items.Count!=6 || ev.Sessions.Count!=6 || dialog.HeatPlans.Any(h=>h.ClassId!=classes[1].Id || h.Round!=2))throw new InvalidOperationException("Removing preview heat changed saved sessions or overview.");
        if(System.Text.Json.JsonSerializer.Serialize(ev.Sessions[0])!=originalCompleted)throw new InvalidOperationException("Browsing changed completed race data.");
        var dragSource=ev.Sessions.First(s=>s.ClassId==classes[1].Id && s.Round==1);
        var dragTarget=ev.Sessions.First(s=>s.ClassId==classes[0].Id && s.Round==1 && s.ProgressStatus==EventSessionStatus.Planned);
        var savedQueue=ev.Sessions.ToDictionary(s=>s.Id,s=>s.QueueOrder);
        Stage("DRAG-VISUALS");
        dialog.CheckDragVisuals();
        Stage("STAGE-RACE-ORDER");
        dialog.StageRaceMove(dragSource.Id,dragTarget.Id,true);
        if(dialog.PendingRaceOrder[dragSource.Id]!=dialog.PendingRaceOrder[dragTarget.Id]+1)throw new InvalidOperationException("Saved race drop-after did not match insertion marker.");
        dialog.StageRaceMove(dragSource.Id,dragTarget.Id,false);
        if(dialog.PendingRaceOrder[dragSource.Id]+1!=dialog.PendingRaceOrder[dragTarget.Id])throw new InvalidOperationException("Saved race drop-before did not match insertion marker.");
        var interleaved=dialog.HeatGrid.Items.Cast<HeatPlan>().Where(h=>h.Round==1).ToList();
        if(interleaved[1].SourceSessionId!=dragSource.Id || interleaved[2].SourceSessionId!=dragTarget.Id ||
           !interleaved.Select(h=>h.RaceNumber).SequenceEqual(new[]{1,2,3,4}))
            throw new InvalidOperationException("Cross-class drop must visibly interleave heats and renumber races.");
        var interleavedSnapshot=interleaved.Select(h=>(h.SourceSessionId,h.RaceNumber)).ToArray();
        dialog.SelectRaceForRoster(interleaved[1]);
        dialog.SelectRaceForRoster(dialog.HeatGrid.Items.Cast<HeatPlan>().Single(h=>h.SourceSessionId==dragTarget.Id));
        if(!interleavedSnapshot.SequenceEqual(dialog.HeatGrid.Items.Cast<HeatPlan>().Where(h=>h.Round==1).Select(h=>(h.SourceSessionId,h.RaceNumber))))
            throw new InvalidOperationException("Opening rosters changed the manually interleaved race order or numbering.");
        if(!dialog.SaveButton.IsEnabled || dialog.PendingRaceOrder.Count==0 || ev.Sessions.Any(s=>s.QueueOrder!=savedQueue[s.Id]))throw new InvalidOperationException("Drag did not stage race order without modifying saved races.");
        if(System.Text.Json.JsonSerializer.Serialize(ev.Sessions[0])!=originalCompleted)throw new InvalidOperationException("Drag changed completed race.");
        if(System.Windows.Data.CollectionViewSource.GetDefaultView(dialog.HeatGrid.ItemsSource).Groups?.Count!=2)throw new InvalidOperationException("Qualifying rounds are not grouped.");
        dialog.UpdateLayout();
        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(dialog.ActualWidth),(int)Math.Ceiling(dialog.ActualHeight),96,96,System.Windows.Media.PixelFormats.Pbgra32);bitmap.Render(dialog);
        var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using(var file=System.IO.File.Create(System.IO.Path.Combine(output,"Lineup-Overview.png")))encoder.Save(file);
        dialog._lineupSnapshot=null;
        dialog.SavedRoundFilter.SelectedItem=((IEnumerable<SavedRoundChoice>)dialog.SavedRoundFilter.ItemsSource).Single(r=>r.Round==2);
        if(dialog.HeatGrid.Items.Count!=2 || dialog.HeatGrid.Items.Cast<HeatPlan>().Any(h=>h.Round!=2))throw new InvalidOperationException("Specific round filter includes other rounds.");
        dialog._pendingRaceOrder.Clear();
        dialog._lineupSnapshot=null;
        dialog.SavedRoundFilter.SelectedIndex=0;
        Stage("DRIVER-DRAG");
        dialog.OpenSavedLineup(ev.Sessions.First(s=>s.ClassId==classes[1].Id && s.Round==1).Id);
        var driverSource=dialog.HeatPlans.First();var driverTarget=dialog.HeatPlans.Last();var driver=driverSource.Entrants.Single();
        var originalEvent=System.Text.Json.JsonSerializer.Serialize(ev);
        if(dialog.DriverMoveError(driverSource,driverSource,driver) is null)throw new InvalidOperationException("Driver self-drop accepted.");
        var lockedTarget=new HeatPlan {ClassId=driverSource.ClassId,Round=driverSource.Round,IsLocked=true};
        if(dialog.DriverMoveError(driverSource,lockedTarget,driver) is null)throw new InvalidOperationException("Driver drop into completed race accepted.");
        var wrongClass=dialog.HeatGrid.Items.Cast<HeatPlan>().First(h=>h.ClassId!=driverSource.ClassId);
        if(dialog.DriverMoveError(driverSource,wrongClass,driver) is null)throw new InvalidOperationException("Driver cross-class drop accepted.");
        driverTarget.Entrants.Add(CloneEntrant(driver));
        if(dialog.DriverMoveError(driverSource,driverTarget,driver) is null)throw new InvalidOperationException("Duplicate driver drop accepted.");
        driverTarget.Entrants.RemoveAt(driverTarget.Entrants.Count-1);
        driver.TransponderId="driver-drag-test";driverTarget.Entrants[0].TransponderId=driver.TransponderId;
        if(dialog.DriverMoveError(driverSource,driverTarget,driver) is null)throw new InvalidOperationException("Duplicate transponder drop accepted.");
        driverTarget.Entrants[0].TransponderId="";
        while(driverTarget.Entrants.Count<30)driverTarget.Entrants.Add(new SessionEntrant {DriverId=Guid.NewGuid().ToString(),DriverName="Capacity test"});
        if(dialog.DriverMoveError(driverSource,driverTarget,driver) is null)throw new InvalidOperationException("Driver drop into full race accepted.");
        while(driverTarget.Entrants.Count>1)driverTarget.Entrants.RemoveAt(driverTarget.Entrants.Count-1);
        if(driverSource.Entrants.Count!=1)throw new InvalidOperationException("Rejected driver drops changed source race.");
        if(!dialog.MoveLineupDriver(driverSource,driverTarget,driver) || driverSource.Entrants.Count!=0 || driverTarget.Entrants.Count!=2 || driverTarget.Entrants.Last().CarNumber!=2)throw new InvalidOperationException("Driver drop did not move and renumber driver.");
        dialog.HeatGrid.SelectedItem=driverTarget;dialog.EntrantGrid.SelectedItem=driver;dialog.TargetHeatCombo.SelectedItem=driverSource;
        dialog.MoveDriver_Click(dialog,new RoutedEventArgs());
        if(driverSource.Entrants.Count!=1 || driverTarget.Entrants.Count!=1 || driver.CarNumber!=1)throw new InvalidOperationException("Move driver button no longer works alongside drag.");
        if(System.Text.Json.JsonSerializer.Serialize(ev)!=originalEvent)throw new InvalidOperationException("Driver drop changed saved event before Save.");
        var firstEditedId=driverSource.SourceSessionId;
        driverSource.Entrants[0].DriverName="First draft edit";
        var secondEditedId=ev.Sessions.First(s=>s.Round==2 && s.ClassId==classes[0].Id).Id;
        dialog.OpenSavedLineup(secondEditedId);
        if(dialog.HeatPlans.Single().SourceSessionId!=secondEditedId)throw new InvalidOperationException("A pending edit blocked switching to another round/class.");
        dialog.HeatPlans[0].Entrants[0].DriverName="Second draft edit";
        dialog.SavedRoundFilter.SelectedItem=((IEnumerable<SavedRoundChoice>)dialog.SavedRoundFilter.ItemsSource).Single(r=>r.Round==1);
        if(!dialog.SaveButton.IsEnabled || dialog._stagedLineups.Count!=2)throw new InvalidOperationException("A round filter discarded pending changes or disabled Save.");
        dialog.OpenSavedLineup(firstEditedId);
        if(dialog.HeatPlans.Single(h=>h.SourceSessionId==firstEditedId).Entrants[0].DriverName!="First draft edit")throw new InvalidOperationException("Reopening a scope did not restore its draft.");
        Stage("SAVE-BATCH");
        dialog.PrepareSaveBatch();
        if(dialog.OrderOnlySave || !dialog.BuiltSessions.Any(s=>s.Id==firstEditedId && s.Entrants[0].DriverName=="First draft edit") ||
            !dialog.BuiltSessions.Any(s=>s.Id==secondEditedId && s.Entrants[0].DriverName=="Second draft edit"))throw new InvalidOperationException("One Save did not include both edited scopes.");
        if(System.Text.Json.JsonSerializer.Serialize(ev)!=originalEvent)throw new InvalidOperationException("Staging scopes changed the saved event before Save.");
        Stage("CLOSE-SAVED");
        dialog._stagedLineups.Clear();dialog._lineupSnapshot=null;
        dialog.SuppressAutomatedPreviewPrompts = true;
        dialog.Close();
        System.IO.File.WriteAllText(System.IO.Path.Combine(output,"Lineup-Draft-Checks.txt"),"PASS: switch class/round/filter without saving, restore prior edits, collect both scopes in one save and preserve the original event before save.");
        var combinedEvent=CombinedRaces.Clone(ev);
        foreach(var saved in combinedEvent.Sessions)saved.ProgressStatus=EventSessionStatus.Planned;
        Stage("CONSTRUCT-COMBINED");
        var combinedDialog=new RoundMainBuilderDialog(combinedEvent,classes,[]);combinedDialog.Show();combinedDialog.UpdateLayout();
        var members=combinedEvent.Sessions.Where(s=>s.Round==2).ToList();
        var beforeCombine=System.Text.Json.JsonSerializer.Serialize(combinedEvent);
        var selectionRows=combinedDialog.HeatGrid.Items.Cast<HeatPlan>().Where(h=>h.Round==2).ToList();
        // Test selection-mode transitions starting with a selected normal row.
        combinedDialog.HeatGrid.SelectedItem=selectionRows[0];
        if(combinedDialog.HeatGrid.SelectionMode!=DataGridSelectionMode.Single ||
           combinedDialog.HeatGrid.SelectedItems.Count!=1)
            throw new InvalidOperationException("Normal race selection must select exactly one row.");
        combinedDialog.BeginCombineSelection();
        if(combinedDialog.HeatGrid.SelectionMode!=DataGridSelectionMode.Extended ||
           combinedDialog.HeatGrid.SelectedItems.Count!=0)
            throw new InvalidOperationException("Shift must enter extended mode and clear the normal selection.");
        // The normal selection above recreates the view; deliberately pass
        // the old references to verify stable identity resolution.
        foreach(var row in selectionRows)combinedDialog.ToggleCombineRace(row);
        var expectedIds=selectionRows.Select(h=>h.SourceSessionId).ToHashSet();
        var actualIds=combinedDialog.HeatGrid.SelectedItems.OfType<HeatPlan>().Select(h=>h.SourceSessionId).ToHashSet();
        if(combinedDialog.HeatGrid.SelectedItems.Count!=2 || !actualIds.SetEquals(expectedIds) ||
           !combinedDialog._combineSelection.SetEquals(expectedIds) || combinedDialog.HeatGrid.Cursor!=Cursors.Hand)
            throw new InvalidOperationException($"Shift selection did not retain both races: grid={combinedDialog.HeatGrid.SelectedItems.Count}, ids={combinedDialog._combineSelection.Count}, cursor={combinedDialog.HeatGrid.Cursor}, mode={combinedDialog.HeatGrid.SelectionMode}.");
        combinedDialog.ToggleCombineRace(selectionRows[0]);
        if(combinedDialog.HeatGrid.SelectedItems.Count!=1 || combinedDialog._combineSelection.Contains(selectionRows[0].SourceSessionId))
            throw new InvalidOperationException("Shift-click must toggle off the selected race.");
        combinedDialog.ToggleCombineRace(selectionRows[0]);
        if(combinedDialog.HeatGrid.SelectedItems.Count!=2)
            throw new InvalidOperationException("Shift-click must restore the toggled race.");
        combinedDialog.CancelCombineSelection();
        if(combinedDialog.HeatGrid.SelectedItems.Count!=0 || combinedDialog._combineSelection.Count!=0 || combinedDialog.HeatGrid.Cursor is not null)throw new InvalidOperationException("Shift selection did not restore its cursor/selection.");
        if(combinedDialog.HeatGrid.SelectionMode!=DataGridSelectionMode.Single)
            throw new InvalidOperationException("Releasing Shift must restore single selection.");
        combinedDialog.HeatGrid.SelectedItem=combinedDialog.HeatGrid.Items.Cast<HeatPlan>().First(h=>h.SourceSessionId==selectionRows[0].SourceSessionId);
        if(combinedDialog.HeatGrid.SelectedItems.Count!=1)
            throw new InvalidOperationException("Normal selection must work again after Shift.");
        combinedDialog.BeginCombineSelection();
        combinedDialog.CancelCombineSelection();
        combinedDialog.StageCombination(members);
        var combinedRows=combinedDialog.HeatGrid.Items.Cast<HeatPlan>().ToList();
        if(combinedRows.Count!=7 || combinedRows.Count(h=>h.IsCombinedHeader)!=1 || combinedRows.Count(h=>h.IsCombinedChild)!=2)throw new InvalidOperationException("Combined lineup does not contain one parent and two indented heats.");
        if(System.Text.Json.JsonSerializer.Serialize(combinedEvent)!=beforeCombine)throw new InvalidOperationException("Combined preview changed source event before Save.");
        var child=combinedRows.First(h=>h.IsCombinedChild);
        combinedDialog.HeatGrid.SelectedItem=child;
        if(combinedDialog.EntrantGrid.Items.Count!=1)throw new InvalidOperationException("Combined child does not show its own editable roster.");
        if(combinedDialog.HeatGrid.Items.Cast<HeatPlan>().Count(h=>h.IsCombinedChild)!=2)throw new InvalidOperationException("Selecting combined child hid its partner.");
        combinedDialog.UpdateLayout();
        MainWindow.CheckCompactRunRow(combinedDialog.HeatGrid,
            item => item is HeatPlan {IsCombinedHeader:true},
            item => item is HeatPlan {IsCombinedHeader:false,IsCombinedChild:false});
        var combinedBitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(combinedDialog.ActualWidth),(int)Math.Ceiling(combinedDialog.ActualHeight),96,96,System.Windows.Media.PixelFormats.Pbgra32);combinedBitmap.Render(combinedDialog);
        var combinedEncoder=new System.Windows.Media.Imaging.PngBitmapEncoder();combinedEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(combinedBitmap));
        using(var file=System.IO.File.Create(System.IO.Path.Combine(output,"Combined-Lineup.png")))combinedEncoder.Save(file);
        var scheduleFixture=CombinedRaces.Clone(combinedEvent);
        var scheduledMembers=scheduleFixture.Sessions.Where(s=>s.Round==2).ToList();
        for(var i=0;i<scheduledMembers.Count;i++)
        {
            scheduledMembers[i].CombinedRaceId="preview-combined";
            scheduledMembers[i].CombinedRaceOrder=i;
            scheduledMembers[i].ProgressStatus=EventSessionStatus.Loaded;
        }
        Stage("EVENT-RUNS-PREVIEW");
        MainWindow.ExportEventRunsPreview(output,scheduleFixture);
        Stage("SEPARATE-COMBINED");
        combinedDialog.SeparateCombined_Click(combinedDialog,new RoutedEventArgs());
        if(combinedDialog.HeatGrid.Items.Count!=6 || combinedDialog.HeatGrid.Items.Cast<HeatPlan>().Any(h=>h.IsCombinedHeader || h.IsCombinedChild))throw new InvalidOperationException("Separate did not restore independent race rows.");
        Stage("CLOSE-COMBINED");
        combinedDialog._pendingCombinedRaces.Clear();combinedDialog._lineupSnapshot=null;
        combinedDialog.SuppressAutomatedPreviewPrompts = true;
        combinedDialog.Close();
        System.IO.File.WriteAllText(System.IO.Path.Combine(output,"Combined-Lineup-Checks.txt"),"PASS: combined header, indented children, partner visible when selecting a child, individual roster, staged metadata, separation, no event mutation before Save.");
        System.IO.File.WriteAllText(System.IO.Path.Combine(output,"Driver-Drag-Checks.txt"),"PASS: shared button/drop movement, renumbering, cancelled/self/wrong-class/completed/full/duplicate driver/duplicate transponder drops leave lineups intact; saved event unchanged before Save.");
        System.IO.File.WriteAllText(System.IO.Path.Combine(output,"Race-Order-Checks.txt"),"PASS: drag stages order, saved event unchanged before Save, completed race protected, round headers present, specific round filter works.");
        System.IO.File.WriteAllText(System.IO.Path.Combine(output,"Unified-Lineup-Checks.txt"),"PASS: one visible race list; stable Q1 Heat labels; completed and unrun rosters display on first selection; completed edit/remove/add/reorder controls disabled; saved completed data unchanged.");
        Stage("EMPTY-CLASS-RACE");
        CheckEmptyClassRace(output, ev, classes);
        Stage("DRAFT-HEAT-DRAG");
        CheckDraftHeatReordering(output);
        Stage("CLASS-SEEDING");
        var seedClass = new ClassDefinition { Seeding = new SeedingSettings
            { Enabled = true, Metric = SeedMetric.AverageBest, AverageLaps = 4, Capacity = 7, Minutes = 4.5 } };
        var editor = new ClassEditorDialog(seedClass);
        if (editor.SeedingPanel.Content is not SeedingRoundOptions options || options.ReadSettings() != seedClass.Seeding)
            throw new InvalidOperationException("Class editor did not restore the saved seeding settings.");
        options.SeedEnabled.IsChecked = false;
        if (options.ReadSettings() != (seedClass.Seeding with { Enabled = false }) || !seedClass.Seeding.Enabled)
            throw new InvalidOperationException("Disabling seeding must preserve saved options and wait for Save.");
        editor.Close();
        Stage("CLASS-PRACTICE");
        CheckPracticeRound();
        Stage("ALL-CHECKS-PASSED");
        System.IO.File.WriteAllText(System.IO.Path.Combine(output,"Lineup-Overview-Checks.txt"),"PASS: all classes/rounds remain visible while selecting, editing, adding and removing a heat; source sessions unchanged before saving.");
    }

    private static void CheckPracticeRound()
    {
        var cls = new ClassDefinition { Name = "Practice", MaxRacersPerHeat = 1, RaceFormat = RaceFormat.Laps };
        var other = new ClassDefinition { Name = "Other" };
        var drivers = new[] { new DriverProfile { Name = "A" }, new DriverProfile { Name = "B" }, new DriverProfile { Name = "C" } };
        var ev = new RaceDayEventDefinition { ClassIds = [cls.Id, other.Id],
            DriverAssignments = drivers.Select((d,i) => new EventDriverAssignment
                { ClassId = i == 2 ? other.Id : cls.Id, DriverId = d.Id }).ToList() };
        var dialog = new RoundMainBuilderDialog(ev, [cls, other], drivers, createNew: true)
            { SuppressAutomatedPreviewPrompts = true, _loadingOptions = true };
        dialog._practice.Add(cls.Id, new PracticeSetup(8.5, new SeedingSettings { Metric = SeedMetric.Average5 }));
        dialog.ModeCombo.SelectedValue = BuildMode.Practice;
        dialog.ConfigureSortOptions(BuildMode.Practice);
        dialog.SortCombo.SelectedValue = QualificationOrder.Manual;
        dialog.RoundText.Text = "1";
        dialog._loadingOptions = false;
        dialog._browsingSavedLineups = false;
        dialog.GenerateFromRoster(true);
        dialog.PrepareSaveBatch();
        var practice = dialog.BuiltSessions.Single();
        if (practice.SessionType != SessionType.ClassPractice || practice.RoundLabel != "P1" ||
            practice.PracticeRanking?.Metric != SeedMetric.Average5 || practice.RaceMinutesOverride != 8.5 || practice.StartStyle != StartStyle.Tone ||
            practice.RaceFormat != RaceFormat.Timed || practice.Entrants.Count != 2 ||
            practice.Entrants.Any(e => e.DriverId == drivers[2].Id) || ev.Sessions.Count != 0)
            throw new InvalidOperationException("Practice must keep the whole selected class together with its own timer.");
        dialog._stagedLineups.Clear();
        dialog._practiceSources[cls.Id] = practice.Round;
        dialog._reviewedSeeds[cls.Id] = practice.Entrants.AsEnumerable().Reverse().ToList();
        dialog._roundOrders[cls.Id] = QualificationOrder.PracticeResults;
        dialog._generatedSeeds[cls.Id] = new SeedingSettings { Enabled = true, Capacity = 1 };
        foreach (var mode in new[] { BuildMode.Seeding, BuildMode.QualifyingRound })
        {
            dialog._loadingOptions = true;
            dialog.ModeCombo.SelectedValue = mode;
            dialog.ConfigureSortOptions(mode);
            dialog._loadingOptions = false;
            dialog.GenerateFromRoster(true);
            var generated = dialog.BuildCurrentLineup();
            if (generated.Count != 2 || generated.Any(s => s.ClassId != cls.Id || s.SessionType != Stage(mode) ||
                s.PracticeSourceRound != 1 || s.QualificationOrder != QualificationOrder.PracticeResults) ||
                generated.Last().Entrants.Single().DriverId != practice.Entrants.Last().DriverId)
                throw new InvalidOperationException("Practice order must set the fastest group last in both seeding and qualifying.");
        }
        dialog._browsingSavedLineups = true;
        dialog.Close();
    }

    private static void CheckDraftHeatReordering(string output)
    {
        var cls = new ClassDefinition { Name = "Draft Heat Order" };
        var ev = new RaceDayEventDefinition { Name = "Unsaved heat drag regression", ClassIds = [cls.Id] };
        var before = System.Text.Json.JsonSerializer.Serialize(ev);
        // Enter New Round mode directly: the normal empty-event constructor
        // queues the compact generator as a modal dialog on the dispatcher.
        // That modal must not be left unattended by this automation.
        var dialog = new RoundMainBuilderDialog(ev, [cls], [], createNew: true)
        {
            SuppressAutomatedPreviewPrompts = true
        };
        // Test the newly generated draft model without showing the window.
        // Calling Show() fires Loaded and may schedule an operator-only
        // generator modal, which blocks unattended Windows smoke tests.
        dialog._browsingSavedLineups = false;
        dialog.HeatPlans.Clear();
        var first = new HeatPlan { ClassId = cls.Id, ClassName = cls.Name,
            SessionType = SessionType.Qualifying, Round = 1, Order = 1 };
        var second = new HeatPlan { ClassId = cls.Id, ClassName = cls.Name,
            SessionType = SessionType.Qualifying, Round = 1, Order = 2 };
        dialog.HeatPlans.Add(first);
        dialog.HeatPlans.Add(second);
        dialog.ReorderNumbers();

        if (!CanReorderPreviewHeat(first, second))
            throw new InvalidOperationException("New unsaved qualifying heats were not draggable.");
        dialog.MovePreviewHeat(first, second, true);
        if (!ReferenceEquals(dialog.HeatPlans[0], second) ||
            !ReferenceEquals(dialog.HeatPlans[1], first) ||
            second.Order != 1 || first.Order != 2 ||
            !second.SessionDisplay.Contains("Heat 1/2") ||
            !first.SessionDisplay.Contains("Heat 2/2") ||
            !dialog.SaveButton.IsEnabled)
            throw new InvalidOperationException("Draft drag failed to reorder, renumber or mark changes for saving.");
        dialog.MovePreviewHeat(first, second, false);
        if (!ReferenceEquals(dialog.HeatPlans[0], first)) throw new InvalidOperationException("Draft drop-before did not match insertion marker.");
        if(!dialog.HeatPlans.Select(h=>h.RaceNumber).SequenceEqual(new[]{1,2}))throw new InvalidOperationException("Draft race numbers must follow manual order.");
        var anotherRound = new HeatPlan { ClassId = cls.Id, ClassName = cls.Name,
            SessionType = SessionType.Qualifying, Round = 2 };
        var locked = new HeatPlan { ClassId = cls.Id, ClassName = cls.Name,
            SessionType = SessionType.Qualifying, Round = 1, IsLocked = true };
        if (CanReorderPreviewHeat(first, anotherRound) || CanReorderPreviewHeat(first, locked))
            throw new InvalidOperationException("Draft drag incorrectly allowed a different round or completed heat.");
        if (System.Text.Json.JsonSerializer.Serialize(ev) != before)
            throw new InvalidOperationException("Dragging an unsaved heat changed the saved event before Save.");
        // Close the automation window without a modal unsaved-changes prompt:
        // the test intentionally staged a drag without saving it.
        dialog.HeatPlans.Clear();
        dialog._stagedLineups.Clear();
        dialog._pendingRaceOrder.Clear();
        dialog._browsingSavedLineups = true;
        dialog.Close();
        System.IO.File.WriteAllText(System.IO.Path.Combine(output, "Draft-Heat-Drag-Checks.txt"),
            "PASS: unsaved heat drag, live top-to-bottom numbering, Save enablement, locked/round restrictions and no saved-event mutation.");
    }

    private static void CheckEmptyClassRace(string output, RaceDayEventDefinition original, IReadOnlyList<ClassDefinition> classes)
    {
        var ev = CombinedRaces.Clone(original);
        var extra = new ClassDefinition { Name = "Reserved Class" };
        var available = classes.Append(extra).ToList();
        var q1 = new DashboardRoundChoice(SessionType.Qualifying, 1);
        var before = System.Text.Json.JsonSerializer.Serialize(ev);
        var dialog = new RoundMainBuilderDialog(ev, available, []);
        dialog.Show();
        dialog.UpdateLayout();
        dialog.ConfigureHeatContextMenu(null);
        if (dialog.AddClassRaceMenuItem.Visibility != Visibility.Visible || dialog.AddRowHeatMenuItem.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Blank lineup context menu did not offer a new class race.");
        dialog.ConfigureHeatContextMenu(dialog.HeatGrid.Items.Cast<HeatPlan>().First());
        if (dialog.AddClassRaceMenuItem.Visibility != Visibility.Collapsed || dialog.AddRowHeatMenuItem.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Race context menu showed the blank-area action.");
        if (!SavedRoundEditor.AvailablePlaceholderClasses(available, dialog.PreviewSessions, q1).SequenceEqual([extra]))
            throw new InvalidOperationException("The class picker offered an already scheduled class.");
        var race = dialog.StageClassRace(extra, q1);
        if (dialog.HeatGrid.SelectedItem is not HeatPlan picked || picked.SourceSessionId != race.Id || picked.RacerCount != 0 ||
            !dialog.RosterEditActions.IsEnabled || !dialog.SaveButton.IsEnabled || dialog.HeatGrid.Items.Count != ev.Sessions.Count + 1)
            throw new InvalidOperationException("New placeholder was not visible, selected and editable.");
        if (System.Text.Json.JsonSerializer.Serialize(ev) != before)
            throw new InvalidOperationException("A staged class race changed the saved event before Save.");
        dialog.PrepareSaveBatch();
        SavedRoundEditor.ReplaceScope(ev, ev.Sessions.Where(dialog.ReplacesLineup).ToList(), dialog.BuiltSessions);
        if (!ev.ClassIds.Contains(extra.Id) || ev.Sessions.Single(s => s.Id == race.Id).Entrants.Count != 0)
            throw new InvalidOperationException("Saving did not keep the empty race and its class.");
        dialog._stagedLineups.Clear();
        dialog._pendingRaceOrder.Clear();
        dialog._lineupSnapshot = null;
        dialog.SuppressAutomatedPreviewPrompts = true;
        dialog.Close();

        var reopened = new RoundMainBuilderDialog(ev, available, [], editSessionId: race.Id);
        reopened.Show();
        if (reopened.HeatGrid.SelectedItem is not HeatPlan plan || plan.SourceSessionId != race.Id || !reopened.RosterEditActions.IsEnabled)
            throw new InvalidOperationException("Reopening the empty race did not allow drivers to be added.");
        plan.Entrants.Add(new SessionEntrant { DriverId = "late-slot-driver", DriverName = "Late racer" });
        reopened.PrepareSaveBatch();
        SavedRoundEditor.ReplaceScope(ev, ev.Sessions.Where(reopened.ReplacesLineup).ToList(), reopened.BuiltSessions);
        if (ev.Sessions.Single(s => s.Id == race.Id).Entrants.Single().CarNumber != 1 ||
            !ev.DriverAssignments.Any(a => a.ClassId == extra.Id && a.DriverId == "late-slot-driver"))
            throw new InvalidOperationException("A driver added later did not stay in the reserved race.");
        reopened._stagedLineups.Clear();
        reopened._lineupSnapshot = null;
        reopened.SuppressAutomatedPreviewPrompts = true;
        reopened.Close();
        System.IO.File.WriteAllText(System.IO.Path.Combine(output, "Empty-Class-Race-Checks.txt"),
            "PASS: blank and race context menus, unavailable duplicate classes, staged empty race, class check-in on Save, reopening and adding a driver.");
    }

}
