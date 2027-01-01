namespace MS43Logger.Core.LiveTuning;

/// <summary>
/// The overlay's header at 0C:B544, read with DS2 command 06: <c>LTOV</c>, then little-endian words for the version, the
/// code's start and end and the data's end (offsets in segment 0Ch), and the table count. The table list fills the bytes
/// from the code's end to the data's end.
/// </summary>
public sealed record OverlayHeader(int Version, int CodeStart, int CodeEnd, int DataEnd, int TableCount, int Minor = 0, bool HasMapSwitch = false)
{
    /// <summary>The name the app shows: "10.4" for version 10, minor 4; "9" for a version without a minor.</summary>
    public string Label => Minor == 0 ? Version.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{Version}.{Minor}";

    /// <summary>
    /// The name users know the firmware by: MS43 Tuner, the custom firmware and the emulator share release numbers from
    /// 0.4 on (firmware 0.7 is overlay 11.5, firmware 0.6.5 is overlay 11.4, firmware 0.6.1 is overlay 11.3, firmware 0.6 is overlay 11.2, firmware 0.5 is overlay 11.1 with H4SW map
    /// switch, firmware 0.4 is overlay 11.1, firmware 0.3 is overlay 11). Older releases keep their own names.
    /// </summary>
    public string Name => (Version, Minor) switch
    {
        (OverlayProtocol.VeVersion, 5) => "firmware 0.7",
        (OverlayProtocol.VeVersion, 4) => "firmware 0.6.5",
        (OverlayProtocol.VeVersion, 3) => "firmware 0.6.1",
        (OverlayProtocol.VeVersion, 2) => "firmware 0.6",
        (OverlayProtocol.VeVersion, 1) => HasMapSwitch ? "firmware 0.5" : "firmware 0.4",
        (OverlayProtocol.VeVersion, 0) => "firmware 0.3 (v11.0)",
        (OverlayProtocol.Version, 4 or 5) => $"firmware v{Label}",
        _ => $"overlay V{Label}",
    };

    /// <summary><see cref="Name"/> at the start of a sentence.</summary>
    public string Title => char.ToUpperInvariant(Name[0]) + Name[1..];

    /// <summary>Reads the signature and version before detection verifies the catalogue.</summary>
    public static OverlayHeader? Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 16 || bytes[0] != 'L' || bytes[1] != 'T' || bytes[2] != 'O' || bytes[3] != 'V')
        {
            return null;
        }

        return new OverlayHeader(bytes[4], Word(bytes, 6), Word(bytes, 8), Word(bytes, 10), Word(bytes, 12), bytes[5]);
    }

    /// <summary>The overlay version a bin carries in its header at file 0x4B544, or 0 when it has no overlay.</summary>
    public static int VersionIn(ReadOnlySpan<byte> image) => HasOverlay(image) ? image[0x4B548] : 0;

    /// <summary>The minor version of the header's word (its high byte): 4 on V10.4.</summary>
    public static int MinorIn(ReadOnlySpan<byte> image) => HasOverlay(image) ? image[0x4B549] : 0;

    private static bool HasOverlay(ReadOnlySpan<byte> image) =>
        image.Length >= 0x4B54A && image[0x4B544] == 'L' && image[0x4B545] == 'T' && image[0x4B546] == 'O' && image[0x4B547] == 'V';

    /// <summary>The table list: per table its page and page offset (as a physical address), its bytes and its flags.</summary>
    public static IReadOnlyList<(int Address, int Bytes, int Flags)> ParseTableList(ReadOnlySpan<byte> bytes)
    {
        var tables = new List<(int, int, int)>();
        for (var at = 0; at + 8 <= bytes.Length; at += 8)
        {
            tables.Add((Word(bytes, at) * 0x4000 + Word(bytes, at + 2), Word(bytes, at + 4), Word(bytes, at + 6)));
        }

        return tables;
    }

    private static int Word(ReadOnlySpan<byte> bytes, int at) => bytes[at] | bytes[at + 1] << 8;
}
