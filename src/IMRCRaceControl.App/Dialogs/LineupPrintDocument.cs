using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using IMRCRaceControl.Core;

namespace IMRCRaceControl.Dialogs;
internal static class LineupPrintDocument
{
    public static FixedDocument Build(RaceReport report, double width, double height)
    {
        if (width < 480 || height < 400) throw new InvalidOperationException("Choose a larger paper size for race lineups.");
        var document = new FixedDocument();
        document.DocumentPaginator.PageSize = new Size(width,height);
        var contentWidth = width-56;
        double contentHeight = 0;
        var printedAt = DateTime.Now.ToString("g");
        StackPanel panel = new(); double used = 0; string currentRound = "";
        var rule = new SolidColorBrush(Color.FromRgb(185,190,197));
        TextBlock Text(string value, double size, bool bold = false, bool centered = false) => ReportTextStyling.Block(value,report,size,bold,centered);
        double Measure(FrameworkElement element) { element.Measure(new Size(contentWidth,double.PositiveInfinity)); return element.DesiredSize.Height; }
        void Add(FrameworkElement element) { used += Measure(element); panel.Children.Add(element); }
        void NewPage(string round)
        {
            currentRound=round;
            var page=new FixedPage { Width=width, Height=height, Background=Brushes.White };
            panel=new StackPanel { Width=contentWidth }; used=0;
            FixedPage.SetLeft(panel,28); FixedPage.SetTop(panel,24);page.Children.Add(panel);
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(180) }); header.ColumnDefinitions.Add(new ColumnDefinition());
            header.Children.Add(PrintBranding.Logo());
            var titles = new StackPanel { VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(12,0,0,8) };
            var eyebrow=Text("RACE LINEUP",9,true); eyebrow.TextAlignment=TextAlignment.Right; titles.Children.Add(eyebrow);
            var title=Text(round,24,true); title.TextAlignment=TextAlignment.Right; titles.Children.Add(title);
            Grid.SetColumn(titles,1); header.Children.Add(titles); Add(header);
            var subtitle=Text(report.Subtitle,10); subtitle.Margin=new Thickness(0,0,0,9); Add(subtitle);
            Add(new Border { Height=2, Background=Brushes.Black, Margin=new Thickness(0,0,0,3) });
            var footerRows=new StackPanel();
            var legend=Text("Best qual: overall position, best completed laps/time and qualifying round.   Rating/SR: driver performance / safety.   * Starting ratings.",8);
            legend.Margin=new Thickness(0,0,0,4);footerRows.Children.Add(legend);
            if(report.EventDetails is { } details)
            {
                var summaryGrid=new Grid();
                summaryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
                summaryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1,GridUnitType.Star) });
                var fields=new[] { ("Event:",details.EventName), ("Date:",details.EventDate),
                    ("Registered Drivers:",details.RegisteredDrivers.ToString()), ("Class Entries:",details.ClassEntries.ToString()) };
                for(var row=0;row<fields.Length;row++)
                {
                    summaryGrid.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
                    var label=Text(fields[row].Item1,10,true);label.Margin=new Thickness(0,1,9,1);
                    var value=Text(fields[row].Item2,10);value.Margin=new Thickness(0,1,0,1);
                    Grid.SetRow(label,row);Grid.SetRow(value,row);Grid.SetColumn(value,1);
                    summaryGrid.Children.Add(label);summaryGrid.Children.Add(value);
                }
                var summaryBox=new Border { Child=summaryGrid, Width=Math.Min(contentWidth,292),
                    HorizontalAlignment=HorizontalAlignment.Left, BorderBrush=rule, BorderThickness=new Thickness(1),
                    Background=Brushes.White, Padding=new Thickness(8,5,8,5), Margin=new Thickness(0,1,0,5) };
                // The dedicated box is independent of the legend and print metadata.
                footerRows.Children.Insert(0,summaryBox);
            }
            var footerLine=new Grid();
            footerLine.Children.Add(Text("Printed "+printedAt,8));
            var pageNumber=Text($"Page {document.Pages.Count+1}",8);pageNumber.HorizontalAlignment=HorizontalAlignment.Right;footerLine.Children.Add(pageNumber);
            footerRows.Children.Add(footerLine);
            var footer=new Border { Width=contentWidth,Child=footerRows,Padding=new Thickness(0,5,0,0),BorderBrush=rule,BorderThickness=new Thickness(0,1,0,0) };
            var footerHeight=Measure(footer);
            var footerTop=height-16-footerHeight;
            FixedPage.SetLeft(footer,28);FixedPage.SetTop(footer,footerTop);page.Children.Add(footer);
            // Reserve the actual wrapped footer height on every paper size.
            contentHeight=footerTop-24-8;
            document.Pages.Add(new PageContent { Child=page });
        }
        Border TableRow(string[] values,bool heading,bool alternate=false)
        {
            var grid=new Grid(); var weights=new[] {.42,1.65,1.2,1.95,1.1};
            for(var i=0;i<values.Length;i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(i<weights.Length ? weights[i] : 1,GridUnitType.Star) });
                var text=Text(values[i],heading ? 10 : 11.5,heading);
                text.Margin=new Thickness(6,5,6,5); text.VerticalAlignment=VerticalAlignment.Center;
                // Driver names remain left aligned; all other lineup headers
                // and values, including transponder, seeding and ratings, are centered.
                text.TextAlignment=i==1 ? TextAlignment.Left : TextAlignment.Center;
                Grid.SetColumn(text,i);grid.Children.Add(text);
            }
            return new Border { Child=grid, Background=heading ? Brushes.WhiteSmoke : alternate ? PrintBranding.Stripe("") : Brushes.White,
                BorderBrush=rule, BorderThickness=new Thickness(0,0,0,heading ? 1 : .5) };
        }
        FrameworkElement RaceTitle(ReportSection section,bool continued)
        {
            var grid=new Grid { Margin=new Thickness(0,12,0,6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });grid.ColumnDefinitions.Add(new ColumnDefinition());
            var badge=new StackPanel { Margin=new Thickness(6,3,6,3) };
            badge.Children.Add(Text("RACE",8,true,true));badge.Children.Add(Text(section.RaceNumber.ToString(),25,true,true));
            grid.Children.Add(new Border { Child=badge, Width=48, Background=PrintBranding.Color(section.ClassColor), CornerRadius=new CornerRadius(3), Margin=new Thickness(0,0,10,0) });
            var title=section.Title; var prefix=$"RACE #{section.RaceNumber} - ";if(title.StartsWith(prefix))title=title[prefix.Length..];
            var label=new StackPanel { VerticalAlignment=VerticalAlignment.Center };
            label.Children.Add(Text(title+(continued ? " (continued)" : ""),18,true));
            var detail=Text($"{section.Rows.Count} drivers • {section.RoundHeading}",9);detail.Margin=new Thickness(0,3,0,0);label.Children.Add(detail);
            Grid.SetColumn(label,1);grid.Children.Add(label);return grid;
        }
        foreach(var section in report.Sections)
        {
            if(document.Pages.Count==0 || currentRound!=section.RoundHeading)NewPage(section.RoundHeading);
            var title=RaceTitle(section,false);var columns=TableRow(section.Columns,true);
            var firstRow=section.Rows.Count>0 ? Measure(TableRow(section.Rows[0],false)) : 0;
            if(used+Measure(title)+Measure(columns)+firstRow>contentHeight)NewPage(section.RoundHeading);
            Add(title);Add(columns);var index=0;
            foreach(var values in section.Rows)
            {
                var row=TableRow(values,false,index++ % 2==1);
                if(used+Measure(row)>contentHeight) { NewPage(section.RoundHeading);Add(RaceTitle(section,true));Add(TableRow(section.Columns,true)); }
                if(used+Measure(row)>contentHeight)throw new InvalidOperationException("A lineup row is too tall for this paper size. Choose a larger page or shorten the driver name.");
                Add(row);
            }
        }
        return document;
    }
}
