using Relay.Manager.Mice.Compx;
using Relay.Manager.Rgb.Hid;
using Relay.Manager.Services;

namespace Relay.Manager.Mice;

/// <summary>Finds mice whose settings Relay can change natively (today: the Compx family).</summary>
public sealed class MouseService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<CompxMouse> _mice = new();

    public static MouseService Instance { get; } = new();

    public IReadOnlyList<CompxMouse> Mice => _mice;

    /// <summary>A Compx receiver or cable Relay knows how to configure.</summary>
    public static bool IsKnown(int vid, int pid) => Known.ContainsKey(((ushort)vid, (ushort)pid));
    public string Status { get; private set; } = "Not scanned yet";
    /// <summary>What the last scan tried and why each candidate was used or skipped (no paths or serials).</summary>
    public string ScanLog { get; private set; } = "";
    public event EventHandler? Changed;

    /// <summary>Receivers and cables known to speak the Compx settings protocol, with friendly names.</summary>
    private static readonly Dictionary<(ushort Vid, ushort Pid), (string Name, bool Wired, CompxLayout Layout)> Known = BuildKnown();

    private static Dictionary<(ushort, ushort), (string, bool, CompxLayout)> BuildKnown()
    {
        var k = new Dictionary<(ushort, ushort), (string, bool, CompxLayout)>();
        void Add(ushort vid, string name, bool wired, CompxLayout layout, params ushort[] pids)
        {
            foreach (var pid in pids) k[(vid, pid)] = (name, wired, layout);
        }
        const ushort C = CompxProtocol.Vid, A = CompxProtocol.AtkVid;
        // ATK / VXE firmware (ATK Hub's device list)
        Add(C, "VXE Dragonfly R1", false, CompxLayout.Atk, 0xF58A, 0xF58E, 0xF505, 0xF503, 0xF50B, 0xF58D, 0xFB12);
        Add(C, "VXE Dragonfly R1", true, CompxLayout.Atk, 0xF58C, 0xF58F, 0xF506);
        Add(A, "VXE R1 SE+", false, CompxLayout.Atk, 0x1085);
        Add(A, "ATK mouse", false, CompxLayout.Atk, 0x101A, 0x101B, 0x104D, 0x1040);
        // Redragon (g49-web-control)
        Add(C, "Redragon M916 Pro / G49", false, CompxLayout.Redragon, 0xF55D, 0xF5D5);
        Add(C, "Redragon M916 Pro / G49", true, CompxLayout.Redragon, 0xF55E);
        Add(C, "Redragon M916 Pro 4K", false, CompxLayout.Redragon, 0xF54C, 0xF54F, 0xF55F);
        Add(C, "Redragon M916 Pro 4K", true, CompxLayout.Redragon, 0xF54E);
        return k;
    }

    public async Task RefreshAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var found = await Task.Run(Scan).ConfigureAwait(false);
            foreach (var old in _mice.Where(o => !found.Contains(o))) old.Dispose();
            _mice = found;
        }
        finally
        {
            _gate.Release();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private List<CompxMouse> Scan()
    {
        var result = new List<CompxMouse>();
        var log = new System.Text.StringBuilder();
        try
        {
            var all = HidCollection.Enumerate(new[] { CompxProtocol.Vid, CompxProtocol.AtkVid });
            log.AppendLine($"{all.Count()} HID collection(s) with vendor id 3554 / 373B.");
            foreach (var c in all)
                log.AppendLine($"  {c.Identity} MI {c.Interface} {c.UsagePage:X4}:{c.Usage:X4} in {c.InputLength} out {c.OutputLength} feature {c.FeatureLength}");
            // The settings channel is a vendor collection with report id 08 and 16 data bytes. Receivers expose
            // several; FF02:0002 (VXE R1) and FF04:0002 (ATK receivers, Redragon) are tried first. Some report a
            // longer maximum report size for the collection (other report ids), so only the minimum is checked.
            foreach (var group in all.Where(c => c.UsagePage >= 0xFF00 && c.OutputLength >= CompxProtocol.ReportLength &&
                                                 c.InputLength >= CompxProtocol.ReportLength && c.OutputLength <= 65)
                                     .GroupBy(c => c.Identity))
            {
                var first = group.First();
                bool known = Known.TryGetValue((first.Vid, first.Pid), out var info);
                // Unknown Compx products (keyboards share this vendor id) are only tried when they call themselves a mouse.
                // ATK's vendor id also covers NearLink / BITMOUSE dongles with another protocol: only listed ones are tried.
                if (!known && (first.Vid != CompxProtocol.Vid || !first.Product.Contains("mouse", StringComparison.OrdinalIgnoreCase)))
                {
                    log.AppendLine($"{first.Identity}: not a known Compx mouse receiver, skipped.");
                    continue;
                }
                var layout = known ? info.Layout : CompxLayout.Redragon;
                string id = $"compx:{first.Vid:X4}:{first.Pid:X4}";
                var existing = _mice.FirstOrDefault(m => m.Id == id);
                if (existing != null && existing.Settings != null) { result.Add(existing); continue; }

                // ATK receivers: only the Compx channels (FF04:0002 per ATK Hub, FF02:0002 like the VXE receivers);
                // their other vendor collections speak other protocols.
                var candidates = first.Vid == CompxProtocol.AtkVid
                    ? group.Where(c => (c.UsagePage == 0xFF04 || c.UsagePage == 0xFF02) && c.Usage == 0x0002).ToList()
                    : group.ToList();
                if (candidates.Count == 0)
                {
                    log.AppendLine($"{first.Identity} ({info.Name}): no FF04:0002 / FF02:0002 collection with 17-byte reports.");
                    continue;
                }
                var ordered = candidates.OrderByDescending(c => c.UsagePage == 0xFF04 && c.Usage == 0x0002 && first.Vid == CompxProtocol.AtkVid)
                                   .ThenByDescending(c => c.UsagePage == 0xFF02 && c.Usage == 0x0002)
                                   .ThenByDescending(c => c.UsagePage == 0xFF04)
                                   .ThenBy(c => c.UsagePage).ToList();
                string name = known ? info.Name : CleanName(first.Product);
                bool wired = known ? info.Wired : first.Product.Contains("wired", StringComparison.OrdinalIgnoreCase);
                CompxMouse? found = null;
                foreach (var c in ordered)
                {
                    var channel = HidChannel.Open(c);
                    string where = $"{c.Identity} {c.UsagePage:X4}:{c.Usage:X4}";
                    if (channel == null) { log.AppendLine($"{where}: could not be opened (in use exclusively by another app, or access denied)."); continue; }
                    var mouse = new CompxMouse(channel, id, name, wired, layout: layout);
                    // A short read decides whether this collection is the settings channel.
                    var probe = mouse.ReadFlash(CompxProtocol.AddrReportRate, 2);
                    if (probe != null && CompxProtocol.Rec2Ok(probe))
                    {
                        mouse.Read();
                        log.AppendLine($"{where}: answered the settings read; layout {layout}, {(mouse.Recognized ? "recognised" : "NOT recognised")}" +
                                       $"{(mouse.CidMid is { } cm ? $", cid/mid {cm.Cid},{cm.Mid}, DPI storage {mouse.DpiCodec}" : "")}.");
                        found = mouse;
                        break;
                    }
                    log.AppendLine(probe == null
                        ? $"{where}: no answer to the settings read (timed out: mouse asleep or switched off, or not the settings channel)."
                        : $"{where}: answered with an unexpected record {Convert.ToHexString(probe)}.");
                    mouse.Dispose();
                }
                // A sleeping mouse answers nothing: keep the most likely channel so the page can say "move the mouse".
                if (found == null && known && HidChannel.Open(ordered[0]) is { } sleepy)
                {
                    found = new CompxMouse(sleepy, id, name, wired, layout: layout);
                    log.AppendLine($"{first.Identity}: kept as \"not answering\" (move the mouse to wake it and press Rescan).");
                }
                if (found != null) result.Add(found);
            }
            Status = result.Count == 0 ? "No supported mouse found" : $"{result.Count} mouse/mice";
        }
        catch (Exception ex)
        {
            Status = "Scan failed: " + ex.Message;
            log.AppendLine("Scan failed: " + ex);
            Log.Error("Mouse scan", ex);
        }
        ScanLog = log.ToString();
        Log.Info("Mouse scan: " + Status);
        return result;
    }

    private static string CleanName(string product)
    {
        foreach (var suffix in new[] { " Dongle", " Receiver", " 2.4G", " Wireless Receiver" })
            if (product.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) product = product[..^suffix.Length];
        return string.IsNullOrWhiteSpace(product) ? "Compx mouse" : product.Trim();
    }

    public void Dispose()
    {
        foreach (var m in _mice) m.Dispose();
        _mice.Clear();
    }
}
