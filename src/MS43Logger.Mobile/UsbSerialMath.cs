using System.IO.Ports;

namespace MS43Logger.Mobile;

/// <summary>The USB serial chips the app drives, by USB vendor and product ID.</summary>
public enum UsbSerialChip { Unknown, Ftdi, Ch340, Cp210x, Pl2303 }

/// <summary>
/// The register values the USB serial chips take for a baud rate and a line setting. Pure arithmetic, so it is tested on
/// the PC; the Android driver sends them in control transfers.
/// </summary>
public static class UsbSerialMath
{
    public static UsbSerialChip ChipOf(int vendorId, int productId) => (vendorId, productId) switch
    {
        (0x0403, 0x6001 or 0x6010 or 0x6011 or 0x6014 or 0x6015) => UsbSerialChip.Ftdi,
        (0x1A86, 0x7523 or 0x5523 or 0x7522) => UsbSerialChip.Ch340,
        (0x10C4, 0xEA60 or 0xEA70 or 0xEA71) => UsbSerialChip.Cp210x,
        (0x067B, 0x2303 or 0x23A3 or 0x23C3 or 0x23D3) => UsbSerialChip.Pl2303,
        _ => UsbSerialChip.Unknown,
    };

    /// <summary>
    /// FTDI SIO_SET_BAUD_RATE for the FT232R/FT232B family: a 3 MHz clock divided in eighths. Returns the request's value
    /// and index words. 9600 gives 0x4138, 125000 gives 0x0018 (exact).
    /// </summary>
    public static (ushort Value, ushort Index) FtdiBaud(int baud)
    {
        if (baud <= 0) throw new ArgumentOutOfRangeException(nameof(baud));
        int[] fractionCode = [0, 3, 2, 4, 1, 5, 6, 7];
        var eighths = (int)Math.Round(3_000_000.0 * 8 / baud);
        var whole = eighths >> 3;
        var fraction = eighths & 7;
        int encoded;
        if (whole == 0 && fraction == 0) encoded = 0;            // 3 Mbaud
        else if (whole == 1 && fraction == 0) encoded = 1;       // 2 Mbaud
        else encoded = whole | fractionCode[fraction] << 14;
        return ((ushort)(encoded & 0xFFFF), (ushort)(encoded >> 16 & 0xFFFF));
    }

    /// <summary>The baud an FTDI divisor gives, to check the error against the wanted rate.</summary>
    public static double FtdiActualBaud(int baud)
    {
        var eighths = (int)Math.Round(3_000_000.0 * 8 / baud);
        return eighths == 0 ? 3_000_000 : 3_000_000.0 * 8 / eighths;
    }

    /// <summary>FTDI SIO_SET_DATA: data bits, parity (0 none, 1 odd, 2 even), stop bits (0 one, 2 two). 8E1 gives 0x0208.</summary>
    public static ushort FtdiLine(int dataBits, Parity parity, StopBits stopBits) =>
        (ushort)(dataBits | ParityCode(parity) << 8 | (stopBits == StopBits.Two ? 2 : 0) << 11);

    /// <summary>
    /// CH340/CH341 prescaler and divisor (register 0x1312), as the Linux ch341 driver computes it. Bit 7 stops the chip
    /// holding received bytes until 32 have come; Linux sets it on chip versions above 0x27 (one older chip has it
    /// inverted), so <paramref name="noBuffering"/> follows the version. 9600 gives 0xB282, 125000 gives 0xD083.
    /// </summary>
    public static ushort Ch340Baud(int baud, bool noBuffering = true)
    {
        const int clock = 48_000_000;
        static int ClockDivisor(int ps, int fact) => 1 << (12 - 3 * ps - fact);
        static int MinRate(int ps) => clock / (ClockDivisor(ps, 1) * 512);
        baud = Math.Clamp(baud, 46, 3_000_000);
        var ps = 3;
        for (; ps >= 0; ps--)
            if (baud > MinRate(ps)) break;
        if (ps < 0) throw new ArgumentOutOfRangeException(nameof(baud));
        var fact = 1;
        var clockDivisor = ClockDivisor(ps, fact);
        var divisor = clock / (clockDivisor * baud);
        if (divisor < 9 || divisor > 255)
        {
            divisor /= 2;
            clockDivisor *= 2;
            fact = 0;
        }
        if (16L * clock / (clockDivisor * divisor) - 16L * baud >= 16L * baud - 16L * clock / (clockDivisor * (divisor + 1))) divisor++;
        if (fact == 1 && divisor % 2 == 0)
        {
            divisor /= 2;
            fact = 0;
        }
        return (ushort)((0x100 - divisor) << 8 | fact << 2 | ps | (noBuffering ? 0x80 : 0));
    }

    /// <summary>CH340 line control register (0x2518): receive and transmit on, 8 bits, the parity. 8E1 gives 0xDB.</summary>
    public static byte Ch340Line(Parity parity, StopBits stopBits)
    {
        var lcr = 0x80 | 0x40 | 0x03;                             // RX, TX, 8 data bits
        if (parity != Parity.None) lcr |= 0x08;
        lcr |= parity switch { Parity.Even => 0x10, Parity.Mark => 0x20, Parity.Space => 0x30, _ => 0 };
        if (stopBits == StopBits.Two) lcr |= 0x04;
        return (byte)lcr;
    }

    /// <summary>CP210x SET_LINE_CTL: data bits in the high byte, parity in bits 4..7, stop bits in 0..3. 8E1 gives 0x0820.</summary>
    public static ushort Cp210xLine(int dataBits, Parity parity, StopBits stopBits) =>
        (ushort)(dataBits << 8 | ParityCode(parity) << 4 | (stopBits == StopBits.Two ? 2 : 0));

    /// <summary>CDC/PL2303 SET_LINE_CODING's 7 bytes: baud (little-endian), stop bits, parity, data bits.</summary>
    public static byte[] LineCoding(int baud, int dataBits, Parity parity, StopBits stopBits) =>
    [
        (byte)baud, (byte)(baud >> 8), (byte)(baud >> 16), (byte)(baud >> 24),
        (byte)(stopBits switch { StopBits.OnePointFive => 1, StopBits.Two => 2, _ => 0 }),
        (byte)ParityCode(parity), (byte)dataBits,
    ];

    private static int ParityCode(Parity parity) => parity switch
    {
        Parity.Odd => 1, Parity.Even => 2, Parity.Mark => 3, Parity.Space => 4, _ => 0,
    };
}
