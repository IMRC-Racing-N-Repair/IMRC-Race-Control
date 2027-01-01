using System.IO;

namespace IMRCRaceControl.Services;

public static class ApplicationDataPaths
{
    // One user-owned parent; only Program is managed by Velopack. Never install into Root or Data.
    public static string LocalRoot => RequireLocalRoot();
    public static string Root => Path.Combine(LocalRoot, "IMRC Racing N Repair", "Race Control");
    public static string DataDirectory => Path.Combine(Root, "Data");
    public static string ProgramDirectory => Path.Combine(Root, "Program");
    public static string LogDirectory => Path.Combine(Root, "Logs");
    public static string InstallerLogDirectory => Path.Combine(LogDirectory, "Installer");
    public static string BackupDirectory => Path.Combine(DataDirectory, "Backups");
    public static string SoundsDirectory => Path.Combine(DataDirectory, "Sounds");
    public static string PreviousDatabasePath => Path.Combine(BackupDirectory, "RaceControl-Previous.db");
    public static string LegacyBackupDirectory => Path.Combine(Root, "Backups");
    public static string LegacyInstallerLogDirectory => Path.Combine(Root, "InstallerLogs");
    public static string NativeUpdaterLogDirectory => Path.Combine(LocalRoot, "velopack");
    public static string LegacyProgramDirectory => Path.Combine(LocalRoot, "IMRCRaceControl.App");
    public static string LegacyDirectory => Path.Combine(LocalRoot, "IMRCRaceControl");
    public static string DatabasePath => Path.Combine(DataDirectory, "RaceControl.db");
    private static string RequireLocalRoot()
    {
        var path = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
            throw new IOException("The Windows user data folder could not be found. Race Control will not create a database in the program folder.");
        return path;
    }
}
