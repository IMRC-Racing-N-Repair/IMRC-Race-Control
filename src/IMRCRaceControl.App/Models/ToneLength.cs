namespace IMRCRaceControl.Models;

public enum ToneLength
{
    Short,
    Normal,
    Long
}

public static class ToneLengthExtensions
{
    public static string ToDisplay(this ToneLength length) => length switch
    {
        ToneLength.Short => "Short (fast)",
        ToneLength.Long => "Long (slow)",
        _ => "Normal"
    };

    public static double PlaybackSpeed(this ToneLength length) => length switch
    {
        ToneLength.Short => 1.5,
        ToneLength.Long => 0.75,
        _ => 1.0
    };
}
