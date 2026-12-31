using System.IO;
using System.Runtime.InteropServices;

namespace IMRCRaceControl.Services;

public sealed class LiveTimeBackupPasswordRequiredException : IOException
{
    public LiveTimeBackupPasswordRequiredException()
        : base("This backup may be encrypted. Enter its LiveTime backup password or unlock key to preview it.") { }
}

public static partial class LiveTimeBackupReader
{
    public static LiveTimeImportSource ReadEncryptedImport(string path, byte[] password) =>
        ReadEncrypted(path, password, ReadImportSource);

    public static LiveTimeRoster ReadEncryptedRoster(string path, byte[] password) =>
        ReadEncrypted(path, password, db => ReadRoster(db, includeHistoryCounts: false));

    private static T ReadEncrypted<T>(string path, byte[] password, Func<ILiveTimeQuery, T> read, bool automaticAttempt = false) where T : class
    {
        ArgumentNullException.ThrowIfNull(password);
        if (password.Length == 0)
            throw new InvalidDataException("Enter the backup password or unlock key.");

        var fullPath = Path.GetFullPath(path);
        var length = new FileInfo(fullPath).Length;
        if (length > MaxEncryptedBytes)
            throw new InvalidDataException("Encrypted LiveTime backups may be up to 1 GiB (1,073,741,824 bytes). This file exceeds that limit.");
        if (!CouldBeEncryptedBackup(length))
            throw new InvalidDataException("This file is not a supported encrypted LiveTime backup.");
        if (File.Exists(fullPath + "-wal") || File.Exists(fullPath + "-journal"))
            throw new InvalidDataException("Choose a standalone LiveTime backup without a pending journal.");

        // Use a separate, read-only connection for each attempt. No decrypted
        // file is created and the main Race Control database provider is unchanged.
        var uri = new Uri(fullPath).AbsoluteUri + "?mode=ro&immutable=1";
        var unlocked = (CouldBeSqlCipher(length)
                ? TryReadEncrypted(uri, password, "sqlcipher", "legacy", 4, read)
                : null)
            ?? TryReadEncrypted(uri, password, "rc4", "legacy_page_size", 0, read);
        if (unlocked is not null) return unlocked;
        if (automaticAttempt) throw new LiveTimeBackupPasswordRequiredException();
        throw new InvalidDataException(
            "Could not unlock this backup. Check that the password or unlock key matches this file and that the backup is intact.");
    }

    private static T? TryReadEncrypted<T>(string uri, byte[] password, string cipherName, string option,
        int value, Func<ILiveTimeQuery, T> read) where T : class
    {
        var result = CipherOpen(uri, out var connection, 0x01 | 0x40 | 0x40000, IntPtr.Zero);
        try
        {
            if (result != 0)
                throw new InvalidDataException("Could not open the LiveTime backup. Check that the file is readable.");
            var cipher = CipherIndex(cipherName);
            if (cipher <= 0 || CipherConfig(connection, "cipher", cipher) != cipher ||
                CipherConfigMode(connection, cipherName, option, value) != value)
                throw new InvalidOperationException($"The {cipherName} reader is not available.");
            if (CipherKey(connection, password, password.Length) != 0 ||
                CipherExec(connection, "PRAGMA trusted_schema=OFF; PRAGMA query_only=ON; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-32768; PRAGMA mmap_size=0;",
                    IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0 || !CheckEncryptedIntegrity(connection))
                return null;

            // Query the authenticated encrypted connection directly. No serialized
            // plaintext database, managed whole-file byte array, decrypted file,
            // or second SQLite copy is created. Page cache is bounded above.
            return read(new CipherLiveTimeQuery(connection));
        }
        finally { if (connection != IntPtr.Zero) CipherClose(connection); }
    }

    private static bool CouldBeEncryptedBackup(long size) =>
        size >= 512 && size <= MaxEncryptedBytes && size % 512 == 0;

    private static bool CouldBeSqlCipher(long size) => size >= 4096 && size <= MaxEncryptedBytes && size % 4096 == 0;

    private static bool CheckEncryptedIntegrity(IntPtr connection)
    {
        // Verify the source before reading its data. SQLCipher also authenticates its pages.
        var prepared = CipherPrepare(connection, "PRAGMA integrity_check(1);", -1, out var statement, IntPtr.Zero);
        try
        {
            return prepared == 0 && statement != IntPtr.Zero && CipherStep(statement) == 100 &&
                Marshal.PtrToStringUTF8(CipherText(statement, 0)) == "ok" &&
                CipherStep(statement) == 101;
        }
        finally { if (statement != IntPtr.Zero) CipherFinalize(statement); }
    }

    private const string CipherLibrary = "sqlite3mc";
    [DllImport(CipherLibrary, EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CipherOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(CipherLibrary, EntryPoint = "sqlite3_close_v2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CipherClose(IntPtr db);
    [DllImport(CipherLibrary, EntryPoint = "sqlite3mc_cipher_index", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CipherIndex([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(CipherLibrary, EntryPoint = "sqlite3mc_config", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CipherConfig(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int value);
    [DllImport(CipherLibrary, EntryPoint = "sqlite3mc_config_cipher", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CipherConfigMode(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string cipher,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int value);
    [DllImport(CipherLibrary, EntryPoint = "sqlite3_key", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CipherKey(IntPtr db, byte[] key, int length);
    [DllImport(CipherLibrary, EntryPoint = "sqlite3_exec", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CipherExec(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr callback, IntPtr arg, IntPtr error);
    [DllImport(CipherLibrary, EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CipherPrepare(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int length, out IntPtr statement, IntPtr tail);
    [DllImport(CipherLibrary, EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CipherStep(IntPtr statement);
    [DllImport(CipherLibrary, EntryPoint = "sqlite3_column_text", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CipherText(IntPtr statement, int column);
    [DllImport(CipherLibrary, EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CipherFinalize(IntPtr statement);

    [DllImport(CipherLibrary, EntryPoint = "sqlite3_column_type", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CipherType(IntPtr statement, int column);
    [DllImport(CipherLibrary, EntryPoint = "sqlite3_column_int64", CallingConvention = CallingConvention.Cdecl)]
    private static extern long CipherInt64(IntPtr statement, int column);
    [DllImport(CipherLibrary, EntryPoint = "sqlite3_column_double", CallingConvention = CallingConvention.Cdecl)]
    private static extern double CipherDouble(IntPtr statement, int column);
    [DllImport(CipherLibrary, EntryPoint = "sqlite3_column_blob", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CipherBlob(IntPtr statement, int column);
    [DllImport(CipherLibrary, EntryPoint = "sqlite3_column_bytes", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CipherBytes(IntPtr statement, int column);

    private sealed class CipherLiveTimeQuery(IntPtr db) : ILiveTimeQuery
    {
        public bool IntegrityVerified => true;
        public void Execute(string sql)
        {
            if (CipherExec(db, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
                throw new InvalidDataException("Could not configure the read-only encrypted LiveTime database.");
        }
        private IntPtr Prepare(string sql)
        {
            var result = CipherPrepare(db, sql, -1, out var statement, IntPtr.Zero);
            if (result != 0 || statement == IntPtr.Zero)
            {
                if (statement != IntPtr.Zero) CipherFinalize(statement);
                throw new InvalidDataException("The unlocked backup has an unsupported or damaged LiveTime schema.");
            }
            return statement;
        }
        public object? Scalar(string sql)
        {
            var statement = Prepare(sql);
            try
            {
                var result = CipherStep(statement);
                if (result == 100) return new CipherLiveTimeRow(statement).GetValue(0);
                if (result == 101) return null;
                throw new InvalidDataException("Could not read a value from the unlocked LiveTime database.");
            }
            finally { CipherFinalize(statement); }
        }
        public List<T> Read<T>(string sql, Func<ILiveTimeRow,T> row)
        {
            var rows = new List<T>();
            Visit(sql, value => rows.Add(row(value)));
            return rows;
        }
        public void Visit(string sql, Action<ILiveTimeRow> row)
        {
            var statement = Prepare(sql);
            try
            {
                var wrapped = new CipherLiveTimeRow(statement);
                while (true)
                {
                    var result = CipherStep(statement);
                    if (result == 101) return;
                    if (result != 100)
                        throw new InvalidDataException("Could not read all rows from the unlocked LiveTime database.");
                    row(wrapped);
                }
            }
            finally { CipherFinalize(statement); }
        }
    }
    private sealed class CipherLiveTimeRow(IntPtr statement) : ILiveTimeRow
    {
        public bool IsDBNull(int i) => CipherType(statement, i) == 5;
        public long GetInt64(int i) => CipherInt64(statement, i);
        public double GetDouble(int i) => CipherDouble(statement, i);
        public string GetString(int i)
        {
            var pointer = CipherText(statement, i);
            return pointer == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(pointer, CipherBytes(statement, i)) ?? "";
        }
        private byte[] Blob(int i)
        {
            var pointer = CipherBlob(statement, i);
            var length = CipherBytes(statement, i);
            // This reader only requests BLOB values for 16-byte LiveTime GUIDs.
            // An unexpected huge BLOB is not a GUID and must not be allocated.
            if (pointer == IntPtr.Zero || length != 16) return [];
            var bytes = new byte[length];
            Marshal.Copy(pointer, bytes, 0, length);
            return bytes;
        }
        public object GetValue(int i) => CipherType(statement, i) switch
        {
            1 => GetInt64(i),
            2 => GetDouble(i),
            3 => GetString(i),
            4 => Blob(i),
            _ => DBNull.Value
        };
    }
}
