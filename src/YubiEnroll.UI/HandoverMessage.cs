using System.Windows;
using System.Windows.Controls;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class MainWindow
{

    private bool SingleHandoverAvailable => _receiptSuccess && _receiptPin != null &&
        _receipt is { Adding: false, Profile.RandomPin: true };
    private bool BatchHandoverAvailable => _batchPolicy?.RandomPin == true &&
        _batch?.Current is { Status: IssueStatus.Registered, GeneratedPin: not null };

    private void CopyHandover_Click(object sender, RoutedEventArgs e) => CreateHandoverDialog(sender)?.ShowDialog();

    private Window? CreateHandoverDialog(object sender)
    {
        UserCandidate user;
        string serial, pin;
        ProfileSetup profile;
        if (sender == BatchReceipt && BatchHandoverAvailable && _batchPolicy is { } batchProfile && _batch?.Current is { Status: IssueStatus.Registered, GeneratedPin: string batchPin } row)
            (user, serial, pin, profile) = (row.User, row.Serial, batchPin, batchProfile);
        else if (sender == SingleReceipt && SingleHandoverAvailable && _receipt is { Adding: false } r && _receiptPin != null)
            (user, serial, pin, profile) = (r.User, r.Key.Serial, _receiptPin, r.Profile);
        else return null;

        var handover = HandoverMessage.Render(profile, _policy, _localPreferences, user.DisplayName,
            user.UserPrincipalName, serial, pin);
        var dialog = ReviewWindow("Handover message");
        var panel = new DockPanel { Margin = new Thickness(20) };
        dialog.Content = panel;
        var fields = new StackPanel();
        DockPanel.SetDock(fields, Dock.Top);
        panel.Children.Add(fields);
        fields.Children.Add(new TextBlock { Text = "To" });
        var recipient = new TextBox { Text = user.Email };
        fields.Children.Add(recipient);
        fields.Children.Add(new TextBlock { Text = "Subject", Margin = new Thickness(0, 10, 0, 0) });
        var subject = new TextBox { Name = "HandoverSubject", Text = handover.Subject };
        fields.Children.Add(subject);
        fields.Children.Add(new TextBlock { Text = "Message", Margin = new Thickness(0, 10, 0, 0) });
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        var body = new TextBox { Name = "HandoverBody", Text = handover.Message, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
        panel.Children.Add(body);
        var copy = new Button { Content = "Copy message" };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(body.Text); copy.Content = "Copied"; }
            catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "Clipboard busy · Retry"; }
        };
        body.TextChanged += (_, _) => copy.Content = "Copy message";
        var email = new Button { Content = "Open email draft…", Margin = new Thickness(8, 0, 0, 0) };
        email.Click += (_, _) =>
        {
            var url = HandoverMessage.EmailDraft(recipient.Text, subject.Text, body.Text);
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            { MessageBox.Show(dialog, "Could not open your email app. Use Copy message to copy the text.", "Handover message"); }
        };
        buttons.Children.Add(copy);
        buttons.Children.Add(email);
        return dialog;
    }
}
