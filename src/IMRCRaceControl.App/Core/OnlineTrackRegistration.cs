using System.Text.Json;
using IMRCRaceControl.Models;
namespace IMRCRaceControl.Core;
public static class OnlineTrackRegistration
{
    public static string ReadPublicSlug(JsonElement data) =>
        data.TryGetProperty("slug", out var slug) && slug.ValueKind == JsonValueKind.String && IsPublicSlug(slug.GetString())
            ? slug.GetString()! : "";

    private static bool IsPublicSlug(string? slug) =>
        !string.IsNullOrWhiteSpace(slug) && slug.Length <= 200 &&
        slug.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static string? PublicPageUrl(string baseUrl, string? slug)
    {
        if (!IsPublicSlug(slug) || !Uri.TryCreate(baseUrl.TrimEnd('/'), UriKind.Absolute, out var origin) ||
            origin.Scheme != Uri.UriSchemeHttps || origin.AbsolutePath != "/" || origin.UserInfo.Length != 0 ||
            origin.Query.Length != 0 || origin.Fragment.Length != 0)
            return null;
        return new Uri(origin, Uri.EscapeDataString(slug!)).AbsoluteUri;
    }

    public static string BuildBody(TrackProfile track)
    {
        if (!Guid.TryParse(track.Id, out var uuid) || uuid == Guid.Empty) throw new ArgumentException("Save a valid track UUID first.");
        if (string.IsNullOrWhiteSpace(track.Name)) throw new ArgumentException("Save your track name in Track Info first.");
        var name = track.Name.Trim();
        var location = string.Join(", ", new[] {track.City, track.Region, track.Country}.Where(s => !string.IsNullOrWhiteSpace(s)));
        var surface = string.Join(" / ", new[] {track.TrackType, track.Surface}.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (name.Length > 120 || location.Length > 160 || surface.Length > 80) throw new ArgumentException("Track name, location or surface is too long for the website.");
        return JsonSerializer.Serialize(new {uuid = uuid.ToString("N"), name, location, surface});
    }
}
