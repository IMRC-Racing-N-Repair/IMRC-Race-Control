using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace IMRCRaceControl.Services;

public sealed record LiveTimeDriver(long LocalId, Guid SourceId, string FirstName, string LastName, string Nickname, string PhoneticName);
public sealed record LiveTimeClass(long LocalId, Guid SourceId, string Name, string Color, double? MinimumLapSeconds)
{
    public LiveTimeClassTiming? Timing { get; init; }
}
public sealed record LiveTimeClassTiming(double? MinimumLap, int QualStart, int QualFormat, int QualSeconds,
    int QualLaps, int HeatCapacity, int MainStart, int MainFormat, int MainSeconds, int MainLaps, int MainCapacity);
public sealed record LiveTimeClassEntry(long DriverId, long ClassId, string Transponders);
public sealed record LiveTimeRoster(int SchemaVersion, List<LiveTimeDriver> Drivers, List<LiveTimeClass> Classes,
    List<LiveTimeClassEntry> Entries, long Events, long Races, long Laps, long PracticeLaps, long Rentals)
{
    public List<string> RentalNumbers { get; init; } = [];
    internal IReadOnlySet<string> SharedTransponderNumbers { get; init; } = new HashSet<string>();
}

public static partial class LiveTimeBackupReader
{
    private const int LegacyPageSize = 1024;
    internal const int MaxEncodedBytes = 256 * 1024 * 1024; // Legacy 1 KiB page-mask reader only.
    internal const long MaxEncryptedBytes = 1024L * 1024 * 1024; // 1 GiB, inclusive.
    private static ReadOnlySpan<byte> Header => "SQLite format 3\0"u8;

    public static LiveTimeRoster Read(string path, string? referencePath = null) =>
        ReadFile(path, referencePath, db => ReadRoster(db), promptForPassword: false);

    public static LiveTimeRoster ReadImportRoster(string path, string? referencePath = null) =>
        ReadWithBundledPassword(path, referencePath, db => ReadRoster(db, includeHistoryCounts: false));

    public static LiveTimeImportSource ReadImport(string path, string? referencePath = null) =>
        ReadWithBundledPassword(path, referencePath, ReadImportSource);

    private static T ReadWithBundledPassword<T>(string path, string? referencePath, Func<ILiveTimeQuery, T> read)
        where T : class
    {
        try
        {
            return ReadFile(path, referencePath, read);
        }
        catch (LiveTimeBackupPasswordRequiredException)
        {
            var password = LiveTimePasswordBundle.Read();
            if (password is null) throw;
            try
            {
                return ReadEncrypted(path, password, read, automaticAttempt: true);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(password);
            }
        }
    }

    private static LiveTimeImportSource ReadImportSource(ILiveTimeQuery db)
    {
        var roster = ReadRoster(db);
        // Schema 327 uses the same completed-race and venue tables as 325.
        if (roster.SchemaVersion is not (325 or 327))
            return new LiveTimeImportSource(roster, []);
        var (venues, eventTracks, timings) = ReadVenues(db);
        var history = ReadRaceHistory(db, eventTracks);
        return new LiveTimeImportSource(roster, history)
        {
            Venues = venues,
            VenueTimings = timings,
            HistoryDrivers = history.Count == 0 ? [] : Read(db, "SELECT LID,GUID,FirstName,LastName,NickName,PhoneticName FROM Driver WHERE IsActive=0",
                r => new LiveTimeDriver(r.GetInt64(0), GuidValue(r,1), TextValue(r,2), TextValue(r,3), TextValue(r,4), TextValue(r,5))),
            HistoryClasses = history.Count == 0 ? [] : Read(db, "SELECT LID,GUID,Name,Color FROM RaceClass WHERE IsActive=0",
                r => new LiveTimeClass(r.GetInt64(0), GuidValue(r,1), TextValue(r,2), TextValue(r,3), null))
        };
    }

    private static T ReadFile<T>(string path, string? referencePath, Func<ILiveTimeQuery,T> read, bool promptForPassword = true) where T : class
    {
        if (IsPlainDatabase(path))
        {
            // Disable pooling so the backup file is released as soon as the preview ends.
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            db.Open();
            return read(new ManagedLiveTimeQuery(db));
        }

        var length = new FileInfo(path).Length;
        if (length > MaxEncryptedBytes)
            throw new InvalidDataException("Encrypted LiveTime backups may be up to 1 GiB (1,073,741,824 bytes). This file exceeds that limit.");
        // Large encrypted files must never enter the legacy full-file decode path.
        // The encrypted reader validates and queries the original file page by page.
        if (promptForPassword && (length > MaxEncodedBytes || length % LegacyPageSize != 0) && CouldBeEncryptedBackup(length))
            throw new LiveTimeBackupPasswordRequiredException();

        var encoded = ReadEncoded(path);
        try
        {
            if (TryReadEncoded(encoded, encoded, read, out var roster))
                return roster!;

            if (!string.IsNullOrWhiteSpace(referencePath))
            {
                var reference = ReadEncoded(referencePath);
                try
                {
                    if (TryReadEncoded(encoded, reference, read, out roster))
                        return roster!;
                }
                finally { CryptographicOperations.ZeroMemory(reference); }
            }

            if (promptForPassword && CouldBeEncryptedBackup(encoded.Length))
                throw new LiveTimeBackupPasswordRequiredException();

            throw new InvalidDataException("This backup could not be opened. For an older backup, try a matching reference.");
        }
        finally { CryptographicOperations.ZeroMemory(encoded); }
    }

    private static bool IsPlainDatabase(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[16];
        return stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
            && header.SequenceEqual(Header);
    }

    private static byte[] ReadEncoded(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length < LegacyPageSize || stream.Length > MaxEncodedBytes || stream.Length % LegacyPageSize != 0)
            throw new InvalidDataException("This file does not match the supported legacy LiveTime backup layout (maximum 256 MB).");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    // The verified legacy layout applies the same byte mask to each 1 KiB page.
    // Repeated unused pages supply candidates. No vendor/user password or recovered
    // mask is stored. A candidate is accepted only after full SQLite integrity and
    // LiveTime schema checks; this does not assume newer backups use the same layout.
    private static bool TryReadEncoded<T>(byte[] encoded, byte[] reference, Func<ILiveTimeQuery,T> read, out T? roster) where T : class
    {
        roster = null;
        var signatures = new Dictionary<ulong, (int Offset, int Count)>();
        Span<byte> digest = stackalloc byte[32];
        for (var i = 0; i < reference.Length; i += LegacyPageSize)
        {
            SHA256.HashData(reference.AsSpan(i, LegacyPageSize), digest);
            var signature = BitConverter.ToUInt64(digest);
            var previous = signatures.GetValueOrDefault(signature, (Offset:i, Count:0));
            signatures[signature] = (previous.Offset, previous.Count + 1);
        }

        foreach (var candidate in signatures.Values.Where(v => v.Count >= 2).OrderByDescending(v => v.Count).Take(8))
        {
            var mask = reference.AsSpan(candidate.Offset, LegacyPageSize).ToArray();
            byte[]? decoded = null;
            try
            {
                for (var i = 0; i < Header.Length; i++) mask[i] = (byte)(reference[i] ^ Header[i]);
                if (!HeaderMatches(encoded, mask) || (encoded[16] ^ mask[16]) != 4 || (encoded[17] ^ mask[17]) != 0)
                    continue;

                decoded = new byte[encoded.Length];
                for (var i = 0; i < encoded.Length; i++) decoded[i] = (byte)(encoded[i] ^ mask[i % LegacyPageSize]);
                using var db = OpenInMemory(decoded);
                roster = read(new ManagedLiveTimeQuery(db));
                return true;
            }
            catch (SqliteException) { }
            catch (InvalidDataException) { }
            finally
            {
                CryptographicOperations.ZeroMemory(mask);
                if (decoded is not null) CryptographicOperations.ZeroMemory(decoded);
            }
        }
        return false;
    }

    private static bool HeaderMatches(byte[] encoded, byte[] mask)
    {
        for (var i = 0; i < Header.Length; i++)
            if ((encoded[i] ^ mask[i]) != Header[i]) return false;
        return true;
    }

    // Use the same SQLite library that Race Control already ships. Deserialize into
    // a read-only in-memory connection; the decoded backup never becomes a disk file.
    private static SqliteConnection OpenInMemory(byte[] bytes)
    {
        var db = new SqliteConnection("Data Source=:memory:;Pooling=False");
        try
        {
            db.Open();
            if (bytes[18] != 1 || bytes[19] != 1)
                throw new InvalidDataException("Use a standalone backup rather than a database that still needs its journal.");
            var memory = SqliteMalloc((ulong)bytes.Length);
            if (memory == IntPtr.Zero) throw new OutOfMemoryException("The backup could not fit in memory.");
            try { Marshal.Copy(bytes, 0, memory, bytes.Length); }
            catch { SqliteFree(memory); throw; }
            // FREEONCLOSE (1) also frees memory on failure; READONLY (4).
            if (SqliteDeserialize(db.Handle!.DangerousGetHandle(), "main", memory, bytes.Length, bytes.Length, 5) != 0)
                throw new InvalidDataException("The decoded backup could not be opened.");
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    [DllImport("e_sqlite3", EntryPoint = "sqlite3_malloc64", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr SqliteMalloc(ulong count);
    [DllImport("e_sqlite3", EntryPoint = "sqlite3_free", CallingConvention = CallingConvention.Cdecl)]
    private static extern void SqliteFree(IntPtr memory);
    [DllImport("e_sqlite3", EntryPoint = "sqlite3_deserialize", CallingConvention = CallingConvention.Cdecl)]
    private static extern int SqliteDeserialize(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string schema,
        IntPtr memory, long size, long capacity, uint flags);

    private static LiveTimeRoster ReadRoster(ILiveTimeQuery db, bool includeHistoryCounts = true)
    {
        db.Execute("PRAGMA trusted_schema=OFF; PRAGMA query_only=ON;");

        var tables = Read(db, "SELECT name FROM sqlite_schema WHERE type='table'", r => r.GetString(0))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (new[] { "SystemVersion", "Driver", "RaceClass", "DriverRaceClassTransponder", "Event", "Race", "RaceLap" }
            .Any(table => !tables.Contains(table)))
            throw new InvalidDataException("The file does not contain the expected LiveTime race tables.");

        if (!db.IntegrityVerified && !string.Equals(db.Scalar("PRAGMA integrity_check(1);") as string, "ok", StringComparison.Ordinal))
            throw new InvalidDataException("The LiveTime backup did not pass its integrity check.");

        var version = Convert.ToInt32(db.Scalar("SELECT [Database] FROM SystemVersion LIMIT 1"));
        if (version <= 0) throw new InvalidDataException("The LiveTime backup has no database version.");
        var drivers = Read(db, "SELECT LID,GUID,FirstName,LastName,NickName,PhoneticName FROM Driver WHERE IsActive=1 ORDER BY LID",
            r => new LiveTimeDriver(r.GetInt64(0), GuidValue(r,1), TextValue(r,2), TextValue(r,3), TextValue(r,4), TextValue(r,5)));
        var classes = Read(db, "SELECT LID,GUID,Name,Color FROM RaceClass WHERE IsActive=1 ORDER BY LID",
            r => new LiveTimeClass(r.GetInt64(0), GuidValue(r,1), TextValue(r,2), TextValue(r,3), null));
        if (tables.Contains("RaceClassDefaultSetting"))
        {
            var minimums = Read(db, "SELECT RaceClassLID,MinimumLapTimeSeconds FROM RaceClassDefaultSetting ORDER BY LID",
                r => (Id:r.GetInt64(0), Seconds:r.IsDBNull(1) ? (double?)null : r.GetDouble(1)))
                .GroupBy(x=>x.Id).ToDictionary(g=>g.Key,g=>g.Last().Seconds);
            classes = classes.Select(c=>c with {MinimumLapSeconds=minimums.GetValueOrDefault(c.LocalId)}).ToList();
        }

        if (tables.Contains("EventRaceClassSetting"))
        {
            var settings = ReadEventClassTimings(db).GroupBy(row => row.ClassId)
                .ToDictionary(g => g.Key, g => g.Last().Timing);
            classes = classes.Select(c => c with { Timing = settings.GetValueOrDefault(c.LocalId) }).ToList();
        }

        var tags = Read(db, "SELECT DriverLID,RaceClassLID,TransponderNumber FROM DriverRaceClassTransponder ORDER BY IsPrimary DESC,LID",
            r => (Driver:r.GetInt64(0), Class:r.GetInt64(1), Tag:r.IsDBNull(2) ? 0 : r.GetInt64(2)));
        var relationships = tags.Select(x => (x.Driver,x.Class)).ToHashSet();
        if (tables.Contains("DriverRaceClassCarInformation"))
            relationships.UnionWith(Read(db, "SELECT DISTINCT DriverLID,RaceClassLID FROM DriverRaceClassCarInformation",
                r => (r.GetInt64(0),r.GetInt64(1))));
        var tagLookup = tags.Where(t=>t.Tag>0).ToLookup(t=>(t.Driver,t.Class), t=>t.Tag);
        var activeDrivers=drivers.Select(d=>d.LocalId).ToHashSet();
        var activeClasses=classes.Select(c=>c.LocalId).ToHashSet();
        var entries = relationships.Where(x=>activeDrivers.Contains(x.Driver)&&activeClasses.Contains(x.Class))
            .OrderBy(x=>x.Driver).ThenBy(x=>x.Class)
            .Select(x=>new LiveTimeClassEntry(x.Driver,x.Class,string.Join(";",tagLookup[x].Distinct()))).ToList();

        long Count(string table)
        {
            if (!includeHistoryCounts || !tables.Contains(table)) return 0;
            return Convert.ToInt64(db.Scalar($"SELECT count(*) FROM [{table}]"));
        }

        return new(version,drivers,classes,entries,Count("Event"),Count("Race"),Count("RaceLap"),
            Count("PracticeLap"),Count("TransponderRental"))
        {
            RentalNumbers = tables.Contains("TransponderRental")
                ? Read(db,"SELECT CAST(TransponderNumber AS TEXT) FROM TransponderRental WHERE TransponderNumber > 0",r=>r.GetString(0))
                : []
        };
    }

    // Both providers use the exact same roster, venue and historical race SQL.
    // The native cipher connection stays independent of the app's SQLite provider.
    private interface ILiveTimeQuery
    {
        bool IntegrityVerified { get; }
        void Execute(string sql);
        object? Scalar(string sql);
        List<T> Read<T>(string sql, Func<ILiveTimeRow,T> row);
        void Visit(string sql, Action<ILiveTimeRow> row);
    }
    private interface ILiveTimeRow
    {
        bool IsDBNull(int i);
        long GetInt64(int i);
        double GetDouble(int i);
        string GetString(int i);
        object GetValue(int i);
    }
    private sealed class ManagedLiveTimeQuery(SqliteConnection db) : ILiveTimeQuery
    {
        public bool IntegrityVerified => false;
        public void Execute(string sql)
        {
            using var command = db.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
        public object? Scalar(string sql)
        {
            using var command = db.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        }
        public List<T> Read<T>(string sql, Func<ILiveTimeRow,T> row)
        {
            var rows = new List<T>();
            Visit(sql, value => rows.Add(row(value)));
            return rows;
        }
        public void Visit(string sql, Action<ILiveTimeRow> row)
        {
            using var command = db.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            var wrapped = new ManagedLiveTimeRow(reader);
            while (reader.Read()) row(wrapped);
        }
    }
    private sealed class ManagedLiveTimeRow(SqliteDataReader reader) : ILiveTimeRow
    {
        public bool IsDBNull(int i) => reader.IsDBNull(i);
        public long GetInt64(int i) => reader.GetInt64(i);
        public double GetDouble(int i) => reader.GetDouble(i);
        public string GetString(int i) => reader.GetString(i);
        public object GetValue(int i) => reader.GetValue(i);
    }
    private static List<T> Read<T>(ILiveTimeQuery db, string query, Func<ILiveTimeRow,T> row) =>
        db.Read(query, row);

    private static string TextValue(ILiveTimeRow r,int i) => r.IsDBNull(i) ? "" : r.GetString(i).Trim();
    private static Guid GuidValue(ILiveTimeRow r,int i) => r.GetValue(i) switch
    {
        byte[] {Length:16} bytes => new Guid(bytes),
        string value when Guid.TryParse(value,out var guid) => guid,
        _ => Guid.Empty
    };
}
