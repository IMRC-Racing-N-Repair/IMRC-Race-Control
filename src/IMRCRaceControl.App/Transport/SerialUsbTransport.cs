using System.IO.Ports;
using IMRCRaceControl.Services;
using IMRCRaceControl.Models;
using IMRCRaceControl.Core;

namespace IMRCRaceControl.Transport;

public sealed class SerialUsbTransport(
    string portName,
    int baudRate,
    int dataBits,
    Parity parity,
    StopBits stopBits,
    Handshake handshake,
    bool initializeILap = false,
    bool initializeTrackmate = false,
    bool initializeAmbRc = false,
    bool rc4Usb = false) : IByteTransport
{
    private readonly string _portName = portName;
    private readonly int _baudRate = baudRate;
    private readonly int _dataBits = dataBits;
    private readonly Parity _parity = parity;
    private readonly StopBits _stopBits = stopBits;
    private readonly Handshake _handshake = handshake;

    private SerialPort? _port;
    private CancellationTokenSource? _readCts;
    private Task? _readTask;
    private int _disconnecting;

    public string DisplayName => rc4Usb ? $"{Rc4UsbProfile.TransportPrefix}{_portName}" : initializeTrackmate ? $"Trackmate {_portName}" :
        initializeAmbRc ? $"AMB RC2 {_portName}" : $"USB/Serial {_portName}";
    public bool IsConnected => _port?.IsOpen == true;

    public event EventHandler<BytesReceivedEventArgs>? BytesReceived;
    public event EventHandler<TransportStatusEventArgs>? StatusChanged;

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        if (IsConnected)
            return;

        StatusChanged?.Invoke(this, new(TransportState.Connecting, $"Opening {_portName}..."));

        var stage = "opening serial port";
        DecoderDiagnostics.Write("SERIAL SETTINGS", $"{DisplayName}; baud={_baudRate}; dataBits={_dataBits}; parity={_parity}; stopBits={_stopBits}; handshake={_handshake}; read timeout=infinite; write timeout=5000ms; Trackmate={initializeTrackmate}; iLap={initializeILap}; AMB RC2={initializeAmbRc}; RC4 USB={rc4Usb}");
        try
        {
            _port = new SerialPort(_portName, _baudRate, _parity, _dataBits, _stopBits)
            {
                Handshake = _handshake,
                ReadBufferSize = 65536,
                ReadTimeout = SerialPort.InfiniteTimeout,
                WriteTimeout = 5000
            };

            _port.Open();
            var connectedMessage = $"Connected to {_portName} @ {_baudRate} baud.";
            // Explicit hardware profiles alone send startup commands, once per connection.
            if (rc4Usb)
            {
                connectedMessage = $"RC4 {_portName} @ {_baudRate}: port open; listening for valid timing data.";
                DecoderDiagnostics.Write("RC4 USB", $"{DisplayName}; passive listener; no startup/reset sent.");
            }
            else if (initializeTrackmate)
            {
                stage = "sending Trackmate start command";
                var start = TrackmateProtocol.StartCommand;
                DecoderDiagnostics.Write("TX", $"{DisplayName}; start command={Convert.ToHexString(start)}");
                _port.DiscardInBuffer();
                _port.Write(start, 0, start.Length);
            }
            else if (initializeILap)
            {
                stage = "sending iLap start command";
                _port.Write(new byte[] { 0x01, 0x25, 0x0d, 0x0a }, 0, 4);
            }
            else if (initializeAmbRc)
            {
                stage = "initializing AMB RC2";
                // Read through the same port, on a worker, before starting the normal
                // async reader. All RX bytes still enter the existing traffic log/parser.
                var port = _port!;
                connectedMessage = await Task.Run(() => InitializeAmbRc(port, cancellationToken), cancellationToken);
            }

            _readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _readTask = ReadLoopAsync(_readCts.Token);

            StatusChanged?.Invoke(this, new(
                TransportState.Connected,
                connectedMessage));
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke(this, new(TransportState.Error, $"USB/Serial failed while {stage}: {ex.Message}", ex));
            _port?.Dispose();
            _port = null;
            throw;
        }

    }

    private string InitializeAmbRc(SerialPort port, CancellationToken cancellationToken)
    {
        var startup = new AmbRcStartup();
        var buffer = new byte[8192];
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var prefix = $"AMB RC2 {_portName} @ {_baudRate}:";
        port.ReadTimeout = 200;
        try
        {
            bool Listen(int milliseconds, Func<bool> done)
            {
                var deadline = stopwatch.ElapsedMilliseconds + milliseconds;
                while (!done() && stopwatch.ElapsedMilliseconds < deadline)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int count;
                    try { count = port.Read(buffer, 0, buffer.Length); }
                    catch (TimeoutException) { continue; }
                    if (count <= 0) continue;
                    var data = buffer.AsSpan(0, count).ToArray();
                    startup.Observe(data, DateTimeOffset.Now);
                    BytesReceived?.Invoke(this, new(data));
                }
                cancellationToken.ThrowIfCancellationRequested();
                return done();
            }

            void Send(byte[] command, string purpose)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DecoderDiagnostics.Write("TX", $"{DisplayName}; {purpose}={Convert.ToHexString(command)}");
                port.Write(command, 0, command.Length);
            }

            string Report(string message)
            {
                DecoderDiagnostics.Write("AMB RC2", $"{prefix} {message}");
                return $"{prefix} {message}";
            }

            // Enhanced status is normally emitted every five seconds. Do not send
            // a clock-start command to a decoder already sending valid passings/status.
            if (Listen(6500, () => startup.Active))
                return Report("Existing timing stream detected; no startup/reset sent.");

            for (var attempt = 0; attempt < 2 && !startup.Active && startup.DecoderId is null; attempt++)
            {
                Send(AmbRcStartup.IdentifyCommand, "identify decoder");
                Listen(1500, () => startup.Active || startup.DecoderId is not null);
            }
            if (startup.Active)
                return Report("Existing timing stream detected; no startup/reset sent.");
            if (startup.ModeCommand is not { } mode || startup.StartCommand is not { } start)
                return Report("Port open, no valid identification reply. Check COM port, baud and decoder power; see OPEN LOGS.");

            // Only the responding, inactive RC2 gets its own addressed mode/start.
            // Send once, not periodically or at each race start. No erase command.
            Send(mode, "select AMBrc full-ID mode");
            // Give the legacy serial decoder time to process mode selection.
            // If it has already started emitting valid timing, do not reset it.
            if (Listen(250, () => startup.Active))
                return Report("Timing stream confirmed after mode selection; no clock reset sent.");
            Send(start, "start timing");
            return Listen(6500, () => startup.Active)
                ? Report("Timing stream confirmed.")
                : Report("Startup sent; awaiting valid timing traffic. Test a transponder and see OPEN LOGS.");
        }
        finally
        {
            if (port.IsOpen) port.ReadTimeout = SerialPort.InfiniteTimeout;
        }
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];

        try
        {
            var stream = _port!.BaseStream;
            var idleTimeoutLogged = false;

            while (!cancellationToken.IsCancellationRequested)
            {
                int count;
                try
                {
                    count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                }
                catch (TimeoutException) when (!cancellationToken.IsCancellationRequested && _port?.IsOpen == true)
                {
                    // Some serial drivers report a read timeout despite InfiniteTimeout.
                    // Silence between crossings is normal; keep the same connection alive.
                    if (!idleTimeoutLogged)
                    {
                        DecoderDiagnostics.Write("IDLE", $"{DisplayName}: serial read timed out; continuing to wait for crossings");
                        idleTimeoutLogged = true;
                    }
                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                idleTimeoutLogged = false;
                if (count <= 0)
                    continue;

                var data = new byte[count];
                Buffer.BlockCopy(buffer, 0, data, 0, count);
                BytesReceived?.Invoke(this, new(data));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _disconnecting) == 0)
                StatusChanged?.Invoke(this, new(TransportState.Error, $"USB/Serial connection lost: {ex.Message}", ex));
        }
    }

    public async Task DisconnectAsync()
    {
        if (Interlocked.Exchange(ref _disconnecting, 1) == 1)
            return;

        try
        {
            _readCts?.Cancel();

            try
            {
                _port?.Close();
            }
            catch
            {
            }

            if (_readTask is not null)
            {
                try
                {
                    await _readTask.WaitAsync(TimeSpan.FromSeconds(1));
                }
                catch
                {
                }
            }
        }
        finally
        {
            _readCts?.Dispose();
            _readCts = null;
            _readTask = null;
            _port?.Dispose();
            _port = null;
            Interlocked.Exchange(ref _disconnecting, 0);
            StatusChanged?.Invoke(this, new(TransportState.Disconnected, "USB/Serial disconnected."));
        }
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync();
}
