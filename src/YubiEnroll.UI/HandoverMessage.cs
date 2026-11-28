using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

internal static class HandoverMessage
{
    internal const string Default = "Hello {DisplayName},\r\n\r\nYour YubiKey (serial {SerialNumber}) has been registered for {UserPrincipalName}.\r\n{PinLabel}: {Pin}\r\n{PinChangeInstruction}";
    internal static string Template(DeskPolicy? policy, AppPreferences? local) =>
        policy?.HandoverTemplate ?? local?.HandoverTemplate ?? Default;

    internal static string PinLabel(bool change) => change ? "Temporary PIN" : "PIN";

    internal static string Format(string template, string name, string upn, string serial, string pin, bool change) =>
        Regex.Replace(template, @"\{(?:DisplayName|UserPrincipalName|SerialNumber|PinLabel|Pin|InitialPin|PinChangeInstruction)\}", m => m.Value switch
        {
            "{DisplayName}" => string.IsNullOrWhiteSpace(name) ? upn : name,
            "{UserPrincipalName}" => upn,
            "{SerialNumber}" => serial,
            "{Pin}" or "{InitialPin}" => pin,
            "{PinLabel}" => PinLabel(change),
            _ => change ? "Change your PIN on first use." : ""
        }).Trim();
}

public partial class MainWindow
{

    private bool SingleHandoverAvailable => _receiptSuccess && _receiptPin != null &&
        _receipt is { Adding: false, Profile.RandomPin: true };
    private bool BatchHandoverAvailable => _batchPolicy?.RandomPin == true &&
        _batch?.Current is { Status: IssueStatus.Registered, GeneratedPin: not null };

    private void CopyHandover_Click(object sender, RoutedEventArgs e)
    {
        UserCandidate user;
        string serial, pin;
        bool change;
        if (sender == BatchReceipt && BatchHandoverAvailable && _batch?.Current is { Status: IssueStatus.Registered, GeneratedPin: string batchPin } row)
            (user, serial, pin, change) = (row.User, row.Serial, batchPin, _batchPolicy?.ForcePinChange == true);
        else if (sender == SingleReceipt && SingleHandoverAvailable && _receipt is { Adding: false } r && _receiptPin != null)
            (user, serial, pin, change) = (r.User, r.Key.Serial, _receiptPin, r.Profile.ForcePinChange == true);
        else return;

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
        var subject = new TextBox { Text = "Je YubiKey is klaar voor gebruik" };
        fields.Children.Add(subject);
        fields.Children.Add(new TextBlock { Text = "Message", Margin = new Thickness(0, 10, 0, 0) });
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        var body = new TextBox { Text = HandoverMessage.Format(HandoverMessage.Template(_policy, _localPreferences), user.DisplayName,
            user.UserPrincipalName, serial, pin, change), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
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
            var to = Uri.EscapeDataString(recipient.Text.Trim()).Replace("%40", "@");
            var url = $"mailto:{to}?subject={Uri.EscapeDataString(subject.Text)}&body={Uri.EscapeDataString(body.Text)}";
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            { MessageBox.Show(dialog, "Could not open your email app. Use Copy message to copy the text.", "Handover message"); }
        };
        buttons.Children.Add(copy);
        buttons.Children.Add(email);
        dialog.ShowDialog();
    }
}
