using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using IMRCRaceControl.Localization;
using IMRCRaceControl.Models;
using IMRCRaceControl.Services;

namespace IMRCRaceControl.Dialogs;

public partial class SettingsDialog
{
    private sealed record ToneChoice(string Id, string Label, TonePattern Pattern, string FilePath = "", bool Browse = false);
    private static string BuiltInToneId(TonePattern pattern) => "builtin:" + pattern;
    private static string CustomToneId(string path) => "file:" + path;
    private const string BrowseToneId = "select-file";

    private void InitializeTonePicker(ComboBox combo, IReadOnlyList<Choice<TonePattern>> builtIns,
        string cue, TonePattern savedPattern, string? savedFile, TonePattern customFallback)
    {
        var fallback = savedPattern == TonePattern.Silent ? customFallback : savedPattern;
        var rememberedFile = savedFile ?? "";
        var changing = false;
        string selectedId = savedPattern != TonePattern.Silent && !string.IsNullOrWhiteSpace(savedFile)
            ? CustomToneId(savedFile) : BuiltInToneId(savedPattern);

        void Refresh(string id)
        {
            var paths = CustomSoundStore.ListCueSounds(ApplicationDataPaths.SoundsDirectory, cue).ToList();
            if (!string.IsNullOrWhiteSpace(rememberedFile) && !paths.Contains(rememberedFile, StringComparer.OrdinalIgnoreCase))
                paths.Add(rememberedFile);
            var choices = builtIns.Select(b => new ToneChoice(BuiltInToneId(b.Value), UiLanguage.T(b.Label), b.Value)).ToList();
            var custom = paths.Select(path => new
            {
                Path = path, Name = CustomSoundStore.DisplayName(path, ApplicationDataPaths.SoundsDirectory, cue)
            }).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var group in custom.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                var version = 0;
                foreach (var file in group)
                {
                    version++;
                    var label = group.Count() == 1 ? file.Name : $"{file.Name} ({version})";
                    choices.Add(new ToneChoice(CustomToneId(file.Path), label, fallback, file.Path));
                }
            }
            choices.Add(new ToneChoice(BrowseToneId, UiLanguage.T("Select file…"), fallback, Browse: true));
            combo.ItemsSource = choices;
            combo.DisplayMemberPath = nameof(ToneChoice.Label);
            combo.SelectedValuePath = nameof(ToneChoice.Id);
            combo.SelectedValue = id;
            if (combo.SelectedItem is not ToneChoice) combo.SelectedValue = BuiltInToneId(savedPattern);
        }

        Refresh(selectedId);
        combo.SelectionChanged += (_, _) =>
        {
            if (changing || combo.SelectedItem is not ToneChoice choice) return;
            if (!choice.Browse)
            {
                selectedId = choice.Id;
                return;
            }

            changing = true;
            try
            {
                combo.IsDropDownOpen = false;
                var dialog = new OpenFileDialog
                {
                    Title = UiLanguage.T("Select file…"),
                    Filter = "Supported audio (*.wav;*.mp3;*.wma)|*.wav;*.mp3;*.wma|WAV (*.wav)|*.wav|MP3 (*.mp3)|*.mp3|WMA (*.wma)|*.wma",
                    CheckFileExists = true,
                    Multiselect = false
                };
                var previous = combo.Items.OfType<ToneChoice>().FirstOrDefault(item => item.Id == selectedId);
                if (previous is not null && File.Exists(previous.FilePath))
                    dialog.InitialDirectory = Path.GetDirectoryName(previous.FilePath);
                else if (Directory.Exists(ApplicationDataPaths.SoundsDirectory))
                    dialog.InitialDirectory = ApplicationDataPaths.SoundsDirectory;
                if (dialog.ShowDialog(this) == true)
                {
                    var copied = ToneService.ImportCustomTone(dialog.FileName, cue);
                    rememberedFile = copied;
                    selectedId = CustomToneId(copied);
                }
                Refresh(selectedId);
            }
            catch (Exception ex)
            {
                combo.SelectedValue = selectedId;
                MessageBox.Show(this, $"Could not copy the selected sound. The previous selection was not changed.\n\n{ex.Message}",
                    "Custom audio", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally { changing = false; }
        };
    }

    private static TonePattern SelectedTonePattern(ComboBox combo, TonePattern fallback) =>
        combo.SelectedItem is ToneChoice { Browse: false } choice ? choice.Pattern : fallback;
    private static string SelectedToneFile(ComboBox combo) =>
        combo.SelectedItem is ToneChoice { Browse: false } choice ? choice.FilePath : string.Empty;

    private void PreviewTone(ComboBox tone, ComboBox speed, TonePattern fallback, ToneLength fallbackSpeed) =>
        _toneService.Play(SelectedTonePattern(tone, fallback), Selected(speed, fallbackSpeed), SelectedToneFile(tone));
}
