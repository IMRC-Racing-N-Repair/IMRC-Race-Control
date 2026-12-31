using IMRCRaceControl.Models;

namespace IMRCRaceControl.Services;

[Flags]
public enum LiveTimeRosterSelection
{
    None = 0,
    Drivers = 1,
    Classes = 2,
    ClassAssignments = 4,
    Transponders = 8,
    ClassSettings = 16,
    All = Drivers | Classes | ClassAssignments | Transponders
}

internal sealed record LiveTimeClassUpdate(ClassDefinition Class, LiveTimeClassValues Before, LiveTimeClassValues After);

internal sealed record LiveTimeClassValues(double Minimum, RaceFormat QualFormat, StartStyle QualStart, double QualMinutes,
    int QualLaps, int HeatCapacity, RaceFormat? MainFormat, StartStyle MainStart, double? MainMinutes,
    int? MainLaps, int MainCapacity, List<MainRuleDefinition> MainRules)
{
    internal static LiveTimeClassValues Capture(ClassDefinition c) => new(c.MinimumLapSeconds, c.RaceFormat,
        c.QualStartStyle, c.RaceMinutes, c.TargetLaps, c.MaxRacersPerHeat, c.MainRaceFormat, c.RaceStartStyle,
        c.MainRaceMinutes, c.MainTargetLaps, c.MaxRacersPerMain, c.MainRules);

    internal LiveTimeClassValues WithSource(LiveTimeClass source)
    {
        var t = source.Timing;
        var mainCapacity = Capacity(t?.MainCapacity) ?? MainCapacity;
        var rules = MainRules;
        // Keep custom per-main limits and advancement rules intact.
        if (mainCapacity != MainCapacity && rules is [{ Order: 1 } a] && a.MaxRacers == MainCapacity
            && a.BumpInsFromLower < mainCapacity)
        {
            var updated = a.Clone();
            updated.MaxRacers = mainCapacity;
            rules = [updated];
        }
        return this with
        {
            Minimum = MinimumLap(source.MinimumLapSeconds) ?? MinimumLap(t?.MinimumLap) ?? Minimum,
            QualFormat = Format(t?.QualFormat) ?? QualFormat,
            QualStart = Start(t?.QualStart) ?? QualStart,
            QualMinutes = Minutes(t?.QualSeconds) ?? QualMinutes,
            QualLaps = Laps(t?.QualLaps) ?? QualLaps,
            HeatCapacity = Capacity(t?.HeatCapacity) ?? HeatCapacity,
            MainFormat = Format(t?.MainFormat) ?? MainFormat,
            MainStart = Start(t?.MainStart) ?? MainStart,
            MainMinutes = Minutes(t?.MainSeconds) ?? MainMinutes,
            MainLaps = Laps(t?.MainLaps) ?? MainLaps,
            MainCapacity = mainCapacity,
            MainRules = rules
        };
    }

    internal void ApplyTo(ClassDefinition c)
    {
        c.MinimumLapSeconds=Minimum; c.RaceFormat=QualFormat; c.QualStartStyle=QualStart;
        c.RaceMinutes=QualMinutes; c.TargetLaps=QualLaps; c.MaxRacersPerHeat=HeatCapacity;
        c.MainRaceFormat=MainFormat; c.RaceStartStyle=MainStart; c.MainRaceMinutes=MainMinutes;
        c.MainTargetLaps=MainLaps; c.MaxRacersPerMain=MainCapacity; c.MainRules=MainRules;
    }

    private static double? MinimumLap(double? value) => value is >= 0 and <= 3600 ? value : null;
    private static int? Capacity(int? value) => value is >= 1 and <= 30 ? value : null;
    private static int? Laps(int? value) => value is >= 1 and <= 10000 ? value : null;
    private static double? Minutes(int? seconds) => seconds is >= 1 and <= 86400 ? seconds / 60.0 : null;
    private static RaceFormat? Format(int? id) => id switch { 1 => RaceFormat.Timed, 2 => RaceFormat.Laps, _ => null };
    private static StartStyle? Start(int? id) => id switch { 1 => StartStyle.IndividualCrossing, 2 => StartStyle.Tone, _ => null };
}

public sealed record LiveTimeTagFill(string AssignmentId, string Transponders);

public sealed class LiveTimeRosterPlan
{
    public List<DriverProfile> Drivers { get; } = [];
    public List<ClassDefinition> Classes { get; } = [];
    public List<DriverClassAssignment> Assignments { get; } = [];
    internal Dictionary<long,string> DriverIds { get; } = [];
    internal Dictionary<long,string> ClassIds { get; } = [];
    public List<LiveTimeTagFill> TagFills { get; } = [];
    internal List<LiveTimeDriverUpdate> DriverUpdates { get; } = [];
    internal List<LiveTimeClassUpdate> ClassUpdates { get; } = [];
    public List<string> Issues { get; } = [];
    public int MatchedDrivers { get; internal set; }
    public int MatchedClasses { get; internal set; }
    public int MatchedAssignments { get; internal set; }
    public int SkippedMissingAssignments { get; internal set; }
    public bool HasChanges => Drivers.Count + Classes.Count + Assignments.Count + TagFills.Count + ClassUpdates.Count + DriverUpdates.Count > 0;
}

public static class LiveTimeRosterMerge
{
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    public static int CountPersonalTransponders(LiveTimeRoster source)
    {
        var rentals = source.RentalNumbers.Select(NormalizeTag).ToHashSet(IgnoreCase);
        return source.Entries.SelectMany(entry => Tags(entry.Transponders))
            .Where(tag => !rentals.Contains(tag) && !source.SharedTransponderNumbers.Contains(tag))
            .Distinct(IgnoreCase)
            .Count();
    }

    public static LiveTimeRosterPlan Preview(LiveTimeRoster source, IReadOnlyList<DriverProfile> drivers,
        IReadOnlyList<ClassDefinition> classes, IReadOnlyList<DriverClassAssignment> assignments,
        IEnumerable<string>? rentalNumbers = null, LiveTimeRosterSelection selection = LiveTimeRosterSelection.All, bool resolveForHistory = false)
        => PreviewReviewed(source, drivers, classes, assignments, rentalNumbers, selection, resolveForHistory, null);

    internal static LiveTimeRosterPlan PreviewReviewed(LiveTimeRoster source, IReadOnlyList<DriverProfile> drivers,
        IReadOnlyList<ClassDefinition> classes, IReadOnlyList<DriverClassAssignment> assignments,
        IEnumerable<string>? rentalNumbers, LiveTimeRosterSelection selection, bool resolveForHistory, LiveTimeImportReview? review,
        CancellationToken cancellationToken = default, Action<string>? report = null)
    {
        var plan = new LiveTimeRosterPlan();
        if (selection == LiveTimeRosterSelection.None && !resolveForHistory) return plan;
        var includeDrivers = selection.HasFlag(LiveTimeRosterSelection.Drivers);
        var includeClasses = selection.HasFlag(LiveTimeRosterSelection.Classes);
        var includeAssignments = selection.HasFlag(LiveTimeRosterSelection.ClassAssignments);
        var includeTags = selection.HasFlag(LiveTimeRosterSelection.Transponders);
        var includeSettings = selection.HasFlag(LiveTimeRosterSelection.ClassSettings);
        var driverMap = new Dictionary<long,DriverProfile>();
        var classMap = new Dictionary<long,ClassDefinition>();
        var classNames = classes.ToLookup(c=>c.Name.Trim(),IgnoreCase);
        var sourceClassNames = source.Classes.ToLookup(c=>c.Name.Trim(),IgnoreCase);
        var sourceClassIds = source.Classes.ToLookup(c=>c.SourceId);
        var driverNames = drivers.ToLookup(d=>d.FullName.Trim(),IgnoreCase);
        var sourceDriverNames = source.Drivers.ToLookup(d=>FullName(d),IgnoreCase);
        var sourceDriverIds = source.Drivers.ToLookup(d=>d.SourceId);
        var driverTags = assignments.ToLookup(a=>a.DriverId,IgnoreCase);
        var sourceTags = source.Entries.ToLookup(e=>e.DriverId);
        var rentals = (rentalNumbers ?? []).Concat(source.RentalNumbers).Select(NormalizeTag).ToHashSet(IgnoreCase);

        var classIndex = new MatchIndex<ClassDefinition>(c => c.Id, c => c.Name, classes);
        var driverIndex = new MatchIndex<DriverProfile>(d => d.Id, d => d.FullName, drivers,
            d => driverTags[d.Id].SelectMany(a => Tags(a.TransponderId)));
        var classProcessed = 0;
        foreach (var item in source.Classes.Where(_ => includeClasses || includeAssignments || includeTags || includeSettings || resolveForHistory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (classProcessed++ % 32 == 0) report?.Invoke($"Checking class {classProcessed:N0} of {source.Classes.Count:N0}…");
            var name = item.Name.Trim();
            if (name.Length == 0 || item.SourceId == Guid.Empty || sourceClassIds[item.SourceId].Count()!=1)
            { plan.Issues.Add("Skipped a class with a missing name or missing/duplicate source ID."); continue; }
            var id = "livetime-class-"+item.SourceId.ToString("N");
            var direct = review is null ? classIndex.Direct(id) : null;
            var named = classNames[name].ToList();
            if (review is null && direct is null && (named.Count>1 || sourceClassNames[name].Count()>1))
            { plan.Issues.Add($"Skipped ambiguous class: {name}."); continue; }
            ClassDefinition? match;
            bool discard = false, copy = false;
            if (review is null)
                match = direct ?? named.SingleOrDefault();
            else
            {
                var candidates = classIndex.Find(review.LinkedId(id), name);
                match = candidates.Count == 1 ? candidates[0] : null;
                if (candidates.Count > 0 && (includeClasses || includeSettings))
                {
                    var decision = review.Resolve(id, "Class", name, "Merge keeps the existing class and applies LiveTime settings only if Class settings is selected.",
                        candidates.Select(c => new LiveTimeMatch(c.Id,c.Name)).ToList(), includeClasses);
                    discard = decision.Action == LiveTimeConflictAction.Discard;
                    copy = decision.Action == LiveTimeConflictAction.Copy;
                    if (decision.Action == LiveTimeConflictAction.Merge)
                    {
                        match = candidates.Single(c => c.Id == decision.TargetId);
                        review.Remember(id,match.Id);
                    }
                    if (copy)
                    {
                        match = null;
                        id = LiveTimeImportReview.CopyId(id,classIndex.Items.Select(c => c.Id));
                        name = LiveTimeImportReview.CopyName(name,classIndex.Items.Select(c => c.Name));
                    }
                }
                else if (candidates.Count > 0) discard = true;
            }
            if (match is null)
            {
                if (!includeClasses || discard) continue;
                match = new ClassDefinition {Id=id,Name=name,PrintColor=PrintColor(item.Color)};
                if(item.MinimumLapSeconds is >=0 and <=3600)
                    match.MinimumLapSeconds=item.MinimumLapSeconds.Value;
                if (includeSettings)
                    LiveTimeClassValues.Capture(match).WithSource(item).ApplyTo(match);
                plan.Classes.Add(match);
                if (review is not null) classIndex.Add(match);
            }
            else
            {
                plan.MatchedClasses++;
                if (includeSettings && !discard)
                {
                    var prior = plan.ClassUpdates.FirstOrDefault(c => c.Class == match);
                    var before = prior?.Before ?? LiveTimeClassValues.Capture(match);
                    var after = (prior?.After ?? before).WithSource(item);
                    if (prior is not null) plan.ClassUpdates.Remove(prior);
                    if (after != before) plan.ClassUpdates.Add(new(match, before, after));
                }
            }
            classMap.Add(item.LocalId,match);
            plan.ClassIds[item.LocalId] = match.Id;
        }

        var driverProcessed = 0;
        foreach (var item in source.Drivers.Where(_ => includeDrivers || includeAssignments || includeTags || resolveForHistory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (driverProcessed++ % 64 == 0) report?.Invoke($"Checking driver {driverProcessed:N0} of {source.Drivers.Count:N0}…");
            var name = FullName(item);
            if (name.Length == 0 || item.SourceId == Guid.Empty || sourceDriverIds[item.SourceId].Count()!=1)
            { plan.Issues.Add("Skipped a driver with a missing name or missing/duplicate source ID."); continue; }
            var id="livetime-driver-"+item.SourceId.ToString("N");
            var match=review is null ? driverIndex.Direct(id) : null;
            var named=driverNames[name].ToList();
            var tags=sourceTags[item.LocalId].SelectMany(t=>Tags(t.Transponders))
                .Where(t=>!rentals.Contains(t) && !source.SharedTransponderNumbers.Contains(t)).ToHashSet(IgnoreCase);
            bool discard = false;
            if (review is null && match is null && named.Count>0)
            {
                var confirmed=named.Where(d=>driverTags[d.Id].SelectMany(a=>Tags(a.TransponderId)).Any(tags.Contains)).ToList();
                if(confirmed.Count!=1 || sourceDriverNames[name].Count()!=1)
                { plan.Issues.Add($"Skipped {name}: same name already exists and no unique transponder match."); continue; }
                match=confirmed[0];
            }
            else if (review is not null)
            {
                var candidates = driverIndex.Find(review.LinkedId(id), name, tags);
                match = candidates.Count == 1 ? candidates[0] : null;
                if (candidates.Count > 0 && includeDrivers)
                {
                    var decision = review.Resolve(id, "Driver", name, "Matched by source identity, name, or personal transponder. Merge fills blank nickname and pronunciation fields.",
                        candidates.Select(d => new LiveTimeMatch(d.Id,d.FullName +
                            (string.IsNullOrWhiteSpace(d.Nickname) ? "" : $" • {d.Nickname}") + $" • ID {d.Id[^Math.Min(d.Id.Length,8)..]}")).ToList(), true);
                    discard = decision.Action == LiveTimeConflictAction.Discard;
                    if (decision.Action == LiveTimeConflictAction.Merge)
                    {
                        match = candidates.Single(d => d.Id == decision.TargetId);
                        review.Remember(id,match.Id);
                        var prior = plan.DriverUpdates.FirstOrDefault(d => d.Driver == match);
                        var saved = prior ?? LiveTimeDriverUpdate.Snapshot(match);
                        var merged = saved with { Nickname = string.IsNullOrWhiteSpace(saved.Nickname) ? item.Nickname : saved.Nickname,
                            PhoneticName = string.IsNullOrWhiteSpace(saved.PhoneticName) ? item.PhoneticName : saved.PhoneticName };
                        if (prior is not null) plan.DriverUpdates.Remove(prior);
                        if (merged != LiveTimeDriverUpdate.Snapshot(match)) plan.DriverUpdates.Add(merged);
                    }
                    else if (decision.Action == LiveTimeConflictAction.Copy)
                    {
                        match = null;
                        id = LiveTimeImportReview.CopyId(id,driverIndex.Items.Select(d => d.Id));
                    }
                }
                else if (candidates.Count > 0) discard = true;
            }
            if (match is null)
            {
                if (!includeDrivers || discard) continue;
                match=new DriverProfile {Id=id,FirstName=item.FirstName,LastName=item.LastName,Nickname=item.Nickname,PhoneticName=item.PhoneticName};
                match.SyncLegacyName();
                plan.Drivers.Add(match);
                if (review is not null) driverIndex.Add(match);
            }
            else plan.MatchedDrivers++;
            driverMap.Add(item.LocalId,match);
            plan.DriverIds[item.LocalId] = match.Id;
        }

        if (!includeAssignments && !includeTags) return plan;

        var existing = assignments.GroupBy(a=>(a.DriverId,a.ClassId))
            .ToDictionary(g=>g.Key,g=>g.First());
        var tagOwners = new Dictionary<string,HashSet<string>>(IgnoreCase);
        void RegisterTags(DriverClassAssignment assignment)
        {
            foreach(var tag in Tags(assignment.TransponderId))
            {
                if(!tagOwners.TryGetValue(tag,out var owners))tagOwners[tag]=owners=new(IgnoreCase);
                owners.Add(assignment.DriverId);
            }
        }
        foreach(var assignment in assignments)RegisterTags(assignment);
        var sharedSourceTags = SharedTags(source);
        var assignmentProcessed = 0;
        foreach (var entry in source.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (assignmentProcessed++ % 128 == 0) report?.Invoke($"Checking assignment {assignmentProcessed:N0} of {source.Entries.Count:N0}…");
            if (!driverMap.TryGetValue(entry.DriverId,out var driver) || !classMap.TryGetValue(entry.ClassId,out var cls))
            {
                plan.SkippedMissingAssignments++;
                continue;
            }
            var pair=(driver.Id,cls.Id);
            var tags = includeTags ? Tags(entry.Transponders).Distinct(IgnoreCase).ToList() : [];
            var hasAssignment = existing.TryGetValue(pair, out var current);
            if (!hasAssignment && !includeAssignments)
            {
                if (tags.Count > 0) plan.SkippedMissingAssignments++;
                continue;
            }

            var existingTags = current is null ? new HashSet<string>(IgnoreCase) : Tags(current.TransponderId).ToHashSet(IgnoreCase);
            if (current is not null && review is not null)
            {
                if (tags.All(existingTags.Contains)) { plan.MatchedAssignments++; continue; }
                var choice = review.Resolve($"assignment-{entry.DriverId}-{entry.ClassId}", "Class assignment", $"{driver.FullName} • {cls.Name}",
                    $"Saved transponders: {(string.IsNullOrWhiteSpace(current.TransponderId) ? "none" : current.TransponderId)}. Incoming: {string.Join("; ",tags)}. Merge adds only available numbers. Each driver can have one assignment per class.",
                    [new(current.Id,$"{driver.FullName} • {cls.Name}")],false);
                if (choice.Action != LiveTimeConflictAction.Merge) continue;
            }
            else if (current is not null)
            {
                if (tags.All(existingTags.Contains))
                {
                    plan.MatchedAssignments++;
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(current.TransponderId))
                {
                    plan.Issues.Add($"Kept existing transponders for {driver.FullName} in {cls.Name}.");
                    continue;
                }
            }

            var usable=new List<string>();
            foreach(var tag in tags)
            {
                if (existingTags.Contains(tag)) continue;
                if(rentals.Contains(tag) || sharedSourceTags.Contains(tag) ||
                    tagOwners.TryGetValue(tag,out var owners) && owners.Any(owner=>!IgnoreCase.Equals(owner,driver.Id)))
                { plan.Issues.Add($"Skipped shared or rental transponder {tag} for {driver.FullName} in {cls.Name}."); continue; }
                usable.Add(tag);
            }
            var transponders = string.Join(";", usable);
            if (current is not null)
            {
                if (usable.Count == 0) continue;
                var previous = plan.TagFills.FirstOrDefault(x => x.AssignmentId == current.Id);
                var combined = string.Join(";", Tags(previous?.Transponders ?? current.TransponderId).Concat(usable).Distinct(IgnoreCase));
                if (previous is not null) plan.TagFills.Remove(previous);
                plan.TagFills.Add(new(current.Id, combined));
                RegisterTags(new DriverClassAssignment { DriverId = driver.Id, TransponderId = combined });
                continue;
            }
            var addition = new DriverClassAssignment {DriverId=driver.Id,ClassId=cls.Id,TransponderId=transponders};
            existing.Add(pair,addition);
            RegisterTags(addition);
            plan.Assignments.Add(addition);
        }
        return plan;
    }

    // Preserve the previous candidate order and exact-ID priority without scanning
    // the growing roster and re-normalizing every saved transponder for every item.
    private sealed class MatchIndex<T> where T : class
    {
        private readonly Func<T,string> _id;
        private readonly Func<T,string> _name;
        private readonly Func<T,IEnumerable<string>>? _tags;
        private readonly Dictionary<string,T> _ids = new(IgnoreCase);
        private readonly Dictionary<string,List<int>> _names = new(IgnoreCase);
        private readonly Dictionary<string,List<int>> _byTag = new(IgnoreCase);
        public List<T> Items { get; } = [];

        public MatchIndex(Func<T,string> id, Func<T,string> name, IEnumerable<T> items, Func<T,IEnumerable<string>>? tags = null)
        {
            _id = id; _name = name; _tags = tags;
            foreach (var item in items) Add(item);
        }

        public void Add(T item)
        {
            var index = Items.Count;
            Items.Add(item);
            _ids.TryAdd(_id(item), item);
            AddKey(_names, LiveTimeImportReview.NameKey(_name(item)), index);
            if (_tags is not null)
                foreach (var tag in _tags(item).Distinct(IgnoreCase)) AddKey(_byTag, tag, index);
        }

        private static void AddKey(Dictionary<string,List<int>> map, string key, int index)
        {
            if (!map.TryGetValue(key, out var matches)) map[key] = matches = [];
            matches.Add(index);
        }

        public T? Direct(string id) => _ids.GetValueOrDefault(id);

        public List<T> Find(string id, string name, IEnumerable<string>? tags = null)
        {
            if (Direct(id) is { } direct) return [direct];
            var matches = new HashSet<int>();
            if (_names.TryGetValue(LiveTimeImportReview.NameKey(name), out var named)) matches.UnionWith(named);
            if (tags is not null)
                foreach (var tag in tags)
                    if (_byTag.TryGetValue(tag, out var tagged)) matches.UnionWith(tagged);
            return matches.Order().Select(i => Items[i]).ToList();
        }
    }

    internal static IReadOnlySet<string> SharedTags(LiveTimeRoster source) => source.SharedTransponderNumbers
        .Concat(source.Entries.SelectMany(e => Tags(e.Transponders).Select(tag => (Tag: tag, e.DriverId)))
            .GroupBy(x => x.Tag, IgnoreCase).Where(g => g.Select(x => x.DriverId).Distinct().Skip(1).Any()).Select(g => g.Key))
        .ToHashSet(IgnoreCase);

    private static string FullName(LiveTimeDriver d) => $"{d.FirstName} {d.LastName}".Trim();

    private static IEnumerable<string> Tags(string value) => value.Split([';',',',' '],StringSplitOptions.RemoveEmptyEntries)
        .Select(NormalizeTag).Where(t=>t.Length>0);
    private static string NormalizeTag(string value) => value.Trim().TrimStart('0');

    private static string PrintColor(string value)
    {
        // LiveTime may include the alpha byte; Race Control uses an opaque palette.
        var color=value.TrimStart('#');
        if(color.Length==8)color=color[2..];
        if(color.Length!=6 || !int.TryParse(color,System.Globalization.NumberStyles.HexNumber,null,out var rgb))
            return ClassPrintColors.Choices[0].Hex;
        static int Distance(int a,int b)
        {
            var r=(a>>16)-(b>>16);var g=((a>>8)&255)-((b>>8)&255);var bl=(a&255)-(b&255);
            return r*r+g*g+bl*bl;
        }
        return ClassPrintColors.Choices.MinBy(c=>Distance(rgb,Convert.ToInt32(c.Hex[1..],16)))!.Hex;
    }
}
