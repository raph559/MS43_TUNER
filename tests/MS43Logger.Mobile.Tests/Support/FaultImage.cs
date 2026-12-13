using MS43Logger.Core.Faults;

namespace MS43Logger.Mobile.Tests;

/// <summary>
/// Puts an MS43X001 fault memory into a made-up 512 KiB image, where the test ECU reads it: the path descriptors the
/// layout check looks at, the count, the stored list and each stored path's state record.
/// </summary>
internal static class FaultImage
{
    /// <summary>Status: bits 0-3 the type, 5 stored, 6 present now, 7 sporadic.</summary>
    public static void Put(byte[] image, params (int Path, byte Status, byte Frequency)[] stored)
    {
        var paths = FaultPaths.All;
        for (var p = 0; p < paths.Count; p++) image[(FaultMemory.DescriptorsAddress & 0x7FFFF) + 22 * p] = paths[p].Ds2Code;
        image[FaultMemory.StoredCountAddress & 0x7FFFF] = (byte)stored.Length;
        for (var i = 0; i < stored.Length; i++)
        {
            image[(FaultMemory.StoredListAddress & 0x7FFFF) + i] = (byte)stored[i].Path;
            var record = (FaultMemory.RecordsAddress & 0x7FFFF) + FaultMemory.RecordSize * stored[i].Path;
            image[record] = stored[i].Status;
            image[record + 2] = stored[i].Frequency;
        }
    }
}
