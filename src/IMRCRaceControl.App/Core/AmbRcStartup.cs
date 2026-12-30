using System.Globalization;
using System.Text;

namespace IMRCRaceControl.Core;

/// <summary>
/// AMBrc legacy serial startup, used only by the explicit RC2 COM profile.
/// Wire facts: Flip Side Racing SerialLapCounters (selfOpen, ReadAMBrcData,
/// resetTimer). The implementation is independent; no guessed IDs or commands.
/// </summary>
public sealed class AmbRcStartup
{
    public const int BaudRate = 9600;
    public const string Profile = "AMB / MyLaps RC2 (COM)";
    public static bool IsProfile(string value) => string.Equals(value, Profile, StringComparison.OrdinalIgnoreCase);
    public static byte[] IdentifyCommand => [0x01, 0x0d, 0x0a];

    private readonly AutomaticDecoder _observer = new();
    private readonly List<byte> _frame = new(128);
    public string? DecoderId { get; private set; }
    public bool Active { get; private set; }

    public void Observe(ReadOnlySpan<byte> bytes, DateTimeOffset now)
    {
        var decoded = _observer.Feed(bytes, now);
        if (decoded.Passings.Any(p => p.Protocol is "AMB enhanced" or "P3") ||
            decoded.Protocol == "AMB/MyLaps P3" &&
            (decoded.Passings.Count > 0 || decoded.Summary.Contains("P3 status", StringComparison.Ordinal)))
            Active = true;

        foreach (var b in bytes)
        {
            if (b == 1) { _frame.Clear(); _frame.Add(b); continue; }
            if (_frame.Count == 0) continue;
            _frame.Add(b);
            if (_frame.Count > 128) { _frame.Clear(); continue; }
            if (b != 10) continue;

            var frame = _frame.ToArray();
            _frame.Clear();
            if (frame.Length < 5 || frame[^2] != 13 || frame[2] != 9) continue;
            if (frame[1] == (byte)'#')
            {
                // A checksum-validated enhanced heartbeat means the decoder's
                // clock is already running. An identification reply is NOT a heartbeat.
                var heartbeat = new AutomaticDecoder().Feed(frame, now);
                if (heartbeat.Protocol == "AMB enhanced text" &&
                    heartbeat.Summary.Contains("AMB enhanced status", StringComparison.Ordinal))
                    Active = true;
            }
            else if (frame[1] == (byte)'$')
            {
                var id = ReadId(frame);
                if (id is not null) DecoderId = id;
            }
        }
    }

    private static string? ReadId(byte[] frame)
    {
        // SOH $ TAB <ID> TAB <four numeric fields> TAB <two raw CRC bytes>
        // CR LF. The legacy identification record is not an enhanced passing.
        // Preserve leading zeroes; only use a numeric ID returned by the decoder.
        var pos = 3;
        string? id = null;
        for (var field = 0; field < 5; field++)
        {
            var end = Array.IndexOf(frame, (byte)9, pos);
            if (end <= pos || end - pos > 10) return null;
            var value = Encoding.ASCII.GetString(frame, pos, end - pos);
            if (!uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return null;
            if (field == 0) id = value;
            pos = end + 1;
        }
        var trailing = frame.Length - 2 - pos;
        if (trailing != 2 &&
            !(trailing == 5 && frame[pos] == (byte)'x' &&
            ushort.TryParse(Encoding.ASCII.GetString(frame, pos + 1, 4), NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out _))) return null;
        return id;
    }

    public byte[]? ModeCommand => DecoderId is null || Active ? null : Command(DecoderId, "37,0,");
    public byte[]? StartCommand => DecoderId is null || Active ? null : Command(DecoderId, "11,");

    private static byte[] Command(string id, string operation) =>
        Encoding.ASCII.GetBytes("\u0001?," + id + ",0," + operation + "\r\n");
}
