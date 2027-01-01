using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace MS43Logger.AvaloniaApp.Controls;

/// <summary>
/// "Slot 1", "Slot 2", "Slot 3" as a segmented control (design system 5.4). It lights the slot it is told and reports a
/// press; whether the slot changes is its owner's business, since the ECU can refuse one.
/// </summary>
public sealed class SlotPicker : Border
{
    public static readonly StyledProperty<int> SlotProperty = AvaloniaProperty.Register<SlotPicker, int>(nameof(Slot), 1);

    private readonly ToggleButton[] _slots = new ToggleButton[3];

    public SlotPicker()
    {
        Classes.Add("seg");
        var row = new FlexRow { Spacing = 2 };
        for (var i = 0; i < _slots.Length; i++)
        {
            var slot = i + 1;
            var button = new ToggleButton
            {
                Classes = { "seg" },
                Content = $"Slot {slot}",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            AutomationProperties.SetName(button, $"Slot {slot}");
            button.Click += (_, _) =>
            {
                Show();
                Picked?.Invoke(this, slot);
            };
            row.Children.Add(_slots[i] = button);
        }

        Child = row;
        Show();
    }

    /// <summary>A slot was pressed, the lit one included.</summary>
    public event EventHandler<int>? Picked;

    /// <summary>The slot that is lit, 1 to 3.</summary>
    public int Slot { get => GetValue(SlotProperty); set => SetValue(SlotProperty, value); }

    protected override Type StyleKeyOverride => typeof(Border);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SlotProperty)
        {
            Show();
        }
    }

    private void Show()
    {
        for (var i = 0; i < _slots.Length; i++)
        {
            _slots[i]?.SetCurrentValue(ToggleButton.IsCheckedProperty, Slot == i + 1);
        }
    }
}
