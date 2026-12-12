using MS43Logger.Core.Flashing;
using MS43Logger.Core.LiveTuning;

namespace MS43Logger.Core.Tests.Flashing;

/// <summary>
/// The calibration writer's guards, without an ECU. Its writes themselves are tested on the simulator's ECU in
/// integration/CalibrationFlash.Tests (the repository root), which ties the app to the emulator.
/// </summary>
public class CalibrationWriterTests
{
    static byte[] Calibration()
    {
        var c = new byte[CalibrationWriter.Size];
        Array.Fill(c, (byte)0x5A, 0, 0xFFF0);
        c[0xFFF0] = 0x42; c[0xFFF1] = 0x24; c[0xFFF2] = 0x48; c[0xFFF3] = 0x90;
        Array.Fill(c, (byte)0xFF, 0xFFF4, 12);
        return c;
    }

    [Theory]
    [InlineData(0x02, 0x000000)]     // the boot block
    [InlineData(0x02, 0x003000)]
    [InlineData(0x02, 0x090000)]     // the program
    [InlineData(0x02, 0x06FFF0)]     // the program tag
    [InlineData(0x02, 0x07FFF0)]     // the calibration tag
    [InlineData(0x02, 0x07FFEE)]     // a write that would reach the tag
    [InlineData(0x02, 0x080000)]
    [InlineData(0x06, 0x090000)]     // erase the program
    [InlineData(0x06, 0x000000)]
    [InlineData(0x0F, 0x090000)]
    public void ACommandOutsideTheCalibration_IsRefused(byte sub, int address)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CalibrationWriter.Command(sub, address, sub == 0x02 ? new byte[4] : default));
    }

    [Fact]
    public void OnlyCheckEraseAndWriteExist()
    {
        foreach (var sub in Enumerable.Range(0, 256).Select(s => (byte)s).Except(new byte[] { 0x02, 0x06, 0x0F }))
            Assert.Throws<ArgumentOutOfRangeException>(() => CalibrationWriter.Command(sub, CalibrationWriter.Start));
    }

    [Fact]
    public void AWriteIsAtMost118Bytes_AndEndsBeforeTheTag()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CalibrationWriter.Command(0x02, 0x070000, new byte[119]));
        Assert.Throws<ArgumentOutOfRangeException>(() => CalibrationWriter.Command(0x02, 0x070000, default));
        Assert.Equal(new byte[] { 0x07, 0x02, 0x07, 0xFF, 0xEE, 0x02, 0xAA, 0xBB },
            CalibrationWriter.Command(0x02, 0x07FFEE, new byte[] { 0xAA, 0xBB }));
        Assert.Equal(new byte[] { 0x07, 0x06, 0x07, 0x00, 0x00, 0x00 }, CalibrationWriter.Command(0x06, 0x070000));
    }

    [Fact]
    public void TheKey_IsFourSeedBytesPlusTheBootBytes()
    {
        var seed = new byte[] { 0x12, 0x08, 0xA0, 0x10, 0x20, 0x30, 0x40, 0x00 };
        var boot = new byte[14];
        boot[0x0] = 1; boot[0xC] = 2;     // byte 0: + [3F90] + [3F9C]
        boot[0x1] = 3; boot[0xD] = 4;
        boot[0x2] = 5; boot[0x8] = 6;
        boot[0x3] = 7; boot[0x9] = 8;
        // index 1: seed bytes 1 to 4 = 08 A0 10 20
        Assert.Equal(new byte[] { 0x08 + 3, 0xA0 + 7, 0x10 + 11, 0x20 + 15 }, CalibrationWriter.Key(seed, 0x01, boot));
        // index 7 wraps inside the frame: 00 12 08 A0
        Assert.Equal(new byte[] { 0x00 + 3, 0x12 + 7, 0x08 + 11, 0xA0 + 15 }, CalibrationWriter.Key(seed, 0x07, boot));
    }

    [Fact]
    public void AnImageTheEcuCouldNotHold_IsRefused_AndNothingIsSent()
    {
        var line = new SilentLine();
        var writer = new CalibrationWriter(line);
        Assert.Throws<ArgumentException>(() => writer.Write(new byte[0x80000]));
        var noTag = Calibration();
        noTag[0xFFF2] = 0x00;
        Assert.Throws<ArgumentException>(() => writer.Write(noTag));
        var afterTag = Calibration();
        afterTag[0xFFFA] = 0x00;
        Assert.Throws<ArgumentException>(() => writer.Write(afterTag));
        Assert.Equal(0, line.Requests);
        CalibrationWriter.CheckImage(Calibration());
    }

    [Fact]
    public void ALinkThatNeverAnswers_StopsBeforeAnyErase()
    {
        var line = new SilentLine();
        var error = Assert.Throws<CalibrationWriteException>(() => new CalibrationWriter(line).Write(Calibration()));
        Assert.False(error.FlashChanged);
        Assert.Equal(CalibrationWriteStage.Unlocking, error.Stage);
        Assert.DoesNotContain(line.Sent, p => p is [0x07, ..]);
    }

    sealed class SilentLine : IDs2Line
    {
        public int Requests => Sent.Count;

        public List<byte[]> Sent { get; } = new();

        public void WaitMilliseconds(int milliseconds) { }

        public byte[] Request(IReadOnlyList<byte> payload, int listenMilliseconds = 400)
        {
            Sent.Add(payload.ToArray());
            throw new TimeoutException();
        }
    }
}
