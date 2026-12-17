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
                     BoxA, BoxB, BoxX, BoxY, BoxStart, BoxBack,
                 })
        {
            box.ItemsSource = PadButtons.All;
            box.DisplayMemberPath = nameof(PadButtonOption.Label);
        }

        BoxA.SelectedItem = PadButtons.Resolve(Bindings.A, "A");
        BoxB.SelectedItem = PadButtons.Resolve(Bindings.B, "B");
        BoxX.SelectedItem = PadButtons.Resolve(Bindings.X, "X");
        BoxY.SelectedItem = PadButtons.Resolve(Bindings.Y, "Y");
        BoxStart.SelectedItem = PadButtons.Resolve(Bindings.Start, "Start");
        BoxBack.SelectedItem = PadButtons.Resolve(Bindings.Back, "Back");
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        Bindings = new ControlBindings
        {
            A = SelectedCode(BoxA),
            B = SelectedCode(BoxB),
            X = SelectedCode(BoxX),
            Y = SelectedCode(BoxY),
            Start = SelectedCode(BoxStart),
            Back = SelectedCode(BoxBack),
        };
        Bindings.Normalize();
        DialogResult = true;
    }

    private static string SelectedCode(System.Windows.Controls.ComboBox box) =>
        (box.SelectedItem as PadButtonOption)?.Code ?? "";

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
