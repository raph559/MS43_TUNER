using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using MS43Logger.Core;
using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tests;
using MS43Logger.Core.Tuning;
using MS43Logger.Mobile;
using MS43Logger.Mobile.Tests;

// A simulated MS43 with the V10.4 overlay, as a K-line on a TCP socket: it echoes every frame, answers the definition's
// connect, poll and disconnect, and hands every other frame to the PC tests' overlay double. The log payload is a made-up
// drive that repeats every 20 s, so the head-unit app's screens and tests can be tried on an emulator:
//   0 to  6 s  engine off, the pedal floored from 2 to 5 s (the Pedal test)
//   6 to 10 s  3rd gear at 1500 rpm, pedal released (a pull arms here)
//  10 to 15 s  floored, 1500 to 6600 rpm (the pull)
//  15 to 20 s  released, steady at 3000 rpm (67 km/h: a speed calibration captures 3rd here)
// While the app watches a map, each log reply carries a made-up watch record that follows the same drive: the row from
// the engine speed, the column from the pedal, and a count that moves only while the engine runs.
// Nothing here is car data. An optional argument is the path of a 512 KiB bin to serve as the flash in place of the
// made-up image, so the Live tuning tab shows maps and axes of a real shape; the file is only read.

var definition = BundledDefinitions.Load("ms43x");
var connect = definition.GetConnectExchange();
var monitor = definition.GetMonitorExchange();
var disconnect = definition.GetDisconnectExchange();
var maker = new PayloadMaker(definition);
// Two made-up stored faults, so the Faults tab has something to list.
var image = args.Length > 0 ? File.ReadAllBytes(args[0]) : FakeOverlayEcu.CurrentImage();
if (image.Length != 524288) throw new InvalidDataException($"{args[0]} is {image.Length} bytes; a flash image is 524288.");
FaultImage.Put(image, (3, 0x21, 4), (7, 0xE4, 12));
var ecu = new FakeOverlayEcu(image) { Running = true };
const int PerSecond = 25;
var frames = Enumerable.Range(0, 20 * PerSecond).Select(i => Frame(i / (double)PerSecond)).ToArray();
var xdf = MobileDefinition.Load(Environment.GetEnvironmentVariable("MS43_XDF")
    ?? throw new InvalidOperationException("Set MS43_XDF to the reference MS43X001 XDF."));
byte reads = 0;
var clock = Stopwatch.StartNew();

var listener = new TcpListener(IPAddress.Loopback, 4343);
listener.Start();
Console.WriteLine("Simulated ECU on 127.0.0.1:4343 (the emulator's 10.0.2.2:4343). Ctrl C stops it.");
while (true)
{
    using var client = await listener.AcceptTcpClientAsync();
    client.NoDelay = true;
    try
    {
        Serve(client.GetStream());
    }
    catch (Exception error) when (error is IOException or SocketException)
    {
    }
}

void Serve(NetworkStream line)
{
    while (true)
    {
        var first = line.ReadByte();
        var length = line.ReadByte();
        if (first < 0 || length < 3) return;
        var frame = new byte[length];
        frame[0] = (byte)first;
        frame[1] = (byte)length;
        line.ReadExactly(frame, 2, length - 2);
        line.Write(frame);                                         // the K-line's echo

        byte[]? reply;
        if (frame.SequenceEqual(connect.Request.Bytes) || frame.SequenceEqual(disconnect.Request.Bytes))
        {
            reply = connect.Response.Header;
        }
        else if (frame.SequenceEqual(monitor.Request.Bytes))
        {
            reply = Checked([.. monitor.Response.Header, .. Now()]);
        }
        else
        {
            if (frame is [_, _, 0x6D, 11, _])
            {
                Now().CopyTo(ecu.StockPayload, 0);
                if (ecu.WatchAddress is > 0 and var watched && Record(watched) is { } record) ecu.LogRecord = record;
            }
            try { reply = ecu.Request(frame[2..^1]); } catch (TimeoutException) { reply = null; }
        }
        if (reply is not null) line.Write(reply);
        Thread.Sleep(25);                                          // about the real line's poll time
    }
}

byte[] Now() => frames[(int)(clock.Elapsed.TotalSeconds * PerSecond) % frames.Length];

// The watched map's made-up record: nothing before the engine first runs, then indices that follow the drive.
WatchRecord? Record(uint address)
{
    if (xdf.Tables.FirstOrDefault(t => t.Z.Data.Address == address) is not { } table) return null;
    var (rpm, floored) = Drive(clock.Elapsed.TotalSeconds % 20);
    if (rpm > 0) reads++;
    else if (reads == 0) return null;
    static (ushort Index, ushort Fraction) At(double share, int count)
    {
        var position = Math.Clamp(share, 0, 1) * (count - 1) * 0.999;
        return ((ushort)position, (ushort)((position - Math.Floor(position)) * 65536));
    }
    var row = At((rpm - 600) / 6200, table.Z.Data.Rows);
    var col = At(floored ? 0.55 + 0.4 * (rpm - 1500) / 5100 : 0.2, table.Z.Data.Cols);
    return new WatchRecord(WatchKind.MapIndices, reads, row.Index, row.Fraction, col.Index, col.Fraction, (byte)table.Z.Data.Cols);
}

static byte[] Checked(byte[] body) => [.. body, body.Aggregate((byte)0, (x, b) => (byte)(x ^ b))];

byte[] Frame(double t)
{
    var (rpm, floored) = Drive(t);
    return rpm > 0 ? maker.Drive(rpm, floored) : maker.Drive(0, floored, gear: 0);
}

static (double Rpm, bool Floored) Drive(double t) => t switch
{
    < 6 => (0, t is >= 2 and < 5),
    < 10 => (1500, false),
    < 15 => (1500 + (t - 10) * 1020, true),
    < 19.5 => (3000, false),
    _ => (1500, false),
};
