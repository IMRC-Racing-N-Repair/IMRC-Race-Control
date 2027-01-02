using System.Text.Json;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;
using IMRCRaceControl.Services;


if (args.Contains("--lan-only"))
{
    Console.WriteLine($"PASS: {await LanDatabaseChecks.RunAsync()} LAN database checks.");
    return;
}

if (args.Length == 0)
    Console.WriteLine($"PASS: {await LanDatabaseChecks.RunAsync()} LAN database checks.");

if (args.Contains("--livetime-low-memory"))
{
    Console.WriteLine($"PASS: {await LiveTimeImportChecks.RunLowMemoryAsync()} low-memory LiveTime import checks.");
    return;
}

if (args.Contains("--rcsp-only"))
{
    Console.WriteLine($"PASS: {RaceImportChecks.Run()} RCSP format and ADT decoding checks.");
    return;
}

if (args is ["--detect-race-import", var input])
{
    var inspection = RaceImportDetector.Inspect(input);
    Console.WriteLine($"{inspection.Format}: {inspection.Description}");
    foreach (var note in inspection.Notes) Console.WriteLine(note);
    return;
}

if (args is ["--inspect-livetime-backup", var backup])
{
    var source = LiveTimeBackupReader.Read(backup);
    Console.WriteLine($"LiveTime schema {source.SchemaVersion}; {source.Drivers.Count} active drivers, {source.Classes.Count} active classes, {source.Events} events, {source.Races} races, {source.Laps} laps.");
    return;
}

if (args is ["--verify-livetime-import-copy", _] or ["--verify-livetime-encrypted", _, _])
{
    LiveTimeImportSource source;
    if (args.Length == 3)
    {
        var password = File.ReadAllBytes(args[2]);
        try { source = LiveTimeBackupReader.ReadEncryptedImport(args[1], password); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(password); }
    }
    else source = LiveTimeBackupReader.ReadImport(args[1]);
    var roster = LiveTimeRosterMerge.Preview(source.Roster, [], [], []);
    var ids = source.History.Select(e => e.SourceId).ToList();
    var one = LiveTimeHistoryMerge.Preview(source, ids.Take(1), [], roster, includeLaps:false);
    var all = LiveTimeHistoryMerge.Preview(source, ids, [], roster, includeLaps:true);
    var repeat = LiveTimeHistoryMerge.Preview(source, ids, all, roster, includeLaps:true);
    if (one.Count != 1 || one[0].Sessions.Any(r => r.Results.Count == 0 || r.Laps.Count != 0)
        || all.Count != source.History.Count || repeat.Count != 0
        || all.Sum(e => e.Sessions.Count) != source.History.Sum(e => e.RaceCount)
        || all.Sum(e => e.Sessions.Sum(r => r.Laps.Count)) != source.History.Sum(e => e.LapCount))
        throw new Exception("The import did not preserve the expected selected events and results.");
    var db = new RaceControlDatabaseService();
    if (!db.DatabasePath.StartsWith("/tmp/imrc-callout-test-data/", StringComparison.Ordinal))
        throw new Exception("Run the import verification with the isolated test database.");
    await db.SaveApplicationStateAsync(new AppSettings { Drivers=roster.Drivers, Classes=roster.Classes,
        DriverClassAssignments=roster.Assignments, Events=all });
    var loaded = await db.LoadApplicationStateAsync() ?? throw new Exception("Could not reload imported events.");
    var laps = all.Sum(e => e.Sessions.Sum(r => r.Laps.Count));
    if (loaded.Events.Count != all.Count || loaded.Events.Sum(e => e.Sessions.Sum(r => r.Laps.Count)) != laps
        || loaded.Events.Sum(e => e.Sessions.Sum(r => r.Results.Count)) != all.Sum(e => e.Sessions.Sum(r => r.Results.Count)))
        throw new Exception("Database round trip did not preserve race results and laps.");
    Console.WriteLine($"PASS: {source.Roster.Drivers.Count} active drivers; {source.Roster.Classes.Count} classes; " +
        $"{all.Count} selected events, {all.Sum(e=>e.Sessions.Count)} completed races, {laps} scored laps. " +
        "Verified one-event/results-only selection, duplicate protection and database reload.");
    return;
}

if (args.Contains("--livetime-import-only"))
{
    Console.WriteLine($"PASS: {LiveTimeImportChecks.Run()} LiveTime import checks.");
    return;
}

if (args.Contains("--online-data-only"))
{
    Console.WriteLine($"PASS: {await OnlineDataChecks.Run()} online upload budget and results-only checks.");
    return;
}

var legacyFormat = JsonSerializer.Deserialize<ClassDefinition>("{\"RaceFormat\":1}")!;
if (legacyFormat.FormatFor(SessionType.Race) != legacyFormat.RaceFormat) throw new Exception("Legacy mains format changed");
var splitFormat = new ClassDefinition { RaceFormat = RaceFormat.Timed, MainRaceFormat = RaceFormat.Laps };
if (splitFormat.FormatFor(SessionType.Qualifying) != RaceFormat.Timed || splitFormat.FormatFor(SessionType.Race) != RaceFormat.Laps) throw new Exception("Separate formats failed");
var restoredFormat = JsonSerializer.Deserialize<ClassDefinition>(JsonSerializer.Serialize(splitFormat))!;
if (restoredFormat.FormatFor(SessionType.Race) != RaceFormat.Laps) throw new Exception("Mains format did not persist");
var lengthClass = new ClassDefinition { RaceMinutes=5, TargetLaps=50, MainRaceMinutes=8, MainTargetLaps=100 };
if(lengthClass.MinutesFor(SessionType.Qualifying)!=5 || lengthClass.MinutesFor(SessionType.Race)!=8 || lengthClass.LapsFor(SessionType.Race)!=100) throw new Exception("Separate lengths failed");
var roundOverride = new EventSessionDefinition { RaceMinutesOverride=7, RaceFormat=RaceFormat.Timed };
if(JsonSerializer.Deserialize<EventSessionDefinition>(JsonSerializer.Serialize(roundOverride))!.RaceMinutesOverride!=7) throw new Exception("Override persistence failed");
var checks = ClassPracticeChecks.Run() + CombinedQualifyingChecks.Run() + PreRaceChecks.Run() + SeedingChecks.Run() + RaceFinishGraceChecks.Run() + SpectatorHeaderChecks.Run() + RaceImportChecks.Run() + PersonalBestChecks.Run() + RacePBDisplayChecks.Run() + await DatabaseIncrementalChecks.Run() + await BackgroundWriterChecks.Run();
void Equal<T>(T expected, T actual, string label)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"{label}: expected {expected}, got {actual}");
    checks++;
}
// Copying a previous race day uses current identities, preserves class run order and
// generates fresh registration IDs, with no saved races/archives copied.
var copyOlderFixture = new RaceDayEventDefinition { EventDate=new DateTime(2026,1,3), Status=EventStatus.Completed };
var copyLatestFixture = new RaceDayEventDefinition
{
    EventDate=new DateTime(2026,1,10), Status=EventStatus.Completed, ClassIds=["copy-b","copy-a"],
    DriverAssignments=[
        new(){Id="original-entry",DriverId="DRIVER-A",ClassId="COPY-B",TransponderId="12345",SeedRank=2},
        new(){DriverId="driver-a",ClassId="copy-b",TransponderId="99999"},
        new(){DriverId="driver-a",ClassId="copy-a",TransponderId="45678"},
        new(){DriverId="driver-deleted",ClassId="copy-b",TransponderId="10000"}],
    Sessions=[new(){ClassId="copy-historical",ProgressStatus=EventSessionStatus.Completed}],
    LastArchivePath="original-archive"
};
var copyDriversFixture = new[]{new DriverProfile{Id="driver-a"}};
Equal(copyLatestFixture.Id,EventRegistration.CopySources([copyOlderFixture,new RaceDayEventDefinition(),copyLatestFixture])[0].Id,"Most recent completed event is the default copy source");
Equal("copy-b,copy-a,copy-new",string.Join(",",EventRegistration.OrderCopiedClasses(copyLatestFixture,["copy-a","copy-new","copy-b","COPY-B"])),"Copied class order preserved, new class appended");
Equal(1,EventRegistration.CountCopyEntries(copyLatestFixture,["copy-b"],copyDriversFixture),"Copy preview excludes deleted drivers, unchecked classes and duplicates");
var copyEntriesFixture = EventRegistration.CopyEntries(copyLatestFixture,["copy-b"],copyDriversFixture);
Equal(1,copyEntriesFixture.Count,"Same eligible registrations copied as previewed");
Equal("driver-a",copyEntriesFixture[0].DriverId,"Copy canonical driver ID");
Equal("copy-b",copyEntriesFixture[0].ClassId,"Copy canonical class ID");
Equal("12345",copyEntriesFixture[0].TransponderId,"Copy event-specific transponder");
Equal(2,copyEntriesFixture[0].SeedRank,"Copy event-specific seed");
Equal(false,copyEntriesFixture[0].Id==copyLatestFixture.DriverAssignments[0].Id,"Copied registration gets new identity");
var freshCopyFixture = new RaceDayEventDefinition { ClassIds=["copy-b"], DriverAssignments=copyEntriesFixture };
Equal(0,freshCopyFixture.Sessions.Count,"Fresh event has no historical races");
Equal(0,freshCopyFixture.Rankings.Count,"Fresh event has no historical rankings");
Equal("",freshCopyFixture.LastArchivePath,"Fresh event has no historical archive");
Equal(EventStatus.Active,freshCopyFixture.Status,"Fresh event is active");
Equal(false,freshCopyFixture.Id==copyLatestFixture.Id,"Fresh event gets its own ID");
copyEntriesFixture[0].TransponderId="changed";
Equal("12345",copyLatestFixture.DriverAssignments[0].TransponderId,"Copy edits cannot change original registration");

// Recent choices come from completed race/registration data and permanent assignments.
var txOlder = new RaceDayEventDefinition { EventDate = new DateTime(2026,1,2), Status=EventStatus.Completed,
    DriverAssignments=[new(){DriverId="tx-driver",ClassId="tx-a",TransponderId="1111111"}] };
var txRecent = new RaceDayEventDefinition { EventDate = new DateTime(2026,1,9), Status=EventStatus.Completed,
    DriverAssignments=[new(){DriverId="tx-driver",ClassId="tx-a",TransponderId="2222222",TransponderHistory=["2222222","1111111"]},
        new(){DriverId="unrelated-driver",ClassId="tx-a",TransponderId="9999999"}],
    Sessions=[new(){ClassId="tx-b",ProgressStatus=EventSessionStatus.Completed,QueueOrder=2,
        Entrants=[new(){DriverId="tx-driver",TransponderId="3333333"}]},
        new(){ClassId="tx-a",ProgressStatus=EventSessionStatus.Planned,QueueOrder=3,
            Entrants=[new(){DriverId="tx-driver",TransponderId="8888888"}]}] };
var txChoices = EventRegistration.RecentTransponders("tx-driver",[txOlder,txRecent],
    [new(){DriverId="tx-driver",ClassId="tx-a",TransponderId="1111111;4444444"},
     new(){DriverId="tx-driver",ClassId="tx-c",TransponderId="5555555"}],out var txAll);
Equal("2222222,1111111,4444444",string.Join(",",txChoices["tx-a"]),"Class choices ordered by most recent use with no duplicates");
Equal("3333333,2222222,1111111,4444444,5555555",string.Join(",",txAll),"Driver-wide choices include other classes and omit unrelated or planned race tags");
// A saved race result or positive-lap practice stint dates the exact tag;
// copied registrations, undated alternatives, multi-tag entrants and other drivers do not.
txOlder.Sessions.Add(new(){ClassId="tx-a",ProgressStatus=EventSessionStatus.Completed,
    Entrants=[new(){DriverId="tx-driver",CarNumber=1,TransponderId="1111111"}],
    Results=[new(){CarNumber=1,Laps=3}]});
txRecent.Sessions.Add(new(){ClassId="tx-a",ProgressStatus=EventSessionStatus.Completed,
    Entrants=[new(){DriverId="tx-driver",CarNumber=2,TransponderId="0222222;7777777"}],
    Results=[new(){CarNumber=2,Laps=5}]});
var usageDates=EventRegistration.TransponderUsageDates([txRecent,txOlder],"tx-driver",
    [new("tx-driver","1111111",new DateTime(2026,1,10)),new("other-driver","1111111",new DateTime(2026,1,11))]);
Equal("01/10/2026",usageDates["1111111"].Display,"Latest confirmed practice wins over earlier race date");
Equal("Reg. 01/09/2026",usageDates["2222222"].Display,"Registration without a recorded lap is distinguished");
Equal("Reg. 01/09/2026",usageDates["0222222"].Display,"Ambiguous multi-tag race does not invent use dates");
Equal(false,usageDates.ContainsKey("8888888") || usageDates.ContainsKey("9999999"),"Planned races and unrelated drivers excluded");
Equal("—",EventRegistration.TransponderDatesDisplay("5555555",usageDates),"Undated alternatives have no invented date");
Equal("01/10/2026",EventRegistration.TransponderDatesDisplay("2222222;1111111",usageDates),"Multi-tag grid displays latest confirmed use");
var latestChoices=EventRegistration.RecentTransponders("tx-driver",[txRecent,txOlder],[],out var allLatest,out var confirmedByClass);
Equal("1111111",confirmedByClass["tx-a"],"Highlight last confirmed class-specific tag rather than a newer ambiguous registration");
Equal(false,confirmedByClass.ContainsKey("tx-b"),"No confirmed use is invented without a recorded lap");
Equal(true,latestChoices["tx-a"].Contains("1111111") && allLatest.Contains("2222222"),"Class and driver alternatives remain available");
var raceDates=EventRegistration.TransponderUsageDates([txRecent,txOlder],"tx-driver");
Equal("01/02/2026",raceDates["1111111"].Display,"Actual completed race date is not overwritten by copied history");
var txEntry=new EventDriverAssignment { TransponderId="2222222;1111111" };
EventRegistration.SetTransponder(txEntry,"3333333");
Equal("3333333",txEntry.TransponderId,"Explicit transponder choice sets only the selected routing tag");
Equal("3333333,2222222,1111111",string.Join(",",txEntry.TransponderHistory),"Alternatives retained in separate history");
var txRoundTrip=JsonSerializer.Deserialize<EventDriverAssignment>(JsonSerializer.Serialize(txEntry))!;
Equal("3333333,2222222,1111111",string.Join(",",txRoundTrip.TransponderHistory),"Transponder choices survive serialization");
Equal(false,RaceTransponderRouting.HasTag(txRoundTrip.TransponderId,"2222222"),"History does not route inactive transponders");
Equal(false,txRoundTrip.TransponderId.Contains('★'),"Visual star never stored in routing value");

// Selected class membership is independent of the master catalogue.
var selectedClassFixture = new[] { new ClassDefinition {Id="scope-a"}, new ClassDefinition {Id="scope-b"},
    new ClassDefinition {Id="scope-c"}, new ClassDefinition {Id="scope-d"} };
var scopedEventFixture = new RaceDayEventDefinition { ClassIds=["scope-b","scope-a"], DriverAssignments=[new() { DriverId="test-driver",ClassId="scope-b",TransponderId="123" }],
    Sessions=[new() { ClassId="scope-a",ProgressStatus=EventSessionStatus.Completed }] };
Equal("scope-b,scope-a",string.Join(",",EventRegistration.ClassIdsForEvent(scopedEventFixture)),"Only selected class membership participates in new events");
Equal(2,EventRegistration.ClassesForEvent(scopedEventFixture,selectedClassFixture).Count,"Only selected classes appear in registration");
Equal(1,EventRegistration.AddClasses(scopedEventFixture,["scope-c","scope-c","SCOPE-B"]),"Late class addition is deduplicated");
Equal("scope-b,scope-a,scope-c",string.Join(",",scopedEventFixture.ClassIds),"Late class addition preserves existing run order");
Equal(1,scopedEventFixture.DriverAssignments.Count,"Late class addition preserves entries");
Equal(1,scopedEventFixture.Sessions.Count,"Late class addition preserves completed races");
var restoredScope = JsonSerializer.Deserialize<RaceDayEventDefinition>(JsonSerializer.Serialize(scopedEventFixture))!;
Equal("scope-b,scope-a,scope-c",string.Join(",",restoredScope.ClassIds),"Selected class membership persists through serialization");
var legacyScope = new RaceDayEventDefinition { ClassIds=[], DriverAssignments=[new(){ClassId="scope-b",DriverId="old"}],
    Sessions=[new(){ClassId="scope-c",ProgressStatus=EventSessionStatus.Completed}], Status=EventStatus.Completed };
Equal(2,EventRegistration.ClassesForEvent(legacyScope,selectedClassFixture).Count,"Legacy entries and race classes remain visible");
var completedBlocked=false;
try { EventRegistration.AddClasses(legacyScope,["scope-d"]); } catch(InvalidOperationException) {completedBlocked=true;}
Equal(true,completedBlocked,"Completed event class membership remains read-only");
Equal(0,legacyScope.ClassIds.Count,"Reading legacy history does not modify its stored class IDs");
// Typed dates must be unambiguous regardless of the computer's regional format.
Equal(true, UsDateText.TryParse("01/02/2000", out var typedDate), "US typed date is accepted");
Equal<DateTime?>(new DateTime(2000, 1, 2), typedDate, "US month/day ordering");
Equal("01/02/2000", UsDateText.Format(typedDate), "US date display is zero-padded");
Equal(true, UsDateText.TryParse("2/9/2026", out typedDate), "Single-digit month and day are accepted");
Equal("02/09/2026", UsDateText.Format(typedDate), "Single-digit input normalizes");
Equal(true, UsDateText.TryParse("02/29/2024", out _), "Leap date accepted");
Equal(false, UsDateText.TryParse("02/29/2025", out _), "Non-leap date rejected");
Equal(false, UsDateText.TryParse("13/01/2000", out _), "Invalid month rejected");
Equal(false, UsDateText.TryParse("01/01/00", out _), "Two-digit year rejected");
Equal(true, UsDateText.TryParse("", out typedDate), "Blank optional filter accepted");
Equal<DateTime?>(null, typedDate, "Blank date has no boundary");
// Simulate decoder hits before and after the operator assigns an unknown card.
var practiceCards = new List<PracticeCardViewModel>();
var practiceStart = new DateTimeOffset(2026, 11, 9, 18, 0, 0, TimeSpan.Zero);
var practiceDriver = new DriverProfile { FirstName = "Test", LastName = "Racer" };
var unknownPractice = PracticeTracker.Record(practiceCards, null, " 987654 ", "decoder", practiceStart);
Equal(true, unknownPractice.Created, "Unassigned tag starts its own practice card");
Equal("Unknown driver", unknownPractice.Card.DriverName, "Unassigned tag shows Unknown driver");
Equal("987654", unknownPractice.Card.TransponderId, "Unknown card shows the actual transponder");
Equal(false, unknownPractice.LapAdded, "First unknown crossing starts timing");
var unknownLap = PracticeTracker.Record(practiceCards, null, "987654", "decoder", practiceStart.AddSeconds(6));
Equal(TimeSpan.FromSeconds(6), unknownLap.Card.Laps.Single().LapTime, "Unknown card records laps before assignment");
var originalStint = unknownLap.Card.StintId;
PracticeTracker.Record(practiceCards, practiceDriver, "123456", "decoder", practiceStart.AddSeconds(7), "Other class");
unknownLap.Card.ResolveDriver(practiceDriver.Id, practiceDriver.DisplayName, "Sportsman");
var assignedLap = PracticeTracker.Record(practiceCards, practiceDriver, "987654", "decoder", practiceStart.AddSeconds(12), "Sportsman");
Equal(originalStint, assignedLap.Card.StintId, "Assigned card retains its original stint");
Equal(practiceDriver.DisplayName, assignedLap.Card.DriverName, "Assigned card shows selected driver");
Equal("Sportsman", assignedLap.Card.ClassName, "Assigned card shows selected class");
Equal(2, assignedLap.Card.LapCount, "Assigned card keeps previous lap and adds next decoder hit");
Equal(2, assignedLap.Card.NewestLaps[0].LapNumber, "Newest practice lap displayed at top");
Equal(1, assignedLap.Card.NewestLaps[1].LapNumber, "First practice lap displayed at bottom");
Equal(1, assignedLap.Card.Laps[0].LapNumber, "Canonical practice laps remain chronological");
var practiceOrderCard = new PracticeCardViewModel();
practiceOrderCard.AddLap(new PracticeLapEntry { LapNumber = 1, LapTime = TimeSpan.FromSeconds(6) });
practiceOrderCard.AddLap(new PracticeLapEntry { LapNumber = 2, LapTime = TimeSpan.FromSeconds(5) });
Equal("-1.000", practiceOrderCard.NewestLaps[0].LapDeltaDisplay, "Newest-first display preserves previous-lap delta");
Equal("5.000", practiceOrderCard.LastLapDisplay, "Newest-first display preserves last-lap calculation");
practiceOrderCard.Laps.Clear();
Equal(0, practiceOrderCard.NewestLaps.Count, "Clearing canonical laps clears newest-first display");
Equal(0, practiceCards.Single(c => c.TransponderId == "123456").LapCount, "Same driver's other transponder has independent timing");

// Completed race exports must stay scoped to saved race cars, including zero-lap drivers.
var exportRace = new EventSessionDefinition { ProgressStatus=EventSessionStatus.Completed, ClassName="Stock", RaceNumber=2,
    Entrants=[new() { CarNumber=1,DriverName="Alex, \"Ace\"" },new() { CarNumber=2,DriverName="Alex, \"Ace\"" },new() { CarNumber=3,DriverName="No laps" }],
    Laps=[new(2,1,"Alex",2,TimeSpan.FromSeconds(5.432),TimeSpan.FromSeconds(10.555),DateTimeOffset.Now,"decoder",true),new(1,1,"Alex",1,TimeSpan.FromSeconds(5.123),TimeSpan.FromSeconds(5.123),DateTimeOffset.Now,"decoder",false),new(3,2,"Alex",1,TimeSpan.FromSeconds(8),TimeSpan.FromSeconds(8),DateTimeOffset.Now,"decoder",false)] };
var exportEvent = new RaceDayEventDefinition { Name="Test event",Sessions=[exportRace] };
var allLapReport = RaceReports.CompletedRace(exportEvent,exportRace);
Equal(4, allLapReport.Sections[0].Columns.Length, "All race drivers including zero laps share table");
var oneLapReport = RaceReports.CompletedRace(exportEvent,exportRace,1);
Equal(1, oneLapReport.Sections.Count, "One-driver export excludes same-name driver");
Equal(2, oneLapReport.Sections[0].Rows.Count, "One-driver export has all laps");
Equal("1", oneLapReport.Sections[0].Rows[0][0], "Export laps ordered by number");
Equal(RaceEngine.FormatLap(TimeSpan.FromSeconds(5.432)), oneLapReport.Sections[0].Rows[1][1], "Export preserves lap precision");
Equal(2, oneLapReport.Sections[0].Columns.Length, "Elapsed column removed");

Equal("—", allLapReport.Sections[0].Rows[0][3], "Zero-lap driver has empty cells");
exportRace.ProgressStatus=EventSessionStatus.Planned;
var rejectedIncomplete=false;try { RaceReports.CompletedRace(exportEvent,exportRace); } catch(InvalidOperationException) { rejectedIncomplete=true; }
Equal(true,rejectedIncomplete,"Incomplete race export rejected");
// Live format edits retain history and starts; targets are enforced on subsequent crossings.
var liveEdit = new RaceEngine();
var liveStart = DateTimeOffset.Parse("2026-10-26T12:00:00Z");
var liveCars = new[] { new RacerEntry { CarNumber=1,DriverName="One",Enabled=true }, new RacerEntry { CarNumber=2,DriverName="Two",Enabled=true } };
liveEdit.Start(liveCars,TimeSpan.FromSeconds(10),5,RaceFormat.Timed,TimeSpan.Zero,SessionType.Race,StartStyle.Tone,liveStart);
Equal(PassingResultCode.StartCrossing, liveEdit.RegisterPassing(1,"test",liveStart.AddSeconds(5)).Code,
    "Tone first crossing only starts a lap baseline");
Equal(PassingResultCode.StartCrossing, liveEdit.RegisterPassing(2,"test",liveStart.AddSeconds(6)).Code,
    "Second tone driver first crossing is unscored");
liveEdit.RegisterPassing(1,"test",liveStart.AddSeconds(8));
liveEdit.RegisterPassing(2,"test",liveStart.AddSeconds(9));
var liveBefore=JsonSerializer.Serialize(liveEdit.Laps);
liveEdit.Tick(liveStart.AddSeconds(11));
Equal(RaceState.TimeExpired,liveEdit.State,"Live edit fixture expired");
liveEdit.UpdateLiveFormat(RaceFormat.Timed,TimeSpan.FromSeconds(20),5,liveStart.AddSeconds(11));
Equal(RaceState.Running,liveEdit.State,"Extending live time clears time-expired state");
Equal(liveBefore,JsonSerializer.Serialize(liveEdit.Laps),"Live time edit preserves exact laps");
Equal(liveStart,liveEdit.MasterStartedAt!.Value,"Live edit preserves master clock");
liveEdit.UpdateLiveFormat(RaceFormat.Laps,TimeSpan.FromSeconds(20),2,liveStart.AddSeconds(12));
Equal(true,liveEdit.RegisterPassing(1,"test",liveStart.AddSeconds(13)).Lap!.Finished,"New lap target finishes leader at crossing");
liveEdit.UpdateLiveFormat(RaceFormat.Timed,TimeSpan.FromSeconds(30),2,liveStart.AddSeconds(14));
Equal(PassingResultCode.AlreadyFinished,liveEdit.RegisterPassing(1,"test",liveStart.AddSeconds(15)).Code,"Live edit preserves finished driver");
liveEdit.UpdateLiveFormat(RaceFormat.Timed,TimeSpan.FromSeconds(8),2,liveStart.AddSeconds(16));
Equal(RaceState.TimeExpired,liveEdit.State,"Shorter live duration expires clock");
Equal(true,liveEdit.RegisterPassing(2,"test",liveStart.AddSeconds(17)).Lap!.Finished,"Shorter time waits for next crossing");
Equal(RaceState.Complete,liveEdit.State,"All finish after format edit");
var rejectedFinishedEdit=false;try { liveEdit.UpdateLiveFormat(RaceFormat.Laps,TimeSpan.FromSeconds(10),10,liveStart.AddSeconds(18)); } catch(InvalidOperationException) { rejectedFinishedEdit=true; }
Equal(true,rejectedFinishedEdit,"Completed live race cannot be edited");
liveEdit.Start(liveCars,TimeSpan.FromSeconds(10),5,RaceFormat.Timed,TimeSpan.Zero,SessionType.Race,StartStyle.IndividualCrossing,liveStart);
liveEdit.UpdateLiveFormat(RaceFormat.Laps,TimeSpan.FromSeconds(10),3,liveStart.AddSeconds(1));
Equal(RaceState.Armed,liveEdit.State,"Armed edit retains individual start behavior");
Equal(0,liveEdit.Laps.Count,"Armed edit does not invent laps");
// Minimum-lap and clock-style edits are prospective and persisted with the session.
var clockEdit=new RaceEngine();
clockEdit.Start(liveCars,TimeSpan.FromSeconds(60),20,RaceFormat.Timed,TimeSpan.FromSeconds(1),SessionType.Race,StartStyle.IndividualCrossing,liveStart);
clockEdit.RegisterPassing(1,"test",liveStart.AddSeconds(2));
clockEdit.RegisterPassing(1,"test",liveStart.AddSeconds(7));
var clockHistory=JsonSerializer.Serialize(clockEdit.Laps);
clockEdit.UpdateLiveFormat(RaceFormat.Timed,TimeSpan.FromSeconds(60),20,liveStart.AddSeconds(8),TimeSpan.FromSeconds(4),StartStyle.Tone);
Equal(clockHistory,JsonSerializer.Serialize(clockEdit.Laps),"Clock style edit retains recorded laps");
Equal(liveStart,clockEdit.StartedAt!.Value,"Tone edit uses original signal");
Equal(PassingResultCode.MinimumLapRejected,clockEdit.RegisterPassing(1,"test",liveStart.AddSeconds(9)).Code,"Raised minimum rejects next short lap");
Equal(true,clockEdit.RegisterPassing(1,"test",liveStart.AddSeconds(12)).Accepted,"New minimum accepts valid lap");
clockEdit.UpdateLiveFormat(RaceFormat.Timed,TimeSpan.FromSeconds(60),20,liveStart.AddSeconds(13),TimeSpan.Zero,StartStyle.LeaderCrossing);
Equal(liveStart.AddSeconds(2),clockEdit.StartedAt!.Value,"Leader edit uses recorded leader crossing");
Equal(true,clockEdit.RegisterPassing(2,"test",liveStart.AddSeconds(14)).Accepted,"Leader edit gives waiting driver a common clock");
clockEdit.Start(liveCars,TimeSpan.FromSeconds(60),20,RaceFormat.Timed,TimeSpan.Zero,SessionType.Race,StartStyle.LeaderCrossing,liveStart);
clockEdit.UpdateLiveFormat(RaceFormat.Timed,TimeSpan.FromSeconds(60),20,liveStart.AddSeconds(1),TimeSpan.Zero,StartStyle.IndividualCrossing);
Equal(PassingResultCode.StartCrossing,clockEdit.RegisterPassing(2,"test",liveStart.AddSeconds(3)).Code,"Individual edit starts waiting driver on first crossing");
Equal(0,clockEdit.Laps.Count,"Start crossing does not become a lap");
var minOverride=new EventSessionDefinition { MinimumLapSecondsOverride=2.125,StartStyle=StartStyle.LeaderCrossing };
Equal(2.125,JsonSerializer.Deserialize<EventSessionDefinition>(JsonSerializer.Serialize(minOverride))!.MinimumLapSecondsOverride!.Value,"Minimum lap override persists");
Equal<double?>(null,JsonSerializer.Deserialize<EventSessionDefinition>("{}")!.MinimumLapSecondsOverride,"Legacy sessions retain class minimum default");
var bestEvent=new RaceDayEventDefinition();
foreach(var run in new[]{(1,40,"4:01.000"),(2,42,"4:04.000"),(3,42,"4:06.000")})
    bestEvent.Sessions.Add(new EventSessionDefinition { ClassId="stock",Round=run.Item1,SessionType=SessionType.Qualifying,ProgressStatus=EventSessionStatus.Completed,Entrants=[new() {DriverId="d",CarNumber=run.Item1}],Results=[new() {CarNumber=run.Item1,Laps=run.Item2,TotalTime=run.Item3}] });
Equal("42 / 4:04.000 (2)",RaceReports.BestQualifyingResult(bestEvent,"stock","d"),"Best qual uses laps then time, not latest round");
Equal("—",RaceReports.BestQualifyingResult(bestEvent,"other","d"),"Best qual stays in class");
Equal("—",RaceReports.BestQualifyingResult(bestEvent,"stock","absent"),"Best qual stays with driver identity");
bestEvent.Sessions[1].ProgressStatus=EventSessionStatus.Running;
Equal("42 / 4:06.000 (3)",RaceReports.BestQualifyingResult(bestEvent,"stock","d"),"Best qual excludes unfinished races");
exportRace.ProgressStatus=EventSessionStatus.Completed;
exportRace.Entrants[0].Nickname="YOSHI";
for(var car=4;car<=9;car++)exportRace.Entrants.Add(new SessionEntrant {CarNumber=car,DriverName="Driver "+car});
var wideReport=RaceReports.CompletedRace(exportEvent,exportRace);
Equal(2,wideReport.Sections.Count,"More than eight drivers split across tables");
Equal(6,wideReport.Sections[0].Columns.Length,"Nine-driver report balances first group to five drivers");
Equal("YOSHI",wideReport.Sections[0].Columns[1],"Nickname preferred in matrix header");
Equal(5,wideReport.Sections[1].Columns.Length,"Nine-driver report balances remaining four drivers");
Equal("—",allLapReport.Sections[0].Rows[1][2],"Unequal lap counts align by lap number");
exportRace.Breakouts.Add(new BreakoutRecord(1,1,"One",2,TimeSpan.FromSeconds(2.95),TimeSpan.FromSeconds(8),TimeSpan.FromSeconds(3),liveStart,"decoder"));
exportRace.Breakouts.Add(new BreakoutRecord(2,1,"One",3,TimeSpan.FromSeconds(2.1),TimeSpan.FromSeconds(12),TimeSpan.FromSeconds(3),liveStart.AddSeconds(1),"decoder"));
var breakoutReport=RaceReports.CompletedRace(exportEvent,exportRace,1);
Equal("B-Out: 2.950\n5.432",breakoutReport.Sections[0].Rows[1][1],"Breakout above true scored lap with same number");
Equal("B-Out: 2.100\n—",breakoutReport.Sections[0].Rows[2][1],"Trailing breakout shown without inventing a lap");
Equal(true,RaceReports.LapReportCsv(breakoutReport).Contains("B-Out: 2.950 / 5.432"),"CSV keeps breakout and valid lap together");
Equal(exportRace.ClassName,breakoutReport.Sections[0].Title,"Class heading retained");
Equal(true,breakoutReport.Sections[0].RoundHeading.Contains("QUALIFYING ROUND"),"Qual and heat heading provided");
var eightBreakoutRace=JsonSerializer.Deserialize<EventSessionDefinition>(JsonSerializer.Serialize(exportRace))!;
eightBreakoutRace.Entrants=eightBreakoutRace.Entrants.Take(8).ToList();
for(var car=2;car<=8;car++)eightBreakoutRace.Breakouts.Add(new(car+10,car,"Driver",2,TimeSpan.FromSeconds(2.95),TimeSpan.FromSeconds(8),TimeSpan.FromSeconds(3),liveStart,"test"));
var eightBreakoutReport=RaceReports.CompletedRace(exportEvent,eightBreakoutRace);
Equal(9,eightBreakoutReport.Sections.Single().Columns.Length,"Breakout report contains all eight drivers");
var breakoutRow=eightBreakoutReport.Sections.Single().Rows.Single(r=>r[0]=="2");
Equal(true,breakoutRow.Skip(1).All(c=>c.StartsWith("B-Out: 2.950\n")),"All eight columns use labeled three-decimal breakout times");
Equal(false,RaceReports.LapReportCsv(eightBreakoutReport).Contains("**"),"CSV does not retain old breakout markers");
var reportCulture=System.Globalization.CultureInfo.CurrentCulture;
try
{
    System.Globalization.CultureInfo.CurrentCulture=System.Globalization.CultureInfo.GetCultureInfo("de-DE");
    Equal(true,RaceReports.CompletedRace(exportEvent,eightBreakoutRace).Sections[0].Rows.Single(r=>r[0]=="2")[1].StartsWith("B-Out: 2.950\n"),"Breakout labels always use decimal seconds with a dot");
}
finally { System.Globalization.CultureInfo.CurrentCulture=reportCulture; }
foreach(var total in new[]{8,9,10,16,17,18,25})
{
    var splitRace=new EventSessionDefinition {ProgressStatus=EventSessionStatus.Completed,ClassId="split",SessionType=SessionType.Race};
    var splitQual=new EventSessionDefinition {ProgressStatus=EventSessionStatus.Completed,ClassId="split",Round=1};
    for(var car=1;car<=total;car++)
    {
        splitRace.Entrants.Add(new(){CarNumber=car,DriverId="split"+car,DriverName="Driver "+car});
        splitRace.Results.Add(new(){CarNumber=car,DriverName="Driver "+car,Position=car,Laps=1,TotalTime="0:10.000"});
        splitRace.Laps.Add(new(car,car,"Driver "+car,1,TimeSpan.FromSeconds(10),TimeSpan.FromSeconds(10),liveStart,"test",true));
        splitQual.Entrants.Add(splitRace.Entrants.Last());splitQual.Results.Add(splitRace.Results.Last());
    }
    var splitReport=RaceReports.CompletedRace(new(){Sessions=[splitQual,splitRace]},splitRace);
    var sizes=splitReport.Sections.Select(s=>s.Columns.Length-1).ToArray();
    Equal((total+7)/8,sizes.Length,"Balanced report count for "+total);
    Equal(total,sizes.Sum(),"Every driver retained for "+total);
    Equal(true,sizes.Max()<=8 && sizes.Max()-sizes.Min()<=1,"Balanced group sizes for "+total);
    Equal(total,splitReport.Sections.SelectMany(s=>s.ResultsSummary!.Rows).Select(r=>r[1]).Distinct().Count(),"No duplicate or lost finishing results for "+total);
    foreach(var section in splitReport.Sections)
    {
        Equal(total,section.ResultsSummary!.Rows.Count,"Every group repeats all race results");
        Equal(section.Columns.Length-1,section.PriorQualifying!.Rows.Count,"Group has its own prior qualifiers");
    }
    if(total==10)Equal("5,5",string.Join(",",sizes),"Ten drivers split five and five");
    if(total==18)Equal("6,6,6",string.Join(",",sizes),"Eighteen drivers split six six six");
    if(total>8)Equal(sizes[0]+1,splitReport.LapDetails[(1,1,1)].Position,"Split report retains full-field position");
}
// Post-race report: saved results, crossing positions, pace, and only prior qualifying.
var reportStart=DateTimeOffset.Parse("2026-10-27T12:00:00Z");
var reportRace=new EventSessionDefinition {ClassId="rpt",SessionType=SessionType.Race,ProgressStatus=EventSessionStatus.Completed,
    StartedAt=reportStart,RaceMinutesOverride=1,Entrants=[new(){CarNumber=1,DriverId="a",DriverName="Alpha"},new(){CarNumber=2,DriverId="b",DriverName="Beta"}],
    Results=[new(){Position=2,CarNumber=1,DriverName="Alpha",Laps=2,TotalTime="0:12.000"},new(){Position=1,CarNumber=2,DriverName="Beta",Laps=2,TotalTime="0:11.000"}],
    Laps=[new(1,2,"Beta",1,TimeSpan.FromSeconds(5),TimeSpan.FromSeconds(5),reportStart.AddSeconds(5),"test",false),
        new(2,1,"Alpha",1,TimeSpan.FromSeconds(6),TimeSpan.FromSeconds(6),reportStart.AddSeconds(6),"test",false),
        new(3,2,"Beta",2,TimeSpan.FromSeconds(6),TimeSpan.FromSeconds(11),reportStart.AddSeconds(11),"test",true),
        new(4,1,"Alpha",2,TimeSpan.FromSeconds(6),TimeSpan.FromSeconds(12),reportStart.AddSeconds(12),"test",true)]};
var reportEvent=new RaceDayEventDefinition {Sessions=[reportRace]};
foreach(var q in new[]{(1,"a",10,"1:01.000",-2),(2,"b",11,"1:02.000",-1),(3,"a",99,"1:00.000",1)})
    reportEvent.Sessions.Add(new(){ClassId="rpt",Round=q.Item1,ProgressStatus=EventSessionStatus.Completed,CompletedAt=reportStart.AddMinutes(q.Item5),
        Entrants=[new(){CarNumber=7,DriverId=q.Item2,DriverName=q.Item2}],Results=[new(){CarNumber=7,Laps=q.Item3,TotalTime=q.Item4}]});
var detailedReport=RaceReports.CompletedRace(reportEvent,reportRace,1);
Equal("Beta,Alpha",string.Join(",",detailedReport.ResultsSummary!.Rows.Select(r=>r[2])),"Single-driver lap export retains complete finishing order");
Equal(2,detailedReport.LapDetails[(0,1,1)].Position,"Single driver position still compares full race field");
Equal("11/1:06.000",detailedReport.LapDetails[(0,1,1)].Pace,"Timed pace projects crossing after race duration");
Equal("2/0:12.000",detailedReport.LapDetails[(0,2,1)].Pace,"Finished lap shows actual finish pace");
Equal("2",detailedReport.PriorQualifying!.Rows.Single()[0],"Prior qualifying retains overall rank with driver filter");
Equal("10",detailedReport.PriorQualifying.Rows.Single()[2],"Later qualifying cannot change historical race report");
Equal("1",detailedReport.PriorQualifying.Rows.Single()[4],"Prior qualifying includes source round");
reportRace.RaceFormat=RaceFormat.Laps;reportRace.TargetLaps=20;
Equal("20/2:00.000",RaceReports.CompletedRace(reportEvent,reportRace,1).LapDetails[(0,1,1)].Pace,"Lap race pace uses target laps");
reportRace.RaceFormat=RaceFormat.Timed;reportRace.RaceMinutesOverride=null;
Equal("—",RaceReports.CompletedRace(reportEvent,reportRace,1).LapDetails[(0,1,1)].Pace,"Legacy missing duration is not guessed");
var detailedCsv=RaceReports.LapReportCsv(detailedReport);
Equal(true,detailedCsv.Contains("P:2/6.000 | 11/1:06.000"),"CSV lap cells label race position with P colon");
Equal(true,detailedCsv.IndexOf("RACE RESULTS")<detailedCsv.IndexOf("LAP ANALYSIS"),"CSV places results first");
Equal(true,detailedCsv.IndexOf("QUALIFYING ORDER")>detailedCsv.IndexOf("LAP ANALYSIS"),"CSV places prior qualifying last");

// Race audio follows elapsed race time; repeats and delayed ticks must not replay cues.
var audioSettings = new AppSettings { RaceLeadersEnabled = true, RaceLeaderCount = 3,
    RaceLeaderIntervalSeconds = 15, RaceHalfwayToneEnabled = true, RaceCountdownEnabled = true,
    RaceCountdownSeconds = 10, RaceTwoMinutesEnabled = true, RaceOneMinuteEnabled = true };
var audio = new RaceAudioSchedule();
Equal(true, audio.FirstCrossing(1), "First crossing cue");
Equal(false, audio.FirstCrossing(1), "No repeated first crossing cue");
Equal("Current leaders are A and B", RaceAudioSchedule.LeaderText(new[] { "A", "B" }, 3), "Only existing leaders");
Equal("Current leader is A", RaceAudioSchedule.LeaderText(new[] { "A", "B" }, 1), "One leader");
Equal("Current leaders are A, B, C, D, and E", RaceAudioSchedule.LeaderText(new[] { "A", "B", "C", "D", "E", "F" }, 5), "Five leader cap");
Equal(true, audio.Advance(15, 180, false, 0, 50, audioSettings).Contains("leaders"), "Leader interval");
Equal(0, audio.Advance(15.1, 180, false, 0, 50, audioSettings).Count, "No duplicate leaders");
Equal(true, audio.Advance(60.05, 180, false, 0, 50, audioSettings).Contains("2 minutes to go"), "Two minutes threshold");
Equal(true, audio.Advance(90, 180, false, 0, 50, audioSettings).Contains("halfway"), "Halfway time");
Equal(true, audio.Advance(120, 180, false, 0, 50, audioSettings).Contains("1 minute to go"), "One minute threshold");
Equal("10", audio.Advance(170.1, 180, false, 0, 50, audioSettings).Single(), "Countdown begins");
Equal(0, audio.Advance(170.2, 180, false, 0, 50, audioSettings).Count, "Countdown once per second");
Equal("7", audio.Advance(173.2, 180, false, 0, 50, audioSettings).Single(), "Delayed tick skips obsolete seconds");
Equal(0, audio.Advance(181, 180, false, 0, 50, audioSettings).Count, "No countdown after expiry");
audio.Reset();
Equal(true, audio.FirstCrossing(1), "Restart resets first crossing");
Equal(true, audio.Advance(1, 0, true, 3, 5, audioSettings).Contains("halfway"), "Lap race halfway rounds up");
Equal(0, audio.Advance(2, 0, true, 4, 5, audioSettings).Count, "Halfway only once");
var audioRestored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(audioSettings))!;
Equal(15, audioRestored.RaceLeaderIntervalSeconds, "Audio preferences persist");
Equal(true, audioRestored.RaceCountdownEnabled, "Countdown preference persists");
var headingSettings = new AppSettings { DashboardNextRaceHeadingColor = "#FF9999" };
var headingRestored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(headingSettings))!;
Equal("#FF9999", headingRestored.DashboardNextRaceHeadingColor, "Custom next race heading color persists");
Equal("#FFE066", JsonSerializer.Deserialize<AppSettings>("{}")!.DashboardNextRaceHeadingColor, "Old profiles get yellow next race heading");
Equal(true, headingRestored.DashboardColorsFollowTheme, "Custom next race heading does not disable theme defaults");
var announcementSettings = new AppSettings { CustomAnnouncementMessages = [" First ", "", "Third", "Fourth", "Fifth"] };
var restoredAnnouncements = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(announcementSettings))!;
Equal("First", restoredAnnouncements.CustomAnnouncement(1), "F1 message persisted and trimmed");
Equal("", restoredAnnouncements.CustomAnnouncement(2), "F2 blank stays disabled");
Equal("Third", restoredAnnouncements.CustomAnnouncement(3), "F3 message persisted");
Equal("Fourth", restoredAnnouncements.CustomAnnouncement(4), "F4 message persisted");
Equal("Fifth", restoredAnnouncements.CustomAnnouncement(5), "F5 message persisted");
Equal("", restoredAnnouncements.CustomAnnouncement(0), "Invalid low key ignored");
Equal("", restoredAnnouncements.CustomAnnouncement(6), "Invalid high key ignored");
Equal("", new AppSettings().CustomAnnouncement(5), "Old profiles have no enabled custom announcements");
Equal("", JsonSerializer.Deserialize<AppSettings>("{}")!.CustomAnnouncement(1), "Missing legacy messages are safe");
Equal("", JsonSerializer.Deserialize<AppSettings>("""{"CustomAnnouncementMessages":null}""")!.CustomAnnouncement(1), "Null legacy messages are safe");

// v0.16.6: arbitrary slider intervals and late timer callbacks.
audio.Reset();
audioSettings.RaceLeaderIntervalSeconds = 0;
Equal(false, audio.Advance(30, 180, false, 0, 50, audioSettings).Contains("leaders"), "Zero disables leaders without division by zero");
audio.Reset(); audioSettings.RaceLeaderIntervalSeconds = 7;
Equal(true, audio.Advance(7, 180, false, 0, 50, audioSettings).Contains("leaders"), "Seven-second slider interval");
Equal(true, audio.Advance(14, 180, false, 0, 50, audioSettings).Contains("leaders"), "Seven-second repeat");
audio.Reset();
Equal(true, audio.Advance(64, 180, false, 0, 50, audioSettings).Contains("2 minutes to go"), "Delayed tick retains two-minute cue");
Equal(false, audio.Advance(64.1, 180, false, 0, 50, audioSettings).Contains("2 minutes to go"), "Delayed cue never repeats");
Equal(true, audio.Advance(124, 180, false, 0, 50, audioSettings).Contains("1 minute to go"), "Delayed tick retains one-minute cue");
audio.Reset();
var coincident = audio.Advance(120, 240, false, 0, 50, audioSettings);
Equal(true, coincident.Contains("halfway") && coincident.Contains("2 minutes to go"), "Coincident calls available for combined speech");
audio.Reset();
Equal(true, audio.Advance(0, 120, false, 0, 50, audioSettings).Contains("2 minutes to go"), "Two-minute race boundary");
Equal(true, new AppSettings().RaceHalfwayToneEnabled && new AppSettings().RaceTwoMinutesEnabled && new AppSettings().RaceOneMinuteEnabled, "Time callouts default enabled");

// All seven tone choices persist independently, including silent and long cues.
var toneSettings = new AppSettings { StartTone = TonePattern.AirHorn, FirstCrossingTone = TonePattern.HighPing,
    FirstCrossingToneLength = ToneLength.Long, FirstCrossingToneFile = "first.wav", DriverFinishTone = TonePattern.DoublePulse,
    DriverFinishToneFile = "finish.mp3", HalfwayTone = TonePattern.Halfway, RaceHalfwayToneEnabled = false };
var toneRoundTrip = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(toneSettings))!;
Equal(TonePattern.AirHorn, toneRoundTrip.StartTone, "Air horn choice saved");
Equal(TonePattern.HighPing, toneRoundTrip.FirstCrossingTone, "First crossing sound saved");
Equal(ToneLength.Long, toneRoundTrip.FirstCrossingToneLength, "Long duration saved");
Equal("finish.mp3", toneRoundTrip.DriverFinishToneFile, "Driver finish file saved");
audio.Reset();
Equal(true, audio.Advance(90, 180, false, 0, 50, toneRoundTrip).Contains("halfway"), "Halfway tone can run without spoken callout");
toneRoundTrip.HalfwayTone = TonePattern.Silent; audio.Reset();
Equal(false, audio.Advance(90, 180, false, 0, 50, toneRoundTrip).Contains("halfway"), "Silent halfway and disabled speech stays silent");

TimeSpan Lap(decimal seconds) => TimeSpan.FromTicks((long)(seconds * TimeSpan.TicksPerSecond));
foreach (var (seconds, full, digit) in new (decimal, string, string)[] {
    (4.339m, "4 3", "3"), (15.444m, "15 4", "4"), (4.297m, "4 2", "2"),
    (5.0m, "5 0", "0"), (5.1m, "5 1", "1"), (4.2899999m, "4 2", "2"),
    (4.290m, "4 2", "2"), (4.350m, "4 3", "3"), (4.389m, "4 3", "3"),
    (4.390m, "4 3", "3"), (4.399m, "4 3", "3"),
    (4.990m, "4 9", "9"), (59.999m, "59 9", "9"),
    (0m, "", ""), (-1m, "", "") })
{
    Equal(full, LapAnnouncementFormatter.Format(Lap(seconds), false), $"Full {seconds}");
    Equal(digit, LapAnnouncementFormatter.Format(Lap(seconds), true), $"Tenths {seconds}");
}
var driver = new DriverProfile { FirstName = "Josh", LastName = "Ingersoll", Nickname = "Yoshi" };
Equal("Yoshi", driver.SpokenName, "Nickname fallback");
driver.PhoneticName = " Yoh shee ";
Equal("Yoh shee", driver.SpokenName, "Phonetic override");
Equal("Yoshi", driver.DisplayName, "Unchanged scoring name");
driver.PhoneticName = " "; driver.Nickname = "";
Equal("Josh Ingersoll", driver.SpokenName, "Full name fallback");
var oldNameSetting = JsonSerializer.Deserialize<AppSettings>("{\"LapAnnouncementsIncludeName\":true}")!;
Equal(true, oldNameSetting.AnnounceCheckInNames, "Check-in names enabled when migrating old options");
var legacy = JsonSerializer.Deserialize<AppSettings>("{\"Drivers\":[{\"FirstName\":\"Josh\",\"LastName\":\"Ingersoll\"}]}")!;
Equal(false, legacy.LapAnnouncementsEnabled, "Legacy settings stay quiet");
Equal("Josh Ingersoll", legacy.Drivers[0].SpokenName, "Legacy driver fallback");

// Real engine: exact stored timing survives formatting and rejected crossings
// do not supply a scored LapRecord for the announcement hook.
var engine = new RaceEngine();
var start = DateTimeOffset.Parse("2026-10-02T12:00:00Z");
var racers = new[] { new RacerEntry { CarNumber = 1, DriverId = driver.Id, DriverName = "Josh", Enabled = true } };
engine.Start(racers, TimeSpan.FromMinutes(5), 50, RaceFormat.Timed, Lap(1), SessionType.Qualifying, StartStyle.IndividualCrossing, start);
var crossing = engine.RegisterPassing(1, "test", start);
Equal(PassingResultCode.StartCrossing, crossing.Code, "Start crossing");
Equal<LapRecord?>(null, crossing.Lap, "No start-crossing callout");
var accepted = engine.RegisterPassing(1, "test", start + Lap(4.339m));
Equal(PassingResultCode.LapAccepted, accepted.Code, "Accepted lap");
Equal("4 3", LapAnnouncementFormatter.Format(accepted.Lap!.LapTime, false), "Engine lap callout");
Equal(Lap(4.339m), engine.Laps.Single().LapTime, "Scored milliseconds preserved");
var rejected = engine.RegisterPassing(1, "test", start + Lap(4.5m));
Equal(PassingResultCode.MinimumLapRejected, rejected.Code, "Rejected short lap");
Equal<LapRecord?>(null, rejected.Lap, "No rejected-lap callout");
engine.Stop(start + Lap(5));
Equal(false, engine.RegisterPassing(1, "test", start + Lap(9)).Accepted, "No post-stop lap");

// Finish decoration must follow each driver's clock AND final crossing, never master expiry alone.
var finishEngine = new RaceEngine();
finishEngine.Start(new[] { new RacerEntry { CarNumber=1, DriverName="A", Enabled=true }, new RacerEntry { CarNumber=2, DriverName="B", Enabled=true } },
    TimeSpan.FromSeconds(10), 50, RaceFormat.Timed, TimeSpan.FromSeconds(1), SessionType.Qualifying, StartStyle.IndividualCrossing, start);
finishEngine.RegisterPassing(1, "test", start);
finishEngine.RegisterPassing(2, "test", start.AddSeconds(5));
finishEngine.Tick(start.AddSeconds(11));
Equal(false, finishEngine.GetStandings(start.AddSeconds(11)).Any(r => r.IsFinished), "Expiry alone never highlights position");
Equal(true, finishEngine.RegisterPassing(1, "test", start.AddSeconds(11)).Lap!.Finished, "First driver final crossing");
Equal(false, finishEngine.RegisterPassing(2, "test", start.AddSeconds(11)).Lap!.Finished, "Later starter still racing");
Equal(1, finishEngine.GetStandings(start.AddSeconds(11)).Count(r => r.IsFinished), "Only completed driver's position marked");
Equal(true, finishEngine.RegisterPassing(2, "test", start.AddSeconds(16)).Lap!.Finished, "Later starter finishes after own clock");
finishEngine.UndoLastPassing(start.AddSeconds(16));
Equal(false, finishEngine.GetStandings(start.AddSeconds(16)).Single(r => r.CarNumber == 2).IsFinished, "Undo removes completed outline");

// Qualifying projection gaps: time only compares equivalent projected laps.
// Leader improvement is against established previous-round TQ, not last crossing.
Equal("+0.097", QualifyingPaceGap.BehindLeader(
    25, TimeSpan.FromSeconds(292.770), 25, TimeSpan.FromSeconds(292.867)),
    "Same-lap second-place pace is shown relative to leader");
Equal("+1 LAP", QualifyingPaceGap.BehindLeader(
    26, TimeSpan.FromSeconds(300), 25, TimeSpan.FromSeconds(290)),
    "Different-lap qualifier gap shows laps instead of misleading seconds");
Equal("—", QualifyingPaceGap.LeaderVsPreviousTq(
    25, TimeSpan.FromSeconds(293), 25, TimeSpan.FromSeconds(292.770)),
    "Leader not faster than previous TQ shows dash");
Equal("-0.250", QualifyingPaceGap.LeaderVsPreviousTq(
    25, TimeSpan.FromSeconds(292.520), 25, TimeSpan.FromSeconds(292.770)),
    "Leader faster than previous TQ shows negative time");
Equal("—", QualifyingPaceGap.LeaderVsPreviousTq(
    25, TimeSpan.FromSeconds(290), 26, TimeSpan.FromSeconds(300)),
    "Leader behind prior TQ by laps shows dash");
Equal("—", QualifyingPaceGap.LeaderVsPreviousTq(
    25, TimeSpan.FromSeconds(290), 0, null),
    "First qualifying round without TQ shows dash");

// Persistent race-fastest display is tied to best valid lap, not just a
// newly-set personal best or a transient crossing highlight.
var fastestRace = new RaceEngine();
var fastestStart = DateTimeOffset.Parse("2026-10-26T13:00:00Z");
fastestRace.Start(
    [new RacerEntry { CarNumber = 1, DriverName = "David", Enabled = true },
     new RacerEntry { CarNumber = 2, DriverName = "Crash", Enabled = true }],
    TimeSpan.FromMinutes(5), 50, RaceFormat.Timed, TimeSpan.Zero,
    SessionType.Qualifying, StartStyle.Tone, fastestStart);
fastestRace.RegisterPassing(1, "test", fastestStart);
fastestRace.RegisterPassing(2, "test", fastestStart);
fastestRace.RegisterPassing(1, "test", fastestStart.AddMilliseconds(3028));
fastestRace.RegisterPassing(2, "test", fastestStart.AddMilliseconds(3367));
Equal(true, fastestRace.GetStandings(fastestStart.AddSeconds(4))
    .Single(r => r.CarNumber == 1).IsFastestLap, "Race-fastest flag set for best valid lap");
Equal(false, fastestRace.GetStandings(fastestStart.AddSeconds(4))
    .Single(r => r.CarNumber == 2).IsFastestLap, "Slower driver does not own fastest lap");
fastestRace.RegisterPassing(1, "test", fastestStart.AddSeconds(8));
fastestRace.RegisterPassing(2, "test", fastestStart.AddSeconds(9));
Equal(true, fastestRace.GetStandings(fastestStart.AddSeconds(20))
    .Single(r => r.CarNumber == 1).IsFastestLap,
    "Race-fastest flag persists after slower subsequent laps and time passes");
fastestRace.RegisterPassing(2, "test", fastestStart.AddMilliseconds(11900)); // 2.900, new session best
Equal(true, fastestRace.GetStandings(fastestStart.AddSeconds(12))
    .Single(r => r.CarNumber == 2).IsFastestLap, "Race-fastest ownership transfers only on faster valid lap");
Equal(false, fastestRace.GetStandings(fastestStart.AddSeconds(12))
    .Single(r => r.CarNumber == 1).IsFastestLap, "Previous holder releases fastest highlight");

// The first physical passing after a tone must never count or become a breakout.
var toneBaseline = new RaceEngine();
toneBaseline.Start(racers, TimeSpan.FromMinutes(5), 50, RaceFormat.Timed,
    TimeSpan.FromSeconds(3), SessionType.Qualifying, StartStyle.Tone, start);
var baseline = toneBaseline.RegisterPassing(1, "test", start.AddMilliseconds(250));
Equal(PassingResultCode.StartCrossing, baseline.Code, "Tone first passing is a baseline");
Equal<LapRecord?>(null, baseline.Lap, "Tone first passing is not a scored lap");
Equal(0, toneBaseline.Breakouts.Count, "Tone first passing is not a breakout");
Equal(0, toneBaseline.Laps.Count, "Tone first passing creates no lap");
var toneLap = toneBaseline.RegisterPassing(1, "test", start.AddMilliseconds(4500));
Equal(PassingResultCode.LapAccepted, toneLap.Code, "Second passing creates first valid tone lap");
Equal(TimeSpan.FromMilliseconds(4250), toneLap.Lap!.LapTime, "First tone lap measured crossing to crossing");
Equal(start, toneBaseline.MasterStartedAt!.Value, "Tone starts master clock immediately");
toneBaseline.UndoLastPassing(start.AddSeconds(5));
Equal(0, toneBaseline.Laps.Count, "Undo returns to tone baseline without a phantom lap");

// Main seeding must use the best result across ALL completed qualifying rounds,
// even if a driver's final round is substantially slower.
EventSessionDefinition QualifyingFixture(int round, int aLaps, int bLaps) => new()
{
    Id = $"qual-round-{round}", Name = $"Qual Q{round}",
    ClassId = "seed-class", Round = round, SessionType = SessionType.Qualifying,
    ProgressStatus = EventSessionStatus.Completed,
    Entrants =
    [
        new SessionEntrant { CarNumber = 1, DriverId = "seed-a", DriverName = "Driver A" },
        new SessionEntrant { CarNumber = 2, DriverId = "seed-b", DriverName = "Driver B" }
    ],
    Results =
    [
        new StandingRow { CarNumber = 1, Laps = aLaps },
        new StandingRow { CarNumber = 2, Laps = bLaps }
    ]
};
var overallSeed = OverallQualifyingSeed.BestRunOrder(
    [QualifyingFixture(1, 75, 74), QualifyingFixture(2, 72, 76),
     QualifyingFixture(3, 70, 70)], "seed-class");
Equal("seed-b", overallSeed[0], "Main seed selects fastest best completed qualifying run");
Equal("seed-a", overallSeed[1], "Last round does not replace driver's best earlier run");
var missingSeed = OverallQualifyingSeed.BestRunOrder([QualifyingFixture(1, 75, 74)], "other-class");
Equal(0, missingSeed.Count, "Main seed does not mix classes");
Equal(QualificationOrder.Random, QualificationOrderExtensions.DefaultForRound(1), "Q1 defaults to random");
foreach (var round in new[] { 2, 3, 99 })
    Equal(QualificationOrder.OverallRoundResults, QualificationOrderExtensions.DefaultForRound(round), "Later qualifiers default to overall results");
Equal(3, (int)QualificationOrder.Manual, "Saved manual sort enum value remains compatible");
Equal(QualificationOrder.OverallRoundResults, QualificationOrderExtensions.FromDisplay("Overall Results"), "Overall results label round trips");
var seedRounds = new[] { QualifyingFixture(1,75,74), QualifyingFixture(2,72,76), QualifyingFixture(3,99,1) };
var seedRoster = seedRounds[0].Entrants.Append(new SessionEntrant { DriverId="new", DriverName="New racer" }).ToList();
var q2Seed = OverallQualifyingSeed.SortEntrants(seedRounds,"seed-class",seedRoster,2);
Equal("seed-a",q2Seed[0].DriverId,"Q2 excludes its own and later rounds");
var q3Seed = OverallQualifyingSeed.SortEntrants(seedRounds,"seed-class",seedRoster,3);
Equal("seed-b",q3Seed[0].DriverId,"Q3 uses best of Q1 and Q2");
Equal("new",q3Seed[2].DriverId,"No-result drivers sort after ranked drivers");
seedRounds[1].ProgressStatus = EventSessionStatus.Planned;
Equal("seed-a",OverallQualifyingSeed.SortEntrants(seedRounds,"seed-class",seedRoster,3)[0].DriverId,"Uncompleted qualifying results excluded");
Equal("seed-a",OverallQualifyingSeed.SortEntrants(seedRounds,"seed-class",seedRoster)[0].DriverId,"Mains use all completed qualifiers");

// Balanced seeded heats retain slow-to-fast race order but fast-to-slow car order.
var groupedSeeds = OverallQualifyingSeed.SplitHeats(Enumerable.Range(1, 10), 4, true);
Equal("7,8,9,10", string.Join(",", groupedSeeds[0]), "Slow heat has fastest member first");
Equal("4,5,6", string.Join(",", groupedSeeds[1]), "Middle heat has fastest member first");
Equal("1,2,3", string.Join(",", groupedSeeds[2]), "Fast heat has fastest member first");
Equal("1,2,3,4", string.Join(",", OverallQualifyingSeed.SplitHeats(Enumerable.Range(1,10),4,false)[0]), "Manual and random heat order preserved");
var timeFixture = QualifyingFixture(1, 42, 42);
timeFixture.Results[0].TotalTime = "4:05.000";
timeFixture.Results[1].TotalTime = "4:04.000";
Equal("seed-b", OverallQualifyingSeed.BestRunOrder([timeFixture], "seed-class")[0], "Saved total time breaks lap-count ties when lap records are unavailable");
var previousFixture = QualifyingFixture(2, 40, 39);
previousFixture.Results[0].TotalTime = "4:00.000";
Equal("seed-a", OverallQualifyingSeed.BestRuns([timeFixture,previousFixture], "seed-class", onlyRound: 2)[0].DriverId, "Previous round uses only that round");
var mainSeedFixture = new EventSessionDefinition { ClassId = "seed-class", SessionType = SessionType.Race, Entrants = [.. timeFixture.Entrants] };
var printSeedEvent = new RaceDayEventDefinition { Sessions = [timeFixture, previousFixture, mainSeedFixture] };
var printedSeed = RaceReports.Lineups(printSeedEvent, scope: new EventReportScope(SessionType.Race));
Equal("#2 · 42 / 4:05.000 (Q1)", printedSeed.Sections.Single().Rows[0][3], "Mains print best overall qualifying position, time and source round instead of latest round");
Equal("#1 · 42 / 4:04.000 (Q1)", printedSeed.Sections.Single().Rows[1][3], "Mains print fastest qualifier correctly");

// Race director delay counts elapsed whole seconds and never wraps the queue.
var directorNow = DateTimeOffset.UtcNow;
Equal(1, RaceDirectorAdvance.ElapsedSeconds(directorNow, directorNow.AddSeconds(1.9)), "Negative count uses whole elapsed seconds");
Equal(false, RaceDirectorAdvance.IsDue(119, true, 120), "Default delay not due early");
Equal(true, RaceDirectorAdvance.IsDue(120, true, 120), "Default delay due at 120");
Equal(false, RaceDirectorAdvance.IsDue(600, false, 120), "Disabled director never advances");
Equal(false, RaceDirectorAdvance.IsDue(14, true, 0), "Minimum delay enforced");
Equal(true, RaceDirectorAdvance.IsDue(600, true, 999), "Maximum delay enforced");
// Simulate the exact monotonic clock and announcements consumed by WPF.
var intermissionSettings = JsonSerializer.Deserialize<AppSettings>("{}")!;
Equal(false, intermissionSettings.AutoStartNextRaceEnabled, "Upgrade preserves manual starts");
Equal(true, intermissionSettings.BetweenRaceAnnouncementsEnabled, "Initial inter-race reminders enabled");
Equal(true, intermissionSettings.BetweenRaceAnnounceInitial, "Initial delay announces");
Equal("120,60,30,15,10,5", string.Join(",", intermissionSettings.BetweenRaceAnnouncementSeconds), "Default milestones");
var breakClock = new RaceDirectorCountdown(0,120);
Equal("2:00", RaceDirectorCountdown.Clock(breakClock.RemainingSeconds(0)), "Configured two-minute countdown");
Equal("1:59", RaceDirectorCountdown.Clock(breakClock.RemainingSeconds(1000)), "Counts down instead of negative elapsed");
Equal<int?>(120, breakClock.AdvanceAnnouncement(0,intermissionSettings.BetweenRaceAnnouncementSeconds,true,true), "Initial announcement");
Equal<int?>(null, breakClock.AdvanceAnnouncement(100,intermissionSettings.BetweenRaceAnnouncementSeconds,true,true), "No duplicate initial call");
foreach (int threshold in new[] {60,30,15,10,5})
{
    long time = (120-threshold)*1000L;
    Equal<int?>(threshold, breakClock.AdvanceAnnouncement(time,intermissionSettings.BetweenRaceAnnouncementSeconds,true,true), "Call milestone " + threshold);
    Equal<int?>(null, breakClock.AdvanceAnnouncement(time+100,intermissionSettings.BetweenRaceAnnouncementSeconds,true,true), "No duplicate " + threshold);
}
Equal(true, breakClock.TryExtend(115000,5), "Add five during active countdown");
Equal(10, breakClock.RemainingSeconds(115000), "Extension updates time immediately");
Equal<int?>(10, breakClock.AdvanceAnnouncement(115000,intermissionSettings.BetweenRaceAnnouncementSeconds,true,true), "Extension rearms crossed threshold");
Equal(true, breakClock.TryExtend(115000,15), "Add fifteen during active countdown");
Equal("0:25", RaceDirectorCountdown.Clock(breakClock.RemainingSeconds(115000)), "Both extensions accumulate");
Equal(false, breakClock.TryExtend(115000,10), "Reject unexpected duration");
Equal(0, breakClock.RemainingSeconds(140000), "Countdown reaches zero");
Equal(false, breakClock.TryExtend(140000,5), "Cannot extend expired timer");
Equal<int?>(null, breakClock.AdvanceAnnouncement(140000,intermissionSettings.BetweenRaceAnnouncementSeconds,true,true), "No stale call at zero");
var fiveMinutes = new RaceDirectorCountdown(100,300);
Equal("5:00", RaceDirectorCountdown.Clock(fiveMinutes.RemainingSeconds(100)), "Five-minute configured countdown");
Equal(false, RaceDirectorCountdown.ShouldPreload(16,false), "Never load early");
Equal(true, RaceDirectorCountdown.ShouldPreload(15,false), "Load at fifteen seconds");
Equal(false, RaceDirectorCountdown.ShouldPreload(10,true), "Do not load twice");
fiveMinutes.EnsurePreloadWindow(299100);
Equal(15, fiveMinutes.RemainingSeconds(299100), "Late safe preload restores fifteen-second check-in window");
Equal(true, RaceDirectorCountdown.TryParseDelay("5:00",out var delayMinutes), "Accept M:SS");
Equal(300, delayMinutes, "Five minutes parsed");
Equal(true, RaceDirectorCountdown.TryParseDelay("120",out var delaySeconds), "Accept legacy seconds");
Equal(120, delaySeconds, "Legacy 120 seconds parsed");
Equal(false, RaceDirectorCountdown.TryParseDelay("0:14",out _), "Reject delay below minimum");
Equal(false, RaceDirectorCountdown.TryParseDelay("1:60",out _), "Reject invalid seconds");
Equal(true, RaceDirectorCountdown.TryParseMilestones("60, 5; 15,60",out var customTimes), "Adjustable callout list");
Equal("60,15,5", string.Join(",",customTimes), "Sorted unique thresholds");
Equal(false, RaceDirectorCountdown.TryParseMilestones("0, 5",out _), "Reject invalid threshold");
Equal(true, RaceDirectorCountdown.TryParseMilestones("",out var emptyTimes), "Allow no milestones");
Equal(0, emptyTimes.Count, "No timed reminders");
var skippedClock = new RaceDirectorCountdown(0,120);
Equal<int?>(null, skippedClock.AdvanceAnnouncement(0,customTimes,false,true), "Announcer toggle respected");
Equal<int?>(59, skippedClock.AdvanceAnnouncement(61000,customTimes,true,false), "Dispatcher delay speaks actual remaining");
Equal("2 minutes until the start of the next race.", RaceDirectorCountdown.Announcement(120,true), "Auto-start announcement");
Equal("1 minute until the next race.", RaceDirectorCountdown.Announcement(60), "Manual-start announcement");
intermissionSettings.AutoStartNextRaceEnabled=true;
intermissionSettings.BetweenRaceAnnouncementsEnabled=false;
intermissionSettings.BetweenRaceAnnounceInitial=false;
intermissionSettings.BetweenRaceAnnouncementSeconds=customTimes;
var savedIntermission = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(intermissionSettings))!;
Equal(true,savedIntermission.AutoStartNextRaceEnabled,"Auto-start choice persists");
Equal(false,savedIntermission.BetweenRaceAnnouncementsEnabled,"Announcement toggle persists");
Equal(false,savedIntermission.BetweenRaceAnnounceInitial,"Initial announcement toggle persists");
Equal("60,15,5",string.Join(",",savedIntermission.BetweenRaceAnnouncementSeconds),"Customized timings persist");
var directorQueue = new[] {
    new EventSessionDefinition { Id="first", ProgressStatus=EventSessionStatus.Planned },
    new EventSessionDefinition { Id="done", ProgressStatus=EventSessionStatus.Completed },
    new EventSessionDefinition { Id="skip", ProgressStatus=EventSessionStatus.Skipped },
    new EventSessionDefinition { Id="next", ProgressStatus=EventSessionStatus.Planned }
};
Equal("next", RaceDirectorAdvance.NextPending(directorQueue,"done")?.Id, "Advance skips completed/skipped races without wrapping");
Equal<EventSessionDefinition?>(null, RaceDirectorAdvance.NextPending(directorQueue,"next"), "Final race never wraps");
Equal<EventSessionDefinition?>(null, RaceDirectorAdvance.NextPending(directorQueue,"stale"), "Missing race never advances");
Equal("GAP BEHIND", DashboardColumnCatalog.ColumnId("GAP AHEAD"), "Gap Ahead display maps to persisted setting");

// Upgrade notes include every skipped version and never repeat an acknowledged version.
var releaseFixture = "## 0.17.19\n- Future\n## 0.17.18\n- Newest\n- Duplicate\n## 0.17.17\n- Middle\n- Duplicate\n## 0.17.16\n- Old";
var releaseNotes = ReleaseChangeLog.Select(releaseFixture,new Version(0,17,18),new Version(0,17,16));
Equal(2,releaseNotes.Count,"Skipped versions included in update notes");
Equal(new Version(0,17,18),releaseNotes[0].Version,"Newest release first, future excluded");
Equal("Middle",releaseNotes[1].Changes.Single(),"Duplicate release note suppressed");
Equal(0,ReleaseChangeLog.Select(releaseFixture,new Version(0,17,18),new Version(0,17,18)).Count,"Same version produces no update notes");
Equal(0,ReleaseChangeLog.Select(releaseFixture,new Version(0,17,17),new Version(0,17,18)).Count,"Downgrade produces no update notes");
Equal(3,ReleaseChangeLog.Select(releaseFixture,new Version(0,17,18),null).Count,"Legacy install shows recent known notes");

// Race order suggestions must reduce conflicts, preserve class sequence and never mutate the input.
EventSessionDefinition AssistRace(string id,string cls,int heat,params string[] racers)=>new()
{
    Id=id,Name=id,ClassId=cls,Heat=heat,Round=1,ProgressStatus=EventSessionStatus.Planned,
    Entrants=racers.Select(d=>new SessionEntrant{DriverId=d,DriverName=d}).ToList()
};
var assistantSchedule=new[]{AssistRace("A1","A",1,"a"),AssistRace("B1","B",1,"a"),AssistRace("A2","A",2,"b"),AssistRace("C1","C",1,"b"),AssistRace("D1","D",1,"c")};
var assistantSnapshot=System.Text.Json.JsonSerializer.Serialize(assistantSchedule);
var assistantSuggestions=RaceOrderAssistant.Find(assistantSchedule);
Equal(3,assistantSuggestions.Count,"Race order assistant offers three priorities");
foreach(var suggestion in assistantSuggestions)
{
    Equal(true,suggestion.Score.Conflicts<ConsecutiveRaceDetector.Find(assistantSchedule).Count,"Suggestion reduces conflicts");
    Equal(suggestion.Score.Conflicts,ConsecutiveRaceDetector.Find(suggestion.Order).Count,"Suggestion measures actual full schedule conflicts");
    Equal(true,suggestion.Order.ToList().FindIndex(s=>s.Id=="A1")<suggestion.Order.ToList().FindIndex(s=>s.Id=="A2"),"Suggestion preserves class heat sequence");
}
Equal(assistantSnapshot,System.Text.Json.JsonSerializer.Serialize(assistantSchedule),"Suggestion search does not mutate the lineup");
assistantSchedule[0].ProgressStatus=EventSessionStatus.Completed;
foreach(var suggestion in RaceOrderAssistant.Find(assistantSchedule))
    Equal("A1",suggestion.Order[0].Id,"Completed race remains locked");
var assistantSecondRoundFixtures=Enumerable.Range(0,5).Select(i=>AssistRace("Q2-"+i,"Q2Class"+i,1,i<2?"same":"other"+i)).ToArray();
foreach(var session in assistantSecondRoundFixtures)session.Round=2;
var twoRoundSchedule=assistantSchedule.Concat(assistantSecondRoundFixtures).ToArray();
foreach(var round in new[]{1,2})
{
    var choice=new DashboardRoundChoice(SessionType.Qualifying,round);
    var singleRoundSuggestions=RaceOrderAssistant.Find(twoRoundSchedule,choice);
    Equal(true,singleRoundSuggestions.Count>0,"Each qualifying round has independent improvement suggestions");
    foreach(var suggestion in singleRoundSuggestions)
    {
        Equal(choice,suggestion.Round,"Suggestions identify exactly one qualifying round");
        Equal(true,twoRoundSchedule.Where(s=>s.Round!=round).Select(s=>s.Id).SequenceEqual(suggestion.Order.Where(s=>s.Round!=round).Select(s=>s.Id)),"Other qualifying rounds remain unchanged");
        Equal(true,twoRoundSchedule.Select((s,i)=>(s,i)).Where(x=>x.s.Round!=round).All(x=>suggestion.Order[x.i].Id==x.s.Id),"Other round slots remain fixed");
    }
}
// Back-to-back warning operates on physical races, not nested combined class rows.
var combinedOne = new EventSessionDefinition
{
    Id = "combined-first", Name = "Class A Q1", CombinedRaceId = "race-combined",
    Entrants = [new SessionEntrant { DriverId = "driver-a", DriverName = "Driver A" }]
};
var combinedTwo = new EventSessionDefinition
{
    Id = "combined-second", Name = "Class B Q1", CombinedRaceId = "race-combined",
    Entrants = [new SessionEntrant { DriverId = "driver-b", DriverName = "Driver B" }]
};
var nextHeat = new EventSessionDefinition
{
    Id = "next-heat", Name = "Class C Q1",
    Entrants = [new SessionEntrant { DriverId = "driver-a", DriverName = "Driver A" }]
};
var combinedWarnings = ConsecutiveRaceDetector.Find([combinedOne, combinedTwo, nextHeat]);
Equal(1, combinedWarnings.Count, "Warn when a racer in any combined class runs the next race");
Equal("driver-a", combinedWarnings[0].DriverId, "Combined warning identifies correct driver");
Equal(true, combinedWarnings[0].FirstRace.Contains("Class A Q1") &&
    combinedWarnings[0].FirstRace.Contains("Class B Q1"), "Warning describes combined class races");
Equal(0, ConsecutiveRaceDetector.Find([combinedOne, combinedTwo]).Count,
    "Combined class rows are one physical race and do not warn each other");
combinedOne.ProgressStatus = EventSessionStatus.Completed;
combinedTwo.ProgressStatus = EventSessionStatus.Completed;
nextHeat.ProgressStatus = EventSessionStatus.Completed;
Equal(0, ConsecutiveRaceDetector.Find([combinedOne, combinedTwo, nextHeat]).Count,
    "Completed historical pairs do not trigger a new warning");

// Master clock starts at START, even when personal scoring waits for a crossing.
foreach (var style in new[] { StartStyle.Tone, StartStyle.IndividualCrossing, StartStyle.LeaderCrossing })
{
    var master = new RaceEngine();
    master.Start(racers, TimeSpan.FromSeconds(10), 50, RaceFormat.Timed, TimeSpan.Zero, SessionType.Qualifying, style, start);
    Equal(TimeSpan.FromSeconds(7), master.GetRemaining(start.AddSeconds(3)), "Master runs before crossing " + style);
    Equal(TimeSpan.FromSeconds(-2), master.GetRemaining(start.AddSeconds(12)), "Master goes negative " + style);
    if (style != StartStyle.Tone)
    {
        master.RegisterPassing(1, "test", start.AddSeconds(3));
        Equal(TimeSpan.FromSeconds(10), master.GetRacerRemaining(1, start.AddSeconds(3))!.Value, "Personal clock starts at crossing " + style);
        Equal(TimeSpan.FromSeconds(7), master.GetRemaining(start.AddSeconds(3)), "Crossing never resets master " + style);
    }
    master.Stop(start.AddSeconds(12));
    Equal(TimeSpan.FromSeconds(-2), master.GetRemaining(start.AddSeconds(30)), "Stopped master freezes " + style);
    master.Reset();
    Equal<DateTimeOffset?>(null, master.MasterStartedAt, "Reset clears master " + style);
}
Equal("-0:04.2", RaceEngine.FormatMasterClock(TimeSpan.FromMilliseconds(-4200)), "Signed overtime display");
Equal("0:00.0", RaceEngine.FormatMasterClock(TimeSpan.Zero), "Exact zero display");
var completionClock = new RaceEngine();
completionClock.Start(racers, TimeSpan.FromSeconds(10), 50, RaceFormat.Timed, TimeSpan.Zero, SessionType.Qualifying, StartStyle.IndividualCrossing, start);
completionClock.RegisterPassing(1, "test", start.AddSeconds(3));
completionClock.RegisterPassing(1, "test", start.AddSeconds(14));
Equal(TimeSpan.FromSeconds(-4), completionClock.GetRemaining(start.AddSeconds(20)), "Completed master freezes at final crossing");
completionClock.UndoLastPassing(start.AddSeconds(20));
Equal(TimeSpan.FromSeconds(-10), completionClock.GetRemaining(start.AddSeconds(20)), "Undo resumes original master");
completionClock.FalseStart();
Equal<DateTimeOffset?>(null, completionClock.MasterStartedAt, "False start clears master");

// Never touch a real Race Control database when this check is run on Windows.
// Verify the application's snapshot serializer and the per-driver JSON contract.
driver.PhoneticName = "Yoh shee";
var settings = new AppSettings { LapAnnouncementsEnabled = true, LapAnnouncementsTenthsOnly = true,
    AnnounceCheckInNames = true, LapSpeechRate = 3, LapSpeechVolume = 75, Drivers = [driver] };
var saved = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
Equal(true, saved.LapAnnouncementsEnabled, "Enable persisted");
Equal(true, saved.LapAnnouncementsTenthsOnly, "Tenths persisted");
Equal(true, saved.AnnounceCheckInNames, "Name setting persisted");
Equal(3, saved.LapSpeechRate, "Speed persisted");
Equal(75, saved.LapSpeechVolume, "Volume persisted");
Equal("Yoh shee", saved.Drivers[0].SpokenName, "Phonetics persisted");

// This optional integration check requires an isolated data directory on Linux.
if (args.Contains("--isolated-database"))
{
    var db = new RaceControlDatabaseService();
    if (!db.DatabasePath.StartsWith("/tmp/imrc-callout-test-data/", StringComparison.Ordinal))
        throw new Exception("Refusing to use a non-isolated database.");
    await db.SaveApplicationStateAsync(settings);
    var loaded = (await new RaceControlDatabaseService().LoadApplicationStateAsync())!;
    Equal(true, loaded.LapAnnouncementsTenthsOnly, "SQLite setting reload");
    Equal("Yoh shee", loaded.Drivers[0].PhoneticName, "SQLite phonetic reload");

    var practiceHistory = new PracticeHistoryService();
    await practiceHistory.SaveStintAsync(assignedLap.Card, practiceStart.AddSeconds(15));
    var savedPractice = (await practiceHistory.LoadRecentStintsAsync(driverId: practiceDriver.Id)).Single();
    Equal(originalStint, savedPractice.StintId, "Assigned practice stint is saved under the selected driver");
    var savedPracticeLaps = await practiceHistory.LoadLapsAsync(savedPractice.StintId);
    Equal(2, savedPracticeLaps.Count, "History includes laps recorded before and after assignment");
    var practiceUsage = (await practiceHistory.LoadTransponderUsageDatesAsync()).Single(x=>x.DriverId==practiceDriver.Id && x.TransponderId=="987654");
    Equal(new DateTime(2026,11,9),practiceUsage.Date,"SQLite practice date is loaded without reading lap details");
}
// Separate dashboard switches and selected voice survive upgrade and save/reload.
var preferences = new AppSettings { LapAnnouncementsEnabled = true };
Equal(true, preferences.PracticeLapCalloutsEnabled, "Practice inherits previous race preference");
preferences.PracticeLapAnnouncementsEnabled = false;
Equal(true, preferences.LapAnnouncementsEnabled, "Practice off leaves race on");
Equal(false, preferences.PracticeLapCalloutsEnabled, "Practice explicitly off");
preferences.LapAnnouncementsEnabled = false;
preferences.PracticeLapAnnouncementsEnabled = true;
preferences.LapSpeechVoice = "Test installed voice";
var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(preferences))!;
Equal(false, restored.LapAnnouncementsEnabled, "Race switch saved independently");
Equal(true, restored.PracticeLapCalloutsEnabled, "Practice switch saved independently");
Equal("Test installed voice", restored.LapSpeechVoice, "Selected voice saved");
Equal(true, restored.AnnounceCheckInNames, "Check-in names independent of lap switch");
Equal("", legacy.LapSpeechVoice, "Legacy default voice");

// Regional choices use real installed voices; preserve existing exact names.
AnnouncerVoice[] availableVoices = [new("US voice","en-US","Male"), new("British voice","en-GB","Female"),
    new("Australian voice","en-AU","Male"), new("Australian second","en-AU","Female"), new("French voice","fr-FR","Female")];
var accentChoices=AnnouncerVoiceCatalog.Choices(availableVoices,"Legacy voice");
Equal(true, accentChoices.Any(v=>v.Value=="locale:en-GB" && v.Label.Contains("British voice")), "British accent maps to installed UK voice");
Equal(true, accentChoices.Any(v=>v.Value=="locale:en-AU" && v.Label.Contains("Australian")), "Australian accent maps to installed AU voice");
Equal("British voice", AnnouncerVoiceCatalog.Resolve("locale:en-GB",availableVoices,"US voice"), "British accent resolution");
Equal("Australian second", AnnouncerVoiceCatalog.Resolve("locale:en-AU",availableVoices,"US voice"), "Australian accent deterministic resolution");
Equal("Australian voice", AnnouncerVoiceCatalog.Resolve("Australian voice",availableVoices,"US voice"), "Explicit installed voice preserved");
Equal("US voice", AnnouncerVoiceCatalog.Resolve("locale:en-CA",availableVoices,"US voice"), "Unavailable accent uses default");
Equal(true, accentChoices.Any(v=>v.Value=="locale:en-CA" && v.Label.Contains("not installed")), "Unavailable accent explicitly labeled");
Equal(true, accentChoices.Any(v=>v.Value=="Legacy voice" && v.Label.Contains("unavailable")), "Unavailable saved name retained");
Equal("US voice", AnnouncerVoiceCatalog.Resolve("Legacy voice",availableVoices,"US voice"), "Unavailable legacy name uses default");
Equal("US voice", AnnouncerVoiceCatalog.Resolve("",availableVoices,"US voice"), "Default voice unchanged");
Equal("French voice", AnnouncerVoiceCatalog.Resolve("French voice",availableVoices,"US voice"), "Other installed languages still selectable");
Equal(true, AnnouncerVoiceCatalog.Choices([],"locale:en-AU").Any(v=>v.Value=="locale:en-AU" && v.Label.Contains("not installed")), "Regional option shown without compatible engine voices");
preferences.LapSpeechVoice="locale:en-AU";
Equal("locale:en-AU",JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(preferences))!.LapSpeechVoice,"Accent preference survives settings round trip");
Equal(30,ClassPrintColors.Choices.Length,"Expanded class color palette");
Equal(30,ClassPrintColors.Choices.Select(c=>c.Hex).Distinct(StringComparer.OrdinalIgnoreCase).Count(),"Unique class colors");
Equal("#EF5350", ClassPrintColors.Safe("#EF5350"), "Existing red choice preserved");
Equal("#36E1CD", new ClassDefinition { PrintColor="#36e1cd" }.PrintColor,"New class color normalized and retained");

// Exercise the same queue consumed by the Windows speech service.
SpeechCallout Call(string text, long at, bool isLap = true, int age = 500) =>
    new(text, 6, 100, at, isLap, "", age);
var queue = new SpeechCalloutQueue();
queue.Enqueue(Call("4 1", 0), true, LapSpeechBusyMode.LatestOnly);
queue.Enqueue(Call("4 2", 100), true, LapSpeechBusyMode.LatestOnly);
Equal(1, queue.PendingLaps, "Only one lap may wait");
Equal(1, queue.SkippedLaps, "Replaced stale lap counted");
Equal(true, queue.TryDequeue(150, out var latest), "Latest lap available");
Equal("4 2", latest.Text, "Latest arrival replaces older lap");
queue.Enqueue(Call("4 3", 200), true, LapSpeechBusyMode.LatestOnly);
Equal(false, queue.TryDequeue(701, out _), "Old lap expires before speaking");
queue.Enqueue(Call("4 4", 800), true, LapSpeechBusyMode.SkipWhenBusy);
Equal(0, queue.PendingLaps, "Skip mode never queues behind speech");
queue.Enqueue(Call("Yoh shee", 900, false), false, LapSpeechBusyMode.LatestOnly);
queue.Enqueue(Call("4 5", 900), true, LapSpeechBusyMode.LatestOnly);
queue.ClearLaps();
Equal(true, queue.TryDequeue(5000, out var name), "Lap toggle preserves waiting check-in name");
Equal("Yoh shee", name.Text, "Name preserved");
queue.Enqueue(Call("old lap", 6000), true, LapSpeechBusyMode.LatestOnly);
queue.Enqueue(Call("new lap", 6100), true, LapSpeechBusyMode.SkipWhenBusy);
Equal(0, queue.PendingLaps, "Switching to skip mode clears previous waiting lap");
queue.Enqueue(Call("lap", 6200), true, LapSpeechBusyMode.LatestOnly);
queue.Enqueue(Call("name", 6200, false), true, LapSpeechBusyMode.LatestOnly);
queue.Clear();
Equal(false, queue.TryDequeue(6200, out _), "End/stop clears every pending call");

queue.Enqueue(Call("check-in", 7000, false), true, LapSpeechBusyMode.LatestOnly);
queue.Enqueue(Call("15 seconds", 7000, false,2000) with { IsIntermission=true }, true, LapSpeechBusyMode.LatestOnly);
queue.Enqueue(Call("10 seconds", 7100, false,2000) with { IsIntermission=true }, true, LapSpeechBusyMode.LatestOnly);
Equal(true, queue.TryDequeue(7200, out var checkInPrompt), "Countdown replacement preserves check-in");
Equal("check-in", checkInPrompt.Text, "Normal prompt unchanged");
Equal(true, queue.TryDequeue(7200, out var countdownPrompt), "Latest countdown available");
Equal("10 seconds", countdownPrompt.Text, "Old countdown replaced");
queue.Enqueue(Call("obsolete",7300,false,2000) with { IsIntermission=true }, true, LapSpeechBusyMode.LatestOnly);
Equal(false, queue.TryDequeue(9301,out _), "Late countdown prompt expires");
queue.Enqueue(Call("extended",10000,false,2000) with { IsIntermission=true }, true, LapSpeechBusyMode.LatestOnly);
queue.Enqueue(Call("custom",10000,false), true,LapSpeechBusyMode.LatestOnly);
queue.ClearIntermission();
Equal(true,queue.TryDequeue(10001,out var customPrompt),"Cancellation preserves other announcements");
Equal("custom",customPrompt.Text,"Custom announcement retained");
Equal(false,queue.TryDequeue(10001,out _),"Cancelled countdown removed");
// Keep All ignores age, retains arrival order, and gives ordinary announcements
// priority even while a new lap is waiting for its configured speech gap.
var fifo = new SpeechCalloutQueue();
fifo.Enqueue(Call("4 1", 0), true, LapSpeechBusyMode.KeepAll);
fifo.Enqueue(Call("4 2", 100), true, LapSpeechBusyMode.KeepAll);
fifo.Enqueue(Call("4 3", 200), true, LapSpeechBusyMode.KeepAll);
Equal(3, fifo.PendingLaps, "Keep All holds every lap");
Equal(0, fifo.SkippedLaps, "Keep All does not replace laps");
Equal(false, fifo.TryDequeue(5000, out _, allowLaps: false), "No lap starts during pause");
Equal(3, fifo.PendingLaps, "A pause never discards queued laps");
fifo.Enqueue(Call("Halfway", 5000, false), false, LapSpeechBusyMode.KeepAll);
Equal(true, fifo.TryDequeue(5000, out var priority, allowLaps: false), "Announcements are not blocked by lap pause");
Equal("Halfway", priority.Text, "Priority announcement retains backlog");
foreach (var expected in new[] { "4 1", "4 2", "4 3" })
{
    Equal(true, fifo.TryDequeue(10000, out var oldCall), "Keep All ignores age");
    Equal(expected, oldCall.Text, "Keep All preserves FIFO order");
}
Equal(0, fifo.SkippedLaps, "No expiry or skipped laps in Keep All");
fifo.Enqueue(Call("waiting1", 10001), true, LapSpeechBusyMode.KeepAll);
fifo.Enqueue(Call("waiting2", 10002), true, LapSpeechBusyMode.KeepAll);
fifo.Enqueue(Call("new latest", 10003), true, LapSpeechBusyMode.LatestOnly);
Equal(1, fifo.PendingLaps, "Return to latest mode drops old backlog");
Equal(2, fifo.SkippedLaps, "Discarded queued laps counted");
fifo.Clear();
Equal(0, fifo.PendingLaps, "Stop clears Keep All backlog");

// Finite multi-lap queues keep the oldest, skip incoming laps when full, and
// release expired slots before evaluating a newly arriving call.
foreach (var mode in new[] { LapSpeechBusyMode.KeepTwo, LapSpeechBusyMode.KeepThree })
{
    var bounded = new SpeechCalloutQueue();
    var limit = SpeechCalloutQueue.WaitingLimit(mode);
    Equal(mode == LapSpeechBusyMode.KeepTwo ? 2 : 3, limit, "Chosen number of waiting laps");
    for (var i = 0; i < limit; i++)
        bounded.Enqueue(Call($"lap {i}", i, age: 10000), true, mode);
    bounded.Enqueue(Call("new when full", 100, age: 10000), true, mode);
    Equal(limit, bounded.PendingLaps, "Finite queue respects waiting limit");
    Equal(1, bounded.SkippedLaps, "Full finite queue skips new arrival");
    for (var i = 0; i < limit; i++)
    {
        Equal(true, bounded.TryDequeue(10000, out var kept), "Ten-second waiting limit includes exact boundary");
        Equal($"lap {i}", kept.Text, "Oldest waiting calls retain arrival order");
    }
    Equal(false, bounded.TryDequeue(10000, out _), "New arrival was not retained");

    for (var i = 0; i < limit; i++)
        bounded.Enqueue(Call($"expired {i}", 20000, age: 250), true, mode);
    bounded.Enqueue(Call("fresh", 20251, age: 250), true, mode);
    Equal(1, bounded.PendingLaps, "Expired slots cleared before new arrival is considered");
    Equal(true, bounded.TryDequeue(20501, out var fresh), "Fresh call occupies expired slot");
    Equal("fresh", fresh.Text, "A full but expired queue does not skip a fresh call");
}
Equal(0, SpeechCalloutQueue.WaitingLimit(LapSpeechBusyMode.SkipWhenBusy), "None means no waiting laps");
Equal(250, SpeechCalloutQueue.MinimumAgeMilliseconds, "Minimum waiting time quarter second");
Equal(10000, SpeechCalloutQueue.MaximumAgeMilliseconds, "Maximum waiting time ten seconds");
Equal(true, SpeechCalloutQueue.PreservesQueuedLaps(LapSpeechBusyMode.KeepTwo), "Two-lap queue preserved during routine announcements");
Equal(true, SpeechCalloutQueue.PreservesQueuedLaps(LapSpeechBusyMode.KeepThree), "Three-lap queue preserved during routine announcements");
Equal(false, SpeechCalloutQueue.PreservesQueuedLaps(LapSpeechBusyMode.LatestOnly), "Existing interrupt policy retained for latest mode");

// Driver finish names are separate priority prompts and cannot be lost to a
// normal race-clock interruption, queue age, or an in-progress lap gap.
var finishes = new SpeechCalloutQueue();
finishes.Enqueue(Call("old lap", 0), true, LapSpeechBusyMode.KeepAll);
finishes.Enqueue(Call("ordinary", 0, false), true, LapSpeechBusyMode.LatestOnly);
finishes.Enqueue(Call("Yoh shee finished.", 1, false) with { IsDriverFinish = true }, true, LapSpeechBusyMode.LatestOnly);
finishes.Enqueue(Call("Alex finished.", 2, false) with { IsDriverFinish = true }, true, LapSpeechBusyMode.LatestOnly);
finishes.ClearNonFinish();
finishes.Enqueue(Call("All drivers are done.", 100, false), true, LapSpeechBusyMode.LatestOnly);
Equal(true, finishes.TryDequeue(20000, out var firstFinish, allowLaps: false), "Finish name not delayed by lap gap or age");
Equal("Yoh shee finished.", firstFinish.Text, "First finish spoken before later finish and all-done");
Equal(true, finishes.TryDequeue(20001, out var secondFinish), "Second finish remains queued through clock interrupt");
Equal("Alex finished.", secondFinish.Text, "Finish names preserve crossing order");
Equal(true, finishes.TryDequeue(20002, out var allDone), "Completion notice remains after names");
Equal("All drivers are done.", allDone.Text, "Names precede all-drivers-done call");
finishes.Enqueue(Call("old race finished", 20003, false) with { IsDriverFinish = true }, true, LapSpeechBusyMode.LatestOnly);
finishes.Clear();
Equal(false, finishes.TryDequeue(20004, out _), "Explicit reset clears pending finish names");

// The gap is measured from speech completion and is non-blocking, not a delay
// before the first call or an additional pause between spoken digits.
var spacing = new LapSpeechSpacing();
Equal(0, spacing.RemainingMilliseconds(1000), "First call has no gap");
spacing.Complete(1000, 0);
Equal(0, spacing.RemainingMilliseconds(1000), "Zero pause permits back-to-back calls");
spacing.Complete(2000, 1500);
Equal(1500, spacing.RemainingMilliseconds(2000), "Pause starts when speech completes");
Equal(1, spacing.RemainingMilliseconds(3499), "Next lap cannot start early");
Equal(0, spacing.RemainingMilliseconds(3500), "Next lap eligible at exact gap");
spacing.Complete(4000, 5000);
Equal(2000, spacing.RemainingMilliseconds(4000), "Gap clamps to two seconds");
spacing.Reset();
Equal(0, spacing.RemainingMilliseconds(4001), "Stop resets remaining gap");
spacing.Complete(5000, -100);
Equal(0, spacing.RemainingMilliseconds(5000), "Negative gap clamps to zero");
var aged = new SpeechCalloutQueue();
aged.Enqueue(Call("latest", 0), true, LapSpeechBusyMode.LatestOnly);
Equal(false, aged.TryDequeue(2000, out _, allowLaps: false), "Delayed latest-only call waits");
Equal(false, aged.TryDequeue(2000, out _), "Latest-only still honors configured age after pause");

// Ten minutes of 8 cars / four-second laps (1,200 crossings), with both evenly
// spaced crossings and 8-car bursts. Simulated slow speech takes 650 ms/call.
foreach (var mode in Enum.GetValues<LapSpeechBusyMode>())
foreach (var burst in new[] { false, true })
{
    var load = new SpeechCalloutQueue();
    long? endsAt = null;
    int offered = 0, starts = 0, maxPending = 0;
    void PumpAt(long now)
    {
        if (endsAt is null && load.TryDequeue(now, out var call))
        {
            if (mode != LapSpeechBusyMode.KeepAll && now - call.QueuedAt > 500) throw new Exception("Stale call started");
            starts++;
            endsAt = now + 650;
        }
    }
    for (int crossingIndex = 0; crossingIndex < 1200; crossingIndex++)
    {
        long now = burst ? (crossingIndex / 8) * 4000L : crossingIndex * 500L;
        while (endsAt.HasValue && endsAt.Value <= now)
        {
            long finished = endsAt.Value;
            endsAt = null;
            PumpAt(finished);
        }
        load.Enqueue(Call("4 3", now), endsAt.HasValue, mode);
        offered++;
        maxPending = Math.Max(maxPending, load.PendingLaps);
        PumpAt(now);
    }
    if (mode == LapSpeechBusyMode.KeepAll)
    {
        Equal(true, maxPending > 1, "Keep All supports an actual backlog");
        Equal(0, load.SkippedLaps, "Keep All never discards under load");
        while (endsAt.HasValue)
        {
            long finished = endsAt.Value;
            endsAt = null;
            PumpAt(finished);
        }
        Equal(offered, starts, "Every offered Keep All call eventually starts");
    }
    else
    {
        Equal(true, maxPending <= Math.Max(1, SpeechCalloutQueue.WaitingLimit(mode)), $"Bounded queue under {mode}, burst={burst}");
        Equal(true, load.SkippedLaps > 0, $"Overload drops calls under {mode}, burst={burst}");
    }
    Equal(offered, starts + load.SkippedLaps + load.PendingLaps, "Every offered lap accounted for");
    load.Clear(); // Same queue operation used by service Stop() at race completion.
    endsAt = null; // Service also cancels its sole active speech prompt.
    Equal(false, load.TryDequeue(600000, out _), "No post-race backlog");
}
var speechOptions = new AppSettings { LapSpeechRate = 10, NameSpeechRate = -3,
    LapSpeechBusyMode = LapSpeechBusyMode.KeepThree, LapSpeechMaxAgeMilliseconds = 10000, LapSpeechPauseMilliseconds = 1700 };
var speechReload = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(speechOptions))!;
Equal(10, speechReload.LapSpeechRate, "Fast number speed saved");
Equal(-3, speechReload.NameSpeechRate, "Slow name speed saved independently");
Equal(LapSpeechBusyMode.KeepThree, speechReload.LapSpeechBusyMode, "Three-lap queue mode saved");
Equal(1700, speechReload.LapSpeechPauseMilliseconds, "Lap pause saved");
Equal(0, legacy.LapSpeechPauseMilliseconds, "Legacy upgrade keeps no added gap");
Equal(1.5, ToneLength.Short.PlaybackSpeed(), "Short custom sounds play faster");
Equal(1.0, ToneLength.Normal.PlaybackSpeed(), "Normal custom sounds play at original rate");
Equal(0.75, ToneLength.Long.PlaybackSpeed(), "Long custom sounds play slower");
Equal(0, (int)LapSpeechBusyMode.LatestOnly, "Existing latest-only enum ID preserved");
Equal(1, (int)LapSpeechBusyMode.SkipWhenBusy, "Existing skip-mode enum ID preserved");
Equal(10000, speechReload.LapSpeechMaxAgeMilliseconds, "Extended maximum call age saved");
Equal(0, legacy.NameSpeechRate, "Legacy upgrade starts name speed at normal");
Equal(500, legacy.LapSpeechMaxAgeMilliseconds, "Default call age is half a second");


// Reopen and edit a saved round while retaining other rounds and completed history.
var firstDriver = new DriverProfile { FirstName = "First" };
var lateDriver = new DriverProfile { FirstName = "Late", PhoneticName = "Layt" };
var completedHeat = new EventSessionDefinition { ClassId = "class-a", Round = 1, Heat = 1,
    ProgressStatus = EventSessionStatus.Completed, CompletedAt = start,
    Results = [new StandingRow { CarNumber = 1, DriverName = "Winner", Position = 1, Laps = 42 }] };
var pending = new EventSessionDefinition { ClassId = "class-a", Round = 1, Heat = 2,
    ProgressStatus = EventSessionStatus.Loaded,
    Entrants = [new SessionEntrant { CarNumber = 1, DriverId = firstDriver.Id, DriverName = "First" }] };
var otherRound = new EventSessionDefinition { ClassId = "class-a", Round = 2 };
var otherClass = new EventSessionDefinition { ClassId = "class-b", Round = 1 };
var raceDay = new RaceDayEventDefinition { ClassIds = ["class-a", "class-b"],
    Sessions = [completedHeat, pending, otherRound, otherClass] };
var completedHeatJson = JsonSerializer.Serialize(completedHeat);
var edited = JsonSerializer.Deserialize<EventSessionDefinition>(JsonSerializer.Serialize(pending))!;
edited.Entrants.Insert(0, new SessionEntrant { CarNumber = 1, DriverId = lateDriver.Id,
    DriverName = "Late", TransponderId = "123456", SeedRank = 8 });
edited.Entrants[1].CarNumber = 2;
Equal(1, pending.Entrants.Count, "Preview additions do not mutate original before save");
Equal(true, SavedRoundEditor.PreservesCompletedResults([completedHeat, pending], [completedHeat, edited]), "Mixed round can be saved");
Equal(false, SavedRoundEditor.PreservesCompletedResults([completedHeat], []), "Completed heat cannot disappear");
var completedClone = JsonSerializer.Deserialize<EventSessionDefinition>(completedHeatJson)!;
Equal(false, SavedRoundEditor.PreservesCompletedResults([completedHeat], [completedClone]), "Matching ID cannot bypass completed lock");
try
{
    SavedRoundEditor.ReplaceScope(raceDay, [completedHeat, pending], [edited]);
    throw new Exception("Completed history removal unexpectedly succeeded");
}
catch (InvalidOperationException) { checks++; }
Equal(4, raceDay.Sessions.Count, "Failed save leaves all races intact");
SavedRoundEditor.ReplaceScope(raceDay, [completedHeat, pending], [completedHeat, edited]);
Equal(completedHeatJson, JsonSerializer.Serialize(completedHeat), "Completed result unchanged");
Equal(true, raceDay.Sessions.Contains(otherRound) && raceDay.Sessions.Contains(otherClass), "Other scopes untouched");
Equal(pending.Id, edited.Id, "Edited race identity retained");
Equal(EventSessionStatus.Loaded, edited.ProgressStatus, "Loaded race remains loaded");
Equal(lateDriver.Id, edited.Entrants[0].DriverId, "New lineup order saved");
Equal(2, edited.Entrants[1].CarNumber, "Original driver renumbered");
Equal("123456", raceDay.DriverAssignments.Single(a => a.DriverId == lateDriver.Id).TransponderId, "Late arrival registered for next round");
SavedRoundEditor.ReplaceScope(raceDay, [completedHeat, edited], [completedHeat, edited]);
Equal(2, raceDay.DriverAssignments.Count, "Repeated saves do not duplicate event entries");

var extraClass = new ClassDefinition { Name = "Reserved", MainRaceFormat = RaceFormat.Laps, MainTargetLaps = 45,
    MainRules = [new MainRuleDefinition { MaxRacers = 7 }] };
var q1Slot = new DashboardRoundChoice(SessionType.Qualifying, 1);
var q2Slot = new DashboardRoundChoice(SessionType.Qualifying, 2);
var alreadyScheduled = new ClassDefinition { Id = "class-b", Name = "Existing" };
Equal(extraClass.Id, SavedRoundEditor.AvailablePlaceholderClasses([alreadyScheduled, extraClass], raceDay.Sessions, q1Slot).Single().Id,
    "Only classes missing from the chosen round are offered");
Equal(2, SavedRoundEditor.AvailablePlaceholderClasses([alreadyScheduled, extraClass], raceDay.Sessions, q2Slot).Count,
    "A class in another round is still eligible");
var reserved = SavedRoundEditor.CreatePlaceholder(extraClass, q1Slot, raceDay.Sessions);
Equal(0, reserved.Entrants.Count, "Reserved class starts with zero racers");
Equal(false, raceDay.ClassIds.Contains(extraClass.Id), "Preparing a reserve spot does not check in the class before Save");
SavedRoundEditor.ReplaceScope(raceDay, [], [reserved]);
Equal(true, raceDay.ClassIds.Contains(extraClass.Id), "Saving an empty spot checks the configured class into the event");
Equal(2, raceDay.DriverAssignments.Count, "Saving an empty spot does not register drivers");
Equal(completedHeatJson, JsonSerializer.Serialize(completedHeat), "Reserving another class does not change completed results");
var rejectedDuplicateSlot = false;
try { SavedRoundEditor.CreatePlaceholder(extraClass, q1Slot, raceDay.Sessions); }
catch (InvalidOperationException) { rejectedDuplicateSlot = true; }
Equal(true, rejectedDuplicateSlot, "Cannot add the same class twice in the same round");
var mainSlot = SavedRoundEditor.CreatePlaceholder(extraClass, new(SessionType.Race, 2), raceDay.Sessions);
Equal((SessionType.Race, 2, 1, 0, 7, RaceFormat.Laps, 45),
    (mainSlot.SessionType, mainSlot.MainLeg, mainSlot.Heat, mainSlot.RacerCount, mainSlot.MainCapacity, mainSlot.RaceFormat, mainSlot.TargetLaps),
    "Reserved main respects the chosen leg and the class settings");

if (args.Contains("--isolated-database"))
{
    var db = new RaceControlDatabaseService();
    if (!db.DatabasePath.StartsWith("/tmp/imrc-callout-test-data/", StringComparison.Ordinal))
        throw new Exception("Refusing to use a non-isolated database.");
    var state = new AppSettings { Events = [raceDay], Drivers = [firstDriver, lateDriver] };
    await db.SaveApplicationStateAsync(state);
    var reopenedState = (await new RaceControlDatabaseService().LoadApplicationStateAsync())!;
    var reopenedEvent = reopenedState.Events.Single();
    var reopened = reopenedEvent.Sessions.Single(s => s.Id == pending.Id);
    Equal(0, reopenedEvent.Sessions.Single(s => s.Id == reserved.Id).Entrants.Count, "SQLite reopen retains an empty reserved race");
    Equal(2, reopened.Entrants.Count, "SQLite reopen keeps added driver");
    Equal(lateDriver.Id, reopened.Entrants[0].DriverId, "SQLite reopen keeps lineup order");
    Equal("123456", reopened.Entrants[0].TransponderId, "SQLite reopen keeps transponder");
    Equal(8, reopened.Entrants[0].SeedRank, "SQLite reopen keeps seed");
    Equal("Layt", reopenedState.Drivers.Single(d => d.Id == lateDriver.Id).PhoneticName, "New profile retained on restart");
    Equal(completedHeatJson, JsonSerializer.Serialize(reopenedEvent.Sessions.Single(s => s.Id == completedHeat.Id)), "Completed history survives restart");
    // Return after exiting, edit again, and save a second time.
    var secondEdit = JsonSerializer.Deserialize<EventSessionDefinition>(JsonSerializer.Serialize(reopened))!;
    secondEdit.Entrants.RemoveAt(0);
    secondEdit.Entrants[0].CarNumber = 1;
    SavedRoundEditor.ReplaceScope(reopenedEvent, [reopened], [secondEdit]);
    await db.SaveApplicationStateAsync(reopenedState);
    var twice = (await new RaceControlDatabaseService().LoadApplicationStateAsync())!.Events.Single();
    Equal(1, twice.Sessions.Single(s => s.Id == pending.Id).Entrants.Count, "Second edit survives second restart");
    Equal(firstDriver.Id, twice.Sessions.Single(s => s.Id == pending.Id).Entrants.Single().DriverId, "Correct remaining driver");
    Equal(2, twice.DriverAssignments.Count, "Race removal does not delete event registration");
    Equal(5, twice.Sessions.Count, "Repeated edit keeps the reserve spot without duplicating heats");
}
var transferSource = new List<SessionEntrant> { new() { DriverId="one",TransponderId="123" } };
var transferTarget = new List<SessionEntrant> { new() { DriverId="two",TransponderId="456" } };
HeatDriverTransfer.Validate(transferSource,transferTarget,2);
Equal(1,transferSource.Count,"Transfer validation leaves source intact");
foreach(var scenario in new[]{0,1,2})
{
    var destination = scenario==0 ? transferTarget : new List<SessionEntrant> {new() {DriverId=scenario==1?"one":"three",TransponderId=scenario==2?"123":"789"}};
    var blocked=false;
    try { HeatDriverTransfer.Validate(transferSource,destination,scenario==0?1:30); } catch(InvalidOperationException) {blocked=true;}
    Equal(true,blocked,"Reject full/duplicate driver/duplicate transponder destination");
    Equal(1,transferSource.Count,"Rejected transfer leaves source intact");
}
Equal(false,SavedRoundEditor.CanDelete(new() { ProgressStatus=EventSessionStatus.Completed }),"Completed race cannot be deleted");
Equal(false,SavedRoundEditor.CanDelete(new() { ProgressStatus=EventSessionStatus.Running }),"Running race cannot be deleted");
Equal(true,SavedRoundEditor.CanDelete(new() { ProgressStatus=EventSessionStatus.Planned }),"Restarted/unrun race can be removed");
var orderA=new EventSessionDefinition {Id="order-a",QueueOrder=1,Round=1,RaceNumber=1};
var orderB=new EventSessionDefinition {Id="order-b",QueueOrder=3,Round=1,RaceNumber=2};
var orderLocked=new EventSessionDefinition {QueueOrder=2,Round=1,ProgressStatus=EventSessionStatus.Completed};
var orderQ2=new EventSessionDefinition {QueueOrder=4,Round=2};
var orderM1=new EventSessionDefinition {SessionType=SessionType.Race,MainLeg=1,QueueOrder=5};
var orderM2=new EventSessionDefinition {SessionType=SessionType.Race,MainLeg=2,QueueOrder=6};
Equal(true,RaceLineupOrder.CanMove(orderA,orderB),"Race ordering within round");
Equal(false,RaceLineupOrder.CanMove(orderA,orderQ2),"Race ordering cannot cross qualifying round");
Equal(true,RaceLineupOrder.CanMove(orderM1,orderM2),"Unfinished mains can be reordered independently across main rounds");
Equal(false,RaceLineupOrder.CanMove(orderA,orderLocked),"Race ordering cannot move completed race");
orderA.LineupOrder=2;orderB.LineupOrder=1;
RaceLineupOrder.Apply(new[]{orderA,orderB,orderLocked,orderQ2,orderM1,orderM2});
Equal(3,orderA.QueueOrder,"First race moves down");Equal(1,orderB.QueueOrder,"Second race moves up");
Equal(2,orderLocked.QueueOrder,"Completed race slot unchanged");Equal(4,orderQ2.QueueOrder,"Other round unchanged");
Equal(3,orderA.RaceNumber,"Explicit move renumbers race by running order");
Equal(1,orderB.RaceNumber,"Moved-up race gets first number");
Equal(2,orderLocked.RaceNumber,"Previously unnumbered locked race gets its available number");
var savedOrder=JsonSerializer.Deserialize<EventSessionDefinition>(JsonSerializer.Serialize(orderA))!;
Equal(2,savedOrder.LineupOrder,"Manual lineup order persists");
checks += CombinedRaceChecks.Run();
checks += DriverInactivityChecks.Run();
checks += LiveTimeImportChecks.Run();
checks += TrackRecordsChecks.Run();
checks += LocalizationChecks.Run();
checks += LapFinishChecks.Run();
checks += EligibilityPrintChecks.Run();
checks += await SeriesChecks.Run(args.Contains("--isolated-database"));
checks += await RaceScheduleChecks.Run(args.Contains("--isolated-database"));
checks += DashboardWorkflowChecks.Run();
checks += await DecoderChecks.Run();
checks += await TrackmateChecks.Run();
checks += AmbRcStartupChecks.Run();
checks += NextRaceChecks.Run();
checks += await V140Checks.Run(args.Contains("--isolated-database"));
checks += await V141Checks.Run();
checks += await V143Checks.Run(args.Contains("--isolated-database"));
checks += await V142Checks.Run(args.Contains("--isolated-database"));
checks += await OnlineChecks.Run();
checks += await RecordsUploadChecks.Run();
checks += OnlinePaceChecks.Run();
checks += await OnlineDataChecks.Run();
checks += await PracticeArchiveChecks.Run();
checks += await DataProtectionChecks.Run();
checks += await RentalTransponderChecks.Run(args.Contains("--isolated-database"));
Console.WriteLine($"PASS: {checks} speech, race-engine, round editing, Series, report, decoder and persistence checks.");
