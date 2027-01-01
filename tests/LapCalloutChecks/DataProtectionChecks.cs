using IMRCRaceControl.Services;
using Microsoft.Data.Sqlite;

internal static class DataProtectionChecks
{
    public static async Task<int> Run()
    {
        var root=Path.Combine(Path.GetTempPath(),"imrc-retention-"+Guid.NewGuid().ToString("N"));
        var legacy=Path.Combine(root,"old-install"); var data=Path.Combine(root,"user-data"); var backups=Path.Combine(root,"backups");
        var oldBackups=Path.Combine(root,"old-backups"); var logs=Path.Combine(root,"logs");
        var oldInstallerLogs=Path.Combine(root,"old-installer-logs");
        var nativeLogs=Path.Combine(root,"velopack");
        Directory.CreateDirectory(legacy); var checks=0;
        void Check(bool value,string label) { if(!value) throw new Exception("Data protection: "+label); checks++; }
        async Task<string> Read(string file)
        {
            await using var c=new SqliteConnection($"Data Source={file};Mode=ReadOnly;Pooling=False"); await c.OpenAsync();
            await using var q=c.CreateCommand(); q.CommandText="SELECT Payload FROM AppState"; return (string)(await q.ExecuteScalarAsync())!;
        }
        async Task Write(string file,string value)
        {
            await using var c=new SqliteConnection($"Data Source={file};Pooling=False"); await c.OpenAsync();
            await using var q=c.CreateCommand(); q.CommandText="UPDATE AppState SET Payload=$p"; q.Parameters.AddWithValue("$p",value); await q.ExecuteNonQueryAsync();
        }
        try
        {
            var sounds = Path.Combine(data, "Sounds");
            var external1 = Path.Combine(root, "external1"); Directory.CreateDirectory(external1);
            var external2 = Path.Combine(root, "external2"); Directory.CreateDirectory(external2);
            var source1 = Path.Combine(external1, "start.wav");
            var source2 = Path.Combine(external2, "start.wav");
            await File.WriteAllTextAsync(source1, "first audio content");
            await File.WriteAllTextAsync(source2, "different audio with identical name");
            var copied1 = CustomSoundStore.Import(source1, "start", sounds);
            Check(Path.GetDirectoryName(Path.GetDirectoryName(copied1)) == Path.Combine(sounds, "start") &&
                Path.GetFileName(copied1) == "start.wav" && CustomSoundStore.DisplayName(copied1, sounds, "start") == "start.wav" &&
                await File.ReadAllTextAsync(copied1) == "first audio content", "custom sound copied into own cue directory");
            Check(CustomSoundStore.Import(source1, "start", sounds) == copied1 &&
                CustomSoundStore.Import(copied1, "start", sounds) == copied1, "same source and managed selection reused");
            var copied2 = CustomSoundStore.Import(source2, "start", sounds);
            Check(copied2 != copied1 && await File.ReadAllTextAsync(copied1) == "first audio content" &&
                await File.ReadAllTextAsync(copied2) == "different audio with identical name", "same-name replacement does not overwrite previous assignment");
            var crossing = CustomSoundStore.Import(source1, "firstcrossing", sounds);
            Check(Path.GetDirectoryName(Path.GetDirectoryName(crossing)) == Path.Combine(sounds, "firstcrossing"), "each cue has its own folder");
            Check(CustomSoundStore.ListCueSounds(sounds, "start").Count == 2 && CustomSoundStore.ListCueSounds(sounds, "firstcrossing").Count == 1,
                "tone dropdown finds both same-name versions in the correct cue");
            var oldStyle = Path.Combine(sounds, "start", "legacy-tone-0123456789abcdef.wav");
            await File.WriteAllTextAsync(oldStyle, "old testing draft copy");
            Check(CustomSoundStore.DisplayName(oldStyle, sounds, "start") == "legacy-tone.wav", "previous draft filename hash is hidden in menu");
            File.Delete(source1);
            Check(File.Exists(copied1) && await File.ReadAllTextAsync(copied1) == "first audio content", "deleting original leaves managed custom sound");
            var unsupported = Path.Combine(external2, "bad.txt"); await File.WriteAllTextAsync(unsupported, "not audio");
            var rejectedSound = false;
            try { CustomSoundStore.Import(unsupported, "start", sounds); } catch (InvalidOperationException) { rejectedSound = true; }
            Check(rejectedSound, "unsupported custom audio rejected");
            Check(!Directory.EnumerateFiles(sounds, "*.tmp", SearchOption.AllDirectories).Any(), "import temp files cleaned");
            Check(Path.GetDirectoryName(ApplicationDataPaths.SoundsDirectory) == ApplicationDataPaths.DataDirectory, "sounds survive program relocation");

            var old=Path.Combine(legacy,"RaceControl.db"); var current=Path.Combine(data,"RaceControl.db");
            await using(var live=new SqliteConnection($"Data Source={old};Pooling=False"))
            {
                await live.OpenAsync(); await using var q=live.CreateCommand();
                q.CommandText="PRAGMA journal_mode=WAL; CREATE TABLE AppState(Payload TEXT); INSERT INTO AppState VALUES('saved event');"; await q.ExecuteNonQueryAsync();
                await File.WriteAllTextAsync(Path.Combine(legacy,"settings.json"),"original settings");
                Directory.CreateDirectory(Path.Combine(legacy,"Audio")); await File.WriteAllTextAsync(Path.Combine(legacy,"Audio","start.wav"),"audio");
                await DataProtectionService.PrepareAsync(data,legacy,backups);
                Check(await Read(current)=="saved event","migration includes committed WAL with original connection open");
                Check(File.Exists(old),"migration preserves source database");
            }
            var previous=Path.Combine(backups,DataProtectionService.PreviousBackupName);
            Directory.CreateDirectory(oldBackups);
            var validOld=Path.Combine(oldBackups,"RaceControl-20261230-120000-0000000-automatic.db");
            File.Copy(previous,validOld);
            File.SetLastWriteTimeUtc(validOld,DateTime.UtcNow.AddMinutes(1));
            var invalidOld=Path.Combine(oldBackups,"RaceControl-20261231-120000-0000000-automatic.db");
            await File.WriteAllTextAsync(invalidOld,"invalid snapshot");
            File.SetLastWriteTimeUtc(invalidOld,DateTime.UtcNow.AddMinutes(2));
            var userExport=Path.Combine(oldBackups,"my-manual-export.db"); File.Copy(previous,userExport);
            var orphan=Path.Combine(oldBackups,"RaceControl-20261231-214643-8588875-automatic.db."+Guid.NewGuid().ToString("N")+".tmp");
            var orphanInNew=Path.Combine(backups,"RaceControl-20261231-214719-7369108-automatic.db."+Guid.NewGuid().ToString("N")+".tmp");
            var recoverable=Path.Combine(oldBackups,"RaceControl-20261231-221748-7103366-automatic.db."+Guid.NewGuid().ToString("N")+".tmp");
            var abandoned=Path.Combine(backups,"RaceControl-Previous.db."+Guid.NewGuid().ToString("N")+".tmp");
            foreach (var path in new[] { orphan,orphanInNew })
            {
                await File.WriteAllBytesAsync(path+"-wal",[]);
                await File.WriteAllBytesAsync(path+"-shm",new byte[32768]);
            }
            await File.WriteAllBytesAsync(invalidOld+"-shm",new byte[32768]);
            File.Copy(previous,abandoned);
            await File.WriteAllBytesAsync(abandoned+"-wal",[]);
            await File.WriteAllBytesAsync(recoverable+"-wal",[1,2,3]);
            await File.WriteAllBytesAsync(recoverable+"-shm",new byte[32768]);
            Directory.CreateDirectory(nativeLogs);
            await File.WriteAllTextAsync(Path.Combine(nativeLogs,"velopack_IMRCRaceControl.App.log"),"old update log");
            await File.WriteAllTextAsync(Path.Combine(nativeLogs,"velopack_Other.App.log"),"other app");
            Directory.CreateDirectory(Path.Combine(data,"Logs"));
            Directory.CreateDirectory(Path.Combine(legacy,"Logs"));
            Directory.CreateDirectory(oldInstallerLogs);
            await File.WriteAllTextAsync(Path.Combine(data,"Logs","race.log"),"race log");
            await File.WriteAllTextAsync(Path.Combine(legacy,"Logs","old.log"),"old log");
            await File.WriteAllTextAsync(Path.Combine(oldInstallerLogs,"install.log"),"install log");
            await DataProtectionService.PrepareAsync(data,legacy,backups,oldBackups,logs,oldInstallerLogs,nativeUpdaterLogDirectory:nativeLogs);
            Check(await Read(previous)=="saved event","newest valid old snapshot remains after consolidation");
            Check(!File.Exists(validOld) && !File.Exists(invalidOld),"older managed backups are purged after verified replacement");
            Check(!Directory.Exists(oldBackups),"former backup folder moves out of old location");
            userExport=Directory.EnumerateFiles(backups,"my-manual-export.db",SearchOption.AllDirectories).Single();
            Check(File.Exists(userExport) && await Read(userExport)=="saved event","manual database export remains readable in recovered folder");
            Check(!Directory.EnumerateFiles(backups,Path.GetFileName(orphan)+"-*",SearchOption.AllDirectories).Any() &&
                !File.Exists(orphanInNew+"-shm") && !File.Exists(orphanInNew+"-wal") && !File.Exists(abandoned) &&
                !File.Exists(abandoned+"-wal"),"orphaned zero-WAL/temp sidecars in both directories are removed");
            Check(!Directory.EnumerateFiles(backups,Path.GetFileName(invalidOld)+"-shm",SearchOption.AllDirectories).Any(),
                "purged automatic database has no stale sidecars");
            Check(Directory.EnumerateFiles(backups,Path.GetFileName(recoverable)+"-wal",SearchOption.AllDirectories).Single() is string preservedWal &&
                (await File.ReadAllBytesAsync(preservedWal)).SequenceEqual(new byte[] {1,2,3}),"non-empty orphan WAL is preserved for recovery");
            Check(File.Exists(Path.Combine(nativeLogs,"velopack_Other.App.log")) &&
                !File.Exists(Path.Combine(nativeLogs,"velopack_IMRCRaceControl.App.log")) &&
                File.Exists(Path.Combine(logs,"Updater","Native","velopack_IMRCRaceControl.App.log")),"native log moved and unrelated app log untouched");
            File.Delete(Path.Combine(nativeLogs,"velopack_Other.App.log"));
            DataProtectionService.MigrateNativeUpdaterLogs(nativeLogs,Path.Combine(logs,"Updater","Native"));
            Check(!Directory.Exists(nativeLogs),"empty native Velopack folder is removed");
            Check(!Directory.Exists(Path.Combine(legacy,"Audio")) && !File.Exists(Path.Combine(legacy,"settings.json")),
                "verified migrated legacy data files are retired");
            Check(!Directory.Exists(legacy),"closed legacy data-only directory retired after validation");
            Check(Directory.GetFiles(backups,"*.db").Length==1,"one automatic previous backup after migration");
            Check(File.Exists(Path.Combine(logs,"race.log")) && File.Exists(Path.Combine(logs,"old.log")) &&
                File.Exists(Path.Combine(logs,"Installer","install.log")) && !Directory.Exists(Path.Combine(data,"Logs")) &&
                !Directory.Exists(oldInstallerLogs),"logs moved without deleting their contents");
            if (Directory.Exists(legacy)) Directory.Delete(legacy,true); // Simulate repair deleting an old install root if still present.
            await DataProtectionService.PrepareAsync(data,legacy,backups);
            Check(await Read(current)=="saved event","repair retains events");
            Check(await File.ReadAllTextAsync(Path.Combine(data,"settings.json"))=="original settings","repair retains settings");
            Check(File.Exists(Path.Combine(data,"Audio","start.wav")),"repair retains imported tones");
            var snapshot=(await DataProtectionService.BackupAsync(current,backups,true))!;
            Check(snapshot==previous && Directory.GetFiles(backups,"*.db").Length==1,"rolling file has a stable name");
            await Write(current,"second event");
            var nextSnapshot=(await DataProtectionService.BackupAsync(current,backups,true))!;
            Check(nextSnapshot==snapshot && await Read(previous)=="second event" && Directory.GetFiles(backups,"*.db").Length==1,
                "repeated forced backups replace rather than accumulate");
            Check(!Directory.EnumerateFiles(backups,"*.tmp*",SearchOption.TopDirectoryOnly).Any(),
                "creating and validating rolling backups leaves no temp SQLite sidecars");
            await Write(current,"new event");
            await DataProtectionService.QueueRestoreAsync(userExport,backups);
            Check(await Read(current)=="new event","queued restore does not replace live database");
            await DataProtectionService.PrepareAsync(data,legacy,backups);
            Check(await Read(current)=="saved event","restart restores selected snapshot");
            Check(await Read(previous)=="new event","restore retains replaced data in the one previous backup");
            Check(!File.Exists(Path.Combine(backups,"PendingRestore.db")) && Directory.GetFiles(backups,"*.db").Length==1,
                "applied restore does not accumulate a second backup");
            Check(await DataProtectionService.BackupAsync(current,backups)==null && await Read(previous)=="new event",
                "automatic startup backup cannot immediately overwrite the pre-restore state");
            var corrupt=Path.Combine(root,"bad.db"); await File.WriteAllTextAsync(corrupt,"invalid database");
            var rejected=false;
            try { await DataProtectionService.QueueRestoreAsync(corrupt,backups); } catch { rejected=true; }
            Check(rejected && !File.Exists(Path.Combine(backups,"PendingRestore.db")),"invalid restore is rejected");
            Check(await Read(current)=="saved event","invalid restore leaves data intact");
            File.Delete(current);
            await DataProtectionService.PrepareAsync(data,legacy,backups);
            Check(await Read(current)=="new event","missing live database recovers latest valid safety snapshot");
            Directory.Delete(data,true); Directory.Delete(backups,true); Directory.CreateDirectory(backups);
            await File.WriteAllTextAsync(Path.Combine(backups,"RaceControl-20261231-120000-0000000-automatic.db"),"invalid");
            rejected=false;
            try { await DataProtectionService.PrepareAsync(data,legacy,backups); } catch { rejected=true; }
            Check(rejected && !File.Exists(current),"invalid backups fail safely without creating empty database");
            Check(!ApplicationDataPaths.DataDirectory.StartsWith(ApplicationDataPaths.LegacyDirectory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"user data is outside old installation");
            Check(Path.GetDirectoryName(ApplicationDataPaths.ProgramDirectory)==ApplicationDataPaths.Root &&
                Path.GetDirectoryName(ApplicationDataPaths.DataDirectory)==ApplicationDataPaths.Root &&
                Path.GetDirectoryName(ApplicationDataPaths.LogDirectory)==ApplicationDataPaths.Root &&
                Path.GetDirectoryName(ApplicationDataPaths.BackupDirectory)==ApplicationDataPaths.DataDirectory,
                "Program, Data and Logs share one parent and backup is inside Data");
            return checks;
        }
        finally { if(Directory.Exists(root)) Directory.Delete(root,true); }
    }
}
