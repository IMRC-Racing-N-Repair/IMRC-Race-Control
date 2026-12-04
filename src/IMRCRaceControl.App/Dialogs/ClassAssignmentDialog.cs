using System.Windows;
using System.Windows.Controls;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Dialogs;

internal sealed class ClassAssignmentDialog : Window
{
    internal ClassDefinition? SelectedClass { get; private set; }
    internal string Transponder { get; private set; } = "";
    internal int Seed { get; private set; }

    internal ClassAssignmentDialog(IEnumerable<ClassDefinition> classes, Func<ClassDefinition, string, bool> isDuplicate)
    {
        Title = "Add class assignment";
        Width = 420; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "CLASS", FontWeight = FontWeights.Bold });
        var choice = new ComboBox { ItemsSource = classes.OrderBy(c => c.Name).ToList(), DisplayMemberPath = "Name", Margin = new Thickness(0,3,0,10) };
        panel.Children.Add(choice);
        panel.Children.Add(new TextBlock { Text = "TRANSPONDER (optional)", FontWeight = FontWeights.Bold });
        var tx = new TextBox { Margin = new Thickness(0,3,0,10) };
        panel.Children.Add(tx);
        panel.Children.Add(new TextBlock { Text = "SEED (1 = highest, 0 = unranked)", FontWeight = FontWeights.Bold });
        var seed = new TextBox { Text = "0", Margin = new Thickness(0,3,0,8) };
        panel.Children.Add(seed);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,8) };
        panel.Children.Add(error);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var save = new Button { Content = "SAVE", IsDefault = true, Margin = new Thickness(0,0,8,0) };
        save.Click += (_, _) =>
        {
            if (choice.SelectedItem is not ClassDefinition cls) { error.Text = "Select a class."; return; }
            if (!int.TryParse(seed.Text, out var rank) || rank < 0) { error.Text = "Seed must be a nonnegative whole number."; return; }
            if (isDuplicate(cls, tx.Text.Trim())) { error.Text = "That class/transponder assignment already exists."; return; }
            SelectedClass = cls; Transponder = tx.Text.Trim(); Seed = rank; DialogResult = true;
        };
        actions.Children.Add(save);
        actions.Children.Add(new Button { Content = "CANCEL", IsCancel = true });
        panel.Children.Add(actions);
        Content = panel;
    }
}
