using MS43Logger.AvaloniaApp.Tests;
using MS43Logger.Core;
using MS43Logger.Mobile;

namespace MS43Logger.Mobile.Tests;

/// <summary>The link on a simulated ECU port: connect, poll, log, and the reconnect after a silence (a key-off, a sleep).</summary>
public sealed class CarLinkTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ms43-mobile-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private static async Task Until(Func<bool> condition, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task ConnectsPollsAndLogs()
    {
        var port = new EcuPort(BundledDefinitions.Load(CarLink.Variant));
        using var link = new CarLink(() => port, action => action(), _folder);

        await link.ConnectAsync();
        await Until(() => link.LastSample is not null);

        Assert.Equal(LinkState.Connected, link.State);
        Assert.False(link.HasOverlay);
        Assert.NotNull(link.Line);
        Assert.Null(link.StartLog());
        await Until(() => link.LogRows >= 3);
        link.StopLog();
        var lines = File.ReadAllLines(link.LogPath!);
        Assert.StartsWith("timestamp_utc,sample_index,", lines[0]);
        Assert.Contains(",N,", lines[0]);
        Assert.EndsWith(",CSSTATE", lines[0]);
        Assert.True(lines.Length >= 4);
    }

    [Fact]
    public async Task NoCableSaysSo()
    {
        using var link = new CarLink(() => null, action => action(), _folder);
        await link.ConnectAsync();
        Assert.Equal(LinkState.Disconnected, link.State);
        Assert.StartsWith("No cable found", link.StatusText); Assert.True(link.IsProblem);
    }

    [Fact]
    public async Task ASilentEcuIsReconnected()
    {
        var port = new EcuPort(BundledDefinitions.Load(CarLink.Variant));
        using var link = new CarLink(() => port, action => action(), _folder);
        await link.ConnectAsync();
        await Until(() => link.LastSample is not null);

        port.Silent = true;
        await Until(() => link.State == LinkState.Reconnecting);
        Assert.Null(link.Line);
        port.Silent = false;
        await Until(() => link.State == LinkState.Connected && port.Connects >= 2, seconds: 15);

        var index = link.LastSample!.Index;
        await Until(() => link.LastSample!.Index != index);
    }

    [Fact]
    public async Task AnEcuStillAtTheFastBaudIsAskedBackFirst()
    {
        var definition = BundledDefinitions.Load(CarLink.Variant);
        var port = new EcuPort(definition) { Silent = true };
        var reset = definition.GetDisconnectExchange().Request.Bytes;
        using var link = new CarLink(() => port, action => action(), _folder);
        var connecting = link.ConnectAsync();
        await Until(() => port.Written.Any(frame => frame.SequenceEqual(reset)));
        port.Silent = false;
        await connecting;

        Assert.Equal(LinkState.Connected, link.State);
    }
}
