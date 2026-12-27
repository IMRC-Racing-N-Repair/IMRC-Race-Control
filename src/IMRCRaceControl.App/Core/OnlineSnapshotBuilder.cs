using System.Text.Json;
using System.Text.Json.Serialization;
using IMRCRaceControl.Models;
namespace IMRCRaceControl.Core;
public sealed record OnlineDocument(string Kind, string Id, JsonElement Value, bool Heartbeat = false);
public sealed record OnlineCapture(string? CurrentEventId, List<OnlineDocument> Documents, int ExcludedEvents, int ExcludedSeries)
{
    public JsonElement? Practice { get; init; }
    public JsonElement? Video { get; init; }
}
public static class OnlineSnapshotBuilder
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // Keep unknown/inapplicable optional race fields absent rather than sending null or invented values.
    private static readonly JsonSerializerOptions EventJson = new(Json) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public static string PracticeDate(TrackProfile track, DateTimeOffset start)
    {
        // Group by the venue's calendar, never by the server's UTC date.
        var zone=TimeZoneInfo.FindSystemTimeZoneById(track.TimeZoneId);
        return TimeZoneInfo.ConvertTime(start,zone).ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
    }
    public static JsonElement CapturePracticeArchive(PracticeHistoryRow row, IReadOnlyList<PracticeHistoryLapRow> laps)
    {
        return JsonSerializer.SerializeToElement(new {
            id=row.StintId, date=row.PracticeDate, name=row.DriverName,
            classId=row.ClassId, className=row.ClassName, classColor=row.ClassColor, transponderId=row.TransponderId, startedAt=row.StartedAt.ToUniversalTime().ToString("O"),
            endedAt=row.EndedAt.ToUniversalTime().ToString("O"),
            laps=row.LapCount, best=row.BestLapSeconds, average=row.AverageLapSeconds,
            lapTimes=laps.OrderBy(l=>l.LapNumber).Select(l=>l.LapTimeSeconds).ToArray()
        },Json);
    }
    public static JsonElement CapturePractice(bool active, IEnumerable<PracticeCardViewModel> cards, DateTimeOffset now)
    {
        var rows = active ? cards.Where(c => !c.IsSaving && now-c.LastCrossingAt <= c.InactivityTimeout).Take(100).Select(c => new {
            id=c.StintId, name=c.DriverName, classId=c.ClassId, className=c.ClassName ?? "Unknown", classColor=c.ClassColor, transponderId=c.TransponderId, laps=c.LapCount, lastLap=c.LastLapDisplay, best=c.BestLapDisplay,
            average=c.AverageLapDisplay, lastCrossingAt=c.LastCrossingAt.ToUniversalTime().ToString("O"),
            lapTimes=c.Laps.TakeLast(1000).Select(l=>l.LapTime.TotalSeconds).ToArray(),
            stats=c.VisibleStats.Select(s=>new {label=s.Label,value=s.Value}).ToArray()
        }).ToArray() : [];
        return JsonSerializer.SerializeToElement(new { id="current",active,drivers=rows }, Json);
    }
    // Race numbers are labels reused in successive rounds. QueueOrder is the
    // operator's actual running order (including manually reordered heats).
    private static IEnumerable<EventSessionDefinition> ScheduledSessions(RaceDayEventDefinition ev)
    {
        var sessions = ev.Sessions.Where(s => s.SessionType != SessionType.Practice).ToList();
        return sessions.All(s => s.QueueOrder > 0) && sessions.Select(s => s.QueueOrder).Distinct().Count() == sessions.Count
            ? sessions.OrderBy(s => s.QueueOrder)
            : sessions.OrderBy(s => s.ScheduleStageOrder).ThenBy(s => s.ScheduleRoundOrder)
                .ThenBy(s => s.RaceNumber).ThenBy(s => s.QueueOrder);
    }

    // Lightweight change detection when an operator saves the event. Historic
    // results are still refreshed on the ordinary snapshot cadence. Exclude
    // lap timing and private driver IDs; no additional HTTP request is needed.
    public static string LineupSignature(TrackProfile track, IEnumerable<RaceDayEventDefinition> events, string? currentEventId)
    {
        var schedules = events.Where(e => e.Track?.Id == track.Id && (e.Id == currentEventId || e.Status != EventStatus.Completed))
            .OrderBy(e => e.Id, StringComparer.Ordinal)
            .Select(e => new { e.Id, e.Name, e.EventDate, e.Status,
                races = ScheduledSessions(e).Select(s => new { s.Id, s.RaceNumber, s.RoundLabel, s.ClassId, s.ClassName,
                    s.Heat, s.MainLeg, s.RaceFormat, s.RaceMinutesOverride, s.TargetLaps, s.ProgressStatus,
                    s.CombinedRaceId, s.CombinedRaceOrder,
                    drivers = s.Entrants.OrderBy(d => d.CarNumber).Select(d => new { d.CarNumber, d.DisplayName, d.TransponderId })
                }) });
        return JsonSerializer.Serialize(new { trackId = track.Id, currentEventId, schedules }, EventJson);
    }

    public static OnlineCapture Capture(TrackProfile track, IEnumerable<RaceDayEventDefinition> allEvents,
        IEnumerable<RaceSeriesDefinition> allSeries, IEnumerable<DriverProfile> drivers, IEnumerable<ClassDefinition> classes,
        string? currentEventId, string? loadedSessionId, RaceState state, IEnumerable<StandingRow> liveRows,
        IEnumerable<LapRecord> liveLaps, bool showLive, bool completedOnly = false, RaceTimingSettings? liveSettings = null)
    {
        var all = allEvents.ToList();
        var events = all.Where(e => e.Track?.Id == track.Id).ToList();
        var current = events.FirstOrDefault(e => e.Id == currentEventId);
        var rows = liveRows.ToList(); var laps = liveLaps.ToList();
        var documents = new List<OnlineDocument>();
        var driverById = drivers.GroupBy(d => d.Id).ToDictionary(g => g.Key, g => g.First());
        var classById = classes.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var ev in events)
        {
            var schedule = ScheduledSessions(ev).Select((session, index) => (session, order: index + 1)).ToArray();
            var hasPendingLineups = completedOnly && schedule.Any(x => x.session.ProgressStatus != EventSessionStatus.Completed);
            var races = schedule.Where(x => !completedOnly || x.session.ProgressStatus == EventSessionStatus.Completed)
                .Select(x => {
                    var s = x.session;
                    var combined=CombinedRaces.Run(ev.Sessions,s);
                    int? RuntimeCar(int car) => combined.IsCombinedRace ? combined.Entrants.FirstOrDefault(e=>e.SourceSessionId==s.Id && e.SourceCarNumber==car)?.CarNumber : car;
                    var engine = !completedOnly && showLive && ev.Id == currentEventId && combined.Id == loadedSessionId &&
                        state is RaceState.Armed or RaceState.Running or RaceState.TimeExpired or RaceState.Complete;
                    var completed = s.ProgressStatus == EventSessionStatus.Completed || engine && state == RaceState.Complete;
                    var status = s.ProgressStatus == EventSessionStatus.Skipped ? "skipped" : completed ? "completed" : engine ? "live" : "planned";
                    // Use the actual engine settings for a running/just-finished combined run,
                    // including live format changes. Saved completions retain their own settings.
                    var configuredSession = completed && !engine ? s : combined;
                    var cls = classes.FirstOrDefault(c => c.Id == configuredSession.ClassId);
                    var settings = engine && liveSettings.HasValue
                        ? liveSettings.Value : RaceTimingSettings.ForSession(configuredSession, cls);
                    var timing = engine ? rows : s.Results;
                    var lapData = engine ? laps : s.Laps;
                    var ordered = status is "completed" or "live"
                        ? s.Entrants.OrderBy(e => timing.FirstOrDefault(r => r.CarNumber == (engine ? RuntimeCar(e.CarNumber) : e.CarNumber))?.Position ?? int.MaxValue)
                        : s.Entrants.OrderBy(e => e.CarNumber);
                    return new {
                        id = s.Id, scheduleOrder = hasPendingLineups ? (int?)x.order : null, number = s.RaceNumber, round = s.RoundLabel, classId = s.ClassId, className = s.ClassName,
                        combinedRaceId=s.CombinedRaceId, combinedRaceName=combined.IsCombinedRace ? combined.Name : "", classColor=classes.FirstOrDefault(c=>c.Id==s.ClassId)?.PrintColor ?? "#808080",
                        heat = s.SessionType == SessionType.Race ? s.HeatMainDisplay + "-Main" : "Heat " + s.Heat,
                        status, raceFormat = settings.FormatName, durationSeconds = settings.DurationSeconds, targetLaps = settings.LapTarget,
                        drivers = ordered.Select(e => {
                            var timingCar = engine ? RuntimeCar(e.CarNumber) : e.CarNumber;
                            var hasTiming = status is "completed" or "live";
                            var row = hasTiming ? timing.FirstOrDefault(r => r.CarNumber == timingCar) : null;
                            var driverLaps = row is null ? Array.Empty<LapRecord>() : lapData.Where(l => l.CarNumber == timingCar)
                                .OrderBy(l => l.LapNumber).ToArray();
                            return new { name = e.DisplayName, carNumber = e.CarNumber,
                                transponderId = string.IsNullOrWhiteSpace(e.TransponderId) ? null : e.TransponderId.Trim(),
                                position = row?.Position ?? e.CarNumber,
                                laps = row?.Laps ?? 0, time = row?.TotalTime ?? "—", best = row?.BestLap ?? "—",
                                lastLap = row?.LastLap ?? "—", gap = row?.GapToLeader ?? "—", finished = row?.IsFinished ?? false,
                                pace = hasTiming ? (row is not null && row.Laps == driverLaps.Length
                                    ? RaceEngine.CalculatePace(driverLaps, settings) : "—") : null,
                                lapTimes = driverLaps.Select(l => l.LapTime.TotalSeconds).ToArray() };
                        }).ToArray()
                    };
                }).ToArray();
            // Results-only still publishes upcoming line-ups, but only as a
            // compact schedule. Do not duplicate completed race rosters or send
            // live standings, lap times, transponder IDs or timing heartbeats.
            var scheduledLineups = hasPendingLineups ? schedule.Where(x => x.session.ProgressStatus != EventSessionStatus.Completed)
                .Select(x => {
                    var s = x.session;
                    var configured = CombinedRaces.Run(ev.Sessions, s);
                    var timing = RaceTimingSettings.ForSession(configured, classById.GetValueOrDefault(configured.ClassId));
                    return new { id = s.Id, scheduleOrder = x.order, number = s.RaceNumber, round = s.RoundLabel,
                        classId = s.ClassId, className = s.ClassName,
                        heat = s.SessionType == SessionType.Race ? s.HeatMainDisplay + "-Main" : "Heat " + s.Heat,
                        status = s.ProgressStatus == EventSessionStatus.Skipped ? "skipped" : "planned",
                        raceFormat = timing.FormatName, durationSeconds = timing.DurationSeconds, targetLaps = timing.LapTarget,
                        drivers = s.Entrants.OrderBy(e => e.CarNumber).Select(e => new { name = e.DisplayName, carNumber = e.CarNumber }).ToArray()
                    };
                }).ToArray() : null;
            // Registration is independent of generated heats. Do not substitute a driver's
            // current profile TX for the registration saved with this event.
            var savedEntrants = ev.Sessions.Where(s => s.SessionType != SessionType.Practice)
                .SelectMany(s => s.Entrants).ToLookup(e => e.DriverId);
            var entries = ev.DriverAssignments.GroupBy(a => (a.DriverId, a.ClassId)).Select(g => g.First())
                .Select(a => new {
                    name = driverById.GetValueOrDefault(a.DriverId)?.DisplayName
                        ?? savedEntrants[a.DriverId].FirstOrDefault()?.DisplayName ?? "",
                    classId = a.ClassId,
                    className = classById.GetValueOrDefault(a.ClassId)?.Name
                        ?? ev.Sessions.FirstOrDefault(s => s.ClassId == a.ClassId)?.ClassName ?? "Unknown class",
                    transponderId = string.IsNullOrWhiteSpace(a.TransponderId) ? null : a.TransponderId.Trim()
                }).Where(e => !string.IsNullOrWhiteSpace(e.name) && !string.IsNullOrWhiteSpace(e.classId))
                .OrderBy(e => e.className, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.name, StringComparer.OrdinalIgnoreCase).ToArray();
            // Old imported completed events may lack a registration roster; leave it unknown
            // instead of replacing actual registration data with an inferred empty list.
            var registration = ev.Status == EventStatus.Completed && ev.DriverAssignments.Count == 0
                && ev.Sessions.Any(s => s.SessionType != SessionType.Practice && s.Entrants.Count > 0)
                ? null : entries;
            var value = JsonSerializer.SerializeToElement(new { id = ev.Id, name = ev.Name,
                date = ev.EventDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                status = ev.Status == EventStatus.Completed ? "completed" : ev.Id == currentEventId ? "active" : "upcoming", entries = registration, races, scheduledLineups }, EventJson);
            documents.Add(new("event", ev.Id, value, !completedOnly && ev.Id == currentEventId));
        }
        var excludedSeries = 0;
        foreach (var series in allSeries)
        {
            var selected = SeriesScoring.SelectedEvents(series, all);
            if (!selected.Any(e => e.Track?.Id == track.Id)) continue;
            // Never silently recompute a multi-track championship from only part of its events.
            if (selected.Any(e => e.Track?.Id != track.Id)) { excludedSeries++; continue; }
            foreach (var classId in selected.SelectMany(e => e.ClassIds.Concat(e.Sessions.Select(s => s.ClassId)).Concat(e.DriverAssignments.Select(d => d.ClassId))).Distinct())
            {
                var standings = SeriesScoring.Calculate(series, selected, classId, drivers);
                var id = series.Id + ":" + classId;
                var className = classes.FirstOrDefault(c => c.Id == classId)?.Name ?? selected.SelectMany(e => e.Sessions).FirstOrDefault(s => s.ClassId == classId)?.ClassName ?? classId;
                var value = JsonSerializer.SerializeToElement(new { id, name = series.Name, classId, className,
                    bestOf = series.BestEventCount > 0 ? series.BestEventCount : Math.Max(1, selected.Count),
                    weeks = selected.Select(e => e.EventDate.ToString("MM/dd/yyyy") + " " + e.Name).ToArray(), eventIds = selected.Select(e => e.Id).ToArray(), authoritative = true,
                    drivers = standings.Select(r => new { name = r.DriverName, position = r.Position, total = r.Points, manualPoints = r.ManualPoints,
                        points = r.Weeks.Select(w => w.Pending || !w.Attended && w.Adjustment == 0 ? (decimal?)null : w.Total).ToArray(),
                        counted = r.Weeks.Select((w,i) => (w,i)).Where(x => x.w.Counted).Select(x => x.i).ToArray(),
                        notes = r.Weeks.Select(w => w.Notes).ToArray() }).ToArray() }, Json);
                documents.Add(new("series", id, value));
            }
        }
        return new(current?.Id, documents, all.Count - events.Count, excludedSeries);
    }
}

// Only canonical public playback links leave the computer. Strip share parameters.
public static class PublicStreamLink
{
    public static PublicStreamSettings Restore(PublicStreamSettings? saved)
    {
        if (saved == null) return new() { Platform = "none", Animation = true };
        if (!string.IsNullOrEmpty(saved.Platform)) return saved with { };
        var legacy = saved with { Platform = "none" };
        try
        {
            var (provider,url) = Parse(saved.Current);
            switch (provider)
            {
                case "facebook": legacy.FacebookVideo = url; break;
                case "youtube" when url.Contains("/channel/"): legacy.YouTubeChannel = url; break;
                case "youtube": legacy.YouTubeVideo = url; break;
                case "twitch": legacy.TwitchChannel = url; break;
                case "none" when !string.IsNullOrWhiteSpace(saved.Page): provider = "facebook"; break;
            }
            if (!saved.Animation) legacy.Platform = provider;
        }
        catch (ArgumentException) { legacy.Current = ""; }
        return legacy;
    }

    public static string Field(string platform, string raw, bool channel = false)
    {
        raw = raw.Trim();
        if (raw.Length == 0) return "";
        if (channel && platform == "youtube" && System.Text.RegularExpressions.Regex.IsMatch(raw, @"^UC[A-Za-z0-9_-]{22}$"))
            raw = "https://www.youtube.com/channel/" + raw;
        var parsed = Parse(raw, platform == "facebook" && channel);
        if (parsed.Provider != platform || platform == "youtube" && parsed.Url.Contains("/channel/") != channel)
            throw new ArgumentException("The link does not match this platform or field.");
        return parsed.Url;
    }

    public static PublicStreamSettings Select(PublicStreamSettings saved, string platform, string permanent, string video)
    {
        var next = saved with { Platform = platform, Animation = platform == "none", Current = "" };
        switch (platform)
        {
            case "none": break;
            case "facebook":
                next.Page = Field(platform, permanent, true);
                next.Current = next.FacebookVideo = Field(platform, video);
                if (next.Page == "" && next.Current == "") throw new ArgumentException("Enter a Facebook Page or public video link, or choose Animation only.");
                break;
            case "youtube":
                next.YouTubeChannel = Field(platform, permanent, true);
                next.YouTubeVideo = Field(platform, video);
                next.Current = next.YouTubeVideo.Length > 0 ? next.YouTubeVideo : next.YouTubeChannel;
                if (next.Current == "") throw new ArgumentException("Enter a YouTube channel ID or video link.");
                break;
            case "twitch":
                next.Current = next.TwitchChannel = Field(platform, permanent, true);
                if (next.Current == "") throw new ArgumentException("Enter your Twitch channel URL.");
                break;
            default: throw new ArgumentException("Select a streaming platform.");
        }
        return next;
    }

    public static (string Provider, string Url) Parse(string input, bool pageOnly = false)
    {
        var raw = input.Trim();
        if (raw.Length == 0) return ("none", "");
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0 || raw.Length > 2048)
            throw new ArgumentException("Use a public HTTPS link. Never paste a stream key or ingest address.");
        var path = uri.AbsolutePath.Trim('/');
        var args = System.Web.HttpUtility.ParseQueryString(uri.Query);
        static bool Match(string s, string pattern) => System.Text.RegularExpressions.Regex.IsMatch(s, @"\A" + pattern + @"\z");
        if (uri.Host is "facebook.com" or "www.facebook.com" or "m.facebook.com")
        {
            if (pageOnly)
            {
                if (path == "profile.php" && args["id"] is string pageId && Match(pageId, @"[0-9]{5,30}"))
                    return ("facebook", "https://www.facebook.com/profile.php?id=" + pageId);
                var page = path.Split('/')[0];
                if ((path == page || path == page+"/live" || path == page+"/videos") &&
                    Match(page,@"[A-Za-z0-9.]{2,100}") &&
                    !"watch live video.php profile.php login share reel reels groups events marketplace help settings plugins pages gaming home.php index.php l.php checkpoint policies recover register signup".Split(' ').Contains(page,StringComparer.OrdinalIgnoreCase))
                    return ("facebook","https://www.facebook.com/"+page);
            }
            else
            {
                var id = path is "watch" or "live" or "video.php" ? args["v"] :
                    Match(path,@"(?:[A-Za-z0-9.]+/)?videos/[0-9]{5,30}") ? path.Split('/')[^1] : null;
                if (id != null && Match(id,@"[0-9]{5,30}"))
                    return ("facebook","https://www.facebook.com/watch/?v="+id);
            }
        }
        if (pageOnly) throw new ArgumentException("Enter the Facebook Page, for example https://www.facebook.com/jaketechRC");
        if (uri.Host is "www.youtube.com" or "youtube.com" or "m.youtube.com" or "youtu.be")
        {
            if (uri.Host != "youtu.be" && Match(path,@"channel/UC[A-Za-z0-9_-]{22}(?:/live|/streams)?"))
                return ("youtube","https://www.youtube.com/channel/"+path.Split('/')[1]+"/live");
            var id = uri.Host == "youtu.be" ? path : path == "watch" ? args["v"] :
                path.StartsWith("live/") || path.StartsWith("embed/") ? path.Split('/')[^1] : null;
            if (id != null && Match(id,@"[A-Za-z0-9_-]{11}")) return ("youtube","https://www.youtube.com/watch?v="+id);
        }
        if ((uri.Host is "www.twitch.tv" or "twitch.tv" or "m.twitch.tv") && Match(path,"[A-Za-z0-9_]{1,25}") &&
            !"videos directory downloads settings login signup".Split(' ').Contains(path,StringComparer.OrdinalIgnoreCase))
            return ("twitch","https://www.twitch.tv/"+path.ToLowerInvariant());
        throw new ArgumentException("Paste a public Facebook video, YouTube link or Twitch channel. Use the Page field for a Facebook Page.");
    }
}


// Each entry corresponds to a public playback field in Track Details. Keep the provider
// instructions available locally, with links to the current official help and setup pages.
public sealed record StreamFieldGuide(string Title, string Instructions, string OpenLabel, string OpenUrl, string HelpUrl)
{
    public static StreamFieldGuide For(string field) => field switch
    {
        "facebook-page" => new(
            "Find your permanent Facebook Page URL",
            """
            1. Sign in to Facebook and open the Page that broadcasts your races.
            2. Open the public Page itself (not Business Suite or a settings screen).
            3. Copy its address from the browser. A Page name or a numeric Page address is fine.
            4. Paste the address into Permanent Facebook Page URL in Race Control, then click Save video.

            This optional address stays saved for future events and gives spectators a Page link. It does not identify a current live broadcast. Enter the individual public video URL for each broadcast.
            """,
            "Open Facebook",
            "https://www.facebook.com/",
            "https://developers.facebook.com/docs/plugins/embedded-video-player/"),
        "facebook-video" => new(
            "Show your current Facebook Live video",
            """
            1. Open Facebook Live Producer and select the Page that will broadcast your races.
            2. Set up your public broadcast. If you use OBS, select streaming software and enter the Facebook stream key only in OBS.
            3. Start the broadcast and go live in Facebook. Open the public video itself in a desktop browser.
            4. Copy the address for the individual video, such as https://www.facebook.com/YourTrack/videos/123456789 or https://www.facebook.com/watch/?v=123456789. If Share gives you a shortened link, open it in your browser first and copy the full video address.
            5. Click Paste video in Race Control, then Save video. Check Live Timing on your track page after the next upload.
            6. When the broadcast ends, click Clear video and Save video to return to the Page link and animated cars.

            Facebook hosts and delivers the video. IMRC Live uses the public Facebook player, so no video is sent to IMRC servers. Automatic detection is not enabled. Never paste your stream key or RTMPS address here.
            """,
            "Open Facebook Live Producer",
            "https://www.facebook.com/live/producer/",
            "https://developers.facebook.com/docs/plugins/embedded-video-player/"),
        "youtube-channel" => new(
            "Find your YouTube channel ID",
            """
            1. Sign in to YouTube as the primary owner of the channel you use for racing.
            2. Open YouTube Advanced Settings using the button below (or choose your profile picture, Settings, then Advanced settings).
            3. Locate Channel ID and copy it. It begins with UC and has 24 characters.
            4. Paste it into Permanent YouTube channel ID or channel ID URL in Race Control, then click Save video.

            This ID stays the same for future broadcasts. Keep Current YouTube video URL empty for channel-based detection. IMRC Live needs its YouTube API configuration for automatic detection. Make sure your broadcasts allow embedding.
            """,
            "Open YouTube Advanced Settings",
            "https://www.youtube.com/account_advanced",
            "https://support.google.com/youtube/answer/3250431"),
        "youtube-video" => new(
            "Find the current YouTube video URL",
            """
            1. Start or schedule your broadcast in YouTube Studio.
            2. Open the public watch page for that broadcast in a browser.
            3. Click Share and copy the video link, or copy the browser address.
            4. Paste it into Current YouTube video URL in Race Control and click Save video.

            This optional URL overrides the saved channel. Clear it and save to return to channel-based detection. Use a public, embeddable broadcast link.
            """,
            "Open YouTube Studio",
            "https://studio.youtube.com/",
            "https://support.google.com/youtube/answer/57741"),
        "twitch-channel" => new(
            "Find your Twitch channel URL",
            """
            1. Sign in to Twitch using the account that will broadcast racing.
            2. Click your profile picture and open your Channel, or find your username in Profile settings.
            3. Copy the channel address from your browser. It should look like https://www.twitch.tv/yourtrack (yourtrack is your Twitch username).
            4. Paste this address into Twitch channel URL in Race Control, then click Save video.

            Keep the same channel URL for future broadcasts. Update it if your Twitch username changes. IMRC Live displays the channel when it is broadcasting.
            """,
            "Open Twitch",
            "https://www.twitch.tv/",
            "https://help.twitch.tv/s/article/twitch-account-settings?language=en_US"),
        _ => throw new ArgumentException("Unknown video help topic.")
    };
}
