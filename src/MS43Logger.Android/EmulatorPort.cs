#if EMULATOR
using System.IO.Ports;
using System.Net.Sockets;
using MS43Logger.Core;

[assembly: Android.App.UsesPermission(Android.Manifest.Permission.Internet)]

namespace MS43Logger.Android;

/// <summary>
/// Emulator builds only (android-x64): the serial line as a TCP socket to the PC's simulated ECU
/// (tests/MS43Logger.FakeEcu on 127.0.0.1:4343, which the emulator reaches as 10.0.2.2), so the screens can be checked
/// with moving values. The car's arm64 build has neither this class nor the network permission.
/// </summary>
internal sealed class EmulatorPort : ISerialPortAdapter
{
    private TcpClient? _client;
    private NetworkStream? _stream;

    public static bool Reachable()
    {
        try
        {
            using var probe = new TcpClient();
            return probe.ConnectAsync("10.0.2.2", 4343).Wait(2000) && probe.Connected;
        }
        catch (Exception error)
        {
            global::Android.Util.Log.Warn("ms43", error.ToString());
            return false;
        }
    }

    public string PortName => "simulated ECU";
    public bool IsOpen => _client?.Connected == true;
    public int BaudRate { get; set; }
    public Parity Parity { get; set; }
    public int DataBits { get; set; }
    public StopBits StopBits { get; set; }
    public int ReadTimeout { get; set; } = 50;
    public int WriteTimeout { get; set; } = 500;

    public void Open()
    {
        if (IsOpen) return;
        _client = new TcpClient { NoDelay = true };
        _client.Connect("10.0.2.2", 4343);
        _stream = _client.GetStream();
    }

    public void Close()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
    }

    public void DiscardInBuffer()
    {
        var buffer = new byte[256];
        while (_stream is { DataAvailable: true } stream) _ = stream.Read(buffer, 0, buffer.Length);
    }

    public void DiscardOutBuffer()
    {
    }

    public int ReadByte()
    {
        var stream = _stream ?? throw new IOException("The simulated ECU is not connected.");
        stream.ReadTimeout = Math.Max(1, ReadTimeout);
        try
        {
            var value = stream.ReadByte();
            return value >= 0 ? value : throw new IOException("The simulated ECU closed the line.");
        }
        catch (IOException error) when (error.InnerException is SocketException { SocketErrorCode: SocketError.TimedOut or SocketError.WouldBlock })
        {
            throw new TimeoutException();
        }
    }

    public void Write(byte[] buffer, int offset, int count) =>
        (_stream ?? throw new IOException("The simulated ECU is not connected.")).Write(buffer, offset, count);

    public void Dispose() => Close();
}
#endif
