using System.Text.Json;
using System.Windows;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;

namespace IMRCRaceControl;

public partial class MainWindow
{
    private void LoadStreamFields()
    {
        var saved = _settings.TrackStreams.GetValueOrDefault(_settings.Track.Id);
        StreamPage.Text = saved?.Page ?? "";
        StreamCurrent.Text = saved?.Current ?? "";
        StreamAnimation.IsChecked = saved?.Animation == true;
        StreamNotice.Text = saved == null ? "Existing website settings stay in use until you save." : "Saved for this track.";
    }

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
            var link = PublicStreamLink.Parse(Clipboard.GetText());
            if (link.Url.Length == 0) throw new ArgumentException("Copy a public video link first.");
            StreamCurrent.Text = link.Url;
            StreamAnimation.IsChecked = false;
            StreamNotice.Text = "Select Save video to apply this link.";
        }
        catch (ArgumentException ex) { StreamNotice.Text = ex.Message; }
        catch (Exception) { StreamNotice.Text = "Clipboard unavailable. Paste the public link into the field."; }
    }

    private void ClearStream_Click(object sender, RoutedEventArgs e)
    {
        StreamCurrent.Clear();
        StreamAnimation.IsChecked = false;
        StreamNotice.Text = "Select Save video to return to the Page or animation.";
    }

    private async void SaveStream_Click(object sender, RoutedEventArgs e)
    {
        var id = _settings.Track.Id;
        var saved = _settings.TrackStreams.GetValueOrDefault(id);
        SaveStreamButton.IsEnabled = false;
        try
        {
            var next = new PublicStreamSettings {
                Page = PublicStreamLink.Parse(StreamPage.Text,true).Url,
                Current = PublicStreamLink.Parse(StreamCurrent.Text).Url,
                Animation = StreamAnimation.IsChecked == true
            };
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
            StreamNotice.Text = "Saved for this track. The next enabled upload sends it. Website overrides take priority.";
        }
        catch (ArgumentException ex) { StreamNotice.Text = ex.Message; }
        catch (Exception) { StreamNotice.Text = "Could not save video settings. Try again."; }
        finally { SaveStreamButton.IsEnabled = true; }
    }
}
