namespace RayTuned.Core;

/// <summary>
/// The simulator's Denso SH7058 side: the ECU's own loader, which takes a small program into RAM, and that program's
/// commands, as FastECU's source shows them. Strict on purpose, like <see cref="SimulatedDensoEcu"/>: a wrong key, a program whose
/// checksum doesn't add up, a write to flash that isn't blank or a buffer with the wrong CRC is refused. The CRC is worked
/// out bit by bit here, not with the flasher's table.
/// </summary>
public sealed class SimulatedSh7058Ecu
{
    private static readonly byte[] Seed = { 0x5D, 0x02, 0xB8, 0x77 };

    /// <summary>What the flash holds now.</summary>
    public byte[] Flash { get; }
    /// <summary>The uploaded program is running.</summary>
    public bool InKernel { get; private set; }
    /// <summary>Block starts that were erased, in order.</summary>
    public List<int> Erased { get; } = new();
    /// <summary>The kernel's flash-enable was given (a test write must never give it).</summary>
    public bool FlashOn { get; private set; }
    public int CommitRequests { get; private set; }
    /// <summary>Answer 10 43 as well as 10 03, like an ECU that knows both sessions.</summary>
    public bool BothSessions { get; set; }
    /// <summary>The next erase or commit at this address happens, but its answer gets lost.</summary>
    public int? LoseAnswerAt { get; set; }
    /// <summary>Refuse this many commits at this address, then take them.</summary>
    public (int Address, int Times) RefuseCommits { get; set; }

    private readonly HashSet<byte> _sessions = new();
    private bool _unlocked, _loader;
    private int _uploadLength = -1;
    private readonly SortedDictionary<uint, byte[]> _upload = new();
    private readonly byte[] _buffer = new byte[0x1000];

    public SimulatedSh7058Ecu(byte[] rom) => Flash = (byte[])rom.Clone();

    /// <summary>The ignition is switched off and on: the uploaded program is gone.</summary>
    public void PowerCycle() { InKernel = _unlocked = _loader = FlashOn = false; _sessions.Clear(); _upload.Clear(); _uploadLength = -1; }

    /// <summary>The ECU has a program to run. After a write that was cut off it doesn't, and only its loader answers.</summary>
    public bool HasProgram => RomLayout.Sh7058.Checksum.IsValid(Flash);

    /// <summary>The answer; null = not this part's business.</summary>
    public byte[]? Handle(byte[] q)
    {
        if (InKernel) return q.Length >= 5 && q[0] == 0xBE && q[1] == 0xEF ? Kernel(q) : Array.Empty<byte>();
        switch (q[0])
        {
            case 0x10 when q.Length == 2 && (q[1] == 0x03 || (q[1] == 0x43 && BothSessions)): _sessions.Add(q[1]); return new byte[] { 0x50, q[1] };
            case 0x10 when q.Length >= 2 && q[1] == 0x43: return No(0x10, 0x12);
            case 0x10 when q.Length >= 2 && q[1] is 0x02 or 0x42:
                byte[] want = _sessions.Contains(0x43) ? _sessions.Contains(0x03) ? new byte[] { 0x10, 0x02, 0x42 } : new byte[] { 0x10, 0x42 } : new byte[] { 0x10, 0x02 };
                if (!_unlocked || !q.AsSpan().SequenceEqual(want)) return No(0x10, 0x22);
                _loader = true;
                return new byte[] { 0x50, q[1] };
            case 0x27 when q.Length == 2 && q[1] == 0x01 && _sessions.Count > 0: return new byte[] { 0x67, 0x01, Seed[0], Seed[1], Seed[2], Seed[3] };
            case 0x27 when q.Length == 6 && q[1] == 0x02:
                _unlocked = q.AsSpan(2).SequenceEqual(DensoSh72531.SeedKey(Seed));
                return _unlocked ? new byte[] { 0x67, 0x02 } : No(0x27, 0x35);
            case 0x34:
                if (!_loader || q.Length != 9 || q[1] != 0x04 || q[2] != 0x33 || q[3] != 0xFF || q[4] != 0x30 || q[5] != 0x00) return No(0x34, 0x31);
                _uploadLength = (q[6] << 16) | (q[7] << 8) | q[8];
                _upload.Clear();
                return new byte[] { 0x74, 0x20 };
            case 0xB6:
                if (_uploadLength < 0 || q.Length != 4 + 128) return No(0xB6, 0x24);
                _upload[(uint)((q[1] << 16) | (q[2] << 8) | q[3])] = q[4..];
                return new byte[] { 0xF6 };
            case 0x37: return _uploadLength < 0 ? No(0x37, 0x24) : new byte[] { 0x77 };
            case 0x31:
                if (!q.AsSpan().SequenceEqual(new byte[] { 0x31, 0x01, 0x02, 0x02, 0x02 }) || !ProgramAddsUp()) return No(0x31, 0x22);
                InKernel = true;
                return new byte[] { 0x71, 0x01, 0x02, 0x02 };
        }
        // With no program in the flash, only the loader above answers.
        return HasProgram ? null : Array.Empty<byte>();
    }

    private bool ProgramAddsUp()
    {
        uint at = 0xFF3000;
        var all = new List<byte>();
        foreach (var (address, data) in _upload) { if (address != at) return false; all.AddRange(data); at += 128; }
        if (all.Count != _uploadLength || all.Count == 0) return false;
        var plain = DensoSh72531.DecryptPayload(all.ToArray());
        uint sum = 0;
        for (int i = 0; i < plain.Length; i += 4) sum += Bytes.U32(plain, i);
        return sum == 0x5AA5A55A;
    }

    private static uint SlowCrc(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var b in data) { crc ^= b; for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0x5AA5A55A : crc >> 1; }
        return crc ^ 0xFFFFFFFF;
    }

    private byte[] Kernel(byte[] q)
    {
        int n = (q[2] << 8) | q[3];
        byte cmd = q[4];
        if (cmd != 0x01 && q.Length != 4 + n) return Bad(cmd, 0x13);
        var d = q.AsSpan(5);
        switch (cmd)
        {
            case 0x01: return Yes(cmd, "Simulated SH7058 Kernel"u8.ToArray());
            case 0x02 when d.Length == 8:
            {
                int a = (int)Bytes.U32(q, 5), len = (int)Bytes.U32(q, 9);
                if (a < 0 || len <= 0 || a + len > Flash.Length) return Bad(cmd, 0x31);
                uint c = SlowCrc(Flash.AsSpan(a, len));
                return Yes(cmd, new[] { (byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c });
            }
            case 0x03 when d.Length == 6:
            {
                int a = (int)Bytes.U32(q, 5), len = (d[4] << 8) | d[5];
                return a < 0 || a + len > Flash.Length ? Bad(cmd, 0x31) : Yes(cmd, Flash[a..(a + len)]);
            }
            case 0x04: return Yes(cmd, new byte[] { 0x02, 0x7B });              // 635 / 50 = 12.7 V
            case 0x05: return Yes(cmd, new byte[] { 0, 0, 0x02, 0x10 });
            case 0x06: return Yes(cmd, new byte[] { 0, 0, 0x10, 0x00 });
            case 0x20: FlashOn = true; return Yes(cmd);
            case 0x21: FlashOn = false; return Yes(cmd);
            case 0x25 when d.Length == 4:
            {
                int a = (int)Bytes.U32(q, 5), len = a < 0x8000 ? 0x1000 : a == 0x8000 ? 0x18000 : 0x20000;
                if (!FlashOn || a < 0 || a >= Flash.Length || (a != 0x8000 && a % len != 0)) return Bad(cmd, 0x22);
                Array.Fill(Flash, (byte)0xFF, a, len);
                Erased.Add(a);
                return Lost(a) ? Array.Empty<byte>() : Yes(cmd);
            }
            case 0x22 when d.Length == 4 + 0x200:
                d[4..].CopyTo(_buffer.AsSpan((int)(Bytes.U32(q, 5) & 0xFFF)));
                return Yes(cmd);
            case 0x24 when d.Length == 10:
            {
                CommitRequests++;
                int a = (int)Bytes.U32(q, 5);
                if (RefuseCommits.Times > 0 && RefuseCommits.Address == a) { RefuseCommits = (a, RefuseCommits.Times - 1); return Bad(cmd, 0x72); }
                if (!FlashOn || a % 0x1000 != 0 || ((d[4] << 8) | d[5]) != 0x1000 || Bytes.U32(q, 11) != SlowCrc(_buffer)) return Bad(cmd, 0x31);
                if (Flash.AsSpan(a, 0x1000).IndexOfAnyExcept((byte)0xFF) >= 0) return Bad(cmd, 0x72);   // not blank
                _buffer.CopyTo(Flash, a);
                return Lost(a) ? Array.Empty<byte>() : Yes(cmd);
            }
            default: return Bad(cmd, 0x11);
        }
    }

    private bool Lost(int address)
    {
        if (LoseAnswerAt != address) return false;
        LoseAnswerAt = null;
        return true;
    }

    private static byte[] Yes(byte cmd, byte[]? data = null)
    {
        data ??= Array.Empty<byte>();
        int n = data.Length + 1;
        return new byte[] { 0xBE, 0xEF, (byte)(n >> 8), (byte)n, (byte)(cmd | 0x40) }.Concat(data).ToArray();
    }

    private static byte[] Bad(byte cmd, byte why) => new byte[] { 0xBE, 0xEF, 0x00, 0x03, 0x7F, cmd, why };
    private static byte[] No(byte service, byte why) => new byte[] { 0x7F, service, why };
}
