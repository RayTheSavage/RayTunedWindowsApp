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
    string? UdsEcuId = null,
    /// <summary>The ECU didn't say which calibration it has, so <see cref="CalId"/> is the one its ECU ID belongs to.</summary>
    bool CalIdFromEcuId = false)
{
    /// <summary>The car, worked out automatically from the VIN.</summary>
    public Vehicle Vehicle => VehicleDetector.Detect(Vin);

    /// <summary>What's known about the ECU's calibration, or null if it doesn't report one RayTuned knows.</summary>
    public CalFamily? Family => CalFamily.For(CalId);

    /// <summary>The kind of ECU, by its calibration, or by the VIN when it doesn't report one.</summary>
    public RomLayout? Layout => Family?.Layout ?? (!string.IsNullOrWhiteSpace(CalId) ? null : Vehicle.Platform switch
    {
        Platform.BrzGen1 => RomLayout.Sh72531,
        Platform.BrzGen2 => RomLayout.Mpc5746,
        Platform.WrxVb => RomLayout.Rh850,
        _ => null,
    });

    /// <summary>The ECU can be read with one of FastECU's methods.</summary>
    public bool CanRead => Layout is { Method: not EcuMethod.None };

    /// <summary>Why RayTuned won't write to this car, or null. 2022 and newer cars aren't written yet, whatever they report, nor is the Legacy XT or Outback XT.</summary>
    public string? NoWrite =>
        Vehicle.Year >= 2022 || Vehicle.Platform is Platform.WrxVb or Platform.BrzGen2 ? CalFamily.NoWrite2022 : Family?.NoWrite;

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

        var vin = await TryAsync(Obd2.ReadVinAsync(Ecu, ct), ct).ConfigureAwait(false);

        // Fast connect: ask UDS 22 F182 for the ECU id FIRST (~20 ms on a 2015–2021 WRX) and only fall back to SSM
        // init when it doesn't answer — on a 2019+ ECU SSM is never answered and each try burns a 1.5 s timeout. A
        // 2022+ WRX (FA24) answers neither on 0x7E0, so both are skipped. Same 5 bytes either way.
        string? udsId = null;
        Ssm.InitInfo? ssm = null;
        if (VehicleDetector.Detect(vin).Platform != Platform.WrxVb)
        {
            udsId = await TryAsync(SubUds.QuickIdAsync(Ecu, 500, ct), ct).ConfigureAwait(false);
            if (udsId == null) ssm = await TryAsync(Ssm.InitAsync(Ecu, ct), ct).ConfigureAwait(false);
        }
        var romId = udsId ?? ssm?.RomId;
        var calId = await TryAsync(Obd2.ReadCalIdAsync(Ecu, ct), ct).ConfigureAwait(false);
        if (calId == null)
        {
            await Task.Delay(60, ct).ConfigureAwait(false); // an answer can get lost, and how the ECU is read depends on this one
            calId = await TryAsync(Obd2.ReadCalIdAsync(Ecu, ct), ct).ConfigureAwait(false);
        }
        var byId = calId == null ? EcuIds.CalibrationOf(romId) : null;

        Info = new EcuInfo(
            TransportName: Link.DisplayName,
            Vin: vin,
            RomId: romId,
            SsmInitHex: ssm?.RawHex,
            SupportedPids: pids,
            CalId: calId ?? byId,
            UdsEcuId: udsId,
            CalIdFromEcuId: byId != null);
        return Info;
    }

    /// <summary>
    /// Reads and backs up the ROM, the way FastECU reads this kind of ECU: the Hitachi turbo ones over UDS after an unlock,
    /// the Denso ones through the program already in the ECU, or one that's sent to it first. A Subaru whose calibration
    /// RayTuned doesn't know falls back to the plain SSM read.
    /// </summary>
    public Task<RomBackup> BackupRomAsync(Action<string>? onNote = null, Action<string, double>? onProgress = null, CancellationToken ct = default) =>
        Info?.Layout switch
        {
            { Method: EcuMethod.Hitachi } l => RomReader.BackupViaUdsAsync(Ecu, EngineProfile.HitachiTurbo, l.Size, onNote: onNote, onProgress: onProgress, ct: ct),
            { Method: EcuMethod.DensoKernel } l => DensoFlasher.BackupAsync(Ecu, l, onNote, onProgress, ct),
            { Method: EcuMethod.DensoUpload } => DensoSh7058Flasher.BackupAsync(Ecu, onNote, onProgress, ct),
            { Method: EcuMethod.None } => throw new RomReadException("Reading this ECU isn't possible yet."),
            _ => PlainBackupAsync(onNote, onProgress, ct),
        };

    /// <summary>The plain SSM read, for an ECU whose kind isn't known. If it's refused, the reason says what's missing.</summary>
    private async Task<RomBackup> PlainBackupAsync(Action<string>? onNote, Action<string, double>? onProgress, CancellationToken ct)
    {
        try { return await RomReader.BackupAsync(Ecu, onNote, onProgress, ct).ConfigureAwait(false); }
        catch (RomReadException e) when (e.SidRefused)
        {
            var id = Info?.RomId is { } r ? $" ({r})" : "";
            var why = Info?.CalId is { } c ? $"RayTuned doesn't know this ECU's calibration, {c}," : $"This ECU didn't say which calibration it has, and RayTuned doesn't know its ID{id},";
            throw new RomReadException($"{why} so it can't tell how to read it. Nothing in the car changed.", sidRefused: true);
        }
    }

    public Task CloseAsync() => Link.CloseAsync();

    private static async Task<T?> TryAsync<T>(Task<T?> task, CancellationToken ct)
    {
        try { return await task.ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return default; }
    }
}
