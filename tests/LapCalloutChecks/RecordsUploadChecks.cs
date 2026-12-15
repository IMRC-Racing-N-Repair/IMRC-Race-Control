using System.Net;
using System.Text.Json;
using IMRCRaceControl.Core;
using IMRCRaceControl.Services;

internal static class RecordsUploadChecks
{
    private sealed class Transport : HttpMessageHandler
    {
        public int Calls;
        public string Body = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            if (request.RequestUri!.AbsolutePath != "/api/v1/tracks/test/records" ||
                request.Headers.Authorization?.ToString() != "Bearer example") throw new Exception("Records request");
            Body = await request.Content!.ReadAsStringAsync(cancel);
            if (++Calls == 1) throw new HttpRequestException("offline");
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(Calls == 2 ? "{}" : """{"apiVersion":1,"data":{"accepted":true,"schemaVersion":1}}""")
            };
        }
    }

    public static async Task<int> Run()
    {
        if (PublicStreamLink.Parse("https://www.facebook.com/jaketechRC/videos/1185488470524707?ref=share").Url != "https://www.facebook.com/watch/?v=1185488470524707" ||
            PublicStreamLink.Parse("https://www.facebook.com/jaketechRC/",true).Url != "https://www.facebook.com/jaketechRC" ||
            PublicStreamLink.Parse("https://youtu.be/abcdefghijk").Provider != "youtube" ||
            PublicStreamLink.Parse("https://twitch.tv/imrc").Provider != "twitch") throw new Exception("Stream link normalization");
        foreach (var bad in new[]{"rtmps://example.com/live", "https://facebook.com.example.org/videos/1185488470524707","private-key"})
        {
            try { PublicStreamLink.Parse(bad); throw new Exception("Private or invalid stream accepted"); }
            catch (ArgumentException) { }
        }
        var directory = Directory.CreateTempSubdirectory();
        var transport = new Transport();
        var rows = Enumerable.Range(1,4).Select(i => new TrackRecordRow(i, "Driver "+i, 50,
            TimeSpan.FromSeconds(300+i), new DateTime(2025,2,1), "Winter Series")).ToList();
        var classes = new List<TrackRecordClass> { new("slash","Slash","#1177dd",rows,"5 min timed") };
        Task<bool> Send(OnlinePublisher target) => target.UploadTrackRecordsAsync("https://example.com","test","example",
            "cd219cdc8deb4d33a8f633447467c165",classes);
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
            var second = new Transport { Calls=3 };
            using var reopened = new OnlinePublisher(directory.FullName,"scope",second);
            if (await Send(reopened)) throw new Exception("Repeated on restart");
            for (int i=0;i<3;i++)
            {
                rows[i]=rows[i] with { Driver="Replacement "+i };
                if (!await Send(reopened)) throw new Exception("Missing correction");
            }
            classes.Clear();
            if (!await Send(reopened) || await Send(reopened) || second.Calls!=7) throw new Exception("Missing deletion");
            return 13;
        }
        finally { directory.Delete(true); }
    }
}
