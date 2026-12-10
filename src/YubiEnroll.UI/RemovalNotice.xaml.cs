using System.Windows;
using System.Windows.Controls;

namespace YubiEnroll.UI;

public partial class RemovalNotice : UserControl
{
    public RemovalNotice() => InitializeComponent();

    internal void ShowResult(string detail, bool partial = false)
    {
        Tag = partial ? "Warning" : null;
        CheckIcon.Visibility = partial ? Visibility.Collapsed : Visibility.Visible;
        WarningIcon.Visibility = partial ? Visibility.Visible : Visibility.Collapsed;
        HeadingText.Text = partial ? "Entra registration removed. YubiKey removal unverified." : "Passkey successfully removed";
        DetailText.Text = detail;
        Visibility = Visibility.Visible;
    }

    internal void Clear()
    {
        Visibility = Visibility.Collapsed;
        HeadingText.Text = DetailText.Text = "";
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e) => Clear();
}
