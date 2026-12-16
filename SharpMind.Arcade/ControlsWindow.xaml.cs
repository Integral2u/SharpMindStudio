using System.Windows;
using System.Windows.Media;
using SharpMind.Arcade.Core;

namespace SharpMind.Arcade;

public partial class ControlsWindow : Window
{
    public ControlBindings Bindings { get; private set; }

    public ControlsWindow(ControlBindings current, bool padConnected = false)
    {
        InitializeComponent();
        Bindings = current.Clone();
        Bindings.Normalize();
        if (padConnected)
        {
            PadState.Text = "CONTROLLER: CONNECTED";
            PadState.Foreground = new SolidColorBrush(Color.FromRgb(0x86, 0xE6, 0x3C));
        }
        else
        {
            PadState.Text = "NO XINPUT CONTROLLER DETECTED. SET THIRD-PARTY PADS TO XINPUT MODE.";
            PadState.Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x81, 0x94));
        }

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
        Bindings = new ControlBindings
        {
            A = (BoxA.SelectedItem as KeyOption)?.Code ?? "",
            B = (BoxB.SelectedItem as KeyOption)?.Code ?? "",
            X = (BoxX.SelectedItem as KeyOption)?.Code ?? "",
            Y = (BoxY.SelectedItem as KeyOption)?.Code ?? "",
            Start = (BoxStart.SelectedItem as KeyOption)?.Code ?? "",
        };
        Bindings.Normalize();
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
