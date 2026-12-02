using IMRCRaceControl.Core;
namespace IMRCRaceControl;
public partial class MainWindow
{
    internal NextRacePreview? GetNextRacePreview() =>
        _practiceActive || _activeEvent?.Status != Models.EventStatus.Active
            ? null
            : NextRacePreview.Build(GetQueueSessions(), _loadedSession?.Id);

    private void RefreshCompactNextRaceLabel()
    {
        var text = GetNextRacePreview()?.CompactHeading ?? "";
        QueueCompactNextText.Text = text;
        QueueCompactNextText.Visibility = text.Length == 0 ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    }
}
