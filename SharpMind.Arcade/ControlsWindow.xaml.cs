using System.Windows;
using SharpMind.Arcade.Core;

namespace SharpMind.Arcade;

public partial class ControlsWindow : Window
{
    public KeyBindings Bindings { get; private set; }

    public ControlsWindow(KeyBindings current)
    {
        InitializeComponent();
        Bindings = current.Clone();
        Bindings.Normalize();

        foreach (System.Windows.Controls.ComboBox box in new[]
                 {
                     BoxA, BoxB, BoxX, BoxY, BoxStart,
                 })
        {
            box.ItemsSource = KeyOptions.All;
            box.DisplayMemberPath = nameof(KeyOption.Label);
        }

        BoxA.SelectedItem = KeyOptions.Resolve(Bindings.A);
        BoxB.SelectedItem = KeyOptions.Resolve(Bindings.B);
        BoxX.SelectedItem = KeyOptions.Resolve(Bindings.X);
        BoxY.SelectedItem = KeyOptions.Resolve(Bindings.Y);
        BoxStart.SelectedItem = KeyOptions.Resolve(Bindings.Start);
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        Bindings = new KeyBindings
        {
            A = SelectedCode(BoxA),
            B = SelectedCode(BoxB),
            X = SelectedCode(BoxX),
            Y = SelectedCode(BoxY),
            Start = SelectedCode(BoxStart),
        };
        Bindings.Normalize();
        DialogResult = true;
    }

    private static string SelectedCode(System.Windows.Controls.ComboBox box) =>
        (box.SelectedItem as KeyOption)?.Code ?? "";

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
