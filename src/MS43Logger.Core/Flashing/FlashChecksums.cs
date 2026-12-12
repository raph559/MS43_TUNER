namespace MS43Logger.Core.Flashing;

/// <summary>
/// The five MS43 checksums of a whole 512 KiB image, checked only. The checks include
/// the program and calibration sums (u32 seed plus every little-endian word of two
/// ranges), and the boot, program and calibration CRC-16s (reflected polynomial A001h over the ranges their descriptors
/// list). A full write takes only an image whose five all verify: a file cut short, edited by hand or damaged on the way
/// fails here, before anything is sent.
/// </summary>
public static class FlashChecksums
{
    const int Mask = 0x7FFFF, MaxRanges = 16;
    const int ProgramSumStore = 0x6FDAE, ProgramSumSeed = 0x6FDB2, ProgramSumRanges = 0x6FDBE;
    const int CalSumStore = 0x72FFC, CalSumSeed = 0x6FDB8, CalSumRanges = 0x6FDCE;
    const int BootCrcStore = 0x3C24, BootCrcSeed = 0x3FE6;
    const int ProgramCrcStore = 0x6FDE0, ProgramCrcSeedPointer = 0x6ED42;
    const int CalCrcStore = 0x73FE0, CalCrcSeedPointer = 0x6ED5A;

    /// <summary>The checksums that do not verify, by name; empty when all five do.</summary>
    public static IReadOnlyList<string> Failing(ReadOnlySpan<byte> image)
    {
        if (image.Length != 0x80000)
            throw new ArgumentException("A flash image is 524,288 bytes.", nameof(image));
        var failing = new List<string>();
        if (U32(image, ProgramSumStore) != Sum(image, ProgramSumSeed, ProgramSumRanges)) failing.Add("program sum");
        if (U32(image, CalSumStore) != Sum(image, CalSumSeed, CalSumRanges)) failing.Add("calibration sum");
        var start = (int)(U32(image, BootCrcStore + 4) & Mask);
        var end = (int)(U32(image, BootCrcStore + 8) & Mask);
        if (start > end || U16(image, BootCrcStore) != Crc16(image[start..(end + 1)], U16(image, BootCrcSeed))) failing.Add("boot CRC");
        if (BlockCrc(image, ProgramCrcStore, ProgramCrcSeedPointer) is not { } program || program != U16(image, ProgramCrcStore)) failing.Add("program CRC");
        if (BlockCrc(image, CalCrcStore, CalCrcSeedPointer) is not { } calibration || calibration != U16(image, CalCrcStore)) failing.Add("calibration CRC");
        return failing;
    }

    static uint Sum(ReadOnlySpan<byte> image, int seedAt, int rangesAt)
    {
        var sum = U32(image, seedAt);
        for (var i = 0; i < 2; i++)
        {
            var start = (int)(U32(image, rangesAt + 8 * i) & Mask);
            var end = (int)(U32(image, rangesAt + 8 * i + 4) & Mask);
            for (var at = start; at + 1 < end; at += 2)
                sum += U16(image, at);
        }
        return sum;
    }

    /// <summary>Descriptor: +0 u16 crc, +2 u16 count, +4 count × (u32 start, u32 end), inclusive; null when unusable.</summary>
    static ushort? BlockCrc(ReadOnlySpan<byte> image, int descriptor, int seedPointer)
    {
        uint crc = U16(image, (int)(U32(image, seedPointer) & Mask));
        int count = U16(image, descriptor + 2);
        if (count > MaxRanges) return null;
        for (var i = 0; i < count; i++)
        {
            var start = (int)(U32(image, descriptor + 4 + 8 * i) & Mask);
            var end = (int)(U32(image, descriptor + 8 + 8 * i) & Mask);
            if (start > end) return null;
            crc = Crc16(image[start..(end + 1)], crc);
        }
        return (ushort)crc;
    }

    static ushort Crc16(ReadOnlySpan<byte> data, uint crc)
    {
        foreach (var b in data)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1;
        }
        return (ushort)crc;
    }

    static ushort U16(ReadOnlySpan<byte> b, int at) => (ushort)(b[at & Mask] | b[(at + 1) & Mask] << 8);

    static uint U32(ReadOnlySpan<byte> b, int at) => (uint)(U16(b, at) | U16(b, at + 2) << 16);
}
