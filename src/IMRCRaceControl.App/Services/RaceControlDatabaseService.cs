using System.Text.Json;
using Microsoft.Data.Sqlite;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Services;

/// <summary>
/// Authoritative local persistence for Race Control.
///
/// The database stores the full application state plus queryable copies of the
/// core racing entities. The legacy settings.json file is retained only as a
/// fallback/migration backup; after the first successful import the SQLite
/// database is the source of truth.
/// </summary>
public sealed class RaceControlDatabaseService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private readonly SemaphoreSlim _initializeGate = new(1, 1);
    private volatile bool _initialized;

    public string DatabasePath { get; }
    private readonly string _backupDirectory;

    // Isolated test databases must not write to a user's ordinary race-day folder.
    public RaceControlDatabaseService(string? databasePath = null, string? backupDirectory = null)
    {
        DatabasePath = databasePath ?? ApplicationDataPaths.DatabasePath;
        _backupDirectory = backupDirectory ?? (databasePath is null
            ? ApplicationDataPaths.BackupDirectory
            : Path.Combine(Path.GetDirectoryName(DatabasePath)!, "Backups"));
    }

    private string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = DatabasePath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Cache = SqliteCacheMode.Shared,
        Pooling = true
    }.ToString();

    public async Task InitializeAsync()
    {
        if (_initialized)
            return;

        await _initializeGate.WaitAsync();
        try
        {
            if (_initialized)
                return;

            Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
            if (File.Exists(DatabasePath))
                await DataProtectionService.BackupAsync(DatabasePath,_backupDirectory);

            await using var connection = new SqliteConnection(ConnectionString);
            await connection.OpenAsync();

            await ExecuteAsync(connection, null, "PRAGMA journal_mode=WAL;");
            await ExecuteAsync(connection, null, "PRAGMA synchronous=NORMAL;");
            await ExecuteAsync(connection, null, "PRAGMA foreign_keys=ON;");
            await ExecuteAsync(connection, null, "PRAGMA busy_timeout=5000;");

            var schema = """
            CREATE TABLE IF NOT EXISTS AppState (
                StateKey TEXT PRIMARY KEY,
                Json TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS LanTrackCatalog (Id TEXT PRIMARY KEY, Json TEXT NOT NULL);

            CREATE TABLE IF NOT EXISTS Drivers (
                Id TEXT PRIMARY KEY,
                FirstName TEXT NOT NULL,
                LastName TEXT NOT NULL,
                Nickname TEXT NOT NULL,
                DisplayName TEXT NOT NULL,
                Json TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Classes (
                Id TEXT PRIMARY KEY,
                Name TEXT NOT NULL,
                RaceFormat INTEGER NOT NULL DEFAULT 0,
                RaceMinutes REAL NOT NULL DEFAULT 5,
                TargetLaps INTEGER NOT NULL DEFAULT 50,
                MinimumLapSeconds REAL NOT NULL DEFAULT 1,
                MaxRacersPerHeat INTEGER NOT NULL DEFAULT 19,
                MaxRacersPerMain INTEGER NOT NULL DEFAULT 19,
                Json TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS ClassMainRules (
                ClassId TEXT NOT NULL,
                RuleOrder INTEGER NOT NULL,
                MaxRacers INTEGER NOT NULL,
                BumpInsFromLower INTEGER NOT NULL,
                RunCount INTEGER NOT NULL DEFAULT 1,
                CountBest INTEGER NOT NULL DEFAULT 1,
                Json TEXT NOT NULL,
                PRIMARY KEY(ClassId, RuleOrder)
            );

            CREATE INDEX IF NOT EXISTS IX_ClassMainRules_Class
                ON ClassMainRules(ClassId);

            CREATE TABLE IF NOT EXISTS DriverClassAssignments (
                Id TEXT PRIMARY KEY,
                DriverId TEXT NOT NULL,
                ClassId TEXT NOT NULL,
                TransponderId TEXT NOT NULL,
                SeedRank INTEGER NOT NULL,
                Json TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS IX_DriverClassAssignments_Driver
                ON DriverClassAssignments(DriverId);
            CREATE INDEX IF NOT EXISTS IX_DriverClassAssignments_Class
                ON DriverClassAssignments(ClassId);
            CREATE INDEX IF NOT EXISTS IX_DriverClassAssignments_Transponder
                ON DriverClassAssignments(TransponderId);

            CREATE TABLE IF NOT EXISTS Events (
                Id TEXT PRIMARY KEY,
                Name TEXT NOT NULL,
                EventDate TEXT NOT NULL,
                Status INTEGER NOT NULL,
                CreatedAt TEXT NOT NULL,
                CompletedAt TEXT NULL,
                Json TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS IX_Events_Date
                ON Events(EventDate);
            CREATE INDEX IF NOT EXISTS IX_Events_Status
                ON Events(Status);

            CREATE TABLE IF NOT EXISTS EventClasses (
                EventId TEXT NOT NULL,
                ClassId TEXT NOT NULL,
                RunOrder INTEGER NOT NULL,
                PRIMARY KEY(EventId, ClassId)
            );

            CREATE TABLE IF NOT EXISTS EventDriverAssignments (
                Id TEXT PRIMARY KEY,
                EventId TEXT NOT NULL,
                DriverId TEXT NOT NULL,
                ClassId TEXT NOT NULL,
                TransponderId TEXT NOT NULL,
                SeedRank INTEGER NOT NULL,
                Json TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS IX_EventDriverAssignments_Event
                ON EventDriverAssignments(EventId);
            CREATE INDEX IF NOT EXISTS IX_EventDriverAssignments_Driver
                ON EventDriverAssignments(DriverId);

            CREATE TABLE IF NOT EXISTS EventSessions (
                Id TEXT PRIMARY KEY,
                EventId TEXT NOT NULL,
                Name TEXT NOT NULL,
                ClassId TEXT NOT NULL,
                ClassName TEXT NOT NULL,
                SessionType INTEGER NOT NULL,
                RaceFormat INTEGER NOT NULL DEFAULT 0,
                TargetLaps INTEGER NOT NULL DEFAULT 50,
                Round INTEGER NOT NULL,
                Heat INTEGER NOT NULL,
                QueueOrder INTEGER NOT NULL,
                RaceNumber INTEGER NOT NULL DEFAULT 0,
                MainCapacity INTEGER NOT NULL DEFAULT 0,
                MainLeg INTEGER NOT NULL DEFAULT 1,
                MainRunCount INTEGER NOT NULL DEFAULT 1,
                MainCountBest INTEGER NOT NULL DEFAULT 1,
                MainSortOrder INTEGER NOT NULL DEFAULT 0,
                BumpInCount INTEGER NOT NULL DEFAULT 0,
                BumpUpCount INTEGER NOT NULL DEFAULT 0,
                BumpTargetSessionId TEXT NOT NULL DEFAULT '',
                ProgressStatus INTEGER NOT NULL,
                StartedAt TEXT NULL,
                CompletedAt TEXT NULL,
                Json TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS IX_EventSessions_Event
                ON EventSessions(EventId);
            CREATE INDEX IF NOT EXISTS IX_EventSessions_Class
                ON EventSessions(ClassId);

            CREATE TABLE IF NOT EXISTS EventSessionEntrants (
                EventId TEXT NOT NULL,
                SessionId TEXT NOT NULL,
                CarNumber INTEGER NOT NULL,
                DriverId TEXT NOT NULL,
                DriverName TEXT NOT NULL,
                Nickname TEXT NOT NULL,
                TransponderId TEXT NOT NULL,
                SeedRank INTEGER NOT NULL,
                Json TEXT NOT NULL,
                PRIMARY KEY(SessionId, CarNumber)
            );

            CREATE TABLE IF NOT EXISTS EventSessionResults (
                EventId TEXT NOT NULL,
                SessionId TEXT NOT NULL,
                CarNumber INTEGER NOT NULL,
                Position INTEGER NOT NULL,
                DriverName TEXT NOT NULL,
                Json TEXT NOT NULL,
                PRIMARY KEY(SessionId, CarNumber)
            );

            CREATE TABLE IF NOT EXISTS EventSessionLaps (
                EventId TEXT NOT NULL,
                SessionId TEXT NOT NULL,
                Sequence INTEGER NOT NULL,
                CarNumber INTEGER NOT NULL,
                DriverName TEXT NOT NULL,
                LapNumber INTEGER NOT NULL,
                LapTimeSeconds REAL NOT NULL,
                ElapsedSeconds REAL NOT NULL,
                Timestamp TEXT NOT NULL,
                Source TEXT NOT NULL,
                Json TEXT NOT NULL,
                PRIMARY KEY(SessionId, Sequence)
            );

            CREATE INDEX IF NOT EXISTS IX_EventSessionLaps_SessionCar
                ON EventSessionLaps(SessionId, CarNumber, LapNumber);

            CREATE TABLE IF NOT EXISTS EventSessionBreakouts (
                EventId TEXT NOT NULL,
                SessionId TEXT NOT NULL,
                Sequence INTEGER NOT NULL,
                CarNumber INTEGER NOT NULL,
                DriverName TEXT NOT NULL,
                AttemptedLapNumber INTEGER NOT NULL,
                LapTimeSeconds REAL NOT NULL,
                MinimumLapSeconds REAL NOT NULL,
                Timestamp TEXT NOT NULL,
                Source TEXT NOT NULL,
                Json TEXT NOT NULL,
                PRIMARY KEY(SessionId, Sequence)
            );

            CREATE TABLE IF NOT EXISTS EventRankings (
                EventId TEXT NOT NULL,
                ClassId TEXT NOT NULL,
                DriverId TEXT NOT NULL,
                Rank INTEGER NOT NULL,
                DriverName TEXT NOT NULL,
                Json TEXT NOT NULL,
                PRIMARY KEY(EventId, ClassId, DriverId)
            );

            CREATE TABLE IF NOT EXISTS Series (
                Id TEXT PRIMARY KEY,
                Name TEXT NOT NULL,
                StartDate TEXT NOT NULL,
                EndDate TEXT NOT NULL,
                PointsCsv TEXT NOT NULL,
                Json TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS SeriesEvents (
                SeriesId TEXT NOT NULL,
                EventId TEXT NOT NULL,
                PRIMARY KEY(SeriesId, EventId)
            );

            CREATE TABLE IF NOT EXISTS PracticeStints (
                StintId TEXT PRIMARY KEY,
                DriverId TEXT NOT NULL,
                DriverName TEXT NOT NULL,
                TransponderId TEXT NOT NULL,
                StartedAt TEXT NOT NULL,
                EndedAt TEXT NOT NULL,
                LapCount INTEGER NOT NULL,
                BestLapSeconds REAL NULL,
                AverageLapSeconds REAL NULL
            );

            CREATE TABLE IF NOT EXISTS PracticeLaps (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                StintId TEXT NOT NULL,
                LapNumber INTEGER NOT NULL,
                LapTimeSeconds REAL NOT NULL,
                Timestamp TEXT NOT NULL,
                Source TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS IX_PracticeStints_StartedAt
                ON PracticeStints(StartedAt DESC);
            CREATE INDEX IF NOT EXISTS IX_PracticeLaps_StintId
                ON PracticeLaps(StintId, LapNumber);
            """;

            await ExecuteAsync(connection, null, schema);

            // v0.10 normalized columns. Existing v0.9.x databases keep all
            // data; missing columns are added in place. Full JSON snapshots
            // remain authoritative for forward/backward recovery.
            await EnsureColumnAsync(connection, "Classes", "RaceFormat", "INTEGER NOT NULL DEFAULT 0");
            await EnsureColumnAsync(connection, "Classes", "RaceMinutes", "REAL NOT NULL DEFAULT 5");
            await EnsureColumnAsync(connection, "Classes", "TargetLaps", "INTEGER NOT NULL DEFAULT 50");
            await EnsureColumnAsync(connection, "Classes", "MinimumLapSeconds", "REAL NOT NULL DEFAULT 1");
            await EnsureColumnAsync(connection, "Classes", "MaxRacersPerHeat", "INTEGER NOT NULL DEFAULT 19");
            await EnsureColumnAsync(connection, "Classes", "MaxRacersPerMain", "INTEGER NOT NULL DEFAULT 19");

            await EnsureColumnAsync(connection, "EventSessions", "RaceNumber", "INTEGER NOT NULL DEFAULT 0");
            await EnsureColumnAsync(connection, "EventSessions", "RaceFormat", "INTEGER NOT NULL DEFAULT 0");
            await EnsureColumnAsync(connection, "EventSessions", "TargetLaps", "INTEGER NOT NULL DEFAULT 50");
            await EnsureColumnAsync(connection, "ClassMainRules", "RunCount", "INTEGER NOT NULL DEFAULT 1");
            await EnsureColumnAsync(connection, "ClassMainRules", "CountBest", "INTEGER NOT NULL DEFAULT 1");

            await EnsureColumnAsync(connection, "EventSessions", "MainCapacity", "INTEGER NOT NULL DEFAULT 0");
            await EnsureColumnAsync(connection, "EventSessions", "MainLeg", "INTEGER NOT NULL DEFAULT 1");
            await EnsureColumnAsync(connection, "EventSessions", "MainRunCount", "INTEGER NOT NULL DEFAULT 1");
            await EnsureColumnAsync(connection, "EventSessions", "MainCountBest", "INTEGER NOT NULL DEFAULT 1");
            await EnsureColumnAsync(connection, "EventSessions", "MainSortOrder", "INTEGER NOT NULL DEFAULT 0");
            await EnsureColumnAsync(connection, "EventSessions", "BumpInCount", "INTEGER NOT NULL DEFAULT 0");
            await EnsureColumnAsync(connection, "EventSessions", "BumpUpCount", "INTEGER NOT NULL DEFAULT 0");
            await EnsureColumnAsync(connection, "EventSessions", "BumpTargetSessionId", "TEXT NOT NULL DEFAULT ''");

            _initialized = true;
        }
        finally
        {
            _initializeGate.Release();
        }
    }

    public async Task<AppSettings?> LoadApplicationStateAsync()
    {
        await InitializeAsync();

        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Json FROM AppState WHERE StateKey = 'Current' LIMIT 1;";

        var value = await command.ExecuteScalarAsync();
        if (value is not string json || string.IsNullOrWhiteSpace(json))
        {
            await using var existing = connection.CreateCommand();
            existing.CommandText="SELECT (SELECT COUNT(*) FROM Drivers)+(SELECT COUNT(*) FROM Events)+(SELECT COUNT(*) FROM Series);";
            if (Convert.ToInt64(await existing.ExecuteScalarAsync()) > 0)
                throw new InvalidDataException("The saved database contains race data but its application snapshot is missing. It has not been replaced with defaults.");
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? throw new InvalidDataException("The saved application snapshot is empty. It has not been replaced with defaults.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Stored application data could not be read. It has not been replaced with defaults.",ex);
        }
    }

    /// <summary>
    /// Update only one event's class/driver registrations. Existing race laps,
    /// completed sessions and unrelated events are never rewritten.
    /// Optional entrant patches carry array positions for planned/loaded heats,
    /// allowing their transponder numbers to remain in sync with registration.
    /// </summary>
    public async Task UpdateEventRegistrationAsync(
        string eventId, string classIdsJson, string assignmentsJson, string entrantPatchesJson)
    {
        if (string.IsNullOrWhiteSpace(eventId)) throw new ArgumentException("Event ID required", nameof(eventId));
        using var classIds = JsonDocument.Parse(classIdsJson);
        using var assignments = JsonDocument.Parse(assignmentsJson);
        using var entrantPatches = JsonDocument.Parse(entrantPatchesJson);
        if (classIds.RootElement.ValueKind != JsonValueKind.Array ||
            assignments.RootElement.ValueKind != JsonValueKind.Array ||
            entrantPatches.RootElement.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("Invalid event registration snapshot.");

        await InitializeAsync();
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();
        using var tx = connection.BeginTransaction();
        // Do not serialize AppSettings on the UI thread. SQLite JSON1 changes
        // exactly these two small arrays in its already-persisted state.
        await using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE AppState SET
                    Json = json_set(Json,
                        '$.Events[' ||
                          (SELECT key FROM json_each(AppState.Json, '$.Events')
                           WHERE json_extract(value, '$.Id') = $id LIMIT 1)
                        || '].ClassIds', json($classes),
                        '$.Events[' ||
                          (SELECT key FROM json_each(AppState.Json, '$.Events')
                           WHERE json_extract(value, '$.Id') = $id LIMIT 1)
                        || '].DriverAssignments', json($assignments)),
                    UpdatedAt = $now
                WHERE StateKey = 'Current'
                  AND EXISTS (SELECT 1 FROM json_each(AppState.Json, '$.Events')
                              WHERE json_extract(value, '$.Id') = $id);
                """;
            cmd.Parameters.AddWithValue("$id", eventId);
            cmd.Parameters.AddWithValue("$classes", classIdsJson);
            cmd.Parameters.AddWithValue("$assignments", assignmentsJson);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            if (await cmd.ExecuteNonQueryAsync() != 1)
                throw new InvalidOperationException("Event not found in saved race database.");
        }
        await ExecuteAsync(connection, tx,
            "UPDATE Events SET Json=json_set(Json, '$.ClassIds', json($classes), '$.DriverAssignments', json($assignments)) WHERE Id=$id;",
            ("$id",eventId), ("$classes",classIdsJson), ("$assignments",assignmentsJson));

        // Recreate only membership indices, never sessions, results or laps.
        await ExecuteAsync(connection, tx, "DELETE FROM EventClasses WHERE EventId=$id;", ("$id",eventId));
        int order=0;
        foreach (var cls in classIds.RootElement.EnumerateArray())
            await ExecuteAsync(connection, tx,
                "INSERT INTO EventClasses(EventId,ClassId,RunOrder) VALUES($id,$class,$order);",
                ("$id",eventId), ("$class",cls.GetString()), ("$order",++order));

        await ExecuteAsync(connection,tx,"DELETE FROM EventDriverAssignments WHERE EventId=$id;",("$id",eventId));
        foreach(var assignment in assignments.RootElement.EnumerateArray())
            await ExecuteAsync(connection,tx,
                "INSERT INTO EventDriverAssignments(Id,EventId,DriverId,ClassId,TransponderId,SeedRank,Json) VALUES($id,$event,$driver,$class,$tx,$seed,$json);",
                ("$id",assignment.GetProperty("Id").GetString()),
                ("$event",eventId),
                ("$driver",assignment.GetProperty("DriverId").GetString()),
                ("$class",assignment.GetProperty("ClassId").GetString()),
                ("$tx",assignment.GetProperty("TransponderId").GetString()??""),
                ("$seed",assignment.GetProperty("SeedRank").GetInt32()),
                ("$json",assignment.GetRawText()));

        foreach (var patch in entrantPatches.RootElement.EnumerateArray())
        {
            var sessionIndex = patch.GetProperty("SessionIndex").GetInt32();
            var entrantIndex = patch.GetProperty("EntrantIndex").GetInt32();
            var sessionId = patch.GetProperty("SessionId").GetString()!;
            var carNumber = patch.GetProperty("CarNumber").GetInt32();
            var number = patch.GetProperty("Transponder").GetString() ?? "";
            if (sessionIndex < 0 || entrantIndex < 0)
                throw new InvalidDataException("Invalid pending entrant index.");
            var path = $"$.Sessions[{sessionIndex}].Entrants[{entrantIndex}].TransponderId";
            await ExecuteAsync(connection,tx,
                """
                UPDATE Events SET Json=json_set(Json,$path,$number) WHERE Id=$id;
                """,
                ("$path",path),("$number",number),("$id",eventId));
            // Locate the event by its stable ID; never assume event array order.
            await using (var appPatch = connection.CreateCommand())
            {
                appPatch.Transaction=tx;
                appPatch.CommandText="""
                    UPDATE AppState SET Json=json_set(Json,
                        '$.Events[' || (SELECT key FROM json_each(AppState.Json,'$.Events')
                        WHERE json_extract(value,'$.Id')=$event LIMIT 1) || ']' || substr($path,2),
                        $number)
                    WHERE StateKey='Current';
                    """;
                appPatch.Parameters.AddWithValue("$event",eventId);
                appPatch.Parameters.AddWithValue("$path",path);
                appPatch.Parameters.AddWithValue("$number",number);
                await appPatch.ExecuteNonQueryAsync();
            }
            await ExecuteAsync(connection,tx,
                "UPDATE EventSessions SET Json=json_set(Json,$path,$number) WHERE Id=$session;",
                ("$path",$"$.Entrants[{entrantIndex}].TransponderId"),("$number",number),("$session",sessionId));
            await ExecuteAsync(connection,tx,
                "UPDATE EventSessionEntrants SET TransponderId=$number, Json=json_set(Json,'$.TransponderId',$number) WHERE SessionId=$session AND CarNumber=$car;",
                ("$number",number),("$session",sessionId),("$car",carNumber));
        }
        tx.Commit();
    }

    /// <summary>
    /// Persist a change to event membership without serializing or rebuilding
    /// any imported event results or lap history. The authoritative AppState
    /// JSON, event JSON and ordered membership table change atomically.
    /// </summary>
    public async Task UpdateEventClassIdsAsync(string eventId, string classIdsJson)
    {
        if (string.IsNullOrWhiteSpace(eventId)) throw new ArgumentException("Event ID required", nameof(eventId));
        using var classes = JsonDocument.Parse(classIdsJson);
        if (classes.RootElement.ValueKind != JsonValueKind.Array ||
            classes.RootElement.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String))
            throw new ArgumentException("Class IDs must be a JSON string array.", nameof(classIdsJson));

        await InitializeAsync();
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();
        using var tx = connection.BeginTransaction();
        // Locate event by its stable ID. JSON1 handles escaping paths and
        // preserves all other stored properties, including archived lap data.
        await using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE AppState SET
                    Json = json_set(Json,
                        '$.Events[' ||
                        (SELECT key FROM json_each(AppState.Json, '$.Events')
                         WHERE json_extract(value, '$.Id') = $id LIMIT 1)
                        || '].ClassIds', json($classes)),
                    UpdatedAt = $now
                WHERE StateKey = 'Current'
                AND EXISTS (SELECT 1 FROM json_each(AppState.Json, '$.Events')
                            WHERE json_extract(value, '$.Id') = $id);
                """;
            cmd.Parameters.AddWithValue("$id", eventId);
            cmd.Parameters.AddWithValue("$classes", classIdsJson);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            if (await cmd.ExecuteNonQueryAsync() != 1)
                throw new InvalidOperationException("Event is not present in the saved race database.");
        }
        await ExecuteAsync(connection, tx,
            "UPDATE Events SET Json = json_set(Json, '$.ClassIds', json($classes)) WHERE Id=$id;",
            ("$id", eventId), ("$classes", classIdsJson));
        await ExecuteAsync(connection, tx, "DELETE FROM EventClasses WHERE EventId=$id;", ("$id", eventId));
        var ids = classes.RootElement.EnumerateArray().Select(x => x.GetString()!).ToArray();
        for (int i = 0; i < ids.Length; i++)
            await ExecuteAsync(connection, tx,
                "INSERT INTO EventClasses(EventId,ClassId,RunOrder) VALUES($id,$class,$order);",
                ("$id", eventId), ("$class", ids[i]), ("$order", i + 1));
        tx.Commit();
    }

    public async Task SaveApplicationStateAsync(AppSettings settings)
    {
        settings.RentalTransponders ??= new();
        IMRCRaceControl.Core.RentalTransponderRegistry.ValidateState(settings.RentalTransponders);
        IMRCRaceControl.Core.RentalTransponderRegistry.CaptureAssignments(settings);
        await InitializeAsync();

        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();
        using var transaction = connection.BeginTransaction();

        // Read the prior snapshot before overwriting it. This allows inexpensive
        // section-level change detection on every subsequent save.
        string? previousState;
        await using (var previous = connection.CreateCommand())
        {
            previous.Transaction = transaction;
            previous.CommandText = "SELECT Json FROM AppState WHERE StateKey = 'Current' LIMIT 1;";
            previousState = await previous.ExecuteScalarAsync() as string;
        }
        // Read the old JSON once, without cloning every historical event. Release
        // that document before constructing the new canonical snapshot, so large
        // imports do not hold both full documents and multiple copies at once.
        var (rewriteDrivers, rewriteAssignments, rewriteSeries, changedClassIds, removedClassIds,
            changedEventIds, removedEventIds) = CompareState(previousState, settings);
        previousState = null;
        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO AppState(StateKey, Json, UpdatedAt)
            VALUES('Current', $json, $updatedAt)
            ON CONFLICT(StateKey) DO UPDATE SET
                Json = excluded.Json,
                UpdatedAt = excluded.UpdatedAt;
            """,
            ("$json", JsonSerializer.Serialize(settings, JsonOptions)),
            ("$updatedAt", DateTimeOffset.Now.ToString("O")));

        // Local catalog has its own rows so LAN replication never copies AppState
        // (which contains machine-local decoder settings and encrypted upload keys).
        foreach (var track in settings.ConfiguredTracks)
            await ExecuteAsync(connection, transaction,
                "INSERT INTO LanTrackCatalog VALUES($id,$json) ON CONFLICT(Id) DO UPDATE SET Json=excluded.Json WHERE Json<>excluded.Json;",
                ("$id", track.Id), ("$json", JsonSerializer.Serialize(track, JsonOptions)));

        foreach (var (table, rewrite) in new (string Table, bool Rewrite)[]
        {
            ("Drivers", rewriteDrivers),
            ("DriverClassAssignments", rewriteAssignments),
                                ("SeriesEvents", rewriteSeries), ("Series", rewriteSeries)
        })
            if (rewrite) await ExecuteAsync(connection, transaction, $"DELETE FROM {table};");

        foreach (var id in changedClassIds.Concat(removedClassIds).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var table in new[] { "ClassMainRules", "Classes" })
            {
                await using var cmd = connection.CreateCommand();
                cmd.Transaction = transaction;
                cmd.CommandText = $"DELETE FROM {table} WHERE {(table == "Classes" ? "Id" : "ClassId")} = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                await cmd.ExecuteNonQueryAsync();
            }
        }

        // Remove only modified/deleted event IDs and their dependent rows.
        // Historical events that did not change retain their row IDs and indexes.
        foreach (var id in changedEventIds.Concat(removedEventIds).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var table in new[]
                     { "EventSessionLaps", "EventSessionBreakouts", "EventSessionResults",
                       "EventSessionEntrants", "EventSessions", "EventDriverAssignments",
                       "EventClasses", "EventRankings", "Events" })
            {
                await using var cmd = connection.CreateCommand();
                cmd.Transaction = transaction;
                cmd.CommandText = $"DELETE FROM {table} WHERE EventId = $id;";
                if (table == "Events") cmd.CommandText = "DELETE FROM Events WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                await cmd.ExecuteNonQueryAsync();
            }
        }

        if (rewriteDrivers)
        foreach (var driver in settings.Drivers)
        {
            await ExecuteAsync(
                connection,
                transaction,
                """
                INSERT INTO Drivers(Id, FirstName, LastName, Nickname, DisplayName, Json)
                VALUES($id, $first, $last, $nickname, $display, $json);
                """,
                ("$id", driver.Id),
                ("$first", driver.FirstName ?? string.Empty),
                ("$last", driver.LastName ?? string.Empty),
                ("$nickname", driver.Nickname ?? string.Empty),
                ("$display", driver.DisplayName),
                ("$json", JsonSerializer.Serialize(driver, JsonOptions)));
        }

        foreach (var cls in settings.Classes.Where(c => changedClassIds.Contains(c.Id)))
        {
            await ExecuteAsync(
                connection,
                transaction,
                """
                INSERT INTO Classes(
                    Id, Name, RaceFormat, RaceMinutes, TargetLaps, MinimumLapSeconds,
                    MaxRacersPerHeat, MaxRacersPerMain, Json)
                VALUES(
                    $id, $name, $raceFormat, $raceMinutes, $targetLaps, $minimumLap,
                    $maxHeat, $maxMain, $json);
                """,
                ("$id", cls.Id),
                ("$name", cls.Name),
                ("$raceFormat", (int)cls.RaceFormat),
                ("$raceMinutes", cls.RaceMinutes),
                ("$targetLaps", cls.TargetLaps),
                ("$minimumLap", cls.MinimumLapSeconds),
                ("$maxHeat", cls.MaxRacersPerHeat),
                ("$maxMain", cls.MaxRacersPerMain),
                ("$json", JsonSerializer.Serialize(cls, JsonOptions)));

            foreach (var rule in (cls.MainRules ?? []).OrderBy(r => r.Order))
            {
                await ExecuteAsync(
                    connection,
                    transaction,
                    """
                    INSERT INTO ClassMainRules(
                        ClassId, RuleOrder, MaxRacers, BumpInsFromLower, RunCount, CountBest, Json)
                    VALUES(
                        $classId, $order, $maxRacers, $bumpIns, $runCount, $countBest, $json);
                    """,
                    ("$classId", cls.Id),
                    ("$order", rule.Order),
                    ("$maxRacers", rule.MaxRacers),
                    ("$bumpIns", rule.BumpInsFromLower),
                    ("$runCount", rule.RunCount),
                    ("$countBest", rule.CountBest),
                    ("$json", JsonSerializer.Serialize(rule, JsonOptions)));
            }
        }

        if (rewriteAssignments)
        foreach (var assignment in settings.DriverClassAssignments)
        {
            await ExecuteAsync(
                connection,
                transaction,
                """
                INSERT INTO DriverClassAssignments
                    (Id, DriverId, ClassId, TransponderId, SeedRank, Json)
                VALUES
                    ($id, $driverId, $classId, $transponder, $seed, $json);
                """,
                ("$id", assignment.Id),
                ("$driverId", assignment.DriverId),
                ("$classId", assignment.ClassId),
                ("$transponder", assignment.TransponderId ?? string.Empty),
                ("$seed", assignment.SeedRank),
                ("$json", JsonSerializer.Serialize(assignment, JsonOptions)));
        }

        // All lap inserts remain within the same atomic save transaction. Reusing
        // a prepared statement avoids compiling SQL and allocating parameters for every lap.
        await using var insertLap = connection.CreateCommand();
        insertLap.Transaction = transaction;
        insertLap.CommandText = """
            INSERT INTO EventSessionLaps
                (EventId, SessionId, Sequence, CarNumber, DriverName, LapNumber,
                 LapTimeSeconds, ElapsedSeconds, Timestamp, Source, Json)
            VALUES
                ($eventId, $sessionId, $sequence, $car, $driverName, $lapNumber,
                 $lapTime, $elapsed, $timestamp, $source, $json);
            """;
        foreach (var (parameter, type) in new (string, SqliteType)[]
        {
            ("$eventId", SqliteType.Text), ("$sessionId", SqliteType.Text),
            ("$sequence", SqliteType.Integer), ("$car", SqliteType.Integer),
            ("$driverName", SqliteType.Text), ("$lapNumber", SqliteType.Integer),
            ("$lapTime", SqliteType.Real), ("$elapsed", SqliteType.Real),
            ("$timestamp", SqliteType.Text), ("$source", SqliteType.Text), ("$json", SqliteType.Text)
        }) insertLap.Parameters.Add(parameter, type);
        insertLap.Prepare();

        foreach (var ev in settings.Events.Where(e => changedEventIds.Contains(e.Id)))
        {
            await ExecuteAsync(
                connection,
                transaction,
                """
                INSERT INTO Events
                    (Id, Name, EventDate, Status, CreatedAt, CompletedAt, Json)
                VALUES
                    ($id, $name, $date, $status, $created, $completed, $json);
                """,
                ("$id", ev.Id),
                ("$name", ev.Name),
                ("$date", ev.EventDate.ToString("yyyy-MM-dd")),
                ("$status", (int)ev.Status),
                ("$created", ev.CreatedAt.ToString("O")),
                ("$completed", ev.CompletedAt?.ToString("O")),
                ("$json", JsonSerializer.Serialize(ev, JsonOptions)));

            for (var classIndex = 0; classIndex < ev.ClassIds.Count; classIndex++)
            {
                await ExecuteAsync(
                    connection,
                    transaction,
                    "INSERT INTO EventClasses(EventId, ClassId, RunOrder) VALUES($eventId, $classId, $runOrder);",
                    ("$eventId", ev.Id),
                    ("$classId", ev.ClassIds[classIndex]),
                    ("$runOrder", classIndex + 1));
            }

            foreach (var assignment in ev.DriverAssignments)
            {
                await ExecuteAsync(
                    connection,
                    transaction,
                    """
                    INSERT INTO EventDriverAssignments
                        (Id, EventId, DriverId, ClassId, TransponderId, SeedRank, Json)
                    VALUES
                        ($id, $eventId, $driverId, $classId, $transponder, $seed, $json);
                    """,
                    ("$id", assignment.Id),
                    ("$eventId", ev.Id),
                    ("$driverId", assignment.DriverId),
                    ("$classId", assignment.ClassId),
                    ("$transponder", assignment.TransponderId ?? string.Empty),
                    ("$seed", assignment.SeedRank),
                    ("$json", JsonSerializer.Serialize(assignment, JsonOptions)));
            }

            foreach (var session in ev.Sessions)
            {
                await ExecuteAsync(
                    connection,
                    transaction,
                    """
                    INSERT INTO EventSessions
                        (Id, EventId, Name, ClassId, ClassName, SessionType, RaceFormat, TargetLaps,
                         Round, Heat, QueueOrder, RaceNumber, MainCapacity, MainLeg, MainRunCount, MainCountBest, MainSortOrder,
                         BumpInCount, BumpUpCount, BumpTargetSessionId, ProgressStatus, StartedAt, CompletedAt, Json)
                    VALUES
                        ($id, $eventId, $name, $classId, $className, $sessionType, $raceFormat, $targetLaps,
                         $round, $heat, $queueOrder, $raceNumber, $mainCapacity, $mainLeg, $mainRunCount, $mainCountBest, $mainSortOrder,
                         $bumpIn, $bumpUp, $bumpTarget, $progressStatus, $startedAt, $completedAt, $json);
                    """,
                    ("$id", session.Id),
                    ("$eventId", ev.Id),
                    ("$name", session.Name),
                    ("$classId", session.ClassId),
                    ("$className", session.ClassName),
                    ("$sessionType", (int)session.SessionType),
                    ("$raceFormat", (int)session.RaceFormat),
                    ("$targetLaps", session.TargetLaps),
                    ("$round", session.Round),
                    ("$heat", session.Heat),
                    ("$queueOrder", session.QueueOrder),
                    ("$raceNumber", session.RaceNumber),
                    ("$mainCapacity", session.MainCapacity),
                    ("$mainLeg", session.MainLeg),
                    ("$mainRunCount", session.MainRunCount),
                    ("$mainCountBest", session.MainCountBest),
                    ("$mainSortOrder", (int)session.MainSortOrder),
                    ("$bumpIn", session.BumpInCount),
                    ("$bumpUp", session.BumpUpCount),
                    ("$bumpTarget", session.BumpTargetSessionId ?? string.Empty),
                    ("$progressStatus", (int)session.ProgressStatus),
                    ("$startedAt", session.StartedAt?.ToString("O")),
                    ("$completedAt", session.CompletedAt?.ToString("O")),
                    ("$json", JsonSerializer.Serialize(session, JsonOptions)));

                foreach (var entrant in session.Entrants)
                {
                    await ExecuteAsync(
                        connection,
                        transaction,
                        """
                        INSERT INTO EventSessionEntrants
                            (EventId, SessionId, CarNumber, DriverId, DriverName, Nickname,
                             TransponderId, SeedRank, Json)
                        VALUES
                            ($eventId, $sessionId, $car, $driverId, $driverName, $nickname,
                             $transponder, $seed, $json);
                        """,
                        ("$eventId", ev.Id),
                        ("$sessionId", session.Id),
                        ("$car", entrant.CarNumber),
                        ("$driverId", entrant.DriverId),
                        ("$driverName", entrant.DriverName),
                        ("$nickname", entrant.Nickname ?? string.Empty),
                        ("$transponder", entrant.TransponderId ?? string.Empty),
                        ("$seed", entrant.SeedRank),
                        ("$json", JsonSerializer.Serialize(entrant, JsonOptions)));
                }

                foreach (var result in session.Results)
                {
                    await ExecuteAsync(
                        connection,
                        transaction,
                        """
                        INSERT INTO EventSessionResults
                            (EventId, SessionId, CarNumber, Position, DriverName, Json)
                        VALUES
                            ($eventId, $sessionId, $car, $position, $driverName, $json);
                        """,
                        ("$eventId", ev.Id),
                        ("$sessionId", session.Id),
                        ("$car", result.CarNumber),
                        ("$position", result.Position),
                        ("$driverName", result.DriverName),
                        ("$json", JsonSerializer.Serialize(result, JsonOptions)));
                }

                insertLap.Parameters["$eventId"].Value = ev.Id;
                insertLap.Parameters["$sessionId"].Value = session.Id;
                foreach (var lap in session.Laps)
                {
                    insertLap.Parameters["$sequence"].Value = lap.Sequence;
                    insertLap.Parameters["$car"].Value = lap.CarNumber;
                    insertLap.Parameters["$driverName"].Value = (object?)lap.DriverName ?? DBNull.Value;
                    insertLap.Parameters["$lapNumber"].Value = lap.LapNumber;
                    insertLap.Parameters["$lapTime"].Value = lap.LapTime.TotalSeconds;
                    insertLap.Parameters["$elapsed"].Value = lap.Elapsed.TotalSeconds;
                    insertLap.Parameters["$timestamp"].Value = lap.Timestamp.ToString("O");
                    insertLap.Parameters["$source"].Value = (object?)lap.Source ?? DBNull.Value;
                    insertLap.Parameters["$json"].Value = JsonSerializer.Serialize(lap, JsonOptions);
                    await insertLap.ExecuteNonQueryAsync();
                }

                foreach (var breakout in session.Breakouts)
                {
                    await ExecuteAsync(
                        connection,
                        transaction,
                        """
                        INSERT INTO EventSessionBreakouts
                            (EventId, SessionId, Sequence, CarNumber, DriverName, AttemptedLapNumber,
                             LapTimeSeconds, MinimumLapSeconds, Timestamp, Source, Json)
                        VALUES
                            ($eventId, $sessionId, $sequence, $car, $driverName, $attemptedLap,
                             $lapTime, $minimumLap, $timestamp, $source, $json);
                        """,
                        ("$eventId", ev.Id),
                        ("$sessionId", session.Id),
                        ("$sequence", breakout.Sequence),
                        ("$car", breakout.CarNumber),
                        ("$driverName", breakout.DriverName),
                        ("$attemptedLap", breakout.AttemptedLapNumber),
                        ("$lapTime", breakout.LapTime.TotalSeconds),
                        ("$minimumLap", breakout.MinimumLapTime.TotalSeconds),
                        ("$timestamp", breakout.Timestamp.ToString("O")),
                        ("$source", breakout.Source),
                        ("$json", JsonSerializer.Serialize(breakout, JsonOptions)));
                }
            }

            foreach (var ranking in ev.Rankings)
            {
                await ExecuteAsync(
                    connection,
                    transaction,
                    """
                    INSERT INTO EventRankings
                        (EventId, ClassId, DriverId, Rank, DriverName, Json)
                    VALUES
                        ($eventId, $classId, $driverId, $rank, $driverName, $json);
                    """,
                    ("$eventId", ev.Id),
                    ("$classId", ranking.ClassId),
                    ("$driverId", ranking.DriverId),
                    ("$rank", ranking.Rank),
                    ("$driverName", ranking.DriverName),
                    ("$json", JsonSerializer.Serialize(ranking, JsonOptions)));
            }
        }

        if (rewriteSeries)
        foreach (var series in settings.Series)
        {
            await ExecuteAsync(
                connection,
                transaction,
                """
                INSERT INTO Series(Id, Name, StartDate, EndDate, PointsCsv, Json)
                VALUES($id, $name, $startDate, $endDate, $points, $json);
                """,
                ("$id", series.Id),
                ("$name", series.Name),
                ("$startDate", series.StartDate.ToString("yyyy-MM-dd")),
                ("$endDate", series.EndDate.ToString("yyyy-MM-dd")),
                ("$points", series.PointsCsv ?? string.Empty),
                ("$json", JsonSerializer.Serialize(series, JsonOptions)));

            foreach (var eventId in series.EventIds.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                await ExecuteAsync(
                    connection,
                    transaction,
                    "INSERT INTO SeriesEvents(SeriesId, EventId) VALUES($seriesId, $eventId);",
                    ("$seriesId", series.Id),
                    ("$eventId", eventId));
            }
        }

        transaction.Commit();
        try { await DataProtectionService.BackupAsync(DatabasePath,_backupDirectory); }
        catch (Exception ex) { AppCrashLogger.Log("Automatic database backup",ex); }
    }

    private static (bool Drivers, bool Assignments, bool Series, HashSet<string> ChangedClasses, string[] RemovedClasses,
        HashSet<string> ChangedEvents, string[] RemovedEvents) CompareState(string? previous, AppSettings settings)
    {
        JsonDocument? document = null;
        if (!string.IsNullOrEmpty(previous))
            try { document = JsonDocument.Parse(previous); }
            catch (JsonException) { }
        using (document)
        {
            var root = document?.RootElement ?? default;
            bool Changed<T>(string property, T current) =>
                root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(property, out var old) ||
                !string.Equals(old.GetRawText(), JsonSerializer.Serialize(current, JsonOptions), StringComparison.Ordinal);
            (HashSet<string> Changed, string[] Removed) Diff<T>(string property, IEnumerable<T> values, Func<T,string> idOf)
            {
                var oldItems = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(property, out var array) &&
                    array.ValueKind == JsonValueKind.Array)
                    foreach (var item in array.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("Id", out var id) &&
                            id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 } value)
                            oldItems[value] = item;
                var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var currentIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in values)
                {
                    var id = idOf(item);
                    currentIds.Add(id);
                    // New items are known to have changed; do not serialize them
                    // to a temporary JSON document just to establish that fact.
                    if (!oldItems.TryGetValue(id, out var old) ||
                        !JsonElement.DeepEquals(old, JsonSerializer.SerializeToElement(item, JsonOptions)))
                        changed.Add(id);
                }
                return (changed, oldItems.Keys.Where(id => !currentIds.Contains(id)).ToArray());
            }
            var classes = Diff("Classes", settings.Classes, c => c.Id);
            var events = Diff("Events", settings.Events, e => e.Id);
            return (Changed("Drivers", settings.Drivers), Changed("DriverClassAssignments", settings.DriverClassAssignments),
                Changed("Series", settings.Series), classes.Changed, classes.Removed, events.Changed, events.Removed);
        }
    }

    public async Task<string> GetDatabaseSummaryAsync()
    {
        await InitializeAsync();

        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();

        var counts = new List<string>();
        foreach (var table in new[]
                 {
                     "Drivers", "Classes", "ClassMainRules", "DriverClassAssignments", "Events",
                     "EventSessions", "EventSessionLaps", "EventSessionBreakouts",
                     "Series", "PracticeStints", "PracticeLaps"
                 })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {table};";
            var count = Convert.ToInt64(await command.ExecuteScalarAsync() ?? 0L);
            counts.Add($"{table}={count}");
        }

        return string.Join(", ", counts);
    }

    private static async Task EnsureColumnAsync(
        SqliteConnection connection,
        string table,
        string column,
        string definition)
    {
        await using var query = connection.CreateCommand();
        query.CommandText = $"PRAGMA table_info({table});";

        await using var reader = await query.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(
                    reader.GetString(1),
                    column,
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        await reader.DisposeAsync();

        await using var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
        await alter.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;

        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);

        await command.ExecuteNonQueryAsync();
    }
}
