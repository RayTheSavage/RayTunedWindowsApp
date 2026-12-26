namespace RayTuned.Core;

/// <summary>
/// What's logged until the user picks channels: enough to tune the whole map from one log. That means every channel the main
/// tables are looked up by, and for each thing a tuner sets (fuel, boost, timing, cams) both the goal and what the engine did.
/// </summary>
public static class DefaultChannels
{
    /// <summary>Roles by the job they do, in the order they're shown. A car without a channel simply doesn't get it.</summary>
    public static readonly IReadOnlyList<(string Job, string[] Roles)> Jobs = new[]
    {
        // Where the engine is on the tables. The WRX looks up target boost and wastegate duty by target torque, and the throttle
        // shows the ECU closing it on its own while the pedal is down.
        ("Engine", new[] { "rpm", "load", "maf", "mafv", "pedal", "throttle", "targetTorque", "reqTorque" }),
        ("Boost", new[] { "boost", "targetBoost", "wgdc" }),
        // Rail pressure against its target shows a fuel pump that can't keep up; the pulse width, injectors that can't.
        ("Fuel", new[] { "afr", "cmdAfr", "olTarget", "clTarget", "stft", "ltft", "rail", "railTarget", "injPw" }),
        ("Timing and knock", new[] { "timing", "dam", "fbkc", "flkc" }),
        ("Cams", new[] { "inCam", "inCamTarget", "exCam", "exCamTarget" }),
        // Barometric pressure picks between the sea-level and altitude tables. Speed is for power estimates.
        ("Conditions", new[] { "coolant", "iat", "oil", "baro", "speed" }),
        // Only in the catalog when the ECU says its tune has flex fuel.
        ("Flex fuel", new[] { "ethanol", "ethanolStatus", "ethanolMix", "ethanolFuel" }),
    };

    /// <summary>
    /// Left out when only standard OBD-II is available. There every six channels are one more question to the ECU, and all of
    /// them wait for the slowest, so each extra makes engine speed and boost slower too.
    /// </summary>
    private static readonly string[] NotOverObd = { "rail", "oil", "speed" };

    public static List<LogParam> Pick(IReadOnlyList<LogParam> catalog)
    {
        var map = ChannelMap.ForParams(catalog);
        bool own = catalog.Any(p => p.Source is ParamSource.SubUds);
        var want = new List<LogParam>();
        foreach (var role in Jobs.SelectMany(j => j.Roles))
        {
            if (!own && (NotOverObd.Contains(role) || (role == "throttle" && map.Col("pedal") >= 0))) continue;
            int c = map.Col(role);
            if (c >= 0 && !want.Contains(catalog[c])) want.Add(catalog[c]);
        }
        // Boost and AFR can be worked out from other channels, which then have to be logged as well.
        return want.Count > 0 ? StandardParams.WithInputs(want) : catalog.Take(12).ToList();
    }
}
