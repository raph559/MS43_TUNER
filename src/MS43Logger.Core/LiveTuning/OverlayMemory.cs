using System.Buffers.Binary;

namespace MS43Logger.Core.LiveTuning;

public static class OverlayMemory
{
    public const int BaseSlots = 5, RecordBytes = 8, PoolBStart = 704, PoolBBytes = 228;
    public const int CopyBytes = PoolBStart + PoolBBytes;
    public const int PoolBAddress = 0xE6E0;

    /// <summary>The live-map lookup index at the end of pool B.</summary>
    public const int LookupBytes = 20, LookupOffset = CopyBytes - LookupBytes;

    /// <summary>Where pool A ends for allocations: the overlay's own state (pops, the watch record, the blip) takes the rest.</summary>
    public const int PoolAEnd = 668;

    /// <summary>The bytes the live maps can use: the status reports 896.</summary>
    public const int Budget = 896;

    public const int LimiterAddress = 0x41FD8;

    public static int Physical(int offset, OverlayLayout? layout = null)
    {
        var l = layout ?? OverlayLayout.Standard;
        return offset >= 0 && offset < l.PoolAStorageEnd ? l.PoolAAddress + offset
            : offset >= l.PoolBStart && offset < l.CopyEnd ? PoolBAddress + offset - l.PoolBStart
            : throw new ArgumentOutOfRangeException(nameof(offset));
    }

    /// <summary>Raw storage geometry with two-byte alignment; live allocations use <see cref="Fits"/>.</summary>
    public static bool FitsStorage(int offset, int bytes, OverlayLayout? layout = null)
    {
        var l = layout ?? OverlayLayout.Standard;
        if (offset < 0 || (offset & 1) != 0 || bytes < 8 || (bytes & 1) != 0) return false;
        return offset < l.PoolBStart ? offset + bytes <= l.PoolAStorageEnd : offset + bytes <= l.CopyEnd;
    }

    public static bool Fits(int offset, int bytes, OverlayLayout? layout = null)
    {
        var l = layout ?? OverlayLayout.Standard;
        return offset % l.OffsetUnit == 0 && (bytes & 3) == 0 && FitsStorage(offset, bytes, l)
            && (offset >= l.PoolBStart || offset + bytes <= l.PoolAEnd);
    }

    public static int? RecordOffset(OverlayEntry entry, OverlayLayout? layout = null) => entry.DirectorySlot >= BaseSlots
        ? (layout ?? OverlayLayout.Standard).RecordOffset(entry.DirectorySlot) : null;

    public static int TrackingBytes(OverlayStatus status)
    {
        var records = status.Tables.Count(e => e.State != OverlayState.Free && !e.ViaZone && e.DirectorySlot >= BaseSlots);
        return records == 0 ? 0 : records * RecordBytes + status.Layout.LookupBytes;
    }

    public static byte[] Load(int table, OverlayPlacement placement) =>
        [.. OverlayContract.Load(table, placement.Offset),
            placement.DirectorySlot < BaseSlots ? (byte)255 : checked((byte)(placement.DirectorySlot - BaseSlots))];

    public static OverlayStatus ReadStatus(IDs2Line line, int version = OverlayProtocol.Version, OverlayLayout? layout = null)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var first = line.Request(OverlayContract.Status());
            ValidateSummary(first, version);
            if (first[44] == 255) return ParseStatus(first, [], version, layout);
            var pool = line.Read(PoolBAddress, PoolBBytes);
            var last = line.Request(OverlayContract.Status());
            ValidateSummary(last, version);
            if (first.SequenceEqual(last)) return ParseStatus(last, pool, version, layout);
        }
        throw new InvalidDataException("Live allocations changed while reading their status. Retry after the ECU state settles.");
    }

    public static OverlayStatus ParseStatus(IReadOnlyList<byte> reply, ReadOnlySpan<byte> poolB, int version = OverlayProtocol.Version,
        OverlayLayout? layout = null)
    {
        var shape = layout ?? OverlayLayout.Standard;
        ValidateSummary(reply, version);
        var indexBytes = shape.LookupBytes;
        var indexOffset = shape.LookupStart;
        var maps = OverlayCatalogue.ForAllocation(version, shape);
        var p = reply.Skip(3).ToArray();
        var entries = maps.Select(_ => new OverlayEntry(OverlayState.Free, 0, 0)).ToArray();
        var occupied = new List<(int Start, int End)>();
        var free = shape.Budget;
        for (var slot = 0; slot < BaseSlots; slot++) ReadEntry(p.AsSpan(6 + slot * 8, 8), slot, true);
        if (p[25] != 0 || p[33] != 0) throw new InvalidDataException("Invalid directory control bytes.");
        var next = (int)p[41];
        var previousEnd = 0;
        if (next != 255 && poolB.Length != PoolBBytes) throw new InvalidDataException("Missing overflow directory snapshot.");
        if (next != 255) AddRange(indexOffset, indexBytes);
        while (next != 255)
        {
            var at = next * 4;
            if (at < previousEnd || at + RecordBytes > PoolBBytes - indexBytes)
                throw new InvalidDataException("Invalid overflow directory link.");
            AddRange(shape.PoolBStart + at, RecordBytes);
            ReadEntry(poolB.Slice(at, RecordBytes), BaseSlots + next, false);
            previousEnd = at + RecordBytes;
            next = poolB[at + 3];
        }
        if (p[41] != 255)
        {
            var expectedIndex = new byte[indexBytes];
            for (var id = 0; id < entries.Length; id++)
                if (entries[id].State != OverlayState.Free) expectedIndex[id / 8] |= (byte)(1 << (id % 8));
            if (!poolB[(PoolBBytes - indexBytes)..].SequenceEqual(expectedIndex))
                throw new InvalidDataException("Invalid live-map lookup index.");
        }
        if (BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(46)) != free)
            throw new InvalidDataException("Invalid live RAM accounting.");
        return new(version, (p[5] & 1) != 0, false, entries, free,
            BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(48)), BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(52)),
            LimiterSettings.Read(p.AsSpan(56, 8))) { Layout = shape };

        void ReadEntry(ReadOnlySpan<byte> data, int slot, bool wire)
        {
            var state = (OverlayState)data[0]; var id = data[1]; var offset = data[2] * shape.OffsetUnit;
            var crc = wire ? BinaryPrimitives.ReadUInt32BigEndian(data[4..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            if (state == OverlayState.Free)
            {
                if (slot >= BaseSlots || id != 0 || offset != 0 || crc != 0)
                    throw new InvalidDataException("Invalid free directory record.");
                return;
            }
            if (state > OverlayState.On || id >= maps.Count || entries[id].State != OverlayState.Free || !Fits(offset, maps[id].Bytes, shape))
                throw new InvalidDataException("Invalid map allocation.");
            AddRange(offset, maps[id].Bytes);
            entries[id] = new(state, offset, crc, slot);
        }

        void AddRange(int start, int bytes)
        {
            var end = start + bytes;
            if (occupied.Any(r => start < r.End && r.Start < end))
                throw new InvalidDataException("Map data overlaps another map or its tracking record.");
            occupied.Add((start, end)); free -= bytes;
        }
    }

    private static readonly byte[] OverlaySignature = "LTOV"u8.ToArray();

    private static void ValidateSummary(IReadOnlyList<byte> reply, int version)
    {
        OverlayContract.ValidateFrame(reply);
        if (reply.Count != 68 || reply[2] != 0xA0 || reply[7] != version || !reply.Skip(3).Take(4).SequenceEqual(OverlaySignature)
            || (reply[8] & ~1) != 0) throw new InvalidDataException("Invalid overlay status.");
    }

    public static OverlayPlacement? Place(int table, OverlayStatus status)
    {
        var maps = OverlayCatalogue.ForAllocation(status.Version, status.Layout);
        var layout = status.Layout;
        if (table < 0 || table >= maps.Count || status.Tables.Count != maps.Count) throw new ArgumentException("Invalid live allocation request.");
        if (status.Tables[table].State != OverlayState.Free && !status.Tables[table].ViaZone)
            return new(status.Tables[table].Offset, status.Tables[table].DirectorySlot);
        var baseSlot = Enumerable.Range(0, BaseSlots)
            .Where(slot => !status.Tables.Any(e => e.State != OverlayState.Free && !e.ViaZone && e.DirectorySlot == slot))
            .Select(slot => (int?)slot).FirstOrDefault();
        if (baseSlot is { } available)
            return DataOffset(table, maps, Gaps(status), TrackingBytes(status) == 0, layout) is { } offset ? new(offset, available) : null;

        if (maps.Any(m => status.Tables[m.Index].State != OverlayState.Free && !status.Tables[m.Index].ViaZone
            && status.Tables[m.Index].Offset >= layout.PoolBStart && status.Tables[m.Index].Offset + m.Bytes > layout.LookupStart)) return null;
        foreach (var gap in Gaps(status, includeIndex: true).Where(g => g.Start >= layout.PoolBStart && g.Bytes >= RecordBytes).OrderBy(g => g.Bytes))
        {
            // Either edge preserves one contiguous data gap; examine both before refusing a fit.
            foreach (var record in new[] { gap.Start + gap.Bytes - RecordBytes, gap.Start }.Distinct())
                if (DataOffset(table, maps, Gaps(status, (record, record + RecordBytes), includeIndex: true), false, layout) is { } offset)
                    return new(offset, BaseSlots + (record - layout.PoolBStart) / 4);
        }
        return null;
    }

    private static int? DataOffset(int table, IReadOnlyList<OverlayMap> maps, IEnumerable<(int Start, int Bytes)> gaps, bool originalPools,
        OverlayLayout layout)
    {
        var preferB = originalPools && table is 1 or 3;
        var unit = layout.OffsetUnit;
        // A start must be a multiple of the directory's unit: round each gap's start up and keep what still fits.
        return gaps.Select(g => (Start: (g.Start + unit - 1) / unit * unit, End: g.Start + g.Bytes))
            .Where(g => g.End - g.Start >= maps[table].Bytes)
            .OrderBy(g => (g.Start >= layout.PoolBStart) == preferB ? 0 : 1).ThenBy(g => g.End - g.Start).ThenBy(g => g.Start)
            .Select(g => (int?)g.Start).FirstOrDefault();
    }

    /// <summary>Whether <paramref name="table"/> can go live now: its own copy fits, or on firmware 0.4 a VE's smallest zone does.</summary>
    public static bool CanLoad(int table, OverlayStatus status) => Place(table, status) is not null
        || (OverlayZones.SmallestZoneOf(table, status) is { } zone && Place(zone, status) is not null);

    /// <summary>A loaded VE still occupies its RAM after being switched off.</summary>
    public static OverlayMap? LoadedVe(OverlayStatus status) => status.Version == OverlayProtocol.VeVersion
        ? OverlayCatalogue.MapsV11.FirstOrDefault(map => map.Group == "VE" && status.Tables[map.Index].State != OverlayState.Free)
        : null;

    public static int LargestBlock(OverlayStatus status) => Gaps(status).Select(g => g.Bytes).DefaultIfEmpty().Max();

    public static int? FreeFirst(int table, OverlayStatus status) => OverlayCatalogue.ForAllocation(status.Version, status.Layout)
        .Where(m => m.Index != table && status.Tables[m.Index].State != OverlayState.Free && !status.Tables[m.Index].ViaZone).OrderBy(m => m.Bytes)
        .Where(m => Place(table, status with { Tables = status.Tables.Select((e, i) => i == m.Index
            ? new OverlayEntry(OverlayState.Free, 0, 0) : e).ToArray() }) is not null)
        .Select(m => (int?)m.Index).FirstOrDefault();

    private static IEnumerable<(int Start, int Bytes)> Gaps(OverlayStatus status, (int Start, int End)? extra = null, bool includeIndex = false)
    {
        var ranges = OverlayCatalogue.ForAllocation(status.Version, status.Layout)
            .Where(m => status.Tables[m.Index].State != OverlayState.Free && !status.Tables[m.Index].ViaZone)
            .Select(m => (Start: status.Tables[m.Index].Offset, End: status.Tables[m.Index].Offset + m.Bytes)).ToList();
        var layout = status.Layout;
        ranges.AddRange(status.Tables.Where(e => e.State != OverlayState.Free && !e.ViaZone).Select(e => RecordOffset(e, layout)).OfType<int>()
            .Select(at => (at, at + RecordBytes)));
        if (includeIndex || status.Tables.Any(e => e.State != OverlayState.Free && !e.ViaZone && e.DirectorySlot >= BaseSlots))
            ranges.Add((layout.LookupStart, layout.CopyEnd));
        if (extra is { } record) ranges.Add(record);
        foreach (var (start, end) in new[] { (0, layout.PoolAEnd), (layout.PoolBStart, layout.CopyEnd) })
        {
            var cursor = start;
            foreach (var range in ranges.Where(r => r.Start >= start && r.Start < end).OrderBy(r => r.Start))
            {
                if (range.Start > cursor) yield return (cursor, range.Start - cursor);
                cursor = Math.Max(cursor, range.End);
            }
            if (cursor < end) yield return (cursor, end - cursor);
        }
    }
}
