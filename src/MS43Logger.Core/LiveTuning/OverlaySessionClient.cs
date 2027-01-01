using System.Security.Cryptography;

namespace MS43Logger.Core.LiveTuning;

/// <summary>The current overlay's live session: its status, its session-stamped commands, the active-map patches and the limiter.</summary>
internal sealed class OverlaySessionClient(IDs2Line line, int version, IReadOnlyList<OverlayMap> maps, OverlayLayout? layout = null, int? expectedSlot = null)
{
    public int Version { get; } = version;
    public OverlayLayout Layout { get; } = layout ?? OverlayLayout.Standard;
    public int? ExpectedSlot { get; set; } = expectedSlot;
    private uint _session, _revision;
    private readonly byte[]?[] _copies = new byte[maps.Count][];
    private long? _lastPatchEnded;

    public void ResetSession()
    {
        _session = 0;
        _revision = 0;
        Array.Clear(_copies);
    }

    public OverlayStatus Status()
    {
        var status = OverlayMemory.ReadStatus(line, Version, Layout);
        if (status.Session == 0 && status.Tables.All(t => t.State == OverlayState.Free))
        {
            _session = 0; Array.Clear(_copies);
        }
        if (_session != 0 && status.Session != _session) throw new InvalidDataException("The ECU's live session changed. Reconnect before editing.");
        _revision = status.Revision; return status;
    }

    public OverlayReason? Run(byte[] command)
    {
        EnsureSession();
        if (_revision == uint.MaxValue) throw new InvalidOperationException("Live revision exhausted; reconnect before editing.");
        var session = _session; var revision = _revision;
        var packet = OverlayProtocol.Mutation(command, session, revision);
        try { return Accept(OverlayProtocol.Response(line.Request(packet))); }
        catch (Exception error) when (error is TimeoutException or InvalidDataException)
        {
            // A missing reply can mean either a lost request or a completed command. Read the
            // revision and the command's result before deciding whether it is safe to repeat.
            var status = Status();
            if (status.Session != session) throw new InvalidDataException("The ECU's live session changed during the command.");
            if (status.Revision == revision)
                return Accept(OverlayProtocol.Response(line.Request(packet)));
            if (status.Revision == revision + 1 && HasResult(command, status)) return null;
            throw new InvalidDataException("The interrupted live command could not be confirmed. Reconnect to read the ECU's state.");
        }
    }

    private bool HasResult(byte[] command, OverlayStatus status)
    {
        var entry = command.Length > 2 ? status.Tables[command[2]] : null;
        static int Word(byte[] b, int at) => b[at] << 8 | b[at + 1];
        return command[1] switch
        {
            1 => entry!.State == OverlayState.Loaded && entry.Offset == Word(command, 3) && entry.ContentCrc32 == 0
                && (command[5] == 255 ? entry.DirectorySlot < 5 : entry.DirectorySlot == 5 + command[5]),
            2 => entry!.State == OverlayState.Loaded
                && line.Read(OverlayMemory.Physical(entry.Offset, Layout) + Word(command, 3), command.Length - 5).AsSpan().SequenceEqual(command.AsSpan(5)),
            3 => entry!.State == OverlayState.On && entry.ContentCrc32 == System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(command.AsSpan(3)),
            4 => entry!.State is OverlayState.Ready or OverlayState.Loaded,
            5 => status.Tables.All(e => e.State != OverlayState.Ready) && (status.Limiter is not { Confirmed: true } || status.Limiter.Enabled),
            6 => status.Tables.All(e => e.State != OverlayState.On) && status.Limiter is not { Enabled: true },
            7 => entry!.State == OverlayState.Free,
            8 => status.Tables.All(e => e.State == OverlayState.Free) && status.Limiter is not { Confirmed: true },
            _ => false,
        };
    }

    public SendResult Send(int table, byte[] desired, byte[] flash, OverlayStatus status)
    {
        EnsureSession();
        var entry = status.Tables[table];
        if (entry.State == OverlayState.On)
        {
            var current = _copies[table];
            if (current is null || OverlayContract.Crc32(current) != entry.ContentCrc32)
            {
                current = line.Read(OverlayMemory.Physical(entry.Offset, Layout), desired.Length);
                if (OverlayContract.Crc32(current) != entry.ContentCrc32) throw new InvalidDataException("The active map differs from its confirmed CRC.");
            }
            foreach (var at in OverlayProtocol.ChangedWindows(current, desired).ToArray())
            {
                var next = current.ToArray(); desired.AsSpan(at, 8).CopyTo(next.AsSpan(at));
                try
                {
                    var crc = OverlayContract.Crc32(next);
                    if (Patch(OverlayProtocol.Patch(table, at, _session, _revision, next.AsSpan(at, 8), maps),
                            status => status.Tables[table].State == OverlayState.On && status.Tables[table].ContentCrc32 == crc) is { } reason)
                    {
                        _copies[table] = null; return new(reason, null);
                    }
                }
                catch { _copies[table] = null; throw; }
                current = next; _copies[table] = current;
            }
            return new(null, null);
        }
        if (OverlayMemory.Place(table, status) is not { } placement) return new(OverlayReason.Overlap, OverlayMemory.FreeFirst(table, status));
        var offset = placement.Offset;
        if (Run(OverlayMemory.Load(table, placement)) is { } load) return new(load, null);
        // The firmware takes an inactive write to a settings group only as the whole group.
        var wholeGroup = maps[table].ScalarGroup is not null;
        if (wholeGroup && Run(OverlayContract.Write(table, 0, desired)) is { } group) return new(group, null);
        // Each write covers the next MostWrite bytes from the first changed one, unchanged bytes inside included (they
        // equal what the load put there): an edit of every cell is a few writes, not hundreds of one-byte frames.
        for (var at = 0; !wholeGroup && at < desired.Length;)
        {
            if (desired[at] == flash[at]) { at++; continue; }
            var end = Math.Min(desired.Length, at + OverlayProtocol.MostWrite);
            while (desired[end - 1] == flash[end - 1]) end--;
            if (Run(OverlayContract.Write(table, at, desired.AsSpan(at, end - at))) is { } write) return new(write, null);
            at = end;
        }
        if (!line.Read(OverlayMemory.Physical(offset, Layout), desired.Length).AsSpan().SequenceEqual(desired)) return new(OverlayReason.Integrity, null);
        var on = Run(OverlayContract.On(table, OverlayContract.Crc32(desired)));
        if (on is null) _copies[table] = desired.ToArray();
        return new(on, null);
    }

    public OverlayReason? SendLimiter(LimiterSettings settings)
    {
        var bytes = settings.Payload(); EnsureSession();
        var result = Patch(OverlayProtocol.Patch(255, 0, _session, _revision, bytes));
        if (result is not null) return result;
        var actual = line.Read(OverlayMemory.LimiterAddress, 8); actual[7] &= 0x81;
        return actual.AsSpan().SequenceEqual(bytes) ? null : OverlayReason.Integrity;
    }

    /// <param name="activeSlot">Reads the slot the ECU runs: after a missing reply it says whether the change was made.</param>
    public OverlayReason? SelectSlot(int slot, Func<int> activeSlot)
    {
        OverlayMapSwitch.ValidateSlot(slot);
        EnsureSession();
        if (_revision == uint.MaxValue) throw new InvalidOperationException("Live revision exhausted; reconnect before selecting a slot.");
        var packet = OverlayProtocol.SelectSlot(slot, _session, _revision);
        (OverlayReason? Reason, int Slot) reply;
        try { reply = OverlayProtocol.SelectSlotResponse(line.Request(packet)); }
        catch (Exception error) when (error is TimeoutException or InvalidDataException)
        {
            reply = activeSlot() == slot ? (null, slot) : OverlayProtocol.SelectSlotResponse(line.Request(packet));
        }
        if (reply.Reason is { } reason) return reason;
        if (reply.Slot != slot) throw new InvalidDataException($"The ECU selected Slot {reply.Slot} instead of Slot {slot}.");
        ResetSession();
        ExpectedSlot = slot;
        return null;
    }

    // As Run: a missing reply can mean a lost request or a patch that landed, so the revision decides before any resend.
    // A patch that landed is confirmed by <paramref name="landed"/>; without it the caller reads the bytes back itself.
    private OverlayReason? Patch(byte[] packet, Func<OverlayStatus, bool>? landed = null)
    {
        var session = _session; var revision = _revision;
        try { return Accept(OverlayProtocol.Response(RequestPatch(packet))); }
        catch (Exception error) when (error is TimeoutException or InvalidDataException)
        {
            var status = Status();
            if (status.Session != session) throw new InvalidDataException("The ECU's live session changed during the patch.");
            if (status.Revision == revision) return Accept(OverlayProtocol.Response(RequestPatch(packet)));
            if (status.Revision == revision + 1 && (landed?.Invoke(status) ?? true)) return null;
            throw new InvalidDataException("The interrupted live patch could not be confirmed. Reconnect to read the ECU's state.");
        }
    }

    private OverlayReason? Accept((OverlayReason? Reason, uint Revision) reply)
    {
        if (reply.Reason is null)
        {
            if (reply.Revision != _revision + 1) throw new InvalidDataException("Unexpected live revision acknowledgement.");
            _revision = reply.Revision;
        }
        return reply.Reason;
    }

    private byte[] RequestPatch(byte[] packet)
    {
        if (_lastPatchEnded is { } previous)
        {
            var remaining = OverlayProtocol.MinimumPatchGapMilliseconds - (line.MonotonicMilliseconds - previous);
            if (remaining > 0) line.WaitMilliseconds((int)remaining);
        }
        try { return line.Request(packet); }
        finally { _lastPatchEnded = line.MonotonicMilliseconds; }
    }

    private void EnsureSession()
    {
        if (_session != 0) return;
        uint token;
        do { token = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)); } while (token == 0);
        var open = OverlayProtocol.Open(token, ExpectedSlot);
        (OverlayReason? Reason, uint Revision) result;
        try { result = OverlayProtocol.Response(line.Request(open)); }
        catch (Exception error) when (error is TimeoutException or InvalidDataException)
        {
            // Opening the same session twice changes nothing, so a lost request or reply is simply asked again.
            result = OverlayProtocol.Response(line.Request(open));
        }
        if (result.Reason is not null || result.Revision != 0)
        {
            var detail = ExpectedSlot is { } slot && result.Reason == OverlayReason.Range
                ? $"The ECU's active slot did not match Slot {slot}."
                : "The ECU did not open the requested live session.";
            throw new InvalidDataException(detail);
        }
        _session = token; _revision = 0;
    }
}
