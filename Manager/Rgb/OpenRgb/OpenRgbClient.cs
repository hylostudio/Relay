using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace Relay.Manager.Rgb.OpenRgb;

/// <summary>
/// Minimal synchronous OpenRGB SDK client. OpenRGB keeps doing the hardware work (it already knows
/// hundreds of mice, headsets, mousemats and keyboards); Relay only asks it to switch modes and
/// colours. Every call has a timeout so a stalled server never blocks the caller for long.
/// </summary>
public sealed class OpenRgbClient : IDisposable
{
    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly object _io = new();

    private OpenRgbClient(TcpClient tcp, uint version, uint serverVersion)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
        ProtocolVersion = version;
        ServerVersion = serverVersion;
    }

    public uint ProtocolVersion { get; }
    public uint ServerVersion { get; }
    public bool DeviceListChanged { get; private set; }

    public static OpenRgbClient? TryConnect(string host, int port, int timeoutMs = 800)
    {
        var tcp = new TcpClient { NoDelay = true, ReceiveTimeout = 3000, SendTimeout = 3000 };
        try
        {
            if (!tcp.ConnectAsync(host, port).Wait(timeoutMs) || !tcp.Connected)
            {
                tcp.Dispose();
                return null;
            }
            var stream = tcp.GetStream();
            var name = Encoding.UTF8.GetBytes("Relay\0");
            Send(stream, 0, OpenRgbProtocol.SetClientName, name);

            var ver = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(ver, OpenRgbProtocol.ClientProtocolVersion);
            Send(stream, 0, OpenRgbProtocol.RequestProtocolVersion, ver);
            // OpenRGB 0.5 and older never answer this request; treat a timeout as protocol 0.
            uint server = 0;
            tcp.ReceiveTimeout = 600;
            try
            {
                var reply = ReceiveFor(stream, OpenRgbProtocol.RequestProtocolVersion, out _);
                if (reply.Length >= 4) server = BinaryPrimitives.ReadUInt32LittleEndian(reply);
            }
            catch (IOException) { }
            tcp.ReceiveTimeout = 3000;
            return new OpenRgbClient(tcp, Math.Min(server, OpenRgbProtocol.ClientProtocolVersion), server);
        }
        catch (Exception)
        {
            tcp.Dispose();
            return null;
        }
    }

    public List<OrgbController> ListControllers()
    {
        lock (_io)
        {
            DeviceListChanged = false;
            Send(_stream, 0, OpenRgbProtocol.RequestControllerCount, Array.Empty<byte>());
            var countBytes = Receive(OpenRgbProtocol.RequestControllerCount);
            uint count = countBytes.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(countBytes) : 0;
            var list = new List<OrgbController>();
            var ver = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(ver, ProtocolVersion);
            for (uint i = 0; i < count && i < 256; i++)
            {
                Send(_stream, i, OpenRgbProtocol.RequestControllerData, ver);
                var data = Receive(OpenRgbProtocol.RequestControllerData);
                try { list.Add(OpenRgbProtocol.ParseController(data, ProtocolVersion, (int)i)); }
                catch (ArgumentOutOfRangeException) { /* malformed controller: skip it */ }
            }
            return list;
        }
    }

    public void SetMode(int controller, int modeIndex, OrgbMode mode, bool save)
    {
        lock (_io) Send(_stream, (uint)controller, save ? OpenRgbProtocol.SaveMode : OpenRgbProtocol.UpdateMode,
            OpenRgbProtocol.ModePayload(modeIndex, mode, ProtocolVersion));
    }

    public void SetCustomMode(int controller)
    {
        lock (_io) Send(_stream, (uint)controller, OpenRgbProtocol.SetCustomMode, Array.Empty<byte>());
    }

    public void UpdateLeds(int controller, IReadOnlyList<uint> colors)
    {
        lock (_io) Send(_stream, (uint)controller, OpenRgbProtocol.UpdateLeds, OpenRgbProtocol.LedsPayload(colors));
    }

    private static void Send(NetworkStream s, uint device, uint packet, byte[] payload)
    {
        var header = OpenRgbProtocol.Header(device, packet, payload.Length);
        var all = new byte[header.Length + payload.Length];
        header.CopyTo(all, 0);
        payload.CopyTo(all, header.Length);
        s.Write(all, 0, all.Length);
    }

    private byte[] Receive(uint packetId)
    {
        var data = ReceiveFor(_stream, packetId, out bool listChanged);
        DeviceListChanged |= listChanged;
        return data;
    }

    /// <summary>Reads packets until one with <paramref name="packetId"/> arrives (others are notifications).</summary>
    private static byte[] ReceiveFor(NetworkStream s, uint packetId, out bool listChanged)
    {
        listChanged = false;
        var header = new byte[16];
        for (int guard = 0; guard < 64; guard++)
        {
            ReadExactly(s, header);
            if (header[0] != 'O' || header[1] != 'R' || header[2] != 'G' || header[3] != 'B')
                throw new IOException("OpenRGB stream out of sync");
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
            if (size > 16 * 1024 * 1024) throw new IOException("OpenRGB packet too large");
            var payload = new byte[size];
            ReadExactly(s, payload);
            if (id == packetId) return payload;
            if (id == OpenRgbProtocol.DeviceListUpdated) listChanged = true;
        }
        throw new IOException("OpenRGB did not answer the request");
    }

    private static void ReadExactly(NetworkStream s, byte[] buffer)
    {
        int done = 0;
        while (done < buffer.Length)
        {
            int n = s.Read(buffer, done, buffer.Length - done);
            if (n <= 0) throw new IOException("OpenRGB closed the connection");
            done += n;
        }
    }

    public void Dispose()
    {
        _stream.Dispose();
        _tcp.Dispose();
    }
}
