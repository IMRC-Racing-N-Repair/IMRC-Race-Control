using System.Text.Json;
using System.Windows;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private string SelectedStreamPlatform => StreamPlatform.SelectedValue as string ?? "none";

    private void LoadStreamFields()
    {
        var saved = _settings.TrackStreams.GetValueOrDefault(_settings.Track.Id);
        var fields = PublicStreamLink.Restore(saved);
        StreamPage.Text = fields.Page;
        FacebookVideo.Text = fields.FacebookVideo;
        YouTubeChannel.Text = fields.YouTubeChannel;
        YouTubeVideo.Text = fields.YouTubeVideo;
        TwitchChannel.Text = fields.TwitchChannel;
        StreamPlatform.SelectedValue = fields.Platform;
        ShowStreamFields();
        StreamNotice.Text = saved == null ? "Existing website settings stay in use until you save." : "Saved for this track.";
    }

    private void StreamPlatform_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (StreamNotice == null) return;
        ShowStreamFields();
        StreamNotice.Text = "Choose Save video to apply the selected platform.";
    }

    private void ShowStreamFields()
    {
        var platform = SelectedStreamPlatform;
        FacebookFields.Visibility = platform == "facebook" ? Visibility.Visible : Visibility.Collapsed;
        YouTubeFields.Visibility = platform == "youtube" ? Visibility.Visible : Visibility.Collapsed;
        TwitchFields.Visibility = platform == "twitch" ? Visibility.Visible : Visibility.Collapsed;
        AnimationHelp.Visibility = platform == "none" ? Visibility.Visible : Visibility.Collapsed;
        StreamWarning.Visibility = PasteStreamButton.Visibility = ClearStreamButton.Visibility =
            platform == "none" ? Visibility.Collapsed : Visibility.Visible;
        PasteStreamButton.Content = platform == "twitch" ? "PASTE CHANNEL" : "PASTE VIDEO";
        ClearStreamButton.Content = platform == "twitch" ? "CLEAR CHANNEL" : "CLEAR VIDEO";
    }

    private System.Windows.Controls.TextBox CurrentStreamField => SelectedStreamPlatform switch
    {
        "facebook" => FacebookVideo,
        "youtube" => YouTubeVideo,
        "twitch" => TwitchChannel,
        _ => throw new InvalidOperationException("No stream selected.")
    };

    private JsonElement? StreamForTrack()
    {
        if (!_settings.TrackStreams.TryGetValue(_settings.Track.Id, out var saved)) return null;
        var page = saved.Current.Length == 0;
        var link = PublicStreamLink.Parse(saved.Animation ? "" : page ? saved.Page : saved.Current, page);
        return JsonSerializer.SerializeToElement(new { provider = link.Provider, url = link.Url });
    }

    private void PasteStream_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var link = PublicStreamLink.Field(SelectedStreamPlatform, Clipboard.GetText());
            if (link.Length == 0) throw new ArgumentException("Copy a public video link first.");
            CurrentStreamField.Text = link;
            StreamNotice.Text = "Select Save video to apply this link.";
        }
        catch (ArgumentException ex) { StreamNotice.Text = ex.Message; }
        catch (Exception) { StreamNotice.Text = "Clipboard unavailable. Paste the public link into the field."; }
    }

    private void ClearStream_Click(object sender, RoutedEventArgs e)
    {
        CurrentStreamField.Clear();
        StreamNotice.Text = "Save to use the permanent link, or select Animation only and save.";
    }

    private async void SaveStream_Click(object sender, RoutedEventArgs e)
    {
        var id = _settings.Track.Id;
        var saved = _settings.TrackStreams.GetValueOrDefault(id);
        SaveStreamButton.IsEnabled = false;
        try
        {
            var platform = SelectedStreamPlatform;
            var permanent = platform switch {
                "facebook" => StreamPage.Text, "youtube" => YouTubeChannel.Text,
                "twitch" => TwitchChannel.Text, _ => ""
            };
            var video = platform is "facebook" or "youtube" ? CurrentStreamField.Text : "";
            var next = PublicStreamLink.Select(PublicStreamLink.Restore(saved), platform, permanent, video);
            _settings.TrackStreams[id] = next;
            try { await CaptureAndSaveSettingsAsync(reportFailureToCaller:true); }
            catch
            {
                if (saved == null) _settings.TrackStreams.Remove(id);
                else _settings.TrackStreams[id] = saved;
                throw;
            }
            if (id != _settings.Track.Id) return;
            LoadStreamFields();
            _onlineSchedule.RequestSnapshot();
            StreamNotice.Text = !_settings.OnlinePublishing.Enabled
                ? "Saved locally. Resume publishing under Website Connection to update IMRC Live."
                : "Saved for the next upload. In IMRC Live administration, use Follow Race Control to see this selection.";
        }
        catch (ArgumentException ex) { StreamNotice.Text = ex.Message; }
        catch (Exception) { StreamNotice.Text = "Could not save video settings. Try again."; }
        finally { SaveStreamButton.IsEnabled = true; }
    }
}
