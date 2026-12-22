using System.Text;

namespace RayTuned.Core;

/// <summary>
/// Probes the ECU for its identifier several ways and returns the raw replies, for diagnosing why SUBUDS
/// can't be matched on a given car (SSM init empty, 22 F182 unanswered, needs a session first, …). Read-only.
/// </summary>
public static class EcuDiag
{
    public static async Task<string> ProbeIdsAsync(EcuClient ecu, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"ECU ID probe @ {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        async Task Try(string label, byte[] req)
        {
            try
            {
                var r = await ecu.RequestAsync(req, 1500, ct: ct).ConfigureAwait(false);
                sb.AppendLine($"{label,-28} -> {(r.Length == 0 ? "(nothing)" : CanBytes.ToHex(r))}");
            }
            catch (Exception e) { sb.AppendLine($"{label,-28} -> ERROR {e.GetType().Name}: {e.Message}"); }
        }

        await Try("BF  (SSM init)", new byte[] { 0xBF }).ConfigureAwait(false);
        await Try("22 F182 (ECU id DID)", new byte[] { 0x22, 0xF1, 0x82 }).ConfigureAwait(false);
        await Try("22 F190 (VIN DID)", new byte[] { 0x22, 0xF1, 0x90 }).ConfigureAwait(false);
        await Try("22 F18C (serial DID)", new byte[] { 0x22, 0xF1, 0x8C }).ConfigureAwait(false);
        await Try("10 03 (extended session)", new byte[] { 0x10, 0x03 }).ConfigureAwait(false);
        await Try("22 F182 after 10 03", new byte[] { 0x22, 0xF1, 0x82 }).ConfigureAwait(false);
        await Try("22 F190 after 10 03", new byte[] { 0x22, 0xF1, 0x90 }).ConfigureAwait(false);
        await Try("09 04 (OBD cal id)", new byte[] { 0x09, 0x04 }).ConfigureAwait(false);
        await Try("09 02 (OBD VIN)", new byte[] { 0x09, 0x02 }).ConfigureAwait(false);
        try { await ecu.RequestAsync(new byte[] { 0x10, 0x01 }, 800, ct: ct).ConfigureAwait(false); } catch { /* back to default session */ }

        // Parsed verdict: what SUBUDS identify actually resolves to (default session, else extended-session retry).
        try
        {
            var id = await SubUds.IdentifyDetailedAsync(ecu, ct).ConfigureAwait(false);
            try { await ecu.RequestAsync(new byte[] { 0x10, 0x01 }, 800, ct: ct).ConfigureAwait(false); } catch { /* back to default session */ }
            sb.AppendLine(id.Ok
                ? $"=> ECU id = {id.EcuId}{(id.UsedExtendedSession ? " (needed extended session 10 03)" : "")}"
                : $"=> no ECU id{(id.Nrc is int n ? $" (refused, NRC 0x{n:X2})" : " (no usable answer)")} — SUBUDS can't match; logging falls back to OBD/SSM");
        }
        catch (Exception e) { sb.AppendLine($"=> ECU id probe errored: {e.Message}"); }

        return sb.ToString();
    }
}
