using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Automation;
using IMRCRaceControl.Controls;
using IMRCRaceControl.Models;
using IMRCRaceControl.Core;
using IMRCRaceControl.Services;
namespace IMRCRaceControl;
public partial class MainWindow
{
    private readonly DispatcherTimer _onlineTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private OnlinePublisher? _onlinePublisher;
    private string _onlineScope = "";
    private bool _onlineBusy, _onlinePolicySaving;
    private readonly CancellationTokenSource _onlineCancel = new();
    private readonly OnlineUploadSchedule _onlineSchedule = new();
    private WebsiteConnectionPanel? _onlinePanel;
    private bool _onlineConnected, _onlineTransferring, _onlineConnecting, _onlineConnectionFailed;
    private WebsiteConnectionState? _headerWebsiteState;
    private DateTimeOffset _nextPracticeArchiveAttempt, _nextPublicTrackLookup, _nextTrackRecordsAttempt, _trackRecordsRetryAt;
    private string PracticeArchiveScope(OnlinePublishingSettings s) => s.BaseUrl.TrimEnd('/') + "|" + s.OnlineTrackId + "|" + _settings.Track.Id;

    private void InitializeOnlinePublishing()
    {
        _onlinePanel = new WebsiteConnectionPanel();
        _onlinePanel.OnlineApplyButton.Click += ApplyOnlineData_Click;
        _onlinePanel.OnlineResetMeterButton.Click += ResetOnlineMeter_Click;
        _onlinePanel.OnlinePublishButton.Click += PublishOnlineNow_Click;
        _onlinePanel.OnlinePauseButton.Click += ToggleOnlinePublishing_Click;
        ReadSavedOnlineSettingsIntoPanel();
        UpdateOnlineMeter();
        UpdatePracticeArchiveStatus();
        SetOnlineStatus(_settings.OnlinePublishing.Enabled ? "Publishing enabled. First synchronization will start shortly." : "Publishing off. Local scoring is independent of the website.");
        if (!_previewOnly && !TrySaveOnlineRecovery())
            SetOnlineStatus("Connection settings retained. The encrypted local recovery file could not be written.");
        UpdateWebsiteIndicator();
        _onlineTimer.Tick += async (_, _) => await PublishOnlineAsync();
        _onlineTimer.Start();
    }
    private void OpenOnlineTrackDetails()
    {
        MainTabs.SelectedItem = TrackInfoTab;
        TrackInfoTabs.SelectedItem = TrackDetailsTab;
        UpdateOnlineRegistrationControls();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => TrackOnlineRegistrationSection.BringIntoView()));
    }
    private void SetOnlineStatus(string message)
    {
        if (_onlinePanel is not null) _onlinePanel.OnlineStatusText.Text = message;
        TrackOnlineStatusText.Text = message;
    }
    private void UpdateOnlineRegistrationControls()
    {
        var settings = _settings.OnlinePublishing;
        var configured = settings.IsConfiguredForTrack(_settings.Track.Id);
        var address = configured ? OnlineTrackRegistration.PublicPageUrl(settings.BaseUrl, settings.PublicTrackSlug) : null;
        OnlineTrackPageText.Text = address ?? (configured ? "Track page available after a successful connection test." : "Track page available after registration.");
        OnlineTrackPageLink.IsEnabled = address is not null;
        OnlineTestConnectionButton.IsEnabled = configured && !_onlineConnecting;
        OnlineRegisterButton.IsEnabled = !_onlineConnecting;
        if (_onlinePanel is not null)
        {
            _onlinePanel.OnlinePauseButton.Content = settings.Enabled ? "PAUSE PUBLISHING" : "RESUME PUBLISHING";
            _onlinePanel.OnlinePauseButton.IsEnabled = configured || settings.Enabled;
            _onlinePanel.OnlinePublishButton.IsEnabled = configured && settings.Enabled;
        }
    }
    private void ReadSavedOnlineSettingsIntoPanel()
    {
        if (_onlinePanel is null) return;
        var saved = _settings.OnlinePublishing;
        _onlinePanel.OnlineLimitText.Text = saved.UploadLimitMb.ToString();
        _onlinePanel.OnlineIntervalText.Text = saved.UploadIntervalSeconds.ToString();
        _onlinePanel.OnlineCompletedOnlyCheck.IsChecked = saved.CompletedRacesOnly;
        _onlinePanel.OnlinePausePracticeCheck.IsChecked = saved.PracticeUploadsPaused;
        UpdateOnlineRegistrationControls();
    }
    private bool TrySaveOnlineRecovery()
    {
        try
        {
            OnlineConnectionRecovery.Save(Path.Combine(ApplicationDataPaths.DataDirectory, "OnlineConnection"),
                _settings.OnlinePublishing, _settings.Track.Id);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The encrypted key is still in the authoritative settings database.
            return false;
        }
    }
    private async Task RefreshPublicTrackPageAsync(OnlinePublishingSettings settings, OnlinePublisher publisher, bool force = false)
    {
        if (!force && DateTimeOffset.UtcNow < _nextPublicTrackLookup) return;
        _nextPublicTrackLookup = DateTimeOffset.UtcNow.AddMinutes(1);
        try
        {
            var slug = await publisher.GetPublicTrackSlugAsync(settings.BaseUrl, settings.OnlineTrackId, _onlineCancel.Token);
            if (string.IsNullOrWhiteSpace(slug) || !ReferenceEquals(settings, _settings.OnlinePublishing)) return;
            if (slug != settings.PublicTrackSlug)
            {
                var previous = settings.PublicTrackSlug;
                settings.PublicTrackSlug = slug;
                try { await CaptureAndSaveSettingsAsync(reportFailureToCaller: true); }
                catch { settings.PublicTrackSlug = previous; throw; }
            }
            _nextPublicTrackLookup = DateTimeOffset.MaxValue;
        }
        catch (Exception)
        {
            // Optional public metadata must not fail an authenticated connection
            // or interrupt race uploads. Retry later and retain the last known URL.
        }
        finally { UpdateOnlineRegistrationControls(); }
    }
    private bool WebsiteLimitBlocked()
    {
        // A budget exactly exhausted is paused even before the next request.
        var pub = _onlinePublisher;
        return pub is not null && (pub.LimitBlocked || pub.UploadLimitBytes > 0 && pub.UploadedBytes >= pub.UploadLimitBytes);
    }
    private void UpdateWebsiteIndicator()
    {
        var settings = _settings.OnlinePublishing;
        var configured = settings.IsConfiguredForTrack(_settings.Track.Id);
        UpdateOnlineRegistrationControls();
        var limited = WebsiteLimitBlocked();
        var state = WebsiteConnectionIndicator.Resolve(configured, settings.Enabled, _onlineConnected, _onlineTransferring, limited, _onlineConnecting, _onlineConnectionFailed);
        var status = state switch
        {
            WebsiteConnectionState.Uploading => _onlineConnecting ? "Connecting to IMRC Live…" : "Uploading to IMRC Live…",
            WebsiteConnectionState.Ready => "Connected • " + UploadModeDescription(settings),
            WebsiteConnectionState.Paused => limited ? "Publishing paused • data limit reached" : "Publishing paused",
            _ => configured ? "Not connected • waiting for a successful connection" : "Not connected • open Website Connection"
        };
        HeaderWebsiteButton.ToolTip = status + " — click to open Website Connection.";
        AutomationProperties.SetName(HeaderWebsiteButton, "Website connection: " + status);
        if (_headerWebsiteState == state) return;
        _headerWebsiteState = state;
        HeaderWebsiteIcon.Foreground = new SolidColorBrush(state switch
        {
            WebsiteConnectionState.Ready or WebsiteConnectionState.Uploading => Color.FromRgb(53, 199, 111),
            WebsiteConnectionState.Paused => Color.FromRgb(255, 149, 50),
            _ => Color.FromRgb(229, 59, 59)
        });
        HeaderWebsiteIcon.BeginAnimation(UIElement.OpacityProperty, null);
        HeaderWebsiteIcon.Opacity = 1;
        if (state == WebsiteConnectionState.Uploading)
            HeaderWebsiteIcon.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(500))
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
    }
    private void SetOnlineTransferring(bool transferring)
    {
        _onlineTransferring = transferring;
        UpdateWebsiteIndicator();
    }
    private bool _manualRecords;
    // A recalled result or continuous practice does not constitute an active scored race.
    private bool CanSyncTrackRecords => _recallMode || _practiceActive || _raceEngine.PracticeMode ||
        _raceEngine.State is not (RaceState.Armed or RaceState.Running or RaceState.TimeExpired);
    private async void SyncRecords_Click(object sender, RoutedEventArgs e)
    {
        var settings = _settings.OnlinePublishing;
        if (!settings.Enabled || !settings.IsConfiguredForTrack(_settings.Track.Id) || WebsiteLimitBlocked())
        {
            TrackRecordsSyncStatus.Text = "Check the track connection, upload limit and publishing settings first.";
            return;
        }
        _manualRecords = true;
        TrackRecordsSyncStatus.Text = CanSyncTrackRecords
            ? "Track records queued for a full resend."
            : "Track records queued; will resend when the current race ends.";
        await PublishOnlineAsync();
    }
    private string? _lastLineupSignature;
    private void RequestLineupSnapshotIfChanged()
    {
        if (_onlinePanel is null || !_settings.OnlinePublishing.Enabled || _closing)
        {
            _lastLineupSignature = null;
            return;
        }
        var signature = OnlineSnapshotBuilder.LineupSignature(_settings.Track, Events, _activeEvent?.Id);
        if (signature == _lastLineupSignature) return;
        _lastLineupSignature = signature;
        // Pull the next normal snapshot forward; retry backoff, upload limits
        // and local scoring remain under the existing publisher's control.
        _onlineSchedule.RequestSnapshot();
    }

    // User edits/imports/deletions trigger a check after saving. The existing
    // record fingerprint suppresses unchanged uploads. Never interrupt scoring
    // or bypass network retry backoff for automatic requests.
    private void RequestTrackRecordsCheck()
    {
        if (_onlinePanel is null || !_settings.OnlinePublishing.Enabled || _closing) return;
        var soon = DateTimeOffset.UtcNow.AddSeconds(2);
        if (soon < _nextTrackRecordsAttempt) _nextTrackRecordsAttempt = soon;
    }

    private void RequestCompletedRaceUpload()
    {
        _nextTrackRecordsAttempt = DateTimeOffset.MinValue;
        if (_onlinePanel is null || !_settings.OnlinePublishing.Enabled || !_settings.OnlinePublishing.CompletedRacesOnly || _closing) return;
        _onlineSchedule.RequestSnapshot();
        // The one-second dispatcher poll picks up the completed result without
        // adding snapshot or HTTP work to the race-finalization path.
    }
    private OnlinePublisher GetPublisher(OnlinePublishingSettings settings)
    {
        var scope = settings.BaseUrl + "|" + settings.OnlineTrackId + "|" + _settings.Track.Id;
        if (_onlinePublisher is null || scope != _onlineScope)
        {
            _onlinePublisher?.Dispose();
            _onlinePublisher = new OnlinePublisher(Path.Combine(ApplicationDataPaths.DataDirectory, "OnlineOutbox"), scope);
            _onlineScope = scope;
            _onlineConnected = false;
            _onlineConnectionFailed = false;
            _nextPublicTrackLookup = DateTimeOffset.MinValue;
            _nextTrackRecordsAttempt = DateTimeOffset.MinValue;
            _trackRecordsRetryAt = DateTimeOffset.MinValue;
            _nextPracticeArchiveAttempt = DateTimeOffset.MinValue;
        }
        _onlinePublisher.UploadLimitBytes = checked(Math.Max(0, settings.UploadLimitMb) * 1_000_000L);
        return _onlinePublisher;
    }
    private async void TestOnlineConnection_Click(object sender, RoutedEventArgs e)
    {
        if (_onlineBusy || _onlinePolicySaving) { SetOnlineStatus("Please wait for the current upload or connection attempt."); return; }
        var settings = _settings.OnlinePublishing;
        if (!settings.IsConfiguredForTrack(_settings.Track.Id))
        { SetOnlineStatus("Save your Track Details and register the track online first."); return; }
        _onlineBusy = true;
        _onlineConnecting = true;
        UpdateWebsiteIndicator();
        try
        {
            SetOnlineStatus("Testing secure connection…");
            var publisher = GetPublisher(settings);
            var name = await publisher.TestAsync(settings.BaseUrl, settings.OnlineTrackId,
                OnlineSecret.Unprotect(settings.ProtectedUploadKey), _settings.Track.Id, _onlineCancel.Token);
            // Preserve the existing identity and key, even when publishing is paused.
            await RefreshPublicTrackPageAsync(settings, publisher, force: true);
            _onlineConnected = true;
            _onlineConnectionFailed = false;
            var recoverySaved = TrySaveOnlineRecovery();
            SetOnlineStatus($"Connected to {name}. " + (settings.Enabled ? "Publishing is enabled." : "Publishing is paused.") +
                (recoverySaved ? "" : " The encrypted recovery file could not be written."));
        }
        catch (OperationCanceledException) { _onlineConnected = false; _onlineConnectionFailed = true; SetOnlineStatus("Connection timed out or was cancelled. Try again."); }
        catch (Exception ex) { _onlineConnected = false; _onlineConnectionFailed = true; SetOnlineStatus("Connection failed: " + ex.Message); }
        finally { _onlineBusy = false; _onlineConnecting = false; UpdateOnlineMeter(); UpdatePracticeArchiveStatus(); UpdateWebsiteIndicator(); }
    }
    private async void ToggleOnlinePublishing_Click(object sender, RoutedEventArgs e)
    {
        var settings = _settings.OnlinePublishing;
        if (_onlinePolicySaving || _onlineConnecting || _onlineBusy && !settings.Enabled)
        { SetOnlineStatus("Wait for the current upload or connection attempt to finish."); return; }
        if (!settings.Enabled && !settings.IsConfiguredForTrack(_settings.Track.Id))
        { SetOnlineStatus("Register this track in Track Info → Track Details first."); return; }
        var previous = settings.Enabled;
        _onlinePolicySaving = true;
        settings.Enabled = !previous;
        _onlineConnectionFailed = false;
        UpdateWebsiteIndicator();
        UpdatePracticeArchiveStatus();
        try
        {
            await CaptureAndSaveSettingsAsync(reportFailureToCaller: true);
            _onlineSchedule.Reset();
            _nextPracticeArchiveAttempt = DateTimeOffset.MinValue;
            SetOnlineStatus(settings.Enabled ? "Publishing resumed. " + UploadModeDescription(settings) :
                "Publishing paused. Any current request may finish; stored public results remain available.");
        }
        catch (Exception ex)
        {
            settings.Enabled = previous;
            SetOnlineStatus("Publishing setting not saved: " + ex.Message);
        }
        finally { _onlinePolicySaving = false; UpdatePracticeArchiveStatus(); UpdateWebsiteIndicator(); }
        if (settings.Enabled) await PublishOnlineAsync(true);
    }
    private async void PublishOnlineNow_Click(object sender, RoutedEventArgs e) => await PublishOnlineAsync(true);
    private async void RegisterOnlineTrack_Click(object sender, RoutedEventArgs e)
    {
        if (_onlineBusy || _onlinePolicySaving) { SetOnlineStatus("Please wait for the current upload or connection attempt."); return; }
        _onlineBusy = true;
        var registered = false;
        try
        {
            var previous = _settings.OnlinePublishing;
            var baseUrl = OnlinePublisher.ValidateBaseUrl(previous.BaseUrl).GetLeftPart(UriPartial.Authority);
            OnlineTrackRegistration.BuildBody(_settings.Track); // Validate saved local details before changing credentials.
            var sameTrack = previous.IsConfiguredForTrack(_settings.Track.Id) &&
                string.Equals(previous.BaseUrl.TrimEnd('/'), baseUrl, StringComparison.OrdinalIgnoreCase);
            var candidate = new OnlinePublishingSettings {
                BaseUrl = baseUrl, OnlineTrackId = sameTrack ? previous.OnlineTrackId : _settings.Track.Id,
                RegistrationTrackUuid = _settings.Track.Id, Enabled = false,
                CompletedRacesOnly = previous.CompletedRacesOnly, UploadLimitMb = previous.UploadLimitMb,
                UploadIntervalSeconds = previous.UploadIntervalSeconds, PracticeUploadsPaused = previous.PracticeUploadsPaused,
                PracticeArchiveScope = sameTrack ? previous.PracticeArchiveScope : "",
                PublicTrackSlug = sameTrack ? previous.PublicTrackSlug : "",
                ProtectedUploadKey = sameTrack ? previous.ProtectedUploadKey :
                    OnlineSecret.Protect(Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)))
            };
            // Save BEFORE sending: lost responses and app restarts reuse the same private key.
            _onlineConnecting = true;
            UpdateWebsiteIndicator();
            _settings.OnlinePublishing = candidate;
            try { await CaptureAndSaveSettingsAsync(reportFailureToCaller: true); }
            catch { _settings.OnlinePublishing = previous; throw; }
            TrySaveOnlineRecovery();
            SetOnlineStatus("Registering this track and connecting publishing…");
            var result = await GetPublisher(candidate).RegisterAsync(baseUrl, _settings.Track,
                OnlineSecret.Unprotect(candidate.ProtectedUploadKey), _onlineCancel.Token);
            candidate.OnlineTrackId = result.Id;
            if (!string.IsNullOrWhiteSpace(result.Slug)) candidate.PublicTrackSlug = result.Slug;
            candidate.Enabled = true;
            try { await CaptureAndSaveSettingsAsync(reportFailureToCaller: true); }
            catch { candidate.Enabled = false; throw; }
            var recoverySaved = TrySaveOnlineRecovery();
            // Some registration responses omit the public slug. Read the current
            // server-assigned slug separately; never construct a URL from the UUID.
            var publisher = GetPublisher(candidate);
            if (string.IsNullOrWhiteSpace(result.Slug)) await RefreshPublicTrackPageAsync(candidate, publisher, force: true);
            else _nextPublicTrackLookup = DateTimeOffset.MaxValue;
            _onlineSchedule.Reset(); _onlineConnected = true; _onlineConnectionFailed = false;
            SetOnlineStatus($"{result.Name} is registered. Publishing is enabled; no sign-in is needed." +
                (recoverySaved ? "" : " The encrypted recovery file could not be written."));
            registered = true;
        }
        catch (OperationCanceledException) { if (_onlineConnecting) { _onlineConnected = false; _onlineConnectionFailed = true; } SetOnlineStatus("Registration timed out. Click REGISTER TRACK ONLINE again; the saved key makes retries safe."); }
        catch (Exception ex) { if (_onlineConnecting) { _onlineConnected = false; _onlineConnectionFailed = true; } SetOnlineStatus("Registration not completed: " + ex.Message); }
        finally { _onlineBusy = false; _onlineConnecting = false; ReadSavedOnlineSettingsIntoPanel(); UpdateOnlineMeter(); UpdatePracticeArchiveStatus(); UpdateWebsiteIndicator(); }
        if (registered) await PublishOnlineAsync(true);
    }
    private void OpenOnlineTrack_Click(object sender, RoutedEventArgs e)
    {
        var settings = _settings.OnlinePublishing;
        var url = settings.IsConfiguredForTrack(_settings.Track.Id) ?
            OnlineTrackRegistration.PublicPageUrl(settings.BaseUrl, settings.PublicTrackSlug) : null;
        if (url is null) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { SetOnlineStatus(ex.Message); }
    }
    private async Task PublishOnlineAsync(bool force = false)
    {
        if (_onlinePanel is null || _onlineBusy || _onlinePolicySaving || _assigningHistoricalTrack || _closing || !_settings.OnlinePublishing.Enabled) return;
        var settings = _settings.OnlinePublishing;
        var now = DateTimeOffset.UtcNow;
        if (!settings.IsConfiguredForTrack(_settings.Track.Id)) return;
        var practiceActive = settings.LivePracticeActive(_practiceActive);
        var snapshotDue = _onlineSchedule.SnapshotDue(settings, now, force, practiceActive);
        var archiveDue = settings.CanPublishPractice(_settings.Track.Id) &&
            (force || now >= _nextPracticeArchiveAttempt && !_onlineSchedule.WaitingForRetry(now));
        // Avoid enumerating the history while the timing loop is scoring a race.
        var recordsDue = (_manualRecords || force || now >= _nextTrackRecordsAttempt && now >= _trackRecordsRetryAt) && CanSyncTrackRecords;
        if ((!snapshotDue && !archiveDue && !recordsDue) || !force && WebsiteLimitBlocked()) return;
        _onlineBusy = true;
        try
        {
            var publisher = GetPublisher(settings);
            var key = OnlineSecret.Unprotect(settings.ProtectedUploadKey);
            if (recordsDue && !WebsiteLimitBlocked())
            {
                var resend = _manualRecords;
                _manualRecords = false;
                await PublishTrackRecordsAsync(settings, publisher, key, resend);
                if (!settings.Enabled || _onlinePolicySaving || _assigningHistoricalTrack || _closing || WebsiteLimitBlocked() ||
                    !ReferenceEquals(publisher, GetPublisher(_settings.OnlinePublishing))) return;
            }
            if (snapshotDue)
            {
                _onlineSchedule.Started(settings, now, practiceActive);
                var capture = OnlineSnapshotBuilder.Capture(_settings.Track, Events, SeriesDefinitions, Drivers, Classes,
                    _activeEvent?.Id, _loadedSession?.Id, _raceEngine.State, _raceEngine.GetStandings(DateTimeOffset.Now),
                    _raceEngine.Laps, !_recallMode && !_practiceActive && !_raceEngine.PracticeMode, settings.CompletedRacesOnly, _raceEngine.TimingSettings);
                capture = capture with { Video = StreamForTrack(), Practice = OnlineSnapshotBuilder.CapturePractice(practiceActive, PracticeCards, now) };
                await publisher.CaptureAsync(capture, _settings.Track.Id, force, settings.CompletedRacesOnly, settings.PracticeUploadsPaused);
                if (!settings.Enabled) return;
                if (publisher.PendingCount > 0)
                {
                    SetOnlineTransferring(true);
                    await publisher.FlushAsync(settings.BaseUrl, settings.OnlineTrackId, key, _onlineCancel.Token, () => _settings.OnlinePublishing.Enabled && !_onlinePolicySaving && !_assigningHistoricalTrack);
                    if (!settings.Enabled) return;
                    _onlineConnected = true; _onlineConnectionFailed = false;
                    SetOnlineStatus($"Published at {DateTime.Now:T}. {capture.Documents.Count} event/Series records checked. " +
                        $"{capture.ExcludedEvents} events excluded (not assigned to this track); {capture.ExcludedSeries} multi-track Series excluded.");
                }
                else if (!_onlineConnected)
                {
                    // After an app restart, an unchanged results-only outbox has
                    // no traffic. Verify the configured connection once, not every poll.
                    SetOnlineTransferring(true);
                    await publisher.TestAsync(settings.BaseUrl, settings.OnlineTrackId, key, _settings.Track.Id, _onlineCancel.Token);
                    if (!settings.Enabled) return;
                    _onlineConnected = true; _onlineConnectionFailed = false;
                    SetOnlineStatus("Connected. " + UploadModeDescription(settings));
                }
                _onlineSchedule.Succeeded();
                if (_onlineConnected && settings.Enabled && !_onlinePolicySaving && !_assigningHistoricalTrack)
                    await RefreshPublicTrackPageAsync(settings, publisher);
                SetOnlineTransferring(false);
            }
            if (_onlineConnected && !_onlinePolicySaving && !_assigningHistoricalTrack && settings.CanPublishPractice(_settings.Track.Id) && archiveDue && !WebsiteLimitBlocked())
                await PublishPracticeArchiveAsync(settings,publisher,key);

        }
        catch (OnlineUploadLimitException ex)
        {
            SetOnlineStatus(ex.Message + " Local scoring continues; results remain saved.");
        }
        catch (Exception ex)
        {
            _onlineConnected = false; _onlineConnectionFailed = true;
            var seconds = _onlineSchedule.Failed(DateTimeOffset.UtcNow);
            SetOnlineStatus($"Online update pending ({_onlinePublisher?.PendingCount ?? 0}). {ex.Message} Retry in {seconds}s. Local scoring continues.");
        }
        finally
        {
            _onlineBusy = false;
            SetOnlineTransferring(false);
            if (!settings.Enabled)
            {
                SetOnlineStatus("Publishing paused. Pending updates are retained.");
                UpdatePracticeArchiveStatus();
            }
            UpdateOnlineMeter();
            UpdateWebsiteIndicator();
        }
    }
    private async Task PublishTrackRecordsAsync(OnlinePublishingSettings settings, OnlinePublisher publisher, string key, bool resend)
    {
        _nextTrackRecordsAttempt = DateTimeOffset.UtcNow.AddMinutes(1);
        try
        {
            TrackRecordsSyncStatus.Text = "Checking track records…";
            var records = TrackRecords.Calculate(_settings.Track, Events, Classes, 3,
                includeUnracedClasses: false, includeMains: _settings.AllowMainsTrackRecords);
            var history = TrackRecords.CalculateHistory(_settings.Track, Events, Classes, _settings.AllowMainsTrackRecords);
            var count = records.Sum(group => group.Records.Count);
            var description = $"{count} record(s) in {records.Count} class/format group(s); history for {history.Select(g=>g.Date).Distinct().Count()} race date(s) for {_settings.Track.Name}.";
            var changed = await publisher.UploadTrackRecordsAsync(settings.BaseUrl, settings.OnlineTrackId, key,
                _settings.Track.Id, records, _onlineCancel.Token, force: resend, history: history);
            _trackRecordsRetryAt = DateTimeOffset.MinValue;
            if (count == 0)
            {
                 var trackId = _settings.Track.Id;
                var shortId = trackId.Length>8 ? trackId[^8..] : trackId;
                TrackRecordsSyncStatus.Text = $"No eligible podium records for online track {_settings.Track.Name} (ID …{shortId}). " +
                    TrackRecords.DescribeHistory(_settings.Track.Id, Events, _settings.AllowMainsTrackRecords) +
                    " The website records collection is empty. Open Track Records → ASSIGN HISTORICAL EVENTS if those events belong to this venue.";
            }
            else
                TrackRecordsSyncStatus.Text = (changed ? $"Track records synchronized at {DateTime.Now:t}. " :
                    $"Track records unchanged at {DateTime.Now:t}. ") + description;
        }
        catch (Exception ex)
        {
            TrackRecordsSyncStatus.Text = WebsiteLimitBlocked()
                ? "Track records pending. Upload limit reached."
                : ex is System.Net.Http.HttpRequestException http && http.StatusCode is { } code
                    ? $"Track records pending (HTTP {(int)code}). Retrying in two minutes."
                     : ex is InvalidOperationException && ex.Message.Contains("upload limit")
                    ? "Track record history exceeds the upload size limit. Local records remain saved; website records are unchanged."
                    : "Track records pending (connection or local data error). Retrying in two minutes.";
            // Optional records endpoint must never interrupt race or practice publishing.
            _trackRecordsRetryAt = DateTimeOffset.UtcNow.AddMinutes(2);
            _nextTrackRecordsAttempt = _trackRecordsRetryAt;
        }
    }
    private void UpdatePracticeArchiveStatus()
    {
        if (_onlinePanel is null) return;
        var settings = _settings.OnlinePublishing;
        _onlinePanel.OnlinePracticeArchiveStatusText.Text = settings.PracticeUploadsPaused
            ? "Practice uploads paused. New sessions are saved locally for automatic catch-up."
            : !settings.IsConfiguredForTrack(_settings.Track.Id)
                ? "Register the track to begin automatic practice history backfill."
                : !settings.Enabled ? "Practice history will synchronize when website publishing resumes."
                : "Automatic practice backfill enabled. Saved sessions and new completed sessions upload without duplicates.";
    }
    private async Task PublishPracticeArchiveAsync(OnlinePublishingSettings settings,OnlinePublisher publisher,string key)
    {
        _nextPracticeArchiveAttempt=DateTimeOffset.UtcNow.AddSeconds(10);
        try
        {
            // Legacy sessions had no venue assignment. Assign once to the
            // authenticated home venue; never change sessions tagged to another track.
            if (_onlinePolicySaving || _assigningHistoricalTrack || !settings.CanPublishPractice(_settings.Track.Id) || !_onlineConnected) return;
            var scope = PracticeArchiveScope(settings);
            if (settings.PracticeArchiveScope != scope)
            {
                await _practiceHistoryService.AssignLegacyTrackAsync(_settings.Track);
                var previous = settings.PracticeArchiveScope;
                settings.PracticeArchiveScope = scope;
                try { await CaptureAndSaveSettingsAsync(reportFailureToCaller: true); }
                catch { settings.PracticeArchiveScope = previous; throw; }
            }
            if (_onlinePolicySaving || _assigningHistoricalTrack || !settings.CanPublishPractice(_settings.Track.Id)) return;
            var rows=await _practiceHistoryService.LoadArchiveCandidatesAsync(_settings.Track.Id,publisher.PracticeArchiveDelivered);
            if(rows.Count==0){_onlinePanel!.OnlinePracticeArchiveStatusText.Text=$"Practice history synchronized. {publisher.PracticeArchiveDelivered.Count} sessions acknowledged.";return;}
            var sessions=new List<System.Text.Json.JsonElement>();
            foreach(var row in rows)
            {
                var laps=await _practiceHistoryService.LoadLapsAsync(row.StintId);
                if(laps.Count!=row.LapCount)throw new InvalidOperationException("A saved practice session has incomplete lap history. It remains local.");
                sessions.Add(OnlineSnapshotBuilder.CapturePracticeArchive(row,laps));
            }
            if (_onlinePolicySaving || _assigningHistoricalTrack || !settings.CanPublishPractice(_settings.Track.Id)) return;
            SetOnlineTransferring(true);
            await publisher.UploadPracticeArchiveAsync(settings.BaseUrl,settings.OnlineTrackId,key,_settings.Track.Id,sessions,_onlineCancel.Token, practicePaused: settings.PracticeUploadsPaused);
            _onlinePanel!.OnlinePracticeArchiveStatusText.Text=$"Practice history: {publisher.PracticeArchiveDelivered.Count} sessions acknowledged. Checking for more saved sessions.";
        }
        catch(Exception ex)
        {
            _nextPracticeArchiveAttempt=DateTimeOffset.UtcNow.AddSeconds(60);
            _onlinePanel!.OnlinePracticeArchiveStatusText.Text="Practice history pending. "+ex.Message+" Existing live publishing continues.";
        }
    }

    private static string UploadModeDescription(OnlinePublishingSettings settings)
    {
        var interval = $"{settings.UploadIntervalSeconds} {(settings.UploadIntervalSeconds == 1 ? "second" : "seconds")}";
        var races = settings.CompletedRacesOnly ? "Race results after each race" : $"Races uploading every {interval}";
        var practice = settings.PracticeUploadsPaused ? "practice uploads paused" : $"practice every {interval}";
        return $"{races} • {practice} • automatic line-ups and track records";
    }
    private void ReadOnlineDataOptions(OnlinePublishingSettings target)
    {
        if (!long.TryParse(_onlinePanel!.OnlineLimitText.Text, out var limit) || limit < 0 || limit > 1_000_000_000)
            throw new ArgumentException("Enter a whole-number data limit in MB (0 = unlimited).");
        var completedOnly = _onlinePanel!.OnlineCompletedOnlyCheck.IsChecked == true;
        if (!int.TryParse(_onlinePanel!.OnlineIntervalText.Text, out var interval) ||
            interval is < OnlinePublishingSettings.MinimumUploadIntervalSeconds or > OnlinePublishingSettings.MaximumUploadIntervalSeconds)
            throw new ArgumentException("Enter a whole-number upload interval from 1 to 600 seconds.");
        target.UploadLimitMb = limit;
        target.CompletedRacesOnly = completedOnly;
        target.UploadIntervalSeconds = interval;
        target.PracticeUploadsPaused = _onlinePanel!.OnlinePausePracticeCheck.IsChecked == true;
    }
    private void UpdateOnlineMeter()
    {
        if (_onlinePanel is null) return;
        try
        {
            var pub = GetPublisher(_settings.OnlinePublishing);
            var limit = _settings.OnlinePublishing.UploadLimitMb;
            var used = pub.UploadedBytes / 1_000_000d;
            _onlinePanel!.OnlineUsageText.Text = $"{used:N3} MB uploaded" + (limit > 0 ? $" / {limit:N0} MB limit" : " • Unlimited") +
                $" • Since {pub.MeterStartedAt.ToLocalTime():g}" + (WebsiteLimitBlocked() ? " • PAUSED AT LIMIT" : "");
            _onlinePanel!.OnlineUsageBar.Value = limit > 0 ? Math.Min(100, used / limit * 100) : 0;
        }
        catch (Exception ex) { _onlinePanel!.OnlineUsageText.Text = "Usage meter unavailable: " + ex.Message; }
    }
    private async void ApplyOnlineData_Click(object sender, RoutedEventArgs e)
    {
        if (_onlinePolicySaving || _onlineConnecting) { SetOnlineStatus("Please wait for the current connection or settings change."); return; }
        var requested = new OnlinePublishingSettings();
        try { ReadOnlineDataOptions(requested); }
        catch (ArgumentException ex) { SetOnlineStatus(ex.Message); return; }

        // Finish at most the in-flight HTTP request, then stop starting new
        // requests until the selected policy is saved. No repeated click needed.
        _onlinePolicySaving = true;
        bool applied = false, ownsBusy = false;
        var settings = _settings.OnlinePublishing;
        var oldLimit = settings.UploadLimitMb; var oldMode = settings.CompletedRacesOnly; var oldInterval = settings.UploadIntervalSeconds;
        var oldPracticePaused = settings.PracticeUploadsPaused;
        try
        {
            if (_onlineBusy) SetOnlineStatus("Applying upload settings after the current request…");
            while (_onlineBusy && !_closing) await Task.Delay(50);
            if (_closing) return;
            _onlineBusy = ownsBusy = true;
            settings.UploadLimitMb = requested.UploadLimitMb;
            settings.CompletedRacesOnly = requested.CompletedRacesOnly;
            settings.UploadIntervalSeconds = requested.UploadIntervalSeconds;
            settings.PracticeUploadsPaused = requested.PracticeUploadsPaused;
            await CaptureAndSaveSettingsAsync(reportFailureToCaller: true);
            _onlineSchedule.Reset();
            _nextPracticeArchiveAttempt = DateTimeOffset.MinValue;
            ReadSavedOnlineSettingsIntoPanel();
            SetOnlineStatus("Saved. " + UploadModeDescription(settings));
            applied = true;
        }
        catch (Exception ex)
        {
            settings.UploadLimitMb = oldLimit; settings.CompletedRacesOnly = oldMode; settings.UploadIntervalSeconds = oldInterval;
            settings.PracticeUploadsPaused = oldPracticePaused;
            ReadSavedOnlineSettingsIntoPanel();
            SetOnlineStatus("Data settings not saved: " + ex.Message);
        }
        finally
        {
            if (ownsBusy) _onlineBusy = false;
            _onlinePolicySaving = false;
            if (!_closing) { UpdateOnlineMeter(); UpdatePracticeArchiveStatus(); UpdateWebsiteIndicator(); }
        }
        if (applied && settings.Enabled) await PublishOnlineAsync(true);
    }
    private async void ResetOnlineMeter_Click(object sender, RoutedEventArgs e)
    {
        if (_onlineBusy || _onlinePolicySaving) { SetOnlineStatus("Please wait for the current upload before resetting usage."); return; }
        _onlineBusy = true;
        try
        {
            await GetPublisher(_settings.OnlinePublishing).ResetMeterAsync();
            _onlineSchedule.Reset();
            SetOnlineStatus("Upload meter reset. Enabled publishing will resume within the selected limit.");
        }
        catch (Exception ex) { SetOnlineStatus("Could not reset usage: " + ex.Message); }
        finally { _onlineBusy = false; UpdateOnlineMeter(); UpdateWebsiteIndicator(); }
    }
    private void StopOnlinePublishing()
    {
        _onlineTimer.Stop(); _onlineCancel.Cancel();
        HeaderWebsiteIcon.BeginAnimation(UIElement.OpacityProperty, null);
        // Pending snapshots are already durable; current results are also retained by SQLite.
    }
}

