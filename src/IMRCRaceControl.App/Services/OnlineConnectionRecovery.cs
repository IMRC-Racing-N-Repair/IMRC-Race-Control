using System.Text.Json;
using IMRCRaceControl.Models;

namespace IMRCRaceControl.Services;

// The settings database remains the source of truth. This optional local file
// contains the same Windows-current-user ciphertext for operator recovery.
public static class OnlineConnectionRecovery
{
    public static void Save(string directory, OnlinePublishingSettings settings, string localTrackId)
    {
        if (!settings.IsConfiguredForTrack(localTrackId) || !Guid.TryParse(localTrackId, out var uuid))
            return;
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, uuid.ToString("N") + ".json");
        var payload = JsonSerializer.Serialize(new
        {
            localTrackId,
            settings.BaseUrl,
            settings.OnlineTrackId,
            settings.ProtectedUploadKey
        }, new JsonSerializerOptions { WriteIndented = true });
        // Write encrypted recovery material only, never a plaintext key.
        var temp = path + ".tmp";
        File.WriteAllText(temp, payload);
        File.Move(temp, path, true);
    }
}
