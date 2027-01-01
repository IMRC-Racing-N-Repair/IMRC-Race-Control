namespace IMRCRaceControl.Models;

public sealed record PassingResult(
    bool Accepted,
    string Message,
    LapRecord? Lap = null,
    PassingResultCode Code = PassingResultCode.None,
    bool IsNewPersonalBest = false,
    bool IsSessionBest = false,
    TimeSpan? BestLap = null,
    int? BestLapNumber = null,
    BreakoutRecord? Breakout = null)
{
    // True only for the accepted crossing that actually completes this driver.
    // A timeout, rejected crossing, or an already-finished driver never sets it.
    public bool DriverFinished { get; init; }
}
