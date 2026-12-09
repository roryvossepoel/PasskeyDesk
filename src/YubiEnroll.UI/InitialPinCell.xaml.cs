using System.Windows.Controls;

namespace YubiEnroll.UI;

public partial class InitialPinCell : UserControl
{
    public InitialPinCell() => InitializeComponent();
    internal static void HidePin() => HoldPinButton.HidePin();
}
