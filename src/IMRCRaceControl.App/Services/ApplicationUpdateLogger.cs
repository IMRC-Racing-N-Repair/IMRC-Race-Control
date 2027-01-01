using System.IO;
using Velopack.Logging;

namespace IMRCRaceControl.Services;

// Velopack's managed update diagnostics are retained beside Race Control logs.
// Its native setup and uninstaller may also keep their Windows-managed logs.
internal sealed class ApplicationUpdateLogger : IVelopackLogger
{
    public void Log(VelopackLogLevel logLevel,string? message,Exception? exception)
    {
        ApplicationDiagnostics.Record("VELOPACK " + logLevel, $"{message}{(exception is null ? "" : "\n"+exception)}");
    }
}
