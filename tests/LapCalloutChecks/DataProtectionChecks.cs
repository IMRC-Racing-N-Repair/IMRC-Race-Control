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
            Directory.CreateDirectory(Path.Combine(data,"Logs"));
            Directory.CreateDirectory(Path.Combine(legacy,"Logs"));
            Directory.CreateDirectory(oldInstallerLogs);
            await File.WriteAllTextAsync(Path.Combine(data,"Logs","race.log"),"race log");
            await File.WriteAllTextAsync(Path.Combine(legacy,"Logs","old.log"),"old log");
            await File.WriteAllTextAsync(Path.Combine(oldInstallerLogs,"install.log"),"install log");
            await DataProtectionService.PrepareAsync(data,legacy,backups,oldBackups,logs,oldInstallerLogs);
            Check(await Read(previous)=="saved event","newest valid old snapshot remains after consolidation");
            Check(!File.Exists(validOld) && !File.Exists(invalidOld),"older managed backups are purged after verified replacement");
            Check(File.Exists(userExport),"manual database exports are not purged");
            Check(Directory.GetFiles(backups,"*.db").Length==1,"one automatic previous backup after migration");
            Check(File.Exists(Path.Combine(logs,"race.log")) && File.Exists(Path.Combine(logs,"old.log")) &&
                File.Exists(Path.Combine(logs,"Installer","install.log")) && !Directory.Exists(Path.Combine(data,"Logs")) &&
                !Directory.Exists(oldInstallerLogs),"logs moved without deleting their contents");
            Directory.Delete(legacy,true); // Simulate repair deleting the entire old install root.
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
