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

        var folder = CueDirectory(soundsDirectory, cueName);
        Directory.CreateDirectory(folder);

        // A saved or manually placed file already in this cue's own folder
        // can be used directly; settings saves do not create more copies.
        if (IsUnder(source, folder)) return source;

        // Preserve the exact filename. Different versions with the same name
        // live in different content-identified folders instead of renaming files.
        var fileName = Path.GetFileName(source);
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
                var soundFolder = Path.Combine(folder, suffix);
                Directory.CreateDirectory(soundFolder);
                var destination = Path.Combine(soundFolder, fileName);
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

    public static string CueDirectory(string soundsDirectory, string cueName)
    {
        var safeCue = string.Concat(cueName.Where(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-'));
        return Path.GetFullPath(Path.Combine(soundsDirectory, string.IsNullOrWhiteSpace(safeCue) ? "cue" : safeCue));
    }

    private static bool IsUnder(string path, string folder) =>
        Path.GetFullPath(path).StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<string> ListCueSounds(string soundsDirectory, string cueName)
    {
        var folder = CueDirectory(soundsDirectory, cueName);
        if (!Directory.Exists(folder)) return [];
        try
        {
            return Directory.EnumerateFiles(folder, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            }).Where(IsSupportedFile).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    public static string DisplayName(string path, string soundsDirectory, string cueName)
    {
        var name = Path.GetFileName(path);
        // Previous 0.17.34 testing drafts used filename-hash.ext directly
        // in the cue directory. Hide that internal suffix in the selector.
        if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), CueDirectory(soundsDirectory, cueName), StringComparison.OrdinalIgnoreCase))
        {
            var stem = Path.GetFileNameWithoutExtension(name);
            var dash = stem.LastIndexOf('-');
            if (dash > 0 && (stem.Length - dash - 1 is 16 or 64) && stem[(dash + 1)..].All(Uri.IsHexDigit))
                return stem[..dash] + Path.GetExtension(name);
        }
        return name;
    }

    private static byte[] Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }
}
