using System.Text;

namespace RayTuned.Core;

/// <summary>
/// A fake engine computer for the simulator. Answers the requests RayTuned uses to connect and back up a
/// ROM: OBD-II supported-PID queries, VIN (09 02), calibration ID (09 04), the Subaru SSM "init" handshake
/// (0xBF) and SSM flash reads (0xA0). A small set of live PIDs answer too, so the voltage preflight works.
/// Not a full live-data model — that comes with the logging stage.
/// </summary>
public sealed class SimulatedEcu
{
    public const int RequestId = 0x7E0;
    public const int ResponseId = 0x7E8;
    public const string Vin = "JF1VA1A60G9SIM001"; // fake 2016 WRX VIN (2015–2018 ECU, so tuning screens apply)

    private static readonly int[] Supported =
    {
        0x01, 0x04, 0x05, 0x06, 0x07, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10, 0x11,
        0x15, 0x1F, 0x23, 0x2F, 0x31, 0x33, 0x34, 0x3C, 0x42, 0x43, 0x44, 0x45, 0x46, 0x49, 0x4C, 0x5C,
    };

    private readonly Func<byte[]>? _rom;

    /// <summary>Fake trouble codes so the codes screen has something to show offline. Mode 04 clears them.
    /// (hi,lo) byte pairs: P0171 system too lean, P0301 cyl-1 misfire (stored); P0420 catalyst (pending).</summary>
    private readonly List<(int Hi, int Lo)> _storedDtcs = new() { (0x01, 0x71), (0x03, 0x01) };
    private readonly List<(int Hi, int Lo)> _pendingDtcs = new() { (0x04, 0x20) };
    private readonly List<(int Hi, int Lo)> _permanentDtcs = new();

    private byte[] DtcResponse(int sid, List<(int Hi, int Lo)> codes)
    {
        using var ms = new MemoryStream();
        ms.WriteByte((byte)sid);
        ms.WriteByte((byte)codes.Count);            // ISO 15765-4 CAN: a DTC-count byte follows the SID
        foreach (var (hi, lo) in codes) { ms.WriteByte((byte)hi); ms.WriteByte((byte)lo); }
        return ms.ToArray();
    }

    private byte[] ClearDtcs()
    {
        _storedDtcs.Clear();
        _pendingDtcs.Clear();
        _permanentDtcs.Clear();
        return B(0x44);
    }

    /// <summary>SUBUDS dynamic identifiers defined by the tester (0x2C 02): did → RAM ranges to read.</summary>
    private readonly Dictionary<int, List<(long Addr, int Len)>> _dynIds = new();

    /// <summary>Generic mode-22 DIDs the fake ECU answers directly (for testing the Mode22 reader).</summary>
    private static readonly Dictionary<int, byte[]> GenericDids = new()
    {
        [0xF40C] = new byte[] { 0x2E, 0xE0 }, // "engine speed" DID: 0x2EE0/4 = 3000
        [0xF442] = new byte[] { 0x37, 0x78 }, // "voltage" DID: 14200 mV
    };

    /// <summary>Flash blocks the tester wrote over 0xB6, by address — so a test can check the exact bytes sent.</summary>
    private readonly SortedDictionary<int, byte[]> _flashWrites = new();
    private bool _erased;
    /// <summary>True once an erase was asked for and nothing has opened the flash again since.</summary>
    public bool WasErased => _erased;
    /// <summary>True once the tester has jumped to the onboard kernel (0x10 0x42). A real chip only takes RequestDownload here.</summary>
    private bool _inKernel;
    private int _securityAccessSeen;

    /// <summary>How many SecurityAccess (0x27) requests the fake ECU has seen — a boot-loop-recovery write should send none.</summary>
    public int SecurityAccessSeen => _securityAccessSeen;

    /// <summary>Put the fake ECU in the "stuck in its onboard kernel" state (as after an interrupted write), for the recovery test.</summary>
    public void SetInKernel(bool on) => _inKernel = on;

    public SimulatedEcu(Func<byte[]>? rom = null)
    {
        _rom = rom;
        if (rom?.Invoke() is not { } r) return;
        _layout = RomLayout.For(r);
        _family = CalFamily.For(_layout?.CalId(r));
        if (_family?.Layout != _layout) return;
        if (_layout?.Method == EcuMethod.DensoKernel) Denso = new SimulatedDensoEcu(r, _layout);
        if (_layout?.Method == EcuMethod.DensoUpload) Sh7058 = new SimulatedSh7058Ecu(r);
    }

    private readonly RomLayout? _layout;
    private readonly CalFamily? _family;

    /// <summary>Set when the ROM is for a Denso ECU with its own kernel: how that ECU is unlocked, read and written.</summary>
    public SimulatedDensoEcu? Denso { get; }

    /// <summary>Set when the ROM is for a Denso SH7058.</summary>
    public SimulatedSh7058Ecu? Sh7058 { get; }

    /// <summary>The VIN it reports: a pretend car of the kind the loaded ROM is for. A WRX if that isn't known.</summary>
    public string ReportedVin => _family?.Prefixes[0] switch
    {
        "ZA1" => "JF1ZCAC16G9SIM001",
        "EA1" => "JF2SJABC5FHSIM001",
        "EP5" => "JF2GPACC8DHSIM001",
        "EH3" => "4S3GTAA62J3SIM001",
        "XE1" => "JF2SKAEC5LHSIM001",
        "XF2" => "JF1ZDBB16N8SIM001",
        "AF56" => "JF2SJGAC8EHSIM001",
        "LF9D" => "JF1VA1A60L9SIM001",
        "LT8D" => "4S4WMAAD5K3SIM001",
        "LT8J" => "4S4WMAAD5N3SIM001",
        "LG7D" => "4S3BWAG60L3SIM001",
        "LHB" => "JF1VBAA68N9SIM001",
        _ => Vin,
    };

    private byte[]? _later;

    /// <summary>The answer that follows the "busy" just given, if there is one.</summary>
    public byte[]? TakeLater() { lock (_lock) { var x = _later; _later = null; return x; } }

    /// <summary>The calibration ID it reports: the loaded ROM's own, like a real ECU.</summary>
    public string CalId => _calId ??= (_rom?.Invoke() is { } r ? RomLayout.For(r)?.CalId(r) : null) ?? SimulatedRom.CalId;
    private string? _calId;

    /// <summary>The code region as the fake bootloader received it (encrypted), assembled from the 0xB6 blocks.</summary>
    public byte[] WrittenCode()
    {
        using var ms = new MemoryStream();
        foreach (var kv in _flashWrites) ms.Write(kv.Value, 0, kv.Value.Length);
        return ms.ToArray();
    }

    // ---- UDS 0x2A periodic streaming, modelled on the real Hitachi SH7254x (see FAST_LOGGING notes) ----

    private readonly object _lock = new();
    private readonly HashSet<int> _unlocked = new();
    /// <summary>Active periodic PDIDs (low byte of F2xx), in the order they were started.</summary>
    private readonly List<int> _periodicActive = new();
    private readonly Dictionary<long, byte> _ramOverlay = new();
    public const int MaxPeriodicSlots = 5;

    /// <summary>How many 0x2A periodic identifiers are streaming right now.</summary>
    public int ActivePeriodic { get { lock (_lock) return _periodicActive.Count; } }

    /// <summary>When true the fake ECU refuses 0x2A outright (like an ECU without the periodic service).</summary>
    public bool RefusePeriodic { get; set; }

    /// <summary>Change one byte of the fake ECU's RAM, so a test can see a logged value move.</summary>
    public void PokeRam(long address, byte value) { lock (_lock) _ramOverlay[address] = value; }

    private byte RamByte(long address) =>
        _ramOverlay.TryGetValue(address, out var o) ? o
        : SubUdsDef.SimulatorRam.TryGetValue(address, out var v) ? v : (byte)0;

    /// <summary>
    /// The raw CAN frames one 10 ms periodic tick puts on the bus: PDID F2xx on 0x771+xx, byte 0 the PDID index,
    /// then the RAM bytes. Like the real ECU, only ONE contiguous block from the first defined range is sent
    /// (length = all the ranges' lengths added, max 7) — any later ranges are ignored, which is the quirk that
    /// forces one window per PDID.
    /// </summary>
    public List<CanFrame> PeriodicFrames()
    {
        lock (_lock)
        {
            var frames = new List<CanFrame>();
            foreach (var idx in _periodicActive)
            {
                if (!_dynIds.TryGetValue(0xF200 | idx, out var ranges) || ranges.Count == 0) continue;
                int len = Math.Min(7, ranges.Sum(r => r.Len));
                var data = new byte[8];
                data[0] = (byte)idx;
                for (int k = 0; k < len; k++) data[1 + k] = RamByte(ranges[0].Addr + k);
                frames.Add(new CanFrame(0x771 + idx, data));
            }
            return frames;
        }
    }

    /// <summary>ReadDataByPeriodicIdentifier (0x2A): 03 xx starts ONE PDID (F2xx), 04 stops every one.</summary>
    private byte[] Periodic(byte[] req)
    {
        if (RefusePeriodic) return B(0x7F, 0x2A, 0x11);
        if (req.Length >= 2 && req.U(1) == 0x04) { _periodicActive.Clear(); return B(0x6A); }
        if (req.Length < 3 || req.U(1) != 0x03) return B(0x7F, 0x2A, 0x12);
        if (!_unlocked.Contains(5)) return B(0x7F, 0x2A, 0x33);            // securityAccessDenied
        if (req.Length != 3) return B(0x7F, 0x2A, 0x31);                    // one PDID per request only
        int idx = req.U(2);
        if (!_dynIds.ContainsKey(0xF200 | idx)) return B(0x7F, 0x2A, 0x31); // not defined
        if (!_periodicActive.Contains(idx))
        {
            if (_periodicActive.Count >= MaxPeriodicSlots) return B(0x7F, 0x2A, 0x22); // 6th slot
            _periodicActive.Add(idx);
        }
        return B(0x6A);
    }

    public byte[] Handle(byte[] req)
    {
        lock (_lock) return HandleCore(req);
    }

    /// <summary>Engine speed reported on OBD-II PID 0x0C. Set 0 for "ignition on, engine off" (the flash preflight).</summary>
    public int EngineRpm { get; set; } = 3000;

    /// <summary>The only services an ECU stuck in its onboard kernel still answers; everything else gets silence.</summary>
    private static readonly HashSet<int> KernelServices = new() { 0x10, 0x11, 0x27, 0x31, 0x34, 0x37, 0x3E, 0xB6 };

    /// <summary>A test's own answer to a request, in place of the usual one: null leaves it to the simulator, and an empty one is no answer.</summary>
    public Func<byte[], byte[]?>? Answer { get; set; }

    private byte[] HandleCore(byte[] req)
    {
        if (req.Length == 0) return B(0x7F, 0x00, 0x13);
        if (Answer?.Invoke(req) is { } own) return own;
        if (FlexMark is { } mark && !_inKernel && req.Length == 7 && req.U(0) == 0x23 && req.U(1) == 0x14 && (req.U(2) << 24 | req.U(3) << 16 | req.U(4) << 8 | req.U(5)) == mark.At && req.U(6) == mark.Bytes.Length) return Concat(B(0x63), mark.Bytes);
        if (Denso?.Handle(req, out _later) is { } denso) return denso;
        if (Sh7058?.Handle(req) is { } sh7058) return sh7058;
        // Boot-looped: the kernel doesn't run the normal diagnostic stack — no OBD-II, SSM or UDS identity answers.
        if (_inKernel && !KernelServices.Contains(req.U(0))) return Array.Empty<byte>();
        if (NoSsm && (req.U(0) is 0xBF or 0xA0 or 0xA8)) return Array.Empty<byte>();
        return req.U(0) switch
        {
            0x01 => Mode01(req),
            0x03 => DtcResponse(0x43, _storedDtcs),
            0x07 => DtcResponse(0x47, _pendingDtcs),
            0x0A => DtcResponse(0x4A, _permanentDtcs),
            0x04 => ClearDtcs(),
            0x09 => req.Length >= 2 && req.U(1) == 0x02
                ? Concat(B(0x49, 0x02, 0x01), Encoding.ASCII.GetBytes(ReportedVin))
                : req.Length >= 2 && req.U(1) == 0x04
                    ? Concat(B(0x49, 0x04, 0x01), Encoding.ASCII.GetBytes(CalId))
                    : B(0x7F, 0x09, 0x12),
            // SSM init: FF, 3 id bytes, 5-byte ROM id ("SIM01"), capability bytes
            0xBF => Concat(B(0xFF, 0xA2, 0x10, 0x11, 0x53, 0x49, 0x4D, 0x30, 0x31), Fill(8, 0xFF)),
            0xA0 => RomRead(req),
            0xA8 => AddressRead(req),
            0x10 => SessionControl(req),
            0x2C => DefineOrClear(req),
            0x2A => Periodic(req),
            0x22 => ReadDataByIdentifier(req),
            0x23 => ReadMemoryByAddress(req),
            0x27 => SecurityAccess(req),
            0x34 => DownloadWindow(req),
            0x31 => RoutineControl(req),
            0xB6 => FlashBlock(req),
            0x37 => B(0x77),
            0x3E => B(0x7E, 0x00),
            _ => B(0x7F, req.U(0), 0x11),
        };
    }

    /// <summary>How many 0x23 ReadMemoryByAddress requests were answered (successfully or not).</summary>
    public int ReadMemoryRequests { get; private set; }

    /// <summary>When set, a 0x23 read longer than this is refused (7F 23 31) — like a link that can't carry the burst.</summary>
    public int? MaxReadLength { get; set; }

    /// <summary>Answer every key with "invalid key" (7F 27 35), like an ECU the key isn't for.</summary>
    public bool RejectKey { get; set; }

    /// <summary>Like a 2019–2021 ECU: SSM requests get silence, so everything has to go over UDS.</summary>
    public bool NoSsm { get; set; }

    /// <summary>ReadMemoryByAddress (0x23 0x24 00 a2 a1 a0 l1 l0): the FastECU read path, served from the flash ROM.</summary>
    private byte[] ReadMemoryByAddress(byte[] req)
    {
        ReadMemoryRequests++;
        if (req.Length != 8 || req.U(1) != 0x24) return B(0x7F, 0x23, 0x13);
        var flash = _rom?.Invoke();
        if (flash == null) return B(0x7F, 0x23, 0x22);
        int addr = (req.U(3) << 16) | (req.U(4) << 8) | req.U(5);
        int len = (req.U(6) << 8) | req.U(7);
        if (MaxReadLength is int max && len > max) return B(0x7F, 0x23, 0x31);
        if (addr < 0 || len < 1 || addr + len > flash.Length) return B(0x7F, 0x23, 0x31);
        return Concat(B(0x63), flash[addr..(addr + len)]);
    }

    /// <summary>SecurityAccess (0x27): odd sub = give a fixed seed; even sub = accept any key (the fake ECU doesn't check).</summary>
    /// <summary>
    /// In the car (as the dealer tool sees it): the bench session 10 43 is refused, the key is only answered in session
    /// 03 (silence otherwise), and 10 02 — with the key — is the way into the kernel. Off = a bench ECU.
    /// </summary>
    public bool InCar { get; set; }

    /// <summary>In-car ECU that ignores the functional (0x7DF) 10 03, so the flasher must send 7E0 10 03 itself.</summary>
    public bool IgnoresFunctionalSession { get; set; }

    /// <summary>In-car: refuse a seed request made outside session 03 (7F 27 22) instead of staying silent.</summary>
    public bool RefusesEarlySeed { get; set; }

    /// <summary>Answer 10 02 with this NRC instead of entering the kernel (e.g. 0x22 = conditions not correct).</summary>
    public int? RefuseProgrammingNrc { get; set; }

    private int _session = 0x01;

    /// <summary>Every single frame sent to another module or the functional id, in order (the quiet / wake broadcasts).</summary>
    public List<(int Id, byte[] Payload)> Broadcasts { get; } = new();

    /// <summary>A frame the ECU hears but doesn't answer (another module's id, or the functional 0x7DF).</summary>
    public void Overheard(int id, byte[] payload)
    {
        lock (_lock)
        {
            Broadcasts.Add((id, payload));
            if (Denso != null) { Denso.Overheard(id, payload); return; }
            if (id == 0x7DF && payload.Length >= 2 && payload.U(0) == 0x10 && !IgnoresFunctionalSession && !_inKernel)
                _session = payload.U(1);
        }
    }

    private byte[] SecurityAccess(byte[] req)
    {
        if (InCar && _session != 0x03) return RefusesEarlySeed ? B(0x7F, 0x27, 0x22) : Array.Empty<byte>(); // in the car, 27 works in session 03 only
        _securityAccessSeen++;
        if (req.Length < 2) return B(0x7F, 0x27, 0x13);
        int sub = req.U(1);
        if (sub % 2 == 1) return B(0x67, sub, 0x11, 0x22, 0x33, 0x44); // seed 11223344
        if (RejectKey) return B(0x7F, 0x27, 0x35);
        _unlocked.Add(sub - 1);
        return B(0x67, sub); // key accepted
    }

    /// <summary>DiagnosticSessionControl (0x10): 0x42 jumps to the onboard kernel, which is where RequestDownload is taken.</summary>
    private byte[] SessionControl(byte[] req)
    {
        if (req.Length < 2 || req.U(1) is not (0x01 or 0x02 or 0x03 or 0x43 or 0x42)) return B(0x7F, 0x10, 0x12);
        if (InCar && req.U(1) is 0x43 or 0x42) return B(0x7F, 0x10, 0x22);   // the bench way is refused in the car
        if (req.U(1) == 0x02)
        {
            if (!InCar) return B(0x7F, 0x10, 0x12);
            if (!_unlocked.Contains(1)) return B(0x7F, 0x10, 0x33);
            if (RefuseProgrammingNrc is int nrc) return B(0x7F, 0x10, (byte)nrc);
            _inKernel = true;
        }
        if (req.U(1) == 0x42) _inKernel = true;
        _session = req.U(1);
        if (req.U(1) == 0x01)
        {
            // Back to the default session: the ECU relocks, forgets dynamic identifiers and stops streaming.
            _unlocked.Clear();
            _dynIds.Clear();
            _periodicActive.Clear();
        }
        return B(0x50, req.U(1));
    }

    /// <summary>
    /// RequestDownload window (0x34 04 33 addr3 len3). Like a real chip: refused (7F 34 22) until the kernel is
    /// live, and refused (7F 34 31) for a window bigger than this ECU's flash. A good window is accepted (74 20)
    /// and clears any previous write state.
    /// </summary>
    private byte[] DownloadWindow(byte[] req)
    {
        if (!_inKernel) return B(0x7F, 0x34, 0x22);                 // healthy ECU: no download before the kernel
        if (_family?.Loader == 0x0605) return Array.Empty<byte>();  // a Legacy XT's own code drops it without a word, and only takes 31 first
        int len = req.Length >= 9 ? (req.U(6) << 16) | (req.U(7) << 8) | req.U(8) : 0;
        var flash = _rom?.Invoke();
        int start = _layout?.CodeStart ?? 0x6000;                    // the writable region of this ECU's flash
        if (req.Length < 9 || ((req.U(3) << 16) | (req.U(4) << 8) | req.U(5)) != start) return B(0x7F, 0x34, 0x31);
        if (len > (flash?.Length ?? 0) - start) return B(0x7F, 0x34, 0x31);   // window too big for this chip (wrong model)
        _flashWrites.Clear();
        _erased = false;
        return B(0x74, 0x20);
    }

    /// <summary>RoutineControl (0x31): erase (0x0201) and post-write checksum (0x0202).</summary>
    private byte[] RoutineControl(byte[] req)
    {
        if (req.Length < 4) return B(0x7F, 0x31, 0x13);
        int routine = (req.U(2) << 8) | req.U(3);
        if (routine == 0x0201) { _erased = true; _flashWrites.Clear(); }
        if (routine == 0x0202)
        {
            ChecksumRequests++;
            if (ChecksumNrc is int nrc && (ChecksumFailures is not int n || ChecksumRequests <= n))
                return B(0x7F, 0x31, nrc);
        }
        return B(0x71, req.U(1), req.U(2), req.U(3));
    }

    /// <summary>How many post-write checksum routines (31 01 02 02) were asked for.</summary>
    public int ChecksumRequests { get; private set; }

    /// <summary>When set, the checksum routine answers 7F 31 with this NRC (0x22 = flash doesn't add up).</summary>
    public int? ChecksumNrc { get; set; }

    /// <summary>With <see cref="ChecksumNrc"/>: refuse only the first this-many requests, then pass. Null = always.</summary>
    public int? ChecksumFailures { get; set; }

    /// <summary>SubaruTransferRequest (0xB6 addr3 data…): store the block; the real bootloader needs an erase first.</summary>
    private byte[] FlashBlock(byte[] req)
    {
        if (req.Length < 5 || !_erased) return B(0x7F, 0xB6, 0x24); // conditionsNotCorrect (not erased)
        int addr = (req.U(1) << 16) | (req.U(2) << 8) | req.U(3);
        _flashWrites[addr] = req[4..];
        return B(0xF6);
    }

    /// <summary>SUBUDS DynamicallyDefineDataIdentifier (0x2C): 03 = clear all, 02 = define a did by RAM address.</summary>
    private byte[] DefineOrClear(byte[] req)
    {
        if (req.Length >= 2 && req.U(1) == 0x03) { _dynIds.Clear(); _periodicActive.Clear(); return B(0x6C, 0x03); }
        if (req.Length >= 10 && req.U(1) == 0x02 && req.U(4) == 0x14)
        {
            int did = (req.U(2) << 8) | req.U(3);
            var ranges = new List<(long, int)>();
            for (int i = 5; i + 5 <= req.Length; i += 5)
            {
                long a = ((long)req.U(i) << 24) | ((long)req.U(i + 1) << 16) | ((long)req.U(i + 2) << 8) | (uint)req.U(i + 3);
                ranges.Add((a, req.U(i + 4)));
            }
            _dynIds[did] = ranges;
            return B(0x6C, 0x02, req.U(2), req.U(3));
        }
        return B(0x7F, 0x2C, 0x13);
    }

    /// <summary>ReadDataByIdentifier (0x22): the ECU ID (F182), a defined SUBUDS dynamic id (F3xx), or a generic DID.</summary>
    private byte[] ReadDataByIdentifier(byte[] req)
    {
        if ((req.Length - 1) % 2 != 0 || req.Length < 3) return B(0x7F, 0x22, 0x13);
        using var ms = new MemoryStream();
        ms.WriteByte(0x62);
        for (int i = 1; i + 1 < req.Length; i += 2)
        {
            int did = (req.U(i) << 8) | req.U(i + 1);
            if (did == 0xF182)
            {
                ms.Write(B(0xF1, 0x82, 0x53, 0x49, 0x4D, 0x30, 0x31), 0, 7); // "SIM01"
            }
            else if (_dynIds.TryGetValue(did, out var ranges))
            {
                ms.WriteByte((byte)(did >> 8)); ms.WriteByte((byte)did);
                foreach (var (addr, len) in ranges)
                    for (int k = 0; k < len; k++)
                        ms.WriteByte(RamByte(addr + k));
            }
            else if (GenericDids.TryGetValue(did, out var data))
            {
                ms.WriteByte((byte)(did >> 8)); ms.WriteByte((byte)did);
                ms.Write(data, 0, data.Length);
            }
            else return B(0x7F, 0x22, 0x31); // requestOutOfRange: identifier not defined
        }
        return ms.ToArray();
    }

    /// <summary>
    /// SSM live values the fake ECU keeps in "RAM", keyed by 24-bit address, chosen so the decoded gauge
    /// reads a believable cruise value (DAM 1.0, ~15 psi target boost, 65% wastegate, …). Addresses match
    /// <c>SsmAddressBook</c>'s simulator map.
    /// </summary>
    private static readonly Dictionary<int, byte> SsmRam = new()
    {
        [0x0000F9] = 16,                               // DAM 1.000
        [0x000046] = 128,                              // A/F sensor 1.000 lambda
        [0x000020] = 10,                               // injector 2.56 ms
        [0x00001D] = 100,                              // MAF 2.00 V
        [0x000024] = 200,                              // manifold rel. +10.4 psi
        [0x00003C] = 55,                               // intake cam +5.0 deg
        [0x000118] = 48,                               // exhaust cam -2.0 deg
        [0x00002F] = 0,                                // fan duty 0%
        [0x000009] = 128,                              // fuel correction 0%
        [0xF8B3C0] = 0xBF, [0xF8B3C1] = 0x71,          // target boost ~15 psi
        [0xF8B3C8] = 0x41, [0xF8B3C9] = 0x00,          // wastegate duty 65%
        [0xF8B3AC] = 0x5F, [0xF8B3AD] = 0x00,          // wastegate duty max 95%
        [0xF8B396] = 0x00, [0xF8B397] = 0x00,          // boost error ~0
    };

    /// <summary>The tune in it has flex fuel, so it has the six ethanol values: see <see cref="EthanolChannels"/>.</summary>
    public bool FlexFuel { get; set; }
    /// <summary>The same for a BRZ, FR-S or 86, which has a mark in its ROM that anyone may read.</summary>
    public (int At, byte[] Bytes)? FlexMark { get; set; }

    /// <summary>SSM read-addresses (A8 00 [addr x3]…): one byte back per address, in order.</summary>
    private byte[] AddressRead(byte[] req)
    {
        if (req.Length < 5 || (req.Length - 2) % 3 != 0) return B(0x7F, 0xA8, 0x13);
        int n = (req.Length - 2) / 3;
        var outBytes = new byte[1 + n];
        outBytes[0] = 0xE8;
        for (int i = 0; i < n; i++)
        {
            int addr = (req.U(2 + i * 3) << 16) | (req.U(3 + i * 3) << 8) | req.U(4 + i * 3);
            outBytes[1 + i] = addr - EthanolChannels.Place is >= 0 and < EthanolChannels.Count and var n1 ? (FlexFuel ? RamByte(EthanolChannels.Ram + n1) : (byte)0xFF)
                : SsmRam.TryGetValue(addr, out var v) ? v : (byte)(addr & 0xFF);
        }
        return outBytes;
    }

    private byte[] Mode01(byte[] req)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(0x41);
        for (int i = 1; i < req.Length; i++)
        {
            int pid = req.U(i);
            byte[]? data = pid % 0x20 == 0 ? SupportMask(pid) : pid == 0x0C ? B2(EngineRpm * 4) : Encode(pid);
            if (data != null)
            {
                ms.WriteByte((byte)pid);
                ms.Write(data, 0, data.Length);
            }
        }
        return ms.Length > 1 ? ms.ToArray() : B(0x7F, 0x01, 0x12);
    }

    private static byte[]? SupportMask(int baseId)
    {
        var inRange = Supported.Where(p => p > baseId && p <= baseId + 0x20).ToList();
        bool more = Supported.Any(p => p > baseId + 0x20);
        if (inRange.Count == 0 && !more) return null;
        var mask = new byte[4];
        foreach (var pid in inRange.Concat(more ? new[] { baseId + 0x20 } : Array.Empty<int>()))
        {
            int idx = pid - baseId - 1;
            mask[idx / 8] = (byte)(mask[idx / 8] | (0x80 >> (idx % 8)));
        }
        return mask;
    }

    /// <summary>
    /// Steady light-boost cruise values, enough for the connect preflight and for live-logging every
    /// parameter in the catalog. Each returns exactly <c>Obd2.PidLengths[pid]</c> bytes.
    /// </summary>
    private static byte[]? Encode(int pid) => pid switch
    {
        0x04 => B(179),                         // calculated load 70%
        0x05 => B(90 + 40),                     // coolant 90°C
        0x06 => B(131),                         // short term fuel trim +2.3%
        0x07 => B(124),                         // long term fuel trim -3.1%
        0x0B => B(180),                         // MAP 180 kPa
        0x0C => B2(3000 * 4),                   // 3000 rpm
        0x0D => B(60),                          // 60 km/h (~37 mph)
        0x0E => B(158),                         // timing 15 deg
        0x0F => B(30 + 40),                     // intake air temp 30°C
        0x10 => B2(1200),                       // MAF 12.00 g/s
        0x11 => B(115),                         // throttle 45%
        0x15 => B2(90 << 8),                    // rear O2 0.45 V
        0x1F => B2(600),                        // run time 600 s
        0x23 => B2(0),                          // fuel rail pressure
        0x2F => B(153),                         // fuel level 60%
        0x33 => B(100),                         // barometric 100 kPa (boost ≈ 11.6 psi)
        0x34 => B(0x80, 0x00, 0x00, 0x00),      // O2 lambda 1.000 (4-byte PID: ratio + voltage)
        0x42 => B2((int)(14.2 * 1000)),         // 14.2 V control module voltage
        0x43 => B2(306),                        // absolute load 120%
        0x44 => B2(32768),                      // commanded lambda 1.000
        0x45 => B(102),                         // relative throttle 40%
        0x46 => B(20 + 40),                     // ambient air temp 20°C
        0x49 => B(115),                         // accelerator pedal 45%
        0x4C => B(112),                         // commanded throttle 44%
        0x5C => B(95 + 40),                     // oil temp 95°C
        _ => null,
    };

    /// <summary>SSM block read of the pretend flash ROM: A0 00 [address x3] [length-1].</summary>
    private byte[] RomRead(byte[] req)
    {
        if (req.Length != 6) return B(0x7F, 0xA0, 0x13);
        var flash = _rom?.Invoke();
        if (flash == null) return B(0x7F, 0xA0, 0x22);
        int addr = (req.U(2) << 16) | (req.U(3) << 8) | req.U(4);
        int len = req.U(5) + 1;
        if (addr < 0 || addr + len > flash.Length) return B(0x7F, 0xA0, 0x31);
        return Concat(B(0xE0), flash[addr..(addr + len)]);
    }

    private static byte[] B(params int[] v)
    {
        var b = new byte[v.Length];
        for (int i = 0; i < v.Length; i++) b[i] = (byte)v[i];
        return b;
    }

    private static byte[] B2(int v) => new[] { (byte)(v >> 8), (byte)v };
    private static byte[] Fill(int n, int val) { var b = new byte[n]; Array.Fill(b, (byte)val); return b; }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var r = new byte[a.Length + b.Length];
        Array.Copy(a, r, a.Length);
        Array.Copy(b, 0, r, a.Length, b.Length);
        return r;
    }
}
