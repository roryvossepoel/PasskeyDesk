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
        dialog.MinWidth = Math.Min(470, SystemParameters.WorkArea.Width);
        var noticeToken = new object();
        var buttons = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        var body = new TextBox { Name = "HandoverBody", Text = message, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
        var sensitive = !string.IsNullOrEmpty(pin) && message.Contains(pin, StringComparison.Ordinal);
        panel.Children.Add(body);
        var copy = new Button { Name = "CopyHandoverMessage", Content = "Copy message", Width = 148, Height = 42, Margin = new Thickness(0) };
        DockPanel.SetDock(copy, Dock.Right);
        void Copy(string text)
        {
            try { SensitiveClipboard.Copy(text, sensitive, noticeToken); copy.Content = "Copied"; }
            catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "Retry copy"; }
        }
        copy.Click += (_, _) => Copy(body.Text);
        if (sensitive)
        {
            body.CommandBindings.Add(new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Copy,
                (_, args) => { args.Handled = true; if (body.SelectionLength > 0) Copy(body.SelectedText); },
                (_, args) => { args.CanExecute = body.SelectionLength > 0; args.Handled = true; }));
            DataObject.AddCopyingHandler(body, (_, args) =>
            {
                args.CancelCommand();
                if (!args.IsDragDrop && body.SelectionLength > 0) Copy(body.SelectedText);
            });
        }
        buttons.Children.Add(copy);
        buttons.Children.Add(SensitiveClipboard.Notice(noticeToken));
        return dialog;
    }
}
