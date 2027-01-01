namespace IMRCRaceControl.Core;

/// <summary>RC4 RS232 through a USB serial adapter. Listen only; never send RC2 setup or timer commands.</summary>
public static class Rc4UsbProfile
{
    public const string Profile = "MYLAPS RC4 / USB Serial";
    public const string TransportPrefix = "MYLAPS RC4 ";
    public const int BaudRate = 9600;
    public const string NullWarning = "RC4: only 00 bytes received — check COM port, baud rate (default 9600), RS232 adapter and decoder output.";
    public static bool IsProfile(string value) => string.Equals(value, Profile, StringComparison.OrdinalIgnoreCase);
    public static bool IsTransport(string value) => value.StartsWith(TransportPrefix, StringComparison.Ordinal);
    public static int ResolveBaudRate(int? saved) => saved is > 0 ? saved.Value : BaudRate;
}

/// <summary>Full-ID RC4 parsing, with a connection-local indication of the all-zero serial symptom.</summary>
public sealed class Rc4UsbDecoder
{
    private readonly AutomaticDecoder _decoder = new(allowAmb20: false, allowILap: false);
    private int _initialZeros;
    private bool _sawNonzero;
    public bool NullBytesOnly => !_sawNonzero && _initialZeros >= 16;

    public void ResetConnection()
    {
        _decoder.ResetConnection();
        _initialZeros = 0;
        _sawNonzero = false;
    }

    public DecoderReadResult Feed(ReadOnlySpan<byte> bytes, DateTimeOffset receivedAt)
    {
        foreach (var value in bytes)
        {
            if (value != 0) _sawNonzero = true;
            else if (!_sawNonzero && _initialZeros < 16) _initialZeros++;
        }

        // Always feed original bytes, including zeros that may be part of a valid binary frame.
        var decoded = _decoder.Feed(bytes, receivedAt);
        if (NullBytesOnly)
            return new(decoded.Passings, Rc4UsbProfile.NullWarning, "RC4 — only 00 bytes received");
        if (decoded.Protocol == "Auto — waiting for data")
            return new(decoded.Passings, decoded.Summary, "RC4 — waiting for valid data");
        return decoded;
    }
}
