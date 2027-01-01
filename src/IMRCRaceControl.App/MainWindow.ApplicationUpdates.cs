using System.Windows;
using IMRCRaceControl.Models;
using IMRCRaceControl.Services;
namespace IMRCRaceControl;
public partial class MainWindow
{
    private bool _applicationUpdateBusy;
    private bool ApplicationUpdateAllowed => !_practiceActive && !_resultAutoSaveInProgress &&
        _raceEngine.State is not (RaceState.Armed or RaceState.Running or RaceState.TimeExpired);
    internal async Task CheckApplicationUpdatesAsync(bool manual)
    {
        if (_applicationUpdateBusy) { ApplicationDiagnostics.Record("CHECK", "Skipped: another update check is active."); return; }
        if (!ApplicationUpdateAllowed)
        {
            ApplicationDiagnostics.Record("CHECK", "Skipped: race, practice or result save is active.");
            if (manual) MessageBox.Show(this,"Finish the race or practice session before updating.","Application updates");
            return;
        }
        _applicationUpdateBusy = true;
        try
        {
            ApplicationDiagnostics.Record("CHECK", $"Starting {(manual ? "manual" : "automatic")} check; running={ApplicationDiagnostics.DisplayVersion}; manifest={ApplicationDiagnostics.ActiveManifestVersion}; repository={ApplicationUpdateService.Repository}");
            if (manual) ApplicationDiagnostics.CaptureInstallation("manual update check");
            var manager = ApplicationUpdateService.CreateManager();
            if (manager is null || !manager.IsInstalled)
            {
                ApplicationDiagnostics.Record("CHECK", "No installed update manager (repository unavailable or portable launch).");
                if (manual) MessageBox.Show(this,"Online updates are available in the installed GitHub release build. Install using its RaceControl-Installer.exe first.","Application updates");
                return;
            }
            FooterStatusText.Text = "Checking for application updates…";
            var update = await manager.CheckForUpdatesAsync().WaitAsync(TimeSpan.FromSeconds(30));
            if (!ApplicationUpdateAllowed || !IsLoaded) { ApplicationDiagnostics.Record("CHECK", "Result ignored: race state changed or window closed."); return; }
            if (update is null)
            {
                ApplicationDiagnostics.Record("CHECK", "Velopack offered no newer package; see VELOPACK entries for its feed/version.");
                FooterStatusText.Text = "No newer update offered.";
                if (manual)
                {
                    string result;
                    try
                    {
                        var latest = await ApplicationUpdateService.GetLatestPublicVersionAsync();
                        ApplicationDiagnostics.Record("PUBLIC RELEASE", $"Latest stable={latest}; running={ReleaseNotesService.CurrentVersion}");
                        var manifest = ApplicationDiagnostics.ActiveManifestVersion;
                        if (manifest is not null && manifest != ReleaseNotesService.CurrentVersion)
                            result = $"Running executable: {ApplicationDiagnostics.DisplayVersion}\nInstalled manifest: v{manifest.ToString(3)}\nLatest published: v{latest.ToString(3)}\n\nThe installed manifest and running version disagree. Close Race Control and use the current installer to repair the installation.";
                        else if (latest > ReleaseNotesService.CurrentVersion)
                            result = $"Running: {ApplicationDiagnostics.DisplayVersion}\nLatest published: v{latest.ToString(3)}\n\nGitHub has a newer stable release but the updater did not offer it. This is not an up-to-date result. Use the published installer or share the update log.";
                        else
                            result = $"Running: {ApplicationDiagnostics.DisplayVersion}\nLatest published: v{latest.ToString(3)}\n\n{(latest == ReleaseNotesService.CurrentVersion ? "You are using the latest published version." : "This build is newer than the latest published version.")}";
                    }
                    catch (Exception verificationError)
                    {
                        ApplicationDiagnostics.Record("PUBLIC RELEASE", $"Independent verification failed: {verificationError}");
                        result = $"Running: {ApplicationDiagnostics.DisplayVersion}\nNo newer package was offered, but the public release could not be independently verified.\n\n{verificationError.Message}";
                    }
                    if (IsLoaded && ApplicationUpdateAllowed)
                        MessageBox.Show(this,result + "\n\nUpdate log: " + ApplicationDiagnostics.LogPath,"Application updates");
                }
                return;
            }
            ApplicationDiagnostics.Record("CHECK", $"Update offered: {update.TargetFullRelease.Version}; running={ApplicationDiagnostics.DisplayVersion}");
            if (MessageBox.Show(this,$"Race Control {update.TargetFullRelease.Version} is available. Download, install and restart now?\n\nChoose No to continue with this version.","Application update",MessageBoxButton.YesNo,MessageBoxImage.Information) != MessageBoxResult.Yes) { ApplicationDiagnostics.Record("CHECK", "Operator declined update."); return; }
            if (!ApplicationUpdateAllowed) return;
            // Prevent a new race from starting during the download/restart.
            IsEnabled = false;
            try
            {
                ApplicationDiagnostics.Record("UPDATE", $"Accepted target={update.TargetFullRelease.Version}; saving settings and backup.");
                await CaptureAndSaveSettingsAsync(reportFailureToCaller: true);
                await DataProtectionService.BackupAsync(ApplicationDataPaths.DatabasePath,ApplicationDataPaths.BackupDirectory,force: true);
                FooterStatusText.Text = "Downloading application update…";
                ApplicationDiagnostics.Record("UPDATE", "Starting verified package download.");
                using var downloadTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
                await manager.DownloadUpdatesAsync(update,
                    progress => Dispatcher.BeginInvoke(new Action(() => FooterStatusText.Text = $"Downloading application update… {progress}%")),
                    downloadTimeout.Token);
                ApplicationDiagnostics.Record("UPDATE", $"Download completed; invoking apply and restart for {update.TargetFullRelease.Version}.");
                manager.ApplyUpdatesAndRestart(update);
            }
            finally { IsEnabled = true; }
        }
        catch (Exception ex)
        {
            ApplicationDiagnostics.Record("UPDATE ERROR", ex.ToString());
            try { AppCrashLogger.Log("Application update",ex); } catch { }
            FooterStatusText.Text = "Update check/download unavailable. You can keep using this version.";
            if (manual) MessageBox.Show(this,"The update could not be completed. Your installed version is still available.\n\n"+ex.Message,"Application updates",MessageBoxButton.OK,MessageBoxImage.Information);
        }
        finally { _applicationUpdateBusy = false; }
    }
}
