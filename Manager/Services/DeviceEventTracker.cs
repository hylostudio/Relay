using Relay.Manager.Models;

namespace Relay.Manager.Services;

public enum DeviceEventKind { Connected, Disconnected, ChargingStarted, LowBattery, Charged }

/// <summary>Something worth a flyout. <see cref="Percent"/> is -1 when unknown.</summary>
public sealed record DeviceEvent(DeviceEventKind Kind, string Name, string Category, int Percent);

/// <summary>
/// Turns successive device snapshots into connect / disconnect / charging / low-battery events,
/// without the noise:
/// <list type="bullet">
/// <item>A wireless mouse or headset that goes to sleep is still there: no "disconnected" when it
/// dozes off and no "connected" when you move it again. A sleeping mouse and one that is switched off
/// look the same to its receiver, so by default only the device disappearing (receiver unplugged,
/// Bluetooth link closed) counts as a disconnect; <see cref="RadioOfflineIsDisconnect"/> changes that.</item>
/// <item>A real disconnect is reported only after the device stayed away for a grace period, so a
/// flaky radio link does not flash flyouts.</item>
/// <item>"Battery low" is shown once per discharge. It is shown again only after the device charged
/// (or rose 5 % above the limit), plus once more at a critical level.</item>
/// <item>Wired keyboards, mice and headsets (no battery) get connect / disconnect events from their
/// USB presence.</item>
/// </list>
/// Pure logic with an injectable clock, so it is covered by tests.
/// </summary>
public sealed class DeviceEventTracker
{
    private sealed class BatteryState
    {
        public string Name = "", Category = "";
        public bool Present, Reported, Charging, LowWarned, CriticalWarned;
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

    public DeviceEventTracker(Func<DateTime>? clock = null) => _clock = clock ?? (() => DateTime.UtcNow);

    /// <summary>A device must stay away this long before "disconnected" is shown.</summary>
    public TimeSpan DisconnectGrace { get; set; } = TimeSpan.FromSeconds(25);
    public int CriticalPercent { get; set; } = 5;
    /// <summary>Also report "disconnected" when the receiver says its device went offline (it may only be asleep).</summary>
    public bool RadioOfflineIsDisconnect { get; set; }

    /// <summary>Feeds one snapshot; returns the events to show (none for the very first snapshot).</summary>
    public List<DeviceEvent> Update(BatterySnapshot snapshot, int lowPercent)
    {
        var events = new List<DeviceEvent>();
        var now = _clock();
        bool first = !_primed;
        _primed = true;
        int low = Math.Clamp(lowPercent, 5, 50);

        // ---- battery devices (wireless) ----
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in snapshot.Devices)
        {
            seen.Add(d.Key);
            // Asleep = still paired, just dozing. An offline radio is usually a sleeping device as well.
            bool present = RadioOfflineIsDisconnect ? d.Connected || d.Asleep : true;
            if (!_battery.TryGetValue(d.Key, out var st))
            {
                st = new BatteryState { Reported = present, Percent = -2 };  // -2: no reading seen yet
                _battery[d.Key] = st;
                if (present && !first) events.Add(new DeviceEvent(DeviceEventKind.Connected, Name(d), d.Kind, d.Percent));
            }
            st.Name = Name(d);
            st.Category = d.Kind;

            if (present)
            {
                st.AwaySince = DateTime.MinValue;
                if (!st.Reported)
                {
                    st.Reported = true;
                    if (!first) events.Add(new DeviceEvent(DeviceEventKind.Connected, st.Name, st.Category, d.Percent));
                }
            }
            else MarkAway(st, now, events);
            st.Present = present;

            // Battery state only from fresh readings (a sleeping device reports no level).
            if (!d.Connected || d.Percent < 0 || d.Asleep) continue;
            if (!d.Source.StartsWith("Estimated") && d.Charging && !st.Charging && !first)
                events.Add(new DeviceEvent(DeviceEventKind.ChargingStarted, st.Name, st.Category, d.Percent));
            if (!d.Source.StartsWith("Estimated") && !d.Charging && st.Charging && d.Percent >= 100 && !first)
                events.Add(new DeviceEvent(DeviceEventKind.Charged, st.Name, st.Category, d.Percent));
            st.Charging = d.Charging;

            if (d.Charging || d.Percent >= low + 5)
            {
                st.LowWarned = false;
                st.CriticalWarned = false;
            }
            else if (d.Percent <= low)
            {
                if (!st.LowWarned)
                {
                    st.LowWarned = true;
                    if (d.Percent <= CriticalPercent) st.CriticalWarned = true;
                    // Already low when Relay started (or first reading after start): stay quiet,
                    // the taskbar shows it; warn when it crosses the limit while you use it.
                    if (!first && st.Percent != -2) events.Add(new DeviceEvent(DeviceEventKind.LowBattery, st.Name, st.Category, d.Percent));
                }
                else if (!st.CriticalWarned && d.Percent <= CriticalPercent)
                {
                    st.CriticalWarned = true;
                    events.Add(new DeviceEvent(DeviceEventKind.LowBattery, st.Name, st.Category, d.Percent));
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
            events.Add(new DeviceEvent(DeviceEventKind.Disconnected, st.Name, st.Category, -1));
        }
    }

    private static string Name(BatteryDeviceSnapshot d) => string.IsNullOrWhiteSpace(d.Name) ? "Wireless device" : d.Name;

    private static int Rank(string category) => category switch { "Keyboard" => 4, "Mouse" => 3, "Headset" => 2, "Gamepad" => 1, _ => 0 };
}
