using MS43Logger.Core.LiveTuning;

namespace MS43Logger.Core.Flashing;

/// <summary>Where a calibration write is.</summary>
public enum CalibrationWriteStage { Unlocking, Checking, Erasing, Writing, Finalizing, Verifying, Done }

/// <summary>A step of a calibration write: its stage, and the blocks or bytes done of the stage's total.</summary>
public sealed record CalibrationWriteProgress(CalibrationWriteStage Stage, int Done, int Total)
{
    /// <summary>The flash area the step is in: "calibration", or "program" during a full write.</summary>
    public string Area { get; init; } = "calibration";
}

/// <summary>
/// One area the boot block writes, erases and checks as a whole: its file
/// range up to its tag, which the ECU writes itself at the final check, the CPU address the ECU takes its commands at
/// (file + <paramref name="CpuOffset"/>), the tag's two words, and the check result that means "not complete".
/// </summary>
public sealed record FlashArea(string Name, int FileStart, int FileTag, int FileEnd, int CpuOffset, ushort TagLow, ushort TagHigh, byte Incomplete)
{
    /// <summary>The calibration sector: file 0x70000 to 0x7FFFF, CPU 07:0000, tag 2442 9048 at 0x7FFF0.</summary>
    public static FlashArea Calibration { get; } = new("calibration", 0x70000, 0x7FFF0, 0x80000, 0, 0x2442, 0x9048, 0x0F);

    /// <summary>The program: file 0x10000 to 0x6FFFF (six sectors), at CPU 09:0000, tag 4890 4224 at 0x6FFF0.</summary>
    public static FlashArea Program { get; } = new("program", 0x10000, 0x6FFF0, 0x70000, 0x80000, 0x4890, 0x4224, 0x0C);

    public int CpuStart => FileStart + CpuOffset;
}

/// <summary>
/// A calibration write that stopped. <see cref="FlashChanged"/> is false when it stopped before the erase: the ECU still
/// holds its calibration as it was. When true, the ECU's calibration is erased or part written: the ECU waits in its boot
/// block until a write completes (the same write again, or MS4x Flasher's Partial Write of a backup).
/// </summary>
public sealed class CalibrationWriteException(string message, CalibrationWriteStage stage, bool flashChanged, Exception? inner = null)
    : Exception(message, inner)
{
    public CalibrationWriteStage Stage { get; } = stage;

    public bool FlashChanged { get; } = flashChanged;
}

/// <summary>
/// Writes the MS43's calibration sector (0x70000 to 0x7FFFF) through the ECU's own DS2 flash commands, as its boot block
/// handles them: unlock (90h), check, erase, write, finalize (07h), then a read
/// back of the whole sector. It works the same on a running ECU (key on, engine stopped) and on one waiting in its boot
/// block after a write was cut, so a cut write is finished by running the same write again.
/// <list type="bullet">
/// <item>Only the calibration sector. Every 07h request is built by <see cref="Command"/>, which refuses any other
/// address before anything is sent. The program and the boot block are out of its reach.</item>
/// <item>The tag (0x7FFF0) is never sent: the ECU writes it itself at the final check, and only when the data it holds is
/// whole. A cut anywhere leaves the tag missing, and the ECU stays in its boot block, where it can be written again.</item>
/// <item>Nothing is erased before the unlock and the check have passed, and a cancel is honoured only until then.</item>
/// <item>A request with no reply is sent again (the boot can miss a byte at high baud rates); a refusal stops the write.</item>
/// </list>
/// Calibration only. It does not check
/// the image's checksums, its ID strings or its maps: the caller builds and checks the image.
/// </summary>
public sealed class CalibrationWriter(IDs2Line line)
{
    public const int Start = 0x70000, Size = 0x10000, End = Start + Size, TagAddress = 0x7FFF0, BlockBytes = 118;

    /// <summary>The tag the ECU writes at 0x7FFF0 when the calibration is whole: the words 2442h and 9048h.</summary>
    public const ushort TagLow = 0x2442, TagHigh = 0x9048;

    internal const byte Check = 0x0F, Erase = 0x06, Program = 0x02;
    const byte Flash = 0x07;
    const byte Done = 0xA0, Busy = 0xA1, ResultOk = 0x01;
    const int Attempts = 6;

    /// <summary>The boot block bytes the key is made from (00:055E-05AA): 0x3F90-0x3F93, 0x3F98-0x3F99, 0x3F9C-0x3F9D.</summary>
    const int KeyBytesAddress = 0x3F90, KeyBytesCount = 14;

    /// <summary>How long the ECU may take: to give the seed after key-on, to erase (8 s at most a sector), to finalize.</summary>
    public int SeedSeconds { get; init; } = 20;
    public int EraseListenMilliseconds { get; init; } = 15_000;
    public int FinalizeSeconds { get; init; } = 30;

    /// <summary>
    /// How long to wait for a block's answer before sending it again. The running program answers within about 50 ms; the
    /// boot loop, busy with its checksum task, sometimes takes over 200 ms [emu]: 300 ms.
    /// </summary>
    public int WriteListenMilliseconds { get; init; } = 300;

    internal CalibrationWriteStage Stage;
    internal bool Changed;
    internal string AreaName = "calibration";

    /// <summary>Requests sent again after no reply, over this writer's life.</summary>
    public int Resent { get; private set; }

    internal IDs2Line Line => line;

    /// <summary>The 07h request for <paramref name="sub"/> at <paramref name="address"/>, refused outside the calibration sector.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The address, or a write's end, is outside 0x70000 to 0x7FFEF, or a check or erase is not at 0x70000.</exception>
    public static byte[] Command(byte sub, int address, ReadOnlySpan<byte> data = default) => AreaCommand(FlashArea.Calibration, sub, address, data);

    /// <summary>The 07h request for <paramref name="sub"/> at <paramref name="address"/>, refused outside <paramref name="area"/>.</summary>
    internal static byte[] AreaCommand(FlashArea area, byte sub, int address, ReadOnlySpan<byte> data = default)
    {
        switch (sub)
        {
            case Check or Erase:
                if (address != area.CpuStart || !data.IsEmpty)
                    throw new ArgumentOutOfRangeException(nameof(address), $"A check or an erase of the {area.Name} goes to {area.CpuStart:X6} only, with no data.");
                break;
            case Program:
                if (data.Length is < 1 or > BlockBytes)
                    throw new ArgumentOutOfRangeException(nameof(data), $"A write takes 1 to {BlockBytes} bytes.");
                if (address < area.CpuStart || address + data.Length > area.FileTag + area.CpuOffset)
                    throw new ArgumentOutOfRangeException(nameof(address), $"A write goes inside {area.CpuStart:X6} to {area.FileTag + area.CpuOffset - 1:X6}; the tag is the ECU's to write.");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(sub), $"07 {sub:X2} is not a command this writer sends.");
        }
        var frame = new byte[6 + data.Length];
        frame[0] = Flash;
        frame[1] = sub;
        frame[2] = (byte)(address >> 16);
        frame[3] = (byte)(address >> 8);
        frame[4] = (byte)address;
        frame[5] = (byte)data.Length;
        data.CopyTo(frame.AsSpan(6));
        return frame;
    }

    /// <summary>The key for a seed reply frame: four of its bytes from <paramref name="index"/>, each plus two boot block bytes.</summary>
    public static byte[] Key(IReadOnlyList<byte> seedReply, byte index, ReadOnlySpan<byte> keyBytes)
    {
        // keyBytes holds 0x3F90 to 0x3F9D. Key byte n = seed[(index + n) mod length] + [a_n] + [b_n].
        int[] a = { 0xC, 0xD, 0x8, 0x9 }, b = { 0x0, 0x1, 0x2, 0x3 };
        var length = seedReply[1];
        var key = new byte[4];
        for (var n = 0; n < 4; n++)
            key[n] = (byte)(seedReply[(index % length + n) % length] + keyBytes[a[n]] + keyBytes[b[n]]);
        return key;
    }

    /// <summary>Refuses an image the ECU could not end up holding: the wrong size, no tag, or bytes after the tag.</summary>
    public static void CheckImage(ReadOnlySpan<byte> calibration)
    {
        if (calibration.Length != Size)
            throw new ArgumentException($"A calibration is {Size} bytes; this one is {calibration.Length}.", nameof(calibration));
        CheckArea(FlashArea.Calibration, calibration, Start);
    }

    /// <summary>The area's tag in <paramref name="image"/> (its first byte is file offset <paramref name="imageStart"/>), and erased bytes after it.</summary>
    internal static void CheckArea(FlashArea area, ReadOnlySpan<byte> image, int imageStart)
    {
        var tag = area.FileTag - imageStart;
        if (Word(image, tag) != area.TagLow || Word(image, tag + 2) != area.TagHigh)
            throw new ArgumentException($"The {area.Name}'s tag at 0x{area.FileTag:X5} is not {area.TagLow:X4} {area.TagHigh:X4}: the ECU would not start on it.", nameof(image));
        if (image[(tag + 4)..(area.FileEnd - imageStart)].ContainsAnyExcept((byte)0xFF))
            throw new ArgumentException($"The {area.Name} has bytes after its tag; the ECU's write leaves them erased.", nameof(image));
    }

    /// <summary>Reads the whole calibration sector from the ECU.</summary>
    public byte[] Read() => line.Read(Start, Size);

    /// <summary>
    /// Writes <paramref name="calibration"/> (the 64 KiB of 0x70000 to 0x7FFFF, tag included) and reads it back.
    /// </summary>
    /// <exception cref="CalibrationWriteException">The write stopped; see <see cref="CalibrationWriteException.FlashChanged"/>.</exception>
    public void Write(ReadOnlySpan<byte> calibration, IProgress<CalibrationWriteProgress>? progress = null,
        CancellationToken cancel = default)
    {
        CheckImage(calibration);
        var image = new byte[0x80000];
        Array.Fill(image, (byte)0xFF);
        calibration.CopyTo(image.AsSpan(Start));
        Run(progress, () =>
        {
            Unlock(progress);
            CheckBefore(FlashArea.Calibration, progress);
            cancel.ThrowIfCancellationRequested();       // the last moment a cancel leaves the ECU as it was
            WriteArea(FlashArea.Calibration, image, progress);
            Verify(FlashArea.Calibration, image, progress);
        });
    }

    // ---- the engine, shared with FullFlashWriter ----

    /// <summary>Runs <paramref name="steps"/>, turning a link failure into a <see cref="CalibrationWriteException"/> that says whether the flash changed.</summary>
    internal void Run(IProgress<CalibrationWriteProgress>? progress, Action steps)
    {
        Stage = CalibrationWriteStage.Unlocking;
        Changed = false;
        try
        {
            steps();
            progress?.Report(new(CalibrationWriteStage.Done, 1, 1) { Area = AreaName });
        }
        catch (CalibrationWriteException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is TimeoutException or IOException or InvalidDataException or Ds2RefusedException)
        {
            var where = AreaName == "calibration" ? string.Empty : " the " + AreaName;
            throw new CalibrationWriteException($"The link to the ECU failed while {Describe(Stage)}{where}: {error.Message}", Stage, Changed, error);
        }
    }

    internal void Unlock(IProgress<CalibrationWriteProgress>? progress)
    {
        Stage = CalibrationWriteStage.Unlocking;
        progress?.Report(new(Stage, 0, 1) { Area = AreaName });
        var keyBytes = line.Read(KeyBytesAddress, KeyBytesCount);
        var until = line.MonotonicMilliseconds + SeedSeconds * 1000L;
        byte[] seed;
        while (true)
        {
            seed = Send(new byte[] { 0x90, 0x42, 0x4D, 0x57, 0x01 });
            if (seed.Length > 5 && seed[2] == Done)
                break;
            if (seed[2] != Busy || line.MonotonicMilliseconds > until)
                throw new CalibrationWriteException($"The ECU did not give its seed (status {seed[2]:X2}).", CalibrationWriteStage.Unlocking, Changed);
            line.WaitMilliseconds(500);                  // the boot gives the seed some seconds after key-on
        }
        var key = Key(seed, 0x01, keyBytes);
        var reply = Send(new byte[] { 0x90, key[0], key[1], key[2], key[3] });
        if (reply[2] != Done)
            throw new CalibrationWriteException($"The ECU refused the key (status {reply[2]:X2}); nothing was written.", CalibrationWriteStage.Unlocking, Changed);
    }

    /// <summary>The check before an erase: "complete" (01h) or a "not complete" (0Ch, 0Fh); any other answer stops the write.</summary>
    internal void CheckBefore(FlashArea area, IProgress<CalibrationWriteProgress>? progress)
    {
        AreaName = area.Name;
        Stage = CalibrationWriteStage.Checking;
        progress?.Report(new(Stage, 0, 1) { Area = area.Name });
        var check = Send(AreaCommand(area, Check, area.CpuStart));
        ExpectDone(check, "check");
        if (check[8] is not (ResultOk or 0x0C or 0x0F))
            throw new CalibrationWriteException($"The ECU's {area.Name} check answered {check[8]:X2}; nothing more was written.", Stage, Changed);
    }

    /// <summary>Erases the area, writes its blocks from <paramref name="image"/> (512 KiB, by file offset) and the final check.</summary>
    internal void WriteArea(FlashArea area, byte[] image, IProgress<CalibrationWriteProgress>? progress)
    {
        AreaName = area.Name;
        Stage = CalibrationWriteStage.Erasing;
        progress?.Report(new(Stage, 0, 1) { Area = area.Name });
        Changed = true;
        EraseArea(area);

        Stage = CalibrationWriteStage.Writing;
        var blocks = Blocks(area, image);
        for (var i = 0; i < blocks.Count; i++)
        {
            progress?.Report(new(Stage, i, blocks.Count) { Area = area.Name });
            var at = blocks[i];
            var reply = Send(AreaCommand(area, Program, at + area.CpuOffset, image.AsSpan(at, Math.Min(BlockBytes, area.FileTag - at))), WriteListenMilliseconds);
            ExpectDone(reply, $"write at {at + area.CpuOffset:X6}");
            if (reply[8] != ResultOk)
                throw new CalibrationWriteException($"The ECU could not write {at + area.CpuOffset:X6} (result {reply[8]:X2}).", Stage, true);
        }
        progress?.Report(new(Stage, blocks.Count, blocks.Count) { Area = area.Name });

        Stage = CalibrationWriteStage.Finalizing;
        progress?.Report(new(Stage, 0, 1) { Area = area.Name });
        var final = FinalCheck(area);
        if (final[8] != ResultOk)
            throw new CalibrationWriteException($"The ECU did not take the {area.Name} as whole (result {final[8]:X2}); it waits to be written again.", Stage, true);
    }

    /// <summary>Reads the area back, tag included, and compares it with <paramref name="image"/>.</summary>
    internal void Verify(FlashArea area, byte[] image, IProgress<CalibrationWriteProgress>? progress)
    {
        AreaName = area.Name;
        Stage = CalibrationWriteStage.Verifying;
        var size = area.FileEnd - area.FileStart;
        const int chunk = 0x800;
        for (var at = 0; at < size; at += chunk)
        {
            progress?.Report(new(Stage, at, size) { Area = area.Name });
            var back = line.Read(area.CpuStart + at, Math.Min(chunk, size - at));
            for (var k = 0; k < back.Length; k++)
                if (back[k] != image[area.FileStart + at + k])
                    throw new CalibrationWriteException($"The {area.Name} read back differs from the image at {area.FileStart + at + k:X5}.", Stage, true);
        }
    }

    /// <summary>The blocks to send: 118 bytes each from the area's start, the last one ending before the tag; all-FFh blocks stay erased.</summary>
    static List<int> Blocks(FlashArea area, byte[] image)
    {
        var blocks = new List<int>();
        for (var at = area.FileStart; at < area.FileTag; at += BlockBytes)
        {
            if (image.AsSpan(at, Math.Min(BlockBytes, area.FileTag - at)).ContainsAnyExcept((byte)0xFF))
                blocks.Add(at);
        }
        return blocks;
    }

    void EraseArea(FlashArea area)
    {
        // A sector takes up to 8 s [ext]: the listen time grows with the area's sectors.
        var listen = EraseListenMilliseconds * Math.Max(1, (area.FileEnd - area.FileStart) / 0x10000);
        try
        {
            var reply = line.Request(AreaCommand(area, Erase, area.CpuStart), listen);
            ExpectDone(reply, "erase");
            if (reply[8] != ResultOk)
                throw new CalibrationWriteException($"The ECU could not erase the {area.Name} (result {reply[8]:X2}).", CalibrationWriteStage.Erasing, true);
            return;
        }
        catch (TimeoutException)
        {
            Resent++;
        }
        // No answer: the request was lost, or its answer was. A second erase after one that ran is refused (A2) [emu], so
        // ask again, and on a refusal look whether the area reads erased.
        var again = line.Request(AreaCommand(area, Erase, area.CpuStart), listen);
        if (again[2] == Done && again[8] == ResultOk)
            return;
        var first = line.Read(area.CpuStart, Ds2Memory.MostRead);
        var last = line.Read(area.FileEnd + area.CpuOffset - Ds2Memory.MostRead, Ds2Memory.MostRead);
        if (first.Concat(last).Any(b => b != 0xFF))
            throw new CalibrationWriteException($"The erase was not confirmed (status {again[2]:X2}) and the {area.Name} does not read erased.", CalibrationWriteStage.Erasing, true);
    }

    byte[] FinalCheck(FlashArea area)
    {
        var until = line.MonotonicMilliseconds + FinalizeSeconds * 1000L;
        while (true)
        {
            var reply = Send(AreaCommand(area, Check, area.CpuStart));
            if (reply[2] == Done && reply.Length >= 10)
                return reply;
            if (reply[2] != Busy || line.MonotonicMilliseconds > until)
                throw new CalibrationWriteException($"The ECU's final check of the {area.Name} answered status {reply[2]:X2}; it waits to be written again.", CalibrationWriteStage.Finalizing, true);
            line.WaitMilliseconds(200);
        }
    }

    /// <summary>One request, sent again when no reply comes. A reply with the wrong length or xor is a link failure.</summary>
    internal byte[] Send(byte[] payload, int listenMilliseconds = 1_000)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var reply = line.Request(payload, listenMilliseconds);
                OverlayContract.ValidateFrame(reply);
                return reply;
            }
            catch (TimeoutException) when (attempt < Attempts)
            {
                Resent++;
                line.WaitMilliseconds(20);
            }
        }
    }

    void ExpectDone(byte[] reply, string what)
    {
        if (reply.Length < 10 || reply[2] != Done)
            throw new CalibrationWriteException($"The ECU refused the {what} (status {reply[2]:X2}).", Stage, Changed);
    }

    static string Describe(CalibrationWriteStage stage) => stage switch
    {
        CalibrationWriteStage.Unlocking => "unlocking",
        CalibrationWriteStage.Checking => "checking",
        CalibrationWriteStage.Erasing => "erasing",
        CalibrationWriteStage.Writing => "writing",
        CalibrationWriteStage.Finalizing => "finishing",
        _ => "reading back",
    };

    internal static ushort Word(ReadOnlySpan<byte> b, int at) => (ushort)(b[at] | (b[at + 1] << 8));
}
