using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IMRCRaceControl.Dialogs;
using IMRCRaceControl.Localization;
using IMRCRaceControl.Services;

namespace IMRCRaceControl;

public partial class MainWindow
{
    // Instantiate the shipping settings XAML under every supported locale.
    // Test selected stable IDs separately from visible text and save no user data.
    internal static void CheckLocalizedSettingsPreview(string output)
    {
        var original = UiLanguage.CurrentCode;
        try
        {
            foreach (var language in UiLanguage.Options)
            {
                UiLanguage.SetLanguage(language.Code);
                var preferences=SettingsService.CreateDefaults();
                preferences.UiLanguageCode=language.Code;
                var dialog=new SettingsDialog(preferences) { ShowInTaskbar=false,Width=1120,Height=760 };
                try
                {
                    dialog.Show();
                    dialog.Dispatcher.Invoke(()=>{},DispatcherPriority.Loaded);
                    dialog.UpdateLayout();
                    var combo=(ComboBox)dialog.FindName("UiLanguageCombo");
                    if(combo.Items.Count!=UiLanguage.Options.Count || !Equals(combo.SelectedValue,language.Code))
                        throw new InvalidDataException("Language selection not initialized: "+language.Code);
                    if(dialog.Title!=UiLanguage.T("Race Control Settings"))
                        throw new InvalidDataException("Localized Settings title missing: "+language.Code);
                    var tabs=(TabControl)dialog.FindName("SettingsNavigationTabs");
                    if(!Equals(((TabItem)tabs.Items[0]).Header,"Application") ||
                       dialog.DashboardColumnOptions.Any(option=>!Models.DashboardColumnCatalog.OptionalColumns.Contains(option.Id)))
                        throw new InvalidDataException("Localization changed a stable UI identifier: "+language.Code);
                    var heading=((TabItem)tabs.Items[0]).Template.FindName("SettingsGroupLabel",(TabItem)tabs.Items[0]) as TextBlock;
                    if(heading?.Text!=UiLanguage.T("GENERAL"))
                        throw new InvalidDataException("Localized Settings navigation missing: "+language.Code);
                    // Confirm the new card actually fits and displays the language selection.
                    if(combo.ActualWidth<180 || !combo.IsVisible)
                        throw new InvalidDataException("Language dropdown not usable: "+language.Code);
                    if(language.Code is "cs" or "es" or "de")
                    {
                        var image=new RenderTargetBitmap((int)Math.Ceiling(dialog.ActualWidth),(int)Math.Ceiling(dialog.ActualHeight),96,96,PixelFormats.Pbgra32);
                        image.Render(dialog);
                        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
                        using var file=File.Create(Path.Combine(output,"Settings-Language-"+language.Code+".png"));png.Save(file);
                    }
                }
                finally { dialog.Close(); }
            }
            File.WriteAllText(Path.Combine(output,"Settings-Language-Checks.txt"),"PASS: 8 languages; localized Settings title and navigation, native language dropdown, stable column and tab IDs.");
        }
        finally { UiLanguage.SetLanguage(original); }
    }

    // Capture the actual shipping WPF Settings dialog, not an HTML approximation.
    private static void CheckSettingsLayoutPreview(string output)
    {
        // Exercise the real shipping custom-file dropdown without opening a
        // file picker or persisting any settings to the tester's user database.
        var testFolder = Path.Combine(Path.GetTempPath(), "imrc-tone-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testFolder);
        try
        {
            var sound = Path.Combine(testFolder, "My Race Start.wav");
            File.WriteAllBytes(sound, new byte[] { 1, 2, 3 });
            var customSettings = SettingsService.CreateDefaults();
            customSettings.StartToneFile = sound;
            customSettings.StartTone = Models.TonePattern.AirHorn;
            var customDialog = new SettingsDialog(customSettings) { ShowInTaskbar = false };
            try
            {
                var customTone = (ComboBox)customDialog.FindName("StartToneCombo");
                var selected = customTone.SelectedItem;
                var label = selected?.GetType().GetProperty("Label")?.GetValue(selected);
                if (!Equals(customTone.SelectedValue, "file:" + sound) || !Equals(label, "My Race Start.wav"))
                    throw new InvalidDataException("Saved custom audio must display its filename, not Air horn.");
                customTone.SelectedValue = "builtin:Silent";
                selected = customTone.SelectedItem;
                if (!Equals(selected?.GetType().GetProperty("FilePath")?.GetValue(selected), ""))
                    throw new InvalidDataException("Selecting Silent must remove the active custom-file assignment.");
                customTone.SelectedValue = "file:" + sound;
                if (!Equals(customTone.SelectedValue, "file:" + sound))
                    throw new InvalidDataException("A saved custom file must remain selectable.");
            }
            finally { customDialog.Close(); }
        }
        finally { Directory.Delete(testFolder, true); }

        var dialog = new SettingsDialog(SettingsService.CreateDefaults()) { ShowInTaskbar = false };
        try
        {
            dialog.Show();
            var toneCombo=(ComboBox)dialog.FindName("StartToneCombo");
            var speedCombo=(ComboBox)dialog.FindName("StartLengthCombo");
            if (!Equals(toneCombo.SelectedValue, "builtin:AirHorn") || !toneCombo.Items.Cast<object>().Any(item =>
                Equals(item.GetType().GetProperty("Id")?.GetValue(item), "select-file")) || speedCombo.Items.Count != 3)
                throw new InvalidDataException("Tone dropdown must contain built-ins and Select file; speed has three choices.");
            toneCombo.SelectedValue = "builtin:Silent";
            if (!Equals(toneCombo.SelectedValue, "builtin:Silent")) throw new InvalidDataException("Silent option missing.");
            toneCombo.SelectedValue = "builtin:AirHorn";
            var voiceCombo=(ComboBox)dialog.FindName("LapSpeechVoiceCombo");
            voiceCombo.SelectedValue="locale:en-GB";
            if(dialog.LapSpeechVoice!="locale:en-GB")throw new InvalidDataException("British announcer option missing.");
            voiceCombo.SelectedValue="locale:en-AU";
            if(dialog.LapSpeechVoice!="locale:en-AU")throw new InvalidDataException("Australian announcer option missing.");
            voiceCombo.SelectedValue="";
            var busy = (ComboBox)dialog.FindName("LapSpeechBusyCombo");
            var age = (Slider)dialog.FindName("LapSpeechAgeSlider");
            var pause = (Slider)dialog.FindName("LapSpeechPauseSlider");
            var agePanel = (StackPanel)dialog.FindName("LapSpeechAgePanel");
            if (busy.Items.Count != 5 || dialog.LapSpeechBusyMode != Models.LapSpeechBusyMode.LatestOnly ||
                pause.Minimum != 0 || pause.Maximum != 2 || dialog.LapSpeechPauseMilliseconds != 0 || !age.IsEnabled ||
                age.Minimum != .25 || age.Maximum != 10 || dialog.LapSpeechMaxAgeMilliseconds != 500)
                throw new InvalidDataException("Lap queue and pause controls have incorrect defaults.");
            pause.Value = 1.7; age.Value = 7.5;
            busy.SelectedValue = Models.LapSpeechBusyMode.KeepAll;
            if (dialog.LapSpeechBusyMode != Models.LapSpeechBusyMode.KeepAll || age.IsEnabled || agePanel.Opacity >= 1 ||
                dialog.LapSpeechPauseMilliseconds != 1700 || dialog.LapSpeechMaxAgeMilliseconds != 7500)
                throw new InvalidDataException("Keep All must disable the age limit without losing the saved value.");
            busy.SelectedValue = Models.LapSpeechBusyMode.SkipWhenBusy;
            if (age.IsEnabled) throw new InvalidDataException("No-waiting mode must disable age.");
            foreach (var finiteMode in new[] { Models.LapSpeechBusyMode.KeepTwo, Models.LapSpeechBusyMode.KeepThree, Models.LapSpeechBusyMode.LatestOnly })
            {
                busy.SelectedValue = finiteMode;
                if (!age.IsEnabled || age.Value != 7.5 || agePanel.Opacity != 1 || dialog.LapSpeechBusyMode != finiteMode)
                    throw new InvalidDataException("Selecting a finite waiting queue must restore the previous age setting.");
            }
            age.Value = .5; pause.Value = 0;
            if (((TextBox)dialog.FindName("PreLead")).Text != "30:00" ||
                ((TextBox)dialog.FindName("PreBetween")).Text != "03:00" ||
                ((TextBox)dialog.FindName("PreCount")).Text != "5" ||
                ((StackPanel)dialog.FindName("PreRows")).Children.Count != 5 ||
                ((CheckBox)dialog.FindName("PreAfter")).IsChecked != false ||
                ((CheckBox)dialog.FindName("PreStart")).IsChecked != false)
                throw new InvalidDataException("Pre-race calls or automatic start defaults are incorrect.");
            var delay = (TextBox)dialog.FindName("AutoAdvanceRaceSecondsText");
            var autoStart = (CheckBox)dialog.FindName("AutoStartNextRaceCheck");
            var announce = (CheckBox)dialog.FindName("BetweenRaceAnnouncementsCheck");
            var initial = (CheckBox)dialog.FindName("BetweenRaceAnnounceInitialCheck");
            var milestones = (TextBox)dialog.FindName("BetweenRaceMilestonesText");
            if (delay.Text != "2:00" || autoStart.IsChecked == true || announce.IsChecked != true ||
                initial.IsChecked != true || milestones.Text != "120, 60, 30, 15, 10, 5")
                throw new InvalidDataException("Between-race countdown or announcer controls are not initialized.");
            autoStart.IsChecked=true; announce.IsChecked=false; initial.IsChecked=false; milestones.Text="90,30,5";
            var finishNames = (CheckBox)dialog.FindName("AnnounceDriverFinishNamesCheck");
            var finishTone = (CheckBox)dialog.FindName("RaceDriverFinishCheck");
            if (finishNames.IsChecked != true || finishTone.IsChecked != true)
                throw new InvalidDataException("Finish name and tone defaults must be separately enabled.");
            finishNames.IsChecked = false;
            var edited = SettingsService.CreateDefaults();
            dialog.ApplyRaceAudio(edited);
            if (edited.AnnounceDriverFinishNames || !edited.RaceDriverFinishToneEnabled)
                throw new InvalidDataException("Finish name toggle must not change the tone.");
            finishNames.IsChecked = true;
            if(!edited.AutoStartNextRaceEnabled || edited.BetweenRaceAnnouncementsEnabled || edited.BetweenRaceAnnounceInitial ||
               !edited.BetweenRaceAnnouncementSeconds.SequenceEqual(new[]{90,30,5}))
                throw new InvalidDataException("Between-race controls do not save to settings.");
            autoStart.IsChecked=false; announce.IsChecked=true; initial.IsChecked=true; milestones.Text="120, 60, 30, 15, 10, 5";

            var tabs = (TabControl)dialog.FindName("SettingsNavigationTabs");
            var entries = tabs.Items.OfType<TabItem>().ToArray();
            var groups = new[] { "GENERAL", "RACE OPERATIONS", "DISPLAY & SOUND", "CONNECTIONS" };
            var headings = entries.Where(t => t.Tag is string).Select(t => (string)t.Tag).ToArray();
            if (!headings.SequenceEqual(groups))
                throw new InvalidDataException("Settings navigation is missing its four groups.");
            var expected = new Dictionary<string, int> { ["Application"] = 4, ["Race Director"] = 4, ["Race Info Display"] = 2, ["Practice"] = 4, ["Keybinds"] = 2 };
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
