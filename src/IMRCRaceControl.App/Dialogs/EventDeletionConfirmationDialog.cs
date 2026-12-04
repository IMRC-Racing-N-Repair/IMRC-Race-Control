using System.Windows;
using System.Windows.Controls;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Dialogs;

/// <summary>
/// Second confirmation for local event deletion. Nothing is changed by this
/// dialog; the caller still has to create and verify a backup before deleting.
/// </summary>
internal sealed class EventDeletionConfirmationDialog : Window
{
    internal string ConfirmationPhrase { get; }
    internal TextBox ConfirmationInput { get; }
    internal Button DeleteButton { get; }
    internal bool IsExactConfirmation => string.Equals(ConfirmationInput.Text, ConfirmationPhrase, StringComparison.Ordinal);

    internal EventDeletionConfirmationDialog(IReadOnlyList<RaceDayEventDefinition> events)
    {
        if (events.Count == 0) throw new ArgumentException("At least one event must be selected.", nameof(events));

        ConfirmationPhrase = events.Count == 1 ? "DELETE 1 EVENT" : $"DELETE {events.Count} EVENTS";
        Title = "Final confirmation — delete saved events";
        Width = 590;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "FINAL CONFIRMATION · STEP 2 OF 2", FontSize = 19, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock
        {
            Text = "You are about to permanently remove the following local event(s), including their race results and laps:",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 8)
        });
        var names = string.Join("\n", events.Select(ev => $"• {ev.EventDate:MM/dd/yyyy} — {ev.Name}"));
        panel.Children.Add(new ScrollViewer
        {
            MaxHeight = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = names, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) }
        });
        panel.Children.Add(new TextBlock
        {
            Text = "To authorize deletion, type the exact phrase below. A verified recovery backup is required before any event is removed.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 6)
        });
        panel.Children.Add(new TextBlock { Text = ConfirmationPhrase, FontWeight = FontWeights.Bold, FontSize = 16, Margin = new Thickness(0, 0, 0, 5) });
        ConfirmationInput = new TextBox { MinHeight = 30 };
        System.Windows.Automation.AutomationProperties.SetName(ConfirmationInput, "Type the deletion confirmation phrase");
        panel.Children.Add(ConfirmationInput);

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "CANCEL", IsCancel = true };
        DeleteButton = new Button { Content = "PERMANENTLY DELETE", IsEnabled = false, IsDefault = false };
        DeleteButton.SetResourceReference(Control.BackgroundProperty, "AccentDarkBrush");
        buttons.Children.Add(cancel);
        buttons.Children.Add(DeleteButton);
        panel.Children.Add(buttons);

        ConfirmationInput.TextChanged += (_, _) => DeleteButton.IsEnabled = IsExactConfirmation;
        // Do not set a default button; pressing Enter in the text box does not
        // authorize deletion. Require the enabled final action explicitly.
        DeleteButton.Click += (_, _) => { if (IsExactConfirmation) DialogResult = true; };
        Content = panel;
        Loaded += (_, _) => ConfirmationInput.Focus();
    }
}
