namespace IMRCRaceControl.Models;

public sealed record AnnouncerVoice(string Name, string Culture, string Gender);
public sealed record AnnouncerVoiceChoice(string Value, string Label);

/// <summary>Stable accent preferences and installed voice names, independent of the audio engine.</summary>
public static class AnnouncerVoiceCatalog
{
    public static readonly (string Culture, string Label)[] Regions =
    [
        ("en-US", "American English"), ("en-GB", "British English"),
        ("en-AU", "Australian English"), ("en-CA", "Canadian English"),
        ("en-IE", "Irish English"), ("en-NZ", "New Zealand English"),
        ("en-IN", "Indian English"), ("en-ZA", "South African English")
    ];
    private const string RegionPrefix = "locale:";
    public static string RegionValue(string culture) => RegionPrefix + culture;

    private static AnnouncerVoice? MatchRegion(IEnumerable<AnnouncerVoice> voices, string culture) =>
        voices.Where(v => v.Culture.Equals(culture, StringComparison.OrdinalIgnoreCase))
            .OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();

    public static string Resolve(string? preference, IReadOnlyList<AnnouncerVoice> voices, string defaultVoice)
    {
        if (string.IsNullOrWhiteSpace(preference)) return defaultVoice;
        if (preference.StartsWith(RegionPrefix, StringComparison.OrdinalIgnoreCase))
            return MatchRegion(voices, preference[RegionPrefix.Length..])?.Name ?? defaultVoice;
        return voices.FirstOrDefault(v => v.Name.Equals(preference, StringComparison.OrdinalIgnoreCase))?.Name ?? defaultVoice;
    }

    public static IReadOnlyList<AnnouncerVoiceChoice> Choices(IReadOnlyList<AnnouncerVoice> voices, string? saved)
    {
        var options = new List<AnnouncerVoiceChoice> { new("", "Windows default voice") };
        foreach (var (culture, label) in Regions)
        {
            var match = MatchRegion(voices, culture);
            options.Add(new(RegionValue(culture), match is null
                ? $"{label} — not installed (uses default)" : $"{label} — automatic ({match.Name})"));
        }
        foreach (var voice in voices.OrderBy(v => v.Culture).ThenBy(v => v.Name))
        {
            var region = Regions.FirstOrDefault(r => r.Culture.Equals(voice.Culture, StringComparison.OrdinalIgnoreCase)).Label;
            options.Add(new(voice.Name, $"{voice.Name} — {region ?? voice.Culture} · {voice.Gender}"));
        }
        if (!string.IsNullOrWhiteSpace(saved) && !options.Any(v => v.Value.Equals(saved, StringComparison.OrdinalIgnoreCase)))
            options.Add(new(saved, $"{saved} — unavailable (uses default)"));
        return options;
    }
}
