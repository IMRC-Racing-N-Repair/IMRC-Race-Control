namespace IMRCRaceControl.Models;
public sealed record ClassPrintColor(string Name, string Hex);
public static class ClassPrintColors
{
    public static readonly ClassPrintColor[] Choices = [new("Blue", "#009FE3"), new("Green", "#24BD60"), new("Yellow", "#F2D000"), new("Orange", "#F58A1F"), new("Pink", "#ED54A4"), new("Purple", "#B078E8"), new("Aqua", "#00BFAE"), new("Gray", "#999FA6"), new("Red", "#EF5350"),
        new("Sky Blue", "#55C9FF"), new("Turquoise", "#36E1CD"), new("Mint", "#7DE6B2"),
        new("Lime", "#A9DB3E"), new("Chartreuse", "#D1EB47"), new("Gold", "#E9B840"),
        new("Amber", "#FFB000"), new("Peach", "#FFB58A"), new("Coral", "#FF846D"),
        new("Salmon", "#F891A0"), new("Rose", "#F277B5"), new("Magenta", "#F36BE4"),
        new("Lavender", "#C4A5FF"), new("Periwinkle", "#91A4FF"), new("Ice Blue", "#A1DAF7"),
        new("Steel Blue", "#7EACC8"), new("Sage", "#A4BC82"), new("Olive", "#B2B55B"),
        new("Tan", "#D4B892"), new("Copper", "#DF9A61"), new("Silver", "#C9D1D9")];
    private static readonly string[] Legacy = ["#BCD8F4", "#BDF1BB", "#FFF7A8", "#FFD2AD", "#F6C5D9", "#D9CEF5", "#BAEBE8", "#DCE1E6"];
    public static string Safe(string? hex)
    {
        var old = Array.FindIndex(Legacy, c => c.Equals(hex, StringComparison.OrdinalIgnoreCase));
        return old >= 0 ? Choices[old].Hex : Choices.FirstOrDefault(c => c.Hex.Equals(hex, StringComparison.OrdinalIgnoreCase))?.Hex ?? Choices[0].Hex;
    }
}
