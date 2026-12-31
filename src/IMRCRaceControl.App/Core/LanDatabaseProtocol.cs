using System.IO;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace IMRCRaceControl.Core;

public sealed record LanChange(string Kind, string Id, string? Json, long Revision);
public sealed record LanRequest(string HostId, string NodeId, string TrackId, long Cursor, LanChange[] Changes);
public sealed record LanReply(string HostId, long Cursor, LanChange[] Changes, LanChange[] Accepted, string? Error = null);

// A single writer on the host. Each independent entity has its own revision.
// A conflict never silently overwrites an edit made by a different computer.
public sealed class LanDatabaseStore
{
    public const int MaxDocumentBytes = 8 * 1024 * 1024;
    public static bool SupportedKind(string kind) => kind is "Drivers" or "Classes" or "DriverClassAssignments" or "Events" or "Series" or "Tracks";
    private readonly string _path;
    private readonly string _hostId;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, (string Node, DateTimeOffset Until)> _leases = new(StringComparer.OrdinalIgnoreCase);

    public LanDatabaseStore(string path, string hostId)
    {
        _path = path;
        _hostId = hostId;
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction tx, string sql, params (string, object?)[] args)
    {
        var c = db.CreateCommand(); c.Transaction = tx; c.CommandText = sql;
        foreach (var (key, value) in args) c.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return c;
    }

    private static LanChange Read(SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetInt64(3));

    public async Task<LanReply> ExchangeAsync(LanRequest req, CancellationToken cancellationToken)
    {
        if (req.HostId != _hostId || !Guid.TryParse(req.NodeId, out _) ||
            (req.TrackId.Length != 0 && !Guid.TryParse(req.TrackId, out _)) ||
            req.Cursor < 0 || req.Changes.Length > 16)
            return new(_hostId, req.Cursor, [], [], "E-02 - Host identity or request is invalid.");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (req.TrackId.Length > 0 && _leases.TryGetValue(req.TrackId, out var lease) &&
                lease.Node != req.NodeId && lease.Until > now)
                return new(_hostId, req.Cursor, [], [], "E-03 - Another computer is assigned to this track.");
            if (req.TrackId.Length > 0)
            {
                foreach (var k in _leases.Where(x => x.Value.Node == req.NodeId && x.Key != req.TrackId).Select(x => x.Key).ToArray()) _leases.Remove(k);
                _leases[req.TrackId] = (req.NodeId, now.AddSeconds(45));
            }
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
            db.Open();
            using (var init = db.CreateCommand())
            {
                init.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; CREATE TABLE IF NOT EXISTS LanDocuments(Kind TEXT NOT NULL, Id TEXT NOT NULL, Json TEXT, Revision INTEGER NOT NULL, PRIMARY KEY(Kind,Id)); CREATE TABLE IF NOT EXISTS LanSequence(Id INTEGER PRIMARY KEY CHECK(Id=1), Revision INTEGER NOT NULL); INSERT OR IGNORE INTO LanSequence VALUES(1,0); CREATE INDEX IF NOT EXISTS IX_LanDocuments_Revision ON LanDocuments(Revision);";
                init.ExecuteNonQuery();
            }
            using var tx = db.BeginTransaction();
            long revision;
            using (var seq = Command(db, tx, "SELECT Revision FROM LanSequence WHERE Id=1")) revision = (long)seq.ExecuteScalar()!;
            if (req.Cursor > revision) return new(_hostId, req.Cursor, [], [], "E-06 - Host database appears to have been restored. Re-pair after backing up both computers.");
            var accepted = new List<LanChange>();
            var unique = new HashSet<(string, string)>();
            foreach (var change in req.Changes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!SupportedKind(change.Kind) || !Guid.TryParse(change.Id, out _) ||
                    change.Revision < 0 || !unique.Add((change.Kind, change.Id)) ||
                    (change.Json is not null && Encoding.UTF8.GetByteCount(change.Json) > MaxDocumentBytes))
                    return new(_hostId, req.Cursor, [], [], "E-07 - Invalid or oversized database record.");
                if (change.Json is not null)
                {
                    try
                    {
                        using var parsed = JsonDocument.Parse(change.Json);
                        if (parsed.RootElement.ValueKind != JsonValueKind.Object ||
                            !parsed.RootElement.TryGetProperty("Id", out var id) || id.GetString() != change.Id)
                            return new(_hostId, req.Cursor, [], [], "E-07 - Database record identity does not match.");
                    }
                    catch (Exception e) when (e is JsonException or InvalidOperationException)
                    { return new(_hostId, req.Cursor, [], [], "E-07 - Invalid database record."); }
                }
                LanChange? old = null;
                using (var read = Command(db, tx, "SELECT Kind, Id, Json, Revision FROM LanDocuments WHERE Kind=$k AND Id=$id", ("$k", change.Kind), ("$id", change.Id)))
                using (var reader = read.ExecuteReader()) { if (reader.Read()) old = Read(reader); }
                if (old is not null && old.Json == change.Json) { accepted.Add(old with { Json = null }); continue; }
                if ((old?.Revision ?? 0) != change.Revision)
                    return new(_hostId, req.Cursor, [], [], $"E-04 - Conflicting {change.Kind} record ({change.Id}). Both copies were kept.");
                if (change.Kind == "Events" && req.NodeId != _hostId && change.Json is not null)
                {
                    using var eventJson = JsonDocument.Parse(change.Json);
                    if (eventJson.RootElement.TryGetProperty("Status", out var status) && status.ValueKind == JsonValueKind.Number && status.GetInt32() == 0 &&
                        (!eventJson.RootElement.TryGetProperty("Track", out var track) || track.ValueKind != JsonValueKind.Object || !track.TryGetProperty("Id", out var eventTrack) || eventTrack.GetString() != req.TrackId))
                        return new(_hostId, req.Cursor, [], [], "E-03 - Active event belongs to another physical track.");
                }
                if (change.Kind == "Tracks" && req.NodeId != _hostId)
                    return new(_hostId, req.Cursor, [], [], "E-08 - Only the host can change configured tracks.");
                if (change.Kind == "Tracks" && change.Json is not null && old?.Json is null)
                {
                    using var count = Command(db, tx, "SELECT COUNT(*) FROM LanDocuments WHERE Kind='Tracks' AND Json IS NOT NULL");
                    if ((long)count.ExecuteScalar()! >= 5)
                        return new(_hostId, req.Cursor, [], [], "E-08 - A complex can contain at most five configured tracks.");
                }
                revision++;
                using (var put = Command(db, tx, "INSERT INTO LanDocuments VALUES($k,$id,$j,$r) ON CONFLICT(Kind,Id) DO UPDATE SET Json=excluded.Json, Revision=excluded.Revision", ("$k", change.Kind), ("$id", change.Id), ("$j", change.Json), ("$r", revision)))
                    put.ExecuteNonQuery();
                accepted.Add(change with { Json = null, Revision = revision });
            }
            using (var seq = Command(db, tx, "UPDATE LanSequence SET Revision=$r WHERE Id=1", ("$r", revision))) seq.ExecuteNonQuery();
            var feed = new List<LanChange>();
            long cursor = req.Cursor;
            int bytes = 0;
            using (var read = Command(db, tx, "SELECT Kind,Id,Json,Revision FROM LanDocuments WHERE Revision>$r ORDER BY Revision LIMIT 16", ("$r", req.Cursor)))
            using (var reader = read.ExecuteReader())
            {
                while (reader.Read())
                {
                    var item = Read(reader);
                    int size = item.Json is null ? 0 : Encoding.UTF8.GetByteCount(item.Json);
                    if (feed.Count > 0 && bytes + size > MaxDocumentBytes) break;
                    feed.Add(item); bytes += size; cursor = item.Revision;
                }
            }
            tx.Commit();
            return new(_hostId, cursor, feed.ToArray(), accepted.ToArray());
        }
        finally { _gate.Release(); }
    }
}

// Direct private IPv4 sockets only, no resolver, HTTP proxy, relay or cloud.
// A fresh server challenge and AES-GCM authenticate both directions and prevent
// replay of a previous request; a random 256-bit pairing key is required.
public sealed class LanDatabaseHost : IAsyncDisposable
{
    private const int MaxFrame = 64 * 1024 * 1024;
    private static readonly byte[] RequestTag = [1], ReplyTag = [2];
    private readonly TcpListener _listener;
    private readonly LanDatabaseStore _store;
    private readonly byte[] _key;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private readonly SemaphoreSlim _connections = new(4, 4);
    private readonly List<Task> _workers = new();
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public static string CreatePairingKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    public static byte[] ValidateKey(string key)
    {
        var bytes = Convert.FromBase64String(key.Trim());
        if (bytes.Length != 32) throw new ArgumentException("Use the pairing key shown by the host computer.");
        return bytes;
    }

    public LanDatabaseHost(LanDatabaseStore store, string pairingKey, int port = LanHostDiscovery.DatabasePort)
    {
        _store = store; _key = ValidateKey(pairingKey);
        _listener = new TcpListener(IPAddress.Any, port); _listener.Start(8);
        _loop = ListenAsync();
    }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                if (client.Client.RemoteEndPoint is not IPEndPoint remote || !LanHostDiscovery.IsPrivateIPv4(remote.Address) || !_connections.Wait(0))
                { client.Dispose(); continue; }
                _workers.RemoveAll(t => t.IsCompleted);
                _workers.Add(ServeAsync(client));
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            catch (SocketException) when (_stop.IsCancellationRequested) { break; }
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var stream = client.GetStream();
                var challenge = RandomNumberGenerator.GetBytes(32);
                await stream.WriteAsync(challenge, deadline.Token).ConfigureAwait(false);
                var req = await ReadAsync<LanRequest>(stream, _key, challenge, RequestTag, deadline.Token).ConfigureAwait(false);
                var reply = await _store.ExchangeAsync(req, deadline.Token).ConfigureAwait(false);
                await WriteAsync(stream, reply, _key, challenge, ReplyTag, deadline.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or SocketException or CryptographicException or JsonException or InvalidDataException or OperationCanceledException or SqliteException or ArgumentException or NullReferenceException)
            { /* disconnect malformed, unauthenticated or interrupted peers */ }
            finally { _connections.Release(); }
        }
    }

    public static async Task<LanReply> ExchangeAsync(IPAddress address, int port, string pairingKey, LanRequest req, CancellationToken token)
    {
        if (!LanHostDiscovery.IsPrivateIPv4(address)) throw new ArgumentException("Only private IPv4 LAN addresses are allowed.");
        var key = ValidateKey(pairingKey);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(address, port, deadline.Token).ConfigureAwait(false);
            using var stream = client.GetStream();
            var challenge = new byte[32];
            await stream.ReadExactlyAsync(challenge, deadline.Token).ConfigureAwait(false);
            await WriteAsync(stream, req, key, challenge, RequestTag, deadline.Token).ConfigureAwait(false);
            var reply = await ReadAsync<LanReply>(stream, key, challenge, ReplyTag, deadline.Token).ConfigureAwait(false);
            if (reply.HostId != req.HostId) throw new CryptographicException("Unexpected host identity.");
            return reply;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static async Task WriteAsync<T>(Stream stream, T message, byte[] key, byte[] challenge, byte[] direction, CancellationToken token)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(message);
        if (plain.Length > MaxFrame - 28) throw new InvalidDataException("LAN record batch is too large.");
        var frame = new byte[plain.Length + 28];
        RandomNumberGenerator.Fill(frame.AsSpan(0, 12));
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(frame.AsSpan(0, 12), plain, frame.AsSpan(28), frame.AsSpan(12, 16), challenge.Concat(direction).ToArray());
        var header = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(header, frame.Length);
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        await stream.WriteAsync(frame, token).ConfigureAwait(false);
    }

    private static async Task<T> ReadAsync<T>(Stream stream, byte[] key, byte[] challenge, byte[] direction, CancellationToken token)
    {
        var header = new byte[4]; await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32BigEndian(header);
        if (size < 28 || size > MaxFrame) throw new InvalidDataException("Invalid LAN frame size.");
        var frame = new byte[size]; await stream.ReadExactlyAsync(frame, token).ConfigureAwait(false);
        var plain = new byte[size - 28];
        using (var aes = new AesGcm(key, 16)) aes.Decrypt(frame.AsSpan(0, 12), frame.AsSpan(28), frame.AsSpan(12, 16), plain, challenge.Concat(direction).ToArray());
        return JsonSerializer.Deserialize<T>(plain) ?? throw new InvalidDataException("Empty LAN message.");
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel(); _listener.Stop();
        try { await _loop.ConfigureAwait(false); await Task.WhenAll(_workers).ConfigureAwait(false); }
        finally { CryptographicOperations.ZeroMemory(_key); _stop.Dispose(); _connections.Dispose(); }
    }
}
