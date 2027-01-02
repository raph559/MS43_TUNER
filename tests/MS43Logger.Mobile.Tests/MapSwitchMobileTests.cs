using System.Buffers.Binary;
using MS43Logger.Core;
using MS43Logger.Core.Flashing;
using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tests;
using MS43Logger.Core.Tuning;
using MS43Logger.Mobile;

namespace MS43Logger.Mobile.Tests;

public sealed class MapSwitchMobileTests : IDisposable
{
    private static readonly Lazy<XdfDefinition> Xdf = new(FunController.LoadBundledXdf);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ms43-mobile-slot-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task ConnectsInSlot2_ShowsSlotScope_AndBenchSelectSwitchesCleanly()
    {
        var image = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Bench, distinctBanks: true);
        var ecu = FakeOverlayEcu.MapSwitch(image, MapSwitchMode.Bench, initialSlot: 2);
        ecu.Running = false;
        var fun = new FunController(Xdf.Value);
        var maps = new LiveMapsController(fun);

        await fun.AttachAsync(ecu);

        Assert.True(fun.IsLive, fun.ReadOnlyReason);
        Assert.True(fun.HasMapSwitch);
        Assert.Equal("firmware 0.5", fun.OverlayLabel);
        Assert.Equal(2, fun.ActiveSlot);
        Assert.Contains("Firmware 0.5 found · Slot 2", fun.LinkText, StringComparison.Ordinal);
        Assert.StartsWith("Slot 2 ·", maps.MemoryText, StringComparison.Ordinal);
        Assert.Equal("Slot 2", maps.SlotScopeText(0));
        Assert.Equal("Shared", maps.SlotScopeText(143));
        Assert.Contains("slot=2", maps.CsvTags);
        Assert.True(maps.OffersSlots);
        Assert.True(maps.CanSelectSlot);

        Assert.True(await maps.SelectSlotAsync(3), maps.Problem);
        Assert.Equal(3, maps.ActiveSlot);
        Assert.Equal(image[SlotLayout.V1.Address(OverlayCatalogue.MapsFw065[0].Address, 3)], fun.Page!.Image.Bytes[OverlayCatalogue.MapsFw04[0].Address]);
        Assert.Equal((image[SlotLayout.V1.Address(LimiterInBin.HysteresisAt, 3)] * 32).ToString(), fun.LimiterHysteresis);
    }

    [Fact]
    public async Task IdenticalSlot1AndSlot2_KeepEditsIsolated_AndReArmWatchOnSwitch()
    {
        var image = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Live, distinctBanks: false);
        var ecu = FakeOverlayEcu.MapSwitch(image, MapSwitchMode.Live, initialSlot: 1);
        var store = new LiveEditStore(Path.Combine(_folder, "live-edits.json"));
        var fun = new FunController(Xdf.Value, store: store);
        var maps = new LiveMapsController(fun);
        var watch = new RecordingWatch();
        var cursor = new LiveMapCursor(maps, BundledDefinitions.Load(CarLink.Variant)) { Watch = () => watch };

        await fun.AttachAsync(ecu);
        await maps.SelectAsync(0);
        cursor.IsVisible = true;
        cursor.Tick();
        Assert.Single(watch.Calls);

        var orig = maps.FlashRaw![0, 0];
        Assert.True(maps.Step(new CellRange(0, 0, 0, 0), 2));
        Assert.Equal(orig + 2, maps.Values!.Raw[0, 0]);

        // Car switches to Slot 2: page reloads from Slot 2 flash (clean), watch re-arms on next tick!
        Assert.True(ecu.SwitchSlotOnCar(2));
        await fun.TickAsync();
        Assert.Equal(2, fun.ActiveSlot);
        Assert.Equal(orig, maps.Values!.Raw[0, 0]);

        cursor.Tick();
        Assert.Equal(2, watch.Calls.Count);
        Assert.Equal(watch.Calls[0], watch.Calls[1]);

        // Edit Slot 2 (+5), switch back to Slot 1: Slot 1's +2 edit comes back untouched.
        Assert.True(maps.Step(new CellRange(0, 0, 0, 0), 5));
        Assert.True(ecu.SwitchSlotOnCar(1));
        await fun.TickAsync();
        Assert.Equal(1, fun.ActiveSlot);
        Assert.Equal(orig + 2, maps.Values!.Raw[0, 0]);
    }

    [Fact]
    public async Task PermanentWrite_InSlot2_WritesSlot2Bank_AndAbortsIfSlotChanged()
    {
        var image = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Live, distinctBanks: true);
        PrepareChecksumsAndTags(image);
        var ecu = FakeOverlayEcu.MapSwitch(image, MapSwitchMode.Live, initialSlot: 2);
        var fun = new FunController(Xdf.Value);
        var maps = new LiveMapsController(fun);
        await fun.AttachAsync(ecu);
        await maps.SelectAsync(0);

        // Edit ign98_pl (switched table, row 0) and LC activation (switched byte 0 of group 124) + LC vs_max (shared byte 1 of group 124).
        var slot1TableBefore = image[OverlayCatalogue.MapsFw04[0].Address];
        var slot2TableBefore = image[SlotLayout.V1.Address(OverlayCatalogue.MapsFw065[0].Address, 2)];
        Assert.True(maps.Step(new CellRange(0, 0, 0, 0), 3));
        var lcFields = fun.FieldsOf(FunFeatures.LaunchControl);
        Assert.True(lcFields[0].Choose(1)); // switched byte (offset 0) -> 0x71410
        Assert.True(lcFields[1].Apply("10")); // shared byte (offset 1) -> 0x7132D

        // Case 1: ECU switches to Slot 3 right before WriteEditsAsync -> aborts cleanly before touching flash!
        var changedEcu = new FakeFlashEcu((byte[])image.Clone(), activeSlot: 3, MapSwitchMode.Live);
        var host1 = new FakeWriteHost(changedEcu);
        var writer1 = new PermanentWriteController(fun, maps, host1, Path.Combine(_folder, "w1"), a => a());
        await writer1.WriteEditsAsync();
        Assert.Equal(PermanentWriteState.Failed, writer1.State);
        Assert.Contains("no longer Slot 2", writer1.StatusText, StringComparison.Ordinal);
        Assert.False(changedEcu.Erased);

        // Case 2: ECU stays in Slot 2 -> writes to Slot 2 bank (0x71480 & 0x71410) and shared byte (0x7132D), leaving Slot 1 table untouched!
        var flashEcu = new FakeFlashEcu((byte[])image.Clone(), activeSlot: 2, MapSwitchMode.Live);
        var host2 = new FakeWriteHost(flashEcu);
        var writer2 = new PermanentWriteController(fun, maps, host2, Path.Combine(_folder, "w2"), a => a());
        await writer2.WriteEditsAsync();

        Assert.Equal(PermanentWriteState.Done, writer2.State);
        Assert.Contains("Slot 2", writer2.StatusText, StringComparison.Ordinal);
        Assert.NotNull(flashEcu.WrittenCalibration);
        var cal = flashEcu.WrittenCalibration!;
        Assert.Equal(slot1TableBefore, cal[OverlayCatalogue.MapsFw04[0].Address - CalibrationWriter.Start]);
        Assert.Equal((byte)(slot2TableBefore + 3), cal[SlotLayout.V1.Address(OverlayCatalogue.MapsFw065[0].Address, 2) - CalibrationWriter.Start]);
        Assert.Equal((byte)1, cal[SlotLayout.V1.Address(0x7132C, 2) - CalibrationWriter.Start]);
        Assert.Equal((byte)10, cal[0x7132D - CalibrationWriter.Start]);
        Assert.True(CalibrationChecksums.Read((a, n) => flashEcu.Read(a, n)).Verify(cal));
    }

    /// <summary>Firmware 0.7: what a slot has of its own since then goes into that slot, and slot 1 keeps every byte.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task PermanentWrite_OnFirmware07_PutsThePedalPopsAndLaunchSettingsIntoTheActiveSlotOnly(int slot)
    {
        var image = FakeOverlayEcu.MapSwitchImage(slots: SlotLayout.V2);
        PrepareChecksumsAndTags(image);
        var fun = new FunController(Xdf.Value);
        var maps = new LiveMapsController(fun);
        await fun.AttachAsync(FakeOverlayEcu.MapSwitchFw07(image, initialSlot: slot));
        Assert.True(fun.IsLive, fun.ReadOnlyReason);
        foreach (var feature in FunFeatures.Order) Assert.Equal($"Slot {slot}", fun.SlotScopeOf(feature));
        Assert.Equal(($"Slot {slot}", "Shared"), (maps.SlotScopeText(189), maps.SlotScopeText(3)));

        foreach (var table in new[] { 136, 137, 189, 190 })
        {
            await maps.SelectAsync(table);
            Assert.True(maps.Step(new CellRange(0, 0, 0, 0), 5));
        }
        Assert.True(fun.FieldsOf(FunFeatures.Pops)[1].Apply("3.3"));
        Assert.True(fun.FieldsOf(FunFeatures.LaunchControl)[1].Apply("17"));                 // shared by the slots until 0.6.5
        Assert.True(fun.FieldsOf(FunFeatures.LaunchControl).Single(field => field.Label == "Armed by").Choose(1));
        Assert.True(fun.FieldsOf(FunFeatures.Blip)[2].Apply("77"));

        var ecu = new FakeFlashEcu((byte[])image.Clone(), slot, MapSwitchMode.Live, SlotLayout.V2);
        var writer = new PermanentWriteController(fun, maps, new FakeWriteHost(ecu), Path.Combine(_folder, $"w07-{slot}"), a => a());
        await writer.WriteEditsAsync();
        Assert.True(writer.State == PermanentWriteState.Done, writer.StatusText);
        var calibration = ecu.WrittenCalibration!;
        var changed = Enumerable.Range(0, calibration.Length).Select(i => i + CalibrationWriter.Start).Where(at => calibration[at - CalibrationWriter.Start] != image[at]).ToArray();
        int Own(int address) => SlotLayout.V2.Address(address, slot);
        var expected = new[] { Own(0x7E4DC), Own(0x7E5FC), Own(0x7E8D4), Own(0x7BA6E), Own(0x71351), Own(0x7132D), Own(0x71358), Own(0x71362) };
        Assert.All(expected, at => Assert.InRange(at, 0x71410, 0x7292F));
        Assert.Subset(expected.Concat([0x72FFC, 0x72FFD, 0x72FFE, 0x72FFF, 0x73FE0, 0x73FE1]).ToHashSet(), changed.ToHashSet());
        Assert.Subset(changed.ToHashSet(), expected.ToHashSet());
        Assert.Equal((33, 17, 1, 77), (calibration[Own(0x71351) - CalibrationWriter.Start], calibration[Own(0x7132D) - CalibrationWriter.Start],
            calibration[Own(0x71358) - CalibrationWriter.Start], calibration[Own(0x71362) - CalibrationWriter.Start]));
    }

    /// <summary>A backup, or the image of a write that did not finish, only goes back under the firmware whose slots it has.</summary>
    [Theory]
    [InlineData(1, MapSwitchMode.Live, false)]      // made under firmware 0.5 to 0.6.5
    [InlineData(2, MapSwitchMode.Pedal, false)]     // the same version, built for the pedals
    [InlineData(0, MapSwitchMode.Live, false)]      // an MS43X001 without slots
    [InlineData(2, MapSwitchMode.Live, true)]
    public async Task ACalibrationOfAnotherFirmware_IsNotWrittenBack(int layout, MapSwitchMode mode, bool written)
    {
        var image = FakeOverlayEcu.MapSwitchImage(slots: SlotLayout.V2);
        PrepareChecksumsAndTags(image);
        var saved = image.AsSpan(CalibrationWriter.Start, CalibrationWriter.Size).ToArray();
        var marker = SlotLayout.For((byte)layout) is { } slots ? OverlayMapSwitch.Marker(slots, mode) : Enumerable.Repeat((byte)0xFF, 8).ToArray();
        marker.CopyTo(saved, OverlayMapSwitch.CalibrationMarkerAddress - CalibrationWriter.Start);
        var folder = Path.Combine(_folder, $"restore-{layout}-{mode}");
        var fun = new FunController(Xdf.Value);
        foreach (var again in new[] { false, true })
        {
            var ecu = new FakeFlashEcu((byte[])image.Clone(), 1, MapSwitchMode.Live, SlotLayout.V2);
            var writer = new PermanentWriteController(fun, new LiveMapsController(fun), new FakeWriteHost(ecu), folder, a => a());
            File.WriteAllBytes(again ? Path.Combine(folder, "pending-calibration.bin")
                : Path.Combine(writer.BackupFolder, "calibration-20261114-184200-0123abcd.bin"), saved);
            await (again ? writer.WriteAgainAsync() : writer.RestoreAsync());
            Assert.Equal(written ? PermanentWriteState.Done : PermanentWriteState.Failed, writer.State);
            Assert.Equal(written, ecu.Erased);
            if (!written)
                Assert.Equal((again ? "The write that did not finish" : "The backup of 14 Nov 2026, 18:42")
                    + " was made under another firmware: the one in the ECU would not find slots 2 and 3 in it. Nothing was written.", writer.StatusText);
        }

        // A program without slots takes it as before.
        var plain = (byte[])image.Clone();
        Array.Fill(plain, (byte)0xFF, OverlayMapSwitch.ProgramMarkerFileOffset, 8);
        var single = new FakeFlashEcu(plain, 1, MapSwitchMode.Live, withSlots: false);
        var restore = new PermanentWriteController(fun, new LiveMapsController(fun), new FakeWriteHost(single), folder, a => a());
        await restore.RestoreAsync();
        Assert.True(restore.State == PermanentWriteState.Done, restore.StatusText);
    }

    [Fact]
    public async Task AWholeWriteEndsTheCalibrationWriteThatWasWaiting()
    {
        var image = FakeOverlayEcu.MapSwitchImage(slots: SlotLayout.V2);
        PrepareChecksumsAndTags(image);
        PrepareProgram(image);
        var fun = new FunController(Xdf.Value);
        var folder = Path.Combine(_folder, "whole");
        var ecu = new FakeFlashEcu((byte[])image.Clone(), 1, MapSwitchMode.Live, SlotLayout.V2);
        var writer = new PermanentWriteController(fun, new LiveMapsController(fun), new FakeWriteHost(ecu), folder, a => a());
        File.WriteAllBytes(Path.Combine(folder, "pending-calibration.bin"), new byte[CalibrationWriter.Size]);
        Assert.NotNull(writer.Pending);
        Assert.Null(writer.AddRecoveryImage(new MemoryStream(image), "whole.bin"));
        await writer.FullWriteAsync(Assert.Single(writer.RecoveryImages));
        Assert.True(writer.State == PermanentWriteState.Done, writer.StatusText);
        Assert.Equal(image, ecu.Flash);
        Assert.Null(writer.Pending);
        Assert.Null(writer.PendingFull);
    }

    [Fact]
    public async Task Firmware06MapSwitch_Exposes15NewMapsAndTracksSlotScopeFor183And185()
    {
        var image = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Live, distinctBanks: true);
        var ecu = FakeOverlayEcu.MapSwitchFw06(image, MapSwitchMode.Live, initialSlot: 2);
        var fun = new FunController(Xdf.Value);
        var maps = new LiveMapsController(fun);

        await fun.AttachAsync(ecu);

        Assert.True(fun.IsLive, fun.ReadOnlyReason);
        Assert.True(fun.HasMapSwitch);
        Assert.Equal("firmware 0.6", fun.OverlayLabel);
        Assert.Equal(2, fun.ActiveSlot);
        Assert.Contains("Firmware 0.6 found · Slot 2", fun.LinkText, StringComparison.Ordinal);
        Assert.Equal("Slot 2", maps.SlotScopeText(183));
        Assert.Equal("Slot 2", maps.SlotScopeText(185));
        Assert.Equal("Shared", maps.SlotScopeText(188));
        Assert.Equal("Shared", maps.SlotScopeText(189));
        Assert.Equal("Shared", maps.SlotScopeText(197));
    }

    /// <summary>Firmware 0.6.1: the four full-load VANOS curves are listed with the other VANOS maps, edited and sent like them.</summary>
    [Fact]
    public async Task Firmware061_ListsAndSendsTheFullLoadVanosCurves()
    {
        var image = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Live, distinctBanks: true);
        for (var i = 0; i < 16; i++) image[0x7635C + i] = (byte)(140 + i);
        var ecu = FakeOverlayEcu.MapSwitchFw061(image, MapSwitchMode.Live, initialSlot: 2);
        var fun = new FunController(Xdf.Value);
        var maps = new LiveMapsController(fun);

        await fun.AttachAsync(ecu);

        Assert.True(fun.IsLive, fun.ReadOnlyReason);
        Assert.Equal("firmware 0.6.1", fun.OverlayLabel);
        Assert.Contains("Firmware 0.6.1 found · Slot 2", fun.LinkText, StringComparison.Ordinal);
        string[] names = ["ip_cam_sp_ron98_in_fl__n", "ip_cam_sp_ron98_ex_fl__n", "ip_cam_sp_e85_in_fl__n", "ip_cam_sp_e85_ex_fl__n"];
        Assert.Equal(names, maps.Entries.Where(entry => entry.Index >= 198).Select(entry => entry.Title));
        foreach (var entry in maps.Entries.Where(entry => entry.Index >= 198))
        {
            Assert.Equal(("VANOS", "Vanos", 16, 1), (entry.Group, entry.Category, entry.Rows, entry.Cols));
            Assert.Equal("Shared", maps.SlotScopeText(entry.Index));
        }

        await maps.SelectAsync(198);
        Assert.Equal(112.5, maps.Values!.Physical[0, 0], 6);          // raw 140: 0.375 x 140 + 60 °CRK
        Assert.True(maps.Step(new CellRange(15, 0, 15, 0), -4));
        Assert.True(await maps.SendAsync(), maps.Problem);
        Assert.True(maps.IsOn(198));
        Assert.Equal(151, ecu.Copies[fun.Status!.Tables[198].Offset + 15]);
        Assert.True(await maps.RevertAllAsync(), maps.Problem);
        Assert.False(maps.IsOn(198));
    }

    private static void PrepareChecksumsAndTags(byte[] image)
    {
        // Calibration end tag (0x7FFF0..0x7FFFF).
        image[0x7FFF0] = 0x42; image[0x7FFF1] = 0x24; image[0x7FFF2] = 0x48; image[0x7FFF3] = 0x90;
        Array.Fill(image, (byte)0xFF, 0x7FFF4, 12);

        // Program checksum descriptors: 1 sum range [0x70000..0x72FFC], 1 CRC range [0x70000..0x72FFF], CRC seed at 0x6ED60.
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x6FDB8), 0x12345678u);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x6FDCE), 0x070000u);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x6FDD2), 0x072FFCu);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x6ED5A), 0x06ED60u);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x6ED60), 0xBEEF);
        // CRC descriptor in calibration at 0x73FE0: [crc:u16][count:u16][from:u32][to:u32].
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x73FE2), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x73FE4), 0x070000u);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x73FE8), 0x072FFFu);

        var sums = CalibrationChecksums.Read((addr, count) => image.AsSpan(addr, count).ToArray());
        sums.Fix(image.AsSpan(CalibrationWriter.Start, CalibrationWriter.Size));
    }

    /// <summary>The program's tag, sum and CRCs over the shortest ranges that verify, for a full write of the image.</summary>
    private static void PrepareProgram(byte[] image)
    {
        image[0x6FFF0] = 0x90; image[0x6FFF1] = 0x48; image[0x6FFF2] = 0x24; image[0x6FFF3] = 0x42;
        Array.Fill(image, (byte)0xFF, 0x6FFF4, 12);
        // The sum of two empty ranges is its seed, and a CRC of no range is its seed as well.
        foreach (var at in new[] { 0x6FDAE, 0x6FDB2 }) BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(at), 0x23456789u);
        image.AsSpan(0x6FDBE, 16).Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x6ED42), 0x06ED64u);
        foreach (var at in new[] { 0x6ED64, 0x6FDE0 }) BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(at), 0xCAFE);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x6FDE2), 0);
        // One boot byte equal to the CRC's seed gives 0.
        image[0x3000] = 0xAB;
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x3FE6), 0x00AB);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x3C24), 0);
        foreach (var at in new[] { 0x3C28, 0x3C2C }) BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(at), 0x3000u);
        Assert.Empty(FlashChecksums.Failing(image));
    }

    private sealed class RecordingWatch : IWatchTarget
    {
        public List<uint?> Calls { get; } = [];
        public uint? Watched { get; private set; }
        public void SetWatch(uint? address) { Calls.Add(address); Watched = address; }
    }

    private sealed class FakeWriteHost(IDs2Line line) : IWriteHost
    {
        public bool Connected => true;
        public double? EngineSpeed => 0;
        public double? Battery => 12.6;
        public bool CableSteady => true;
        public Task<T> RunExclusiveAsync<T>(Func<IDs2Line, T> work, string busy, string afterwards) => Task.FromResult(work(line));
    }

    private sealed class FakeFlashEcu(byte[] image, int activeSlot, MapSwitchMode mode, SlotLayout? slots = null, bool withSlots = true) : IDs2Line
    {
        public byte[] Flash { get; } = (byte[])image.Clone();
        public bool Erased { get; private set; }
        public byte[]? WrittenCalibration { get; private set; }
        public long MonotonicMilliseconds => 0;
        public void WaitMilliseconds(int milliseconds) { }

        public byte[] Read(int address, int count)
        {
            if (address == OverlayMapSwitch.SlotAddress && count == 2)
            {
                var s = new byte[2];
                BinaryPrimitives.WriteUInt16LittleEndian(s, OverlayMapSwitch.EncodeSlot(activeSlot));
                return s;
            }
            if (withSlots && address >= OverlayMapSwitch.ProgramMarkerAddress && address < OverlayMapSwitch.ProgramMarkerAddress + 8)
                return OverlayMapSwitch.Marker(slots ?? SlotLayout.V1, mode).AsSpan(address - OverlayMapSwitch.ProgramMarkerAddress, count).ToArray();
            return Flash.AsSpan(address & 0x7FFFF, count).ToArray();
        }

        public byte[] Request(IReadOnlyList<byte> request, int listenMilliseconds = 400)
        {
            var p = request.ToArray();
            if (p is [0x90, 0x42, 0x4D, 0x57, 0x01]) return Frame([0xA0, 0x10, 0x20, 0x30, 0x40]);
            if (p is [0x90, ..]) return Frame([0xA0]);
            // The program at 09:0000 to 0E:FFFF, the calibration at 07:0000.
            static (int From, int Size) Area(int segment) => segment == 7 ? (0x70000, 0x10000) : (0x10000, 0x60000);
            if (p is [0x07, 0x06, var e2, var e1, var e0, 0x00])
            {
                Erased = true;
                Flash.AsSpan(Area(e2).From, Area(e2).Size).Fill(0xFF);
                return Frame([0xA0, 0x06, e2, e1, e0, 0x00, 0x01]);
            }
            if (p is [0x07, 0x02, var a2, var a1, var a0, var n, ..])
            {
                var addr = a2 << 16 | a1 << 8 | a0;
                p.AsSpan(6, n).CopyTo(Flash.AsSpan(addr & 0x7FFFF));
                return Frame([0xA0, 0x02, a2, a1, a0, n, 0x01]);
            }
            if (p is [0x07, 0x0F, var f2, var f1, var f0, 0x00])
            {
                if (Erased)
                {
                    byte[] tag = f2 == 7 ? [0x42, 0x24, 0x48, 0x90] : [0x90, 0x48, 0x24, 0x42];
                    tag.CopyTo(Flash, Area(f2).From + Area(f2).Size - 16);
                    if (f2 == 7) WrittenCalibration = Flash.AsSpan(CalibrationWriter.Start, CalibrationWriter.Size).ToArray();
                }
                return Frame([0xA0, 0x0F, f2, f1, f0, 0x00, 0x01]);
            }
            if (p is [0x06, 0x00, var r2, var r1, var r0, var rn])
                return Frame([0xA0, .. Read(r2 << 16 | r1 << 8 | r0, rn)]);
            throw new InvalidOperationException("Unexpected DS2 request: " + Convert.ToHexString(p));
        }

        private static byte[] Frame(byte[] payload) => OverlayContract.Frame(payload);
    }

    [Fact]
    public async Task Firmware065_AutoSendOnlyFollowsNewEditsOnTheSelectedBoostMap()
    {
        var image = FakeOverlayEcu.MapSwitchImage(MapSwitchMode.Live, distinctBanks: true);
        var ecu = FakeOverlayEcu.MapSwitchFw065(image, initialSlot: 2);
        var fun = new FunController(Xdf.Value);
        var maps = new LiveMapsController(fun);
        await fun.AttachAsync(ecu);
        await maps.SelectAsync(202);
        Assert.Equal(202, maps.Selected!.Index);
        Assert.Equal("Slot 2", maps.SlotScopeText(202));
        var cell = new CellRange(0, 0, 0, 0);
        Assert.False(maps.AutoSend);
        Assert.True(maps.Step(cell, 1));
        maps.AutoSend = true;
        Assert.False(maps.AutoSend); // a previous edit needs manual review
        Assert.True(maps.Undo());
        maps.AutoSend = true;
        Assert.True(maps.AutoSend);
        var before = maps.Values!.Raw[0, 0];
        Assert.True(maps.Step(cell, 1));
        Assert.True(maps.Step(cell, 2));
        Assert.False(maps.IsOn(202));
        for (var i = 0; i < 80 && !maps.IsOn(202); i++) await Task.Delay(25);
        Assert.True(maps.IsOn(202), maps.Problem);
        Assert.Equal(before + 3, BitConverter.ToUInt16(ecu.Copies, fun.Status!.Tables[202].Offset));
        Assert.False(maps.HasUnsent(202));
        Assert.True(maps.Step(cell, 1));
        await maps.SelectAsync(198);
        Assert.False(maps.AutoSend);
        await Task.Delay(LiveAutoSend.QuietPeriod + TimeSpan.FromMilliseconds(50));
        Assert.True(maps.HasUnsent(202));
        Assert.False(maps.IsOn(198));
        maps.AutoSend = true;
        Assert.True(maps.AutoSend);
        await fun.AttachAsync(null);
        Assert.False(maps.AutoSend);
    }
}
