namespace MS43Logger.Core.LiveTuning;

/// <summary>
/// Firmware 0.4's multi-size VE zones (patches/live_overlay_v04_ve.inc). A VE of 16 x 16 words is 16 squares of 4 x 4
/// cells. Each VE has four size tiers (<see cref="Tiers"/>: 2, 4, 6 or 8 squares = 80, 144, 208 or 272 bytes): the slots
/// first (32 bytes each, a square's 4 rows of 4 little-endian words), then the 16-byte square index, holding its slot or
/// FFh for the flash. The firmware reads Full > 8 > 6 > 4 > 2 > Flash.
/// </summary>
public static class OverlayZones
{
    public const int First = 151, VeFirst = 143, VeCount = 8, TierCount = 4, Count = VeCount * TierCount;
    public static readonly int[] Tiers = [2, 4, 6, 8];
    public const int MaxSlots = 8, MaxBytes = 272;
    private const int SquareBytes = 32;

    public static int BytesForSlots(int slots) => slots * SquareBytes + 16;

    public static int IndexAt(int slots) => slots * SquareBytes;

    public static int ZoneId(int ve, int tier)
    {
        if (!IsVe(ve)) throw new ArgumentOutOfRangeException(nameof(ve));
        if ((uint)tier >= TierCount) throw new ArgumentOutOfRangeException(nameof(tier));
        return First + (ve - VeFirst) * TierCount + tier;
    }

    public static bool IsZone(int table) => table is >= First and < First + Count;

    public static bool IsVe(int table) => table is >= VeFirst and < VeFirst + VeCount;

    /// <summary>The VE a zone belongs to.</summary>
    public static int VeOf(int zone) => IsZone(zone)
        ? VeFirst + (zone - First) / TierCount
        : throw new ArgumentOutOfRangeException(nameof(zone));

    public static int TierOf(int zone) => IsZone(zone)
        ? (zone - First) % TierCount
        : throw new ArgumentOutOfRangeException(nameof(zone));

    public static int SlotsOf(int zone) => Tiers[TierOf(zone)];

    public static int BytesOf(int zone) => BytesForSlots(SlotsOf(zone));

    public static bool HasZones(OverlayStatus status) =>
        status.Layout == OverlayLayout.V111 && status.Tables.Count >= First + Count;

    public static int? SmallestZoneOf(int table, OverlayStatus status) =>
        HasZones(status) && IsVe(table) ? ZoneId(table, 0) : null;

    /// <summary>Allocated zones of <paramref name="ve"/>, highest priority tier first (8 > 6 > 4 > 2).</summary>
    public static IReadOnlyList<int> ActiveZonesOf(int ve, OverlayStatus raw)
    {
        if (!HasZones(raw) || !IsVe(ve)) return Array.Empty<int>();
        var list = new List<int>();
        for (var t = TierCount - 1; t >= 0; t--)
        {
            var id = ZoneId(ve, t);
            if (raw.Tables[id].State != OverlayState.Free) list.Add(id);
        }
        return list;
    }

    public static int? ActiveZoneOf(int ve, OverlayStatus raw)
    {
        var zones = ActiveZonesOf(ve, raw);
        return zones.Count > 0 ? zones[0] : null;
    }

    /// <summary>Smallest zone tier (0..3) fitting <paramref name="changedSquares"/> squares, or null when > 8 need Full.</summary>
    public static int? TierForSquares(int changedSquares) => changedSquares switch
    {
        <= 2 => 0,
        <= 4 => 1,
        <= 6 => 2,
        <= 8 => 3,
        _ => null,
    };

    /// <summary>The squares where <paramref name="copy"/> differs from <paramref name="flash"/> (both 512 bytes).</summary>
    public static IReadOnlyList<int> ChangedSquares(ReadOnlySpan<byte> copy, ReadOnlySpan<byte> flash)
    {
        var squares = new List<int>();
        for (var square = 0; square < 16; square++)
            for (var r = 0; r < 4; r++)
                if (!copy.Slice(CellByte(square, r, 0), 8).SequenceEqual(flash.Slice(CellByte(square, r, 0), 8)))
                {
                    squares.Add(square);
                    break;
                }
        return squares;
    }

    /// <summary>The 512 bytes a zone makes of the flash.</summary>
    public static byte[] Expand(ReadOnlySpan<byte> raw, ReadOnlySpan<byte> flash)
    {
        if (raw.Length < 16 || (raw.Length - 16) % SquareBytes != 0)
            throw new ArgumentException("Invalid zone length.", nameof(raw));
        var slots = (raw.Length - 16) / SquareBytes;
        if (!Tiers.Contains(slots) || flash.Length != 512)
            throw new ArgumentException("Zone must be 80, 144, 208 or 272 bytes over a 512-byte VE.");
        var indexAt = IndexAt(slots);
        var ve = flash.ToArray();
        for (var square = 0; square < 16; square++)
        {
            var slot = raw[indexAt + square];
            if (slot >= slots) continue;
            for (var r = 0; r < 4; r++)
                raw.Slice(slot * SquareBytes + r * 8, 8).CopyTo(ve.AsSpan(CellByte(square, r, 0)));
        }
        return ve;
    }

    /// <summary>
    /// The zone bytes for <paramref name="copy"/> in a <paramref name="slots"/>-slot zone, keeping each square's slot from
    /// <paramref name="current"/> when same-sized so a resend patches only what changed. A square may only take a slot
    /// unused in <paramref name="current"/> so the firmware never reads one square through another's data while patching.
    /// Null when more than <paramref name="slots"/> squares differ.
    /// </summary>
    public static (byte[]? Step, byte[] Final)? Encode(ReadOnlySpan<byte> copy, ReadOnlySpan<byte> flash, byte[]? current, int slots = MaxSlots)
    {
        if (!Tiers.Contains(slots)) throw new ArgumentOutOfRangeException(nameof(slots));
        var squares = ChangedSquares(copy, flash);
        if (squares.Count > slots) return null;
        var indexAt = IndexAt(slots);
        var bytes = BytesForSlots(slots);
        var before = current is not null && current.Length == bytes ? current : Empty(slots);
        var slotOf = new int[16];
        for (var s = 0; s < 16; s++) slotOf[s] = before[indexAt + s] < slots ? before[indexAt + s] : -1;
        var freeNow = Enumerable.Range(0, slots).Where(slot => !Enumerable.Range(0, 16).Any(s => slotOf[s] == slot)).ToList();
        byte[]? step = null;
        var newcomers = squares.Where(s => slotOf[s] < 0).ToList();
        if (newcomers.Count > freeNow.Count)
        {
            // Drop the squares that went back to flash first; their slots are free for the newcomers afterwards.
            step = before.ToArray();
            for (var s = 0; s < 16; s++)
                if (slotOf[s] >= 0 && !squares.Contains(s)) { step[indexAt + s] = 0xFF; slotOf[s] = -1; }
            freeNow = Enumerable.Range(0, slots).Where(slot => !Enumerable.Range(0, 16).Any(s => slotOf[s] == slot)).ToList();
        }
        var raw = (step ?? before).ToArray();
        for (var s = 0; s < 16; s++)
            if (slotOf[s] >= 0 && !squares.Contains(s)) raw[indexAt + s] = 0xFF;
        foreach (var s in newcomers)
        {
            slotOf[s] = freeNow[0];
            freeNow.RemoveAt(0);
        }
        foreach (var s in squares)
        {
            raw[indexAt + s] = (byte)slotOf[s];
            for (var r = 0; r < 4; r++)
                copy.Slice(CellByte(s, r, 0), 8).CopyTo(raw.AsSpan(slotOf[s] * SquareBytes + r * 8));
        }
        return (step, raw);
    }

    /// <summary>A zone with no square: every cell from the flash.</summary>
    public static byte[] Empty(int slots = MaxSlots)
    {
        if (!Tiers.Contains(slots)) throw new ArgumentOutOfRangeException(nameof(slots));
        var raw = new byte[BytesForSlots(slots)];
        raw.AsSpan(IndexAt(slots)).Fill(0xFF);
        return raw;
    }

    private static int CellByte(int square, int row, int column) => 2 * (((square >> 2) * 4 + row) * 16 + (square & 3) * 4 + column);
}
