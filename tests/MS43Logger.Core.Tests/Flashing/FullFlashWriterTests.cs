using MS43Logger.Core.Flashing;

namespace MS43Logger.Core.Tests.Flashing;

/// <summary>The full writer's guards, without an ECU; its writes run on the emulator in integration/CalibrationFlash.Tests.</summary>
public class FullFlashWriterTests
{
    [Theory]
    [InlineData(0x02, 0x000000)]     // the boot block
    [InlineData(0x02, 0x008000)]     // the monitor module's sector
    [InlineData(0x02, 0x010000)]     // the program, at its file address: the ECU takes it at 09:0000
    [InlineData(0x02, 0x0EFFF0)]     // the program tag
    [InlineData(0x02, 0x0EFFEE)]     // a write that would reach it
    [InlineData(0x02, 0x07FFF0)]     // the calibration tag
    [InlineData(0x06, 0x000000)]
    [InlineData(0x06, 0x0A0000)]     // an erase anywhere but the program's or the calibration's start
    [InlineData(0x0F, 0x010000)]
    public void ACommandOutsideTheProgramAndTheCalibration_IsRefused(byte sub, int address)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FullFlashWriter.Command(sub, address, sub == 0x02 ? new byte[4] : default));
    }

    [Fact]
    public void TheProgramAndTheCalibration_AreTakenAtTheirOwnAddresses()
    {
        Assert.Equal(new byte[] { 0x07, 0x06, 0x09, 0x00, 0x00, 0x00 }, FullFlashWriter.Command(0x06, 0x090000));
        Assert.Equal(new byte[] { 0x07, 0x0F, 0x07, 0x00, 0x00, 0x00 }, FullFlashWriter.Command(0x0F, 0x070000));
        Assert.Equal(new byte[] { 0x07, 0x02, 0x0E, 0xFF, 0xEE, 0x02, 0xAA, 0xBB }, FullFlashWriter.Command(0x02, 0x0EFFEE, new byte[] { 0xAA, 0xBB }));
    }

    [Fact]
    public void AnImageThatIsNotWholeAndSound_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => FullFlashWriter.CheckImage(new byte[0x70000]));
        var erased = new byte[0x80000];
        Array.Fill(erased, (byte)0xFF);
        Assert.Contains("tag", Assert.Throws<ArgumentException>(() => FullFlashWriter.CheckImage(erased)).Message);
        // Both tags in place, nothing else: the checksums do not verify.
        erased[0x6FFF0] = 0x90; erased[0x6FFF1] = 0x48; erased[0x6FFF2] = 0x24; erased[0x6FFF3] = 0x42;
        erased[0x7FFF0] = 0x42; erased[0x7FFF1] = 0x24; erased[0x7FFF2] = 0x48; erased[0x7FFF3] = 0x90;
        Assert.Contains("verify", Assert.Throws<ArgumentException>(() => FullFlashWriter.CheckImage(erased)).Message);
    }
}
