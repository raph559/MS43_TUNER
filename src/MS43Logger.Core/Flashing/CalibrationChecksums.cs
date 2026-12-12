namespace MS43Logger.Core.Flashing;

/// <summary>
/// The MS43's two calibration checksums, the ones an edit to the calibration changes: the calibration sum, stored at
/// 0x72FFC, and the calibration CRC, stored at 0x73FE0. Both are stored inside the calibration, but their seeds and the sum's ranges are described in
/// the program area, so <see cref="Read"/> reads those few bytes from the ECU. Every range must lie inside the
/// calibration sector; an ECU whose own calibration does not verify with them is refused (<see cref="Verify"/>), so an
/// image is only fixed by rules this ECU is shown to follow.
/// </summary>
public sealed class CalibrationChecksums
{
    const int Start = CalibrationWriter.Start, End = CalibrationWriter.End;
    const int SumStore = 0x72FFC, SumSeed = 0x6FDB8, SumRanges = 0x6FDCE;
    const int CrcStore = 0x73FE0, CrcSeedPointer = 0x6ED5A;
    const int MaxRanges = 16;

    readonly uint _sumSeed;
    readonly (int Start, int End)[] _sumRanges;
    readonly int _crcSeedAt;
    readonly ushort? _crcSeedOutside;

    CalibrationChecksums(uint sumSeed, (int, int)[] sumRanges, int crcSeedAt, ushort? crcSeedOutside)
    {
        _sumSeed = sumSeed;
        _sumRanges = sumRanges;
        _crcSeedAt = crcSeedAt;
        _crcSeedOutside = crcSeedOutside;
    }

    /// <summary>Reads the descriptors from the ECU: <paramref name="read"/> takes an address and a count.</summary>
    /// <exception cref="InvalidDataException">A range or the CRC seed is not where this class can use it.</exception>
    public static CalibrationChecksums Read(Func<int, int, byte[]> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var sumSeed = U32(read(SumSeed, 4), 0);
        var ranges = read(SumRanges, 16);
        var sumRanges = new (int, int)[2];
        for (var i = 0; i < 2; i++)
        {
            var from = (int)(U32(ranges, 8 * i) & 0x7FFFF);
            var to = (int)(U32(ranges, 8 * i + 4) & 0x7FFFF);
            if (to > from && (from < Start || to > End))
                throw new InvalidDataException($"The calibration sum's range {i} ({from:X5} to {to:X5}) is not inside the calibration.");
            sumRanges[i] = (from, Math.Max(from, to));
        }
        var seedAt = (int)(U32(read(CrcSeedPointer, 4), 0) & 0x7FFFF);
        ushort? outside = seedAt is >= Start and < End - 1 ? null : U16(read(seedAt, 2), 0);
        return new CalibrationChecksums(sumSeed, sumRanges, seedAt, outside);
    }

    /// <summary>Whether <paramref name="calibration"/> (64 KiB) holds the two values these descriptors give for it.</summary>
    public bool Verify(ReadOnlySpan<byte> calibration)
    {
        var (sum, crc) = Compute(calibration);
        return U32(calibration, SumStore - Start) == sum && U16(calibration, CrcStore - Start) == crc;
    }

    /// <summary>Writes both values into <paramref name="calibration"/>, the sum first: it lies inside the CRC's ranges.</summary>
    public void Fix(Span<byte> calibration)
    {
        var sum = Sum(calibration);
        Put32(calibration, SumStore - Start, sum);
        Put16(calibration, CrcStore - Start, Crc(calibration));
    }

    (uint Sum, ushort Crc) Compute(ReadOnlySpan<byte> calibration)
    {
        if (calibration.Length != CalibrationWriter.Size)
            throw new ArgumentException($"A calibration is {CalibrationWriter.Size} bytes.", nameof(calibration));
        // The CRC covers the stored sum, so it is computed over the image as it would be with this sum in place.
        var withSum = calibration.ToArray();
        var sum = Sum(withSum);
        Put32(withSum, SumStore - Start, sum);
        return (sum, Crc(withSum));
    }

    uint Sum(ReadOnlySpan<byte> calibration)
    {
        var sum = _sumSeed;
        foreach (var (from, to) in _sumRanges)
            for (var at = from; at + 1 < to; at += 2)
                sum += U16(calibration, at - Start);
        return sum;
    }

    ushort Crc(ReadOnlySpan<byte> calibration)
    {
        uint crc = _crcSeedOutside ?? U16(calibration, _crcSeedAt - Start);
        var descriptor = CrcStore - Start;
        int count = U16(calibration, descriptor + 2);
        if (count > MaxRanges)
            throw new InvalidDataException($"The calibration CRC's descriptor lists {count} ranges.");
        for (var i = 0; i < count; i++)
        {
            var from = (int)(U32(calibration, descriptor + 4 + 8 * i) & 0x7FFFF);
            var to = (int)(U32(calibration, descriptor + 8 + 8 * i) & 0x7FFFF);
            if (from > to || from < Start || to >= End)
                throw new InvalidDataException($"The calibration CRC's range {i} ({from:X5} to {to:X5}) is not inside the calibration.");
            foreach (var b in calibration[(from - Start)..(to - Start + 1)])
            {
                crc ^= b;
                for (var bit = 0; bit < 8; bit++)
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1;
            }
        }
        return (ushort)crc;
    }

    static ushort U16(ReadOnlySpan<byte> b, int at) => (ushort)(b[at] | b[at + 1] << 8);

    static uint U32(ReadOnlySpan<byte> b, int at) => (uint)(b[at] | b[at + 1] << 8 | b[at + 2] << 16 | b[at + 3] << 24);

    static void Put16(Span<byte> b, int at, ushort value)
    {
        b[at] = (byte)value;
        b[at + 1] = (byte)(value >> 8);
    }

    static void Put32(Span<byte> b, int at, uint value)
    {
        for (var i = 0; i < 4; i++)
            b[at + i] = (byte)(value >> 8 * i);
    }
}
