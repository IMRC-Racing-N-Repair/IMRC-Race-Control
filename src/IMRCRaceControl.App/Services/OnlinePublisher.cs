using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IMRCRaceControl.Core;
namespace IMRCRaceControl.Services;

public sealed class PendingOnlineUpload
{
    public string Hash { get; set; } = "";
    public string GeneratedAt { get; set; } = "";
    public string Body { get; set; } = "";
}
public sealed class OnlineOutboxState
{
    public string TrackRecordsHash { get; set; } = "";
    public long UploadedBytes { get; set; }
    public DateTimeOffset MeterStartedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool CompletedOnly { get; set; }
    public bool PracticeUploadsPaused { get; set; }
    public string LastGeneratedAt { get; set; } = "";
    public Dictionary<string, string> Delivered { get; set; } = new();
    public HashSet<string> PracticeArchiveDelivered { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, PendingOnlineUpload> Pending { get; set; } = new();
}
public sealed class OnlineUploadLimitException() : Exception("Upload limit reached. Increase the limit or reset the meter to resume website uploads.");

// One instance is scoped to server + online track + local track. No secret enters this file.
// Caller serializes Capture/Flush operations. Latest snapshot replaces pending data per record.
public sealed class OnlinePublisher : IDisposable
{
    private readonly string _statePath;
    private readonly HttpClient _http;
    private OnlineOutboxState _state = new();
    // The durable fingerprint is a local receipt, not proof that the current
    // website still contains the snapshot. Verify it once per connection scope.
    private bool _trackRecordsVerified;
    // Re-send the active event once when connecting, then send it only when
    // its content changes. The separate heartbeat keeps the track online.
    private readonly HashSet<string> _eventReceipts = new(StringComparer.Ordinal);
    public long UploadLimitBytes { get; set; }
    public long UploadedBytes => _state.UploadedBytes;
    public DateTimeOffset MeterStartedAt => _state.MeterStartedAt;
    public bool LimitBlocked { get; private set; }
    public async Task ResetMeterAsync()
    {
        var before = _state.UploadedBytes; var started = _state.MeterStartedAt;
        _state.UploadedBytes = 0; _state.MeterStartedAt = DateTimeOffset.UtcNow;
        try { await SaveAsync(); LimitBlocked = false; }
        catch { _state.UploadedBytes = before; _state.MeterStartedAt = started; throw; }
    }
    private async Task<HttpResponseMessage> SendMeteredAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var bytes = request.Content is null ? 0 : (await request.Content.ReadAsByteArrayAsync(cancel)).LongLength;
        LimitBlocked = UploadLimitBytes > 0 && bytes > Math.Max(0, UploadLimitBytes - _state.UploadedBytes);
        if (LimitBlocked) throw new OnlineUploadLimitException();
        // Reserve durably before transmission. Failed/uncertain requests count too, so retries cannot bypass a cap.
        _state.UploadedBytes = checked(_state.UploadedBytes + bytes);
        await SaveAsync();
        return await _http.SendAsync(request, cancel);
    }
    public int PendingCount => _state.Pending.Count;
    public IReadOnlySet<string> PracticeArchiveDelivered => _state.PracticeArchiveDelivered;
    public static Uri ValidateBaseUrl(string address)
    {
        if (!Uri.TryCreate(address.Trim().TrimEnd('/'), UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
            throw new ArgumentException("Enter an HTTPS site address without a path, query or password.");
        return uri;
    }
    public OnlinePublisher(string directory, string scope, HttpMessageHandler? handler = null)
    {
        Directory.CreateDirectory(directory);
        _statePath = Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope))) + ".json");
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(12) };
        if (File.Exists(_statePath))
        {
            try { _state = JsonSerializer.Deserialize<OnlineOutboxState>(File.ReadAllText(_statePath)) ?? new(); }
            catch (JsonException) { File.Move(_statePath, _statePath + ".invalid-" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), true); }
        }
    }
    private async Task SaveAsync()
    {
        var temp = _statePath + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(_state));
        File.Move(temp, _statePath, true);
    }
    public async Task CaptureAsync(OnlineCapture capture, string localTrackId, bool force = false, bool completedOnly = false, bool practicePaused = false)
    {
        if (_state.CompletedOnly != completedOnly || _state.PracticeUploadsPaused != practicePaused)
        {
            _state.CompletedOnly = completedOnly;
            _state.PracticeUploadsPaused = practicePaused;
            // Rebuild pending snapshots from saved race results. Never replay a
            // queued live race or practice roster after changing its upload policy.
            // Archive acknowledgements and usage totals are independent.
            _state.Pending.Clear(); _state.Delivered.Clear(); _eventReceipts.Clear();
        }
        if (practicePaused)
            capture = capture with { Practice = OnlineSnapshotBuilder.CapturePractice(false, [], DateTimeOffset.UtcNow) };
        var now = DateTimeOffset.UtcNow;
        if (DateTimeOffset.TryParse(_state.LastGeneratedAt, out var previous) && now <= previous) now = previous.AddMilliseconds(1);
        var generatedAt = now.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
        _state.LastGeneratedAt = generatedAt;
        var docs = capture.Documents.Select(d => (Key: d.Kind + ":" + d.Id, Doc: (OnlineDocument?)d)).ToList();
        docs.Add(("heartbeat", null));
        var practiceActive = capture.Practice is { ValueKind: JsonValueKind.Object } practice &&
            practice.TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.True;
        foreach (var (id, doc) in docs)
        {
            // Practice is carried by the heartbeat even if no event has changed.
            // Fingerprint the inactive state too so stopping practice clears the public display.
            var fingerprint = (doc?.Value.GetRawText() ?? capture.Practice?.GetRawText() ?? "") + "|" + capture.CurrentEventId + (doc is null ? capture.Video?.GetRawText() : "");
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            var periodic = doc is null ? !completedOnly || practiceActive : !completedOnly && doc.Heartbeat && !_eventReceipts.Contains(id);
            if (!force && !periodic && _state.Delivered.GetValueOrDefault(id) == hash && !_state.Pending.ContainsKey(id)) continue;
            var body = JsonSerializer.Serialize(new { schemaVersion = 1, localTrackId, generatedAt, currentEventId = capture.CurrentEventId,
                practice = capture.Practice, video = doc is null ? capture.Video : null,
                events = doc?.Kind == "event" ? new[] { doc.Value } : Array.Empty<JsonElement>(),
                series = doc?.Kind == "series" ? new[] { doc.Value } : Array.Empty<JsonElement>() }, OnlineSnapshotBuilder.Json);
            if (Encoding.UTF8.GetByteCount(body) > 2000000) throw new InvalidOperationException($"{id} exceeds the 2 MB upload limit. Other records remain queued; contact IMRC for a larger-event upload format.");
            _state.Pending[id] = new PendingOnlineUpload { Hash = hash, GeneratedAt = generatedAt, Body = body };
        }
        await SaveAsync();
    }
    public async Task<(string Id, string Name, string Slug)> RegisterAsync(string baseUrl, IMRCRaceControl.Models.TrackProfile track, string key, CancellationToken cancel = default)
    {
        var origin = ValidateBaseUrl(baseUrl);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "api/register"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content = new StringContent(OnlineTrackRegistration.BuildBody(track), Encoding.UTF8, "application/json");
        using var response = await SendMeteredAsync(request, cancel);
        if (response.StatusCode == HttpStatusCode.Conflict)
            throw new HttpRequestException("This UUID is already registered with another upload key. Contact shopimrc@gmail.com for recovery; its existing data is unchanged.");
        if (response.StatusCode == HttpStatusCode.Gone)
            throw new HttpRequestException("IMRC deleted this track. Contact shopimrc@gmail.com to restore registration.");
        var text = await response.Content.ReadAsStringAsync(cancel);
        EnsureSuccess(response, text);
        using var json = JsonDocument.Parse(text);
        var data = json.RootElement.GetProperty("data");
        var id = data.GetProperty("id").GetString();
        if (string.IsNullOrWhiteSpace(id)) throw new HttpRequestException("Registration response was incomplete. Click Register Track Online to retry safely.");
        return (id, data.GetProperty("name").GetString() ?? track.Name, OnlineTrackRegistration.ReadPublicSlug(data));
    }
    public async Task<string> TestAsync(string baseUrl, string trackId, string key, string localTrackId, CancellationToken cancel = default)
    {
        using var request = Request(baseUrl, trackId, "connection", key, JsonSerializer.Serialize(new { localTrackId }));
        using var response = await SendMeteredAsync(request, cancel);
        var text = await response.Content.ReadAsStringAsync(cancel);
        EnsureSuccess(response, text);
        using var json = JsonDocument.Parse(text);
        return json.RootElement.GetProperty("data").GetProperty("track").GetProperty("name").GetString() ?? trackId;
    }
    // Public track metadata uses no upload credential. Prefer the server's
    // editable slug to guessing one from the name or exposing the internal ID.
    public async Task<string> GetPublicTrackSlugAsync(string baseUrl, string trackId, CancellationToken cancel = default)
    {
        var origin = ValidateBaseUrl(baseUrl);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin, "api/v1/tracks/" + Uri.EscapeDataString(trackId)));
        using var response = await _http.SendAsync(request, cancel);
        var text = await response.Content.ReadAsStringAsync(cancel);
        EnsureSuccess(response, text);
        using var json = JsonDocument.Parse(text);
        return OnlineTrackRegistration.ReadPublicSlug(json.RootElement.GetProperty("data"));
    }
    public async Task<int> FlushAsync(string baseUrl, string trackId, string key, CancellationToken cancel = default, Func<bool>? shouldContinue = null)
    {
        var sent = 0;
        foreach (var item in _state.Pending.OrderBy(x => x.Value.GeneratedAt, StringComparer.Ordinal).ThenBy(x => x.Key).ToList())
        {
            if (shouldContinue is not null && !shouldContinue()) break;
            using var request = Request(baseUrl, trackId, "snapshot", key, item.Value.Body);
            using var response = await SendMeteredAsync(request, cancel);
            var text = await response.Content.ReadAsStringAsync(cancel);
            EnsureSuccess(response, text);
            _state.Delivered[item.Key] = item.Value.Hash;
            _state.Pending.Remove(item.Key);
            await SaveAsync();
            if (item.Key.StartsWith("event:", StringComparison.Ordinal)) _eventReceipts.Add(item.Key);
            sent++;
        }
        return sent;
    }
    // SQLite is the durable archive outbox; acknowledgement is persisted only
    // after the server confirms the exact stable stint IDs. A lost response
    // safely retries the same IDs (server must upsert by track + stint).
    public async Task<int> UploadPracticeArchiveAsync(string baseUrl,string trackId,string key,string localTrackId,
        IReadOnlyList<JsonElement> sessions,CancellationToken cancel=default, bool practicePaused=false)
    {
        if(practicePaused || sessions.Count==0)return 0;
        var batch=sessions.Take(50).ToList();
        string body;
        while(true)
        {
            body=JsonSerializer.Serialize(new {schemaVersion=1,localTrackId,sessions=batch},OnlineSnapshotBuilder.Json);
            if(Encoding.UTF8.GetByteCount(body)<=2_000_000)break;
            if(batch.Count==1)throw new InvalidOperationException("A practice session exceeds the server's 2 MB limit. It remains saved locally.");
            batch.RemoveAt(batch.Count-1);
        }
        using var request=Request(baseUrl,trackId,"practice/archive",key,body);
        using var response=await SendMeteredAsync(request,cancel);
        var text=await response.Content.ReadAsStringAsync(cancel);
        if(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            throw new HttpRequestException("Practice archive API is not available yet. Sessions remain saved locally.",null,response.StatusCode);
        EnsureSuccess(response,text);
        using var json=JsonDocument.Parse(text);
        var accepted=json.RootElement.GetProperty("data").GetProperty("acceptedIds").EnumerateArray()
            .Select(x=>x.GetString()).OfType<string>().ToHashSet();
        var requested=batch.Select(x=>x.GetProperty("id").GetString()!).ToHashSet();
        if(!requested.SetEquals(accepted))throw new HttpRequestException("Practice archive acknowledgement did not match the submitted sessions; retrying safely.");
        var previous=_state.PracticeArchiveDelivered.ToHashSet();
        _state.PracticeArchiveDelivered.UnionWith(requested);
        try { await SaveAsync(); }
        catch { _state.PracticeArchiveDelivered=previous; throw; }
        return requested.Count;
    }
    // Separate optional endpoint: never block legacy race or practice uploads.
    // Hash the canonical record payload, not timestamps, and acknowledge only after success.
    public async Task<bool> UploadTrackRecordsAsync(string baseUrl, string trackId, string key,
        string localTrackId, IReadOnlyList<TrackRecordClass> records, CancellationToken cancel = default, bool force = false, IReadOnlyList<TrackRecordDayGroup>? history = null)
    {
        var classes = records.OrderBy(c => c.Id, StringComparer.Ordinal).ThenBy(c => c.Format, StringComparer.Ordinal)
                .Select(c => new { classId = c.Id, className = c.Name, color = c.Color, format = c.Format,
                    records = c.Records.Take(3).Select(r => new { rank = r.Rank, driver = r.Driver,
                        laps = r.Laps, timeSeconds = r.Time.TotalSeconds, time = r.TimeDisplay,
                        date = r.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        eventName = r.Event }).ToArray() }).ToArray();
        string? historyFingerprint = null;
        string body;
        if (history is null) body=JsonSerializer.Serialize(new { schemaVersion=1,localTrackId,classes },OnlineSnapshotBuilder.Json);
        else
        {
            var days=history.OrderBy(c=>c.Id,StringComparer.Ordinal).ThenBy(c=>c.Format,StringComparer.Ordinal).ThenBy(c=>c.Date)
                .Select(c=>new {classId=c.Id,className=c.Name,color=c.Color,format=c.Format,
                    date=c.Date.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),
                    records=c.Records.Select(x=>new {rank=x.Record.Rank,driver=x.Record.Driver,driverKey=x.DriverKey,
                        laps=x.Record.Laps,timeSeconds=x.Record.Time.TotalSeconds,time=x.Record.TimeDisplay,
                        date=x.Record.Date.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),eventName=x.Record.Event}).ToArray()}).ToArray();
            historyFingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(days,OnlineSnapshotBuilder.Json))));
            body=JsonSerializer.Serialize(new {schemaVersion=1,localTrackId,classes,history=days,historyFingerprint},OnlineSnapshotBuilder.Json);
        }
        // Revision the fingerprint once for the 0.17.25 sync repair. Older draft
        // acknowledgements cannot suppress the initial authoritative backfill.
        // Future startups retain the new fingerprint and send only changed data.
        var hash = (history is null ? "records-v2:" : "records-v3:") + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
        if (!force && _state.TrackRecordsHash == hash)
        {
            if (_trackRecordsVerified) return false;
            if (await WebsiteRecordsMatchAsync(baseUrl, trackId, body, cancel))
            {
                _trackRecordsVerified = true;
                return false;
            }
        }
        // A manual request or website mismatch repairs a missing server snapshot,
        // even if the cached local fingerprint says it was delivered. Persist
        // the invalidation before sending so failure remains eligible for retry.
        if (_state.TrackRecordsHash == hash)
        {
            _state.TrackRecordsHash = "";
            try { await SaveAsync(); }
            catch { _state.TrackRecordsHash = hash; throw; }
        }
        if (Encoding.UTF8.GetByteCount(body) > 2_000_000)
            throw new InvalidOperationException("Track records exceed the upload limit.");
        // A lost acknowledgement can mean the server stored new data.
        // Re-verify if a subsequent local edit returns to the older fingerprint.
        _trackRecordsVerified = false;
        using var request = Request(baseUrl, trackId, "records", key, body);
        using var response = await SendMeteredAsync(request, cancel);
        var text = await response.Content.ReadAsStringAsync(cancel);
        EnsureSuccess(response, text);
        using var receipt = JsonDocument.Parse(text);
        if (!receipt.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("accepted", out var accepted) || accepted.ValueKind != JsonValueKind.True ||
            !data.TryGetProperty("schemaVersion", out var version) || version.GetInt32() != 1)
            throw new HttpRequestException("Track records were not acknowledged.");
        if (historyFingerprint is not null && (!data.TryGetProperty("historyFingerprint",out var confirmed) ||
            confirmed.ValueKind!=JsonValueKind.String || confirmed.GetString()!=historyFingerprint))
            throw new HttpRequestException("Track record history was not acknowledged.");
        var previous = _state.TrackRecordsHash;
        _state.TrackRecordsHash = hash;
        try { await SaveAsync(); }
        catch { _state.TrackRecordsHash = previous; throw; }
        _trackRecordsVerified = true;
        return true;
    }

    private async Task<bool> WebsiteRecordsMatchAsync(string baseUrl, string trackId, string expectedBody, CancellationToken cancel)
    {
        var origin = ValidateBaseUrl(baseUrl);
        // Read the public snapshot without transmitting the upload key. One
        // read on startup verifies the cached receipt; unchanged checks after
        // that require no network requests. A missing/empty website snapshot
        // is repaired with the authoritative local collection.
        using var response = await _http.GetAsync(new Uri(origin, "api/v1/tracks/" + Uri.EscapeDataString(trackId) + "/records"), cancel);
        var text = await response.Content.ReadAsStringAsync(cancel);
        EnsureSuccess(response, text);
        using var remote = JsonDocument.Parse(text);
        using var local = JsonDocument.Parse(expectedBody);
        if (!remote.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("schemaVersion", out var version)
            || version.ValueKind != JsonValueKind.Number || version.GetInt32() != 1
            || !data.TryGetProperty("classes", out var classes) || classes.ValueKind != JsonValueKind.Array)
            throw new HttpRequestException("Website records response was invalid.");
        return data.TryGetProperty("updatedAt", out var updated) && updated.ValueKind == JsonValueKind.String
            && JsonElement.DeepEquals(classes, local.RootElement.GetProperty("classes"))
            && (!local.RootElement.TryGetProperty("historyFingerprint",out var fingerprint) ||
                (data.TryGetProperty("historyFingerprint",out var remoteFingerprint) && JsonElement.DeepEquals(fingerprint,remoteFingerprint)));
    }
    private static HttpRequestMessage Request(string baseUrl, string trackId, string operation, string key, string body)
    {
        var origin = ValidateBaseUrl(baseUrl);
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "api/v1/tracks/" + Uri.EscapeDataString(trackId) + "/" + operation));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return request;
    }
    private static void EnsureSuccess(HttpResponseMessage response, string text)
    {
        if (response.IsSuccessStatusCode) return;
        var message = response.StatusCode switch {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Upload key rejected. Open Track Details and test the registered connection; contact IMRC for credential recovery if needed.",
            HttpStatusCode.Conflict => "Track identity or snapshot conflict. Use the correct track and keep only one race PC publishing to it.",
            HttpStatusCode.RequestEntityTooLarge => "Upload exceeds the server's 2 MB limit.",
            HttpStatusCode.TooManyRequests => "Hosting rate limit reached. Updates remain queued for retry.",
            _ => $"Upload failed (HTTP {(int)response.StatusCode}). Updates remain queued." };
        // Never copy a response body or credential into logs/UI.
        throw new HttpRequestException(message, null, response.StatusCode);
    }
    public void Dispose() => _http.Dispose();
}

