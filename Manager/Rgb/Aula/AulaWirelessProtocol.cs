using System.Diagnostics;
using Relay.Manager.Rgb.Hid;

namespace Relay.Manager.Rgb.Aula;

// F75 2.4 GHz protocol: independently documented by aula-f75-hub and OpenAula.
// This is not the 520-byte wired feature-report protocol. Only known table commands are permitted.
public static class AulaWirelessProtocol
{
    public const int ReportSize = 20, ChunkSize = 14;
    public static byte[] Packet(byte command, int total, int index, ReadOnlySpan<byte> payload)
    {
        if (total is < 1 or > 127 || index < 0 || index >= total || payload.Length > ChunkSize)
            throw new ArgumentException("Invalid AULA wireless packet");
        var b = new byte[ReportSize];
        b[0]=0x13; b[1]=command; b[2]=(byte)total; b[3]=(byte)index; b[4]=(byte)payload.Length;
        payload.CopyTo(b.AsSpan(5)); b[19]=Checksum(b); return b;
    }
    private static byte Checksum(byte[] b) => unchecked((byte)b.Take(19).Sum(x => (int)x));
    public static bool Valid(byte[] b) => b.Length == ReportSize && b[0]==0x13 && b[19]==Checksum(b);
    public static byte[][] Frames(byte command, byte[] table)
    {
        if (table.Length == 0) throw new ArgumentException("Empty table");
        int count=(table.Length+ChunkSize-1)/ChunkSize;
        return Enumerable.Range(0,count).Select(i=>Packet(command,count,i,table.AsSpan(i*ChunkSize,Math.Min(ChunkSize,table.Length-i*ChunkSize)))).ToArray();
    }
    public static byte[]? Assemble(IEnumerable<byte[]> frames, byte command, int length)
    {
        int count=(length+ChunkSize-1)/ChunkSize;
        var parts=new Dictionary<int,byte[]>();
        foreach(var b in frames)
        {
            if(!Valid(b)||b[1]!=command) continue;
            int idx=b[3];
            if(b[2]!=count || idx>=count || b[4]!=Math.Min(ChunkSize,length-idx*ChunkSize)) return null;
            var data=b.AsSpan(5,b[4]).ToArray();
            if(parts.TryGetValue(idx,out var old) && !old.SequenceEqual(data)) return null;
            parts[idx]=data;
        }
        return parts.Count==count ? Enumerable.Range(0,count).SelectMany(i=>parts[i]).ToArray() : null;
    }
    public static bool SafeConfig(byte[] b) => AulaProtocol.ValidConfig(b) &&
        !b.AsSpan(13,8).SequenceEqual(b.AsSpan(0,8)) && b[15]<=1 && b[18]<=3 && b[26]<=1 && b[27]<=2 && b[24]<=40;
}

internal sealed class AulaWirelessTransport : IDisposable
{
    private readonly IReportTransport _channel;
    private bool _failedWrite;
    internal AulaWirelessTransport(IReportTransport channel) => _channel=channel;
    // Shared with the C++ battery process; hold for the entire table operation, not just individual packets.
    internal static T Exclusive<T>(Func<T> action)
    {
        using var mutex=new Mutex(false,@"Local\RelayAulaReceiver");
        bool held=false;
        try {
            try { held=mutex.WaitOne(5000); } catch(AbandonedMutexException) { held=true; }
            if(!held) throw new IOException("AULA receiver busy. Try again after the battery poll.");
            return action();
        } finally { if(held) mutex.ReleaseMutex(); }
    }
    internal void RequireF75()
    {
        // OEM model query (0x05), sixth payload byte 0xCD for the standard F75.
        // Shared receiver VID/PID alone is never authorization to write another keyboard.
        _channel.Flush();
        if(!_channel.Write(AulaWirelessProtocol.Packet(0x05,1,0,ReadOnlySpan<byte>.Empty)))
            throw new IOException("AULA F75 model query failed.");
        var clock=Stopwatch.StartNew();
        while(clock.ElapsedMilliseconds<1200) {
            var b=_channel.Read(Math.Max(1,1200-(int)clock.ElapsedMilliseconds));
            if(b==null) break;
            if(!AulaWirelessProtocol.Valid(b)||b[1]!=0x05||b[3]!=0) continue;
            if(b[2] is >0 and <128 && b[4] is >=6 and <=14 && b[10]==0xCD) return;
            break;
        }
        throw new IOException("Receiver did not identify a standard F75 (model 0xCD). Configuration is unavailable for this firmware.");
    }
    internal byte[] Read(byte command,int length)
    {
        for(int attempt=0;attempt<3;attempt++) {
            _channel.Flush();
            if(!_channel.Write(AulaWirelessProtocol.Packet(command,1,0,ReadOnlySpan<byte>.Empty))) break;
            var packets=new List<byte[]>(); var clock=Stopwatch.StartNew();
            while(clock.ElapsedMilliseconds<1800) {
                var b=_channel.Read(Math.Min(350,Math.Max(1,1800-(int)clock.ElapsedMilliseconds)));
                if(b==null) break;
                if(!AulaWirelessProtocol.Valid(b)||b[1]!=command) continue;
                int count=(length+13)/14, idx=b[3];
                if(b[2]!=count||idx>=count||b[4]!=Math.Min(14,length-idx*14)) break;
                var old=packets.FirstOrDefault(p=>p[3]==idx);
                if(old!=null && !old.SequenceEqual(b)) break;
                if(old==null) packets.Add(b);
                if(packets.Count==count) {
                    var data=AulaWirelessProtocol.Assemble(packets,command,length);
                    if(data!=null) return data;
                    break;
                }
            }
            Thread.Sleep(40);
        }
        throw new IOException("Incomplete AULA wireless table. Wake the keyboard, release keys, close AULA Hub and retry. No configuration write was sent by this read.");
    }
    internal byte[] StableRead(byte command,int length)
    {
        var first=Read(command,length); var second=Read(command,length);
        if(!first.SequenceEqual(second)) throw new IOException("AULA wireless reads disagree; refusing to write.");
        return first;
    }
    internal void WriteChecked(byte command,byte read,byte[] data)
    {
        if(_failedWrite) throw new IOException("An earlier wireless write failed. Reconnect and use the wired utility to inspect the keyboard.");
        if(!((command==4&&read==0x44&&data.Length==128&&AulaWirelessProtocol.SafeConfig(data)) ||
            (command==9&&read==0x49&&data.Length==490) || (command==2&&read==0x42&&data.Length==378)))
            throw new ArgumentException("Unsupported wireless table write");
        try {
            _channel.Flush();
            foreach(var frame in AulaWirelessProtocol.Frames(command,data)) {
                if(!_channel.Write(frame)) throw new IOException("AULA wireless output failed.");
                var clock=Stopwatch.StartNew(); bool ack=false;
                while(clock.ElapsedMilliseconds<650) {
                    var reply=_channel.Read(Math.Max(1,650-(int)clock.ElapsedMilliseconds));
                    if(reply==null) break;
                    if(!AulaWirelessProtocol.Valid(reply)||reply[1]!=command) continue;
                    if(!reply.SequenceEqual(frame)) throw new IOException("Unexpected AULA acknowledgement.");
                    ack=true; break;
                }
                if(!ack) throw new IOException("AULA wireless acknowledgement missing.");
                Thread.Sleep(20);
            }
            Thread.Sleep(500);
            if(!StableRead(read,data.Length).SequenceEqual(data)) throw new IOException("AULA wireless read-back differs.");
        } catch(Exception ex) {
            _failedWrite=true;
            throw new IOException("Wireless write stopped; some changes may already be applied. No write retries. Inspect over USB before trying again. "+ex.Message,ex);
        }
    }
    public void Dispose()=>_channel.Dispose();
}
