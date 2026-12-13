using System.IO.Ports;
using Android.Hardware.Usb;
using MS43Logger.Core;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// The K+DCAN cable's USB serial chip as the PC's COM port: <see cref="Ds2Session"/> runs on it unchanged. FTDI, CH340,
/// CP210x and PL2303 are set up with their vendor requests (the register values come from <see cref="UsbSerialMath"/>);
/// a reader thread queues what the chip receives, the K-line's echo included, and <see cref="ReadByte"/> takes it with
/// the session's timeout. DTR and RTS are held low, as the PC's port leaves them.
/// </summary>
public sealed class UsbSerialPort : ISerialPortAdapter
{
    private const int ControlTimeout = 500;
    private readonly UsbManager _manager;
    private readonly UsbDevice _device;
    private readonly UsbSerialChip _chip;
    private readonly Queue<byte> _received = new();
    private readonly object _gate = new();
    private UsbDeviceConnection? _connection;
    private UsbInterface? _interface;
    private UsbEndpoint? _in;
    private UsbEndpoint? _out;
    private Thread? _reader;
    private volatile bool _running;
    private volatile bool _failed;
    private int _ch340Version;
    private int _baud = 9600;
    private Parity _parity = Parity.Even;
    private int _dataBits = 8;
    private StopBits _stopBits = StopBits.One;

    public UsbSerialPort(UsbManager manager, UsbDevice device)
    {
        _manager = manager;
        _device = device;
        _chip = UsbSerialMath.ChipOf(device.VendorId, device.ProductId);
    }

    public UsbSerialChip Chip => _chip;

    public string PortName => $"{_chip} {_device.VendorId:X4}:{_device.ProductId:X4}";

    public bool IsOpen => _connection is not null && !_failed;

    // The session sets the line before every exchange that names a baud: the chip is told only when something changed.
    public int BaudRate { get => _baud; set { if (_baud != value) { _baud = value; ApplyIfOpen(); } } }

    public Parity Parity { get => _parity; set { if (_parity != value) { _parity = value; ApplyIfOpen(); } } }

    public int DataBits { get => _dataBits; set { if (_dataBits != value) { _dataBits = value; ApplyIfOpen(); } } }

    public StopBits StopBits { get => _stopBits; set { if (_stopBits != value) { _stopBits = value; ApplyIfOpen(); } } }

    public int ReadTimeout { get; set; } = 50;

    public int WriteTimeout { get; set; } = 500;

    /// <summary>The cable was pulled (or the head unit cut its power): reads and writes fail from now on.</summary>
    public void MarkDetached()
    {
        _failed = true;
        lock (_gate) Monitor.PulseAll(_gate);
    }

    public bool Is(UsbDevice device) => device.DeviceName == _device.DeviceName;

    public void Open()
    {
        if (_connection is not null) return;
        if (_chip == UsbSerialChip.Unknown) throw new IOException($"{PortName} is not a supported USB serial chip.");
        var connection = _manager.OpenDevice(_device) ?? throw new IOException("The cable could not be opened (no permission?).");
        try
        {
            (_interface, _in, _out) = FindBulk(_device);
            if (!connection.ClaimInterface(_interface, true)) throw new IOException("The cable's interface is busy.");
            _connection = connection;
            _failed = false;
            Initialise();
            Apply();
            _running = true;
            _reader = new Thread(ReadLoop) { IsBackground = true, Name = "usb-serial", Priority = ThreadPriority.AboveNormal };
            _reader.Start();
        }
        catch
        {
            _connection = null;
            connection.Close();
            throw;
        }
    }

    public void Close()
    {
        _running = false;
        var connection = _connection;
        _connection = null;
        _reader?.Join(500);
        _reader = null;
        if (connection is null) return;
        try
        {
            if (_chip == UsbSerialChip.Cp210x) Out(0x41, 0x00, 0x0000, 0);   // IFC_ENABLE off
        }
        catch (IOException)
        {
        }
        try
        {
            if (_interface is not null) connection.ReleaseInterface(_interface);
        }
        catch (Exception)
        {
        }
        connection.Close();
        lock (_gate) Monitor.PulseAll(_gate);
    }

    public void DiscardInBuffer()
    {
        lock (_gate) _received.Clear();
    }

    public void DiscardOutBuffer()
    {
    }

    public int ReadByte()
    {
        var deadline = Environment.TickCount64 + Math.Max(1, ReadTimeout);
        lock (_gate)
        {
            while (_received.Count == 0)
            {
                if (_failed || _connection is null) throw new IOException("The cable was disconnected.");
                var left = deadline - Environment.TickCount64;
                if (left <= 0) throw new TimeoutException();
                Monitor.Wait(_gate, (int)left);
            }
            return _received.Dequeue();
        }
    }

    /// <summary>What the cable did with the frames it was given since the app started.</summary>
    public static CableCounters Counters { get; } = new();

    public void Write(byte[] buffer, int offset, int count)
    {
        var connection = _connection;
        var output = _out;
        if (connection is null || output is null || _failed) throw new IOException("The cable was disconnected.");
        CableWrite.Send(count, Math.Max(50, WriteTimeout),
            (done, left, timeout) => connection.BulkTransfer(output, buffer, offset + done, left, timeout),
            () => _failed || _connection is null || !_manager.DeviceList!.Values.Any(Is), Counters);
    }

    public void Dispose() => Close();

    // ---- chips ----

    private void Initialise()
    {
        switch (_chip)
        {
            case UsbSerialChip.Ftdi:
                Out(0x40, 0, 0, 1);                       // reset
                Out(0x40, 1, 0x0300, 1);                  // DTR and RTS low
                Out(0x40, 2, 0, 1);                       // no flow control
                Out(0x40, 9, 2, 1);                       // latency timer 2 ms: the reply reaches the app sooner
                break;
            case UsbSerialChip.Ch340:
                var version = new byte[2];
                In(0xC0, 0x5F, 0, 0, version);
                _ch340Version = version[0];
                Out(0x40, 0xA1, 0, 0);                    // serial init
                Out(0x40, 0xA4, 0xFFFF, 0);               // modem lines: DTR and RTS low (the bits are inverted)
                break;
            case UsbSerialChip.Cp210x:
                Out(0x41, 0x00, 0x0001, 0);               // IFC_ENABLE
                Out(0x41, 0x07, 0x0300, 0);               // SET_MHS: DTR and RTS low
                break;
            case UsbSerialChip.Pl2303:
                var one = new byte[1];
                In(0xC0, 1, 0x8484, 0, one); Out(0x40, 1, 0x0404, 0); In(0xC0, 1, 0x8484, 0, one); In(0xC0, 1, 0x8383, 0, one);
                In(0xC0, 1, 0x8484, 0, one); Out(0x40, 1, 0x0404, 1); In(0xC0, 1, 0x8484, 0, one); In(0xC0, 1, 0x8383, 0, one);
                Out(0x40, 1, 0, 1); Out(0x40, 1, 1, 0); Out(0x40, 1, 2, 0x44);
                Out(0x21, 0x22, 0, 0);                    // DTR and RTS low
                break;
        }
    }

    private void ApplyIfOpen()
    {
        if (_connection is not null && !_failed) Apply();
    }

    private void Apply()
    {
        switch (_chip)
        {
            case UsbSerialChip.Ftdi:
                var (value, index) = UsbSerialMath.FtdiBaud(_baud);
                Out(0x40, 3, value, index);
                Out(0x40, 4, UsbSerialMath.FtdiLine(_dataBits, _parity, _stopBits), 1);
                break;
            case UsbSerialChip.Ch340:
                Out(0x40, 0x9A, 0x1312, UsbSerialMath.Ch340Baud(_baud, _ch340Version > 0x27));
                Out(0x40, 0x9A, 0x2518, UsbSerialMath.Ch340Line(_parity, _stopBits));
                break;
            case UsbSerialChip.Cp210x:
                Out(0x41, 0x1E, 0, 0, BitConverter.GetBytes(_baud));
                Out(0x41, 0x03, UsbSerialMath.Cp210xLine(_dataBits, _parity, _stopBits), 0);
                break;
            case UsbSerialChip.Pl2303:
                Out(0x21, 0x20, 0, 0, UsbSerialMath.LineCoding(_baud, _dataBits, _parity, _stopBits));
                break;
        }
    }

    private void ReadLoop()
    {
        var size = Math.Max(_in!.MaxPacketSize, 64);
        var buffer = new byte[size * 4];
        var errors = 0;
        while (_running)
        {
            var connection = _connection;
            if (connection is null) break;
            var n = connection.BulkTransfer(_in, buffer, buffer.Length, 100);
            if (n < 0)
            {
                // A timeout and a failure look the same; a cable gone stays gone.
                if (!_manager.DeviceList!.Values.Any(Is) && ++errors > 3) { MarkDetached(); break; }
                continue;
            }
            errors = 0;
            if (n == 0) continue;
            lock (_gate)
            {
                if (_chip == UsbSerialChip.Ftdi)
                {
                    // Every packet starts with two modem status bytes.
                    for (var at = 0; at < n; at += size)
                        for (var i = at + 2; i < Math.Min(at + size, n); i++) _received.Enqueue(buffer[i]);
                }
                else
                {
                    for (var i = 0; i < n; i++) _received.Enqueue(buffer[i]);
                }
                Monitor.PulseAll(_gate);
            }
        }
    }

    private static (UsbInterface Interface, UsbEndpoint In, UsbEndpoint Out) FindBulk(UsbDevice device)
    {
        for (var i = 0; i < device.InterfaceCount; i++)
        {
            var candidate = device.GetInterface(i);
            UsbEndpoint? input = null, output = null;
            for (var e = 0; e < candidate.EndpointCount; e++)
            {
                var endpoint = candidate.GetEndpoint(e)!;
                if (endpoint.Type != UsbAddressing.XferBulk) continue;
                if (endpoint.Direction == UsbAddressing.In) input ??= endpoint; else output ??= endpoint;
            }
            if (input is not null && output is not null) return (candidate, input, output);
        }
        throw new IOException("The cable has no serial endpoints.");
    }

    private void Out(int type, int request, int value, int index, byte[]? data = null)
    {
        var done = _connection!.ControlTransfer((UsbAddressing)type, request, value, index, data, data?.Length ?? 0, ControlTimeout);
        if (done < 0) throw new IOException($"The cable refused a setting (request {request:X2}).");
    }

    private void In(int type, int request, int value, int index, byte[] data)
    {
        var done = _connection!.ControlTransfer((UsbAddressing)type, request, value, index, data, data.Length, ControlTimeout);
        if (done < 0) throw new IOException($"The cable did not answer a query (request {request:X2}).");
    }
}
