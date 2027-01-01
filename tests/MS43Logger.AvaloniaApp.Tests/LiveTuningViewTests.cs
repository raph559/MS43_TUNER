using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using MS43Logger.AvaloniaApp.Controls;
using MS43Logger.AvaloniaApp.Views;

namespace MS43Logger.AvaloniaApp.Tests;

public class LiveTuningViewTests
{
    private static (MainWindow Window, ShellViewModel Shell) Shown()
    {
        var (window, shell) = TestShell.Create();
        window.Show();
        window.FindControl<ToggleButton>("TabLiveTuning")!.IsChecked = true;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return (window, shell);
    }

    [AvaloniaFact]
    public void TheTab_ShowsThePage()
    {
        var (window, shell) = Shown();
        Assert.Equal(ShellViewModel.LiveTuningTab, shell.SelectedTab);
        Assert.True(window.GetVisualDescendants().OfType<LiveTuningView>().Single().IsVisible);
        Assert.False(window.GetVisualDescendants().OfType<TuneView>().Single().IsVisible);
    }

    [AvaloniaFact]
    public void AnUnverifiedCatalogueIsHiddenInsteadOfAdvertisingDefaultMaps()
    {
        var (window, _) = Shown();
        var list = Find.Named<ListBox>(window, "LiveTuningMaps");
        Assert.False(list.IsEffectivelyVisible);
        Assert.Equal("Connect to check live-map support.", Find.Named<TextBlock>(window, "LiveCatalogueText").Text);
    }

    [AvaloniaFact]
    public void RevertAll_IsVisibleInEveryState()
    {
        var (window, shell) = Shown();
        Assert.True(shell.LiveTuning.IsReadOnly);
        var revert = Find.Named<Button>(window, "LiveTuningRevert");
        Assert.True(revert.IsEffectivelyVisible);
        Assert.Equal("Revert all", revert.Content);
    }

    [AvaloniaFact]
    public void ReadOnly_ShowsTheReason_AndNoGrid()
    {
        var (window, _) = Shown();
        Assert.True(Find.Named<Control>(window, "LiveTuningReadOnly").IsEffectivelyVisible);
        Assert.Equal("Not connected.", Find.Named<TextBlock>(window, "LiveTuningReadOnlyText").Text);
        // No map to edit before the ECU's are known: the grid is not even on the screen.
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<MapGrid>(), grid => grid is { Name: "LiveTuningGrid", IsEffectivelyVisible: true });
        Assert.False(Find.Named<Button>(window, "LiveTuningSend").IsEffectivelyEnabled);
    }
}
