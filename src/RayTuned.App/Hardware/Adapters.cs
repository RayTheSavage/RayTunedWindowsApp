using System.IO.Ports;
using Microsoft.Win32;
using RayTuned.Core;

namespace RayTuned.App.Hardware;

/// <summary>One adapter the user can connect through, and how to build its transport.</summary>
public sealed class AdapterChoice
{
    public required string Name { get; init; }
    public required string Detail { get; init; }
    /// <summary>A cable (wired): ROM backup allowed.</summary>
    public required bool Wired { get; init; }
    public required Func<ICanTransport> Create { get; init; }

    public override string ToString() => Name;
}

/// <summary>Lists the cables RayTuned can see right now: the J2534 pass-through drivers Windows has registered.</summary>
public static class Adapters
{
    public static List<AdapterChoice> Discover()
    {
        var list = new List<AdapterChoice>();

        foreach (var dev in J2534Registry.Installed())
        {
            var d = dev;
            list.Add(new AdapterChoice
            {
                Name = d.Name,
                Detail = $"J2534 pass-through driver — {System.IO.Path.GetFileName(d.DllPath)}. Tactrix OpenPort 2.0 and compatible cables.",
                Wired = true,
                Create = () => new J2534Transport(d),
            });
        }

        // OBDX Pro VX on a USB cable: driven in native DVI mode for fast logging (~25 Hz).
        foreach (var port in ObdxVx.FindUsbPorts())
            list.Add(new AdapterChoice
            {
                Name = $"OBDX Pro VX ({port})",
                Detail = $"OBDX Pro VX on {port}, native DVI binary mode — fast logging over the USB cable.",
                Wired = true,
                Create = () => new ObdxDviTransport(port),
            });

        return list;
    }
}

/// <summary>Finds the OBDX Pro VX's USB CDC serial port (STM32, VID 0x0483 / PID 0x5740) from the Windows device registry.</summary>
public static class ObdxVx
{
    private const string Vid = "VID_0483";
    private const string Pid = "PID_5740";

    public static List<string> FindUsbPorts()
    {
        var found = new List<string>();
        var available = new HashSet<string>(SafePortNames(), StringComparer.OrdinalIgnoreCase);
        try
        {
            using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            if (usb == null) return found;
            foreach (var devName in usb.GetSubKeyNames())
            {
                if (devName.IndexOf(Vid, StringComparison.OrdinalIgnoreCase) < 0 || devName.IndexOf(Pid, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                using var dev = usb.OpenSubKey(devName);
                if (dev == null) continue;
                foreach (var inst in dev.GetSubKeyNames())
                {
                    using var param = dev.OpenSubKey(inst + @"\Device Parameters");
                    if (param?.GetValue("PortName") is string port && available.Contains(port) && !found.Contains(port))
                        found.Add(port);
                }
            }
        }
        catch { /* registry read failed — just report no VX */ }
        return found;
    }

    private static string[] SafePortNames()
    {
        try { return SerialPort.GetPortNames(); } catch { return Array.Empty<string>(); }
    }
}
