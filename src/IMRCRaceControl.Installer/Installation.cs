using System.Diagnostics;
using System.IO;
using System.Reflection;
using Microsoft.Win32;
using IMRCRaceControl.Services;

namespace IMRCRaceControl.Installer;

internal enum InstallAction { Install, Update, Repair, NewerInstalled }
internal sealed record Installation(string Root, Version? Current, Version Target, string? PreviousRoot = null, bool IsUnifiedDefault = false)
{
    public InstallAction Action => Current is null ? InstallAction.Install :
        Current > Target ? InstallAction.NewerInstalled : Current == Target ? InstallAction.Repair : InstallAction.Update;
    public static Version BuildVersion => Normalize(Assembly.GetExecutingAssembly().GetName().Version!);
    private static Version Normalize(Version value) => new(value.Major, value.Minor, Math.Max(0, value.Build));
    internal static bool SamePath(string first,string second) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)).Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),StringComparison.OrdinalIgnoreCase);
    internal static string? RegisteredRoot()
    {
        using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\IMRCRaceControl.App");
        var path=key?.GetValue("InstallLocation") as string;
        return !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : null;
    }
    private static Version? ReadInstalledVersion(string root)
    {
        var exe=Path.Combine(root,"current","IMRCRaceControl.exe");
        if(!File.Exists(exe)) return null;
        var text=FileVersionInfo.GetVersionInfo(exe).FileVersion;
        if(!Version.TryParse(text,out var found)) throw new IOException("The installed version could not be identified. Open Race Control to check its version before installing.");
        return Normalize(found);
    }

    public static Installation Detect(string? root = null)
    {
        // Explicit install paths remain available to managed deployments and isolated tests.
        // Ordinary installs always use the same unified user-owned parent as the database.
        if(root is not null)
        {
            root=Path.GetFullPath(root);
            // The updater is allowed to own only a program directory, never the data or parent.
            if(SamePath(root,ApplicationDataPaths.Root) || ApplicationDataPaths.Root.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) || SamePath(root,ApplicationDataPaths.DataDirectory) ||
               SamePath(root,ApplicationDataPaths.LogDirectory) ||
               Path.GetFullPath(root).StartsWith(ApplicationDataPaths.DataDirectory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) ||
               Path.GetFullPath(root).StartsWith(ApplicationDataPaths.LogDirectory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a program-only installation folder. Race Control data and logs must stay outside it.");
            return new(root,ReadInstalledVersion(root),BuildVersion);
        }
        var target=ApplicationDataPaths.ProgramDirectory;
        var registeredRoot=RegisteredRoot();
        if(registeredRoot is not null && !SamePath(registeredRoot,target) &&
            !SamePath(registeredRoot,ApplicationDataPaths.LegacyProgramDirectory) && ReadInstalledVersion(registeredRoot) is not null)
            return Detect(registeredRoot);
        var current=ReadInstalledVersion(target);
        string? previous=null;
        foreach(var candidate in new[]{RegisteredRoot(),ApplicationDataPaths.LegacyProgramDirectory}
            .Where(path=>path is not null).Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(SamePath(candidate,target)) continue;
            var installed=ReadInstalledVersion(candidate);
            if(installed is not null && (current is null || installed>current))
            {
                current=installed;
                previous=candidate;
            }
        }
        return new(target,current,BuildVersion,previous,true);
    }

}

internal static class InstallerEngine
{
    public static string LogDirectory => ApplicationDataPaths.InstallerLogDirectory;
    public static string? LastLog { get; private set; }

    public static async Task InstallAsync(Installation installation, Action<string> status)
    {
        var fresh = installation.IsUnifiedDefault ? Installation.Detect() : Installation.Detect(installation.Root);
        if (fresh.Action == InstallAction.NewerInstalled) throw new InvalidOperationException("A newer version is already installed. Open that version instead.");
        // Reserve the app's instance name until installation finishes. Desktop
        // launches cannot start a new race in the middle of file replacement.
        using var appGate = new Mutex(false, @"Local\IMRC.RaceControl." + Environment.UserName, out var canInstall);
        if (!canInstall)
            throw new InvalidOperationException("Close Race Control first, then choose Try again. Your race or practice session will not be interrupted.");
        Directory.CreateDirectory(LogDirectory);
        LastLog = Path.Combine(LogDirectory, $"Install-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");
        var temp = Path.Combine(Path.GetTempPath(), "IMRC-Race-Control-Setup", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var progressLog=Path.Combine(LogDirectory,$"Migration-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");
        void Report(string message)
        {
            try { File.AppendAllText(progressLog,$"{DateTimeOffset.Now:O} {message}{Environment.NewLine}"); } catch { }
            status(message);
        }
        bool movedLegacyProgram=false;
        try
        {
            try { File.AppendAllText(progressLog,$"{DateTimeOffset.Now:O} Installer identity: target={fresh.Target}; detected={fresh.Current}; action={fresh.Action}; target root={fresh.Root}; previous root={fresh.PreviousRoot}; registered root={Installation.RegisteredRoot()}; installer executable={Environment.ProcessPath}{Environment.NewLine}"); } catch { }
            Report("Preparing installation files…");
            var payload = Path.Combine(temp, "RaceControl-Setup.exe");
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("RaceControl.Setup.exe") ?? throw new IOException("The embedded installer is missing. Download RaceControl-Installer.exe again."))
            await using (var target = new FileStream(payload, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await source.CopyToAsync(target);
            // Relocate the default Velopack tree as a single directory move before applying the
            // new package. Both locations are on the same LocalAppData volume. Never delete
            // an arbitrary custom install or touch the sibling Data/Logs directories.
            var prior=fresh.PreviousRoot;
            if(fresh.IsUnifiedDefault && prior is not null && Installation.SamePath(prior,ApplicationDataPaths.LegacyProgramDirectory) &&
                !Directory.Exists(fresh.Root) &&
                (File.GetAttributes(prior)&FileAttributes.ReparsePoint)==0)
            {
                Report("Moving existing Race Control program files into Program…");
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(fresh.Root)!);
                    Directory.Move(prior,fresh.Root);
                });
                movedLegacyProgram=true;
                Report("Program files moved. Installing the new version…");
            }
            else
                Report("Installing Race Control into the Program folder…");
            Directory.CreateDirectory(Path.GetDirectoryName(fresh.Root)!);
            var start = new ProcessStartInfo(payload) { UseShellExecute = false, CreateNoWindow = true };
            // Confirmation is handled by our window. Velopack still owns installation,
            // shortcuts and updates; it never displays its stock confirmation dialog.
            start.ArgumentList.Add("--silent");
            start.ArgumentList.Add("--installto"); start.ArgumentList.Add(fresh.Root);
            start.ArgumentList.Add("--log"); start.ArgumentList.Add(LastLog);
            using var process = Process.Start(start) ?? throw new IOException("The installer could not start.");
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new IOException($"Installation did not complete (code {process.ExitCode}). View the install log for details.");
            if (Installation.Detect(fresh.Root).Current != fresh.Target)
                throw new IOException("The expected app version was not installed. View the install log for details.");
            try { File.AppendAllText(progressLog,$"{DateTimeOffset.Now:O} Verified installed version={fresh.Target}; executable={Path.Combine(fresh.Root,"current","IMRCRaceControl.exe")}; registered root={Installation.RegisteredRoot()}{Environment.NewLine}"); } catch { }
            if(fresh.IsUnifiedDefault)
            {
                var registered=Installation.RegisteredRoot();
                if(registered is null || !Installation.SamePath(registered,fresh.Root))
                    throw new IOException("Race Control was installed, but Windows did not register the new Program folder. Run the installer again to repair the shortcuts.");
                Directory.CreateDirectory(ApplicationDataPaths.DataDirectory);
                Directory.CreateDirectory(ApplicationDataPaths.LogDirectory);
                Report("Program files are ready. Saved data, previous backup and logs will be organized at first launch.");
            }
            else Report("Installation complete.");
        }
        catch (Exception ex)
        {
            // If setup did not reach the new folder's registration, restore the unchanged
            // legacy install path when possible; otherwise leave the new Program tree intact
            // so a repair can complete. The live database is never inside the moved tree.
            if(movedLegacyProgram && fresh.PreviousRoot is string prior &&
                !Directory.Exists(prior) && Directory.Exists(fresh.Root))
            {
                try
                {
                    var registered=Installation.RegisteredRoot();
                    if(Installation.Detect(fresh.Root).Current==fresh.Current &&
                        (registered is null || Installation.SamePath(registered,prior)))
                    {
                        Directory.Move(fresh.Root,prior);
                        Report("Previous program folder restored after an unsuccessful update.");
                    }
                }
                catch { }
            }
            try { File.AppendAllText(LastLog, $"\n{DateTimeOffset.Now:O}\n{ex}\n"); } catch { }
            throw;
        }
        finally
        {
            // Delete only this invocation's temporary payload, never app or data folders.
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    public static void Launch(string root)
    {
        var exe = Path.Combine(root, "IMRCRaceControl.exe");
        if (!File.Exists(exe)) exe = Path.Combine(root, "current", "IMRCRaceControl.exe");
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = root });
    }
}
