using Relay.Manager.Models;

namespace Relay.Manager.Services;

public enum DeviceEventKind { Connected, Disconnected, ChargingStarted, LowBattery, Charged }

/// <summary>Something worth a flyout. <see cref="Percent"/> is -1 when unknown.</summary>
public sealed record DeviceEvent(DeviceEventKind Kind, string Name, string Category, int Percent);

public sealed record AlertPolicy(
    int DefaultLevel, bool Smart = true, bool FollowUp = true,
    IReadOnlyDictionary<string, int>? Overrides = null,
    IReadOnlySet<string>? Hidden = null, int MaxAgeSeconds = 300)
{
    public int Level(string key)
    {
        if (Hidden?.Contains(key) == true) return 0;
        int level = Smart && Overrides != null && Overrides.TryGetValue("battery:" + key, out var value)
            ? value : DefaultLevel;
        return level == 0 ? 0 : Math.Clamp(level, 5, 40);
    }
}

public sealed class DeviceEventTracker
{
    private sealed class BatteryState
    {
        public string Name = "", Category = "";
        public bool Present, Reported, Charging, FullReported, Hidden;
        public int WarningStage, LastLimit = -1;
        public DateTime AwaySince = DateTime.MinValue;
        public int Percent = -1;
    }

    private sealed class WiredState
    {
        public string Name = "", Category = "";
        public bool Present, Reported;
        public DateTime AwaySince = DateTime.MinValue;
    }

    private readonly Dictionary<string, BatteryState> _battery = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WiredState> _wired = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<DateTime> _clock;
    private bool _primed;
    public IReadOnlyDictionary<string, string>? Names { get; set; }

    public DeviceEventTracker(Func<DateTime>? clock = null) => _clock = clock ?? (() => DateTime.UtcNow);

    /// <summary>A device must stay away this long before "disconnected" is shown.</summary>
    public TimeSpan DisconnectGrace { get; set; } = TimeSpan.FromSeconds(25);
    public void Forget(string id)
    {
        if (id.StartsWith("battery:")) _battery.Remove(id[8..]);
        if (id.StartsWith("hid:")) _wired.Remove(id[4..]);
    }

    /// <summary>Also report "disconnected" when the receiver says its device went offline (it may only be asleep).</summary>
    public bool RadioOfflineIsDisconnect { get; set; }

    /// <summary>Feeds one snapshot; returns the events to show (none for the very first snapshot).</summary>
    public List<DeviceEvent> Update(BatterySnapshot snapshot, int lowPercent) =>
        Update(snapshot, new AlertPolicy(lowPercent));

    public List<DeviceEvent> Update(BatterySnapshot snapshot, AlertPolicy policy)
    {
        var events = new List<DeviceEvent>();
        var now = _clock();
        bool first = !_primed;
        _primed = true;
        long unix = new DateTimeOffset(now).ToUnixTimeSeconds();

        // ---- battery devices (wireless) ----
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in snapshot.Devices)
        {
            seen.Add(d.Key);
            bool hidden = policy.Hidden?.Contains(d.Key) == true;
            // Asleep = still paired, just dozing. An offline radio is usually a sleeping device as well.
            bool present = !d.Remembered && (!RadioOfflineIsDisconnect || d.Connected || d.Asleep);
            if (!_battery.TryGetValue(d.Key, out var st))
            {
                st = new BatteryState { Reported = present, Percent = -2 };  // -2: no reading seen yet
                _battery[d.Key] = st;
                if (present && !first && !hidden) events.Add(new DeviceEvent(DeviceEventKind.Connected, Name(d), d.Kind, d.Percent));
            }
            st.Hidden = hidden;
            st.Name = Name(d);
            st.Category = d.Kind;

            if (present)
            {
                st.AwaySince = DateTime.MinValue;
                if (!st.Reported)
                {
                    st.Reported = true;
                    if (!first && !hidden) events.Add(new DeviceEvent(DeviceEventKind.Connected, st.Name, st.Category, d.Percent));
                }
            }
            else MarkAway(st, now, events);
            st.Present = present;

            if (!d.Connected || d.Asleep || d.Percent is < 0 or > 100 ||
                d.Source.StartsWith("Estimated", StringComparison.OrdinalIgnoreCase) ||
                d.LastBatteryUnix <= 0 || d.LastBatteryUnix > unix + 5 ||
                unix - d.LastBatteryUnix > policy.MaxAgeSeconds) continue;

            bool began = d.Charging && !st.Charging;
            bool full = d.Percent == 100 && st.Charging && st.Percent < 100 && !st.FullReported;
            if (began) st.FullReported = false;
            if (full) st.FullReported = true;
            if (!first && !hidden)
            {
                if (began) events.Add(new(DeviceEventKind.ChargingStarted, st.Name, st.Category, d.Percent));
                if (full) events.Add(new(DeviceEventKind.Charged, st.Name, st.Category, d.Percent));
            }
            st.Charging = d.Charging;

            int low = policy.Level(d.Key);
            if (low != st.LastLimit || d.Charging || d.Percent > low + (policy.Smart ? 10 : 4))
                st.WarningStage = 0;
            st.LastLimit = low;
            if (low > 0 && !d.Charging && d.Percent <= low)
            {
                // A jump over several thresholds should produce only the most urgent warning.
                int stage = d.Percent <= 5 ? 3 : d.Percent <= 10 ? 2 : 1;
                if (stage > st.WarningStage && (st.WarningStage == 0 || (policy.Smart && policy.FollowUp)))
                {
                    if (!first && st.Percent != -2)
                        events.Add(new(DeviceEventKind.LowBattery, st.Name, st.Category, d.Percent));
                    st.WarningStage = stage;
                }
            }
            st.Percent = d.Percent;
        }
        foreach (var (key, st) in _battery)
            if (!seen.Contains(key)) MarkAway(st, now, events);

        // ---- wired keyboards / mice / headsets / gamepads (USB presence) ----
        var batteryIds = new HashSet<(int, int)>(snapshot.Devices.Where(d => d.Vid != 0).Select(d => (d.Vid, d.Pid)));
        var wiredNow = new Dictionary<string, (string Name, string Category)>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in snapshot.HidDevices)
        {
            // Bluetooth mice and headsets drop their link while they sleep; only cables and receivers count here.
            if (h.Bluetooth || batteryIds.Contains((h.Vid, h.Pid))) continue;
            string name = string.IsNullOrWhiteSpace(h.Name) ? $"USB device {h.Vid:X4}:{h.Pid:X4}" : h.Name;
            string category = DeviceCategory.Guess(h.UsagePage, h.Usage, name);
            if (category is not ("Keyboard" or "Mouse" or "Headset" or "Gamepad")) continue;
            string key = $"{h.Vid:X4}:{h.Pid:X4}";
            name = Names?.GetValueOrDefault("hid:" + key) ?? name;
            if (!wiredNow.TryGetValue(key, out var existing) || Rank(category) > Rank(existing.Category))
                wiredNow[key] = (name, category);
        }
        foreach (var (key, info) in wiredNow)
        {
            if (!_wired.TryGetValue(key, out var st))
            {
                st = new WiredState { Reported = true };
                _wired[key] = st;
                if (!first) events.Add(new DeviceEvent(DeviceEventKind.Connected, info.Name, info.Category, -1));
            }
            else if (!st.Reported)
            {
                st.Reported = true;
                events.Add(new DeviceEvent(DeviceEventKind.Connected, info.Name, info.Category, -1));
            }
            st.Name = info.Name;
            st.Category = info.Category;
            st.Present = true;
            st.AwaySince = DateTime.MinValue;
        }
        foreach (var (key, st) in _wired)
        {
            if (wiredNow.ContainsKey(key)) continue;
            st.Present = false;
            if (st.AwaySince == DateTime.MinValue) st.AwaySince = now;
            // Unplugged cables are final much sooner than a radio that drops out.
            if (st.Reported && now - st.AwaySince >= TimeSpan.FromSeconds(3))
            {
                st.Reported = false;
                events.Add(new DeviceEvent(DeviceEventKind.Disconnected, st.Name, st.Category, -1));
            }
        }
        return events;
    }

    /// <summary>True while a device left recently and a later snapshot may still turn it into "disconnected".</summary>
    public bool HasPendingDisconnects =>
        _battery.Values.Any(s => s.Reported && !s.Present && s.AwaySince != DateTime.MinValue) ||
        _wired.Values.Any(s => s.Reported && !s.Present && s.AwaySince != DateTime.MinValue);

    private void MarkAway(BatteryState st, DateTime now, List<DeviceEvent> events)
    {
        st.Present = false;
        if (st.AwaySince == DateTime.MinValue) st.AwaySince = now;
        if (st.Reported && now - st.AwaySince >= DisconnectGrace)
        {
            st.Reported = false;
            if (!st.Hidden) events.Add(new DeviceEvent(DeviceEventKind.Disconnected, st.Name, st.Category, -1));
        }
    }

    private string Name(BatteryDeviceSnapshot d) => Names?.GetValueOrDefault("battery:" + d.Key)
        ?? (string.IsNullOrWhiteSpace(d.Name) ? "Wireless device" : d.Name);

    private static int Rank(string category) => category switch { "Keyboard" => 4, "Mouse" => 3, "Headset" => 2, "Gamepad" => 1, _ => 0 };
}
