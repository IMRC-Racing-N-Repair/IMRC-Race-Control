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

    private void OpenFacebookProducer_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                StreamFieldGuide.For("facebook-video").OpenUrl) { UseShellExecute = true });
        }
        catch (Exception)
        {
            StreamNotice.Text = "Open https://www.facebook.com/live/producer/ in your browser.";
        }
    }

    private void StreamHelp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string topic }) return;
        var guide = StreamFieldGuide.For(topic);

        var dialog = new Window
        {
            Title = guide.Title, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 610, Height = 490, MinWidth = 440, MinHeight = 320, ShowInTaskbar = false
        };
        dialog.SetResourceReference(Window.BackgroundProperty, "PanelBrush");
        dialog.SetResourceReference(Window.ForegroundProperty, "TextBrush");

        var content = new System.Windows.Controls.DockPanel { Margin = new Thickness(20), LastChildFill = true };
        var actions = new System.Windows.Controls.WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        System.Windows.Controls.DockPanel.SetDock(actions, System.Windows.Controls.Dock.Bottom);
        content.Children.Add(actions);

        void OpenPage(string address)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true });
            }
            catch (Exception)
            {
                MessageBox.Show(dialog, "Could not open the browser. Copy this address into your browser:\n" + address,
                    "Open instructions", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        void AddLink(string caption, string address)
        {
            var button = new System.Windows.Controls.Button { Content = caption, Margin = new Thickness(0, 0, 8, 8) };
            button.Click += (_, _) => OpenPage(address);
            actions.Children.Add(button);
        }
        AddLink(guide.OpenLabel, guide.OpenUrl);
        AddLink("Official instructions", guide.HelpUrl);
        var close = new System.Windows.Controls.Button { Content = "Close", IsCancel = true, Margin = new Thickness(0, 0, 8, 8) };
        actions.Children.Add(close);

        var steps = new System.Windows.Controls.StackPanel();
        steps.Children.Add(new System.Windows.Controls.TextBlock {
            Text = guide.Title, FontSize = 20, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14)
        });
        steps.Children.Add(new System.Windows.Controls.TextBlock {
            Text = guide.Instructions, FontSize = 14, LineHeight = 21, TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new System.Windows.Controls.ScrollViewer {
            Content = steps, VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Disabled
        });
        dialog.Content = content;
        dialog.ShowDialog();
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
