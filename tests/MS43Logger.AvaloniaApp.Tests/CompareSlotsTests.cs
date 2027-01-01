using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MS43Logger.AvaloniaApp.Controls;
using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tests;
using MS43Logger.Core.Tuning;

namespace MS43Logger.AvaloniaApp.Tests;

/// <summary>Compare on a three-slot bin: two slots of the bin itself, a slot against another bin, and what is copied between them.</summary>
public sealed class CompareSlotsTests : IDisposable
{
    private readonly string _folder = TestShell.NewFolder();
    private readonly string _xdf = BundledXdf();

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    internal static string BundledXdf()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (Path.Combine(directory.FullName, "definitions", "Siemens_MS43_MS43X001_512K_v1.0.0.xdf") is var path && File.Exists(path)) return path;
        throw new FileNotFoundException("the bundled XDF");
    }

    internal static byte[] Bin(int seed = 0)
    {
        var bytes = FakeOverlayEcu.MapSwitchImage(seed: seed, slots: SlotLayout.V2);
        Encoding.ASCII.GetBytes("ca43X001.DAT").CopyTo(bytes, 0x70040);
        "LTOV"u8.CopyTo(bytes.AsSpan(0x4B544));
        (bytes[0x4B548], bytes[0x4B549]) = (11, 5);
        return bytes;
    }

    private async Task<(MainWindow Window, ShellViewModel Shell)> Open(byte[] bytes, string name = "three-slots.bin")
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes);
        var (window, shell) = TestShell.Create();
        window.Width = 1280;
        window.Height = 800;
        window.Show();
        await shell.Tune.OpenAsync(path, _xdf);
        shell.SelectedTab = ShellViewModel.CompareTab;
        Dispatcher.UIThread.RunJobs();
        return (window, shell);
    }

    private static void Close(MainWindow window, ShellViewModel shell)
    {
        shell.LiveTuning.Dispose();
        shell.Fun.Dispose();
        window.Close();
    }

    private static void Pick(SlotPicker picker, int slot)
    {
        var button = picker.GetVisualDescendants().OfType<ToggleButton>().ElementAt(slot - 1);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task TheSlotsOfTheOpenBinCompareByNameAndCopyOneItemOrAll()
    {
        var bytes = Bin();
        var (window, shell) = await Open(bytes);
        try
        {
            var compare = shell.Compare;
            Assert.True(compare.NeedsB && Find.Named<Button>(window, "CompareSlotsButton").IsEffectivelyVisible);
            Screens.Save(window, "compare-slots-start");
            Find.Named<Button>(window, "CompareSlotsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal((1, 2, "three-slots.bin"), (compare.SlotA, compare.SlotB, compare.FileB));
            Assert.Empty(compare.Unmapped);
            var titles = compare.Result!.Items.Select(item => item.Item.Title).ToArray();
            Assert.Contains("Pops duration", titles);
            Assert.Contains("ip_tps_sp_pvs__pvs__n", titles);
            Assert.DoesNotContain(titles, title => title.StartsWith("Slot ", StringComparison.Ordinal));
            Assert.Equal("Copy into Slot 1", Find.Named<Button>(window, "CopyFromB").Content);
            Screens.Save(window, "compare-slots");

            // One item, from slot 2 into slot 1: slot 2 keeps its own, slot 3 is not involved.
            compare.Selected = compare.Result.Items.Single(item => item.Item.Title == "Pops duration");
            Assert.False(compare.CanEditInTune);
            Assert.True(compare.CopySelectedFromB());
            var image = shell.Tune.Document!.Image;
            Assert.Equal((20, 20, 30), (image.Bytes[0x71351], image.Bytes[0x728D1], image.Bytes[0x72901]));
            Assert.Equal("Copied Pops duration from Slot 2 into Slot 1. Undo with Ctrl Z.", compare.Message);
            Assert.DoesNotContain(compare.Result!.Items, item => item.Item.Title == "Pops duration");
            shell.Tune.Undo();
            Assert.Equal(bytes, image.ToArray());

            // The group under the search, then the whole slot: each one step.
            compare.SearchText = "pops";
            Assert.False(compare.CanCopyAll);                                    // one pops setting differs: its own button does it
            compare.SearchText = string.Empty;
            var all = compare.Result!.Items.Count;
            Assert.Equal($"Copy all {all} into Slot 1", compare.CopyAllText);
            Find.Named<Button>(window, "CopyAllButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(compare.IsIdentical);
            Assert.Equal("Slot 1 and Slot 2 are identical.", Find.Named<TextBlock>(window, "IdenticalText").Text);
            Assert.Equal(SlotLayout.V2.Seen(BinImage.FromBytes(bytes), 2).ToArray(), image.ToArray());
            shell.Tune.Undo();
            Assert.Equal(bytes, image.ToArray());
        }
        finally
        {
            Close(window, shell);
        }
    }

    [AvaloniaFact]
    public async Task ASlotOfTheBinIsCopiedIntoThePlacesOfTheOther()
    {
        var bytes = Bin();
        var (window, shell) = await Open(bytes);
        try
        {
            var compare = shell.Compare;
            Assert.True(compare.CompareSlots());
            Dispatcher.UIThread.RunJobs();
            Pick(Find.Named<SlotPicker>(window, "SlotAPicker"), 3);
            Assert.Equal((3, 2), (compare.SlotA, compare.SlotB));
            // Choosing for one side what the other has swaps them, and so does the swap button: never a slot against itself.
            Pick(Find.Named<SlotPicker>(window, "SlotBPicker"), 3);
            Assert.Equal((2, 3), (compare.SlotA, compare.SlotB));
            Assert.True(await compare.SwapAsync());
            Assert.Equal((3, 2), (compare.SlotA, compare.SlotB));
            Assert.Equal(3, Find.Named<SlotPicker>(window, "SlotAPicker").Slot);

            compare.Selected = compare.Result!.Items.Single(item => item.Item.Title == "ip_iga_ron98_pl__n__maf");
            Assert.True(compare.CopySelectedFromB());
            var after = shell.Tune.Document!.Image;
            var changed = Enumerable.Range(0, BinImage.Size).Where(at => after.Bytes[at] != bytes[at]).ToArray();
            Assert.Equal([0x715C0], changed);                                    // slot 3's first ignition cell
            Assert.Equal(bytes[0x71480], after.Bytes[0x715C0]);

            // Edit in Tune opens the slot's own item, which the plain XDF does not have: the app made it.
            compare.Selected = compare.Result!.Items.First(item => item.Item.Title == "ip_tqi_pvs__n__pvs");
            Assert.True(compare.CanEditInTune);
            compare.ShowInTune();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Slot 3 - ip_tqi_pvs__n__pvs", shell.Tune.SelectedItem?.Title);
            Assert.Equal("Compare with Slot 2", shell.Tune.CompareStripText);
            Assert.NotEmpty(shell.Tune.ShownEditor!.DiffersCells);
        }
        finally
        {
            Close(window, shell);
        }
    }

    [AvaloniaFact]
    public async Task AnotherBinIsComparedSlotAgainstSlot()
    {
        var bytes = Bin();
        var other = Bin();
        other[SlotLayout.V2.Address(0x71351, 3)] = 44;
        var (window, shell) = await Open(bytes);
        try
        {
            var path = Path.Combine(_folder, "other.bin");
            File.WriteAllBytes(path, other);
            var compare = shell.Compare;
            Assert.True(compare.OpenB(path));
            Dispatcher.UIThread.RunJobs();
            Assert.False(compare.ComparesSlots);
            Assert.Equal((1, 1), (compare.SlotA, compare.SlotB));
            Assert.Equal("Copy B into A", compare.CopyText);
            compare.SlotA = 2;
            compare.SlotB = 3;
            var duration = compare.Result!.Items.Single(item => item.Item.Title == "Pops duration");
            Assert.Equal(("2.0", "4.4"), (duration.ValueA, duration.ValueB));
            compare.Selected = duration;
            Assert.True(compare.CopySelectedFromB());
            Assert.Equal((40, 44, 30), (shell.Tune.Document!.Image.Bytes[0x71351], shell.Tune.Document.Image.Bytes[0x728D1], shell.Tune.Document.Image.Bytes[0x72901]));

            // A bin without slots has none to choose, on either side.
            var plain = FakeOverlayEcu.CurrentImage();
            Encoding.ASCII.GetBytes("ca43X001.DAT").CopyTo(plain, 0x70040);
            File.WriteAllBytes(Path.Combine(_folder, "plain.bin"), plain);
            Assert.True(compare.OpenB(Path.Combine(_folder, "plain.bin")));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((true, false, 2, 1), (compare.HasSlotsA, compare.HasSlotsB, compare.SlotA, compare.SlotB));
            Assert.False(Find.Named<SlotPicker>(window, "SlotBPicker").IsEffectivelyVisible);
        }
        finally
        {
            Close(window, shell);
        }
    }
}
