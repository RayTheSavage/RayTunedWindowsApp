namespace RayTuned.Core;

/// <summary>
/// The OBDX Pro VX's native DVI (Direct Vehicle Interface) binary protocol. DVI is binary and asynchronous —
/// the adapter pushes received CAN frames with no ELM "&gt;" prompt to wait for — so it logs about 25 Hz over
/// USB versus ~16 Hz in ELM text mode, on the same hardware. DVI hands over raw CAN frames (4-byte id +
/// payload), so it sits under RayTuned's own ISO-TP exactly like any raw-CAN cable.
///
/// Frame on the wire: <c>[command][length][data…][checksum]</c>, length = number of data bytes, checksum =
/// one's-complement of the 8-bit sum of command + length + data. Pinned against the gocan OBDX driver's byte
/// sequences (the VT/Wi-Fi reference; the VX may differ on the wire — trust the car over the reference).
/// </summary>
public static class ObdxDvi
{
    public const int CmdSend = 0x10;    // send one raw CAN frame (4-byte BE id + payload)
    public const int CmdRecv = 0x08;    // a received CAN frame, pushed by the adapter
    public const int CmdProto = 0x31;   // select protocol / set networking on-off
    public const int CmdConfig = 0x34;  // adapter config (bus speed, auto-formatting, filters)
    public const int CmdOpt = 0x24;     // options (e.g. network write-response status)
    public const int CmdInfo = 0x22;    // info read (firmware/model) — used as a liveness probe
    public const int CmdReset = 0x25;   // reset — avoid (re-enumerates the USB CDC port)

    /// <summary>A real DVI/CAN frame never carries more than a CAN frame's worth of data (4-byte id + 8 payload).</summary>
    public const int MaxFrameData = 12;

    /// <summary>Subaru diagnostic response ids: engine (2015–2021), RH850 UDS, 2022+ gateway.</summary>
    public static readonly int[] SubaruRxIds = { 0x7E8, 0x7AA, 0x76B };

    /// <summary>One's-complement of the 8-bit sum of command, length and every data byte.</summary>
    public static int Checksum(int command, byte[] data)
    {
        int sum = command + data.Length;
        foreach (var b in data) sum += b & 0xFF;
        return ~sum & 0xFF;
    }

    /// <summary>A full DVI frame: <c>[command][length][data…][checksum]</c>.</summary>
    public static byte[] Encode(int command, params byte[] data)
    {
        var f = new byte[2 + data.Length + 1];
        f[0] = (byte)command;
        f[1] = (byte)data.Length;
        data.CopyTo(f, 2);
        f[^1] = (byte)Checksum(command, data);
        return f;
    }

    /// <summary>Encode a raw CAN frame to send (0x10): 4-byte big-endian id, then the payload.</summary>
    public static byte[] SendCan(int id, byte[] payload)
    {
        var data = new byte[4 + payload.Length];
        data[0] = (byte)(id >> 24); data[1] = (byte)(id >> 16); data[2] = (byte)(id >> 8); data[3] = (byte)id;
        payload.CopyTo(data, 4);
        return Encode(CmdSend, data);
    }

    /// <summary>A CAN acceptance-filter config frame for <paramref name="id"/> in filter <paramref name="slot"/> (11-bit, pass, mask 0x7FF).</summary>
    public static byte[] FilterFrame(int slot, int id) => FilterFrame(slot, id, 0x7FF);

    /// <summary>A CAN acceptance-filter config frame passing ids where (id &amp; <paramref name="mask"/>) matches.</summary>
    public static byte[] FilterFrame(int slot, int id, int mask) => Encode(CmdConfig, new byte[]
    {
        0x00, (byte)slot,
        0x00,                   // 11-bit frame
        0x00,                   // filter type = pass
        0x01,                   // enabled
        (byte)(id >> 24), (byte)(id >> 16), (byte)(id >> 8), (byte)id,
        (byte)(mask >> 24), (byte)(mask >> 16), (byte)(mask >> 8), (byte)mask,
        0x00, 0x00, 0x00, 0x00,
    });

    /// <summary>One masked filter for every UDS 0x2A periodic id 0x770–0x77F (PDIDs F200–F204 arrive on 0x771–0x775).</summary>
    public static byte[] PeriodicFilterFrame(int slot) => FilterFrame(slot, 0x770, 0x7F0);

    /// <summary>Decode a received 0x08 frame's data into a CAN frame, or null if it isn't one.</summary>
    public static CanFrame? RecvCan(int command, byte[] data)
    {
        if (command != CmdRecv || data.Length is < 4 or > MaxFrameData) return null;
        int id = (data.U(0) << 24) | (data.U(1) << 16) | (data.U(2) << 8) | data.U(3);
        return new CanFrame(id, data[4..]);
    }

    /// <summary>
    /// Streaming parser: feed raw bytes, get out complete DVI frames. A "length" over 12 marks a stray byte —
    /// an ASCII ack from the ELM→DVI switch sitting ahead of the first binary reply — so it skips one byte and
    /// resyncs instead of stalling forever (the bug that once blocked DVI detection). Checksum mismatches also
    /// resync by one byte.
    /// </summary>
    public sealed class Parser
    {
        private readonly List<byte> _buf = new();

        public List<(int Cmd, byte[] Data)> Feed(byte[] chunk, int count)
        {
            for (int i = 0; i < count; i++) _buf.Add(chunk[i]);
            var outFrames = new List<(int, byte[])>();
            int pos = 0;
            while (_buf.Count - pos >= 3)
            {
                int len = _buf[pos + 1] & 0xFF;
                if (len > MaxFrameData) { pos += 1; continue; }
                int total = len + 3;
                if (_buf.Count - pos < total) break;
                int cmd = _buf[pos] & 0xFF;
                var data = new byte[len];
                for (int j = 0; j < len; j++) data[j] = _buf[pos + 2 + j];
                int chk = _buf[pos + total - 1] & 0xFF;
                if (Checksum(cmd, data) == chk) { outFrames.Add((cmd, data)); pos += total; }
                else pos += 1;
            }
            if (pos > 0) _buf.RemoveRange(0, pos);
            return outFrames;
        }

        public void Reset() => _buf.Clear();
    }
}
