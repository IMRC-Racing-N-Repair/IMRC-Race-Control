using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using IMRCRaceControl.Core;

namespace IMRCRaceControl.Services;

// Dirty keys are recorded in the same SQLite transaction as the normal race
// save. No scanning or uploading the entire race database on every heartbeat.
public sealed class LanLocalReplica
{
    private static readonly string[] Kinds = ["Tracks", "Drivers", "Classes", "DriverClassAssignments", "Events", "Series"];
    private readonly string _connection;
    private readonly string _hostId;
    private readonly bool _host;
    public sealed record Pending(LanChange Change, long Generation, string Hash);
    public sealed record Incoming(LanChange Change, string LocalHash);
    private sealed record Known(long Revision, string Hash);
    public LanLocalReplica(string path, string hostId, bool isHost)
    {
        _connection = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 3 }.ToString();
        _hostId = hostId; _host = isHost;
    }
    private static string Table(string kind) => kind == "Tracks" ? "LanTrackCatalog" :
        Kinds.Contains(kind) ? kind : throw new InvalidDataException("Unknown LAN entity.");
    private SqliteConnection Open() { var db = new SqliteConnection(_connection); db.Open(); return db; }
    private static SqliteCommand Cmd(SqliteConnection db, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        var c = db.CreateCommand(); c.Transaction = tx; c.CommandText = sql;
        foreach (var (key, value) in args) c.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return c;
    }
    private static void Exec(SqliteConnection db, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    { using var c = Cmd(db, tx, sql, args); c.ExecuteNonQuery(); }
    public static string Hash(string? body) => body is null ? "-" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));

    public void Initialize()
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        Exec(db, tx, "CREATE TABLE IF NOT EXISTS LanPeerMeta(Id INTEGER PRIMARY KEY CHECK(Id=1),HostId TEXT NOT NULL,Cursor INTEGER NOT NULL); CREATE TABLE IF NOT EXISTS LanDirty(Kind TEXT NOT NULL, Id TEXT NOT NULL, Generation INTEGER NOT NULL, PRIMARY KEY(Kind,Id)); CREATE TABLE IF NOT EXISTS LanKnown(Kind TEXT NOT NULL, Id TEXT NOT NULL, Revision INTEGER NOT NULL, Hash TEXT NOT NULL, PRIMARY KEY(Kind,Id));");
        string? old;
        using (var c = Cmd(db, tx, "SELECT HostId FROM LanPeerMeta WHERE Id=1")) old = c.ExecuteScalar() as string;
        // A restored or different host must not re-use another host's revisions.
        if (old is not null && old != _hostId) throw new InvalidOperationException("E-06 - This database is already paired with a different host. Keep your backup; switching hosts requires reconciliation.");
        foreach (var kind in Kinds)
        {
            var table = Table(kind);
            foreach (var (evt, row) in new[] { ("INSERT","NEW"), ("UPDATE","NEW"), ("DELETE","OLD") })
                Exec(db, tx, $"CREATE TRIGGER IF NOT EXISTS Lan_{kind}_{evt} AFTER {evt} ON {table} BEGIN INSERT INTO LanDirty VALUES('{kind}',{row}.Id,1) ON CONFLICT(Kind,Id) DO UPDATE SET Generation=Generation+1; END;");
            if (old is null && (_host || kind != "Tracks"))
                Exec(db, tx, $"INSERT OR IGNORE INTO LanDirty SELECT '{kind}',Id,1 FROM {table};");
        }
        Exec(db, tx, "INSERT OR IGNORE INTO LanPeerMeta VALUES(1,$h,0)", ("$h", _hostId));
        tx.Commit();
    }
    private static Known GetKnown(SqliteConnection db, SqliteTransaction? tx, string kind, string id)
    {
        using var c = Cmd(db, tx, "SELECT Revision,Hash FROM LanKnown WHERE Kind=$k AND Id=$i", ("$k",kind),("$i",id));
        using var r = c.ExecuteReader();
        return r.Read() ? new(r.GetInt64(0),r.GetString(1)) : new(0,"-");
    }
    private static string? ReadBody(SqliteConnection db, SqliteTransaction? tx, string kind, string id)
    {
        using var c = Cmd(db,tx,$"SELECT Json FROM {Table(kind)} WHERE Id=$i",("$i",id));
        return c.ExecuteScalar() as string;
    }
    public long Cursor()
    {
        using var db=Open(); using var c=Cmd(db,null,"SELECT Cursor FROM LanPeerMeta WHERE Id=1"); return (long)c.ExecuteScalar()!;
    }

    public Pending[] PendingChanges()
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        var keys = new List<(string Kind,string Id,long Generation)>();
        using (var c = Cmd(db,tx,"SELECT Kind,Id,Generation FROM LanDirty ORDER BY CASE Kind WHEN 'Tracks' THEN 0 WHEN 'Drivers' THEN 1 WHEN 'Classes' THEN 2 WHEN 'DriverClassAssignments' THEN 3 WHEN 'Events' THEN 4 ELSE 5 END,Id LIMIT 128"))
        using (var r=c.ExecuteReader()) while (r.Read()) keys.Add((r.GetString(0),r.GetString(1),r.GetInt64(2)));
        var batch = new List<Pending>(); int bytes=0;
        foreach (var (kind,id,generation) in keys)
        {
            var known=GetKnown(db,tx,kind,id);
            var body=ReadBody(db,tx,kind,id);
            var hash=Hash(body);
            if (hash==known.Hash || (!_host && kind=="Tracks"))
            {
                Exec(db,tx,"DELETE FROM LanDirty WHERE Kind=$k AND Id=$i AND Generation=$g",("$k",kind),("$i",id),("$g",generation));
                continue;
            }
            var size=body is null?0:Encoding.UTF8.GetByteCount(body);
            if (size>LanDatabaseStore.MaxDocumentBytes)
                throw new InvalidOperationException($"E-07 - {kind} record {id} is too large for this LAN draft.");
            if (batch.Count>=8 || (batch.Count>0 && bytes+size>LanDatabaseStore.MaxDocumentBytes)) break;
            batch.Add(new(new(kind,id,body,known.Revision),generation,hash)); bytes+=size;
        }
        tx.Commit(); return batch.ToArray();
    }

    private static void Remember(SqliteConnection db,SqliteTransaction tx,LanChange change,string hash) =>
        Exec(db,tx,"INSERT INTO LanKnown VALUES($k,$i,$r,$h) ON CONFLICT(Kind,Id) DO UPDATE SET Revision=excluded.Revision,Hash=excluded.Hash WHERE Revision<=excluded.Revision",("$k",change.Kind),("$i",change.Id),("$r",change.Revision),("$h",hash));

    public void Acknowledge(Pending[] sent,LanChange[] accepted)
    {
        using var db=Open(); using var tx=db.BeginTransaction();
        foreach (var a in accepted)
        {
            var p=sent.Single(s=>s.Change.Kind==a.Kind && s.Change.Id==a.Id);
            Remember(db,tx,a,p.Hash);
            Exec(db,tx,"DELETE FROM LanDirty WHERE Kind=$k AND Id=$i AND Generation=$g",("$k",a.Kind),("$i",a.Id),("$g",p.Generation));
        }
        tx.Commit();
    }

    // Returns changes not already present locally. Refuse conflicting local
    // edits before modifying the model or advancing the feed cursor.
    public Incoming[] PrepareIncoming(LanReply reply)
    {
        using var db=Open();
        var result=new List<Incoming>();
        foreach (var change in reply.Changes)
        {
            var known=GetKnown(db,null,change.Kind,change.Id);
            if (change.Revision<known.Revision) continue;
            var local=Hash(ReadBody(db,null,change.Kind,change.Id));
            var remote=Hash(change.Json);
            if (local==remote) continue;
            if (local!=known.Hash) throw new InvalidOperationException($"E-04 - Local and host {change.Kind} record {change.Id} differ. Both copies were kept.");
            result.Add(new(change,local));
        }
        return result.ToArray();
    }

    public void FinishIncoming(LanReply reply)
    {
        using var db=Open(); using var tx=db.BeginTransaction();
        foreach(var change in reply.Changes)
        {
            var known=GetKnown(db,tx,change.Kind,change.Id);
            if (change.Revision<known.Revision) continue;
            var hash=Hash(change.Json);
            // A full durable application save must have occurred first.
            if (Hash(ReadBody(db,tx,change.Kind,change.Id))!=hash)
                throw new InvalidOperationException("E-05 - Waiting for local changes to be saved.");
            Remember(db,tx,change,hash);
        }
        Exec(db,tx,"UPDATE LanPeerMeta SET Cursor=$r WHERE Id=1",("$r",reply.Cursor));
        tx.Commit();
    }
}
