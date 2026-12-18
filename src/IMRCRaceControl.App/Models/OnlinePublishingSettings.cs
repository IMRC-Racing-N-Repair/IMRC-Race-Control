namespace IMRCRaceControl.Models;
public sealed class OnlinePublishingSettings
{
    public string RegistrationTrackUuid { get; set; } = "";
    // Applies only to race timing; line-ups and track records always sync automatically.
    // Live practice always uses UploadIntervalSeconds.
    public bool CompletedRacesOnly { get; set; }
    public const int MinimumUploadIntervalSeconds = 1;
    public const int MaximumUploadIntervalSeconds = 600;
    private int _uploadIntervalSeconds = MinimumUploadIntervalSeconds;
    // Older profiles omit this property and retain the previous one-second cadence.
    public int UploadIntervalSeconds
    {
        get => _uploadIntervalSeconds;
        set => _uploadIntervalSeconds = Math.Clamp(value, MinimumUploadIntervalSeconds, MaximumUploadIntervalSeconds);
    }
    // Retain the legacy archive scope as a one-time venue-assignment marker,
    // not as an opt-in or permission to transmit practice data.
    public string PracticeArchiveScope { get; set; } = "";
    // Missing in older profiles: backfill and live practice are enabled by default.
    public bool PracticeUploadsPaused { get; set; }
    public string PublicTrackSlug { get; set; } = "";
    public bool IsConfiguredForTrack(string localTrackId) =>
        !string.IsNullOrWhiteSpace(OnlineTrackId) && !string.IsNullOrWhiteSpace(ProtectedUploadKey) &&
        (string.IsNullOrWhiteSpace(RegistrationTrackUuid) || string.Equals(RegistrationTrackUuid, localTrackId, StringComparison.OrdinalIgnoreCase));
    public bool CanPublishPractice(string localTrackId) => Enabled && !PracticeUploadsPaused && IsConfiguredForTrack(localTrackId);
    public bool LivePracticeActive(bool practiceActive) => Enabled && !PracticeUploadsPaused && practiceActive;
    public long UploadLimitMb { get; set; }
    public bool Enabled { get; set; }
    public string BaseUrl { get; set; } = "https://live.shopimrc.com";
    public string OnlineTrackId { get; set; } = "";
    // Windows current-user DPAPI ciphertext, never the plaintext key.
    public string ProtectedUploadKey { get; set; } = "";
}
