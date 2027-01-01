using Microsoft.Data.Sqlite;

namespace IMRCRaceControl.Services;

public static class DataProtectionService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, DateTimeOffset> LastBackup = new(StringComparer.OrdinalIgnoreCase);

    public const string PreviousBackupName = "RaceControl-Previous.db";
    public static Task PrepareAsync(IProgress<string>? progress = null) => PrepareAsync(ApplicationDataPaths.DataDirectory,
        ApplicationDataPaths.LegacyDirectory, ApplicationDataPaths.BackupDirectory,
        ApplicationDataPaths.LegacyBackupDirectory, ApplicationDataPaths.LogDirectory,
        ApplicationDataPaths.LegacyInstallerLogDirectory, progress);

    public static async Task PrepareAsync(string dataDirectory, string legacyDirectory, string backupDirectory,
        string? legacyBackupDirectory = null, string? logDirectory = null,
        string? legacyInstallerLogDirectory = null, IProgress<string>? progress = null)
    {
        await Gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(dataDirectory);
            Directory.CreateDirectory(backupDirectory);
            var database = Path.Combine(dataDirectory,"RaceControl.db");
            var pending = Path.Combine(backupDirectory,"PendingRestore.db");
            var previous = Path.Combine(backupDirectory,PreviousBackupName);
            var backupRoots = new[] { backupDirectory, legacyBackupDirectory }
                .Where(p=>!string.IsNullOrWhiteSpace(p)).Cast<string>()
                .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            // Move an outstanding restore request first. Never overwrite a different queued restore.
            if (backupRoots.Length > 1)
            {
                var oldPending = Path.Combine(backupRoots[1],"PendingRestore.db");
                if (File.Exists(oldPending))
                {
                    if (File.Exists(pending)) throw new IOException("Two database restores are queued. No database was changed. Open the old and new backup folders and resolve the duplicate restore request.");
                    progress?.Report("Moving the queued database restore…");
                    await ValidateAsync(oldPending);
                    File.Move(oldPending,pending);
                }
            }

            // Consolidate only Race Control's own timestamped snapshots. Preserve arbitrary/manual
            // files and do not delete any source until a valid rolling snapshot has been committed.
            var snapshots = backupRoots.SelectMany(ManagedSnapshots).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(File.GetLastWriteTimeUtc).ToArray();
            var retiredRestores = backupRoots.SelectMany(RetiredRestores).ToArray();
            var candidates = snapshots.Concat(retiredRestores.OrderByDescending(File.GetLastWriteTimeUtc)).ToArray();
            var needsConsolidation = candidates.Length>1 || (candidates.Length==1 && !SamePath(candidates[0],previous));
            if (needsConsolidation || (!File.Exists(database) && candidates.Length>0))
            {
                progress?.Report("Checking the previous database backup…");
                Exception? lastError=null;
                bool kept=false;
                foreach (var candidate in candidates)
                {
                    try
                    {
                        if(SamePath(candidate,previous)) await ValidateAsync(previous);
                        else await ReplaceFromDatabaseAsync(candidate,previous,offlineSnapshot:true);
                        kept=true; break;
                    }
                    catch(Exception ex) { lastError=ex; }
                }
                // Never remove earlier backups when none could be validated. If current is
                // intact, a newly validated backup can safely replace the invalid copies.
                if(!kept && File.Exists(database))
                {
                    await SnapshotCoreAsync(database,backupDirectory);
                    kept=true;
                }
                if(!kept && candidates.Length>0)
                    throw new IOException("Available database backups could not be read. No empty database was created.",lastError);
                if(kept)
                {
                    LastBackup[database]=DateTimeOffset.UtcNow;
                    progress?.Report("Keeping one previous backup; removing older automatic backups…");
                    PruneManagedBackups(backupRoots,previous,progress);
                }
            }

            if (File.Exists(pending))
            {
                progress?.Report("Validating the requested database restore…");
                await ValidateAsync(pending);
                if (File.Exists(database)) await SnapshotCoreAsync(database,backupDirectory);
                progress?.Report("Restoring the saved database…");
                await ReplaceFromDatabaseAsync(pending,database);
                // The current database is now validated; the rolling previous database holds
                // the pre-restore state. Do not accumulate copies of the applied request.
                File.Delete(pending);
                LastBackup[database]=DateTimeOffset.UtcNow;
                PruneManagedBackups(backupRoots,previous,progress);
            }
            if (!File.Exists(database))
            {
                var legacy = Path.Combine(legacyDirectory,"RaceControl.db");
                // Prefer the latest verified backup of the current installation to a much older
                // retired installation database, if the live database has disappeared.
                if (File.Exists(previous))
                {
                    progress?.Report("Recovering the current database from the previous backup…");
                    await ReplaceFromDatabaseAsync(previous,database);
                    LastBackup[database]=DateTimeOffset.UtcNow;
                }
                else if (File.Exists(legacy))
                {
                    progress?.Report("Migrating saved race data…");
                    await ReplaceFromDatabaseAsync(legacy,database);
                    await SnapshotCoreAsync(database,backupDirectory);
                }
            }
            var oldSettings = Path.Combine(legacyDirectory,"settings.json");
            var newSettings = Path.Combine(dataDirectory,"settings.json");
            if (!File.Exists(newSettings) && File.Exists(oldSettings))
                File.Copy(oldSettings,newSettings,false);
            foreach (var folder in new[] { "Audio", "Results", "EventArchive", "OnlineOutbox" })
                CopyUserFolder(Path.Combine(legacyDirectory,folder),Path.Combine(dataDirectory,folder));

            if(logDirectory is not null)
            {
                Directory.CreateDirectory(logDirectory);
                progress?.Report("Moving diagnostic and traffic logs into Logs…");
                TryMoveLogFolder(Path.Combine(dataDirectory,"Logs"),logDirectory,progress);
                TryMoveLogFolder(Path.Combine(legacyDirectory,"Logs"),logDirectory,progress);
                if(legacyInstallerLogDirectory is not null)
                    TryMoveLogFolder(legacyInstallerLogDirectory,Path.Combine(logDirectory,"Installer"),progress);
            }
            // The former backup directory may contain files the user exported. Only remove
            // the now-empty directory, never an unknown file or a directory with contents.
            foreach(var oldRoot in backupRoots.Where(p=>!SamePath(p,backupDirectory)))
                RemoveEmptyDirectory(oldRoot);
            progress?.Report("Opening saved race data…");
        }
        finally { Gate.Release(); }
    }

    private static bool SamePath(string first,string second) =>
        Path.GetFullPath(first).Equals(Path.GetFullPath(second),StringComparison.OrdinalIgnoreCase);

    // Match precisely the names generated by earlier Race Control releases. An arbitrary
    // .db file, user export, pending restore, or unrelated LAN database is never purged.
    private static bool IsTimestampedSnapshot(string path) =>
        System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path),
            @"^RaceControl-\d{8}-\d{6}-\d{7}-(automatic|migration|before-restore)\.db$",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static bool IsRetiredRestore(string path) =>
        System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path),
            @"^Restored-\d{8}-\d{6}-\d{7}\.db$",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static IEnumerable<string> ManagedSnapshots(string directory) =>
        Directory.Exists(directory) ? Directory.EnumerateFiles(directory,"*.db").Where(p=>
            IsTimestampedSnapshot(p) || string.Equals(Path.GetFileName(p),PreviousBackupName,StringComparison.OrdinalIgnoreCase)) : [];
    private static IEnumerable<string> RetiredRestores(string directory) =>
        Directory.Exists(directory) ? Directory.EnumerateFiles(directory,"*.db").Where(IsRetiredRestore) : [];

    private static void PruneManagedBackups(IEnumerable<string> directories,string previous,IProgress<string>? progress=null)
    {
        // Called only after a successfully validated snapshot exists. Keeping a locked extra
        // is safer than failing the race or deleting an unverified replacement.
        if(!File.Exists(previous)) return;
        foreach(var directory in directories)
            foreach(var path in ManagedSnapshots(directory).Concat(RetiredRestores(directory)).ToArray())
            {
                if(SamePath(path,previous)) continue;
                try { File.Delete(path); }
                catch(Exception ex)
                {
                    progress?.Report("Some older backups could not be removed yet.");
                    try { AppCrashLogger.Log("Removing old database backup: "+path,ex); } catch { }
                }
            }
    }

    private static void TryMoveLogFolder(string source,string target,IProgress<string>? progress)
    {
        try { MoveLogFolder(source,target); }
        catch(Exception ex)
        {
            // A viewer, antivirus scanner or permission issue must not stop race timing.
            // Leave any not-yet-moved log untouched and retry next launch.
            progress?.Report("Some old logs are still in use; leaving them safely in place.");
            try { AppCrashLogger.Log("Moving old diagnostic logs: "+source,ex); } catch { }
        }
    }

    private static void MoveLogFolder(string source,string target)
    {
        if(!Directory.Exists(source) || SamePath(source,target) ||
            (File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0) return;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if(!Directory.Exists(target)) { Directory.Move(source,target); return; }
        foreach(var file in Directory.GetFiles(source))
        {
            var destination=Path.Combine(target,Path.GetFileName(file));
            if(File.Exists(destination))
                destination=Path.Combine(target,Path.GetFileNameWithoutExtension(file)+"-migrated-"+Guid.NewGuid().ToString("N")+Path.GetExtension(file));
            File.Move(file,destination);
        }
        foreach(var directory in Directory.GetDirectories(source))
            MoveLogFolder(directory,Path.Combine(target,Path.GetFileName(directory)));
        RemoveEmptyDirectory(source);
    }

    private static void RemoveEmptyDirectory(string path)
    {
        try
        {
            if(Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path);
        }
        catch(IOException) { } catch(UnauthorizedAccessException) { }
    }

    private static void CopyUserFolder(string source,string target)
    {
        if (!Directory.Exists(source)) return;
        Directory.CreateDirectory(target);
        foreach (var path in Directory.GetFiles(source))
        {
            var destination = Path.Combine(target,Path.GetFileName(path));
            if (!File.Exists(destination)) File.Copy(path,destination,false);
        }
        foreach (var path in Directory.GetDirectories(source))
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                CopyUserFolder(path,Path.Combine(target,Path.GetFileName(path)));
    }

    public static async Task<string?> BackupAsync(string database,string backups,bool force = false)
    {
        await Gate.WaitAsync();
        try
        {
            if (!File.Exists(database)) return null;
            // A database opened for inspection may itself be the rolling backup.
            // Never attempt to back it up over itself.
            if (SamePath(database,Path.Combine(backups,PreviousBackupName))) return null;
            if (!force && LastBackup.TryGetValue(database,out var last) && DateTimeOffset.UtcNow-last < TimeSpan.FromMinutes(10)) return null;
            var result = await SnapshotCoreAsync(database,backups);
            PruneManagedBackups(new[]{backups},result);
            LastBackup[database] = DateTimeOffset.UtcNow;
            return result;
        }
        finally { Gate.Release(); }
    }

    public static async Task QueueRestoreAsync(string source,string backups)
    {
        await Gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(backups);
            var target = Path.Combine(backups,"PendingRestore.db");
            await ReplaceFromDatabaseAsync(source,target);
        }
        finally { Gate.Release(); }
    }

    private static async Task<string> SnapshotCoreAsync(string database,string backups)
    {
        Directory.CreateDirectory(backups);
        var path = Path.Combine(backups,PreviousBackupName);
        await ReplaceFromDatabaseAsync(database,path,offlineSnapshot:true);
        LastBackup[database]=DateTimeOffset.UtcNow;
        return path;
    }

    private static async Task ReplaceFromDatabaseAsync(string source,string target,bool offlineSnapshot=false)
    {
        if (Path.GetFullPath(source).Equals(Path.GetFullPath(target),StringComparison.OrdinalIgnoreCase))
            throw new IOException("Select a backup different from the current database.");
        await ValidateAsync(source);
        var temp = target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            // SQLite's online backup includes committed WAL pages. Never copy a live .db by itself.
            await using (var from = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=source, Mode=SqliteOpenMode.ReadOnly, Pooling=false }.ToString()))
            await using (var to = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=temp, Mode=SqliteOpenMode.ReadWriteCreate, Pooling=false }.ToString()))
            {
                await from.OpenAsync(); await to.OpenAsync(); from.BackupDatabase(to);
            }
            await ValidateAsync(temp);
            // Startup owns replacement; no application connections have been opened yet.
            // A restore replaces the primary file only after a safe snapshot was made by PrepareAsync.
            // Remove stale WAL sidecars at startup so they cannot replay over the restored snapshot.
            if (!offlineSnapshot && File.Exists(target))
            {
                await using var existing = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=target, Mode=SqliteOpenMode.ReadWrite, Pooling=false }.ToString());
                await existing.OpenAsync();
                await using var checkpoint = existing.CreateCommand(); checkpoint.CommandText="PRAGMA wal_checkpoint(TRUNCATE);";
                await using var result = await checkpoint.ExecuteReaderAsync();
                if (await result.ReadAsync() && result.GetInt32(0) != 0)
                    throw new IOException("The database is busy. Close other copies of Race Control before restoring.");
            }
            File.Move(temp,target,true);
            foreach (var suffix in new[] { "-wal", "-shm" })
                if (File.Exists(target+suffix)) File.Delete(target+suffix);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static async Task ValidateAsync(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length == 0) throw new IOException("The selected database is missing or empty.");
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=path, Mode=SqliteOpenMode.ReadOnly, Pooling=false }.ToString());
        await connection.OpenAsync();
        await using var check = connection.CreateCommand(); check.CommandText="PRAGMA quick_check;";
        if (!string.Equals(await check.ExecuteScalarAsync() as string,"ok",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Database integrity check failed. The database was left unchanged.");
        await using var table = connection.CreateCommand(); table.CommandText="SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('AppState','PracticeStints');";
        if (Convert.ToInt64(await table.ExecuteScalarAsync()) == 0) throw new IOException("This is not an IMRC Race Control database.");
    }
}
