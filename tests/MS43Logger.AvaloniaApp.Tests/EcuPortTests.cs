using MS43Logger.Core;

namespace MS43Logger.AvaloniaApp.Tests;

public sealed class EcuPortTests
{
    [Fact]
    public void WrittenKeepsItsSnapshotWhilePollingContinues()
    {
        var definition = BundledDefinitions.Load("ms43x");
        using var port = new EcuPort(definition) { Silent = true };
        var first = definition.GetDisconnectExchange().Request.Bytes;
        var next = definition.GetMonitorExchange().Request.Bytes;
        port.Write(first, 0, first.Length);
        var recorded = port.Written;

        port.Write(next, 0, next.Length);

        Assert.Equal(first, Assert.Single(recorded));
        Assert.Equal(new[] { first, next }, port.Written);
    }
}
