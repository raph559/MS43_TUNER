using System.Globalization;
using MS43Logger.Core;
using MS43Logger.Core.LiveTuning;

namespace MS43Logger.Mobile;

public enum LinkState { Disconnected, Connecting, Connected, Reconnecting }

/// <summary>
/// The head unit's link to the DME, as the PC app's Live tab runs it: the connect at 9600 with the switch to 125000, the
/// logger's poll (with the overlay's watch frame on a compatible ECU, so the live settings stay on), a CSV log on request, and
/// a reconnect every second after the link drops (a key cycle, the head unit's sleep, the cable pulled), keeping the log
/// open. The port comes from <c>openPort</c> on every attempt, so a cable that comes back after a sleep is found again.
/// Events are raised through <c>post</c>, on the UI thread.
/// </summary>
public sealed class CarLink : IDisposable
{
    /// <summary>The channels the app shows and logs: every channel of the bundled MS43X001 definition.</summary>
    public const string Variant = "ms43x";

    private readonly Func<ISerialPortAdapter?> _openPort;
    private readonly Action<Action> _post;
    private readonly object _csvLock = new();
    private Ds2Session? _session;
    private WatchingPayloadSource? _watching;
    private CancellationTokenSource? _polling;
    private CancellationTokenSource? _reconnect;
    private StreamWriter? _csv;
    private long _rows;
    private bool _quiet;

    public CarLink(Func<ISerialPortAdapter?> openPort, Action<Action> post, string logFolder)
    {
        _openPort = openPort ?? throw new ArgumentNullException(nameof(openPort));
        _post = post ?? throw new ArgumentNullException(nameof(post));
        LogFolder = logFolder ?? throw new ArgumentNullException(nameof(logFolder));
        Definition = BundledDefinitions.Load(Variant);
        Channels = Definition.MatchChannels(Array.Empty<string>());
    }

    public AdxDefinition Definition { get; }

    public IReadOnlyList<AdxValueDefinition> Channels { get; }

    public string LogFolder { get; }

    public LinkState State { get; private set; }

    /// <summary>A sentence for the status bar.</summary>
    public string StatusText { get; private set; } = "Not connected.";

    /// <summary>Whether <see cref="StatusText"/> reports a failure (a banner with the warning stripe) and not a plain state.</summary>
    public bool IsProblem { get; private set; }

    /// <summary>The line while connected (the live-tuning session uses it between polls); null otherwise.</summary>
    public IDs2Line? Line => State == LinkState.Connected ? _session : null;

    /// <summary>
    /// Where a screen asks the overlay to record its reads of one map (the engine's position on the Live tuning grid);
    /// null without the overlay or the link.
    /// </summary>
    public IWatchTarget? Watch => State == LinkState.Connected ? _watching : null;

    /// <summary>Whether the ECU answered the detected overlay's header at the connect.</summary>
    public bool HasOverlay { get; private set; }

    /// <summary>When and why the link last dropped by itself ("22:25:10 TimeoutException: …"); null when it never has.</summary>
    public string? LastDrop { get; private set; }

    public LiveSample? LastSample { get; private set; }

    public double? SampleRate => _logger?.Rate?.SamplesPerSecond;

    public string? LogPath { get; private set; }

    public long LogRows => Interlocked.Read(ref _rows);

    public bool IsLogging { get { lock (_csvLock) return _csv is not null; } }

    /// <summary>A function for the CSV's last column (the live maps' tags); null leaves it out.</summary>
    public Func<string>? LiveMaps { get; set; }

    /// <summary>Raised on the UI thread when <see cref="State"/>, <see cref="StatusText"/> or <see cref="Line"/> changes.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised on the polling thread for every sample; the screen reads <see cref="LastSample"/> on its own timer.</summary>
    public event EventHandler<LiveSample>? SampleReceived;

    private LiveLogger? _logger;
    private Task? _pollingTask;

    public async Task ConnectAsync()
    {
        if (IsExclusive || State is LinkState.Connected or LinkState.Connecting or LinkState.Reconnecting) return;
        SetState(LinkState.Connecting, "Connecting…");
        var port = _openPort();
        if (port is null)
        {
            SetState(LinkState.Disconnected, "No cable found. Plug the K+DCAN cable into the head unit, and tap OK when Android asks to allow it.", problem: true);
            return;
        }

        try
        {
            var session = await Task.Run(() => Open(port));
            Begin(session);
        }
        catch (Exception error)
        {
            Close(port);
            SetState(LinkState.Disconnected, ConnectFailure(error), problem: true);
        }
    }

    public void Disconnect()
    {
        _reconnect?.Cancel();
        _reconnect = null;
        _polling?.Cancel();
        _polling = null;
        var session = _session;
        _session = null;
        _watching = null;
        HasOverlay = false;
        StopLog();
        SetState(LinkState.Disconnected, "Disconnected.");
        if (session is not null) _ = Task.Run(() => Close(session));
    }

    /// <summary>
    /// The live-tuning session stopped (<paramref name="quiet"/>) or a new one started: while quiet the logger polls with
    /// <c>0B B0</c>, so the overlay hears nothing and puts its live settings back to flash after 3 s.
    /// </summary>
    public void QuietOverlay(bool quiet)
    {
        _quiet = quiet;
        if (_watching is { } watching) watching.Quiet = quiet;
    }

    // ---- the line for one job ----

    /// <summary>Whether a job holds the line (a calibration write): no poll, no reconnect, no live session, no connect.</summary>
    public bool IsExclusive { get; private set; }

    /// <summary>
    /// Gives <paramref name="work"/> the line to itself, on a pool thread: the logger stops (the CSV stays open, with no
    /// rows), the live-tuning session loses its line, a reconnect in progress stops. With no live link (the ECU waits in
    /// its boot block after a cut write, where the logger's poll fails), a session is opened just for the job. Afterwards
    /// the link is down and says <paramref name="afterwards"/>: the ECU needs a key cycle before it is used again.
    /// </summary>
    public async Task<T> RunExclusiveAsync<T>(Func<IDs2Line, T> work, string busy, string afterwards)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (IsExclusive) throw new InvalidOperationException("The line is already held by another job.");
        IsExclusive = true;
        _reconnect?.Cancel();
        _reconnect = null;
        _polling?.Cancel();
        _polling = null;
        var polling = _pollingTask;
        _pollingTask = null;
        var session = _session;
        _session = null;
        _watching = null;
        HasOverlay = false;
        SetState(LinkState.Disconnected, busy);           // Line is null now: the live session lets go of it
        Ds2Session? used = null;
        try
        {
            if (polling is not null)
            {
                try { await polling; } catch (Exception) { }
            }
            await Task.Delay(300);                       // a live-tuning request already on the wire ends first
            return await Task.Run(() =>
            {
                used = session ?? OpenForJob();
                return work(used);
            });
        }
        finally
        {
            var done = used ?? session;
            await Task.Run(() => Close(done));
            IsExclusive = false;
            SetState(LinkState.Disconnected, afterwards);
        }
    }

    private Ds2Session OpenForJob()
    {
        var port = _openPort() ?? throw new IOException("No cable found. Plug the K+DCAN cable into the head unit.");
        var session = new Ds2Session(Definition, port);
        try
        {
            session.Connect();
        }
        catch (TimeoutException)
        {
            ResetBaud(port);
            session = new Ds2Session(Definition, port);
            session.Connect();
        }
        return session;
    }

    // ---- log ----

    /// <summary>Starts a CSV in <see cref="LogFolder"/>: ms43-yyyyMMdd-HHmmss.csv. Returns the problem, or null.</summary>
    public string? StartLog()
    {
        try
        {
            Directory.CreateDirectory(LogFolder);
            var path = Path.Combine(LogFolder, $"ms43-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
            var header = new List<string> { "timestamp_utc", "sample_index" };
            header.AddRange(Channels.Select(channel => channel.Id));
            header.AddRange(PayloadStates.CsvHeader);
            if (LiveMaps is not null) header.Add("live_maps");
            lock (_csvLock)
            {
                _csv?.Dispose();
                _csv = new StreamWriter(path, append: false);
                _csv.WriteLine(string.Join(",", header));
                _csv.Flush();
            }
            LogPath = path;
            Interlocked.Exchange(ref _rows, 0);
            Raise();
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"The log could not be started: {error.Message}";
        }
    }

    public void StopLog()
    {
        lock (_csvLock)
        {
            _csv?.Dispose();
            _csv = null;
        }
        Raise();
    }

    public void Dispose() => Disconnect();

    // ---- internals ----

    /// <summary>The connect, then the overlay header (read only): with a supported overlay the logger polls with the watch frame.</summary>
    private Ds2Session Open(ISerialPortAdapter port)
    {
        var session = new Ds2Session(Definition, port);
        try
        {
            session.Connect();
        }
        catch (TimeoutException)
        {
            // The ECU may still be at 125000 from before (the head unit slept with the ignition on): ask it back to 9600
            // at 125000, then connect again. A key cycle does the same.
            ResetBaud(port);
            session = new Ds2Session(Definition, port);
            session.Connect();
        }

        _watching = null;
        HasOverlay = false;
        try
        {
            var header = session.Read(OverlayContract.HeaderAddress, 16);
            if (OverlayHeader.Parse(header) is { } parsed && OverlayProtocol.IsCurrent(parsed)
                && header[14] == OverlayProtocol.MagicLow(parsed) && header[15] == 0xC0)
            {
                HasOverlay = true;
                _watching = new WatchingPayloadSource(session, session) { Quiet = _quiet };
            }
        }
        catch (Exception error) when (error is TimeoutException or InvalidDataException or IOException or Ds2RefusedException)
        {
        }

        return session;
    }

    private void ResetBaud(ISerialPortAdapter port)
    {
        try
        {
            var reset = Definition.GetDisconnectExchange().Request;
            if (!port.IsOpen) port.Open();
            port.BaudRate = reset.Baud ?? 125000;
            port.Parity = Definition.Header.InitialParity;
            port.DiscardInBuffer();
            port.Write(reset.Bytes, 0, reset.Bytes.Length);
            Thread.Sleep(150);
            port.DiscardInBuffer();
        }
        catch (Exception error) when (error is IOException or TimeoutException or InvalidOperationException)
        {
        }
    }

    private void Begin(Ds2Session session)
    {
        _session = session;
        _polling = new CancellationTokenSource();
        var token = _polling.Token;
        var logger = new LiveLogger();
        _logger = logger;
        logger.SampleReceived += (_, sample) =>
        {
            LastSample = sample;
            WriteRow(sample);
            SampleReceived?.Invoke(this, sample);
        };
        logger.Failed += (_, error) => _post(() => { if (ReferenceEquals(_session, session)) BeginReconnect(error); });
        _pollingTask = logger.RunAsync((IPayloadSource?)_watching ?? session, Definition, Channels, token);
        SetState(LinkState.Connected, HasOverlay ? "Connected" : "Connected. Fun requires a supported live overlay.");
    }

    private void BeginReconnect(Exception error)
    {
        LastDrop = $"{DateTime.Now:HH:mm:ss} {error.GetType().Name}: {error.Message}";
        _polling?.Cancel();
        _polling = null;
        var dropped = _session;
        _session = null;
        _watching = null;
        SetState(LinkState.Reconnecting, "The ECU stopped answering. Reconnecting every second." + (IsLogging ? " The log stays open." : string.Empty), problem: true);
        _reconnect = new CancellationTokenSource();
        _ = ReconnectAsync(dropped, _reconnect.Token);
    }

    private async Task ReconnectAsync(Ds2Session? dropped, CancellationToken token)
    {
        await Task.Run(() => Close(dropped));
        while (!token.IsCancellationRequested)
        {
            try { await Task.Delay(1000, token); } catch (OperationCanceledException) { return; }
            var port = _openPort();
            if (port is null) continue;
            Ds2Session session;
            try
            {
                session = await Task.Run(() => Open(port), CancellationToken.None);
            }
            catch (Exception)
            {
                Close(port);
                continue;
            }

            if (token.IsCancellationRequested)
            {
                await Task.Run(() => Close(session));
                return;
            }

            _reconnect = null;
            Begin(session);
            return;
        }
    }

    private void WriteRow(LiveSample sample)
    {
        lock (_csvLock)
        {
            if (_csv is null) return;
            var row = new List<string>(sample.Values.Count + 8)
            {
                sample.Time.ToString("O", CultureInfo.InvariantCulture),
                sample.Index.ToString(CultureInfo.InvariantCulture),
            };
            row.AddRange(sample.Values.Select(value =>
                value.Value.ToString($"F{Math.Clamp(value.Definition.DigitCount, 0, 6)}", CultureInfo.InvariantCulture)));
            row.AddRange(PayloadStates.CsvValues(Definition, sample.Payload.Span));
            if (LiveMaps is { } live)
            {
                try { row.Add(live()); } catch (Exception) { row.Add(string.Empty); }
            }
            try
            {
                _csv.WriteLine(string.Join(",", row));
                Interlocked.Increment(ref _rows);
                if (_rows % 20 == 0) _csv.Flush();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _csv.Dispose();
                _csv = null;
                _post(() => { StatusText = $"Logging stopped: writing {Path.GetFileName(LogPath)} failed ({error.Message}). The rows written before are kept."; IsProblem = true; Changed?.Invoke(this, EventArgs.Empty); });
            }
        }
    }

    private static string ConnectFailure(Exception error) => error switch
    {
        TimeoutException => "The ECU did not answer. Turn the ignition on with the engine off, then connect: the ECU may refuse the faster baud rate while the engine runs.",
        IOException io => $"Not connected: {io.Message}",
        _ => $"Not connected: {error.Message}",
    };

    private void SetState(LinkState state, string text, bool problem = false)
    {
        State = state;
        StatusText = text;
        IsProblem = problem;
        Raise();
    }

    private void Raise() => _post(() => Changed?.Invoke(this, EventArgs.Empty));

    private static void Close(Ds2Session? session)
    {
        try { session?.Dispose(); } catch { }
    }

    private static void Close(ISerialPortAdapter? port)
    {
        try { port?.Dispose(); } catch { }
    }
}
