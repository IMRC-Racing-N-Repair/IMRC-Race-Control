using System.Windows;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Dialogs;

public partial class SettingsDialog
{
    private readonly AppSettings _extraTones = new();
    private void InitializeExtraTones(AppSettings s, List<Choice<TonePattern>> tones, List<Choice<ToneLength>> lengths)
    {
        InitializeTonePicker(FirstCrossingToneCombo, tones, "firstcrossing", s.FirstCrossingTone, s.FirstCrossingToneFile, TonePattern.DoublePulse);
        SetupCombo(FirstCrossingLengthCombo, lengths, s.FirstCrossingToneLength);
        InitializeTonePicker(DriverFinishToneCombo, tones, "driverfinish", s.DriverFinishTone, s.DriverFinishToneFile, TonePattern.DriverFinish);
        SetupCombo(DriverFinishLengthCombo, lengths, s.DriverFinishToneLength);
        InitializeTonePicker(HalfwayToneCombo, tones, "halfway", s.HalfwayTone, s.HalfwayToneFile, TonePattern.Halfway);
        SetupCombo(HalfwayLengthCombo, lengths, s.HalfwayToneLength);
    }
    private void SaveExtraTones(string[] paths)
    {
        _extraTones.FirstCrossingTone = SelectedTonePattern(FirstCrossingToneCombo, TonePattern.Silent);
        _extraTones.FirstCrossingToneLength = Selected(FirstCrossingLengthCombo, ToneLength.Normal);
        _extraTones.FirstCrossingToneFile = ImportIfSelected(paths[4], "firstcrossing");
        _extraTones.DriverFinishTone = SelectedTonePattern(DriverFinishToneCombo, TonePattern.Silent);
        _extraTones.DriverFinishToneLength = Selected(DriverFinishLengthCombo, ToneLength.Normal);
        _extraTones.DriverFinishToneFile = ImportIfSelected(paths[5], "driverfinish");
        _extraTones.HalfwayTone = SelectedTonePattern(HalfwayToneCombo, TonePattern.Silent);
        _extraTones.HalfwayToneLength = Selected(HalfwayLengthCombo, ToneLength.Normal);
        _extraTones.HalfwayToneFile = ImportIfSelected(paths[6], "halfway");
    }
    private void ApplyExtraTones(AppSettings s)
    {
        s.FirstCrossingTone = _extraTones.FirstCrossingTone;
        s.FirstCrossingToneLength = _extraTones.FirstCrossingToneLength;
        s.FirstCrossingToneFile = _extraTones.FirstCrossingToneFile;
        s.DriverFinishTone = _extraTones.DriverFinishTone;
        s.DriverFinishToneLength = _extraTones.DriverFinishToneLength;
        s.DriverFinishToneFile = _extraTones.DriverFinishToneFile;
        s.HalfwayTone = _extraTones.HalfwayTone;
        s.HalfwayToneLength = _extraTones.HalfwayToneLength;
        s.HalfwayToneFile = _extraTones.HalfwayToneFile;
    }
    private void TestFirstCrossingTone_Click(object sender, RoutedEventArgs e) =>
        PreviewTone(FirstCrossingToneCombo, FirstCrossingLengthCombo, TonePattern.DoublePulse, ToneLength.Normal);
    private void TestDriverFinishTone_Click(object sender, RoutedEventArgs e) =>
        PreviewTone(DriverFinishToneCombo, DriverFinishLengthCombo, TonePattern.DriverFinish, ToneLength.Normal);
    private void TestHalfwayTone_Click(object sender, RoutedEventArgs e) =>
        PreviewTone(HalfwayToneCombo, HalfwayLengthCombo, TonePattern.Halfway, ToneLength.Normal);
}
