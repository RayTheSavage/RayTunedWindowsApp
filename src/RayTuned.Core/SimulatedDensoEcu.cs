namespace RayTuned.Core;

/// <summary>
/// The simulator's Denso side (SH72531 and MPC574xR): the way into the on-board kernel and the kernel itself, as FastECU's
/// source shows them. It's strict on purpose. A wrong key, a step out of order, or a page before the erase is refused, and
/// the final checksum is worked out from what was really written. It's a model of the source, not a recording of a car.
/// </summary>
public sealed class SimulatedDensoEcu
{
    private readonly RomLayout _layout;
    private readonly byte[] _windowArgs;
    private int Start => _layout.CodeStart;
    private int Length => _layout.CodeLength;
    private static readonly byte[] Seed = { 0x9C, 0x41, 0xE7, 0x0B };

    /// <summary>What the flash holds now, in plain bytes.</summary>
    public byte[] Flash { get; }
    /// <summary>A bare ECU on a bench instead of one in a car.</summary>
    public bool Bench { get; set; }
    /// <summary>The on-board kernel is running.</summary>
    public bool InKernel { get; private set; }
    /// <summary>The flash was erased and hasn't passed the checksum since.</summary>
    public bool NoProgram { get; private set; }
    public int EraseRequests { get; private set; }
    public int JumpRequests { get; private set; }
    public int PagesWritten { get; private set; }
    /// <summary>Page addresses whose next answers get lost, with how many to lose. The page itself is stored.</summary>
    public Dictionary<int, int> LoseAnswers { get; } = new();
    /// <summary>Every page is refused from this address on.</summary>
    public int? RefuseFrom { get; set; }
    /// <summary>One bit goes wrong in the page at this address, so the checksum can't add up.</summary>
    public int? CorruptAt { get; set; }

    private int _session = 0x01;
    private bool _unlocked, _window, _reading, _erased;

    public SimulatedDensoEcu(byte[] rom, RomLayout layout)
    {
        Flash = (byte[])rom.Clone();
        _layout = layout;
        // Written out per ECU, not worked out the way the flasher does it, so a mistake there shows up here.
        _windowArgs = Convert.FromHexString(layout.Id switch
        {
            "mpc5743" => "044408FAC00000173F00",
            "mpc5746" => "044408FAC000003D3F00",
            _ => "04440000800000137F00",
        });
    }

    /// <summary>As after a write that was cut off: erased, and waiting in the kernel.</summary>
    public void CutOff()
    {
        Array.Fill(Flash, (byte)0xFF, Start, Length);
        InKernel = NoProgram = true;
        _window = _reading = _erased = false;
    }

    /// <summary>The answer; null = not this part's business. <paramref name="later"/> is a second answer that follows a "busy".</summary>
    public byte[]? Handle(byte[] q, out byte[]? later)
    {
        later = null;
        switch (q[0])
        {
            case 0x10 when q.Length == 2: return Session(q[1]);
            case 0x22 when q.Length == 3 && q[1] == 0x10 && q[2] == 0x1D && !InKernel:
                return new byte[] { 0x62, 0x10, 0x1D, (byte)(Bench ? 0xFF : 0x00) };
            case 0x27 when q.Length >= 2 && q[1] is 0x61 or 0x62: return Key(q);
        }
        if (!InKernel) return q[0] is 0x23 or 0x34 or 0x35 or 0x31 or 0x37 or 0xB6 or 0xB7 ? No(q[0], 0x22) : null;

        switch (q[0])
        {
            case 0x34:
                if (!q.AsSpan(1).SequenceEqual(_windowArgs)) return No(0x34, 0x31);
                _window = true; _reading = _erased = false;
                return new byte[] { 0x74, 0x20, 0x01, 0x05 };
            case 0x35:
                if (!_window || !q.AsSpan(1).SequenceEqual(_windowArgs)) return No(0x35, 0x24);
                _reading = true;
                return new byte[] { 0x75, 0x20, 0x01, 0x01 };
            case 0xB7: return ReadPage(q);
            case 0xB6: return WritePage(q);
            case 0x37: _reading = _window = _erased = false; return new byte[] { 0x77 };
            case 0x31: return Routine(q, out later);
            case 0x3E: return new byte[] { 0x7E, 0x00 };
            default: return Array.Empty<byte>();   // no OBD-II, SSM or identity in the kernel
        }
    }

    /// <summary>A frame for every module (0x7DF). Only "back to normal" matters to this ECU.</summary>
    public void Overheard(int id, byte[] payload)
    {
        if (id == 0x7DF && payload.Length == 2 && payload[0] == 0x10 && payload[1] == 0x01) Session(0x01);
    }

    private byte[] Session(byte sub)
    {
        switch (sub)
        {
            case 0x5F:
                if (InKernel) return new byte[] { 0x50, 0x5F };
                return new byte[] { 0x50, (byte)(_session == 0x63 && _unlocked ? 0x63 : 0x01) };
            case 0x63 when !Bench && !InKernel: _session = 0x63; return new byte[] { 0x50, 0x63 };
            case 0x43 when Bench && !InKernel: _session = 0x43; return new byte[] { 0x50, 0x43 };
            case 0x62 or 0x42:
                JumpRequests++;
                if (InKernel || !_unlocked || _session != sub + 1) return No(0x10, 0x22);
                InKernel = true;
                return new byte[] { 0x50, sub };
            case 0x01:
                _session = 0x01; _unlocked = _window = _reading = _erased = false;
                InKernel = NoProgram;   // with nothing in the flash there's no program to go back to
                return new byte[] { 0x50, 0x01 };
            case 0x03 when !InKernel: return new byte[] { 0x50, 0x03 };
            default: return No(0x10, 0x12);
        }
    }

    private byte[] Key(byte[] q)
    {
        if (_session is not (0x63 or 0x43) || InKernel) return No(0x27, 0x22);
        if (q[1] == 0x61) return new byte[] { 0x67, 0x61, Seed[0], Seed[1], Seed[2], Seed[3] };
        if (!q.AsSpan(2).SequenceEqual(DensoSh72531.SeedKey(Seed))) return No(0x27, 0x35);
        _unlocked = true;
        return new byte[] { 0x67, 0x62 };
    }

    /// <summary>The page's file offset, or null if the address isn't a page in the window.</summary>
    private int? PageAt(byte[] q)
    {
        if (q.Length < 5) return null;
        long a = (((long)q[1] << 24) | ((long)q[2] << 16) | ((long)q[3] << 8) | q[4]) - _layout.CpuBase;
        return a >= Start && a + 0x100 <= Start + Length && a % 0x100 == 0 ? (int)a : null;
    }

    private byte[] ReadPage(byte[] q)
    {
        if (!_reading || q.Length != 5 || PageAt(q) is not int a) return No(0xB7, 0x31);
        if (Lost(a)) return Array.Empty<byte>();
        var r = new byte[0x101];
        r[0] = 0xF7;
        DensoSh72531.EncryptPayload(Flash.AsSpan(a, 0x100)).CopyTo(r, 1);
        return r;
    }

    private byte[] WritePage(byte[] q)
    {
        if (!_erased || q.Length != 0x105 || PageAt(q) is not int a) return No(0xB6, 0x24);
        if (a >= RefuseFrom) return No(0xB6, 0x72);
        DensoSh72531.DecryptPayload(q.AsSpan(5)).CopyTo(Flash, a);
        if (a == CorruptAt) Flash[a + 7] ^= 0x10;
        PagesWritten++;
        return Lost(a) ? Array.Empty<byte>() : new byte[] { 0xF6 };
    }

    private bool Lost(int address)
    {
        if (!LoseAnswers.TryGetValue(address, out int n) || n <= 0) return false;
        LoseAnswers[address] = n - 1;
        return true;
    }

    private byte[] Routine(byte[] q, out byte[]? later)
    {
        later = null;
        if (q.AsSpan().SequenceEqual(new byte[] { 0x31, 0x01, 0x02, 0x01, 0xFF, 0xFF, 0xFF, 0xFF }))
        {
            EraseRequests++;
            if (!_window || _reading) return No(0x31, 0x24);
            Array.Fill(Flash, (byte)0xFF, Start, Length);
            _erased = NoProgram = true;
            later = new byte[] { 0x71, 0x01, 0x02, 0x01 };
            return No(0x31, 0x78);   // busy; the real answer follows
        }
        if (q.AsSpan().SequenceEqual(new byte[] { 0x31, 0x01, 0x02, 0x02, 0x01 }))
        {
            if (_erased || !_layout.Checksum.IsValid(Flash)) { later = No(0x31, 0x22); return No(0x31, 0x78); }
            NoProgram = false;
            later = new byte[] { 0x71, 0x01, 0x02, 0x02 };
            return No(0x31, 0x78);
        }
        return No(0x31, 0x31);
    }

    private static byte[] No(byte service, byte why) => new byte[] { 0x7F, service, why };
}
