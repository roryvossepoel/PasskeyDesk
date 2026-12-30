using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class MainWindow
{
    private CancellationTokenSource? _nativeOperation;

    private async Task<T> RunNativeOperationAsync<T>(string title, string context, string initialStatus,
        Func<IProgress<string>, CancellationToken, Task<T>> run, TimeSpan? timeout = null)
    {
        using var request = new CancellationTokenSource();
        if (timeout.HasValue) request.CancelAfter(timeout.Value);
        _nativeOperation = request;

        // Keep the live SDK instructions separate from the underlying wizard.
        // TerminalOverlay has an opaque control template in MainWindow.xaml.
        var content = new StackPanel
        {
            Margin = new Thickness(28),
            MaxWidth = 720,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)FindResource("PageTitle"),
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = context, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 20)
        });
        var status = new TextBlock
        {
            Text = initialStatus, TextWrapping = TextWrapping.Wrap, FontSize = 17,
            FontWeight = FontWeights.SemiBold
        };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        content.Children.Add(status);
        var touchNotice = new TextBlock
        {
            Text = "Waiting for physical touch on the YubiKey. Keep the key connected.",
            TextWrapping = TextWrapping.Wrap, FontSize = 15,
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 5),
            Visibility = Visibility.Collapsed
        };
        AutomationProperties.SetLiveSetting(touchNotice, AutomationLiveSetting.Assertive);
        content.Children.Add(touchNotice);
        content.Children.Add(new ProgressBar { Height = 4, Margin = new Thickness(0, 14, 0, 18), IsIndeterminate = true });
        var cancel = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Right };
        cancel.Click += (_, _) =>
        {
            cancel.IsEnabled = false;
            status.Text = "Stopping…";
            request.Cancel();
        };
        content.Children.Add(cancel);
        var progress = new Progress<string>(message =>
        {
            if (!ReferenceEquals(_nativeOperation, request) || request.IsCancellationRequested)
                return;
            status.Text = message;
            var awaitingPhysicalTouch =
                message.StartsWith("TOUCH THE YUBIKEY NOW", StringComparison.Ordinal) ||
                message.StartsWith("TOUCH AND HOLD THE YUBIKEY NOW", StringComparison.Ordinal) ||
                message.StartsWith("KEEP THE YUBIKEY ON THE NFC READER", StringComparison.Ordinal);
            var isCreatingPasskey = awaitingPhysicalTouch &&
                message.Contains("create the passkey", StringComparison.OrdinalIgnoreCase);
            var isSecondTouch = isCreatingPasskey &&
                message.Contains("SECOND TOUCH", StringComparison.Ordinal);
            touchNotice.Text = isCreatingPasskey
                ? isSecondTouch
                    ? "SECOND TOUCH · Confirm passkey creation by touching the flashing contact again. Keep the key connected."
                    : "Confirm passkey creation by touching the flashing contact. Keep the key connected."
                : "FIDO RESET · Touch the flashing contact to confirm the reset. Keep the key connected.";
            touchNotice.Visibility = awaitingPhysicalTouch ? Visibility.Visible : Visibility.Collapsed;
            // Direct ResetCommand and MakeCredential block while waiting for
            // hardware; the cancellation token cannot reliably undo either
            // already-submitted operation. Never promise instant cancellation.
            cancel.IsEnabled = !awaitingPhysicalTouch;
            cancel.Content = awaitingPhysicalTouch ? "Awaiting YubiKey" : "Cancel";
        });

        TerminalOverlay.Content = content;
        TerminalOverlay.Visibility = Visibility.Visible;
        cancel.Focus();
        try { return await run(progress, request.Token); }
        finally
        {
            TerminalOverlay.Content = null;
            TerminalOverlay.Visibility = Visibility.Collapsed;
            _nativeOperation = null;
        }
    }

    private string? RequestEnrollmentPin(ResetKey target, NativePinRequest kind, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var pin = new LocalPinWindow(this, target, null);
        pin.Title = "FIDO PIN";
        pin.Heading.Text = kind == NativePinRequest.New ? "Set a FIDO PIN for this YubiKey" : "Enter this YubiKey’s current FIDO PIN";
        pin.Proceed.Content = "Continue";
        using var registration = cancellation.Register(() => Dispatcher.BeginInvoke(() =>
        {
            if (pin.IsVisible) pin.Close();
        }));
        try
        {
            var accepted = pin.ShowDialog() == true;
            cancellation.ThrowIfCancellationRequested();
            return accepted ? pin.Pin.Password : null;
        }
        finally { pin.Pin.Clear(); }
    }
}
