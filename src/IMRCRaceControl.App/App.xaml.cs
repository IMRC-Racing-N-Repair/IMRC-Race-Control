using System.Windows;
using System.Windows.Threading;
using IMRCRaceControl.Services;

namespace IMRCRaceControl;

public partial class App : Application
{
    // Only set by explicit command-line smoke previews; normal operators retain the error dialog.
    internal string? PreviewErrorFile { get; set; }
    internal Action? PreviewAction { get; set; }

    public App()
    {
        // Implicit styles use the exact runtime type. Dialog subclasses of Window
        // therefore need the shared base style explicitly, unless they supply one.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) =>
            {
                if (sender is Window window && window is not StartupLoadingWindow && window.Style is null &&
                    window.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue)
                    window.SetResourceReference(FrameworkElement.StyleProperty, typeof(Window));
            }));
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => { if (sender is Window window) { Services.DialogChrome.Attach(window); Services.ModalBackdrop.Attach(window); } }));
        DispatcherUnhandledException += App_DispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (PreviewAction is { } preview)
        {
            // Let WPF finish startup before any smoke check pumps dispatcher
            // events. Never enter the operator startup path in preview mode.
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                try { preview(); Shutdown(0); }
                catch (Exception ex)
                {
                    try { File.WriteAllText(PreviewErrorFile!, ex.ToString()); }
                    finally { Shutdown(1); }
                }
            }));
            return;
        }
        ShortcutIconService.RefreshExisting();
        // Keep the process alive while preferences load, without creating an
        // unthemed window. SQLite remains authoritative over the JSON backup.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        // Show immediately, including during database protection/migration and
        // the expensive synchronous construction of the main dashboard.
        StartupLoadingWindow? splash = new StartupLoadingWindow();
        splash.Show();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        try
        {
            splash?.SetStatus("Protecting saved race data…");
            var existingData = File.Exists(ApplicationDataPaths.DatabasePath) ||
                File.Exists(Path.Combine(ApplicationDataPaths.DataDirectory,"settings.json")) ||
                Directory.Exists(ApplicationDataPaths.LegacyDirectory);
            // SQLite backup/migration and filesystem cleanup can be slow on mechanical disks.
            // Keep the splash responsive and report the actual stage instead of a frozen window.
            var storageProgress=new Progress<string>(message=>
            {
                splash?.SetStatus(message);
                ApplicationDiagnostics.Record("STORAGE",message);
            });
            await Task.Run(()=>DataProtectionService.PrepareAsync(storageProgress));
            var settingsService = new SettingsService();
            var database = new RaceControlDatabaseService();
            splash?.SetStatus("Opening race database…");
            await database.InitializeAsync();
            var databaseSettings = await database.LoadApplicationStateAsync();
            var settings = databaseSettings ?? await settingsService.LoadAsync();
            // Imported tones used absolute paths in earlier versions. Point only copied
            // application-owned audio at its new location; external files stay unchanged.
            foreach (var property in typeof(IMRCRaceControl.Models.AppSettings).GetProperties()
                .Where(p => p.PropertyType == typeof(string) && p.Name.EndsWith("ToneFile",StringComparison.Ordinal)))
            {
                var oldPath = property.GetValue(settings) as string;
                var legacyPrefix = ApplicationDataPaths.LegacyDirectory + Path.DirectorySeparatorChar;
                if (oldPath?.StartsWith(legacyPrefix,StringComparison.OrdinalIgnoreCase) == true)
                {
                    var imported = Path.Combine(ApplicationDataPaths.DataDirectory,oldPath[legacyPrefix.Length..]);
                    if (File.Exists(imported)) property.SetValue(settings,imported);
                }
            }
            SettingsService.Normalize(settings);
            Localization.UiLanguage.SetLanguage(settings.UiLanguageCode);
            if (databaseSettings is null) await database.SaveApplicationStateAsync(settings);
            string? startupWarning = null;

            ThemeService.Apply(settings.Theme);
            ThemeService.ApplyDashboard(settings);
            // Render a loading screen before the synchronous dashboard construction.
            splash?.SetStatus("Preparing dashboard…");
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            var window = new MainWindow(settings, settingsService, database, startupWarning);
            MainWindow = window;
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            window.Show();
            ApplicationDiagnostics.Record("STARTUP", $"Dashboard displayed: {ApplicationDiagnostics.DisplayVersion}; exe={ApplicationDiagnostics.ExecutablePath}");
            splash?.Close();
            try
            {
                var current = ReleaseNotesService.CurrentVersion;
                var previous = ReleaseNotesService.ReadPreviousVersion();
                if ((previous is not null && previous < current) || (previous is null && existingData))
                {
                    var changes = ReleaseNotesService.GetChanges(current,previous);
                    Dialogs.UpdateAndLineupDialogs.CreateWhatsNew(window,current,previous,changes).ShowDialog();
                }
                ReleaseNotesService.RememberVersion(current);
            }
            catch (Exception ex) { AppCrashLogger.Log("What's new notification",ex); }
            // A pre-0.17.34 automatic update runs inside the existing Velopack tree.
            // Do not move the executable while it is running; the same-version installer
            // completes the one-time relocation after the operator closes the application.
            try
            {
                var installedRoot=Velopack.Locators.VelopackLocator.Current.RootAppDir;
                var marker=Path.Combine(ApplicationDataPaths.DataDirectory,"program-relocation-notice.txt");
                if(!string.IsNullOrWhiteSpace(installedRoot) &&
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(installedRoot)).Equals(
                        ApplicationDataPaths.LegacyProgramDirectory,StringComparison.OrdinalIgnoreCase) &&
                    !File.Exists(marker))
                {
                    MessageBox.Show(window,"Your race data and logs have been organized. The program is still in its previous installation folder because this update was applied in place. Close Race Control and run the current RaceControl-Installer.exe once to move the program into the new Program folder. You can continue racing until you are ready.",
                        "Complete folder organization",MessageBoxButton.OK,MessageBoxImage.Information);
                    File.WriteAllText(marker,DateTimeOffset.Now.ToString("O"));
                }
            }
            catch(Exception ex) { try { AppCrashLogger.Log("Program relocation notice",ex); } catch { } }
            _ = window.CheckApplicationUpdatesAsync(manual: false);
        }
        catch (Exception ex)
        {
            splash?.Close();
            var path = AppCrashLogger.Log("Application startup", ex);
            MessageBox.Show($"Race Control could not start.\n\n{ex.Message}\n\nYour data has not been reset.\nBackups: {ApplicationDataPaths.BackupDirectory}\n\nDiagnostic log:\n{path}",
                "IMRC Race Control", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void App_DispatcherUnhandledException(
        object sender,
        DispatcherUnhandledExceptionEventArgs e)
    {
        if (PreviewErrorFile is { } previewErrorFile)
        {
            // A modal error dialog cannot be dismissed by an unattended build runner.
            // Fail the smoke check with the actual exception rather than hiding it or passing.
            try { File.WriteAllText(previewErrorFile, e.Exception.ToString()); }
            finally { Environment.Exit(1); }
            return;
        }
        var path = AppCrashLogger.Log("Unhandled WPF UI exception", e.Exception);

        MessageBox.Show(
            $"Race Control caught an unexpected error instead of closing silently.\n\n" +
            $"{e.Exception.Message}\n\nDiagnostic log:\n{path}",
            "IMRC Race Control",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        // Most UI/event-handler exceptions are recoverable. Database and
        // persistence operations already have their own guarded save paths.
        e.Handled = true;
    }

    private static void CurrentDomain_UnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
            AppCrashLogger.Log("Unhandled AppDomain exception", exception);
        else
            AppCrashLogger.Log("Unhandled AppDomain exception", new Exception(e.ExceptionObject?.ToString()));
    }

    private static void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppCrashLogger.Log("Unobserved task exception", e.Exception);
        e.SetObserved();
    }
}
