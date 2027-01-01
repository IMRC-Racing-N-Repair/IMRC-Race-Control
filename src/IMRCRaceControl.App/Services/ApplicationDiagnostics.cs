using System.Diagnostics;
using System.Reflection;
using System.Xml.Linq;
using Microsoft.Win32;
using Velopack.Locators;
using Velopack.Windows;

namespace IMRCRaceControl.Services;

// Read-only installation diagnostics. Never inspect race data, credentials or unrelated files.
public static class ApplicationDiagnostics
{
    private static readonly object Gate = new();
    public static string DisplayVersion => "v" + ReleaseNotesService.CurrentVersion.ToString(3);
    public static string WindowTitle => "IMRC Race Control " + DisplayVersion;
    public static string ExecutablePath => Environment.ProcessPath ?? "(unknown)";
    internal static string DirectoryPath => Path.Combine(ApplicationDataPaths.LogDirectory, "Updater");
    internal static string LogPath => Path.Combine(DirectoryPath, $"Updater-{DateTime.Now:yyyyMMdd}.log");

    internal static void Record(string category, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(DirectoryPath);
                File.AppendAllText(LogPath, $"{DateTimeOffset.Now:O} [pid:{Environment.ProcessId}] [{category}] {message}{Environment.NewLine}");
            }
        }
        catch { /* Logging must never interrupt race operation or installation. */ }
    }

    private static void Capture(string category, Func<string> read)
    {
        try { Record(category, read()); }
        catch (Exception ex) { Record(category, $"Unavailable: {ex.GetType().Name}: {ex.Message}"); }
    }

    internal static Version? ReadManifestVersion(string directory)
    {
        try
        {
            string path = Path.Combine(directory, "sq.version");
            if (!File.Exists(path)) return null;
            var document = XDocument.Load(path);
            string? value = document.Descendants().FirstOrDefault(x => x.Name.LocalName == "version")?.Value;
            return Version.TryParse(value?.Trim(), out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
        }
        catch { return null; }
    }

    internal static Version? ActiveManifestVersion => ReadManifestVersion(AppContext.BaseDirectory);

    internal static void CaptureInstallation(string reason)
    {
        Record("INSTALLATION", $"Snapshot: {reason}; running={DisplayVersion}; exe={ExecutablePath}");
        Capture("BUILD", () =>
        {
            var assembly = typeof(ApplicationDiagnostics).Assembly;
            var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var commit = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(x => x.Key == "BuildCommit")?.Value;
            return $"assembly={assembly.GetName().Version}; informational={info}; build commit={commit}; assembly path={assembly.Location}; base={AppContext.BaseDirectory}; file={FileVersionInfo.GetVersionInfo(ExecutablePath).FileVersion}; OS={Environment.OSVersion}; runtime={Environment.Version}";
        });
        Capture("MANIFEST", () =>
        {
            var active = ActiveManifestVersion;
            var path = Path.Combine(AppContext.BaseDirectory, "sq.version");
            return $"path={path}; exists={File.Exists(path)}; version={active?.ToString(3) ?? "unknown"}; matches assembly={(active is null ? "unknown" : (active == ReleaseNotesService.CurrentVersion).ToString())}";
        });
        Capture("UPDATER", () =>
        {
            var locator = VelopackLocator.Current;
            return $"app id={locator.AppId}; root={locator.RootAppDir}; portable={locator.IsPortable}; repository={ApplicationUpdateService.Repository}";
        });
        Capture("NATIVE LOG", () =>
        {
            var path = Path.Combine(ApplicationDataPaths.NativeUpdaterLogDirectory, "velopack_IMRCRaceControl.App.log");
            return $"path={path}; exists={File.Exists(path)}; migrated logs={Path.Combine(DirectoryPath,"Native")}";
        });
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\IMRCRaceControl.App");
            var registered = key?.GetValue("InstallLocation") as string;
            Record("WINDOWS REGISTRATION", $"location={registered ?? "(none)"}; version={key?.GetValue("DisplayVersion") ?? "(none)"}");
            var roots = new[] { ApplicationDataPaths.ProgramDirectory, ApplicationDataPaths.LegacyProgramDirectory, ApplicationDataPaths.LegacyDirectory, registered };
            foreach (var root in roots.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                Capture("CANDIDATE", () =>
                {
                    var current = Path.Combine(root!, "current");
                    var exe = Path.Combine(current, "IMRCRaceControl.exe");
                    var direct = Path.Combine(root!, "IMRCRaceControl.exe");
                    return $"root={root}; current exe={DescribeFile(exe)}; root exe={DescribeFile(direct)}; manifest={ReadManifestVersion(current)?.ToString(3) ?? "unknown"}";
                });
            }
        }
        catch (Exception ex) { Record("INSTALLATION", $"Candidate inspection unavailable: {ex.Message}"); }

        foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
        {
            Capture("SHORTCUT", () =>
            {
                var directory = Environment.GetFolderPath(folder);
                if (!Directory.Exists(directory)) return $"{folder}: directory absent";
                var count = 0;
                var options = new EnumerationOptions { RecurseSubdirectories = folder == Environment.SpecialFolder.Programs, IgnoreInaccessible = true };
                foreach (var path in Directory.EnumerateFiles(directory, "IMRC Race Control*.lnk", options).Take(100))
                {
                    count++;
                    Capture("SHORTCUT", () =>
                    {
                        using var link = new ShellLink(path);
                        var target = Environment.ExpandEnvironmentVariables(link.Target);
                        return $"link={path}; target={target}; {DescribeFile(target)}";
                    });
                }
                return $"{folder}: {count} matching shortcut(s)";
            });
        }
    }

    private static string DescribeFile(string path) => !File.Exists(path) ? $"{path} (missing)" :
        $"{path} (file version={FileVersionInfo.GetVersionInfo(path).FileVersion}, modified UTC={File.GetLastWriteTimeUtc(path):O})";
}
