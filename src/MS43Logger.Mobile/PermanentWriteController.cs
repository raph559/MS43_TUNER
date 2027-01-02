using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using MS43Logger.Core.Flashing;
using MS43Logger.Core.LiveTuning;

namespace MS43Logger.Mobile;

/// <summary>An edited map that a permanent write puts into the ECU's calibration, and how many of its cells changed.</summary>
public sealed record PermanentChange(int Index, string Title, int Cells);

/// <summary>A condition for a write, and whether it holds now.</summary>
public sealed record WriteGate(string Text, bool Ok);

public enum PermanentWriteState { Ready, Working, Done, Failed }

/// <summary>What a write needs of the car link: the readings for its checks, and the line to itself.</summary>
public interface IWriteHost
{
    bool Connected { get; }

    /// <summary>The engine speed of the last sample, in rpm; null without one.</summary>
    double? EngineSpeed { get; }

    /// <summary>The battery voltage of the last sample; null without one.</summary>
    double? Battery { get; }

    /// <summary>Whether the link has stayed up since it was made: no drop and no restarted live session.</summary>
    bool CableSteady { get; }

    Task<T> RunExclusiveAsync<T>(Func<IDs2Line, T> work, string busy, string afterwards);
}

/// <summary>
/// "Make my edits permanent": the Live tuning page's edits written
/// into the ECU's calibration with <see cref="CalibrationWriter"/>, so the car runs them without the app.
/// <list type="bullet">
/// <item>The image: the ECU's own calibration, read whole first and saved on the unit as the backup, with the edited
/// maps' cells put in and its two checksums fixed (<see cref="CalibrationChecksums"/>). Only maps inside the calibration
/// go in; the Fun settings live in the program area, out of a calibration write's reach, and are listed as left out.</item>
/// <item>The checks: connected, engine stopped, battery at 11.5 V or more, a steady link. The write is refused while one
/// fails.</item>
/// <item>A write that stops after the erase leaves the ECU waiting in its boot block: the image is kept on the unit
/// (<see cref="Pending"/>) and <see cref="WriteAgainAsync"/> writes it again, from that state too.
/// <see cref="RestoreAsync"/> writes the latest backup back. Both first check that the image goes with the program in the
/// ECU: a three-slot firmware finds its slots in a calibration of its own kind only.</item>
/// </list>
/// </summary>
public sealed class PermanentWriteController
{
    /// <summary>
    /// The lowest battery voltage a write starts at: MS4x Flasher's own check (owner, 2026-11-14). A healthy battery reads
    /// about 12.2 to 12.6 V with the key on and the engine off.
    /// </summary>
    public const double LowestBattery = 11.5;
    const string Busy = "Writing the calibration. Keep the ignition on, engine off.";
    const string After = "Calibration written. Turn the key off, wait 10 seconds, then on again, and connect.";
    const string AfterFailure = "The write stopped. Keep the ignition on; the ECU waits to be written.";

    private readonly FunController _fun;
    private readonly LiveMapsController _maps;
    private readonly IWriteHost _host;
    private readonly Action<Action> _post;
    private readonly string _folder;

    /// <param name="folder">Where the backups and the pending image are kept (the app's own files).</param>
    /// <param name="post">Runs an action on the UI thread: progress comes from the write's thread.</param>
    public PermanentWriteController(FunController fun, LiveMapsController maps, IWriteHost host, string folder, Action<Action> post)
    {
        _fun = fun ?? throw new ArgumentNullException(nameof(fun));
        _maps = maps ?? throw new ArgumentNullException(nameof(maps));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _folder = folder ?? throw new ArgumentNullException(nameof(folder));
        _post = post ?? throw new ArgumentNullException(nameof(post));
        Directory.CreateDirectory(BackupFolder);
    }

    public event EventHandler? Changed;

    public PermanentWriteState State { get; private set; }

    /// <summary>What is happening, or what happened: one sentence.</summary>
    public string StatusText { get; private set; } = string.Empty;

    /// <summary>How far the job is, 0 to 1.</summary>
    public double Progress { get; private set; }

    /// <summary>How long the last job took, from its start to its end.</summary>
    public TimeSpan? Took { get; private set; }

    /// <summary>Whether the last failure came after the erase: the ECU waits in its boot block.</summary>
    public bool EcuWaiting { get; private set; }

    public string BackupFolder => Path.Combine(_folder, "backups");

    /// <summary>The image of a write that did not finish, kept until one does; null when none is waiting.</summary>
    public string? Pending => File.Exists(PendingPath) ? PendingPath : null;

    private string PendingPath => Path.Combine(_folder, "pending-calibration.bin");

    /// <summary>The newest backup on the unit, or null.</summary>
    public string? LatestBackup => Directory.Exists(BackupFolder)
        ? Directory.GetFiles(BackupFolder, "calibration-*.bin").OrderByDescending(path => path, StringComparer.Ordinal).FirstOrDefault()
        : null;

    /// <summary>The edited maps a write would put in, in the Live tuning list's order.</summary>
    public IReadOnlyList<PermanentChange> Changes
    {
        get
        {
            if (_fun.Page is not { } page || _fun.Flash is not { } flash) return [];
            var changes = new List<PermanentChange>();
            foreach (var map in Edited())
            {
                if (!InCalibration(map)) continue;
                changes.Add(new PermanentChange(map.Index, TitleOf(map), CellsChanged(map, page.Image.Bytes, flash[map.Index])));
            }
            var order = _maps.Entries.Select((entry, i) => (entry.Index, i)).ToDictionary(p => p.Index, p => p.i);
            return changes.OrderBy(change => order.GetValueOrDefault(change.Index, int.MaxValue)).ToArray();
        }
    }

    /// <summary>Edited settings a calibration write cannot carry: they are stored in the program area.</summary>
    public IReadOnlyList<string> LeftOut => _fun.Page is null || _fun.Flash is null ? []
        : Edited().Where(map => !InCalibration(map)).Select(TitleOf).Distinct().ToArray();

    /// <summary>The checks, as they stand now.</summary>
    public IReadOnlyList<WriteGate> Gates
    {
        get
        {
            var rpm = _host.EngineSpeed;
            var volts = _host.Battery;
            return
            [
                new WriteGate("Connected to the ECU", _host.Connected),
                new WriteGate(rpm is { } n ? $"Engine stopped (now {n:0} rpm)" : "Engine stopped (no reading yet)", rpm is 0),
                new WriteGate($"Battery at {LowestBattery.ToString("0.0", CultureInfo.InvariantCulture)} V or more"
                    + (volts is { } v ? $" (now {v.ToString("0.0", CultureInfo.InvariantCulture)} V)" : " (no reading yet)"),
                    volts >= LowestBattery),
                new WriteGate("The link has stayed up since it was made", _host.CableSteady),
            ];
        }
    }

    /// <summary>Why the edits cannot be written now, or null when they can.</summary>
    public string? WhyNotWrite
    {
        get
        {
            if (State == PermanentWriteState.Working) return "A write is running.";
            if (Pending is not null || PendingFull is not null) return "A write did not finish: write it again first.";
            if (_fun.Page is null) return _fun.ReadOnlyReason ?? "Connect to the car first.";
            if (Changes.Count == 0) return "No edited map to write: every map is as flashed.";
            return Gates.FirstOrDefault(gate => !gate.Ok)?.Text is { } failing ? $"Not yet: {failing}." : null;
        }
    }

    /// <summary>Reads the backup, builds the image and writes it.</summary>
    public Task WriteEditsAsync()
    {
        if (WhyNotWrite is { } why) return Refuse(why);
        var page = _fun.Page!.Image.Bytes.ToArray();
        var flash = _fun.Flash!.ToArray();
        var edited = Edited().Where(InCalibration).ToArray();
        var mapSwitch = _fun.MapSwitch;
        var activeSlot = _fun.ActiveSlot;
        return RunAsync(line =>
        {
            if (mapSwitch is not null && OverlayMapSwitch.ReadSlot(line, mapSwitch) != activeSlot)
                throw new InvalidDataException($"The ECU's active slot is no longer Slot {activeSlot}. Reconnect, then try again. Nothing was written.");
            var writer = new CalibrationWriter(line);
            Report("Reading the ECU's calibration for the backup", 0);
            var backup = ReadWithProgress(line);
            CalibrationWriter.CheckImage(backup);
            SaveBackup(backup);
            if (mapSwitch is not null)
            {
                var markerOffset = OverlayMapSwitch.CalibrationMarkerAddress - CalibrationWriter.Start;
                if (!backup.AsSpan(markerOffset, 8).SequenceEqual(mapSwitch.Marker()))
                    throw new InvalidDataException("The ECU's calibration does not carry the expected map-switch marker. Nothing was written.");
            }
            var sums = CalibrationChecksums.Read(line.Read);
            if (!sums.Verify(backup))
                throw new InvalidDataException("This ECU's calibration does not match its own checksums as this app computes them. Nothing was written.");
            var image = (byte[])backup.Clone();
            foreach (var map in edited)
            {
                var own = map.Address & 0x7FFFF;
                foreach (var (address, offset, count) in mapSwitch?.Slots.Runs(map, activeSlot) ?? [(own, 0, map.Bytes)])
                {
                    var at = address - CalibrationWriter.Start;
                    if (!image.AsSpan(at, count).SequenceEqual(flash[map.Index].AsSpan(offset, count)))
                        throw new InvalidDataException($"{TitleOf(map)} in the ECU is not what it was at the connect. Reconnect, then try again. Nothing was written.");
                    page.AsSpan(own + offset, count).CopyTo(image.AsSpan(at));
                }
            }
            sums.Fix(image);
            CalibrationWriter.CheckImage(image);
            Write(writer, image);
            var slotNote = mapSwitch is not null ? $" (Slot {activeSlot})" : string.Empty;
            return $"{edited.Length} map{(edited.Length == 1 ? string.Empty : "s")} written into the calibration{slotNote}.";
        });
    }

    /// <summary>Writes the image of the write that did not finish, again.</summary>
    public Task WriteAgainAsync()
    {
        if (State == PermanentWriteState.Working) return Refuse("A write is running.");
        if (Pending is not { } path) return Refuse("No write is waiting.");
        var image = File.ReadAllBytes(path);
        return RunAsync(line =>
        {
            CheckSlots(line, image, "The write that did not finish");
            Write(new CalibrationWriter(line), image);
            return "The calibration was written again.";
        });
    }

    /// <summary>Writes the newest backup back.</summary>
    public Task RestoreAsync()
    {
        if (State == PermanentWriteState.Working) return Refuse("A write is running.");
        if (LatestBackup is not { } path) return Refuse("No backup on this unit yet.");
        var image = File.ReadAllBytes(path);
        return RunAsync(line =>
        {
            CheckSlots(line, image, $"The backup of {BackupTime(path)}");
            Write(new CalibrationWriter(line), image);
            return $"The backup of {BackupTime(path)} was written back.";
        });
    }

    /// <summary>
    /// Stops before anything is written when the ECU's three-slot firmware would not find its slots in
    /// <paramref name="image"/>. The ECU answers this read while it waits in its boot block too. A firmware without slots
    /// takes any calibration.
    /// </summary>
    private static void CheckSlots(IDs2Line line, byte[] image, string what)
    {
        var marker = line.Read(OverlayMapSwitch.ProgramMarkerAddress, 8);
        if (!OverlayMapSwitch.HasSignature(marker)) return;
        if (!image.AsSpan(OverlayMapSwitch.CalibrationMarkerAddress - CalibrationWriter.Start, marker.Length).SequenceEqual(marker))
            throw new InvalidDataException($"{what} was made under another firmware: the one in the ECU would not find slots 2 and 3 in it. Nothing was written.");
    }

    /// <summary>"14 Nov 2026, 18:42" from a backup's name.</summary>
    public static string BackupTime(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return DateTime.TryParseExact(name.Length >= 27 ? name.Substring(12, 15) : string.Empty, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var at) ? at.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture) : name;
    }

    // ---- recovery: a whole image written back ----

    /// <summary>Where the recovery images are kept: whole 512 KiB images checked when they were added.</summary>
    public string RecoveryFolder => Path.Combine(_folder, "recovery");

    private string PendingFullPath => Path.Combine(_folder, "pending-full.txt");

    /// <summary>The recovery images on the unit, newest first.</summary>
    public IReadOnlyList<RecoveryImage> RecoveryImages => Directory.Exists(RecoveryFolder)
        ? Directory.GetFiles(RecoveryFolder, "*.bin").Select(RecoveryImage.Of).OrderByDescending(image => image.Added).ToArray()
        : [];

    /// <summary>The image of a full write that did not finish, kept until one does; null when none is waiting.</summary>
    public RecoveryImage? PendingFull => File.Exists(PendingFullPath) && File.ReadAllText(PendingFullPath).Trim() is { Length: > 0 } path && File.Exists(path)
        ? RecoveryImage.Of(path) : null;

    /// <summary>
    /// Adds a whole image (a full read made with MS4x Flasher, or the bin last flashed): checked first, as a full write
    /// checks it (size, tags, the five checksums), and kept with its SHA-256. Returns the problem in words, or null.
    /// </summary>
    public string? AddRecoveryImage(Stream source, string name)
    {
        try
        {
            using var copy = new MemoryStream();
            source.CopyTo(copy);
            var bytes = copy.ToArray();
            FullFlashWriter.CheckImage(bytes);
            Directory.CreateDirectory(RecoveryFolder);
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (RecoveryImages.FirstOrDefault(image => image.Sha256 == hash) is { } known)
                return $"This image is already here, as {known.Name}.";
            var safe = string.Concat(Path.GetFileNameWithoutExtension(name).Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_'));
            var path = Path.Combine(RecoveryFolder, $"{(safe.Length == 0 ? "image" : safe)}-{hash[..8]}.bin");
            File.WriteAllBytes(path, bytes);
            File.WriteAllText(path + ".sha256", $"{hash}  {Path.GetFileName(path)}" + Environment.NewLine);
            StatusText = $"{Path.GetFileName(path)} added: whole, its tags and its five checksums verify.";
            Raise();
            return null;
        }
        catch (ArgumentException error)
        {
            return $"Not added: {error.Message}";
        }
        catch (IOException error)
        {
            return $"Not added: {error.Message}";
        }
    }

    /// <summary>Deletes a recovery image (not the one a cut write waits for).</summary>
    public string? DeleteRecoveryImage(RecoveryImage image)
    {
        if (PendingFull?.Path == image.Path) return "A full write of this image did not finish: it stays until one does.";
        File.Delete(image.Path);
        if (File.Exists(image.Path + ".sha256")) File.Delete(image.Path + ".sha256");
        Raise();
        return null;
    }

    /// <summary>Why a full write cannot start now, or null. With the program running, the engine and the battery are checked as for any write.</summary>
    public string? WhyNotFullWrite
    {
        get
        {
            if (State == PermanentWriteState.Working) return "A write is running.";
            if (_host.Connected)
            {
                if (_host.EngineSpeed is not 0) return "Not yet: stop the engine (key on, engine off).";
                if (_host.Battery is not { } volts || volts < LowestBattery) return $"Not yet: the battery must read {LowestBattery.ToString("0.0", CultureInfo.InvariantCulture)} V or more.";
            }
            return null;
        }
    }

    /// <summary>Writes <paramref name="image"/> whole: the program, then the calibration, both read back.</summary>
    public Task FullWriteAsync(RecoveryImage image)
    {
        if (WhyNotFullWrite is { } why) return Refuse(why);
        var bytes = File.ReadAllBytes(image.Path);
        return RunAsync(line =>
        {
            var waitingBefore = PendingFull is not null;
            File.WriteAllText(PendingFullPath, image.Path);
            try
            {
                new FullFlashWriter(line).Write(bytes, new Relay(p =>
                {
                    var program = p.Area == "program";
                    var (text, from, to) = p.Stage switch
                    {
                        CalibrationWriteStage.Unlocking => ("Unlocking the ECU and comparing its boot area with the image", 0.0, 0.03),
                        CalibrationWriteStage.Checking => ($"Checking the {p.Area}", program ? 0.03 : 0.72, program ? 0.04 : 0.73),
                        CalibrationWriteStage.Erasing => ($"Erasing the {p.Area}", program ? 0.04 : 0.73, program ? 0.06 : 0.74),
                        CalibrationWriteStage.Writing => ($"Writing the {p.Area}, block {p.Done} of {p.Total}", program ? 0.06 : 0.74, program ? 0.70 : 0.85),
                        CalibrationWriteStage.Finalizing => ($"Finishing the {p.Area}: the ECU checks what it holds", program ? 0.70 : 0.85, program ? 0.72 : 0.87),
                        CalibrationWriteStage.Verifying => ($"Reading the {p.Area} back", 0.87, 1.0),
                        _ => ("Done", 1.0, 1.0),
                    };
                    Report(text, from + (to - from) * (p.Total > 0 ? (double)p.Done / p.Total : 0));
                }));
            }
            catch (CalibrationWriteException error) when (!error.FlashChanged && !waitingBefore)
            {
                File.Delete(PendingFullPath);
                throw;
            }
            File.Delete(PendingFullPath);
            File.Delete(PendingPath);                    // the ECU holds a whole calibration again
            return $"{image.Name} was written whole.";
        });
    }

    // ---- internals ----

    private async Task RunAsync(Func<IDs2Line, string> job)
    {
        State = PermanentWriteState.Working;
        EcuWaiting = false;
        Progress = 0;
        Took = null;
        StatusText = "Starting…";
        Raise();
        var clock = Stopwatch.StartNew();
        try
        {
            var done = await _host.RunExclusiveAsync(job, Busy, After);
            Took = clock.Elapsed;
            State = PermanentWriteState.Done;
            Progress = 1;
            StatusText = $"{done} Turn the key off, wait 10 seconds, then on again, and connect.";
        }
        catch (CalibrationWriteException error)
        {
            Took = clock.Elapsed;
            State = PermanentWriteState.Failed;
            EcuWaiting = error.FlashChanged;
            StatusText = error.FlashChanged
                ? $"{error.Message} Keep the ignition on and tap Write again. If the app cannot finish it, MS4x Flasher's Partial Write of the backup can."
                : $"{error.Message} The ECU still holds its calibration as it was.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or TimeoutException)
        {
            Took = clock.Elapsed;
            State = PermanentWriteState.Failed;
            StatusText = error.Message;
        }
        Raise();
    }

    private void Write(CalibrationWriter writer, byte[] image)
    {
        var progress = new Relay(p =>
        {
            var (text, from, to) = p.Stage switch
            {
                CalibrationWriteStage.Unlocking => ("Unlocking the ECU", 0.15, 0.17),
                CalibrationWriteStage.Checking => ("Checking the calibration", 0.17, 0.18),
                CalibrationWriteStage.Erasing => ("Erasing the calibration", 0.18, 0.2),
                CalibrationWriteStage.Writing => ($"Writing, block {p.Done} of {p.Total}", 0.2, 0.85),
                CalibrationWriteStage.Finalizing => ("Finishing: the ECU checks what it holds", 0.85, 0.87),
                CalibrationWriteStage.Verifying => ("Reading the calibration back", 0.87, 1.0),
                _ => ("Done", 1.0, 1.0),
            };
            Report(text, from + (to - from) * (p.Total > 0 ? (double)p.Done / p.Total : 0));
        });
        // The image is kept on the unit until the ECU holds it: Write again needs it, after a restart of the app too. A
        // write that stops before the erase leaves the ECU as it was, so the image goes, unless the ECU was already
        // waiting for an earlier one.
        var waitingBefore = File.Exists(PendingPath);
        File.WriteAllBytes(PendingPath, image);
        try
        {
            writer.Write(image, progress);
        }
        catch (CalibrationWriteException error) when (!error.FlashChanged && !waitingBefore)
        {
            File.Delete(PendingPath);
            throw;
        }
        File.Delete(PendingPath);
    }

    private byte[] ReadWithProgress(IDs2Line line)
    {
        var data = new byte[CalibrationWriter.Size];
        const int chunk = 0x800;
        for (var at = 0; at < data.Length; at += chunk)
        {
            line.Read(CalibrationWriter.Start + at, chunk).CopyTo(data, at);
            Report("Reading the ECU's calibration for the backup", 0.15 * (at + chunk) / data.Length);
        }
        return data;
    }

    private void SaveBackup(byte[] calibration)
    {
        var hash = Convert.ToHexString(SHA256.HashData(calibration)).ToLowerInvariant();
        var path = Path.Combine(BackupFolder, $"calibration-{DateTime.Now:yyyyMMdd-HHmmss}-{hash[..8]}.bin");
        File.WriteAllBytes(path, calibration);
        File.WriteAllText(path + ".sha256", $"{hash}  {Path.GetFileName(path)}\n");
    }

    private void Report(string text, double progress) => _post(() =>
    {
        StatusText = text;
        Progress = Math.Clamp(progress, 0, 1);
        Raise();
    });

    private Task Refuse(string why)
    {
        StatusText = why;
        Raise();
        return Task.CompletedTask;
    }

    private IEnumerable<OverlayMap> Edited()
    {
        var page = _fun.Page!.Image.Bytes.ToArray();
        var flash = _fun.Flash!;
        return _fun.Maps.Where(map => !map.Reserved && map.Index < flash.Count && flash[map.Index].Length == map.Bytes
            && !page.AsSpan(map.Address & 0x7FFFF, map.Bytes).SequenceEqual(flash[map.Index])).ToArray();
    }

    private static bool InCalibration(OverlayMap map) =>
        (map.Address & 0x7FFFF) >= CalibrationWriter.Start && (map.Address & 0x7FFFF) + map.Bytes <= CalibrationWriter.TagAddress;

    private string TitleOf(OverlayMap map) =>
        _maps.Entries.FirstOrDefault(entry => entry.Index == map.Index)?.Title ?? map.ScalarGroup?.Title ?? map.Group;

    private static int CellsChanged(OverlayMap map, ReadOnlySpan<byte> page, byte[] flash)
    {
        var size = map.ElementBits / 8;
        var cells = 0;
        for (var i = 0; i < map.Bytes; i += size)
            if (!page.Slice((map.Address & 0x7FFFF) + i, size).SequenceEqual(flash.AsSpan(i, size))) cells++;
        return cells;
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    private sealed class Relay(Action<CalibrationWriteProgress> report) : IProgress<CalibrationWriteProgress>
    {
        public void Report(CalibrationWriteProgress value) => report(value);
    }
}

/// <summary>The car link as a write's host.</summary>
public sealed class CarLinkWriteHost(CarLink link, FunController fun) : IWriteHost
{
    public bool Connected => link.State == LinkState.Connected;

    public double? EngineSpeed => Value("N");

    public double? Battery => Value("VB");

    public bool CableSteady => link.LastDrop is null && fun.Restarts == 0;

    public Task<T> RunExclusiveAsync<T>(Func<IDs2Line, T> work, string busy, string afterwards) => link.RunExclusiveAsync(work, busy, afterwards);

    private double? Value(string id) => link.State == LinkState.Connected
        ? link.LastSample?.Values.FirstOrDefault(value => value.Definition.Id == id)?.Value
        : null;
}

/// <summary>A whole image kept on the unit for a recovery full write.</summary>
public sealed record RecoveryImage(string Path, string Name, string Sha256, DateTime Added)
{
    public static RecoveryImage Of(string path)
    {
        var hashFile = path + ".sha256";
        var hash = File.Exists(hashFile) ? File.ReadAllText(hashFile).Split(' ')[0].Trim()
            : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        return new RecoveryImage(path, System.IO.Path.GetFileName(path), hash, File.GetLastWriteTime(path));
    }
}
