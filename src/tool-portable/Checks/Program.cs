using System.Collections.Concurrent;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using BBSFW.Model;
using BBSFW.Portable;

int passed = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    Console.WriteLine("PASS: " + name);
    passed++;
}
async Task Reject<T>(Func<Task> action, string name) where T : Exception
{
    try { await action(); }
    catch (T) { Check(true, name); return; }
    throw new Exception("FAIL: " + name);
}

// Independent wire fixture: packed config_t fields in cfgstore.h, little endian.
// No codec is used to construct this payload.
byte[] prefix = Convert.FromHexString("00190A A816 29 32 010101 01 00 00 10 1301 01 02 19 64 FF 2003 A00F 0A 00 64 5802 0A 00 01 01".Replace(" ", ""));
byte[] payload = [.. prefix, .. Enumerable.Repeat(new byte[] { 3, 50, 100, 90, 80, 0 }, 20).SelectMany(x => x)];
Check(payload.Length == 154, "firmware v5 wire fixture has 154 bytes");
var config = new Configuration(BbsfwConnection.Controller.BBS02);
Check(config.ParseFromBufferV5(payload), "shared Windows codec parses v5");
Check(config.MaxCurrentAmps == 25 && config.MaxBatteryVolts == 58 && config.LowCutoffVolts == 41 &&
    config.WheelSizeInch == 27.5f && config.PasStopDelayMilliseconds == 250 &&
    config.StandardAssistLevels[9].Type == (Configuration.AssistFlagsType)3, "wire fixture decodes physical units and assist flags");
Check(config.WriteToBuffer().SequenceEqual(payload), "shared Windows codec round-trips firmware wire bytes");
// Exercise every stored centivolt in the supported 1–100 V range. Encoding an
// unchanged decoded value must preserve the stored integer, including 32.10 V.
var precision = new Configuration();
bool voltageExact = true, wheelExact = true;
for (int value = 100; value <= 10000; value++)
{
    precision.MaxBatteryVolts = value / 100f;
    byte[] encoded = precision.WriteToBuffer();
    voltageExact &= (encoded[3] | encoded[4] << 8) == value;
}
for (int value = 100; value <= 400; value++)
{
    precision.WheelSizeInch = value / 10f;
    byte[] encoded = precision.WriteToBuffer();
    wheelExact &= (encoded[14] | encoded[15] << 8) == value;
}
Check(voltageExact, "all 9901 centivolt values encode without truncation");
Check(wheelExact, "all 301 wheel-size values encode without truncation");
ConfigurationRules.Validate(config, BbsfwConnection.Controller.BBS02);
string xml = Path.Combine(Path.GetTempPath(), $"bbs-fw-check-{Guid.NewGuid()}.xml");
try
{
    config.WriteToFile(xml);
    var loaded = new Configuration();
    loaded.ReadFromFile(xml);
    Check(loaded.WriteToBuffer().SequenceEqual(payload) && File.ReadAllText(xml).Contains("https://github.com/danielnilsson9/bbs-fw"), "Windows XML format round-trips unchanged");
    loaded.MaxCurrentAmps = 31;
    await Reject<ArgumentException>(() => { ConfigurationRules.Validate(loaded, BbsfwConnection.Controller.BBS02); return Task.CompletedTask; }, "XML cannot bypass BBS02 current limit");
    loaded.MaxCurrentAmps = 25;
    loaded.WheelSizeInch = float.NaN;
    await Reject<ArgumentException>(() => { ConfigurationRules.Validate(loaded, BbsfwConnection.Controller.BBS02); return Task.CompletedTask; }, "non-finite input rejected");
}
finally { File.Delete(xml); }

var parser = new Protocol();
byte[] frame = Protocol.Frame(1, 1, 1, 5, 0, 5, 2);
var collected = new List<byte[]>();
foreach (byte b in frame) collected.AddRange(parser.Feed([b]));
Check(collected.Count == 1 && collected[0].SequenceEqual(frame), "fragmented serial frames are assembled");
var bad = Protocol.Frame(2, 0xf1, 1);
bad[^1] ^= 0x80;
Check(!new Protocol().Feed(bad).Any(), "corrupt write acknowledgement rejected");
var parser2 = new Protocol();
Check(parser2.Feed([0xff, .. frame, .. Protocol.Frame(0xee, 1)]).Count() == 2, "noise and coalesced event frames handled");

var fake = new FakeTransport(payload);
await using (var connection = new BbsfwConnection(fake))
{
    await connection.ConnectAsync(TimeSpan.FromSeconds(2));
    Check(connection.ControllerType == BbsfwConnection.Controller.BBS02 && connection.ConfigVersion == 5, "mock controller identification");
    var read = await connection.ReadConfigurationAsync();
    Check(read.WriteToBuffer().SequenceEqual(payload), "configuration reads at protocol level");
    read.MaxSpeedKph = 45;
    await connection.WriteConfigurationAsync(read);
    Check(fake.Data[6] == 45 && fake.ReadCount == 2, "write is acknowledged then read-back verified");
    await connection.CalibrateAsync(54.32f);
    Check(fake.LastCalibration.SequenceEqual(new byte[] { 0x15, 0x38 }), "voltage calibration is big endian");
    await connection.SetLoggingAsync(true);
    await connection.ResetConfigurationAsync();
    Check(fake.Writes.All(x => unchecked((byte)x[..^1].Sum(b => b)) == x[^1]), "all outbound requests have valid checksums");
    fake.MismatchReadback = true;
    await Reject<IOException>(() => connection.WriteConfigurationAsync(read), "read-back mismatch is reported");
}
var legacy = new FakeTransport(payload) { ConfigVersion = 4 };
await using (var connection = new BbsfwConnection(legacy))
{
    await connection.ConnectAsync(TimeSpan.FromSeconds(2));
    int before = legacy.Writes.Count;
    await Reject<InvalidOperationException>(() => connection.WriteConfigurationAsync(config), "legacy config version cannot be written");
    Check(legacy.Writes.Count == before, "version mismatch sends no write request");
}
var silent = new FakeTransport(payload) { Silent = true };
await using (var connection = new BbsfwConnection(silent))
{
    await Reject<TimeoutException>(() => connection.ConnectAsync(TimeSpan.FromMilliseconds(100)), "connection timeout exits cleanly");
    Check(!connection.IsConnected, "timeout leaves connection closed");
}

// Headless UI checks use the actual desktop controls, including rebuilding after
// repeated read/open operations (which must detach reused calibration/log controls).
AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
var window = new MainWindow();
window.Show();
Check(window.GetVisualDescendants().OfType<Button>().Any(x => Equals(x.Content, "Write + verify") && !x.IsEnabled), "write disabled before a controller has been read");
var rebuild = typeof(MainWindow).GetMethod("RebuildEditor", BindingFlags.NonPublic | BindingFlags.Instance);
rebuild.Invoke(window, null);
rebuild.Invoke(window, null);
Check(window.GetVisualDescendants().OfType<TabControl>().Single().ItemCount == 4, "all four editor tabs survive repeated rebuilds");
window.Close();
Console.WriteLine($"{passed} checks passed. No physical controller was accessed.");

sealed class FakeTransport(byte[] data) : ITransport
{
    private readonly BlockingCollection<byte[]> replies = new();
    public byte[] Data = data.ToArray();
    public byte ConfigVersion = 5;
    public bool Silent, MismatchReadback;
    public int ReadCount;
    public byte[] LastCalibration = [];
    public List<byte[]> Writes = new();
    public void Open() { }
    public int Read(byte[] buffer)
    {
        if (!replies.TryTake(out var reply, 50)) throw new TimeoutException();
        reply.CopyTo(buffer, 0);
        return reply.Length;
    }
    public void Write(byte[] request)
    {
        Writes.Add(request);
        if (Silent) return;
        byte[] response = request[1] switch
        {
            1 => Protocol.Frame(1, 1, 1, 5, 0, ConfigVersion, 2),
            3 => ReadResponse(),
            0xf0 => Protocol.Frame(2, 0xf0, request[2]),
            0xf1 => WriteResponse(request),
            0xf2 => Protocol.Frame(2, 0xf2, 1),
            0xf3 => CalibrationResponse(request),
            _ => throw new Exception("Unexpected opcode")
        };
        replies.Add(response);
    }
    private byte[] ReadResponse()
    {
        ReadCount++;
        return Protocol.Frame([1, 3, ConfigVersion, (byte)Data.Length, .. Data]);
    }
    private byte[] WriteResponse(byte[] request)
    {
        Data = request[4..^1];
        if (MismatchReadback) Data[6] ^= 1;
        return Protocol.Frame(2, 0xf1, 1);
    }
    private byte[] CalibrationResponse(byte[] request)
    {
        LastCalibration = request[2..4];
        return Protocol.Frame(2, 0xf3, request[2], request[3]);
    }
    public void Dispose() => replies.Dispose();
}
