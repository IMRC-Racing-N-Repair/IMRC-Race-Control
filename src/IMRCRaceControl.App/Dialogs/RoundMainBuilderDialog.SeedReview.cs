using System.Windows;
using System.Windows.Controls;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Dialogs;

public partial class RoundMainBuilderDialog
{
    private readonly Dictionary<string,List<SessionEntrant>> _reviewedSeeds = new();

    private void Reseed_Click(object sender, RoutedEventArgs args)
    {
        if (HasLockedPlans || HeatGrid.SelectedItem is not HeatPlan { SessionType: SessionType.Qualifying, Round: 1 } selected) return;
        var cls = _classes.First(c => c.Id == selected.ClassId);
        var heats = HeatPlans.Where(h => h.ClassId == cls.Id && h.SessionType == SessionType.Qualifying && h.Round == 1)
            .OrderByDescending(h => h.Order).ToList();
        if (heats.Any(h => h.IsCombinedChild || GroupFor(h.SourceSessionId).Length > 0))
        {
            MessageBox.Show(this,"Separate combined Q1 heats before applying new seeds.");
            return;
        }
        // Keep the existing roster, transponders, heat sizes and schedule slots.
        var roster = heats.SelectMany(h => h.Entrants).Select(CloneEntrant).ToList();
        if (roster.Count == 0) return;
        _reviewedSeeds.Remove(cls.Id);
        if (!ReviewSeeds(this,cls,roster)) return;
        var seeded = _reviewedSeeds.TryGetValue(cls.Id,out var order);
        var drivers = new Queue<SessionEntrant>(order ?? roster.OrderBy(_ => Random.Shared.Next()).ToList());
        foreach (var heat in heats)
        {
            heat.PracticeSourceRound = null;
            heat.QualificationOrder = seeded ? QualificationOrder.SeedingResults : QualificationOrder.Random;
            int size = heat.Entrants.Count;
            heat.Entrants.Clear();
            for (var i = 0; i < size; i++)
            {
                var driver = drivers.Dequeue();
                if (!seeded) driver.SeedingPosition = null;
                heat.Entrants.Add(driver);
            }
            Renumber(heat.Entrants);
        }
        UpdateSelectedLineup();
        SaveButton.IsEnabled = HasPendingEdits;
        BuilderStatusText.Text = $"Review {cls.Name} Q1 and save changes to keep the new lineup.";
    }

    private bool ReviewSeeds(Window owner, ClassDefinition cls, List<SessionEntrant>? existing = null, SeedingSettings? ranking = null,
        EventSessionDefinition? practice = null, string target = "Q1")
    {
        var sessions = PreviewSessions.Where(s => s.ClassId == cls.Id && s.SessionType == SessionType.Seeding).ToList();
        var rules = practice?.PracticeRanking ?? ranking ?? SeedingResults.RulesFor(sessions, cls);
        var scores = practice == null ? SeedingResults.Rank(sessions, cls.Id, rules) : SeedingResults.RankPractice(practice);
        var drivers = existing ?? BuildEntrants(cls.Id);
        if (!scores.Any(s => drivers.Any(d => d.DriverId == s.DriverId)))
        {
            MessageBox.Show(owner, $"No driver in {cls.Name} has a completed score for {rules.RankingLabel()}. Choose another sort or finish seeding first.");
            return false;
        }
        var roster = SeedingResults.Order(drivers,scores);
        if (roster.Count == 0) return true;
        var window = new Window { Owner = owner, Title = $"{target} starting order • {cls.Name}", Width = 680, Height = 550,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new DockPanel { Margin = new Thickness(18) };
        window.Content = panel;
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,12),
            Text = $"{cls.Name} • {rules.RankingLabel()} • " +
                (practice != null ? $"Practice {practice.RoundLabel}\n" :
                    $"best {rules.CountBest} of {rules.Rounds}\n{sessions.Count(s => s.ProgressStatus == EventSessionStatus.Completed)} of {sessions.Count} scheduled heats completed. ") +
                "Drivers without a score start below ranked drivers.\n" +
                $"Move drivers to change {target} only. Recorded scores and manual seeds stay unchanged." };
        DockPanel.SetDock(info,Dock.Top);
        panel.Children.Add(info);
        var actions = new WrapPanel { Margin = new Thickness(0,12,0,0) };
        DockPanel.SetDock(actions,Dock.Bottom);
        panel.Children.Add(actions);
        var list = new ListBox();
        panel.Children.Add(list);
        void ShowOrder(int index)
        {
            list.ItemsSource = roster.Select((e,i) =>
            {
                var score = scores.FirstOrDefault(s => s.DriverId == e.DriverId);
                return $"{i+1,2}.   {e.DisplayName}     •     " + (score == null ? "No score" : $"{score.Display}   ({score.Rounds})");
            }).ToList();
            list.SelectedIndex = index;
            if (index >= 0) list.ScrollIntoView(list.SelectedItem);
        }
        void Move(int delta)
        {
            int i = list.SelectedIndex, j = i + delta;
            if (i < 0 || j < 0 || j >= roster.Count) return;
            (roster[i],roster[j]) = (roster[j],roster[i]);
            ShowOrder(j);
        }
        void Add(string label,Action action)
        {
            var button = new Button { Content = label, Margin = new Thickness(0,0,6,0), Padding = new Thickness(11,8,11,8) };
            button.Click += (_,_) => action();
            actions.Children.Add(button);
        }
        Add("UP", () => Move(-1));
        Add("DOWN", () => Move(1));
        Add("RESET", () => { roster = SeedingResults.Order(roster,scores); ShowOrder(0); });
        Add("CANCEL", () => window.DialogResult = false);
        Add("USE RANDOM", () => window.DialogResult = true);
        Add("USE ORDER", () =>
        {
            for (int i = 0; i < roster.Count; i++) roster[i].SeedingPosition = i + 1;
            _reviewedSeeds[cls.Id] = roster;
            window.DialogResult = true;
        });
        ShowOrder(0);
        return window.ShowDialog() == true;
    }
}
