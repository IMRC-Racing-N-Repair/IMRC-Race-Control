namespace IMRCRaceControl.Models;

public sealed class LanConnectionSettings
{
    public string Mode { get; set; } = "Standalone";
    public string NodeId { get; set; } = Guid.NewGuid().ToString("N");
    public string HostId { get; set; } = "";
    public string HostAddress { get; set; } = "";
    public int HostPort { get; set; } = 48534;
    public string ProtectedPairingKey { get; set; } = "";
}
