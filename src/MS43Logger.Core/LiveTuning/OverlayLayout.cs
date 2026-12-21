namespace MS43Logger.Core.LiveTuning;

/// <summary>
/// Where an overlay keeps its live copies. Logical offsets below <see cref="PoolBStart"/> are pool A (external RAM), then
/// pool B (XRAM, 228 bytes, with the overflow records and the lookup index at its end). The directory stores a start as
/// offset / <see cref="OffsetUnit"/> in one byte.
/// </summary>
/// <param name="PoolAEnd">Where allocations in pool A end; the raw storage ends at <paramref name="PoolAStorageEnd"/>.</param>
public sealed record OverlayLayout(int PoolAAddress, int PoolAEnd, int PoolAStorageEnd, int PoolBStart, int OffsetUnit, int Budget,
    int LookupBytes = OverlayMemory.LookupBytes)
{
    /// <summary>V5 to V11.0: pool A at 041D00, allocations up to logical 668, starts as offset/4.</summary>
    public static readonly OverlayLayout Standard = new(0x41D00, OverlayMemory.PoolAEnd, OverlayMemory.PoolBStart,
        OverlayMemory.PoolBStart, 4, OverlayMemory.Budget, 20);

    /// <summary>V11.1: one 1036-byte block at 041B90 (the 8 KiB unit's unused second-CAN RAM joined to it), B behind it
    /// at logical 1040, starts as offset/8, and a 24-byte lookup index for 183 tables.</summary>
    public static readonly OverlayLayout V111 = new(0x41B90, 1036, 1036, 1040, 8, 1264, 24);

    /// <summary>V11.2 (firmware 0.6): V11.1's 1,264-byte pools with a 28-byte lookup index for 198 tables.</summary>
    public static readonly OverlayLayout V112 = new(0x41B90, 1036, 1036, 1040, 8, 1264, 28);

    /// <summary>Whether this layout supports 4-tier sparse VE zones (V11.1 and V11.2).</summary>
    public bool HasZones => PoolAEnd >= 1036;

    /// <summary>The logical end of pool B.</summary>
    public int CopyEnd => PoolBStart + OverlayMemory.PoolBBytes;

    /// <summary>Where the live-map lookup index starts: at the end of pool B.</summary>
    public int LookupStart => CopyEnd - LookupBytes;

    /// <summary>How many 512-byte VE maps pool A can hold at once.</summary>
    public int VeCapacity => PoolAEnd / 512;

    /// <summary>The logical place of an overflow directory record (slot 5 on) in pool B.</summary>
    public int RecordOffset(int slot) => PoolBStart + 4 * (slot - OverlayMemory.BaseSlots);

    public static OverlayLayout For(OverlayHeader? header) => header switch
    {
        { Version: OverlayProtocol.VeVersion, Minor: 2 } => V112,
        { Version: OverlayProtocol.VeVersion, Minor: 1 } => V111,
        _ => Standard,
    };
}
