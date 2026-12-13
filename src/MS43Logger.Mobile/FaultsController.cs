using MS43Logger.Core.Faults;
using MS43Logger.Core.LiveTuning;

namespace MS43Logger.Mobile;

/// <summary>One stored fault as the list shows it: the P-code, the path's name, and its state in words.</summary>
public sealed record FaultLine(string PCode, string Name, string Detail);

/// <summary>
/// The ECU's stored faults, read only, as the PC's Fault memory dialog reads them (DS2 command 06 between the logger's
/// polls). It never clears anything. States: nothing read yet, reading, a failed or refused read, no stored fault, or
/// the list oldest first.
/// </summary>
public sealed class FaultsController(Func<IDs2Line?> line)
{
    public bool IsReading { get; private set; }

    /// <summary>Why the last read gave nothing; null when it worked.</summary>
    public string? Problem { get; private set; }

    public IReadOnlyList<FaultLine> Faults { get; private set; } = [];

    /// <summary>The task queues' overflow flags in words; null until a read has given them.</summary>
    public string? Queues { get; private set; }

    public bool HasRead { get; private set; }

    /// <summary>When the list was read, for "read at 22:25".</summary>
    public DateTimeOffset? ReadAt { get; private set; }

    public string Summary => IsReading ? "Reading the fault memory…"
        : Problem is not null ? Problem
        : !HasRead ? "Nothing read yet."
        : Faults.Count == 0 ? "No stored faults."
        : Faults.Count == 1 ? "1 stored fault." : $"{Faults.Count} stored faults, oldest first.";

    public event EventHandler? Changed;

    public async Task ReadAsync()
    {
        if (IsReading) return;
        if (line() is not { } ds2)
        {
            HasRead = true;
            (Faults, Problem, Queues) = ([], "Connect to the car to read its fault memory.", null);
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        IsReading = true;
        Queues = null;                                       // a line from the read before must not look current
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            var (faults, queues) = await Task.Run(() => (FaultMemory.ReadStored(ds2), FaultMemory.ReadQueueOverflows(ds2)));
            Faults = faults.Select(Line).ToArray();
            Problem = null;
            Queues = QueueText(queues);
            ReadAt = DateTimeOffset.Now;
        }
        catch (NotSupportedException error)
        {
            (Faults, Problem, Queues) = ([], error.Message, null);
        }
        catch (Exception error)                              // a timeout, a refusal, a garbled frame, or the link closing mid-read
        {
            (Faults, Problem, Queues) = ([], $"The fault memory could not be read: {error.Message.TrimEnd('.')}. Try again.", null);
        }
        finally
        {
            HasRead = true;
            IsReading = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static string QueueText(IReadOnlyList<int> queues) => queues.Count switch
    {
        0 => "Task queues since key-on: no overflow.",
        1 => $"Task queues since key-on: queue {queues[0]} overflowed, the ECU ran out of CPU time.",
        _ => $"Task queues since key-on: queues {string.Join(" and ", queues)} overflowed, the ECU ran out of CPU time.",
    };

    internal static FaultLine Line(EcuFault fault)
    {
        var parts = new List<string> { fault.TypeText, fault.Present ? "present now" : "not present now" };
        if (fault.Sporadic) parts.Add("sporadic");
        parts.Add($"frequency count {fault.Frequency}");
        if (fault.Mil) parts.Add("turns on the engine light");
        return new FaultLine(fault.PCode, fault.Label, string.Join(" · ", parts));
    }
}
