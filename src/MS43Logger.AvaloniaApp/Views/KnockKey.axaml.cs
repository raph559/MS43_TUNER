using Avalonia.Controls;
using Avalonia.Interactivity;

namespace MS43Logger.AvaloniaApp.Views;

public partial class KnockKey : UserControl
{
    public KnockKey() => InitializeComponent();

    private void Clear_Click(object? sender, RoutedEventArgs e) => (DataContext as LiveCursorController)?.Knock?.Clear();
}
