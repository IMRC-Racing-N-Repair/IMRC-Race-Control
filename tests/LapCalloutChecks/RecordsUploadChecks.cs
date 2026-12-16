using System.Net;
using System.Text.Json;
using IMRCRaceControl.Core;
using IMRCRaceControl.Services;

internal static class RecordsUploadChecks
{
    private sealed class Transport : HttpMessageHandler
    {
        public int Calls, Reads;
        public string Body = "";
        public string? WebsiteClasses, WebsiteHistoryFingerprint;
        public bool FailNext;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            if (request.RequestUri!.AbsolutePath != "/api/v1/tracks/test/records") throw new Exception("Records request");
            if (request.Method == HttpMethod.Get)
            {
                if (request.Headers.Authorization is not null) throw new Exception("Public records read sent credentials");
                Reads++;
                var updatedAt = WebsiteClasses is null ? "null" : "\"2025-02-01T00:00:00Z\"";
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new StringContent("{\"apiVersion\":1,\"data\":{\"schemaVersion\":1,\"classes\":" +
                        (WebsiteClasses ?? "[]") + ",\"updatedAt\":" + updatedAt + ",\"historyFingerprint\":" + JsonSerializer.Serialize(WebsiteHistoryFingerprint) + "}}")
                };
            }
            if (request.Method != HttpMethod.Post || request.Headers.Authorization?.ToString() != "Bearer example")
                throw new Exception("Records authorization");
            Body = await request.Content!.ReadAsStringAsync(cancel);
            if (++Calls == 1 || FailNext) { FailNext = false; throw new HttpRequestException("offline"); }
            if (Calls >= 3)
            {
                using var posted = JsonDocument.Parse(Body);
                WebsiteClasses = posted.RootElement.GetProperty("classes").GetRawText();
                WebsiteHistoryFingerprint=posted.RootElement.TryGetProperty("historyFingerprint",out var fingerprint)?fingerprint.GetString():null;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(Calls == 2 ? "{}" : JsonSerializer.Serialize(new {apiVersion=1,data=new {accepted=true,schemaVersion=1,historyFingerprint=WebsiteHistoryFingerprint}}))
            };
        }
    }

    public static async Task<int> Run()
    {
        if (PublicStreamLink.Parse("https://www.facebook.com/jaketechRC/videos/1185488470524707?ref=share").Url != "https://www.facebook.com/watch/?v=1185488470524707" ||
            PublicStreamLink.Parse("https://www.facebook.com/jaketechRC/",true).Url != "https://www.facebook.com/jaketechRC" ||
            PublicStreamLink.Parse("https://www.facebook.com/profile.php?id=123456789&ref=share",true).Url != "https://www.facebook.com/profile.php?id=123456789" ||
            PublicStreamLink.Parse("https://youtu.be/abcdefghijk").Provider != "youtube" ||
            PublicStreamLink.Parse("https://twitch.tv/imrc").Provider != "twitch") throw new Exception("Stream link normalization");
        foreach (var bad in new[]{"rtmps://example.com/live", "https://facebook.com.example.org/videos/1185488470524707","private-key"})
        {
            try { PublicStreamLink.Parse(bad); throw new Exception("Private or invalid stream accepted"); }
            catch (ArgumentException) { }
        }
        var legacy = PublicStreamLink.Restore(new IMRCRaceControl.Models.PublicStreamSettings {
            Page="https://www.facebook.com/jaketechRC", Current="https://www.facebook.com/watch/?v=1185488470524707"
        });
        if (legacy.Platform!="facebook" || legacy.FacebookVideo!=legacy.Current) throw new Exception("Facebook migration");
        var yt = PublicStreamLink.Select(legacy,"youtube","UCabcdefghijklmnopqrstuv","https://youtu.be/abcdefghijk");
        if (yt.Current!=yt.YouTubeVideo || !yt.YouTubeChannel.EndsWith("/live")) throw new Exception("YouTube override");
        var channel = PublicStreamLink.Select(yt,"youtube",yt.YouTubeChannel,"");
        if (channel.Current!=yt.YouTubeChannel) throw new Exception("YouTube fallback");
        var twitch = PublicStreamLink.Select(yt,"twitch","https://www.twitch.tv/IMRC","");
        var off = PublicStreamLink.Select(twitch,"none","","");
        var restored = PublicStreamLink.Restore(JsonSerializer.Deserialize<IMRCRaceControl.Models.PublicStreamSettings>(JsonSerializer.Serialize(off)));
        if (!restored.Animation || restored.Current!="" || restored.TwitchChannel!="https://www.twitch.tv/imrc" ||
            restored.FacebookVideo!=legacy.Current || restored.YouTubeVideo!=yt.YouTubeVideo) throw new Exception("Saved links");
        var page = PublicStreamLink.Select(restored,"facebook",restored.Page,"");
        if (page.Animation || page.Current!="" || page.Page!=legacy.Page) throw new Exception("Facebook Page fallback");
        try { PublicStreamLink.Select(page,"facebook",page.Page,yt.YouTubeVideo); throw new Exception("Wrong platform"); }
        catch (ArgumentException) { }
        foreach (var topic in new[] { "facebook-page", "facebook-video", "youtube-channel", "youtube-video", "twitch-channel" })
        {
            var guide = StreamFieldGuide.For(topic);
            if (!guide.OpenUrl.StartsWith("https://") || !guide.HelpUrl.StartsWith("https://") ||
                !guide.Instructions.Contains("Save video") || string.IsNullOrWhiteSpace(guide.Title))
                throw new Exception("Missing stream instructions: " + topic);
        }
        if (!StreamFieldGuide.For("facebook-video").OpenUrl.Contains("facebook.com/live/producer/") ||
            !StreamFieldGuide.For("facebook-page").OpenUrl.Contains("facebook.com") ||
            !StreamFieldGuide.For("facebook-video").Instructions.Contains("Automatic detection is not enabled") ||
            !StreamFieldGuide.For("youtube-channel").OpenUrl.EndsWith("/account_advanced") ||
            !StreamFieldGuide.For("youtube-video").HelpUrl.EndsWith("/57741") ||
            !StreamFieldGuide.For("twitch-channel").OpenUrl.Contains("twitch.tv"))
            throw new Exception("Incorrect stream instruction destination");
        var directory = Directory.CreateTempSubdirectory();
        var transport = new Transport();
        var rows = Enumerable.Range(1,4).Select(i => new TrackRecordRow(i, "Driver "+i, 50,
            TimeSpan.FromSeconds(300+i), new DateTime(2025,2,1), "Winter Series")).ToList();
        var classes = new List<TrackRecordClass> { new("slash","Slash","#1177dd",rows,"5 min timed") };
        Task<bool> Send(OnlinePublisher target, bool force = false) => target.UploadTrackRecordsAsync("https://example.com","test","example",
            "cd219cdc8deb4d33a8f633447467c165",classes, force: force);
        try
        {
            using (var publisher = new OnlinePublisher(directory.FullName,"scope",transport))
            {
                for (int i=0;i<2;i++)
                {
                    try { await Send(publisher); throw new Exception("Unacknowledged records accepted"); }
                    catch (HttpRequestException) { }
                }
                if (!await Send(publisher) || await Send(publisher) || transport.Calls!=3) throw new Exception("Recovery or deduplication");
                using var json = JsonDocument.Parse(transport.Body);
                var podium = json.RootElement.GetProperty("classes")[0].GetProperty("records");
                if (podium.GetArrayLength()!=3 || podium[2].GetProperty("rank").GetInt32()!=3 ||
                    podium[0].GetProperty("date").GetString()!="2025-02-01") throw new Exception("Records payload");
                Console.WriteLine("Records contract " + transport.Body);
            }
            var second = new Transport { Calls=3, WebsiteClasses=transport.WebsiteClasses };
            using var reopened = new OnlinePublisher(directory.FullName,"scope",second);
            if (await Send(reopened) || await Send(reopened) || second.Reads != 1 || second.Calls != 3)
                throw new Exception("Unchanged website checked only once without resending");
            if (!await Send(reopened, force: true) || await Send(reopened) || second.Calls != 4)
                throw new Exception("Manual records resend did not bypass the fingerprint");
            second.FailNext = true;
            try { await Send(reopened, force: true); throw new Exception("Failed resend acknowledged"); }
            catch (HttpRequestException) { }
            if (!await Send(reopened) || await Send(reopened) || second.Calls != 6)
                throw new Exception("Failed manual resend was not retried");
            for (int i=0;i<3;i++)
            {
                rows[i]=rows[i] with { Driver="Replacement "+i };
                if (!await Send(reopened)) throw new Exception("Missing correction");
            }
            // Simulate a previous draft's acknowledged fingerprint with the exact
            // same nonempty records. The upgraded app must backfill automatically
            // once, then persist its new fingerprint and avoid subsequent uploads.
            var oldFile = Directory.GetFiles(directory.FullName, "*.json").Single();
            var oldState = JsonSerializer.Deserialize<OnlineOutboxState>(File.ReadAllText(oldFile))!;
            if (!oldState.TrackRecordsHash.StartsWith("records-v2:")) throw new Exception("Missing fingerprint revision");
            oldState.TrackRecordsHash = oldState.TrackRecordsHash["records-v2:".Length..];
            var legacyDir = Directory.CreateDirectory(Path.Combine(directory.FullName, "legacy"));
            File.WriteAllText(Path.Combine(legacyDir.FullName, Path.GetFileName(oldFile)), JsonSerializer.Serialize(oldState));
            var migration = new Transport { Calls = 2 };
            using (var upgraded = new OnlinePublisher(legacyDir.FullName, "scope", migration))
            {
                if (!await Send(upgraded) || await Send(upgraded) || migration.Calls != 3)
                    throw new Exception("Initial automatic records backfill after upgrade failed");
            }
            using (var upgraded = new OnlinePublisher(legacyDir.FullName, "scope", migration))
            {
                if (await Send(upgraded) || await Send(upgraded) || migration.Calls != 3 || migration.Reads != 1)
                    throw new Exception("Automatic records backfill repeated after restart");
            }
            // Same local hash, but the server lost its stored collection (the
            // reported failure). A fresh connection must repair it automatically.
            migration.WebsiteClasses = "[]";
            using (var repaired = new OnlinePublisher(legacyDir.FullName, "scope", migration))
            {
                if (!await Send(repaired) || await Send(repaired) || migration.Calls != 4 || migration.Reads != 2)
                    throw new Exception("Empty website was not repaired from the acknowledged local records");
            }
            var archivedDay=new TrackRecordDayGroup("slash","Slash","#1177dd","5 min timed",new DateTime(2025,1,1),
                [new TrackRecordDayRow(new string('A',64),rows[0] with {Date=new DateTime(2025,1,1),Event="Early club race"})]);
            var days=new List<TrackRecordDayGroup>{archivedDay};
            Task<bool> SendHistory(OnlinePublisher target)=>target.UploadTrackRecordsAsync("https://example.com","test","example",
                "cd219cdc8deb4d33a8f633447467c165",classes,history:days);
            var historyTransport=new Transport {Calls=3,WebsiteClasses=second.WebsiteClasses};
            using(var historyPublisher=new OnlinePublisher(directory.FullName,"scope",historyTransport))
            {
                if(!await SendHistory(historyPublisher)||await SendHistory(historyPublisher)||historyTransport.Calls!=4)
                    throw new Exception("Historical backfill or fingerprint deduplication");
                using var payload=JsonDocument.Parse(historyTransport.Body);
                if(payload.RootElement.GetProperty("history")[0].GetProperty("date").GetString()!="2025-01-01")
                    throw new Exception("Missing historical date");
                days[0]=archivedDay with {Records=[new TrackRecordDayRow(new string('A',64),archivedDay.Records[0].Record with {Event="Corrected event"})]};
                if(!await SendHistory(historyPublisher)||await SendHistory(historyPublisher)||historyTransport.Calls!=5)
                    throw new Exception("History-only correction did not trigger sync");
            }
            using(var historyPublisher=new OnlinePublisher(directory.FullName,"scope",historyTransport))
            {
                if(await SendHistory(historyPublisher)||historyTransport.Reads!=1||historyTransport.Calls!=5)
                    throw new Exception("History fingerprint not verified on startup");
                days.Clear();
                if(!await SendHistory(historyPublisher)||await SendHistory(historyPublisher)||historyTransport.Calls!=6)
                    throw new Exception("History-only deletion did not trigger sync");
            }
            classes.Clear();
            if (!await Send(reopened) || await Send(reopened) || second.Calls!=10) throw new Exception("Missing deletion");
            return 42;
        }
        finally { directory.Delete(true); }
    }
}

