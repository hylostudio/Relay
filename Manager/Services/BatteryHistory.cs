using System.Text.Json;
using Relay.Manager.Models;

namespace Relay.Manager.Services;

public static class BatteryHistory
{
    private static readonly Dictionary<string, List<BatteryPoint>> Data = new();
    private static readonly Dictionary<string, DateTimeOffset> ClearedAt = new();
    private static DateTimeOffset _allCleared;

    private static string PathFor(string id)
    {
        byte[] key = System.Text.Encoding.UTF8.GetBytes(id);
        string file = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(key));
        return Path.Combine(SettingsStore.DataDirectory, "history", file + ".json");
    }

    private static List<BatteryPoint> Load(string id)
    {
        if (Data.TryGetValue(id, out var points)) return points;
        var path = PathFor(id);
        try
        {
            points = File.Exists(path) ? JsonSerializer.Deserialize<List<BatteryPoint>>(File.ReadAllText(path)) ?? [] : [];
        }
        catch (Exception ex)
        {
            Log.Error("Read battery history", ex);
            points = [];
        }
        var now = DateTimeOffset.UtcNow;
        return Data[id] = points.Where(p => p.Percent is >= 0 and <= 100 && p.Time >= now.AddDays(-30)
            && p.Time <= now.AddSeconds(5)).OrderBy(p => p.Time).TakeLast(5000).ToList();
    }

    public static void Record(IEnumerable<DeviceEntry> devices)
    {
        if (!AppState.Current.Settings.SetupComplete || !AppState.Current.Settings.RecordHistory) return;
        var now = DateTimeOffset.UtcNow;
        var oldest = now.AddSeconds(-Math.Max(300, TaskbarSettings.PollSeconds + 30));
        foreach (var d in devices)
        {
            if (!d.IsBatteryMonitored || !d.Connected || d.Asleep ||
                d.BatterySource.StartsWith("Estimated", StringComparison.OrdinalIgnoreCase)) continue;
            if (d.BatteryUpdated is not { } time || time < oldest || time > now.AddSeconds(5)) continue;
            if (time <= _allCleared || time <= ClearedAt.GetValueOrDefault(d.Id)) continue;
            var points = Load(d.Id);
            if (!BatterySeries.Add(points, new(time, d.Percent, d.Charging), now)) continue;
            try
            {
                var path = PathFor(d.Id);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(points));
                File.Move(path + ".tmp", path, true);
            }
            catch (Exception ex)
            {
                Data.Remove(d.Id);
                Log.Error("Battery history", ex);
            }
        }
    }

    public static void Clear(string id)
    {
        var path = PathFor(id);
        if (Directory.Exists(Path.GetDirectoryName(path)))
        {
            File.Delete(path);
            File.Delete(path + ".tmp");
        }
        ClearedAt[id] = DateTimeOffset.UtcNow;
        Data.Remove(id);
    }

    public static void ClearAll()
    {
        var folder = Path.Combine(SettingsStore.DataDirectory, "history");
        if (Directory.Exists(folder))
            foreach (var file in Directory.EnumerateFiles(folder, "*.json*"))
                if (System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(file), @"^[A-F0-9]{64}\.json(\.tmp)?$"))
                    File.Delete(file);
        _allCleared = DateTimeOffset.UtcNow;
        Data.Clear();
    }

    public static BatteryPoint[] Read(string id, int days) => Load(id).Where(p => p.Time >= DateTimeOffset.UtcNow.AddDays(-days)).ToArray();
    public static string Runtime(string id)
    {
        var hours = BatterySeries.HoursLeft(Read(id, 7), DateTimeOffset.UtcNow);
        return hours is double remaining
            ? Loc.F("~{0:0.#} hours left", remaining)
            : Loc.T("Need more readings for runtime");
    }
}
