using System.Net;
using System.Text;
using System.Text.Json;
using IMRCRaceControl.Core;
using IMRCRaceControl.Models;
using IMRCRaceControl.Services;

internal static class OnlineDataChecks
{
    public static async Task<int> Run()
    {
        int checks=0;
        void Check(bool value,string message) { if(!value)throw new Exception("Online data: "+message);checks++; }
        var track=new TrackProfile { Name="Budget track" };
        var ev=new RaceDayEventDefinition { Track=track,Sessions=[new() { Id="done",ProgressStatus=EventSessionStatus.Completed },new() { Id="live",ProgressStatus=EventSessionStatus.Running },new() { Id="planned" }] };
        OnlineCapture Capture(bool mode)=>OnlineSnapshotBuilder.Capture(track,[ev],[],[],[],ev.Id,"live",RaceState.Running,[],[],true,mode) with { Practice=OnlineSnapshotBuilder.CapturePractice(false,[],DateTimeOffset.UtcNow) };
        var completed=Capture(true);
        Check(completed.Documents.Single().Value.GetProperty("races").GetArrayLength()==1,"only completed races in payload");
        Check(completed.Documents.Single().Value.GetProperty("races")[0].GetProperty("id").GetString()=="done","correct saved race selected");
        var schedule = completed.Documents.Single().Value.GetProperty("scheduledLineups");
        Check(schedule.GetArrayLength()==2 && schedule[1].GetProperty("id").GetString()=="planned","results-only includes upcoming line-ups");
        Check(schedule.EnumerateArray().All(r=>r.GetProperty("status").GetString()=="planned"),"running race does not expose live status in results-only");
        Check(!completed.Documents.Single().Heartbeat,"active event stops periodic uploads");
        var folder=Path.Combine(Path.GetTempPath(),"imrc-budget-"+Guid.NewGuid().ToString("N"));
        try
        {
            var handler=new Handler();long used;
            using(var pub=new OnlinePublisher(folder,"policy",handler))
            {
                await pub.CaptureAsync(Capture(false),track.Id);
                await pub.CaptureAsync(completed,track.Id,completedOnly:true);
                await pub.FlushAsync("https://example.com","track","key");
                Check(handler.Bodies.All(b=>!b.Contains("\"status\":\"live\"")),"queued live snapshot purged on mode switch");
                Check(handler.Bodies.Any(b=>b.Contains("\"id\":\"planned\"") && b.Contains("\"scheduledLineups\"")),"planned roster uploaded as compact schedule");
                used=handler.Bodies.Sum(b=>(long)Encoding.UTF8.GetByteCount(b));
                Check(pub.UploadedBytes==used,"meter counts exact UTF8 payload bytes");
                await pub.CaptureAsync(completed,track.Id,completedOnly:true);
                Check(pub.PendingCount==0,"unchanged results-only capture has no heartbeat traffic");
                await pub.FlushAsync("https://example.com","track","key");
                Check(pub.UploadedBytes==used,"idle mode sends zero data");
            }
            using(var pub=new OnlinePublisher(folder,"policy",handler=new Handler()))
            {
                Check(pub.UploadedBytes==used,"meter survives restart");
                await pub.CaptureAsync(completed,track.Id,force:true,completedOnly:true);
                pub.UploadLimitBytes=used+1;
                try { await pub.FlushAsync("https://example.com","track","key");throw new Exception("Cap bypassed"); } catch(OnlineUploadLimitException) { checks++; }
                Check(handler.Bodies.Count==0 && pub.UploadedBytes==used && pub.PendingCount>0,"over-budget request never sent and remains queued");
                Check(pub.LimitBlocked,"meter flags limit pause");
                await pub.ResetMeterAsync();
                Check(pub.UploadedBytes==0 && !pub.LimitBlocked,"reset clears counter and pause");
                pub.UploadLimitBytes=used;
                await pub.FlushAsync("https://example.com","track","key");
                Check(pub.UploadedBytes==used && pub.PendingCount==0,"exact remaining budget allowed after reset");
                await pub.CaptureAsync(completed,track.Id,completedOnly:true);
                Check(pub.PendingCount==0,"reset does not lose delivered state");
                await pub.CaptureAsync(Capture(false),track.Id);
                pub.UploadLimitBytes=0;await pub.FlushAsync("https://example.com","track","key");
                Check(handler.Bodies.Any(b=>b.Contains("\"status\":\"live\"")),"switching back resumes live uploads");
            }
            using(var pub=new OnlinePublisher(folder,"practice-and-results",handler=new Handler()))
            {
                await pub.CaptureAsync(completed,track.Id,completedOnly:true);
                await pub.FlushAsync("https://example.com","track","key");
                handler.Bodies.Clear();
                var practiceNow = DateTimeOffset.UtcNow;
                var card = new PracticeCardViewModel { DriverName="Practice driver", StartedAt=practiceNow.AddSeconds(-6), LastCrossingAt=practiceNow };
                card.AddLap(new PracticeLapEntry { LapNumber=1, LapTime=TimeSpan.FromSeconds(6), Timestamp=practiceNow });
                var practice = completed with { Practice = OnlineSnapshotBuilder.CapturePractice(true,[card],practiceNow) };
                await pub.CaptureAsync(practice,track.Id,completedOnly:true);
                await pub.FlushAsync("https://example.com","track","key");
                Check(handler.Bodies.Count==1 && handler.Bodies[0].Contains("Practice driver") &&
                      handler.Bodies[0].Contains("\"active\":true"),"practice timing uploads in completed-races mode even with unchanged results");
                handler.Bodies.Clear();
                await pub.CaptureAsync(practice,track.Id,completedOnly:true);
                await pub.FlushAsync("https://example.com","track","key");
                Check(handler.Bodies.Count==1,"active practice gets a heartbeat at each selected interval");
                handler.Bodies.Clear();
                await pub.CaptureAsync(completed,track.Id,completedOnly:true);
                await pub.FlushAsync("https://example.com","track","key");
                Check(handler.Bodies.Count==1 && handler.Bodies[0].Contains("\"active\":false"),"practice stop clears public active practice immediately");
                await pub.CaptureAsync(completed,track.Id,completedOnly:true);
                Check(pub.PendingCount==0,"idle results-only mode remains deduplicated after practice ends");
                handler.Bodies.Clear();
                ev.Sessions.Single(s=>s.Id=="live").ProgressStatus=EventSessionStatus.Completed;
                await pub.CaptureAsync(Capture(true),track.Id,completedOnly:true);
                await pub.FlushAsync("https://example.com","track","key");
                Check(handler.Bodies.Any(b=>b.Contains("\"id\":\"live\"") && b.Contains("\"status\":\"completed\"")) &&
                      handler.Bodies.All(b=>!b.Contains("\"status\":\"live\"")),"newly completed race uploads while live race timing stays suppressed");
                ev.Sessions.Single(s=>s.Id=="live").ProgressStatus=EventSessionStatus.Running;

                // A previous failed upload may contain a practice roster.
                // Pausing must remove it from every queued HTTP payload.
                handler.Bodies.Clear();
                await pub.CaptureAsync(practice,track.Id,completedOnly:true);
                Check(pub.PendingCount>0,"active practice is queued before pause");
                await pub.CaptureAsync(practice,track.Id,force:true,completedOnly:true,practicePaused:true);
                await pub.FlushAsync("https://example.com","track","key");
                Check(handler.Bodies.Count>0 && handler.Bodies.All(b=>!b.Contains("Practice driver") && b.Contains("\"active\":false")),"pause suppresses queued and forced practice snapshots");
                Check(handler.Bodies.Any(b=>b.Contains("\"id\":\"done\"")),"race results still upload while practice paused");
                handler.Bodies.Clear();
                await pub.CaptureAsync(practice,track.Id,completedOnly:true,practicePaused:true);
                Check(pub.PendingCount==0,"paused practice is not sent repeatedly");
                await pub.CaptureAsync(practice,track.Id,completedOnly:true,practicePaused:false);
                await pub.FlushAsync("https://example.com","track","key");
                Check(handler.Bodies.Any(b=>b.Contains("Practice driver") && b.Contains("\"active\":true")),"resuming restores live practice");
            }
            using(var pub=new OnlinePublisher(folder,"failures",handler=new Handler { Status=HttpStatusCode.ServiceUnavailable }))
            {
                await pub.CaptureAsync(completed,track.Id,completedOnly:true);
                try { await pub.FlushAsync("https://example.com","track","key"); } catch(HttpRequestException) { }
                var first=pub.UploadedBytes;
                Check(first>0,"failed request counted");
                try { await pub.FlushAsync("https://example.com","track","key"); } catch(HttpRequestException) { }
                Check(pub.UploadedBytes==first*2,"retry counts again");
                pub.UploadLimitBytes=pub.UploadedBytes;
                try { await pub.TestAsync("https://example.com","track","key",track.Id);throw new Exception("Test bypassed cap"); } catch(OnlineUploadLimitException) { checks++; }
                try { await pub.RegisterAsync("https://example.com",track,"key");throw new Exception("Register bypassed cap"); } catch(OnlineUploadLimitException) { checks++; }
            }
            // Lineups share the ordinary event snapshot/outbox. The queue order
            // is authoritative even when reusable race numbers differ.
            var lineupEvent=new RaceDayEventDefinition { Track=track, Name="Line-up test", Sessions=[
                new() { Id="heat-a", RaceNumber=1, QueueOrder=2, Entrants=[new(){CarNumber=3,DriverName="Driver A"}] },
                new() { Id="heat-b", RaceNumber=7, QueueOrder=1, Entrants=[new(){CarNumber=8,DriverName="Driver B"}] }] };
            OnlineCapture Lineup()=>OnlineSnapshotBuilder.Capture(track,[lineupEvent],[],[],[],lineupEvent.Id,null,RaceState.Ready,[],[],false);
            string Signature()=>OnlineSnapshotBuilder.LineupSignature(track,[lineupEvent],lineupEvent.Id);
            var initial=Signature();
            Check(Lineup().Documents.Single().Value.GetProperty("races")[0].GetProperty("id").GetString()=="heat-b","lineup follows operator queue rather than reusable race number");
            Check(initial==Signature(),"unchanged lineup signature stable");
            using(var pub=new OnlinePublisher(folder,"lineup",handler=new Handler()))
            {
                await pub.CaptureAsync(Lineup(),track.Id);
                await pub.FlushAsync("https://example.com","track","key");
                Check(handler.Bodies.Any(b=>b.Contains("Driver B")),"initial scheduled driver uploaded");
                handler.Bodies.Clear();
                await pub.CaptureAsync(Lineup(),track.Id);
                await pub.FlushAsync("https://example.com","track","key");
                Check(handler.Bodies.Count==1 && !handler.Bodies[0].Contains("heat-b"),"unchanged event lineup not reuploaded; heartbeat stays");
                lineupEvent.Sessions[0].QueueOrder=1;lineupEvent.Sessions[1].QueueOrder=2;
                Check(initial!=Signature(),"queue reorder requests snapshot");
                var reordered=Signature();
                lineupEvent.Sessions[0].Entrants[0].DriverName="Replacement driver";
                lineupEvent.Sessions[0].Entrants[0].CarNumber=5;
                Check(reordered!=Signature(),"roster and car edits request snapshot");
                handler.Status=HttpStatusCode.ServiceUnavailable;
                await pub.CaptureAsync(Lineup(),track.Id);
                try { await pub.FlushAsync("https://example.com","track","key"); } catch(HttpRequestException) { }
                Check(pub.PendingCount>0,"failed lineup update remains pending");
                lineupEvent.Sessions.RemoveAt(1);
                handler.Status=HttpStatusCode.OK;handler.Bodies.Clear();
                await pub.CaptureAsync(Lineup(),track.Id);
                await pub.FlushAsync("https://example.com","track","key");
                var updated=handler.Bodies.Select(b=>JsonDocument.Parse(b).RootElement.Clone())
                    .Single(b=>b.GetProperty("events").GetArrayLength()==1).GetProperty("events")[0].GetProperty("races");
                Check(updated.GetArrayLength()==1 && updated[0].GetProperty("id").GetString()=="heat-a","retry sends latest schedule with deleted race removed");
                Check(updated[0].GetProperty("drivers")[0].GetProperty("name").GetString()=="Replacement driver" &&
                    updated[0].GetProperty("drivers")[0].GetProperty("carNumber").GetInt32()==5,"corrected racer and car acknowledged");
            }
            using(var pub=new OnlinePublisher(folder,"lineup",handler=new Handler()))
            {
                await pub.CaptureAsync(Lineup(),track.Id);
                await pub.FlushAsync("https://example.com","track","key");
                Check(handler.Bodies.Any(b=>b.Contains("Replacement driver")),"reconnect restores current event snapshot");
            }
            OnlineCapture ScheduleOnly()=>OnlineSnapshotBuilder.Capture(track,[lineupEvent],[],[],[],lineupEvent.Id,null,RaceState.Ready,[],[],false,true);
            using(var pub=new OnlinePublisher(folder,"schedule-only",handler=new Handler()))
            {
                await pub.CaptureAsync(ScheduleOnly(),track.Id,completedOnly:true);
                await pub.FlushAsync("https://example.com","track","key");
                var data=ScheduleOnly().Documents.Single().Value;
                Check(data.GetProperty("races").GetArrayLength()==0,"results-only schedule does not create incomplete results");
                var roster=data.GetProperty("scheduledLineups")[0].GetProperty("drivers")[0];
                Check(roster.EnumerateObject().Count()==2 && roster.GetProperty("name").GetString()=="Replacement driver","schedule contains name and car only");
                handler.Bodies.Clear();
                await pub.CaptureAsync(ScheduleOnly(),track.Id,completedOnly:true);
                await pub.FlushAsync("https://example.com","track","key");
                Check(handler.Bodies.Count==0,"unchanged schedule-only snapshot sends nothing");
                lineupEvent.Sessions[0].Entrants[0].DriverName="Corrected driver";
                handler.Status=HttpStatusCode.ServiceUnavailable;
                await pub.CaptureAsync(ScheduleOnly(),track.Id,completedOnly:true);
                try { await pub.FlushAsync("https://example.com","track","key"); } catch(HttpRequestException) { }
                Check(pub.PendingCount>0,"schedule-only corrections retry");
                handler.Bodies.Clear();handler.Status=HttpStatusCode.OK;
                await pub.FlushAsync("https://example.com","track","key");
                Check(handler.Bodies.Any(b=>b.Contains("Corrected driver")),"schedule-only recovery sends correction");
                lineupEvent.Sessions[0].ProgressStatus=EventSessionStatus.Completed;
                data=ScheduleOnly().Documents.Single().Value;
                Check(data.GetProperty("races").GetArrayLength()==1&&!data.TryGetProperty("scheduledLineups",out _),"completed race becomes result without duplicate schedule");
                lineupEvent.Sessions.Clear();
                await pub.CaptureAsync(ScheduleOnly(),track.Id,completedOnly:true);
                handler.Bodies.Clear();await pub.FlushAsync("https://example.com","track","key");
                Check(handler.Bodies.Any(b=>b.Contains("\"races\":[]")&&!b.Contains("Corrected driver")),"deleted schedule is removed");
            }
            var settings=JsonSerializer.Deserialize<OnlinePublishingSettings>(JsonSerializer.Serialize(new OnlinePublishingSettings { CompletedRacesOnly=true,UploadLimitMb=25,UploadIntervalSeconds=600 }))!;
            Check(settings.CompletedRacesOnly && settings.UploadLimitMb==25 && settings.UploadIntervalSeconds==600,"mode, limit and cadence persisted");
            var legacy=JsonSerializer.Deserialize<OnlinePublishingSettings>("""{"Enabled":true,"OnlineTrackId":"test-id","ProtectedUploadKey":"test-ciphertext"}""")!;
            Check(legacy.Enabled && legacy.OnlineTrackId=="test-id" && legacy.ProtectedUploadKey=="test-ciphertext" && legacy.UploadIntervalSeconds==1 && !legacy.CompletedRacesOnly && legacy.UploadLimitMb==0,"existing installations retain one-second live default and credentials");
            Check(new OnlinePublishingSettings {UploadIntervalSeconds=0}.UploadIntervalSeconds==1 && new OnlinePublishingSettings {UploadIntervalSeconds=601}.UploadIntervalSeconds==600,"stored interval clamped to 1–600 seconds");
            var legacyPractice = JsonSerializer.Deserialize<OnlinePublishingSettings>("""{"Enabled":true,"OnlineTrackId":"track","ProtectedUploadKey":"ciphertext"}""")!;
            Check(!legacyPractice.PracticeUploadsPaused && legacyPractice.CanPublishPractice(track.Id),"old installations backfill automatically without an archive opt-in");
            legacyPractice.RegistrationTrackUuid=track.Id;
            legacyPractice.PublicTrackSlug="custom-track-page";
            legacyPractice.PracticeUploadsPaused=true;
            var paused = JsonSerializer.Deserialize<OnlinePublishingSettings>(JsonSerializer.Serialize(legacyPractice))!;
            Check(paused.Enabled && paused.PracticeUploadsPaused && !paused.CanPublishPractice(track.Id) &&
                  !paused.LivePracticeActive(true) && paused.PublicTrackSlug=="custom-track-page","practice pause persists independently and keeps assigned slug");
            paused.PracticeUploadsPaused=false;
            Check(paused.CanPublishPractice(track.Id) && paused.LivePracticeActive(true),"resume permits both archive and live practice automatically");
            Check(!paused.CanPublishPractice(Guid.NewGuid().ToString("N")),"different local track cannot backfill using saved credentials");
            paused.Enabled=false;
            Check(!paused.CanPublishPractice(track.Id) && !paused.LivePracticeActive(true),"master pause overrides practice");
            checks+=CheckSchedule();
        }
        finally { Directory.Delete(folder,true); }
        return checks;
    }
    private static int CheckSchedule()
    {
        int checks=0;
        void Check(bool value,string message){if(!value)throw new Exception("Upload schedule: "+message);checks++;}
        var now = DateTimeOffset.Parse("2026-11-27T12:00:00Z");
        var settings = new OnlinePublishingSettings { Enabled=true };
        var schedule = new OnlineUploadSchedule();
        Check(schedule.SnapshotDue(settings,now),"startup is immediately due");
        schedule.Started(settings,now);
        Check(!schedule.SnapshotDue(settings,now.AddMilliseconds(999)) && schedule.SnapshotDue(settings,now.AddSeconds(1)),"default one-second cadence");
        foreach (var seconds in new[] { 2, 30, 600 })
        {
            settings.UploadIntervalSeconds=seconds;
            schedule.Started(settings,now);
            Check(!schedule.SnapshotDue(settings,now.AddSeconds(seconds-1)),"no premature periodic snapshot");
            Check(schedule.SnapshotDue(settings,now.AddSeconds(seconds)),"selected cadence is honored");
            Check(schedule.SnapshotDue(settings,now,true),"manual publish bypasses cadence");
        }
        settings.Enabled=false;
        Check(!schedule.SnapshotDue(settings,now.AddMinutes(20),true),"pause overrides manual and scheduled requests");
        settings.Enabled=true;
        schedule.Reset();
        Check(schedule.SnapshotDue(settings,now),"changing upload settings makes next snapshot due");
        schedule.Started(settings,now);
        Check(schedule.Failed(now)==10,"first retry delay is ten seconds");
        Check(!schedule.SnapshotDue(settings,now.AddSeconds(9)) && schedule.WaitingForRetry(now.AddSeconds(9)),"connection failure respects backoff");
        schedule.RequestSnapshot();
        Check(!schedule.SnapshotDue(settings,now.AddSeconds(9)),"race completion cannot bypass failed connection backoff");
        Check(schedule.SnapshotDue(settings,now.AddSeconds(10)),"retry is independent of ten-minute live interval");
        Check(schedule.Failed(now.AddSeconds(10))==20,"delay grows on failures");
        Check(schedule.Failed(now.AddSeconds(30))==40 && schedule.Failed(now.AddSeconds(70))==80 && schedule.Failed(now.AddSeconds(150))==120 && schedule.Failed(now.AddSeconds(270))==120,"retry delay capped at two minutes");
        schedule.Succeeded();
        settings.CompletedRacesOnly=true;
        schedule.Started(settings,now);
        Check(!schedule.SnapshotDue(settings,now.AddMilliseconds(999)) && schedule.SnapshotDue(settings,now.AddSeconds(1)),"results-only check ignores live interval");
        schedule.RequestSnapshot();
        Check(schedule.SnapshotDue(settings,now),"race completion makes result available on next poll");
        Check(!schedule.WaitingForRetry(now),"successful connection clears backoff");
        foreach (var seconds in new[] { 1, 30, 600 })
        {
            settings.UploadIntervalSeconds=seconds;
            schedule.Started(settings,now);
            Check(schedule.SnapshotDue(settings,now,practiceActive:true),"entering practice is immediately due");
            schedule.Started(settings,now,practiceActive:true);
            Check(!schedule.SnapshotDue(settings,now.AddMilliseconds(seconds*1000-1),practiceActive:true),"results-only setting does not shorten practice cadence");
            Check(schedule.SnapshotDue(settings,now.AddSeconds(seconds),practiceActive:true),"practice honors selected interval in results-only mode");
            Check(schedule.SnapshotDue(settings,now,practiceActive:false),"stopping practice is immediately due");
            schedule.Started(settings,now,practiceActive:false);
            Check(schedule.SnapshotDue(settings,now.AddSeconds(1)),"race completion checks resume without waiting for practice interval");
        }
        schedule.Started(settings,now);
        schedule.Failed(now);
        Check(!schedule.SnapshotDue(settings,now.AddSeconds(1),practiceActive:true),"practice transitions respect retry backoff");
        Check(schedule.SnapshotDue(settings,now.AddSeconds(10),practiceActive:true),"practice resumes after backoff");
        schedule.Reset();

        Check(WebsiteConnectionIndicator.Resolve(false,false,false,false,false)==WebsiteConnectionState.Disconnected,"unconfigured red");
        Check(WebsiteConnectionIndicator.Resolve(true,true,false,false,false)==WebsiteConnectionState.Disconnected,"unverified/disconnected red");
        Check(WebsiteConnectionIndicator.Resolve(true,true,true,false,false)==WebsiteConnectionState.Ready,"connected green between requests");
        Check(WebsiteConnectionIndicator.Resolve(true,true,true,true,false)==WebsiteConnectionState.Uploading,"upload pulses green");
        Check(WebsiteConnectionIndicator.Resolve(true,false,true,true,false)==WebsiteConnectionState.Paused,"manual pause overrides in-flight upload");
        Check(WebsiteConnectionIndicator.Resolve(true,true,true,true,true)==WebsiteConnectionState.Paused,"reached data cap orange");
        Check(WebsiteConnectionIndicator.Resolve(false,false,false,false,false,connecting:true)==WebsiteConnectionState.Uploading,"connection test pulses");
        Check(WebsiteConnectionIndicator.Resolve(true,false,false,false,false,connectionFailed:true)==WebsiteConnectionState.Disconnected,"failed registration red");
        Check(WebsiteConnectionIndicator.Resolve(true,true,true,false,false)==WebsiteConnectionState.Ready,"successful retry returns green");
        return checks;
    }
    private sealed class Handler : HttpMessageHandler
    {
        public HttpStatusCode Status=HttpStatusCode.OK;
        public List<string> Bodies=new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancel));
            return new(Status) { Content=new StringContent("{\"data\":{\"accepted\":true}}") };
        }
    }
}
