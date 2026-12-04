using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IMRCRaceControl.Dialogs;
using IMRCRaceControl.Services;

namespace IMRCRaceControl;

public partial class MainWindow
{
    // Capture the actual shipping WPF Settings dialog, not an HTML approximation.
    private static void CheckSettingsLayoutPreview(string output)
    {
        var dialog = new SettingsDialog(SettingsService.CreateDefaults()) { ShowInTaskbar = false };
        try
        {
            dialog.Show();
            var voiceCombo=(ComboBox)dialog.FindName("LapSpeechVoiceCombo");
            voiceCombo.SelectedValue="locale:en-GB";
            if(dialog.LapSpeechVoice!="locale:en-GB")throw new InvalidDataException("British announcer option missing.");
            voiceCombo.SelectedValue="locale:en-AU";
            if(dialog.LapSpeechVoice!="locale:en-AU")throw new InvalidDataException("Australian announcer option missing.");
            voiceCombo.SelectedValue="";
            var tabs = (TabControl)dialog.FindName("SettingsNavigationTabs");
            var entries = tabs.Items.OfType<TabItem>().ToArray();
            var groups = new[] { "GENERAL", "RACE OPERATIONS", "DISPLAY & SOUND", "CONNECTIONS" };
            var headings = entries.Where(t => t.Tag is string).Select(t => (string)t.Tag).ToArray();
            if (!headings.SequenceEqual(groups))
                throw new InvalidDataException("Settings navigation is missing its four groups.");
            var expected = new Dictionary<string, int> { ["Application"] = 3, ["Race Director"] = 3, ["Race Info Display"] = 2, ["Practice"] = 4, ["Keybinds"] = 2 };
            foreach (var size in new[] { (Width: 1120d, Height: 760d), (Width: 980d, Height: 620d) })
            {
                dialog.Width = size.Width;
                dialog.Height = size.Height;
                foreach (var tab in entries)
                {
                    tabs.SelectedItem = tab;
                    dialog.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    dialog.UpdateLayout();
                    var label = (TextBlock)tab.Template.FindName("SettingsGroupLabel", tab);
                    var selected = (TextBlock)tab.Template.FindName("NavChevron", tab);
                    if (tab.ActualWidth < 190 || selected.Visibility != Visibility.Visible ||
                        (tab.Tag is string group && (label.Visibility != Visibility.Visible || label.Text != group)))
                        throw new InvalidDataException("Settings navigation is clipped or lacks the selected/group indicator.");
                    var content = (ContentPresenter)tabs.Template.FindName("PART_SelectedContentHost", tabs);
                    if (content.ActualWidth < 620 || content.ActualHeight < 350)
                        throw new InvalidDataException("Settings content space is too small.");
                    if (expected.TryGetValue((string)tab.Header, out var count))
                    {
                        var cards = Descendants(content).OfType<HeaderedContentControl>()
                            .Where(card => card.Style == dialog.FindResource("SettingsCardStyle")).ToArray();
                        if (cards.Length != count || cards.Any(card => card.ActualWidth <= 450))
                            throw new InvalidDataException($"Settings {tab.Header} is missing its compact cards.");
                    }
                    if (size.Width == 1120 || Equals(tab.Header, "Practice") || Equals(tab.Header, "Race Director"))
                    {
                        var image = new RenderTargetBitmap((int)Math.Ceiling(dialog.ActualWidth), (int)Math.Ceiling(dialog.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                        image.Render(dialog);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(image));
                        using var file = File.Create(Path.Combine(output, $"Settings-{((string)tab.Header).Replace(" ", "-")}-{size.Width:0}.png"));
                        encoder.Save(file);
                    }
                }
            }
            File.WriteAllText(Path.Combine(output, "Settings-Layout-Checks.txt"),
                "PASS: shipping WPF Settings dialog has grouped navigation, selected state, compact cards, and usable content at both supported window sizes.");
        }
        finally { dialog.Close(); }

        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var item in Descendants(child)) yield return item;
            }
        }
    }
}
