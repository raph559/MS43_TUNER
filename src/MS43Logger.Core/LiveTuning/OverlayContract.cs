namespace MS43Logger.Core.LiveTuning;

/// <summary>A live map's state in the ECU's overlay.</summary>
public enum OverlayState : byte
{
    /// <summary>Not in the ECU's copy area: the flashed map is read.</summary>
    Free,

    /// <summary>Copied and perhaps written since, not confirmed by an on.</summary>
    Loaded,

    /// <summary>Switched on before with a matching content CRC, and switched off since.</summary>
    Ready,

    /// <summary>Read instead of the flashed map.</summary>
    On,
}

/// <summary>Why the overlay refused a request (the second byte of <c>12 05 B0|B1 reason xor</c>).</summary>
public enum OverlayReason : byte
{
    Length = 1,
    Sub,
    Table,
    Range,
    Overlap,
    NotRunning,
    TableOn,
    NotLoaded,
    Integrity,
    Leaner,
    EditLimit,
    Session,
    Revision,

    /// <summary>Slot change, from firmware 0.7 on: the pedal is at or above the switch threshold.</summary>
    Pedal,

    /// <summary>
    /// From firmware 0.7 on. Slot change: a slot menu, cruise control, a launch feature, pops, a blip or a rev cut is active.
    /// Load of a pedal table: the pedal still follows the slot before.
    /// </summary>
    Busy,

    /// <summary>Slot change, from firmware 0.7 on: the other slot is for another fuel and the engine turns.</summary>
    Fuel,

    /// <summary>Slot change, from firmware 0.7 on: the engine turns at or above the other slot's rpm limit.</summary>
    RpmLimit,

    /// <summary>Slot change, from firmware 0.7 on: the calibration in the ECU lacks the banks this firmware reads slots 2 and 3 from.</summary>
    NoSlots,
}

/// <summary>One map's state, place in the copy area, and CRC-32 of its last verified complete content.</summary>
/// <remarks><paramref name="ViaZone"/>: a VE's view of its active zone (<see cref="ZoneId"/>); the zone's own entry holds the RAM.</remarks>
public sealed record OverlayEntry(OverlayState State, int Offset, uint ContentCrc32, int DirectorySlot = -1, bool ViaZone = false, int ZoneId = -1);

/// <summary>The status reply's fields: the version, whether the engine runs, the richer-only rule, the entries, the free bytes.</summary>
public sealed record OverlayStatus(int Version, bool Running, bool RicherOnly, IReadOnlyList<OverlayEntry> Tables, int FreeBytes,
    uint Session = 0, uint Revision = 0, LimiterSettings? Limiter = null)
{
    /// <summary>Where this overlay's pools are: the status has no minor byte, so the header decides.</summary>
    public OverlayLayout Layout { get; init; } = OverlayLayout.Standard;

    /// <summary>Active calibration slot (1..3) on a three-slot map-switch build; always 1 on standard overlays.</summary>
    public int ActiveSlot { get; init; } = 1;
}

/// <summary>A setting with no XDF entry carries its own definition: how the app shows, scales and limits it.</summary>
public sealed record OverlayScalarDefinition(string Title, string Description, string Units, string Equation,
    double RangeLow, double RangeHigh, int Decimals, string Category);

public sealed record OverlayScalar(string Key, string Label, int Offset, OverlayScalarDefinition? Definition = null);

public sealed record OverlayScalarGroup(string Title, IReadOnlyList<OverlayScalar> Fields, string? Note = null);

/// <summary>
/// A live map's index, key, group, flash address and size. Entry 139 is reserved up to firmware 0.6.5 and only preserves
/// catalogue IDs there: the app never shows or sends it.
/// </summary>
public sealed record OverlayMap(int Index, string Key, string Group, int Address, int Bytes, bool RicherOnly,
    OverlayScalarGroup? ScalarGroup = null, int ElementBits = 8, bool Reserved = false)
{
    public string? ShortName { get; init; }

    public string DisplayTitle(string? xdfTitle) =>
        ShortName is { } name ? $"{name} · {xdfTitle ?? Key}" : ScalarGroup?.Title ?? xdfTitle ?? Key;

    /// <summary>The catalogue's flags: 2 for a settings group (a reserved one too), 4 for 16-bit cells.</summary>
    public int Flags => ScalarGroup is not null || (Reserved && ElementBits != 16) ? 2 : ElementBits == 16 ? 4 : 0;
}

/// <summary>
/// DS2 command 0x6D: request payloads begin with the command byte; reply readers consume complete frames.
/// Request arguments and status fields are big-endian.
/// </summary>
public static class OverlayContract
{
    public const byte Command = 0x6D;

    /// <summary>The overlay's 16-byte header in the flash, at 0C:B544.</summary>
    public const int HeaderAddress = 0x0CB544;

    /// <summary>The most data one write carries: its request is then 128 bytes, inside the firmware's 129.</summary>
    public const int MostWrite = 120;

    /// <summary>Without a 0x6D frame for this long the ECU switches everything off.</summary>
    public const int SilenceSeconds = 3;

    private const byte EcuAddress = 0x12;

    private enum Sub : byte { Status, Load, Write, On, Off, AllOn, AllOff, Free, Revert }

    /// <summary>The first five live maps, in the overlay's order.</summary>
    public static IReadOnlyList<OverlayMap> Maps { get; } = new[]
    {
        new OverlayMap(0, "ign98_pl", "Timing", 0x77315, 320, false),
        new OverlayMap(1, "ign98_is", "Timing", 0x775D4, 36, false),
        new OverlayMap(2, "af98", "Fuel", 0x7D69C, 192, true),
        new OverlayMap(3, "cam_in", "VANOS", 0x76390, 192, false),
        new OverlayMap(4, "cam_ex", "VANOS", 0x7629C, 192, false),
    };

    /// <summary>The frame on the line: 12h, the length, the payload, the xor of all of them.</summary>
    public static byte[] Frame(IReadOnlyList<byte> payload)
    {
        var frame = new byte[payload.Count + 3];
        frame[0] = EcuAddress;
        frame[1] = (byte)frame.Length;
        for (var i = 0; i < payload.Count; i++)
        {
            frame[i + 2] = payload[i];
        }

        byte xor = 0;
        for (var i = 0; i < frame.Length - 1; i++)
        {
            xor ^= frame[i];
        }

        frame[^1] = xor;
        return frame;
    }

    public static byte[] Status() => Payload(Sub.Status);

    /// <summary>Places <paramref name="table"/> at <paramref name="offset"/> in the copy area, as a copy of the flashed map.</summary>
    public static byte[] Load(int table, int offset) => Payload(Sub.Load, (byte)table, (byte)(offset >> 8), (byte)offset);

    /// <summary>Writes 1–120 bytes into <paramref name="table"/>'s copy from its byte <paramref name="at"/>.</summary>
    public static byte[] Write(int table, int at, ReadOnlySpan<byte> data)
    {
        if (data.Length is < 1 or > MostWrite)
        {
            throw new ArgumentException($"a write carries 1 to {MostWrite} bytes, not {data.Length}", nameof(data));
        }

        return Payload(Sub.Write, new[] { (byte)table, (byte)(at >> 8), (byte)at }.Concat(data.ToArray()).ToArray());
    }

    /// <summary>Switches a table on only if the complete RAM content matches the supplied CRC-32.</summary>
    public static byte[] On(int table, uint crc) => Payload(Sub.On, (byte)table,
        (byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc);

    public static byte[] Off(int table) => Payload(Sub.Off, (byte)table);

    public static byte[] AllOn() => Payload(Sub.AllOn);

    public static byte[] AllOff() => Payload(Sub.AllOff);

    public static byte[] Free(int table) => Payload(Sub.Free, (byte)table);

    public static byte[] Revert() => Payload(Sub.Revert);

    /// <summary>CRC-32/ISO-HDLC of the complete table, in byte order (check value CBF43926 for ASCII 123456789).</summary>
    public static uint Crc32(ReadOnlySpan<byte> copy)
    {
        var crc = uint.MaxValue;
        foreach (var value in copy)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xEDB88320u : 0);
            }
        }

        return ~crc;
    }

    /// <summary>The reason of a B0/B1 refusal; null for an A0 reply. Anything else is not the overlay's reply.</summary>
    public static OverlayReason? Refusal(IReadOnlyList<byte> reply)
    {
        ValidateFrame(reply);

        return reply[2] switch
        {
            0xA0 when reply.Count == 4 => null,
            0xB0 or 0xB1 when reply.Count == 5 && Enum.IsDefined((OverlayReason)reply[3]) => (OverlayReason)reply[3],
            _ => throw new InvalidDataException("not an overlay reply: " + Convert.ToHexString(reply.ToArray())),
        };
    }

    public static void ValidateFrame(IReadOnlyList<byte> reply)
    {
        if (reply.Count < 4 || reply[0] != EcuAddress || reply[1] != reply.Count
            || reply.Aggregate((byte)0, (xor, value) => (byte)(xor ^ value)) != 0)
        {
            throw new InvalidDataException("Invalid DS2 reply length, address or checksum.");
        }
    }

    private static byte[] Payload(Sub sub, params byte[] arguments) => new[] { Command, (byte)sub }.Concat(arguments).ToArray();
}
