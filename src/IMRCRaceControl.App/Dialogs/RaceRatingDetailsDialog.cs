using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Dialogs;

internal sealed class RaceRatingDetailsDialog : Window
{
    internal DataGrid RaceGrid { get; }
    internal RaceRatingDetailsDialog(RaceDayEventDefinition ev, EventSessionDefinition session,
        IReadOnlyList<RaceRatingDetailRow> rows, string selectedDriverId)
    {
        Title = "Race rating / safety breakdown";
        Width = Math.Min(1380, SystemParameters.WorkArea.Width * .96); Height = 530; MinWidth = 760; MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var panel = new DockPanel { Margin = new Thickness(16) };
        var heading = new StackPanel { Margin = new Thickness(0,0,0,12) };
        heading.Children.Add(new TextBlock { Text = $"{ev.EventDate:MM/dd/yyyy} • {ev.Name}", FontSize=12, FontWeight=FontWeights.SemiBold, TextWrapping=TextWrapping.Wrap });
        heading.Children.Add(new TextBlock { Text = $"{session.RoundLabel} • {session.DashboardDisplay}", FontSize=22, FontWeight=FontWeights.Bold, TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,3,0,6) });
        var rated = rows.Where(r => r.Rating is not null).ToList();
        heading.Children.Add(new TextBlock { Text = $"SOF: {(rated.FirstOrDefault()?.SofDisplay ?? "—")}   •   {rated.Count} rated drivers / {rows.Count} listed", FontSize=15,FontWeight=FontWeights.Bold });
        heading.Children.Add(new TextBlock { Text="Historical pre-race and post-race values, calculated from the retained mains. SOF is the average rating of the eligible starting field; SR excludes lap 1. Estimated incidents are not confirmed accidents. Unrated drivers have dashes, not invented ratings.", TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,5,0,0) });
        DockPanel.SetDock(heading,Dock.Top);panel.Children.Add(heading);
        var close=new Button { Content="CLOSE",HorizontalAlignment=HorizontalAlignment.Right,IsCancel=true,Margin=new Thickness(0,8,0,0) };
        DockPanel.SetDock(close,Dock.Bottom);panel.Children.Add(close);
        RaceGrid=new DataGrid { ItemsSource=rows,AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Single,FrozenColumnCount=3 };
        void Col(string title,string property,double width)
        {
            RaceGrid.Columns.Add(new DataGridTextColumn { Header=title, Binding=new Binding(property), Width=new DataGridLength(width) });
        }
        Col("POS","PositionDisplay",43);Col("CAR","CarNumber",43);Col("DRIVER","DriverName",145);
        Col("LAPS","Laps",45);Col("TIME","TotalTime",85);Col("STATUS","Status",80);
        Col("SOF","SofDisplay",65);Col("RATING IN","RatingBeforeDisplay",82);Col("RATING OUT","RatingAfterDisplay",87);Col("± RATING","RatingChange",70);
        Col("SR IN","SafetyBeforeDisplay",57);Col("SR OUT","SafetyAfterDisplay",62);Col("± SR","SafetyChange",58);
        Col("CONSIST.","ConsistencyDisplay",72);Col("SR LAPS","SafetyLapsDisplay",65);Col("EST. INCIDENTS","IncidentsDisplay",97);Col("SAFETY STATUS","SafetyStatus",160);Col("REVIEW NOTE","ReviewNote",175);
        RaceGrid.SelectedItem=rows.FirstOrDefault(r=>r.Rating?.DriverId==selectedDriverId);
        panel.Children.Add(RaceGrid);Content=panel;
    }
}
