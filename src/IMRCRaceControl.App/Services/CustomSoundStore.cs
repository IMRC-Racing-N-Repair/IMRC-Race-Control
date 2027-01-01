using System.IO;
using System.Security.Cryptography;

namespace IMRCRaceControl.Services;

/// <summary>
/// User-selected custom sounds are copied beside the database, not into the
/// replaceable program directory. Imports are immutable and deduplicated so
/// browsing a replacement and then cancelling cannot overwrite a saved cue.
/// </summary>
public static class CustomSoundStore
{
    public static readonly IReadOnlyList<string> SupportedExtensions = new[] { ".wav", ".mp3", ".wma" };

    public static bool IsSupportedFile(string? path) => !string.IsNullOrWhiteSpace(path) &&
        SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static string Import(string sourcePath, string cueName, string soundsDirectory)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return string.Empty;
        var source = Path.GetFullPath(sourcePath);
        if (!File.Exists(source))
            throw new FileNotFoundException("The selected audio file no longer exists.", source);
        if (!IsSupportedFile(source))
            throw new InvalidOperationException("Supported custom audio formats are WAV, MP3, and WMA.");

        var safeCue = string.Concat(cueName.Where(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-'));
        if (string.IsNullOrWhiteSpace(safeCue)) safeCue = "cue";
        var folder = Path.GetFullPath(Path.Combine(soundsDirectory, safeCue));
        Directory.CreateDirectory(folder);

        // A saved or manually placed file already in this cue's own folder
        // can be used directly; settings saves do not create more copies.
        if (string.Equals(Path.GetDirectoryName(source), folder, StringComparison.OrdinalIgnoreCase))
            return source;

        var extension = Path.GetExtension(source).ToLowerInvariant();
        var stem = string.Concat(Path.GetFileNameWithoutExtension(source)
            .Select(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '-' ? c : '_')).Trim();
        if (stem.Length > 48) stem = stem[..48].TrimEnd();
        if (string.IsNullOrEmpty(stem)) stem = "sound";
        var temporary = Path.Combine(folder, ".import-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(source, temporary, overwrite: false);
            var hash = Hash(temporary);
            var digest = Convert.ToHexString(hash).ToLowerInvariant();
            // The short digest keeps ordinary Windows paths manageable. A
            // collision with different bytes uses the full digest, never overwrite.
            foreach (var suffix in new[] { digest[..16], digest })
            {
                var destination = Path.Combine(folder, stem + "-" + suffix + extension);
                if (File.Exists(destination))
                {
                    if (Hash(destination).SequenceEqual(hash)) return destination;
                    continue;
                }
                try
                {
                    File.Move(temporary, destination, overwrite: false);
                    return destination;
                }
                catch (IOException) when (File.Exists(destination))
                {
                    if (Hash(destination).SequenceEqual(hash)) return destination;
                }
            }
            throw new IOException("A different managed sound already uses the same identifier. The existing file was not changed.");
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
    }

    private static byte[] Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }
}
