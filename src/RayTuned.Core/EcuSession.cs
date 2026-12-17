namespace RayTuned.Core;

/// <summary>What RayTuned learned about the car on connect.</summary>
public sealed record EcuInfo(
    string TransportName,
    string? Vin,
    /// <summary>Subaru ROM ID (5 bytes, hex). Identifies the exact calibration; tune files must match it.</summary>
    string? RomId,
    string? SsmInitHex,
    IReadOnlySet<int> SupportedPids,
    /// <summary>Calibration ID read over OBD-II Mode 09 (e.g. "LF75300H") when the ECU answers it, else null.</summary>
    string? CalId = null,
    /// <summary>The 5-byte ECU id from UDS 22 F182 when it answered at connect (the SUBUDS logger key), else null.</summary>
    string? UdsEcuId = null)
{
    /// <summary>The car, worked out automatically from the VIN.</summary>
    public Vehicle Vehicle => VehicleDetector.Detect(Vin);

    /// <summary>A Subaru engine ECU answered (ROM ID or cal ID) and the VIN isn't some other make.</summary>
    public bool IsSubaruEcu =>
        (RomId != null || CalId != null) &&
        Vehicle.Platform != Platform.WrxVb &&
        (Vehicle.Platform.IsSubaru() || Vehicle.Platform == Platform.Unknown);
}

/// <summary>The adapter is working, but nothing on the car's CAN bus answered (ignition off, or no car).</summary>
public sealed class NoEcuAnswerException : IsoTpException
{
    public NoEcuAnswerException() : base("The cable is connected, but the ECU didn't answer. Is the ignition ON?") { }
}

/// <summary>One connection to one car: connect, find out what it supports, read the ROM.</summary>
public sealed class EcuSession
{
    public IEcuLink Link { get; }
    public EcuClient Ecu { get; }

    public EcuInfo? Info { get; private set; }

    public EcuSession(IEcuLink link)
    {
        Link = link;
        Ecu = new EcuClient(link);
    }

    public EcuSession(ICanTransport transport) : this(new CanLink(transport)) { }

    public async Task<EcuInfo> ConnectAsync(CancellationToken ct = default)
    {
        await Link.OpenAsync(ct).ConfigureAwait(false);
        return await IdentifyAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Opens the cable WITHOUT asking the car who it is — for boot-loop recovery, where the ECU is stuck in its
    /// onboard kernel and answers none of the identity requests a normal connect makes. <see cref="Info"/> stays null.
    /// </summary>
    public Task OpenForRecoveryAsync(CancellationToken ct = default) => Link.OpenAsync(ct);

    /// <summary>Asks the car who it is. Throws <see cref="NoEcuAnswerException"/> if nothing answers.</summary>
    public async Task<EcuInfo> IdentifyAsync(CancellationToken ct = default)
    {
        var pids = await Obd2.SupportedPidsAsync(Ecu, ct).ConfigureAwait(false);
        if (pids.Count == 0) throw new NoEcuAnswerException();

        var vin = await TryAsync(Obd2.ReadVinAsync(Ecu, ct)).ConfigureAwait(false);

        // Fast connect: ask UDS 22 F182 for the ECU id FIRST (~20 ms on a 2015–2021 WRX) and only fall back to SSM
        // init when it doesn't answer — on a 2019+ ECU SSM is never answered and each try burns a 1.5 s timeout. A
        // 2022+ WRX (FA24) answers neither on 0x7E0, so both are skipped. Same 5 bytes either way.
        string? udsId = null;
        Ssm.InitInfo? ssm = null;
        if (VehicleDetector.Detect(vin).Platform != Platform.WrxVb)
        {
            udsId = await TryAsync(SubUds.QuickIdAsync(Ecu, 500, ct)).ConfigureAwait(false);
            if (udsId == null) ssm = await TryAsync(Ssm.InitAsync(Ecu, ct)).ConfigureAwait(false);
        }
        var calId = await TryAsync(Obd2.ReadCalIdAsync(Ecu, ct)).ConfigureAwait(false);

        Info = new EcuInfo(
            TransportName: Link.DisplayName,
            Vin: vin,
            RomId: udsId ?? ssm?.RomId,
            SsmInitHex: ssm?.RawHex,
            SupportedPids: pids,
            CalId: calId,
            UdsEcuId: udsId);
        return Info;
    }

    /// <summary>
    /// Reads and backs up the ROM (twice, compared). A 2015–2021 WRX is read over UDS after a SecurityAccess
    /// unlock — Jengacat's FastECU technique, the one that works on this ECU. An FR-S / BRZ / 86 (FA20 Denso
    /// SH72531) is read over its on-board kernel, the way FastECU reads it. Any other Subaru falls back to the
    /// plain SSM read.
    /// </summary>
    public Task<RomBackup> BackupRomAsync(Action<string>? onNote = null, Action<string, double>? onProgress = null, CancellationToken ct = default)
    {
        var profile = EngineProfile.ForCalId(Info?.CalId);
        if (profile != null)
            return RomReader.BackupViaUdsAsync(Ecu, profile, WrxRomSize(), onNote: onNote, onProgress: onProgress, ct: ct);
        if (DensoSh72531Flasher.IsFa20Sh72531(Info?.CalId))
            return DensoSh72531Flasher.BackupAsync(Ecu, onNote, onProgress, ct);
        return RomReader.BackupAsync(Ecu, onNote, onProgress, ct);
    }

    /// <summary>2.5 MB for a 2019–2021 WRX (by platform or a 2.5 MB calibration prefix), else 2 MB.</summary>
    private int WrxRomSize()
    {
        bool late = Info?.Vehicle.Platform == Platform.WrxVaLate
            || (Info?.CalId is string c && (c.StartsWith("LF9") || c.StartsWith("LV9")));
        return late ? 0x280000 : 0x200000;
    }

    public Task CloseAsync() => Link.CloseAsync();

    private static async Task<T?> TryAsync<T>(Task<T?> task)
    {
        try { return await task.ConfigureAwait(false); }
        catch { return default; }
    }
}
