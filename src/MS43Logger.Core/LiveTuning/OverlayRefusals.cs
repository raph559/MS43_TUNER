namespace MS43Logger.Core.LiveTuning;

/// <summary>What the overlay's refusals mean, in words that end a sentence.</summary>
public static class OverlayRefusals
{
    public static string Of(OverlayReason reason) => reason switch
    {
        OverlayReason.NotRunning => "the engine is not running",
        OverlayReason.TableOn => "the map is on",
        OverlayReason.NotLoaded => "the map is not in the ECU",
        OverlayReason.Integrity => "the complete table did not match its expected content (readback or CRC-32 failed)",
        OverlayReason.Leaner => "a λ cell is leaner than flashed",
        OverlayReason.EditLimit => "a cell exceeds the firmware's limit relative to flashed values",
        OverlayReason.Session => "the ECU's editing session changed; reconnect before sending another edit",
        OverlayReason.Revision => "the ECU has a different map revision; refresh before sending another edit",
        OverlayReason.Overlap or OverlayReason.Range => "it does not fit in the ECU's copy area or is out of range",
        OverlayReason.Busy => "the pedal still follows the slot before; release it, then send again",
        _ => reason.ToString(),
    };

    /// <summary>Why the ECU kept its slot.</summary>
    public static string OfSlotChange(OverlayReason reason) => reason switch
    {
        OverlayReason.Range => "it is already the active slot",
        OverlayReason.TableOn => "revert the live edits first",
        OverlayReason.Pedal => "release the accelerator pedal",
        OverlayReason.Busy => "a slot menu, cruise control, a launch feature, pops, a blip or a rev cut is active",
        OverlayReason.Fuel => "that slot is for another fuel; stop the engine first",
        OverlayReason.RpmLimit => "the engine is at that slot's rpm limit or above it; let the rpm drop first",
        OverlayReason.NoSlots => "the calibration in the ECU has no slots 2 and 3 for this firmware; write the complete bin",
        _ => Of(reason),
    };
}
