namespace RayTuned.Core;

/// <summary>What to do after asking a J2534 cable for the next frame.</summary>
public enum J2534Read
{
    /// <summary>A frame came in.</summary>
    Frame,
    /// <summary>Nothing arrived in time. Normal on a quiet bus.</summary>
    Nothing,
    /// <summary>The driver reported a fault that may pass. Ask again.</summary>
    Fault,
    /// <summary>The cable is unplugged or its channel is closed. Asking again can't help.</summary>
    Gone,
}

/// <summary>
/// The J2534-1 v04.04 status codes RayTuned reacts to. A timeout is 0x09; 0x11 is "transmit buffer full", so mixing the
/// two up turns every quiet moment on the bus into an error.
/// </summary>
public static class J2534Status
{
    public const int NoError = 0x00, InvalidChannelId = 0x02, DeviceNotConnected = 0x08, Timeout = 0x09, BufferEmpty = 0x10, BufferFull = 0x11, BufferOverflow = 0x12, InvalidDeviceId = 0x1A;

    public static J2534Read OnRead(int status, uint frames) => status switch
    {
        // An overflow says frames were lost before this one. The one handed over is still good.
        NoError or BufferOverflow or Timeout or BufferEmpty => frames > 0 ? J2534Read.Frame : J2534Read.Nothing,
        DeviceNotConnected or InvalidChannelId or InvalidDeviceId => J2534Read.Gone,
        _ => J2534Read.Fault,
    };

    public static string Name(int status) => status switch
    {
        InvalidChannelId => "the channel is closed",
        DeviceNotConnected => "the cable is unplugged",
        Timeout => "timed out",
        BufferEmpty => "nothing received",
        BufferFull => "the send buffer is full",
        BufferOverflow => "frames were lost",
        InvalidDeviceId => "the cable was closed",
        _ => $"code 0x{status:X2}",
    };
}
