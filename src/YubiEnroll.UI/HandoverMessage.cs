using System.Windows;
using System.Windows.Controls;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class MainWindow
{

    private bool HandoverEnabled => _policy?.AllowHandoverMessages ?? _localPreferences?.AllowHandoverMessages ?? false;
    private bool SingleHandoverAvailable => HandoverEnabled && _receiptSuccess && _receipt is { Adding: false };
    private bool BatchHandoverAvailable => HandoverEnabled && _batch?.Current is { Status: IssueStatus.Registered };
    private bool BatchResultHandoverEnabled => HandoverEnabled && !string.IsNullOrWhiteSpace(_batchPolicy?.HandoverMessage);

    private void CopyHandover_Click(object sender, RoutedEventArgs e) => CreateHandoverDialog(sender)?.ShowDialog();

    private Window? CreateHandoverDialog(object sender)
    {
        UserCandidate user;
        string serial;
        string? pin;
        ProfileSetup profile;
        if (sender == BatchReceipt && BatchHandoverAvailable && _batchPolicy is { } batchProfile && _batch?.Current is { Status: IssueStatus.Registered } row)
            (user, serial, pin, profile) = (row.User, row.Serial, row.GeneratedPin, batchProfile);
        else if (sender is Button { DataContext: IssuanceRow { Status: IssueStatus.Registered } result } &&
            BatchPage.IsVisible && _batchStage == BatchStage.Results && BatchResultHandoverEnabled &&
            _batchPolicy is { } resultProfile && _batch is { Current: null } batch &&
            batch.Rows.Any(r => ReferenceEquals(r, result)) && CurrentBatchFilter.Matches(result))
        {
            InitialPinCell.HidePin();
            (user, serial, pin, profile) = (result.User, result.Serial, result.GeneratedPin, resultProfile);
        }
        else if (sender == SingleReceipt && SingleHandoverAvailable && _receipt is { Adding: false } r)
            (user, serial, pin, profile) = (r.User, r.Key.Serial, _receiptPin, r.Profile);
        else return null;

        if (string.IsNullOrWhiteSpace(profile.HandoverMessage)) return null;
        var message = HandoverMessage.Format(profile.HandoverMessage, user.DisplayName,
            user.UserPrincipalName, serial, pin ?? "", profile.ForcePinChange == true);
        var dialog = ReviewWindow("Handover message");
        var panel = new DockPanel { Margin = new Thickness(20) };
        dialog.Content = panel;
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        var body = new TextBox { Name = "HandoverBody", Text = message, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
        panel.Children.Add(body);
        var copy = new Button { Name = "CopyHandoverMessage", Content = "Copy message" };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(body.Text); copy.Content = "Copied"; }
            catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "Clipboard busy · Retry"; }
        };
        buttons.Children.Add(copy);
        return dialog;
    }
}
