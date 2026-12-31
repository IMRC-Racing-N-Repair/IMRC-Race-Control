namespace IMRCRaceControl.Models;

public sealed class EventDriverAssignment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DriverId { get; set; } = string.Empty;
    public string ClassId { get; set; } = string.Empty;
    public string TransponderId { get; set; } = string.Empty;
    // Recent explicitly selected/registered tags, newest first. Kept separately
    // from TransponderId so historical alternatives are never passed to scoring.
    public List<string> TransponderHistory { get; set; } = [];
    public int SeedRank { get; set; }
}
