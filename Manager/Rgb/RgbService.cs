using Relay.Manager.Rgb.Aula;
using Relay.Manager.Rgb.EVision;
using Relay.Manager.Rgb.Hid;
using Relay.Manager.Rgb.OpenRgb;

namespace Relay.Manager.Rgb;

/// <summary>Lighting preferences persisted with the manager settings.</summary>
public sealed class RgbSettings
{
    public bool OpenRgbEnabled { get; set; } = true;
    public string OpenRgbHost { get; set; } = "127.0.0.1";
    public int OpenRgbPort { get; set; } = OpenRgbProtocol.Port;
    /// <summary>Device ids the user allowed to receive unverified (legacy) commands.</summary>
    public List<string> ExperimentalDevices { get; set; } = new();
    /// <summary>Last lighting applied per device id.</summary>
    public Dictionary<string, SavedLighting> Saved { get; set; } = new();
    /// <summary>Per device id: key code → LED slot, from the calibration tool.</summary>
    public Dictionary<string, Dictionary<string, int>> Calibrations { get; set; } = new();
    /// <summary>Re-apply saved lighting when Relay starts (useful for OpenRGB devices that forget).</summary>
    public bool RestoreOnStart { get; set; }
    /// <summary>Named scenes: device id → lighting.</summary>
    public Dictionary<string, Dictionary<string, SavedLighting>> Scenes { get; set; } = new();
}

public sealed class SavedLighting
{
    public int ModeValue { get; set; }
    public int Brightness { get; set; }
    public int Speed { get; set; }
    public int Direction { get; set; }
    public string Color { get; set; } = "#603CFF";
    public bool RandomColor { get; set; }
    public int Profile { get; set; } = -1;
    /// <summary>Key code (or "led:N" for devices without a layout) → colour.</summary>
    public Dictionary<string, string> PerKey { get; set; } = new();
    public bool PerKeyActive { get; set; }

    public static SavedLighting From(LightingState s, IReadOnlyDictionary<string, RgbColor>? perKey = null, bool perKeyActive = false) => new()
    {
        ModeValue = s.ModeValue, Brightness = s.Brightness, Speed = s.Speed, Direction = (int)s.Direction,
        Color = s.Color.Hex, RandomColor = s.RandomColor, Profile = s.Profile,
        PerKey = perKey?.ToDictionary(p => p.Key, p => p.Value.Hex) ?? new(), PerKeyActive = perKeyActive,
    };

    public LightingState ToState() => new()
    {
        ModeValue = ModeValue, Brightness = Brightness, Speed = Speed, Direction = (RgbDirection)Math.Clamp(Direction, 0, 1),
        Color = RgbColor.TryParse(Color, out var c) ? c : new RgbColor(0x60, 0x3C, 0xFF), RandomColor = RandomColor, Profile = Profile,
    };

    public Dictionary<string, RgbColor> PerKeyColors() =>
        PerKey.Where(p => RgbColor.TryParse(p.Value, out _)).ToDictionary(p => p.Key, p => { RgbColor.TryParse(p.Value, out var c); return c; });
}

/// <summary>
/// Finds lighting devices and runs every device command on a background thread, one at a time per
/// device. Nothing in here touches the UI thread or Explorer.
/// </summary>
public sealed class RgbService : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, SemaphoreSlim> _deviceLocks = new();
    private List<IRgbDevice> _devices = new();
    private OpenRgbClient? _openRgb;

    public static RgbService Instance { get; } = new();

    public IReadOnlyList<IRgbDevice> Devices => _devices;
    public string OpenRgbStatus { get; private set; } = "Not connected";
    public string NativeStatus { get; private set; } = "Not scanned yet";
    public event EventHandler? DevicesChanged;

    /// <summary>Re-scans native eVision keyboards and (optionally) the OpenRGB SDK server.</summary>
    public async Task RefreshAsync(RgbSettings settings)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var found = await Task.Run(() => Scan(settings)).ConfigureAwait(false);
            var old = _devices;
            _devices = found;
            foreach (var d in old.Where(o => !found.Contains(o))) d.Dispose();
        }
        finally
        {
            _gate.Release();
        }
        DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    private List<IRgbDevice> Scan(RgbSettings settings)
    {
        var list = new List<IRgbDevice>();

        // Native: eVision keyboards (MageGee SKY81 and relatives).
        try
        {
            var collections = HidCollection.Enumerate(EVisionModels.Vendors);
            var groups = EVisionModels.Candidates(collections).ToList();
            foreach (var group in groups)
            {
                var best = EVisionModels.Best(group);
                string id = $"evision:{best.Vid:X4}:{best.Pid:X4}";
                var existing = _devices.OfType<EVisionKeyboard>().FirstOrDefault(d => d.Id == id);
                bool allow = settings.ExperimentalDevices.Contains(id);
                if (existing != null && existing.Collection.Path == best.Path && existing.LegacyWritesAllowed == allow)
                {
                    list.Add(existing);
                    continue;
                }
                existing?.Dispose();
                var kb = EVisionKeyboard.Open(best, allow);
                if (kb != null) list.Add(kb);
            }
            NativeStatus = groups.Count == 0 ? "No eVision keyboard found" : $"{groups.Count} eVision keyboard(s)";
        }
        catch (Exception ex)
        {
            NativeStatus = "Scan failed: " + ex.Message;
        }

        // Native AULA F75: wired feature reports or validated 2.4 GHz receiver, with separate opt-in.
        try
        {
            foreach (var c in HidCollection.Enumerate(new ushort[] { 0x258A, 0x3554 }).Where(c => (c.Vid == 0x258A && c.Pid == 0x010C && c.UsagePage == 0xFF00 && c.FeatureLength == 520) || AulaKeyboard.IsWirelessCollection(c)).OrderBy(c=>AulaKeyboard.IsWirelessCollection(c)))
            {
                var old = _devices.OfType<AulaKeyboard>().FirstOrDefault(d => d.Collection.Path == c.Path);
                var keyboard = old ?? AulaKeyboard.Open(c);
                if (keyboard != null) { list.Add(keyboard); NativeStatus += keyboard.Wireless ? " · AULA F75 2.4 GHz" : " · AULA F75 wired"; break; }
            }
        }
        catch (Exception ex) { NativeStatus += " · AULA: " + ex.Message; }

        // External: OpenRGB SDK server (mice, headsets, mousemats and everything else it supports).
        if (settings.OpenRgbEnabled)
        {
            try
            {
                _openRgb ??= OpenRgbClient.TryConnect(settings.OpenRgbHost, settings.OpenRgbPort);
                if (_openRgb == null)
                {
                    OpenRgbStatus = $"OpenRGB not running on {settings.OpenRgbHost}:{settings.OpenRgbPort} (start it with the SDK server enabled)";
                }
                else
                {
                    var controllers = _openRgb.ListControllers();
                    foreach (var c in controllers)
                    {
                        // Do not show the same keyboard twice when OpenRGB also drives it.
                        if (list.OfType<EVisionKeyboard>().Any(k => c.Name.Contains(k.Collection.Identity, StringComparison.OrdinalIgnoreCase)) ||
                            (list.OfType<AulaKeyboard>().Any() && c.Name.Contains("AULA F75", StringComparison.OrdinalIgnoreCase)))
                            continue;
                        var existing = _devices.OfType<OpenRgbDevice>().FirstOrDefault(d => d.Controller.Index == c.Index && d.Name == c.Name);
                        if (existing != null) { existing.Refresh(c); list.Add(existing); }
                        else list.Add(new OpenRgbDevice(_openRgb, c));
                    }
                    OpenRgbStatus = $"Connected · {controllers.Count} device(s) · protocol {_openRgb.ProtocolVersion}";
                }
            }
            catch (Exception ex)
            {
                _openRgb?.Dispose();
                _openRgb = null;
                OpenRgbStatus = "OpenRGB connection lost: " + ex.Message;
            }
        }
        else
        {
            _openRgb?.Dispose();
            _openRgb = null;
            OpenRgbStatus = "Off";
        }
        return list;
    }

    /// <summary>Runs <paramref name="work"/> for one device on a background thread, serialised per device.</summary>
    public async Task<T> RunAsync<T>(IRgbDevice device, Func<IRgbDevice, T> work)
    {
        SemaphoreSlim gate;
        lock (_deviceLocks)
        {
            if (!_deviceLocks.TryGetValue(device.Id, out gate!)) _deviceLocks[device.Id] = gate = new SemaphoreSlim(1, 1);
        }
        await gate.WaitAsync().ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_devices.Contains(device)) throw new IOException("Device changed. Rescan and select it again.");
            return await Task.Run(() => device is AulaKeyboard { Wireless:true } ? AulaWirelessTransport.Exclusive(()=>work(device)) : work(device)).ConfigureAwait(false);
        }
        catch (IOException) when (device is OpenRgbDevice)
        {
            _openRgb?.Dispose();
            _openRgb = null;
            throw;
        }
        finally
        {
            _gate.Release();
            gate.Release();
        }
    }

    public Task RunAsync(IRgbDevice device, Action<IRgbDevice> work) => RunAsync(device, d => { work(d); return true; });

    /// <summary>Resolves per-key colours (by key code) to LED slots for a device.</summary>
    public static Dictionary<int, RgbColor> ToSlots(IRgbDevice device, IReadOnlyDictionary<string, RgbColor> byCode,
        IReadOnlyDictionary<string, int>? calibration)
    {
        var result = new Dictionary<int, RgbColor>();
        if (device is AulaKeyboard)
        {
            foreach (var (code, color) in byCode) if (AulaKeyboard.Slots.TryGetValue(code, out int slot)) result[slot] = color;
        }
        else if (device.Layout != null && device is EVisionKeyboard kb)
        {
            var map = device.Layout.SlotMap(kb.DefaultScheme, calibration);
            foreach (var (code, color) in byCode)
                if (map.TryGetValue(code, out int slot)) result[slot] = color;
        }
        else
        {
            foreach (var (code, color) in byCode)
                if (code.StartsWith("led:", StringComparison.Ordinal) && int.TryParse(code.AsSpan(4), out int slot)) result[slot] = color;
        }
        return result;
    }

    public void Dispose()
    {
        foreach (var d in _devices) d.Dispose();
        _devices.Clear();
        _openRgb?.Dispose();
    }
}
