namespace MS43Logger.Core.LiveTuning;

/// <summary>Whether the app can change the ECU's slot now, and what its pages say about it.</summary>
public static class SlotChange
{
    /// <summary>A change is offered: the ECU takes one from the app, and nothing live stands in its way.</summary>
    public static bool CanSelect(MapSwitchInfo? mapSwitch, OverlayStatus? status) =>
        mapSwitch is { SupportsSelect: true } && status is not null && !HasLiveEdits(status) && !(mapSwitch.IsBench && status.Running);

    public static string Hint(MapSwitchInfo? mapSwitch, OverlayStatus? status) => mapSwitch switch
    {
        null => string.Empty,
        _ when status is not null && HasLiveEdits(status) => "Revert live edits before switching slots.",
        { IsBench: true } => "Diagnostic selector (6D 0D): isolated bench only, engine stopped.",
        { SupportsSelect: true } => "Release the pedal to switch. The ECU starts again in the slot in use.",
        _ => "Switch slots on the car; the app reloads the active slot automatically.",
    };

    private static bool HasLiveEdits(OverlayStatus status) =>
        status.Tables.Any(entry => entry.State != OverlayState.Free) || status.Limiter is { Confirmed: true };
}
