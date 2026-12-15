using System.Windows;
using SharpMind.Arcade.Core;

namespace SharpMind.Arcade;

public partial class ControlsWindow : Window
{
    public ControlBindings Bindings { get; private set; }

    public ControlsWindow(ControlBindings current)
    {
        InitializeComponent();
        Bindings = current.Clone();
        Bindings.Normalize();

        foreach (System.Windows.Controls.ComboBox box in new[]
                 {
                     BoxA, BoxB, BoxX, BoxY, BoxStart, BoxBack,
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
        BoxBack.SelectedItem = KeyOptions.Resolve(Bindings.Back);
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        Bindings = new ControlBindings
        {
            A = (BoxA.SelectedItem as KeyOption)?.Code ?? "",
            B = (BoxB.SelectedItem as KeyOption)?.Code ?? "",
            X = (BoxX.SelectedItem as KeyOption)?.Code ?? "",
            Y = (BoxY.SelectedItem as KeyOption)?.Code ?? "",
            Start = (BoxStart.SelectedItem as KeyOption)?.Code ?? "",
            Back = (BoxBack.SelectedItem as KeyOption)?.Code ?? "",
        };
        Bindings.Normalize();
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
