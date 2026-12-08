using System.IO.Ports;
using BBSFW.Portable;

namespace BBSFW.Model;

public interface ITransport : IDisposable
{
    void Open();
    int Read(byte[] buffer);
    void Write(byte[] buffer);
}

internal sealed class SerialTransport(string name) : ITransport
{
    private readonly SerialPort port = new(name, 1200, Parity.None, 8, StopBits.One)
    {
        ReadTimeout = 200,
        WriteTimeout = 3000,
        Handshake = Handshake.None
    };
    public void Open() => port.Open();
    public int Read(byte[] buffer) => port.Read(buffer, 0, buffer.Length);
    public void Write(byte[] buffer) => port.Write(buffer, 0, buffer.Length);
    public void Dispose() => port.Dispose();
}

public sealed class BbsfwConnection : IAsyncDisposable
{
    public enum Controller { Unknown, BBSHD, BBS02, TSDZ2 }
    private readonly ITransport transport;
    private readonly SemaphoreSlim requests = new(1);
    private readonly object gate = new();
    private Task reader;
    private CancellationTokenSource stop;
    private TaskCompletionSource<byte[]> pending;
    private byte expectedType, expectedOpcode;
    public bool IsConnected { get; private set; }
    public Controller ControllerType { get; private set; }
    public int ConfigVersion { get; private set; }
    public string FirmwareVersion { get; private set; } = "";
    public bool LoggingEnabled { get; private set; }
    public event Action<EventLogEntry> EventLog;
    public event Action<string> Disconnected;

    public BbsfwConnection(string port) : this(new SerialTransport(port)) { }
    public BbsfwConnection(ITransport transport) => this.transport = transport;

    public static string[] GetPortNames() => OperatingSystem.IsMacOS()
        ? Directory.GetFiles("/dev", "cu.*").Order().ToArray()
        : SerialPort.GetPortNames().Order().ToArray();

    public async Task ConnectAsync(TimeSpan timeout)
    {
        if (reader != null) throw new InvalidOperationException("Create a new connection to reconnect.");
        transport.Open();
        stop = new CancellationTokenSource();
        reader = Task.Factory.StartNew(ReadLoop, stop.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            byte[] response = await ExchangeAsync(Protocol.Frame(1, 1), 1, 1, timeout, retry: true);
            FirmwareVersion = $"{response[2]}.{response[3]}.{response[4]}";
            ConfigVersion = response[5];
            ControllerType = response.Length == 7 ? Controller.BBSHD : (Controller)response[6];
            if (!Enum.IsDefined(ControllerType) || ControllerType == Controller.Unknown)
                throw new InvalidDataException("Firmware reported an unsupported controller.");
            IsConnected = true;
            await ReadLoggingAsync();
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public async Task<Configuration> ReadConfigurationAsync()
    {
        RequireConnected();
        if (ConfigVersion is < Configuration.MinVersion or > Configuration.MaxVersion)
            throw new InvalidOperationException($"Unsupported configuration version {ConfigVersion}.");
        byte[] response = await ExchangeAsync(Protocol.Frame(1, 3), 1, 3, TimeSpan.FromSeconds(5));
        if (response[2] != ConfigVersion) throw new InvalidDataException("Configuration version changed. Reconnect.");
        var result = new Configuration(ControllerType);
        byte[] data = response[4..^1];
        bool parsed = ConfigVersion switch
        {
            1 => result.ParseFromBufferV1(data),
            2 => result.ParseFromBufferV2(data),
            3 => result.ParseFromBufferV3(data),
            4 => result.ParseFromBufferV4(data),
            5 => result.ParseFromBufferV5(data),
            _ => false
        };
        if (!parsed) throw new InvalidDataException("Invalid configuration payload.");
        return result;
    }

    public async Task WriteConfigurationAsync(Configuration configuration)
    {
        RequireCurrentVersion();
        ConfigurationRules.Validate(configuration, ControllerType);
        byte[] data = configuration.WriteToBuffer();
        byte[] response = await ExchangeAsync(Protocol.Frame([2, 0xf1, (byte)Configuration.CurrentVersion,
            (byte)data.Length, .. data]), 2, 0xf1, TimeSpan.FromSeconds(5));
        if (response[2] != 1) throw new IOException("Controller rejected the configuration.");
        Configuration readback = await ReadConfigurationAsync();
        if (!data.SequenceEqual(readback.WriteToBuffer()))
            throw new IOException("Read-back verification failed. Read the controller configuration before retrying.");
    }

    public async Task ResetConfigurationAsync()
    {
        RequireCurrentVersion();
        byte[] response = await ExchangeAsync(Protocol.Frame(2, 0xf2), 2, 0xf2, TimeSpan.FromSeconds(5));
        if (response[2] != 1) throw new IOException("Controller rejected the reset.");
    }

    public async Task CalibrateAsync(float volts)
    {
        RequireCurrentVersion();
        if (!float.IsFinite(volts) || (volts != 0 && volts is < 1 or > 100))
            throw new ArgumentOutOfRangeException(nameof(volts), "Voltage must be 1–100 V (or zero to reset).");
        ushort value = checked((ushort)Math.Round(volts * 100));
        byte[] response = await ExchangeAsync(Protocol.Frame(2, 0xf3, (byte)(value >> 8), (byte)value), 2, 0xf3, TimeSpan.FromSeconds(5));
        if (response[2] != (byte)(value >> 8) || response[3] != (byte)value)
            throw new IOException("Calibration acknowledgement did not match the requested voltage.");
    }

    public async Task SetLoggingAsync(bool enabled)
    {
        RequireConnected();
        byte[] response = await ExchangeAsync(Protocol.Frame(2, 0xf0, (byte)(enabled ? 1 : 0)),
            2, 0xf0, TimeSpan.FromSeconds(3));
        if (response[2] != (enabled ? 1 : 0)) throw new IOException("Logging acknowledgement did not match.");
        LoggingEnabled = enabled;
    }

    private async Task ReadLoggingAsync()
    {
        RequireConnected();
        byte[] response = await ExchangeAsync(Protocol.Frame(1, 2), 1, 2, TimeSpan.FromSeconds(3));
        if (response[2] > 1) throw new InvalidDataException("Invalid logging state reported by controller.");
        LoggingEnabled = response[2] == 1;
    }

    private void RequireConnected()
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to BBS-FW first.");
    }

    private void RequireCurrentVersion()
    {
        RequireConnected();
        if (ConfigVersion != Configuration.CurrentVersion)
            throw new InvalidOperationException($"Writing requires configuration version {Configuration.CurrentVersion}; controller has {ConfigVersion}.");
    }

    private async Task<byte[]> ExchangeAsync(byte[] request, byte type, byte opcode, TimeSpan timeout, bool retry = false)
    {
        await requests.WaitAsync();
        try
        {
            var completion = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (gate)
            {
                if (stop == null || stop.IsCancellationRequested) throw new IOException("Connection is closed.");
                expectedType = type;
                expectedOpcode = opcode;
                pending = completion; // Register before writing; a reply may arrive immediately.
            }
            using var deadline = new CancellationTokenSource(timeout);
            using var registration = deadline.Token.Register(() => completion.TrySetException(
                new TimeoutException("No valid reply received. Connection closed; reconnect before retrying.")));
            do
            {
                transport.Write(request);
                if (!retry) break;
                await Task.WhenAny(completion.Task, Task.Delay(250));
            } while (!completion.Task.IsCompleted);
            return await completion.Task;
        }
        catch
        {
            // The protocol has no request IDs. After a timeout, a late reply
            // must never satisfy a subsequent request, especially a write.
            IsConnected = false;
            stop?.Cancel();
            LoggingEnabled = false;
            throw;
        }
        finally
        {
            lock (gate) pending = null;
            requests.Release();
        }
    }

    private void ReadLoop()
    {
        var protocol = new Protocol();
        byte[] data = new byte[256];
        try
        {
            while (!stop.IsCancellationRequested)
            {
                int count;
                try { count = transport.Read(data); }
                catch (TimeoutException) { continue; }
                if (count == 0) throw new IOException("Serial connection closed.");
                foreach (byte[] frame in protocol.Feed(data.AsSpan(0, count)))
                {
                    if (frame[0] is 0xee or 0xed)
                    {
                        // Data-bearing events cannot be decoded from an event-only frame.
                        if (frame[1] >= 128 && frame[0] != 0xed) continue;
                        // eventlog_write_data transports 16 raw bits. Known
                        // events use unsigned counts/status or two signed
                        // temperature bytes; a blanket Int16 cast is incorrect.
                        EventLog?.Invoke(frame[0] == 0xed
                            ? EventLogEntry.FromWireData(frame[1], frame[2], frame[3])
                            : new EventLogEntry(frame[1], null));
                    }
                    else
                    {
                        lock (gate)
                            if (frame[0] == expectedType && frame[1] == expectedOpcode) pending?.TrySetResult(frame);
                    }
                }
            }
        }
        catch (Exception e)
        {
            IsConnected = false;
            LoggingEnabled = false;
            stop.Cancel();
            lock (gate) pending?.TrySetException(e);
            Disconnected?.Invoke(e.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        IsConnected = false;
        LoggingEnabled = false;
        stop?.Cancel();
        lock (gate) pending?.TrySetException(new IOException("Connection closed."));
        if (reader != null)
        {
            // ReadTimeout bounds the time needed to stop the serial reader.
            await reader;
        }
        transport.Dispose();
    }
}
