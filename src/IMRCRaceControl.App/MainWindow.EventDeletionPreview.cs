using System.IO;
using IMRCRaceControl.Dialogs;
using IMRCRaceControl.Models;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private static void CheckEventDeletionConfirmationPreview(string output)
    {
        var events = new[]
        {
            new RaceDayEventDefinition { Name = "Sample event one", EventDate = new DateTime(2026, 11, 21) },
            new RaceDayEventDefinition { Name = "Sample event two", EventDate = new DateTime(2026, 11, 28) }
        };
        foreach (var count in new[] { 1, 2 })
        {
            var dialog = new EventDeletionConfirmationDialog(events.Take(count).ToArray());
            try
            {
                var expected = count == 1 ? "DELETE 1 EVENT" : "DELETE 2 EVENTS";
                if (dialog.ConfirmationPhrase != expected || dialog.DeleteButton.IsDefault ||
                    dialog.DeleteButton.IsEnabled || dialog.IsExactConfirmation)
                    throw new InvalidDataException("Deletion must start locked with the correct event-count phrase and no default action.");
                foreach (var incorrect in new[] { "DELETE", "delete", expected.ToLowerInvariant(), expected + " ", "DELETE 3 EVENTS", "" })
                {
                    dialog.ConfirmationInput.Text = incorrect;
                    if (dialog.DeleteButton.IsEnabled || dialog.IsExactConfirmation)
                        throw new InvalidDataException("Incorrect phrase must not unlock event deletion.");
                }
                dialog.ConfirmationInput.Text = expected;
                if (!dialog.DeleteButton.IsEnabled || !dialog.IsExactConfirmation)
                    throw new InvalidDataException("Exact confirmation phrase should unlock the final button.");
                dialog.ConfirmationInput.Text = "";
                if (dialog.DeleteButton.IsEnabled || dialog.IsExactConfirmation)
                    throw new InvalidDataException("Removing the phrase must relock event deletion.");
            }
            finally { dialog.Close(); }
        }
        File.WriteAllText(Path.Combine(output, "Event-Deletion-Confirmation-Checks.txt"),
            "PASS: single and multiple event confirmation, exact count phrase, disabled destructive action until confirmed, no default action, relocking on edits.");
    }
}
