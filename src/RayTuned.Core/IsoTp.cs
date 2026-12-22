using System.IO;

namespace RayTuned.Core;

public class IsoTpException : Exception
{
    public IsoTpException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>The cable itself failed, not the ECU: a USB fault, or it was unplugged.</summary>
public sealed class CableException : IsoTpException
{
    public CableException(Exception inner) : base($"The cable stopped responding ({inner.Message.TrimEnd('.')})", inner) { }
}

/// <summary>
/// ISO-TP (ISO 15765-2): how messages longer than 8 bytes are split across CAN frames. Needed for VIN
/// reads and multi-value requests, and for ROM read/flash. RayTuned does this itself on any raw-CAN cable.
/// </summary>
public sealed class IsoTp
{
    private readonly ICanTransport _transport;

    public IsoTp(ICanTransport transport) => _transport = transport;

    /// <summary>Split <paramref name="payload"/> into CAN frames (padded to 8 bytes, like Subaru does).</summary>
    public static List<CanFrame> Segment(int id, byte[] payload)
    {
        if (payload.Length <= 7)
            return new List<CanFrame> { new(id, Pad(Concat(new[] { (byte)payload.Length }, payload))) };

        if (payload.Length > 4095) throw new ArgumentException($"ISO-TP message too long: {payload.Length}");
        var frames = new List<CanFrame>();
        var first = new byte[8];
        first[0] = (byte)(0x10 | (payload.Length >> 8));
        first[1] = (byte)(payload.Length & 0xFF);
        Array.Copy(payload, 0, first, 2, 6);
        frames.Add(new CanFrame(id, first));

        int offset = 6, seq = 1;
        while (offset < payload.Length)
        {
            int end = Math.Min(offset + 7, payload.Length);
            var body = new byte[1 + (end - offset)];
            body[0] = (byte)(0x20 | seq);
            Array.Copy(payload, offset, body, 1, end - offset);
            frames.Add(new CanFrame(id, Pad(body)));
            offset = end;
            seq = (seq + 1) & 0x0F;
        }
        return frames;
    }

    /// <summary>Send a request and wait for the full answer.</summary>
    public async Task<byte[]> RequestAsync(int txId, int rxId, byte[] payload, long timeoutMs = 1000, CancellationToken ct = default)
    {
        _transport.ClearReceive();
        await SendAsync(txId, rxId, payload, timeoutMs, ct).ConfigureAwait(false);
        return await ReceiveAsync(txId, rxId, timeoutMs, ct).ConfigureAwait(false);
    }

    public async Task SendAsync(int txId, int rxId, byte[] payload, long timeoutMs = 1000, CancellationToken ct = default)
    {
        var frames = Segment(txId, payload);
        await _transport.SendAsync(frames[0], ct).ConfigureAwait(false);
        int index = 1;
        while (index < frames.Count)
        {
            var fc = await AwaitFrameAsync(rxId, timeoutMs, ct).ConfigureAwait(false)
                     ?? throw new IsoTpException("ECU did not send flow control");
            if (fc.Data.Length < 3) throw new IsoTpException($"Bad flow control frame: {fc}");
            switch (fc.Data.U(0))
            {
                case 0x30: break;         // clear to send
                case 0x31: continue;      // ECU says wait; read the next flow control
                default: throw new IsoTpException($"ECU refused the message: {fc}");
            }
            int blockSize = fc.Data.U(1);
            long stMinMs = SeparationMs(fc.Data.U(2));
            int sentInBlock = 0;
            while (index < frames.Count && (blockSize == 0 || sentInBlock < blockSize))
            {
                if (stMinMs > 0) await PauseAsync(stMinMs, ct).ConfigureAwait(false);
                await _transport.SendAsync(frames[index], ct).ConfigureAwait(false);
                index++;
                sentInBlock++;
            }
        }
    }

    public async Task<byte[]> ReceiveAsync(int txId, int rxId, long timeoutMs = 1000, CancellationToken ct = default)
    {
        var first = await AwaitFrameAsync(rxId, timeoutMs, ct).ConfigureAwait(false)
                    ?? throw new IsoTpException("No response from ECU (timeout)");
        int pci = first.Data.U(0) & 0xF0;
        if (pci == 0x00)
        {
            int len = first.Data.U(0) & 0x0F;
            if (first.Data.Length <= len) throw new IsoTpException($"Cut-off frame from ECU: {first}");
            return first.Data[1..(1 + len)];
        }
        if (pci == 0x10)
        {
            if (first.Data.Length < 3) throw new IsoTpException($"Cut-off frame from ECU: {first}");
            int len = ((first.Data.U(0) & 0x0F) << 8) | first.Data.U(1);
            using var outBuf = new MemoryStream();
            outBuf.Write(first.Data, 2, Math.Min(6, first.Data.Length - 2));
            // Flow control: "send everything, no delay"
            await _transport.SendAsync(new CanFrame(txId, new byte[] { 0x30, 0, 0, 0, 0, 0, 0, 0 }), ct).ConfigureAwait(false);
            int expectedSeq = 1;
            while (outBuf.Length < len)
            {
                var cf = await AwaitFrameAsync(rxId, timeoutMs, ct).ConfigureAwait(false)
                         ?? throw new IsoTpException("ECU stopped mid-message");
                int b0 = cf.Data.U(0);
                if ((b0 & 0xF0) != 0x20) continue;
                if ((b0 & 0x0F) != expectedSeq) throw new IsoTpException("Frames arrived out of order");
                expectedSeq = (expectedSeq + 1) & 0x0F;
                outBuf.Write(cf.Data, 1, cf.Data.Length - 1);
            }
            return outBuf.ToArray()[..len];
        }
        throw new IsoTpException($"Unexpected frame from ECU: {first}");
    }

    private async Task<CanFrame?> AwaitFrameAsync(int id, long timeoutMs, CancellationToken ct)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0) return null;
            var frame = await _transport.ReceiveAsync(remaining, ct).ConfigureAwait(false);
            if (frame == null) return null;
            if (frame.Id == id && frame.Data.Length > 0) return frame;
        }
    }

    /// <summary>
    /// Waits at least this long. Windows timers tick every 15.6 ms, so a 1 ms Task.Delay between the 38 frames of a flash
    /// page would make a write take most of an hour; short waits are timed with the high-resolution clock instead.
    /// </summary>
    private static async Task PauseAsync(long ms, CancellationToken ct)
    {
        if (ms > 16) { await Task.Delay((int)ms, ct).ConfigureAwait(false); return; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalMilliseconds < ms) Thread.Yield();
    }

    private static long SeparationMs(int raw) => raw switch
    {
        >= 1 and <= 0x7F => raw,
        >= 0xF1 and <= 0xF9 => 1,
        _ => 0,
    };

    private static byte[] Pad(byte[] b) => b.Length >= 8 ? b : Concat(b, new byte[8 - b.Length]);

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var r = new byte[a.Length + b.Length];
        Array.Copy(a, r, a.Length);
        Array.Copy(b, 0, r, a.Length, b.Length);
        return r;
    }
}
