using MS43Logger.Core;

namespace MS43Logger.Mobile.Tests;

/// <summary>
/// Builds logger payloads that decode to wanted values: each channel's raw bytes are found by a straight-line guess from
/// two decodes and a look at the neighbours, so the definition itself says what the bytes mean. Made-up samples for
/// tests and for the simulated ECU; never car data.
/// </summary>
internal sealed class PayloadMaker(AdxDefinition definition)
{
    private readonly Dictionary<string, AdxValueDefinition> _channels =
        definition.MatchChannels(Array.Empty<string>()).ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);

    public byte[] Empty() => new byte[definition.GetMonitorExchange().Response.PacketSize];

    /// <summary>Sets one channel. The gear is the top three bits of the engine speed's high byte, so set it after N.</summary>
    public PayloadMaker Set(byte[] payload, string id, double value)
    {
        if (!_channels.TryGetValue(id, out var channel)) return this;
        if (id.Equals("GEAR", StringComparison.OrdinalIgnoreCase))
        {
            payload[channel.PacketOffset] = (byte)(payload[channel.PacketOffset] & 0x1F | (int)value << 5);
            return this;
        }

        var bytes = Math.Max(1, channel.SizeInBits / 8);
        var most = (1L << (8 * bytes)) - 1;
        double Decode(long raw)
        {
            Write(payload, channel, bytes, raw);
            return definition.DecodePayload(payload, [channel])[0].Value;
        }

        var probe = Math.Min(most, 200);
        var (at0, at1) = (Decode(0), Decode(probe));
        var guess = Math.Abs(at1 - at0) < 1e-12 ? 0 : (long)Math.Round((value - at0) / (at1 - at0) * probe);
        var best = Math.Clamp(guess, 0, most);
        var error = double.MaxValue;
        for (var raw = Math.Max(0, guess - 3); raw <= Math.Min(most, guess + 3); raw++)
        {
            var off = Math.Abs(Decode(raw) - value);
            if (off < error) (best, error) = (raw, off);
        }
        Write(payload, channel, bytes, best);
        return this;
    }

    private static void Write(byte[] payload, AdxValueDefinition channel, int bytes, long raw)
    {
        for (var i = 0; i < bytes; i++)
            payload[channel.PacketOffset + (channel.LsbFirst ? i : bytes - 1 - i)] = (byte)(raw >> (8 * i));
    }

    /// <summary>
    /// A sample of a made-up drive in 3rd gear: warm engine, <paramref name="rpm"/>, and the pedal either released or
    /// floored at 84.4 °PVS.
    /// </summary>
    public byte[] Drive(double rpm, bool floored, int gear = 3)
    {
        var payload = Empty();
        var share = Math.Clamp((rpm - 1500) / 5000, 0, 1);
        Set(payload, "VS", rpm / 44.5);
        Set(payload, "MAFIGA", floored ? 300 + 150 * share : 90);
        Set(payload, "PVS", floored ? 84.4 : 4);
        Set(payload, "TPS", floored ? 81 : 2.5);
        foreach (var cylinder in Enumerable.Range(1, 6))
        {
            Set(payload, $"IGA{cylinder}", floored ? 22 + 6 * share : 12);
            Set(payload, $"IGAKNK{cylinder}", 0);
        }
        Set(payload, "IGAAVG", floored ? 22 + 6 * share : 12);
        Set(payload, "IGAKNKAVG", 0);
        foreach (var trim in new[] { "LAM1", "LAM2", "TIADFAC1", "TIADFAC2" }) Set(payload, trim, 0);
        Set(payload, "TCO", 92);
        Set(payload, "TOIL", 98);
        Set(payload, "TIA", 24);
        Set(payload, "AMP", 101);
        Set(payload, "VB", 13.9);
        Set(payload, "AFTARGET", floored ? 12.6 : 14.7);
        Set(payload, "CAMAVIN", 96);
        Set(payload, "CAMAVEX", -88);
        Set(payload, "TIAVG", floored ? 4 + 6 * share : 2);
        Set(payload, "MAF", floored ? 180 + 320 * share : 30);
        Set(payload, "N", rpm);
        Set(payload, "INJDC", floored ? 18 + 42 * share : 3);
        Set(payload, "GEAR", gear);
        return payload;
    }
}
