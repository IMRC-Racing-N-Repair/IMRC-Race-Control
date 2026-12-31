using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using IMRCRaceControl.Models;
using IMRCRaceControl.Services;
using Microsoft.Data.Sqlite;

internal static class LiveTimeImportChecks
{
    internal static int Run()
    {
        var folder=Path.Combine(Path.GetTempPath(),"imrc-livetime-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var checks=0;
        void Check(bool condition,string what)
        {
            if(!condition)throw new Exception("LiveTime import: "+what);
            checks++;
        }
        try
        {
            var fixture=Path.Combine(folder,"source.db");
            var reference=Path.Combine(folder,"reference.db");
            var mask=RandomNumberGenerator.GetBytes(1024);
            CreateFixture(fixture,false);
            CreateFixture(reference,true);
            var original=File.ReadAllBytes(fixture);
            var plain=LiveTimeBackupReader.Read(fixture);
            Check(RaceImportDetector.Inspect(fixture).Format == RaceImportFormat.LiveTime,
                "automatic detector recognizes plain LiveTime SQLite");
            Check(plain.SchemaVersion==193 && plain.Drivers.Count==2 && plain.Classes.Count==1,"recognizes active roster");
            Check(plain.Entries.First(e=>e.DriverId==1).Transponders=="1234567;2345678","keeps primary and additional transponders");
            Check(plain.Events==2 && plain.Laps==2 && plain.PracticeLaps==1,"reports history without importing it");
            Check(original.SequenceEqual(File.ReadAllBytes(fixture)),"plain database remains unchanged");

            var sourceClass = plain.Classes.Single();
            Check(sourceClass.Timing is { QualSeconds: 240, MainFormat: 2, MainLaps: 60, MainCapacity: 8 },
                "uses settings from the latest event for each class");
            var setupClass = new ClassDefinition { Name = sourceClass.Name, MinimumLapSeconds = 5 };
            var settings = LiveTimeRosterMerge.Preview(plain, [], [setupClass], [],
                selection: LiveTimeRosterSelection.ClassSettings);
            var change = settings.ClassUpdates.Single();
            Check(setupClass.MinimumLapSeconds == 5 && setupClass.RaceMinutes == 5,
                "preview does not modify an existing class");
            change.After.ApplyTo(setupClass);
            Check(setupClass.MinimumLapSeconds == 3.5 && setupClass.RaceMinutes == 4 &&
                setupClass.MainRaceFormat == RaceFormat.Laps && setupClass.MainTargetLaps == 60 &&
                setupClass.MaxRacersPerHeat == 10 && setupClass.MainRules[0].MaxRacers == 8 &&
                setupClass.QualStartStyle == StartStyle.IndividualCrossing && setupClass.RaceStartStyle == StartStyle.Tone,
                "applies independently stored qualifying and mains settings");
            Check(!LiveTimeRosterMerge.Preview(plain, [], [setupClass], [],
                selection: LiveTimeRosterSelection.ClassSettings).HasChanges, "reimporting the same settings is a no-op");
            change.Before.ApplyTo(setupClass);
            Check(setupClass.MinimumLapSeconds == 5 && setupClass.MainRaceFormat is null && setupClass.MainRules[0].MaxRacers == 19,
                "settings snapshot can restore the original class after a failed save");

            var encrypted = Path.Combine(folder, "encrypted # fixture.db");
            var password = "sample import password"u8.ToArray();
            CreateEncryptedFixture(encrypted, password, "sqlcipher", "legacy", 4);
            Check(RaceImportDetector.Inspect(encrypted).Format == RaceImportFormat.LiveTime,
                "automatic detector offers the unlock flow for SQLCipher LiveTime backup");
            var encryptedBytes = File.ReadAllBytes(encrypted);
            var needsPassword = false;
            try { LiveTimeBackupReader.ReadImportRoster(encrypted); }
            catch (LiveTimeBackupPasswordRequiredException) { needsPassword = true; }
            Check(needsPassword, "encrypted .db prompts for its key");
            var plainRoster = LiveTimeBackupReader.ReadImportRoster(fixture);
            var encryptedRoster = LiveTimeBackupReader.ReadEncryptedRoster(encrypted, password);
            Check(plainRoster.Drivers.SequenceEqual(encryptedRoster.Drivers) &&
                plainRoster.Classes.SequenceEqual(encryptedRoster.Classes) &&
                plainRoster.Entries.SequenceEqual(encryptedRoster.Entries) &&
                plainRoster.Events == 0 && encryptedRoster.Laps == 0,
                "both import paths supply the same roster without reading race history");
            var countsRoster = encryptedRoster with
            {
                Entries = [.. encryptedRoster.Entries, new(1, 2, "01234567")],
                RentalNumbers = ["03456789"]
            };
            Check(LiveTimeRosterMerge.CountPersonalTransponders(countsRoster) == 2,
                "category count deduplicates personal transponders and excludes known rentals");
            var unlocked = LiveTimeBackupReader.ReadEncryptedImport(encrypted, password);
            Check(unlocked.Roster.Drivers.SequenceEqual(plain.Drivers) && unlocked.Roster.Entries.SequenceEqual(plain.Entries),
                "original encrypted .db opens directly with its password");
            var salt = encryptedBytes.AsSpan(0, 16);
            var raw = Rfc2898DeriveBytes.Pbkdf2(password, salt, 256000, HashAlgorithmName.SHA512, 32);
            var scopedKey = Encoding.ASCII.GetBytes("x'" + Convert.ToHexString(raw) + Convert.ToHexString(salt) + "'");
            Check(LiveTimeBackupReader.ReadEncryptedImport(encrypted, scopedKey).Roster.Entries.SequenceEqual(plain.Entries),
                "database-specific raw key opens the same encrypted backup");
            var wrongPassword = false;
            try { LiveTimeBackupReader.ReadEncryptedImport(encrypted, "incorrect"u8.ToArray()); }
            catch (InvalidDataException) { wrongPassword = true; }
            Check(wrongPassword, "wrong password rejects the backup");
            var tampered = Path.Combine(folder, "tampered.db");
            var altered = encryptedBytes.ToArray();
            altered[altered.Length - 1000] ^= 0xff;
            File.WriteAllBytes(tampered, altered);
            var badPage = false;
            try { LiveTimeBackupReader.ReadEncryptedImport(tampered, password); }
            catch (InvalidDataException) { badPage = true; }
            Check(badPage, "page authentication rejects a corrupted encrypted backup");
            Check(encryptedBytes.SequenceEqual(File.ReadAllBytes(encrypted)) && !File.Exists(encrypted+"-wal") &&
                !File.Exists(encrypted+"-shm") && !File.Exists(encrypted+"-journal"), "opening a backup never changes it or creates sidecars");

            // Exercise both supported modern LiveTime schemas with real history.
            foreach (var schema in new[] { 325, 327 })
            {
                var modernPath = Path.Combine(folder, $"history-schema-{schema}.db");
                var modernSql = LargeHistorySql.Split("PRAGMA journal_mode=OFF;", StringSplitOptions.None)[0]
                    .Replace("SET [Database]=325", $"SET [Database]={schema}");
                CreateEncryptedFixture(modernPath, password, "sqlcipher", "legacy", 4, modernSql);
                var modern = LiveTimeBackupReader.ReadEncryptedImport(modernPath, password);
                Check(modern.Roster.SchemaVersion == schema &&
                    modern.Venues.Any(v => v.Name == "Large test venue") &&
                    modern.History.Single().Races.Single().Entries.Single().Laps.Count == 2,
                    $"schema {schema} retains completed race results, laps and venue");
                var modernRoster = LiveTimeRosterMerge.Preview(modern.Roster, [], [], []);
                var modernIds = modern.History.Select(x => x.SourceId).ToList();
                var modernEvents = LiveTimeHistoryMerge.Preview(modern, modernIds, [], modernRoster, includeLaps:true);
                Check(modernEvents.Single().Sessions.Single().Laps.Count == 2 &&
                    LiveTimeHistoryMerge.Preview(modern, modernIds, modernEvents, modernRoster, includeLaps:true).Count == 0,
                    $"schema {schema} imports historical laps without duplicates");
            }

            // Run a genuine near-1 GiB SQLCipher 4 database on release CI.
            // Padding is synthetic only; actual schema-327 venues, results and laps
            // are read via the same encrypted connection as a track operator uses.
            if (Environment.GetEnvironmentVariable("IMRC_LIVETIME_LARGE_TEST") == "1")
            {
                var largePath = Path.Combine(folder, "large synthetic encrypted.db");
                CreateEncryptedFixture(largePath, password, "sqlcipher", "legacy", 4, LargeHistorySql.Replace("SET [Database]=325","SET [Database]=327"));
                var largeSize = new FileInfo(largePath).Length;
                Check(largeSize > 576655360L && largeSize <= LiveTimeBackupReader.MaxEncryptedBytes,
                    "real encrypted fixture exceeds the former ceiling and the reported 550 MiB file, within 1 GiB");
                Check(RaceImportDetector.Inspect(largePath).Format == RaceImportFormat.LiveTime,
                    "large encrypted source is routed directly to the unlock flow");
                var beforeHash = HashFile(largePath);
                var largeSource = LiveTimeBackupReader.ReadEncryptedImport(largePath, password);
                Check(largeSource.Roster.SchemaVersion == 327 && largeSource.Roster.Drivers.Count == 2 &&
                    largeSource.Roster.Classes.Count == 1 && largeSource.Roster.Laps == 2,
                    "near-1 GiB encrypted source preserves roster and history counts");
                Check(largeSource.Venues.Any(v => v.Name == "Large test venue") &&
                    largeSource.History.Single().Races.Single().Entries.Single().Laps.Count == 2,
                    "large encrypted source preserves venue, race, driver result and scored laps");
                var largeRoster = LiveTimeRosterMerge.Preview(largeSource.Roster, [], [], []);
                var largeIds = largeSource.History.Select(x => x.SourceId).ToList();
                var largeEvents = LiveTimeHistoryMerge.Preview(largeSource, largeIds, [], largeRoster, includeLaps:true);
                Check(largeEvents.Count == 1 && largeEvents[0].Sessions.Count == 1 &&
                    largeEvents[0].Sessions[0].Laps.Count == 2,
                    "large encrypted historical results are accepted by the selective import planner");
                Check(beforeHash.SequenceEqual(HashFile(largePath)) && !File.Exists(largePath+"-wal") &&
                    !File.Exists(largePath+"-shm") && !File.Exists(largePath+"-journal"),
                    "large source stays byte-identical and no SQLite sidecars are written");
                Console.WriteLine($"PASS: real {largeSize:N0}-byte SQLCipher 4 fixture, schema-327 roster, venue, race results and laps; source hash unchanged.");
                File.Delete(largePath);

                // The exact exclusive error threshold is exercised without
                // generating another gigabyte of genuine encrypted rows.
                var boundary = Path.Combine(folder, "size-boundary.db");
                using (var file = File.Create(boundary))
                {
                    file.Write(RandomNumberGenerator.GetBytes(16));
                    file.SetLength(LiveTimeBackupReader.MaxEncryptedBytes);
                }
                Check(RaceImportDetector.Inspect(boundary).Format == RaceImportFormat.LiveTime,
                    "a page-aligned potential backup of exactly 1 GiB reaches unlock");
                using (var file = File.OpenWrite(boundary)) file.SetLength(LiveTimeBackupReader.MaxEncryptedBytes + 4096);
                var tooLarge = RaceImportDetector.Inspect(boundary);
                Check(tooLarge.Format == RaceImportFormat.Unknown && tooLarge.Notes.Any(n=>n.Contains("1 GiB")),
                    "one page above 1 GiB gives a specific size error");
                var overLimitRejected = false;
                try { LiveTimeBackupReader.ReadEncryptedRoster(boundary, password); }
                catch (InvalidDataException ex) { overLimitRejected = ex.Message.Contains("1 GiB"); }
                Check(overLimitRejected, "manual unlock enforces the same size limit");
                File.Delete(boundary);
                Console.WriteLine("PASS: exact 1 GiB detector boundary and oversized manual unlock rejection.");
            }

            var rc4 = Path.Combine(folder, "rc4 fixture.db");
            CreateEncryptedFixture(rc4, password, "rc4", "legacy_page_size", 512);
            Check(RaceImportDetector.Inspect(rc4).Format == RaceImportFormat.LiveTime,
                "automatic detector offers the unlock flow for legacy RC4 backup");
            var rc4Bytes = File.ReadAllBytes(rc4);
            var rc4Roster = LiveTimeBackupReader.ReadEncryptedRoster(rc4, password);
            Check(rc4Roster.Drivers.SequenceEqual(plainRoster.Drivers) &&
                rc4Roster.Classes.SequenceEqual(plainRoster.Classes) &&
                rc4Roster.Entries.SequenceEqual(plainRoster.Entries), "same password imports the legacy RC4 roster");
            var rc4WrongPassword = false;
            try { LiveTimeBackupReader.ReadEncryptedRoster(rc4, "incorrect"u8.ToArray()); }
            catch (InvalidDataException) { rc4WrongPassword = true; }
            Check(rc4WrongPassword && rc4Bytes.SequenceEqual(File.ReadAllBytes(rc4)) &&
                !File.Exists(rc4+"-wal") && !File.Exists(rc4+"-shm") && !File.Exists(rc4+"-journal"),
                "RC4 rejects a wrong password and leaves the original backup unchanged");

            var codedPath=Path.Combine(folder,"coded.db");
            var codedRef=Path.Combine(folder,"coded-reference.db");
            WriteLegacy(fixture,codedPath,mask);
            WriteLegacy(reference,codedRef,mask);
            var encoded=File.ReadAllBytes(codedPath);
            var decoded=LiveTimeBackupReader.Read(codedPath,codedRef);
            Check(decoded.Drivers.SequenceEqual(plain.Drivers) && decoded.Entries.SequenceEqual(plain.Entries),"reference opens a populated legacy backup");
            Check(encoded.SequenceEqual(File.ReadAllBytes(codedPath)),"legacy database remains unchanged");
            var padded=LiveTimeBackupReader.Read(codedRef);
            Check(padded.Classes.SequenceEqual(plain.Classes),"legacy backup with unused pages opens without reference");

            var wrong=Path.Combine(folder,"wrong.db");
            WriteLegacy(reference,wrong,RandomNumberGenerator.GetBytes(1024));
            var corrupt=Path.Combine(folder,"corrupt.db");
            var bad=encoded.ToArray();
            bad[100]^=255;
            File.WriteAllBytes(corrupt,bad);
            var rejected=false;
            try{LiveTimeBackupReader.Read(corrupt,codedRef);}
            catch(InvalidDataException){rejected=true;}
            Check(rejected,"corrupt database is rejected");
            rejected=false;
            try{LiveTimeBackupReader.Read(corrupt,wrong);}
            catch(InvalidDataException){rejected=true;}
            Check(rejected,"unmatched reference cannot accept damaged data");

            var existingDriver=new DriverProfile {FirstName="Casey",LastName="Lane"};
            var existingClass=new ClassDefinition {Name="Stock",RaceMinutes=7};
            var existingEntry=new DriverClassAssignment
            {
                DriverId=existingDriver.Id,ClassId=existingClass.Id,TransponderId="1234567"
            };
            var plan=LiveTimeRosterMerge.Preview(decoded,[existingDriver],[existingClass],[existingEntry],["3456789"]);
            Check(plan.MatchedDrivers==1 && plan.MatchedClasses==1 && plan.Drivers.Count==1,"matches known racer and class without replacing them");
            Check(existingEntry.TransponderId=="1234567" && existingClass.RaceMinutes==7,"preserves existing settings and assignment");
            Check(plan.Assignments.Single().TransponderId=="" && plan.Issues.Count==2,"flags the conflict and skips rental transponder");
            var clean=LiveTimeRosterMerge.Preview(decoded,[],[],[]);
            var again=LiveTimeRosterMerge.Preview(decoded,clean.Drivers,clean.Classes,clean.Assignments);
            var driversOnly = LiveTimeRosterMerge.Preview(decoded, [], [], [], selection: LiveTimeRosterSelection.Drivers);
            Check(driversOnly.Drivers.Count == 2 && driversOnly.Classes.Count == 0 && driversOnly.Assignments.Count == 0,
                "drivers-only selection cannot add classes or assignments");
            var classesOnly = LiveTimeRosterMerge.Preview(decoded, [], [], [], selection: LiveTimeRosterSelection.Classes);
            Check(classesOnly.Classes.Count == 1 && classesOnly.Drivers.Count == 0 && classesOnly.Assignments.Count == 0,
                "classes-only selection cannot add drivers or assignments");
            var membershipsOnly = LiveTimeRosterMerge.Preview(decoded, clean.Drivers, clean.Classes, [],
                selection: LiveTimeRosterSelection.ClassAssignments);
            Check(membershipsOnly.Assignments.Count == 2 && membershipsOnly.Assignments.All(a => a.TransponderId == ""),
                "class memberships can be imported without tag numbers");
            var missing = LiveTimeRosterMerge.Preview(decoded, [], [], [],
                selection: LiveTimeRosterSelection.ClassAssignments | LiveTimeRosterSelection.Transponders);
            Check(!missing.HasChanges && missing.SkippedMissingAssignments == 2,
                "assignment selection cannot silently create unselected drivers or classes");
            var tagsOnly = LiveTimeRosterMerge.Preview(decoded, clean.Drivers, clean.Classes, membershipsOnly.Assignments,
                selection: LiveTimeRosterSelection.Transponders);
            Check(tagsOnly.Assignments.Count == 0 && tagsOnly.TagFills.Count == 2 &&
                membershipsOnly.Assignments.All(a => a.TransponderId == ""),
                "tags-only preview fills blank assignments without creating or mutating records");
            var tagsMissingAssignment = LiveTimeRosterMerge.Preview(decoded, clean.Drivers, clean.Classes, [],
                selection: LiveTimeRosterSelection.Transponders);
            Check(!tagsMissingAssignment.HasChanges && tagsMissingAssignment.SkippedMissingAssignments == 2,
                "tags-only selection does not create missing class memberships");
            var tagsAlreadyAssigned = LiveTimeRosterMerge.Preview(decoded, [existingDriver], [existingClass], [existingEntry],
                selection: LiveTimeRosterSelection.Transponders);
            Check(!tagsAlreadyAssigned.HasChanges && existingEntry.TransponderId == "1234567",
                "tags-only selection preserves existing personal transponders");
            Check(!LiveTimeRosterMerge.Preview(decoded, [], [], [], selection: LiveTimeRosterSelection.None).HasChanges,
                "no selected category results in no writes");
            Check(clean.Classes.Single().MinimumLapSeconds==3.5 && !again.HasChanges,"class minimum lap time and repeat import are stable");
            var sourceRental=LiveTimeRosterMerge.Preview(decoded with { RentalNumbers=["3456789"] },[],[],[]);
            Check(sourceRental.Assignments.Any(a=>a.TransponderId=="") && sourceRental.Issues.Count==1,"does not convert source rentals to personal tags");
            var sameName=LiveTimeRosterMerge.Preview(decoded,[existingDriver],[],[]);
            Check(sameName.Drivers.Count==1 && sameName.Issues.Count==1,"does not match on name alone");
            var raceAt = DateTimeOffset.Parse("2025-08-03T12:00:00Z");
            var sourceEvent = new LiveTimeEventHistory(1, Guid.NewGuid(), "Event A", raceAt, raceAt.AddHours(4),
                [new(1, Guid.NewGuid(), 1, "Main", 2, 1, 2, 1, 1, "A", 1, 1, 2, 1, 300, 0, 3.5, raceAt, raceAt.AddMinutes(5),
                    [new(1, 1, 1, 2, 1, 5.5, 5.5, 5.5, 0, 0, 0, false, true, false, "1234567",
                        [new(1, 1, 5.5, 5.5, raceAt.AddSeconds(5.5))])])]);
            sourceEvent = sourceEvent with { Track = new TrackProfile { Id = "livetime-track-home", Name = "Home" } };
            var otherEvent = sourceEvent with { SourceId = Guid.NewGuid(), Name = "Event B",
                Track = new TrackProfile { Id = "livetime-track-away", Name = "Away" } };
            var emptyEvent = sourceEvent with { SourceId = Guid.NewGuid(), Name = "Event with no races", Races = [] };
            var archive = new LiveTimeImportSource(decoded, [sourceEvent, otherEvent, emptyEvent]);
            Check(LiveTimeHistoryMerge.Preview(archive, [emptyEvent.SourceId], [], clean, includeLaps:true)
                .Single().Sessions.Count == 0, "preserves closed events that have no completed races");
            var justOne = LiveTimeHistoryMerge.Preview(archive, [sourceEvent.SourceId], [], clean, includeLaps:true);
            var race = justOne.Single().Sessions.Single();
            Check(justOne[0].Name=="Event A" && race.ProgressStatus==EventSessionStatus.Completed &&
                race.Results.Single().Position==2 && race.Results[0].Status=="DNF" && race.Laps.Single().LapTime.TotalSeconds==5.5,
                "selected completed event retains source position, status and lap time");
            var deferredReview = new LiveTimeImportReview(new Dictionary<string,LiveTimeDecision>(), new Dictionary<string,string>());
            var deferredHistory = LiveTimeReviewedHistory.Events(archive, [sourceEvent.SourceId], [], clean,
                new Dictionary<string,TrackProfile?>(), new TrackProfile(), deferredReview, deferLaps:true);
            var deferredRace = deferredHistory.Events.Single().Sessions.Single();
            Check(deferredRace.Laps.Count == 0 && deferredHistory.LapCount([deferredRace]) == 1,
                "review preview counts a lap without constructing it");
            deferredHistory.MaterializeDeferredLaps(default);
            Check(deferredRace.Laps.SequenceEqual(race.Laps), "deferred review produces exactly the same scored lap and DNF finish flag");
            var summaries = LiveTimeHistoryMerge.Preview(archive, [otherEvent.SourceId], [], clean, includeLaps:false);
            Check(summaries.Single().Sessions.Single().Results.Count==1 && summaries[0].Sessions[0].Laps.Count==0,
                "results-only history selection excludes individual laps");
            Check(LiveTimeHistoryMerge.Preview(archive, [sourceEvent.SourceId], justOne, clean, includeLaps:true).Count==0,
                "events already imported are not overwritten or duplicated");
            var savedTrack = new TrackProfile { Id = "local-home", Name = " Home " };
            var withTrack = LiveTimeHistoryMerge.Preview(archive, [sourceEvent.SourceId, otherEvent.SourceId], [], clean,
                includeLaps:true, savedTrack:savedTrack);
            Check(withTrack.Single(e => e.Name == "Event A").Track?.Id == savedTrack.Id &&
                withTrack.Single(e => e.Name == "Event B").Track?.Id == "livetime-track-away",
                "matches the saved venue and keeps other imported venues distinct");
            justOne[0].Track = null;
            var links = LiveTimeHistoryMerge.MissingTrackLinks(archive, [sourceEvent.SourceId], justOne, savedTrack);
            Check(links.Single().Event == justOne[0] && links[0].Track.Id == savedTrack.Id &&
                LiveTimeHistoryMerge.Preview(archive, [sourceEvent.SourceId], justOne, clean, includeLaps:true).Count == 0,
                "reimport restores missing venue without duplicating history");
            justOne[0].Track = new TrackProfile { Id = "manual" };
            Check(LiveTimeHistoryMerge.MissingTrackLinks(archive, [sourceEvent.SourceId], justOne, savedTrack).Count == 0,
                "never replaces a previously assigned venue");
            var venueFixture = Path.Combine(folder, "venues.db");
            CreateFixture(venueFixture, false);
            using (var venueDb = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = venueFixture, Pooling = false }.ToString()))
            {
                venueDb.Open();
                using var sql = venueDb.CreateCommand();
                sql.CommandText = """
                    UPDATE SystemVersion SET [Database]=325;
                    CREATE TABLE Track (LID INTEGER PRIMARY KEY, GUID TEXT, Name TEXT);
                    INSERT INTO Track VALUES
                        (1,'da742296-3726-441f-9286-19723f08c45e','Home'),
                        (2,'0e563a18-df67-4581-b2fb-3fdd445d1850','Away'),
                        (3,'0ac96e91-c8a6-4285-8b81-8f67b6340e30','No events yet');
                    ALTER TABLE Event ADD COLUMN TrackLID INTEGER;
                    UPDATE Event SET TrackLID=LID;
                    INSERT INTO Event VALUES (3,1,'2025-03-02',NULL);
                    CREATE TABLE EventRegistration (LID INTEGER PRIMARY KEY, EventLID INTEGER, DriverLID INTEGER, RaceClassLID INTEGER, IsRegistered INTEGER);
                    INSERT INTO EventRegistration VALUES (1,1,1,1,1),(2,2,2,1,1),(3,1,2,1,0),(4,3,2,1,1);
                    """;
                sql.ExecuteNonQuery();
            }
            var allVenues = LiveTimeBackupReader.ReadImport(venueFixture);
            var homeVenue = allVenues.Venues.Single(v => v.Name == "Home");
            var awayVenue = allVenues.Venues.Single(v => v.Name == "Away");
            var unusedVenue = allVenues.Venues.Single(v => v.Name == "No events yet");
            Check(allVenues.Venues.Count == 4 && unusedVenue.EventIds.Count == 0 &&
                allVenues.Venues.Single(v => v.Track is null).EventIds.SetEquals([3L]),
                "finds named tracks without races and separates events without a track");
            allVenues = allVenues with { History = [sourceEvent with { Track = homeVenue.Track },
                otherEvent with { LocalId = 2, Track = awayVenue.Track }] };
            var scopedHome = LiveTimeVenueSelection.Scope(allVenues, new HashSet<string> { homeVenue.Id });
            Check(scopedHome.History.Single().SourceId == sourceEvent.SourceId &&
                scopedHome.Roster.Drivers.Single().LocalId == 1 &&
                scopedHome.Roster.Entries.Single().Transponders == "1234567;2345678" &&
                scopedHome.Roster.Classes.Single().Timing?.QualSeconds == 300,
                "uses only active registrations, personal tags, events and class settings at the selected venue");
            var scopeBoth = LiveTimeVenueSelection.Scope(allVenues, new HashSet<string> { homeVenue.Id, awayVenue.Id });
            Check(scopeBoth.Roster.Classes.Count == 1 && scopeBoth.Roster.Entries.Count == 2 &&
                scopeBoth.History.Count == 2 && scopeBoth.Roster.Classes.Single().Timing?.QualSeconds == 240,
                "combines selections without duplicating a class and uses the latest selected class setup");
            var noDrivers = LiveTimeVenueSelection.FilterRoster(scopedHome.Roster, new HashSet<long>(), null);
            var eventsOnly = LiveTimeHistoryMerge.Preview(scopedHome, [sourceEvent.SourceId], [],
                LiveTimeRosterMerge.Preview(noDrivers, [], [], []), true);
            Check(noDrivers.Drivers.Count == 0 && noDrivers.Entries.Count == 0 &&
                eventsOnly.Single().Sessions.Single().Entrants.Single().DriverName == "Casey Lane",
                "excluding roster drivers keeps original entrants in selected completed results");
            Check(IMRCRaceControl.Core.TrackRecords.Calculate(homeVenue.Track!, eventsOnly,
                [new ClassDefinition { Id = "unrelated", Name = "Other venue's class" }], includeUnracedClasses: false)
                .All(c => c.Id != "unrelated"), "an imported venue's record view excludes unrelated classes");
            var newTrack = LiveTimeHistoryMerge.NewTracks(allVenues, [unusedVenue.Id], [], savedTrack).Single();
            Check(newTrack.Id == unusedVenue.Id && !LiveTimeHistoryMerge.NewTracks(allVenues,
                [newTrack.Id, homeVenue.Id], [newTrack], savedTrack).Any(),
                "saves a selected venue even without events and never duplicates it or the matched home track");
            var shared = allVenues with { Roster = allVenues.Roster with
                { Entries = [..allVenues.Roster.Entries.Where(e => e.DriverId == 1), new(2, 1, "1234567")] } };
            var selectedShared = LiveTimeVenueSelection.Scope(shared, new HashSet<string> { homeVenue.Id });
            Check(LiveTimeRosterMerge.Preview(selectedShared.Roster, [], [], []).Assignments.Single().TransponderId == "2345678",
                "a shared tag stays excluded when its other driver races at an unselected venue");
            var reviewDriver = new DriverProfile { FirstName="Casey", LastName="Lane", Nickname="Saved nickname" };
            var reviewClass = new ClassDefinition { Name="Stock" };
            var reviewAssignment = new DriverClassAssignment { DriverId=reviewDriver.Id, ClassId=reviewClass.Id, TransponderId="1234567" };
            var reviewRoster = decoded with { Drivers = decoded.Drivers.Where(d=>d.LocalId==1).ToList(),
                Entries = decoded.Entries.Where(e=>e.DriverId==1).ToList() };
            var reviewChoices = new Dictionary<string,LiveTimeDecision>();
            var savedLinks = new Dictionary<string,string>();
            var unresolved = new LiveTimeImportReview(reviewChoices,savedLinks);
            var unattended = LiveTimeRosterMerge.PreviewReviewed(reviewRoster,[reviewDriver],[reviewClass],[reviewAssignment],
                null,LiveTimeRosterSelection.All,false,unresolved);
            Check(unresolved.Pending.Select(m=>m.Kind).ToHashSet().SetEquals(["Driver","Class","Class assignment"]) &&
                !unattended.HasChanges, "review detects matches without writing or automatically duplicating them");
            foreach (var conflict in unresolved.Pending)
                reviewChoices[conflict.Key] = new(LiveTimeConflictAction.Merge,conflict.Matches.Single().Id);
            var accepted = new LiveTimeImportReview(reviewChoices,savedLinks);
            var mergedRoster = LiveTimeRosterMerge.PreviewReviewed(reviewRoster,[reviewDriver],[reviewClass],[reviewAssignment],
                null,LiveTimeRosterSelection.All,false,accepted);
            Check(accepted.Pending.Count==0 && mergedRoster.Drivers.Count==0 && mergedRoster.Classes.Count==0 &&
                mergedRoster.DriverUpdates.Single().Nickname=="Saved nickname" &&
                mergedRoster.DriverUpdates.Single().PhoneticName=="Kay-see" &&
                mergedRoster.TagFills.Single().Transponders=="1234567;2345678" &&
                reviewAssignment.TransponderId=="1234567", "approved merge retains saved fields and proposes only missing data");
            var originalDriverKey = unresolved.Pending.Single(x=>x.Kind=="Driver").Key;
            reviewChoices[originalDriverKey] = new(LiveTimeConflictAction.Copy);
            var copyReview = new LiveTimeImportReview(reviewChoices,savedLinks);
            var copiedRoster = LiveTimeRosterMerge.PreviewReviewed(reviewRoster,[reviewDriver],[reviewClass],[reviewAssignment],
                null,LiveTimeRosterSelection.All,false,copyReview);
            Check(copiedRoster.Drivers.Single().Id != reviewDriver.Id &&
                copiedRoster.Assignments.Single().TransponderId=="2345678", "explicit copy never takes another driver's saved transponder");
            var renamed = reviewRoster with { Drivers = [reviewRoster.Drivers.Single() with { FirstName="Renamed" }], Entries=[] };
            var linked = new LiveTimeImportReview(new Dictionary<string,LiveTimeDecision>(),accepted.Links);
            LiveTimeRosterMerge.PreviewReviewed(renamed,[reviewDriver],[reviewClass],[],null,LiveTimeRosterSelection.Drivers,false,linked);
            Check(linked.Pending.Single().Matches.Single().Id==reviewDriver.Id, "saved source link recognizes a renamed driver on later imports");

            var savedEvent = new RaceDayEventDefinition { Id="local-event", Name=sourceEvent.Name, EventDate=raceAt.Date, Status=EventStatus.Completed };
            var earlier = LiveTimeHistoryMerge.Preview(archive,[sourceEvent.SourceId],[],clean,true).Single().Sessions.Single();
            savedEvent.Sessions.Add(earlier);
            var sourceRace = sourceEvent.Races.Single();
            var nextRace = sourceRace with { SourceId=Guid.NewGuid(), Heat=2, MainLetter="B" };
            var extended = archive with { History = [sourceEvent with { Races=[sourceRace,nextRace] }] };
            var eventKey = LiveTimeHistoryMerge.EventId(sourceEvent.SourceId);
            var eventChoices = new Dictionary<string,LiveTimeDecision>();
            var eventReview = new LiveTimeImportReview(eventChoices,savedLinks);
            var rejectedEvent = LiveTimeReviewedHistory.Events(extended,[sourceEvent.SourceId],[savedEvent],clean,
                new Dictionary<string,TrackProfile?>(),savedTrack,eventReview);
            Check(rejectedEvent.Events.Count==0 && rejectedEvent.Updates.Count==0 && eventReview.Pending.Single().Kind=="Event",
                "a matching event requires a decision even with a different local event ID");
            eventChoices[eventKey]=new(LiveTimeConflictAction.Merge,savedEvent.Id);
            var eventMerge = LiveTimeReviewedHistory.Events(extended,[sourceEvent.SourceId],[savedEvent],clean,
                new Dictionary<string,TrackProfile?>(),savedTrack,new(eventChoices,savedLinks));
            Check(eventMerge.Events.Count==0 && eventMerge.Updates.Single().Sessions.Count==1 &&
                eventMerge.Updates.Single().Sessions[0].Id != earlier.Id && savedEvent.Sessions.Count==1,
                "event merge adds the missing race and leaves the previously saved race intact");
            eventChoices[eventKey]=new(LiveTimeConflictAction.Copy);
            var eventCopy=LiveTimeReviewedHistory.Events(extended,[sourceEvent.SourceId],[savedEvent],clean,
                new Dictionary<string,TrackProfile?>(),savedTrack,new(eventChoices,savedLinks));
            Check(eventCopy.Events.Single().Id != savedEvent.Id && eventCopy.Events[0].Sessions.Count==2 &&
                eventCopy.Events[0].Sessions.All(r=>r.Id != earlier.Id), "explicit event copy has separate race identities");
            eventChoices[eventKey]=new(LiveTimeConflictAction.Discard);
            var eventDiscard=LiveTimeReviewedHistory.Events(extended,[sourceEvent.SourceId],[savedEvent],clean,
                new Dictionary<string,TrackProfile?>(),savedTrack,new(eventChoices,savedLinks));
            Check(eventDiscard.Events.Count==0 && eventDiscard.Updates.Count==0 && savedEvent.Sessions.Count==1,
                "discard drops only incoming event data");
            var trackReview = new LiveTimeImportReview(new Dictionary<string,LiveTimeDecision>(),savedLinks);
            var tracksReviewed=LiveTimeReviewedHistory.Tracks(allVenues,new HashSet<string>{homeVenue.Id},[savedTrack],trackReview);
            Check(trackReview.Pending.Single().Kind=="Track" && tracksReviewed.NewTracks.Count==0 &&
                tracksReviewed.TrackMap[homeVenue.Id]?.Id==savedTrack.Id, "a matching venue is not duplicated by default");
            // Explicit destination works even if the backup's name and ID differ
            // from the configured online venue. It does not create duplicate venues.
            var destination=new TrackProfile {Id="online-test-track",Name="IMRC Test Track"};
            var assignReview=new LiveTimeImportReview(new Dictionary<string,LiveTimeDecision>(),savedLinks);
            var assignTracks=LiveTimeReviewedHistory.Tracks(scopedHome,new HashSet<string>{homeVenue.Id},[destination],assignReview,destination);
            Check(assignTracks.NewTracks.Count==0 && assignTracks.TrackMap[homeVenue.Id]?.Id==destination.Id &&
                assignReview.Links[homeVenue.Id]==destination.Id && assignReview.Pending.Count==0,
                "explicit import destination uses configured venue and remembers source identity");
            var assignedHistory=LiveTimeReviewedHistory.Events(scopedHome,[sourceEvent.SourceId],[],clean,assignTracks.TrackMap,destination,assignReview,true);
            Check(assignedHistory.Events.Single().Track?.Id==destination.Id,"imported history receives configured track ID");
            var noVenueSource=archive with {History=[sourceEvent with {Track=null}]};
            Check(LiveTimeReviewedHistory.Events(noVenueSource,[sourceEvent.SourceId],[],clean,
                new Dictionary<string,TrackProfile?>(),destination,new(new Dictionary<string,LiveTimeDecision>(),savedLinks),true)
                .Events.Single().Track?.Id==destination.Id,"explicit destination also assigns history without a source venue");
            savedEvent.Track=awayVenue.Track;
            eventChoices[eventKey]=new(LiveTimeConflictAction.Merge,savedEvent.Id);
            var reassigned=LiveTimeReviewedHistory.Events(scopedHome,[sourceEvent.SourceId],[savedEvent],clean,assignTracks.TrackMap,destination,new(eventChoices,savedLinks),true);
            Check(reassigned.Events.Count==0 && reassigned.Updates.Single().Track?.Id==destination.Id &&
                reassigned.Updates.Single().Sessions.Count==0 && savedEvent.Track?.Id==awayVenue.Id,
                "reimport with explicit merge repairs venue without duplicating existing saved races");
            var separate=LiveTimeReviewedHistory.Tracks(scopeBoth,new HashSet<string>{homeVenue.Id,awayVenue.Id},[destination],
                new(new Dictionary<string,LiveTimeDecision>(),savedLinks));
            Check(separate.NewTracks.Count==2 && separate.TrackMap[awayVenue.Id]?.Id!=destination.Id,
                "separate physical venues remain separate unless operator opts in");
            return checks;
        }
        finally {Directory.Delete(folder,true);}
    }

    private static void WriteLegacy(string input,string output,byte[] mask)
    {
        var bytes=File.ReadAllBytes(input);
        for(var i=0;i<bytes.Length;i++)bytes[i]^=mask[i%mask.Length];
        File.WriteAllBytes(output,bytes);
    }

    // Separate process on CI: constrain the managed heap while actually reading
    // an encrypted file, reviewing, canceling, saving and reopening a populated history.
    internal static async Task<int> RunLowMemoryAsync()
    {
        var folder = Path.Combine(Path.GetTempPath(), "imrc-low-memory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var checks = 0;
        void Check(bool condition, string what)
        {
            if (!condition) throw new Exception("Low-memory import: " + what);
            checks++;
        }
        const int eventCount = 216, racesPerEvent = 3, carsPerRace = 8, lapsPerCar = 50;
        const int raceCount = eventCount * racesPerEvent;
        const int expectedLaps = raceCount * carsPerRace * lapsPerCar;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Stage(string name)
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            Console.WriteLine($"{name}: {clock.Elapsed.TotalSeconds:F1}s elapsed, managed {GC.GetTotalMemory(false)/1048576d:F0} MiB, peak working set {process.PeakWorkingSet64/1048576d:F0} MiB.");
        }
        try
        {
            var heapLimit = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            Console.WriteLine($"Managed heap budget: {heapLimit/1048576d:F0} MiB; OS {Environment.OSVersion}; drive-backed database fixture.");
            Check(heapLimit <= 1024L * 1024 * 1024, "constrained managed heap must be enabled");
            var path = Path.Combine(folder, "populated-history.db");
            var password = "synthetic low-memory test password"u8.ToArray();
            // Use the real schema-327 cipher provider, not a list of mock event objects.
            var sql = LargeHistorySql.Split("PRAGMA journal_mode=OFF;", StringSplitOptions.None)[0]
                .Replace("SET [Database]=325", "SET [Database]=327") + PopulatedHistorySql;
            CreateEncryptedFixture(path, password, "sqlcipher", "legacy", 4, sql);
            var original = HashFile(path);
            Stage("Created encrypted fixture");
            var source = LiveTimeBackupReader.ReadEncryptedImport(path, password);
            Check(source.History.Count == eventCount && source.History.Sum(e => e.RaceCount) == raceCount &&
                source.History.Sum(e => e.LapCount) == expectedLaps, "all event, race and lap rows are read");
            Check(source.Roster.Drivers.Count == 570 && source.Roster.Classes.Count == 39, "large roster recognized");
            var selected = source.History.Select(e => e.SourceId).ToArray();
            var track = source.Venues.Single().Track!;
            source = LiveTimeVenueSelection.Scope(source, source.Venues.Select(v => v.Id).ToHashSet(StringComparer.OrdinalIgnoreCase));
            Stage("Read and scoped encrypted history");
            var decisions = new Dictionary<string,LiveTimeDecision>();
            var review = new LiveTimeImportReview(decisions, new Dictionary<string,string>());
            var roster = LiveTimeRosterMerge.PreviewReviewed(source.Roster, [], [], [], [], LiveTimeRosterSelection.All, true, review);
            var (tracks, mapping) = LiveTimeReviewedHistory.Tracks(source, source.Venues.Select(v => v.Id).ToHashSet(), [], review);
            var history = LiveTimeReviewedHistory.Events(source, selected, [], roster, mapping, track, review, deferLaps:true);
            var sessions = history.Events.SelectMany(e => e.Sessions).ToArray();
            Check(history.Events.Count == eventCount && sessions.Length == raceCount &&
                sessions.All(s => s.Laps.Count == 0 && s.Results.Count == carsPerRace), "preview builds only summaries");
            Check(history.LapCount(sessions) == expectedLaps && history.DeferredLaps.Count == raceCount, "preview counts every deferred lap");
            Stage("Prepared preview without duplicating scored laps");
            using (var cancel = new CancellationTokenSource())
            {
                try
                {
                    history.MaterializeDeferredLaps(cancel.Token, message => { if (message.Contains("race 9 ")) cancel.Cancel(); });
                    throw new Exception("Expected cancellation during scored-lap conversion.");
                }
                catch (OperationCanceledException) { }
            }
            Check(sessions.All(s => s.Laps.Count == 0), "cancel frees partially materialized laps without changing saved data");
            history.MaterializeDeferredLaps(default);
            Check(sessions.Sum(s => s.Laps.Count) == expectedLaps && sessions.All(s =>
                s.Laps.SequenceEqual(s.Laps.OrderBy(l => l.Timestamp).ThenBy(l => l.Sequence))), "confirmation restores all laps in order");
            history.MaterializeDeferredLaps(default);
            Check(sessions.Sum(s => s.Laps.Count) == expectedLaps, "retry does not duplicate laps");
            Stage("Materialized confirmed laps");
            var existingReview = new LiveTimeImportReview(decisions, new Dictionary<string,string>());
            var repeat = LiveTimeReviewedHistory.Events(source, selected, history.Events, roster, mapping, track, existingReview, deferLaps:true);
            Check(repeat.Events.Count == 0 && repeat.DeferredLaps.Count == 0 && existingReview.Pending.Count == eventCount,
                "existing event matches are reviewed without materializing or duplicating laps");
            var settings = new AppSettings { Drivers = roster.Drivers, Classes = roster.Classes, DriverClassAssignments = roster.Assignments,
                Events = history.Events, ImportedTracks = tracks };
            // Release source-only structures once conversion and duplicate checks are complete.
            history.DeferredLaps.Clear();
            repeat.DeferredLaps.Clear();
            var database = new RaceControlDatabaseService(Path.Combine(folder, "race-control.db"), Path.Combine(folder,"backups"));
            await database.SaveApplicationStateAsync(settings);
            Stage("Saved all events to a file-backed Race Control database");
            var loaded = await database.LoadApplicationStateAsync() ?? throw new Exception("Could not reopen imported history");
            Check(loaded.Events.Count == eventCount && loaded.Events.Sum(e => e.Sessions.Count) == raceCount &&
                loaded.Events.Sum(e => e.Sessions.Sum(r => r.Laps.Count)) == expectedLaps, "database reopen preserves every lap and result");
            Check(loaded.Events.Sum(e => e.Sessions.Sum(r => r.Results.Count)) == raceCount * carsPerRace, "database reopen preserves every result");
            using (var checkDb = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=database.DatabasePath, Mode=SqliteOpenMode.ReadOnly, Pooling=false }.ToString()))
            {
                checkDb.Open();
                using var cmd = checkDb.CreateCommand();
                cmd.CommandText = "SELECT count(*) FROM EventSessionLaps;";
                Check(Convert.ToInt64(cmd.ExecuteScalar()) == expectedLaps, "normalized lap rows match canonical history");
            }
            Check(original.SequenceEqual(HashFile(path)) && !File.Exists(path+"-wal") && !File.Exists(path+"-journal"), "original source stays read-only");
            Stage("Reopened and verified all persisted results");
            Console.WriteLine($"PASS: {eventCount} events, {raceCount} races, {expectedLaps:N0} real lap rows under the managed heap budget. Not a physical HDD or Windows 10 test.");
            return checks;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, true);
        }
    }

    private const string PopulatedHistorySql = """
        BEGIN;
        DELETE FROM RaceLap; DELETE FROM RaceTransponder; DELETE FROM RaceEntry; DELETE FROM EventRegistration;
        DELETE FROM Race; DELETE FROM [Round]; DELETE FROM EventRaceClassSetting; DELETE FROM Event;
        DELETE FROM DriverRaceClassTransponder; DELETE FROM Driver; DELETE FROM RaceClassDefaultSetting; DELETE FROM RaceClass;
        CREATE TEMP TABLE seq(x INTEGER PRIMARY KEY);
        WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x+1 FROM n WHERE x<570) INSERT INTO seq SELECT x FROM n;
        INSERT INTO Driver SELECT x,printf('10000000-0000-4000-8000-%012d',x),1,'Driver',printf('%03d',x),'','' FROM seq;
        INSERT INTO RaceClass SELECT x,printf('20000000-0000-4000-8000-%012d',x),1,printf('Class %02d',x),'#FF00BFAE' FROM seq WHERE x<=39;
        INSERT INTO RaceClassDefaultSetting SELECT x,x,3.5 FROM seq WHERE x<=39;
        INSERT INTO Event SELECT x,1,datetime('2025-01-01',printf('+%d days',x)),printf('30000000-0000-4000-8000-%012d',x),
            printf('Event %03d',x),datetime('2025-01-01',printf('+%d days',x),'4 hours'),1 FROM seq WHERE x<=216;
        INSERT INTO [Round] SELECT (e.x-1)*3+r.x,e.x,1,r.x,r.x FROM seq e CROSS JOIN seq r WHERE e.x<=216 AND r.x<=3;
        INSERT INTO Race SELECT o.LID,o.LID,printf('40000000-0000-4000-8000-%012d',o.LID),((o.LID-1)%39)+1,
            printf('Qualifier %d',o.OrderNumber),1,1,1,o.OrderNumber,1,'',0,1,1,1,240,0,3.5,
            1735905600000000+o.LID*360000000,1735905600000000+o.LID*360000000+240000000 FROM [Round] o;
        INSERT INTO EventRegistration SELECT (r.LID-1)*8+c.x,o.EventLID,((r.LID-1)*8+c.x-1)%570+1,r.RaceClassLID,1
            FROM Race r JOIN [Round] o ON o.LID=r.RoundLID CROSS JOIN seq c WHERE c.x<=8;
        INSERT INTO DriverRaceClassTransponder
            SELECT row_number() OVER (ORDER BY DriverLID,RaceClassLID),DriverLID,RaceClassLID,1,1000000+DriverLID
                FROM (SELECT DISTINCT DriverLID,RaceClassLID FROM EventRegistration);
        INSERT INTO RaceEntry SELECT g.LID,(g.LID-1)/8+1,g.LID,(g.LID-1)%8+1,(g.LID-1)%8+1,50,240,4.8,4.8,4.8,4.8,4.8,0,0,0,(g.LID-1)%8+1
            FROM EventRegistration g;
        INSERT INTO RaceTransponder SELECT g.LID,g.LID,1000000+g.DriverLID FROM EventRegistration g;
        INSERT INTO RaceLap SELECT (e.LID-1)*50+l.x,e.LID,l.x,4.8,l.x*4.8,
            r.StartMicrosecondsUTC+l.x*4800000+e.CarNumber,1,1
            FROM RaceEntry e JOIN Race r ON r.LID=e.RaceLID CROSS JOIN seq l WHERE l.x<=50;
        CREATE INDEX synthetic_lap_entry ON RaceLap(RaceEntryLID);
        CREATE INDEX synthetic_entry_race ON RaceEntry(RaceLID);
        DROP TABLE seq;
        COMMIT;
        """;

    private static void CreateFixture(string file,bool freePages)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString());
        db.Open();
        using var command=db.CreateCommand();
        command.CommandText="PRAGMA page_size=1024;"+FixtureSql;
        command.ExecuteNonQuery();
        if(freePages)
        {
            command.CommandText="PRAGMA secure_delete=ON; CREATE TABLE Spare(Data BLOB); INSERT INTO Spare VALUES (zeroblob(30000)); DROP TABLE Spare;";
            command.ExecuteNonQuery();
        }
    }

    private static byte[] HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }

    private static void CreateEncryptedFixture(string path, byte[] password, string cipherName, string option, int value, string extraSql = "")
    {
        var result = NativeOpen(path, out var db, 6, IntPtr.Zero);
        try
        {
            var cipher = NativeIndex(cipherName);
            if (result != 0 || cipher <= 0 || NativeConfig(db, "cipher", cipher) != cipher ||
                NativeConfigMode(db, cipherName, option, value) != value ||
                NativeKey(db, password, password.Length) != 0 ||
                NativeExec(db, FixtureSql + extraSql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
                throw new InvalidOperationException($"Could not create the synthetic {cipherName} backup.");
        }
        finally { if (db != IntPtr.Zero) NativeClose(db); }
    }

    private const string CipherLib = "sqlite3mc";
    [DllImport(CipherLib, EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativeOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(CipherLib, EntryPoint = "sqlite3_close_v2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativeClose(IntPtr db);
    [DllImport(CipherLib, EntryPoint = "sqlite3mc_cipher_index", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativeIndex([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(CipherLib, EntryPoint = "sqlite3mc_config", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativeConfig(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int value);
    [DllImport(CipherLib, EntryPoint = "sqlite3mc_config_cipher", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativeConfigMode(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string cipher,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int value);
    [DllImport(CipherLib, EntryPoint = "sqlite3_key", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativeKey(IntPtr db, byte[] key, int length);
    [DllImport(CipherLib, EntryPoint = "sqlite3_exec", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativeExec(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr callback, IntPtr arg, IntPtr error);

    private const string LargeHistorySql = """
            UPDATE SystemVersion SET [Database]=325;
            CREATE TABLE Track (LID INTEGER PRIMARY KEY, GUID TEXT, Name TEXT);
            INSERT INTO Track VALUES(1,'cab2982c-0ea5-40c3-88d3-c4b29d131106','Large test venue');
            ALTER TABLE Event ADD COLUMN GUID TEXT;
            ALTER TABLE Event ADD COLUMN Name TEXT;
            ALTER TABLE Event ADD COLUMN EndDateTime TEXT;
            ALTER TABLE Event ADD COLUMN TrackLID INTEGER;
            UPDATE Event SET GUID='c6dda3b8-0498-4554-a1cd-b6b9f388e540', Name='Synthetic race day', EndDateTime='2025-01-03T12:00:00Z', TrackLID=1 WHERE LID=1;
            UPDATE Event SET IsActive=0 WHERE LID=2;
            CREATE TABLE [Round](LID INTEGER PRIMARY KEY, EventLID INTEGER, IsActive INTEGER, TypeOrderNumber INTEGER, OrderNumber INTEGER);
            INSERT INTO [Round] VALUES(1,1,1,1,1);
            ALTER TABLE Race ADD COLUMN RoundLID INTEGER;
            ALTER TABLE Race ADD COLUMN GUID TEXT;
            ALTER TABLE Race ADD COLUMN RaceClassLID INTEGER;
            ALTER TABLE Race ADD COLUMN Name TEXT;
            ALTER TABLE Race ADD COLUMN TypeID INTEGER;
            ALTER TABLE Race ADD COLUMN IsActive INTEGER;
            ALTER TABLE Race ADD COLUMN IsComplete INTEGER;
            ALTER TABLE Race ADD COLUMN OrderNumber INTEGER;
            ALTER TABLE Race ADD COLUMN RaceClassOrderNumber INTEGER;
            ALTER TABLE Race ADD COLUMN MainLetter TEXT;
            ALTER TABLE Race ADD COLUMN MainNumber INTEGER;
            ALTER TABLE Race ADD COLUMN MultiMainCount INTEGER;
            ALTER TABLE Race ADD COLUMN StartTypeID INTEGER;
            ALTER TABLE Race ADD COLUMN LengthTypeID INTEGER;
            ALTER TABLE Race ADD COLUMN LengthSeconds INTEGER;
            ALTER TABLE Race ADD COLUMN LengthLaps INTEGER;
            ALTER TABLE Race ADD COLUMN MinimumLapTimeSeconds REAL;
            ALTER TABLE Race ADD COLUMN StartMicrosecondsUTC INTEGER;
            ALTER TABLE Race ADD COLUMN EndMicrosecondsUTC INTEGER;
            UPDATE Race SET RoundLID=1, GUID='2bcc7ebc-9281-4daa-b9a5-86c418c06237', RaceClassLID=1, Name='Synthetic qualifier',
                TypeID=1, IsActive=1, IsComplete=1, OrderNumber=1, RaceClassOrderNumber=1, MainLetter='', MainNumber=0,
                MultiMainCount=1, StartTypeID=1, LengthTypeID=1, LengthSeconds=240, LengthLaps=0, MinimumLapTimeSeconds=3,
                StartMicrosecondsUTC=1735905600000000, EndMicrosecondsUTC=1735905840000000;
            CREATE TABLE EventRegistration(LID INTEGER PRIMARY KEY, EventLID INTEGER, DriverLID INTEGER, RaceClassLID INTEGER, IsRegistered INTEGER);
            INSERT INTO EventRegistration VALUES(1,1,1,1,1);
            CREATE TABLE RaceEntry(LID INTEGER PRIMARY KEY, RaceLID INTEGER, EventRegistrationLID INTEGER, CarNumber INTEGER,
                FinalPositionInClass INTEGER, CompletedLaps INTEGER, CompletedTime REAL, FastestLap REAL, AverageLap REAL,
                Top5Average REAL, Top10Average REAL, Top15Average REAL, IsDidNotStart INTEGER, IsDidNotFinish INTEGER, IsDisqualified INTEGER, OrderNumber INTEGER);
            INSERT INTO RaceEntry VALUES(1,1,1,1,1,2,8,4,4,0,0,0,0,0,0,1);
            CREATE TABLE RaceTransponder(LID INTEGER PRIMARY KEY, RaceEntryLID INTEGER, TransponderNumber INTEGER);
            INSERT INTO RaceTransponder VALUES(1,1,1234567);
            ALTER TABLE RaceLap ADD COLUMN RaceEntryLID INTEGER;
            ALTER TABLE RaceLap ADD COLUMN LapNumber INTEGER;
            ALTER TABLE RaceLap ADD COLUMN LapTimeSeconds REAL;
            ALTER TABLE RaceLap ADD COLUMN ElapsedTimeSeconds REAL;
            ALTER TABLE RaceLap ADD COLUMN MicrosecondsUTC INTEGER;
            ALTER TABLE RaceLap ADD COLUMN IsValid INTEGER;
            ALTER TABLE RaceLap ADD COLUMN LapTypeID INTEGER;
            UPDATE RaceLap SET RaceEntryLID=1,LapNumber=LID,LapTimeSeconds=4,ElapsedTimeSeconds=LID*4,
                MicrosecondsUTC=1735905600000000+LID*4000000,IsValid=1,LapTypeID=1;
            PRAGMA journal_mode=OFF;
            PRAGMA synchronous=OFF;
            CREATE TABLE SyntheticPadding (Payload BLOB);
            WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x+1 FROM n WHERE x<62)
            INSERT INTO SyntheticPadding SELECT zeroblob(16777216) FROM n;
            """;

    private const string FixtureSql = """
            CREATE TABLE SystemVersion ([Database] INTEGER);
            INSERT INTO SystemVersion VALUES (193);
            CREATE TABLE Driver (LID INTEGER PRIMARY KEY, GUID TEXT, IsActive INTEGER, FirstName TEXT, LastName TEXT, NickName TEXT, PhoneticName TEXT);
            INSERT INTO Driver VALUES (1,'dbdceaf3-8d74-4c3b-a8c7-b72d3bbc4df7',1,'Casey','Lane','Casey','Kay-see');
            INSERT INTO Driver VALUES (2,'838bdf0b-eb08-424c-83bd-cf17ac27706b',1,'Riley','Reed',NULL,'');
            INSERT INTO Driver VALUES (3,'8cb6365e-e1e8-4cff-82f1-38c4c98e466f',0,'Old','Driver',NULL,'');
            CREATE TABLE RaceClass (LID INTEGER PRIMARY KEY, GUID TEXT, IsActive INTEGER, Name TEXT, Color TEXT);
            INSERT INTO RaceClass VALUES (1,'89156fa2-e91b-4cf9-b9e9-04e873d8f996',1,'Stock','#FF00BFAE');
            CREATE TABLE RaceClassDefaultSetting (LID INTEGER PRIMARY KEY, RaceClassLID INTEGER, MinimumLapTimeSeconds REAL);
            INSERT INTO RaceClassDefaultSetting VALUES (1,1,3.5);
            CREATE TABLE DriverRaceClassTransponder (LID INTEGER PRIMARY KEY, DriverLID INTEGER, RaceClassLID INTEGER, IsPrimary INTEGER, TransponderNumber INTEGER);
            INSERT INTO DriverRaceClassTransponder VALUES (1,1,1,0,2345678),(2,1,1,1,1234567),(3,2,1,1,3456789);
            CREATE TABLE Event (LID INTEGER PRIMARY KEY, IsActive INTEGER, StartDateTime TEXT);
            INSERT INTO Event VALUES (1,1,'2025-01-03'),(2,1,'2025-02-04');
            CREATE TABLE EventRaceClassSetting (LID INTEGER PRIMARY KEY, EventLID INTEGER, RaceClassLID INTEGER,
                MinimumLapTimeSeconds REAL, QualifyingStartTypeID INTEGER, QualifyingLengthTypeID INTEGER,
                QualifyingLengthSeconds INTEGER, QualifyingLengthLaps INTEGER, QualifyingNumberOfDriversPerRace INTEGER,
                MainStartTypeID INTEGER, MainLengthTypeID INTEGER, MainDefaultMainLengthSeconds INTEGER,
                MainDefaultMainLengthLaps INTEGER, MainDefaultNumberOfDrivers INTEGER);
            INSERT INTO EventRaceClassSetting VALUES (1,2,1,4,1,1,240,50,10,2,2,300,60,8),(2,1,1,2,2,1,300,50,9,2,1,300,50,10);
            CREATE TABLE Race (LID INTEGER PRIMARY KEY);
            INSERT INTO Race VALUES (1);
            CREATE TABLE RaceLap (LID INTEGER PRIMARY KEY);
            INSERT INTO RaceLap VALUES (1),(2);
            CREATE TABLE PracticeLap (LID INTEGER PRIMARY KEY);
            INSERT INTO PracticeLap VALUES (1);
            """;

}
