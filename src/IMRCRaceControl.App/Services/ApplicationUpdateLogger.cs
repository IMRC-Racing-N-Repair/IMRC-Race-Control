using System.IO;
using Velopack.Logging;

namespace IMRCRaceControl.Services;

// Velopack's managed update diagnostics are retained beside Race Control logs.
// Its native setup and uninstaller may also keep their Windows-managed logs.
internal sealed class ApplicationUpdateLogger : IVelopackLogger
{
    private static readonly object Gate=new();
    public void Log(VelopackLogLevel logLevel,string? message,Exception? exception)
    {
        try
        {
            lock(Gate)
            {
                var folder=Path.Combine(ApplicationDataPaths.LogDirectory,"Updater");
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder,$"Updater-{DateTime.Now:yyyyMMdd}.log"),
                    $"{DateTimeOffset.Now:O} [{logLevel}] {message}{(exception is null ? "" : "\n"+exception)}{Environment.NewLine}");
            }
        }
        catch { /* Diagnostics must not stop installation or racing. */ }
    }
}
