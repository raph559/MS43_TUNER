using System.Buffers.Binary;

namespace MS43Logger.Core.LiveTuning;

/// <summary>Session framing, stamped mutations and eight-byte patches for the current overlay.</summary>
public static class OverlayProtocol
{
    // V10.5 moves Fun defaults to calibration; V11.0 adds 16-bit VE maps; V11.1 adds 1,264 B RAM + VE zones (0.4) and H4SW map switch (0.5); V11.2 adds 15 more live tables (0.6);
    // V11.3 adds the four full-load VANOS curves (0.6.1). V11.4 adds fixed boost PWM (0.6.5). V11.5 keeps its maps, makes group 139
    // the launch control's contact and wheel step, and changes slot from the app in every three-slot build (0.7).
    public const int Version = 10, Minor = 4, NewestMinor = 5, VeVersion = 11, NewestVeMinor = 5;
    /// <summary>The firmware to flash for live tuning, and every firmware this app speaks, as users know them.</summary>
    public const string Label = "0.7", Labels = "firmware 0.7, 0.6.5, 0.6.1, 0.6, 0.5, 0.4, 0.3, v10.5 or v10.4";

    public const int PatchBytes = 8;
    // Shorter <= 80-byte DS2 write frames reduce 125 kbaud ISR overrun exposure while staying well inside the
    // firmware's 112-byte sessioned (120-byte raw) write limit.
    public const int MostWrite = 64;
    public const int MinimumPatchGapMilliseconds = 100;

    public static byte[] Open(uint session, int? slot = null)
    {
        if (session == 0) throw new ArgumentOutOfRangeException(nameof(session));
        if (slot is { } expected)
        {
            OverlayMapSwitch.ValidateSlot(expected);
            var extended = new byte[7] { 0x6D, 10, 0, 0, 0, 0, (byte)expected };
            Put(extended, 2, session);
            return extended;
        }
        var bytes = new byte[6] { 0x6D, 10, 0, 0, 0, 0 };
        Put(bytes, 2, session);
        return bytes;
    }

    /// <summary>Slot change (<c>6D 0D</c>): every three-slot build from firmware 0.7 on, bench builds (<c>H4SW</c> mode <c>0x82</c>) before.</summary>
    public static byte[] SelectSlot(int slot, uint session, uint revision)
    {
        OverlayMapSwitch.ValidateSlot(slot);
        if (session == 0) throw new ArgumentOutOfRangeException(nameof(session));
        var bytes = new byte[11] { 0x6D, 13, 0, 0, 0, 0, 0, 0, 0, 0, (byte)slot };
        Put(bytes, 2, session);
        Put(bytes, 6, revision);
        return bytes;
    }

    public static byte[] Mutation(byte[] command, uint session, uint revision)
    {
        if (command.Length < 2 || command[0] != 0x6D || command[1] is < 1 or > 8 || session == 0)
            throw new ArgumentException("Invalid session mutation.");
        var result = new byte[command.Length + 8];
        command.AsSpan(0, 2).CopyTo(result);
        Put(result, 2, session);
        Put(result, 6, revision);
        command.AsSpan(2).CopyTo(result.AsSpan(10));
        return result;
    }

    public static IEnumerable<int> ChangedWindows(byte[] before, byte[] after)
    {
        if (before.Length != after.Length || before.Length < PatchBytes || (before.Length & 1) != 0)
            throw new ArgumentException("Invalid table sizes.");
        for (var i = 0; i < before.Length;)
        {
            if (before[i] == after[i]) { i++; continue; }
            var at = Math.Min(i / PatchBytes * PatchBytes, before.Length - PatchBytes);
            yield return at;
            i = at + PatchBytes;
        }
    }

    public static (OverlayReason? Reason, uint Revision) Response(byte[] response)
    {
        OverlayContract.ValidateFrame(response);
        if (response.Length == 8 && response[2] == 0xA0) return (null, Get(response, 3));
        return (OverlayContract.Refusal(response), 0);
    }

    /// <summary>Parses a <c>6D 0D</c> reply: 5-byte <c>A0 &lt;slot&gt;</c> on acceptance, or a B0/B1 refusal.</summary>
    public static (OverlayReason? Reason, int Slot) SelectSlotResponse(byte[] response)
    {
        OverlayContract.ValidateFrame(response);
        if (response.Length == 5 && response[2] == 0xA0 && response[3] is >= OverlayMapSwitch.MinSlot and <= OverlayMapSwitch.MaxSlot)
            return (null, response[3]);
        return (OverlayContract.Refusal(response), 0);
    }

    /// <summary>Encodes a patch; pass the verified catalogue for IDs beyond the original 124 maps.</summary>
    public static byte[] Patch(int table, int at, uint session, uint revision, ReadOnlySpan<byte> eightBytes, IReadOnlyList<OverlayMap>? catalogue = null)
    {
        var maps = catalogue ?? OverlayCatalogue.BaseMaps;
        if (session == 0 || revision == uint.MaxValue || eightBytes.Length != 8
            || (table != 255 && (table < 0 || table >= maps.Count || at < 0 || (at & 1) != 0 || at + 8 > maps[table].Bytes))
            || (table == 255 && (at != 0 || (eightBytes[7] & ~0x81) != 0)))
            throw new ArgumentException("Invalid live patch.");
        var p = new byte[26]; p[0] = 0x6D; p[1] = 9;
        Put(p, 2, session); Put(p, 6, revision); p[10] = (byte)table;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(12), (ushort)at);
        eightBytes.CopyTo(p.AsSpan(14)); Put(p, 22, OverlayContract.Crc32(p.AsSpan(2, 20))); return p;
    }

    private static bool Supported(int version, int minor) =>
        (version, minor) is (Version, >= Minor and <= NewestMinor) or (VeVersion, >= 0 and <= NewestVeMinor);

    /// <summary>The header magic's low byte: D0h plus the version, plus the minor on V11.x whose RAM/bitmap layouts differ.</summary>
    public static int MagicLow(OverlayHeader header) => 0xD0 + header.Version + (header.Version == VeVersion ? header.Minor : 0);

    public static bool IsCurrent(OverlayHeader? header) => header is not null && Supported(header.Version, header.Minor);

    /// <summary>Whether a bin carries this overlay in its header at file 0x4B544.</summary>
    public static bool IsCurrent(ReadOnlySpan<byte> image) =>
        Supported(OverlayHeader.VersionIn(image), OverlayHeader.MinorIn(image));

    /// <summary>Whether launch control can be armed by the clutch or the brake, with its rpm on the wheel (group 139, from firmware 0.7 on).</summary>
    public static bool HasLaunchContact(ReadOnlySpan<byte> image) =>
        OverlayHeader.VersionIn(image) == VeVersion && OverlayHeader.MinorIn(image) is >= 5 and <= NewestVeMinor;

    private static uint Get(byte[] data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
    private static void Put(byte[] data, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at), value);
}
