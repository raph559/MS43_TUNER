using System.IO.Ports;
using MS43Logger.Mobile;

namespace MS43Logger.Mobile.Tests;

/// <summary>The chips' register values for the DS2 line: 9600 and 125000 baud, 8 data bits, even parity, 1 stop bit.</summary>
public sealed class UsbSerialMathTests
{
    [Fact]
    public void FtdiDivisorsMatchLibftdi()
    {
        Assert.Equal(((ushort)0x4138, (ushort)0), UsbSerialMath.FtdiBaud(9600));
        Assert.Equal(((ushort)0x0018, (ushort)0), UsbSerialMath.FtdiBaud(125000));
        Assert.Equal(((ushort)0x001A, (ushort)0), UsbSerialMath.FtdiBaud(115200));
        Assert.Equal(125000, UsbSerialMath.FtdiActualBaud(125000));
        Assert.Equal(9600, UsbSerialMath.FtdiActualBaud(9600));
    }

    [Fact]
    public void FtdiLineIsEightEvenOne() => Assert.Equal(0x0208, UsbSerialMath.FtdiLine(8, Parity.Even, StopBits.One));

    [Fact]
    public void Ch340FollowsTheLinuxDriver()
    {
        Assert.Equal(0xB282, UsbSerialMath.Ch340Baud(9600));
        Assert.Equal(0xD083, UsbSerialMath.Ch340Baud(125000));
        Assert.Equal(0xD003, UsbSerialMath.Ch340Baud(125000, noBuffering: false));
        Assert.Equal(0xDB, UsbSerialMath.Ch340Line(Parity.Even, StopBits.One));
    }

    [Fact]
    public void Cp210xAndCdcLines()
    {
        Assert.Equal(0x0820, UsbSerialMath.Cp210xLine(8, Parity.Even, StopBits.One));
        Assert.Equal(new byte[] { 0x48, 0xE8, 0x01, 0x00, 0, 2, 8 }, UsbSerialMath.LineCoding(125000, 8, Parity.Even, StopBits.One));
    }

    [Theory]
    [InlineData(0x0403, 0x6001, UsbSerialChip.Ftdi)]
    [InlineData(0x1A86, 0x7523, UsbSerialChip.Ch340)]
    [InlineData(0x10C4, 0xEA60, UsbSerialChip.Cp210x)]
    [InlineData(0x067B, 0x2303, UsbSerialChip.Pl2303)]
    [InlineData(0x046D, 0xC52B, UsbSerialChip.Unknown)]
    public void ChipsByUsbId(int vendor, int product, UsbSerialChip chip) => Assert.Equal(chip, UsbSerialMath.ChipOf(vendor, product));
}
