using System.Globalization;
using System.Reflection;

namespace IMRCRaceControl.Localization;

// Display-only localization. Never use translated text as a model key, data
// grid column identifier, protocol value, race result or upload payload.
public static class UiLanguage
{
    public sealed record LanguageOption(string Code, string Name);
    public static IReadOnlyList<LanguageOption> Options { get; } = Array.AsReadOnly(new[]
    {
        new LanguageOption("en", "English"),
        new LanguageOption("cs", "Čeština"),
        new LanguageOption("es", "Español"),
        new LanguageOption("de", "Deutsch"),
        new LanguageOption("fr", "Français"),
        new LanguageOption("it", "Italiano"),
        new LanguageOption("pt", "Português"),
        new LanguageOption("pl", "Polski")
    });

    private const string CatalogResource = "IMRCRaceControl.Localization.UiText";
    private static readonly Lazy<Dictionary<string, string[]>> Catalog = new(LoadCatalog);
    public static string CurrentCode { get; private set; } = "en";
    public static int PhraseCount => Catalog.Value.Count;

    public static string Normalize(string? code) =>
        Options.FirstOrDefault(x => string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase))?.Code ?? "en";

    // Deliberately do not change thread CultureInfo, WPF numeric culture,
    // MM/DD/YYYY settings, speech voice, serialization or race timing formats.
    public static void SetLanguage(string? code) => CurrentCode = Normalize(code);

    public static string T(string source)
    {
        if (CurrentCode == "en" || string.IsNullOrWhiteSpace(source)) return source;
        var trimmed = source.Trim();
        if (!Catalog.Value.TryGetValue(trimmed, out var row)) return source;
        var index = Options.ToList().FindIndex(x => x.Code == CurrentCode);
        if (index < 1 || index >= row.Length || string.IsNullOrWhiteSpace(row[index])) return source;

        var result = row[index];
        if (trimmed == trimmed.ToUpperInvariant() && trimmed != trimmed.ToLowerInvariant())
            result = CultureInfo.GetCultureInfo(CurrentCode).TextInfo.ToUpper(result);
        int offset = source.IndexOf(trimmed, StringComparison.Ordinal);
        return source[..offset] + result + source[(offset + trimmed.Length)..];
    }

    private static Dictionary<string, string[]> LoadCatalog()
    {
        var result = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        using var stream = typeof(UiLanguage).Assembly.GetManifestResourceStream(CatalogResource);
        if (stream is null) return result; // English fallback, even if a package is incomplete.
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        reader.ReadLine(); // column names ordered to match Options
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var row = line.Split('\t');
            if (row.Length == Options.Count && row.All(s => !string.IsNullOrWhiteSpace(s)))
                result.TryAdd(row[0], row);
        }
        return result;
    }
}
