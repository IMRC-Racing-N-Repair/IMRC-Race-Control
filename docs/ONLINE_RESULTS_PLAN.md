# IMRC Live connection — v0.15.2

Implemented: anonymous one-click desktop UUID registration with private-key retry; administrator-only profile edits, key replacement and whole-track deletion with UUID blocking; opt-in HTTPS publishing, track-specific encrypted upload credentials, durable retry outbox, stable event/race IDs, public v1 read API and authoritative Series standings.

See the main README for pairing instructions, limits and verification. Full API specification and a TypeScript client for IMRC Setup Manager are in docs/IMRC_LIVE_API. The live reference is https://live.shopimrc.com/api-docs.

Next-stage features, not implemented: video, account-linked driver identities, remote setup writeback, multi-track Series publishing, owner-managed pairing reset and automatic cloud backups. Local scoring and SQLite remain authoritative.

## Race settings and Pace (v0.17.19)

The existing v1 snapshot POST and public event/live/race responses accept these
additive, optional fields. No change to schemaVersion, endpoint, authentication,
track identity or database is needed.

- Race: `raceFormat` is `"timed"` or `"laps"`. Timed races include
  `durationSeconds` (a positive number); lap races include `targetLaps` (a positive integer).
  Only the applicable length is transmitted. Active and just-finished races use the
  actual engine settings, including in-race changes. Completed races use the
  persisted engine settings; for older sessions without a saved override, the
  existing class qualifying/main duration is used when available, just as stored
  standings are rebuilt. Planned races use the saved session format, session
  duration override or class duration, and session lap target (with the same
  class-target fallback used at race start). Both classes in a combined on-track
  run use the same active engine settings. Unknown or invalid settings are omitted,
  not replaced by a fixed default.
- Driver: `pace` is the desktop projected laps/finish-time string (e.g.
  `45/4:58.381`) for live and completed rows. The average is calculated from actual
  scored full-lap durations at decoder precision, including a single completed
  lap; a tone-start baseline crossing is not a lap. Timed pace projects
  floor(duration / average), at least the completed lap count, multiplied by the
  average. Lap-target pace projects targetLaps × average. Times are formatted by
  RaceEngine.FormatElapsed (minutes:seconds.milliseconds). This remains a
  projection for completed races, not the actual result time. Combined races use
  mapped runtime car numbers for live rows/laps and original car numbers for
  saved results. The value is `"—"` when a projection is unavailable (no lap,
  inconsistent/missing lap records, or invalid configuration). Planned/skipped
  rows omit pace.
- Spectator clients should display the supplied string as-is; older records may
  omit any of these fields. Do not infer a five-minute duration or substitute
  laps completed for the uploaded pace.

See `IMRC_LIVE_API/openapi.json` and `IMRC_LIVE_API/imrc-live-client.ts`. Regression
checks assert the serialized snapshot and outgoing HTTP request body using a
mock server; they do not send requests to registered tracks.

## Website Connection settings (v0.17.21)

Open **Track Info → Track Details** and save the home track information.
**Register Track Online** creates the registration without a login, automatically
generates the upload key, saves it before sending the registration request, and
enables publishing after acknowledgement. For an already configured track the
existing key and registration identity are reused. **Test Connection** verifies
the saved connection without changing the key, registration or publishing pause.
The full clickable public page is displayed next to the registration button.
Use the actual optional `slug` returned by IMRC Live or read from
GET /api/v1/tracks/{trackId}; never fabricate a slug from the name or UUID.
If the slug is temporarily unavailable, retry on a successful connection/test.
No online ID, server-address input or upload key entry appears in the operator UI.
The separate local track website and permanent local ID are unchanged.

Open **Settings → Website Connection**, or click the globe next to the decoder
status. **Track Info / Register Track Online** navigates to Track Details.
Use **Apply Upload Settings** to save the frequency, mode, practice pause and
data limit. **Pause/Resume Publishing** controls all automatic uploads and never
removes stored public data. **Publish Now** bypasses cadence, not pause or budget.

Set **Uploading every N seconds** (1–600 whole seconds; default 1). Independently
check **Upload results after each race** to publish completed races and updated
Series standings rather than live race timing. Practice uses the selected
interval unless paused. Race completion requests the next one-second scheduler
poll; unchanged results are deduplicated. The globe is green when the last
connection succeeded, pulses during a transfer/test, orange when globally paused
or at the upload budget, and red when unconfigured or disconnected.

Practice history backfill is automatic for a connected publishing track. Old
unassigned practice sessions are assigned once to the authenticated home venue;
previously tagged other-venue sessions remain separate. Saved sessions are
uploaded in small acknowledged batches with stable stint IDs and venue-local
date grouping, followed by newly completed sessions. Registration/uploading
makes driver display names, transponder numbers and lap history public.
**Pause practice uploads** suppresses both live practice driver/lap data and
archive batches without stopping race/Series publishing. Local sessions continue
to be saved; resuming uploads catches up all unacknowledged sessions. Previously
published sessions stay public, and acknowledged IDs, the data meter and
retry semantics are retained. Existing profiles default to this automatic
behavior even when the previous archive opt-in was off.

### Local credential recovery

The existing database value remains Windows-current-user DPAPI ciphertext.
Race Control also keeps an encrypted JSON recovery record in
`%LOCALAPPDATA%\IMRC Racing N Repair\Race Control\Data\OnlineConnection\<local-track-uuid>.json`.
It is written automatically from the saved credential (including existing
registrations), not exposed in the UI or written to the upload outbox.
The ciphertext is only recoverable by the same Windows user; do not share the
file or decoded key. Use the original Windows account and Windows PowerShell
only when the owner needs to recover the key:

```powershell
$dir = Join-Path $env:LOCALAPPDATA 'IMRC Racing N Repair\Race Control\Data\OnlineConnection'
Get-ChildItem $dir -Filter '*.json'
# Replace <filename> with the correct recovery record shown above.
$record = Get-Content (Join-Path $dir '<filename>.json') -Raw | ConvertFrom-Json
Add-Type -AssemblyName System.Security
$bytes = [Convert]::FromBase64String($record.ProtectedUploadKey)
[Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect(
    $bytes, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser))
```

Do not paste the recovered credential into support messages or save it as plain
text. If the Windows account or PC was lost, work with IMRC for a key rotation.
The same server registration/connection endpoints, authentication and track data
remain unchanged.
