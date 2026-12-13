using System.Globalization;
using MS43Logger.Core.LiveTuning;
using MS43Logger.Core.Tuning;

namespace MS43Logger.Mobile;

/// <summary>
/// One field of a settings group on the live page: a switch with its choices, or a value typed or stepped. Every change
/// goes through the page's history, as on the PC's Fun tab; nothing reaches the ECU before Send.
/// </summary>
public sealed class FieldEditor
{
    private readonly CalibrationDocument _document;
    private readonly EditHistory _history;

    internal FieldEditor(CalibrationDocument document, EditHistory history, string label, XdfConstant constant, XdfCatalog catalog)
    {
        _document = document;
        _history = history;
        Label = label;
        Constant = constant;
        Choices = catalog.Choices(constant, OverlayProtocol.IsCurrent(document.Image.Bytes))?.ToArray();
    }

    public string Label { get; }

    public XdfConstant Constant { get; }

    public string Description => Constant.Description;

    public string Units => Constant.Units is { Length: > 0 } units && units != "-" ? units : string.Empty;

    /// <summary>The switch's choices, value and label; null for a value.</summary>
    public IReadOnlyList<(long Value, string Label)>? Choices { get; }

    public bool IsSwitch => Choices is not null;

    /// <summary>The last refusal or warning, in a sentence; null after a clean change.</summary>
    public string? Message { get; private set; }

    public ConstantValue Current => _document.Reader.ReadConstant(Constant);

    /// <summary>The value as shown, with its unit.</summary>
    public string ReadingText => Units.Length > 0 ? $"{Current.Display} {Units}" : Current.Display;

    /// <summary>The chosen switch position's index in <see cref="Choices"/>, or -1 when the byte holds no named one.</summary>
    public int ChoiceIndex => Choices is { } choices ? Array.FindIndex(choices.ToArray(), c => c.Value == Current.Raw) : -1;

    public bool Choose(int index)
    {
        if (Choices is not { } choices || index < 0 || index >= choices.Count) return false;
        var choice = choices[index];
        return Write(() => TableEdits.SetConstantRaw(_document, Constant, choice.Value), $"Set {Constant.Title} to {choice.Label}");
    }

    /// <summary>Stores a typed value, snapped to the nearest one the ECU can hold.</summary>
    public bool Apply(string input)
    {
        if (!double.TryParse((input ?? string.Empty).Trim().Replace('−', '-').Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            Message = $"'{input}' is not a number.";
            return false;
        }

        return Write(() => TableEdits.SetConstant(_document, Constant, value), $"Set {Constant.Title} to {value.ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>One raw step up (a higher value) or down, written at once.</summary>
    public bool StepBy(int rawSteps)
    {
        if (rawSteps == 0) return false;
        var codec = _document.Reader.Codec;
        var current = Current;
        var bits = Math.Clamp(Constant.Data.ElementBits, 1, 32);
        var (min, max) = Constant.Data.Signed ? (-(1L << (bits - 1)), (1L << (bits - 1)) - 1) : (0L, (1L << bits) - 1);
        var rises = current.Raw < max
            ? codec.ToPhysical(Constant.Math, current.Raw + 1) >= current.Physical
            : codec.ToPhysical(Constant.Math, current.Raw - 1) <= current.Physical;
        var target = Math.Clamp(current.Raw + (rises ? rawSteps : -rawSteps), min, max);
        return target != current.Raw && Write(() => TableEdits.SetConstantRaw(_document, Constant, target), $"Step {Constant.Title}");
    }

    private bool Write(Func<EditPlan> plan, string label)
    {
        try
        {
            var edit = plan();
            _history.Apply(edit, label);
            Message = edit.Warnings.Count > 0 ? string.Join(" ", edit.Warnings)
                : edit.Changes.Count == 0 ? "Nothing changed: it already holds that value." : null;
            return edit.Changes.Count > 0;
        }
        catch (EditRefusedException error)
        {
            Message = error.Message;
            return false;
        }
    }
}
