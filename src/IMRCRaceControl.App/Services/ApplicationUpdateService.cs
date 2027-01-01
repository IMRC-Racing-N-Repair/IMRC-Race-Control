using System.Reflection;
using System.Net.Http;
using System.Text.Json;
using Velopack;
using Velopack.Sources;
namespace IMRCRaceControl.Services;
internal static class ApplicationUpdateService
{
    public static string Repository => Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "UpdateRepository")?.Value ?? "";
    // Independent, stable-public-release check for manual no-update results only.
    // Drafts are deliberately excluded and no GitHub credentials are sent.
    private static readonly HttpClient PublicReleaseClient = new() { Timeout = TimeSpan.FromSeconds(10) };
    internal static async Task<Version> GetLatestPublicVersionAsync()
    {
        if (!Uri.TryCreate(Repository, UriKind.Absolute, out var repository) ||
            repository.Scheme != "https" || repository.Host != "github.com" ||
            repository.AbsolutePath.Trim('/').Split('/').Length != 2)
            throw new InvalidOperationException("The public release repository is not configured.");
        var endpoint = "https://api.github.com/repos/" + repository.AbsolutePath.Trim('/') + "/releases/latest";
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.UserAgent.ParseAdd("IMRC-Race-Control/" + ReleaseNotesService.CurrentVersion.ToString(3));
        using var response = await PublicReleaseClient.SendAsync(request);
        ApplicationDiagnostics.Record("PUBLIC RELEASE", $"GET {endpoint}; HTTP {(int)response.StatusCode}");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean() ||
            !Version.TryParse(root.GetProperty("tag_name").GetString()?.TrimStart('v', 'V'), out var version))
            throw new InvalidDataException("GitHub did not return a stable version tag.");
        return new Version(version.Major, version.Minor, Math.Max(0, version.Build));
    }

    public static UpdateManager? CreateManager()
    {
        if (!Uri.TryCreate(Repository, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "github.com" ||
            uri.AbsolutePath.Trim('/').Split('/').Length != 2) return null;
        return new UpdateManager(new GithubSource(Repository, accessToken: null, prerelease: false));
    }
}
