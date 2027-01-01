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
        ApplicationDataPaths.LegacyInstallerLogDirectory, progress, ApplicationDataPaths.NativeUpdaterLogDirectory);

    public static async Task PrepareAsync(string dataDirectory, string legacyDirectory, string backupDirectory,
        string? legacyBackupDirectory = null, string? logDirectory = null,
        string? legacyInstallerLogDirectory = null, IProgress<string>? progress = null, string? nativeUpdaterLogDirectory = null)
    {
        await Gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(dataDirectory);
            Directory.CreateDirectory(backupDirectory);
            var database = Path.Combine(dataDirectory,"RaceControl.db");
            var pending = Path.Combine(backupDirectory,"PendingRestore.db");
            var previous = Path.Combine(backupDirectory,PreviousBackupName);
            var backupRoots = new[] { backupDirectory, legacyBackupDirectory, Path.Combine(legacyDirectory,"Backups") }
                .Where(p=>!string.IsNullOrWhiteSpace(p)).Cast<string>()
                .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            // Move an outstanding restore request first. Never overwrite a different queued restore.
            foreach (var oldRoot in backupRoots.Where(p => !SamePath(p,backupDirectory)))
            {
                var oldPending = Path.Combine(oldRoot,"PendingRestore.db");
                if (File.Exists(oldPending))
                {
                    if (File.Exists(pending)) throw new IOException("Two database restores are queued. No database was changed. Open the old and new backup folders and resolve the duplicate restore request.");
                    progress?.Report("Moving the queued database restore…");
                    await ReplaceFromDatabaseAsync(oldPending,pending);
                    DeleteDatabaseAndSidecars(oldPending);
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
                DeleteDatabaseAndSidecars(pending);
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
            foreach (var folder in new[] { "Audio", "Sounds", "Results", "EventArchive", "OnlineOutbox" })
                CopyUserFolder(Path.Combine(legacyDirectory,folder),Path.Combine(dataDirectory,folder));
            // Retire only verified duplicate/migrated user files, or preserve conflicts in
            // a recovery folder. A separate legacy live database is intentionally untouched.
            if (File.Exists(database) && File.Exists(previous))
            {
                var recovery=Path.Combine(dataDirectory,"Recovered Legacy Data");
                RetireCopiedFile(oldSettings,newSettings,Path.Combine(recovery,"settings.json"),progress);
                foreach (var folder in new[] { "Audio", "Sounds", "Results", "EventArchive", "OnlineOutbox" })
                    RetireCopiedFolder(Path.Combine(legacyDirectory,folder),Path.Combine(dataDirectory,folder),
                        Path.Combine(recovery,folder),progress);
            }

            if(logDirectory is not null)
            {
                Directory.CreateDirectory(logDirectory);
                progress?.Report("Moving diagnostic and traffic logs into Logs…");
                TryMoveLogFolder(Path.Combine(dataDirectory,"Logs"),logDirectory,progress);
                TryMoveLogFolder(Path.Combine(legacyDirectory,"Logs"),logDirectory,progress);
                if(legacyInstallerLogDirectory is not null)
                    TryMoveLogFolder(legacyInstallerLogDirectory,Path.Combine(logDirectory,"Installer"),progress);
                if(nativeUpdaterLogDirectory is not null)
                    MigrateNativeUpdaterLogs(nativeUpdaterLogDirectory,Path.Combine(logDirectory,"Updater","Native"),progress);
            }
            // Even when no complete old snapshots remain, older builds may have stranded
            // temporary SQLite sidecars. Establish a verified rolling backup before pruning.
            try
            {
                if (backupRoots.Any(HasManagedArtifacts))
                {
                    if (!File.Exists(previous) && File.Exists(database))
                        await SnapshotCoreAsync(database,backupDirectory);
                    if (File.Exists(previous))
                    {
                        progress?.Report("Cleaning obsolete SQLite backup files…");
                        await ValidateAsync(previous);
                        // A snapshot is independent of the live database; normalize old WAL
                        // snapshots before cleaning their sidecars. A busy backup is left alone.
                        if (File.Exists(previous+"-wal") || File.Exists(previous+"-shm"))
                            await MakeStandaloneSnapshotAsync(previous);
                        PruneManagedBackups(backupRoots,previous,progress);
                    }
                }
            }
            catch (Exception ex) { ReportCleanupFailure("Cleaning earlier backup artifacts",ex,progress); }
            // A remaining manual export or unclassified recovery file is moved as a directory,
            // never erased. This also preserves a matching database/WAL pair and file names.
            foreach (var oldRoot in backupRoots.Where(p=>!SamePath(p,backupDirectory)))
            {
                RemoveEmptyDirectory(oldRoot);
                if (Directory.Exists(oldRoot))
                {
                    try
                    {
                        if (File.GetAttributes(oldRoot).HasFlag(FileAttributes.ReparsePoint))
                            continue;
                        // Do not relocate a queued restore that could not be migrated.
                        if (File.Exists(Path.Combine(oldRoot,"PendingRestore.db"))) continue;
                        var recovered = Path.Combine(backupDirectory,"Recovered Legacy Backups");
                        Directory.CreateDirectory(recovered);
                        var destination = Path.Combine(recovered,Path.GetFileName(oldRoot)+"-"+Guid.NewGuid().ToString("N"));
                        Directory.Move(oldRoot,destination);
                        progress?.Report("Preserved manual exports and recovery files in Backups…");
                    }
                    catch (Exception ex) { ReportCleanupFailure("Moving legacy backup folder: "+oldRoot,ex,progress); }
                }
            }
            await RetireLegacyDatabaseDirectoryAsync(legacyDirectory,dataDirectory,database,previous,progress);
            RemoveEmptyDirectory(legacyDirectory);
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
        Directory.Exists(directory) && !File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint) ? Directory.EnumerateFiles(directory,"*.db").Where(p=>
            IsTimestampedSnapshot(p) || string.Equals(Path.GetFileName(p),PreviousBackupName,StringComparison.OrdinalIgnoreCase)) : [];
    private static IEnumerable<string> RetiredRestores(string directory) =>
        Directory.Exists(directory) && !File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint) ? Directory.EnumerateFiles(directory,"*.db").Where(IsRetiredRestore) : [];

    private static void PruneManagedBackups(IEnumerable<string> directories,string previous,IProgress<string>? progress=null)
    {
        // Called only after a successfully validated snapshot exists. Keeping a locked extra
        // is safer than failing the race or deleting an unverified replacement.
        if(!File.Exists(previous)) return;
        foreach(var directory in directories)
            foreach(var path in ManagedSnapshots(directory).Concat(RetiredRestores(directory)).ToArray())
            {
                if(SamePath(path,previous)) continue;
                try { DeleteDatabaseAndSidecars(path); }
                catch(Exception ex)
                {
                    progress?.Report("Some older backups could not be removed yet.");
                    try { AppCrashLogger.Log("Removing old database backup: "+path,ex); } catch { }
                }
            }
        CleanupManagedArtifacts(directories,progress);
    }

    // Match only historical Race Control-generated backup names, including exact GUID
    // temporary names. Do not match the live database, exports or another application's files.
    private static readonly System.Text.RegularExpressions.Regex ManagedArtifactPattern = new(
        @"^(?<db>RaceControl-(?:\d{8}-\d{6}-\d{7}-(?:automatic|migration|before-restore)|Previous)\.db|Restored-\d{8}-\d{6}-\d{7}\.db|PendingRestore\.db)(?<temporary>\.[0-9a-f]{32}\.tmp)?(?<sidecar>-(?:wal|shm|journal))?$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static bool HasManagedArtifacts(string directory) =>
        Directory.Exists(directory) && !File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint) &&
        Directory.EnumerateFiles(directory).Any(path =>
        {
            var match=ManagedArtifactPattern.Match(Path.GetFileName(path));
            return match.Success && (match.Groups["temporary"].Success || match.Groups["sidecar"].Success);
        });

    private static void DeleteDatabaseAndSidecars(string path)
    {
        // The caller has already committed and validated the replacement. Never delete
        // a sidecar while the old base file still exists or cannot be removed.
        File.Delete(path);
        foreach (var suffix in new[] { "-wal","-shm","-journal" })
            if (File.Exists(path+suffix)) File.Delete(path+suffix);
    }

    private static void CleanupManagedArtifacts(IEnumerable<string> directories,IProgress<string>? progress)
    {
        foreach (var directory in directories)
        {
            try
            {
                if (!Directory.Exists(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) continue;
                var files=Directory.GetFiles(directory);
                // Remove abandoned backup-copy temp DBs only with a verified rolling copy.
                // A temporary PendingRestore database might hold unique uncommitted restore
                // data, so leave it and its sidecars for recovery.
                foreach (var path in files)
                {
                    var match=ManagedArtifactPattern.Match(Path.GetFileName(path));
                    if (!match.Success || !match.Groups["temporary"].Success || match.Groups["sidecar"].Success ||
                        match.Groups["db"].Value.Equals("PendingRestore.db",StringComparison.OrdinalIgnoreCase)) continue;
                    try { DeleteDatabaseAndSidecars(path); }
                    catch (Exception ex) { ReportCleanupFailure("Removing abandoned backup temp: "+path,ex,progress); }
                }
                // Sidecars with no remaining base database are orphaned. A non-empty
                // WAL/journal may contain recoverable data: leave that entire set intact.
                foreach (var path in Directory.GetFiles(directory))
                {
                    var match=ManagedArtifactPattern.Match(Path.GetFileName(path));
                    if (!match.Success || !match.Groups["sidecar"].Success) continue;
                    var basePath=Path.Combine(directory,match.Groups["db"].Value+match.Groups["temporary"].Value);
                    if (File.Exists(basePath)) continue;
                    if (new[] { "-wal","-journal" }.Any(s => File.Exists(basePath+s) && new FileInfo(basePath+s).Length>0)) continue;
                    try { File.Delete(path); }
                    catch (Exception ex) { ReportCleanupFailure("Removing orphaned SQLite sidecar: "+path,ex,progress); }
                }
            }
            catch (Exception ex) { ReportCleanupFailure("Scanning old database backup artifacts: "+directory,ex,progress); }
        }
    }

    private static void ReportCleanupFailure(string context,Exception ex,IProgress<string>? progress)
    {
        progress?.Report("Some old files are still in use or could not be verified; leaving them safely in place.");
        try { AppCrashLogger.Log(context,ex); } catch { }
    }

    internal static void MigrateNativeUpdaterLogs(string source,string target,IProgress<string>? progress=null)
    {
        // Velopack's native log directory is shared by every Velopack application.
        // Move only this package's native logs; the native launcher may recreate it later.
        try
        {
            if (!Directory.Exists(source) || File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var path in Directory.GetFiles(source).Where(path =>
                System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path),
                    @"^velopack_IMRCRaceControl\.App\.log(?:\.\d+)?$",System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
            {
                try
                {
                    Directory.CreateDirectory(target);
                    var destination=Path.Combine(target,Path.GetFileName(path));
                    if (File.Exists(destination))
                        destination=Path.Combine(target,Path.GetFileName(path)+"."+Guid.NewGuid().ToString("N"));
                    File.Move(path,destination);
                }
                catch (Exception ex) { ReportCleanupFailure("Moving native Velopack log: "+path,ex,progress); }
            }
            RemoveEmptyDirectory(source);
        }
        catch (Exception ex) { ReportCleanupFailure("Moving native Velopack logs",ex,progress); }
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

    private static async Task RetireLegacyDatabaseDirectoryAsync(string legacyDirectory,string dataDirectory,
        string database,string previous,IProgress<string>? progress)
    {
        // Only retire a legacy data-only folder. An older installed program, unknown file,
        // open database or potentially live WAL is never recursively deleted.
        try
        {
            if (!Directory.Exists(legacyDirectory) || SamePath(legacyDirectory,dataDirectory) ||
                File.GetAttributes(legacyDirectory).HasFlag(FileAttributes.ReparsePoint) ||
                !File.Exists(database) || !File.Exists(previous)) return;
            var legacyDb=Path.Combine(legacyDirectory,"RaceControl.db");
            if (!File.Exists(legacyDb)) return;
            var files=Directory.GetFileSystemEntries(legacyDirectory);
            var allowed=new[] { legacyDb,legacyDb+"-wal",legacyDb+"-shm",legacyDb+"-journal" };
            if (files.Any(path=>!allowed.Any(candidate=>SamePath(candidate,path)) ||
                File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))) return;
            if (new[] { "-wal","-journal" }.Any(s=>File.Exists(legacyDb+s) && new FileInfo(legacyDb+s).Length>0)) return;
            // Check that the original is closed before even considering the move.
            foreach (var path in files) using (File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None)) { }
            await ValidateAsync(database);
            await ValidateAsync(previous);
            bool duplicate;
            using (var legacy=File.Open(legacyDb,FileMode.Open,FileAccess.Read,FileShare.None))
            {
                byte[]? hash=null;
                bool EqualsSnapshot(string candidate)
                {
                    using var copy=File.Open(candidate,FileMode.Open,FileAccess.Read,FileShare.Read);
                    if (legacy.Length!=copy.Length) return false;
                    hash ??= System.Security.Cryptography.SHA256.HashData(legacy);
                    return hash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(copy));
                }
                duplicate=EqualsSnapshot(database) || EqualsSnapshot(previous);
            }
            if (duplicate)
            {
                DeleteDatabaseAndSidecars(legacyDb);
                RemoveEmptyDirectory(legacyDirectory);
            }
            else
            {
                // Preserve the whole distinct original (including sidecars) atomically.
                var recovered=Path.Combine(dataDirectory,"Recovered Legacy Data");
                Directory.CreateDirectory(recovered);
                Directory.Move(legacyDirectory,Path.Combine(recovered,"Original Database-"+Guid.NewGuid().ToString("N")));
                progress?.Report("Moved a distinct legacy database into recovery storage…");
            }
        }
        catch (Exception ex) { ReportCleanupFailure("Retiring legacy database folder: "+legacyDirectory,ex,progress); }
    }

    private static void RetireCopiedFile(string source,string target,string recovery,IProgress<string>? progress)
    {
        try
        {
            if (!File.Exists(source) || !File.Exists(target) || SamePath(source,target) ||
                File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint)) return;
            // Use exclusive sharing on the old file: a running legacy writer must be left alone.
            bool same;
            using (var old=File.Open(source,FileMode.Open,FileAccess.Read,FileShare.None))
            using (var current=File.Open(target,FileMode.Open,FileAccess.Read,FileShare.Read))
                same=old.Length==current.Length && System.Security.Cryptography.SHA256.HashData(old)
                    .SequenceEqual(System.Security.Cryptography.SHA256.HashData(current));
            if (same) File.Delete(source);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(recovery)!);
                if (File.Exists(recovery)) recovery+="."+Guid.NewGuid().ToString("N");
                File.Move(source,recovery);
            }
        }
        catch (Exception ex) { ReportCleanupFailure("Retiring migrated file: "+source,ex,progress); }
    }

    private static void RetireCopiedFolder(string source,string target,string recovery,IProgress<string>? progress)
    {
        try
        {
            if (!Directory.Exists(source) || !Directory.Exists(target) || SamePath(source,target) ||
                File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var path in Directory.GetFiles(source))
                RetireCopiedFile(path,Path.Combine(target,Path.GetFileName(path)),Path.Combine(recovery,Path.GetFileName(path)),progress);
            foreach (var directory in Directory.GetDirectories(source))
                RetireCopiedFolder(directory,Path.Combine(target,Path.GetFileName(directory)),Path.Combine(recovery,Path.GetFileName(directory)),progress);
            RemoveEmptyDirectory(source);
        }
        catch (Exception ex) { ReportCleanupFailure("Retiring migrated folder: "+source,ex,progress); }
    }

    private static void CopyUserFolder(string source,string target)
    {
        if (!Directory.Exists(source) || SamePath(source,target) || File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint)) return;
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
            // Force the replacement copy into rollback-journal mode before validation and
            // renaming, so read-only validation cannot strand WAL/SHM files for temp names.
            await MakeStandaloneSnapshotAsync(temp);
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
        finally
        {
            // Only this invocation owns the GUID temp database and its sidecars.
            // Always clean them, even after a failed validation or cancellation.
            try { DeleteDatabaseAndSidecars(temp); }
            catch (Exception ex) { ReportCleanupFailure("Cleaning temporary snapshot: "+temp,ex,null); }
        }
    }

    private static async Task MakeStandaloneSnapshotAsync(string path)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource=path, Mode=SqliteOpenMode.ReadWrite, Pooling=false
        }.ToString());
        await connection.OpenAsync();
        await using (var checkpoint=connection.CreateCommand())
        {
            checkpoint.CommandText="PRAGMA wal_checkpoint(TRUNCATE);";
            await using var result=await checkpoint.ExecuteReaderAsync();
            if (await result.ReadAsync() && result.GetInt32(0)!=0)
                throw new IOException("The saved backup is busy; it cannot be consolidated yet.");
        }
        await using var mode=connection.CreateCommand();
        mode.CommandText="PRAGMA journal_mode=DELETE;";
        if (!string.Equals(await mode.ExecuteScalarAsync() as string,"delete",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Could not consolidate the database backup into a standalone file.");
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
