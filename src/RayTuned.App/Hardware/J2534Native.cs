using System.IO;
using System.Runtime.InteropServices;
using RayTuned.Core;

namespace RayTuned.App.Hardware;

/// <summary>
/// Thin P/Invoke wrapper around a J2534 (PassThru) driver DLL — the standard Windows pass-through API that
/// the Tactrix OpenPort 2.0 (and most other tuning cables) ship a driver for. The DLL path is discovered at
/// runtime from the registry (<see cref="J2534Registry"/>), so it's loaded dynamically rather than with a
/// fixed DllImport name. 32-bit: the OpenPort driver is a 32-bit DLL, which is why the app is built win-x86.
/// </summary>
public sealed class J2534Native : IDisposable
{
    // ---- J2534 constants ----
    public const uint CAN = 5;
    public const uint CAN_ID_BOTH = 0x0800;      // accept 11- and 29-bit (passed as a connect flag by some drivers)
    public const uint PASS_FILTER = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct PassThruMsg
    {
        public uint ProtocolID;
        public uint RxStatus;
        public uint TxFlags;
        public uint Timestamp;
        public uint DataSize;
        public uint ExtraDataIndex;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4128)]
        public byte[] Data;

        public static PassThruMsg New(uint protocol)
            => new() { ProtocolID = protocol, Data = new byte[4128] };
    }

    // ---- delegate signatures (J2534-1 v04.04, __stdcall) ----
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DOpen(IntPtr pName, out uint deviceId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DClose(uint deviceId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DConnect(uint deviceId, uint protocolId, uint flags, uint baud, out uint channelId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DDisconnect(uint channelId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DReadMsgs(uint channelId, [In, Out] PassThruMsg[] msgs, ref uint numMsgs, uint timeout);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DWriteMsgs(uint channelId, [In] PassThruMsg[] msgs, ref uint numMsgs, uint timeout);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DStartMsgFilter(uint channelId, uint filterType, ref PassThruMsg mask, ref PassThruMsg pattern, IntPtr flowControl, out uint filterId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DGetLastError(byte[] errorDescription);

    private readonly IntPtr _lib;
    private readonly DOpen _open;
    private readonly DClose _close;
    private readonly DConnect _connect;
    private readonly DDisconnect _disconnect;
    private readonly DReadMsgs _readMsgs;
    private readonly DWriteMsgs _writeMsgs;
    private readonly DStartMsgFilter _startFilter;
    private readonly DGetLastError _getLastError;

    public J2534Native(string dllPath)
    {
        _lib = NativeLibrary.Load(dllPath);
        T Get<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_lib, name));
        _open = Get<DOpen>("PassThruOpen");
        _close = Get<DClose>("PassThruClose");
        _connect = Get<DConnect>("PassThruConnect");
        _disconnect = Get<DDisconnect>("PassThruDisconnect");
        _readMsgs = Get<DReadMsgs>("PassThruReadMsgs");
        _writeMsgs = Get<DWriteMsgs>("PassThruWriteMsgs");
        _startFilter = Get<DStartMsgFilter>("PassThruStartMsgFilter");
        _getLastError = Get<DGetLastError>("PassThruGetLastError");
    }

    public string LastError()
    {
        var buf = new byte[80];
        try { _getLastError(buf); } catch { return "unknown"; }
        int end = Array.IndexOf(buf, (byte)0);
        return System.Text.Encoding.ASCII.GetString(buf, 0, end < 0 ? buf.Length : end);
    }

    private void Ok(int rc, string what)
    {
        if (rc != J2534Status.NoError) throw new IOException($"J2534 {what} failed, {J2534Status.Name(rc)}: {LastError()}");
    }

    public uint Open()
    {
        Ok(_open(IntPtr.Zero, out uint deviceId), "open");
        return deviceId;
    }

    public void Close(uint deviceId) => Ok(_close(deviceId), "close");

    public uint Connect(uint deviceId, uint protocol, uint flags, uint baud)
    {
        Ok(_connect(deviceId, protocol, flags, baud, out uint channelId), "connect");
        return channelId;
    }

    public void Disconnect(uint channelId) => Ok(_disconnect(channelId), "disconnect");

    /// <summary>Pass-all filter: mask 0 / pattern 0 so every frame on the bus is received.</summary>
    public uint StartPassAllFilter(uint channelId)
    {
        var mask = PassThruMsg.New(CAN);
        mask.DataSize = 4; // 4-byte CAN id, all zero
        var pattern = PassThruMsg.New(CAN);
        pattern.DataSize = 4;
        Ok(_startFilter(channelId, PASS_FILTER, ref mask, ref pattern, IntPtr.Zero, out uint filterId), "start filter");
        return filterId;
    }

    /// <summary>Write one raw CAN frame (11-bit id in the first 4 bytes, big-endian, then the data).</summary>
    public void WriteFrame(uint channelId, int id, byte[] data, uint timeoutMs = 100)
    {
        var msg = PassThruMsg.New(CAN);
        msg.Data[0] = (byte)(id >> 24);
        msg.Data[1] = (byte)(id >> 16);
        msg.Data[2] = (byte)(id >> 8);
        msg.Data[3] = (byte)id;
        Array.Copy(data, 0, msg.Data, 4, data.Length);
        msg.DataSize = (uint)(4 + data.Length);
        var arr = new[] { msg };
        uint num = 1;
        Ok(_writeMsgs(channelId, arr, ref num, timeoutMs), "write");
    }

    /// <summary>Waits for the next raw CAN frame. <paramref name="status"/> is the driver's own code.</summary>
    public J2534Read ReadFrame(uint channelId, uint timeoutMs, out int id, out byte[] data, out int status)
    {
        var arr = new[] { PassThruMsg.New(CAN) };
        uint num = 1;
        id = 0;
        data = Array.Empty<byte>();
        status = _readMsgs(channelId, arr, ref num, timeoutMs);
        var got = J2534Status.OnRead(status, num);
        if (got != J2534Read.Frame) return got;
        var m = arr[0];
        if (m.DataSize is < 4 or > 4128) return J2534Read.Nothing;
        id = ((m.Data[0] << 24) | (m.Data[1] << 16) | (m.Data[2] << 8) | m.Data[3]) & 0x1FFFFFFF;
        data = new byte[m.DataSize - 4];
        Array.Copy(m.Data, 4, data, 0, data.Length);
        return J2534Read.Frame;
    }

    public void Dispose()
    {
        if (_lib != IntPtr.Zero) NativeLibrary.Free(_lib);
    }
}
