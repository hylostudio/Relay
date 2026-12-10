using System.Text.Json;
using Relay.Manager.Models;

namespace Relay.Manager.Services;

public sealed record BatteryPoint(DateTimeOffset Time, int Percent, bool Charging);
public static class BatteryHistory
{
    private static readonly Dictionary<string, List<BatteryPoint>> Data = new();
    private static string PathFor(string id) => Path.Combine(SettingsStore.DataDirectory, "history", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id))) + ".json");
    private static List<BatteryPoint> Load(string id)
    {
        if (Data.TryGetValue(id, out var points)) return points;
        try { points = JsonSerializer.Deserialize<List<BatteryPoint>>(File.ReadAllText(PathFor(id))) ?? new(); }
        catch (Exception) { points = new(); }
        return Data[id] = points.Where(p => p.Percent is >= 0 and <= 100 && p.Time >= DateTimeOffset.UtcNow.AddDays(-30)).OrderBy(p => p.Time).ToList();
    }
    public static void Record(IEnumerable<DeviceEntry> devices)
    {
        foreach (var d in devices.Where(d => d.IsBatteryMonitored && d.Connected && !d.Asleep && d.Percent is >= 0 and <= 100 && !d.BatterySource.StartsWith("Estimated", StringComparison.OrdinalIgnoreCase)))
        {
            if (d.BatteryUpdated is not { } time || time < DateTimeOffset.UtcNow.AddMinutes(-5)) continue;
            var points = Load(d.Id); var last = points.LastOrDefault();
            if (last != null && (time <= last.Time || (last.Percent == d.Percent && last.Charging == d.Charging && time - last.Time < TimeSpan.FromMinutes(20)))) continue;
            points.Add(new(time, d.Percent, d.Charging));
            points.RemoveAll(p => p.Time < DateTimeOffset.UtcNow.AddDays(-30));
            if (points.Count > 5000) points.RemoveRange(0, points.Count - 5000);
            try { var path = PathFor(d.Id); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(points)); File.Move(path + ".tmp", path, true); }
            catch (Exception ex) { Log.Error("Battery history", ex); }
        }
    }
    public static BatteryPoint[] Read(string id, int days) => Load(id).Where(p => p.Time >= DateTimeOffset.UtcNow.AddDays(-days)).ToArray();
    public static string Runtime(string id)
    {
        var points = Read(id, 7); if (points.Length < 2 || points[^1].Charging) return Loc.T("Need more readings for runtime");
        int start = points.Length - 1;
        while (start > 0 && !points[start-1].Charging && points[start-1].Percent >= points[start].Percent && points[start].Time - points[start-1].Time <= TimeSpan.FromMinutes(45)) start--;
        double hours = (points[^1].Time - points[start].Time).TotalHours; int drop = points[start].Percent - points[^1].Percent;
        if (hours < 1 || drop < 3) return Loc.T("Need more readings for runtime");
        return Loc.F("~{0:0.#} hours left", points[^1].Percent * hours / drop);
    }
}
