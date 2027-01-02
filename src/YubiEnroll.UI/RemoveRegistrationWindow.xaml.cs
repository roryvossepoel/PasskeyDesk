using System.Windows;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class RemoveRegistrationWindow : Window
{
    public RemoveRegistrationWindow(Window owner, Provider tenant, UserCandidate user, RegisteredCredential registration, string dateLine, ResetKey? match = null)
    {
        InitializeComponent();
        Owner = owner;
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
        KeyName.Text = registration.Name;
        KeyModel.Text = registration.Model;
        DatesLabel.Text = dateLine;
        Account.Content = MainWindow.AccountDetails(tenant, user);
        UserId.Text = user.Id;
        RegistrationId.Text = registration.Id;
        if (match != null)
        {
            RemoveLocal.Visibility = Visibility.Visible;
            LocalKey.Text = $"FIDO PIN · {match.Label}";
        }
    }

    private void OptionChanged(object sender, RoutedEventArgs e)
    {
        if (ConfirmPin == null) return;
        var both = RemoveLocal.IsChecked == true;
        RemovalHeading.Text = both
            ? "Remove from Entra and this YubiKey?"
            : "Remove this registration from Entra?";
        Title = both ? "Remove from Entra and YubiKey" : "Remove registration";
        LocalConfirmation.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        RemovalNotice.Text = both
            ? "The app will verify the passkey, remove the Entra registration, then remove the matching passkey from this key. Other passkeys and the PIN stay unchanged."
            : "This passkey will no longer work for this account. The YubiKey, its PIN and its other passkeys stay unchanged.";
        if (!both) ConfirmPin.Clear();
        using var secret = ConfirmPin.SecurePassword;
        RemoveAction.IsEnabled = !both || secret.Length > 0;
        RemoveAction.Content = both ? "Remove from both" : "Remove";
    }

    private void Remove_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
