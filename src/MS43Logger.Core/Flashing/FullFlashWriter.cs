using MS43Logger.Core.LiveTuning;

namespace MS43Logger.Core.Flashing;

/// <summary>
/// A full write for recovery: a known-good 512 KiB image written back into the ECU through its own boot block, the
/// program (0x10000 to 0x6FFFF) then the calibration (0x70000 to 0x7FFFF), as MS4x Flasher's Full Write does. It is for
/// getting a car back without the laptop: an ECU left in its boot block by a cut flash, or a calibration or program to
/// put back as it was. The same protocol and engine as <see cref="CalibrationWriter"/>.
/// <list type="bullet">
/// <item>The image must be whole and sound before anything is sent: 512 KiB, both tags, erased bytes after them, and all
/// five checksums verifying (<see cref="FlashChecksums"/>).</item>
/// <item>It must be this ECU's: its boot block and 0x8000 to 0xDFFF, which no write touches, are read from the ECU first
/// and must be the image's, byte for byte. A file from another car or another bin family is refused unsent.</item>
/// <item>The boot block and 0x8000 to 0xFFFF are never written. The tags are never sent: the ECU writes each at its final
/// check, when the area it closes is whole. A cut anywhere leaves the ECU in its boot block, where the same write
/// finishes the job [emu].</item>
/// <item>The ECU compares every block it programs with the request (result 01h) and checks each area at its final check;
/// the calibration is also read back whole. The program is not read back: 384 KiB more would double the time.</item>
/// </list>
/// </summary>
public sealed class FullFlashWriter(IDs2Line line)
{
    public const int ImageSize = 0x80000;

    /// <summary>What is compared with the ECU before a write: the boot block and the area after it up to the windows at 0xE000.</summary>
    public const int SameFrom = 0x0000, SameTo = 0xE000;

    private readonly CalibrationWriter _engine = new(line);

    /// <summary>Requests sent again after no reply, over this writer's life.</summary>
    public int Resent => _engine.Resent;

    /// <summary>Refuses an image that is not whole and sound; the reasons in words.</summary>
    /// <exception cref="ArgumentException">The size, a tag, the bytes after a tag, or a checksum.</exception>
    public static void CheckImage(ReadOnlySpan<byte> image)
    {
        if (image.Length != ImageSize)
            throw new ArgumentException($"A full image is {ImageSize:N0} bytes; this one is {image.Length:N0}.", nameof(image));
        CalibrationWriter.CheckArea(FlashArea.Program, image, 0);
        CalibrationWriter.CheckArea(FlashArea.Calibration, image, 0);
        if (FlashChecksums.Failing(image) is { Count: > 0 } failing)
            throw new ArgumentException($"The image's {string.Join(", ", failing)} do{(failing.Count == 1 ? "es" : string.Empty)} not verify: it is damaged or was edited without fixing them.", nameof(image));
    }

    /// <summary>The 07h request for <paramref name="sub"/> at <paramref name="address"/>, refused outside the program and the calibration.</summary>
    public static byte[] Command(byte sub, int address, ReadOnlySpan<byte> data = default)
    {
        var program = FlashArea.Program;
        var inProgram = sub == CalibrationWriter.Program
            ? address >= program.CpuStart && address < program.FileTag + program.CpuOffset
            : address == program.CpuStart;
        return CalibrationWriter.AreaCommand(inProgram ? program : FlashArea.Calibration, sub, address, data);
    }

    /// <summary>Writes <paramref name="image"/> whole: the program, then the calibration, then the calibration read back.</summary>
    /// <exception cref="CalibrationWriteException">The write stopped; see <see cref="CalibrationWriteException.FlashChanged"/>.</exception>
    public void Write(ReadOnlySpan<byte> image, IProgress<CalibrationWriteProgress>? progress = null, CancellationToken cancel = default)
    {
        CheckImage(image);
        var bytes = image.ToArray();
        _engine.Run(progress, () =>
        {
            _engine.AreaName = "program";
            _engine.Unlock(progress);
            var held = line.Read(SameFrom, SameTo - SameFrom);
            var differs = Enumerable.Range(0, held.Length).FirstOrDefault(k => held[k] != bytes[SameFrom + k], -1);
            if (differs >= 0)
                throw new CalibrationWriteException(
                    $"This image is not this ECU's: its boot area differs at {SameFrom + differs:X5}. Nothing was written.", CalibrationWriteStage.Checking, false);
            _engine.CheckBefore(FlashArea.Program, progress);
            cancel.ThrowIfCancellationRequested();       // the last moment a cancel leaves the ECU as it was
            _engine.WriteArea(FlashArea.Program, bytes, progress);
            _engine.CheckBefore(FlashArea.Calibration, progress);
            _engine.WriteArea(FlashArea.Calibration, bytes, progress);
            _engine.Verify(FlashArea.Calibration, bytes, progress);
        });
    }
}
