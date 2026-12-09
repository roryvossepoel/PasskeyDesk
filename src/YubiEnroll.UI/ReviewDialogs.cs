using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class MainWindow
{
    private Window ReviewWindow(string title, double width = 680)
    {
        return new Window { Owner = this, Title = title, Width = Math.Min(width, SystemParameters.WorkArea.Width),
            Height = Math.Min(600, SystemParameters.WorkArea.Height), MinHeight = 350, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = FontFamily, FontSize = 14, Background = Background, Foreground = Foreground, Icon = Icon };
    }
    private static TextBlock ReviewText(string text, double size = 14) => new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) };
    internal bool? ChoosePinExport(string title)
    {
        var dialog = ReviewWindow(title, 460);
        dialog.MinHeight = 0;
        dialog.SizeToContent = SizeToContent.Height;
        dialog.ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(24) };
        dialog.Content = body;
        var pins = new CheckBox { Content = "Include PINs", IsChecked = false, Margin = new Thickness(0, 0, 0, 8) };
        body.Children.Add(pins);
        var notice = ReviewText("");
        void UpdateNotice()
        {
            var include = pins.IsChecked == true;
            notice.Text = include ? "Anyone who opens this CSV can read the exported PINs." : "The CSV will not contain a PIN column.";
            notice.Foreground = include ? Brushes.Firebrick : (Brush)FindResource("Muted");
        }
        pins.Checked += (_, _) => UpdateNotice();
        pins.Unchecked += (_, _) => UpdateNotice();
        UpdateNotice();
        body.Children.Add(notice);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var save = new Button { Content = "Choose file…", IsDefault = true, Style = (Style)FindResource("PrimaryButton") };
        save.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        body.Children.Add(buttons);
        return dialog.ShowDialog() == true ? pins.IsChecked == true : null;
    }

    private bool ConfirmResetRegistration(Provider tenant, ResetKey target, UserCandidate user)
    {
        var dialog = ReviewWindow("Reset and register YubiKey", 515);
        dialog.MinHeight = 0;
        dialog.SizeToContent = SizeToContent.Height;
        var body = new StackPanel { Margin = new Thickness(24) };
        dialog.Content = body;
        body.Children.Add(ReviewText($"Reset {target.Model} · serial {target.Serial}?", 18));
        dialog.ResizeMode = ResizeMode.NoResize;
        body.Children.Add(ReviewText($"{tenant.Name} · {user.DisplayName}\\n{(string.IsNullOrWhiteSpace(user.UserPrincipalName) ? user.Id : user.UserPrincipalName)}"));
        var warning = ReviewText("This permanently erases all FIDO passkeys and the PIN on this key before registering it for this account.");
        warning.Foreground = Brushes.Firebrick;
        body.Children.Add(warning);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var confirm = new Button { Content = "Reset and register", Style = (Style)FindResource("DangerButton") };
        confirm.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(cancel); buttons.Children.Add(confirm); body.Children.Add(buttons);
        dialog.ContentRendered += (_, _) => cancel.Focus();
        return dialog.ShowDialog() == true;
    }
}
