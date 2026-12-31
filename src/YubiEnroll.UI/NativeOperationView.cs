using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class MainWindow
{
    private CancellationTokenSource? _nativeOperation;

    // Presentation-only progress UI. The hardware / Graph registration code is unchanged.
    // In particular, touch instructions are displayed before the SDK's blocking calls,
    // the cancellation token cannot reverse a reset, and Graph POST is never retried.
    private async Task<T> RunNativeOperationAsync<T>(string title, string context, string initialStatus,
        Func<IProgress<string>, CancellationToken, Task<T>> run, TimeSpan? timeout = null)
    {
        using var request = new CancellationTokenSource();
        if (timeout.HasValue) request.CancelAfter(timeout.Value);
        _nativeOperation = request;

        var content = new StackPanel
        {
            Margin = new Thickness(40, 30, 40, 30),
            MaxWidth = 720,
            VerticalAlignment = VerticalAlignment.Center
        };

        content.Children.Add(new TextBlock
        {
            Text = title == "Connect to Microsoft Entra" ? "MICROSOFT ENTRA SIGN-IN" :
                   title is "Register a YubiKey" or "Add a passkey" ? "REGISTRATION IN PROGRESS" : "OPERATION IN PROGRESS",
            Foreground = (Brush)FindResource("Heading"),
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 10)
        });
        content.Children.Add(new TextBlock
        {
            Text = title == "Register a YubiKey" ? "Setting up your YubiKey" :
                   title == "Add a passkey" ? "Adding a passkey" : title,
            Style = (Style)FindResource("PageTitle")
        });
        content.Children.Add(new TextBlock
        {
            Text = context,
            Foreground = (Brush)FindResource("Muted"),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Margin = new Thickness(0, 9, 0, 29)
        });

        var glyph = new Path
        {
            Data = IconGeometry("key"),
            Stroke = (Brush)FindResource("Heading"),
            StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Stretch = Stretch.Uniform,
            Width = 44,
            Height = 44,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(241, 247, 230)),
            CornerRadius = new CornerRadius(18),
            Width = 78,
            Height = 78,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = glyph,
            Margin = new Thickness(0, 8, 0, 23)
        });

        var instruction = new TextBlock
        {
            Text = "Checking registration",
            FontSize = 23,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("Heading"),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        AutomationProperties.SetLiveSetting(instruction, AutomationLiveSetting.Polite);
        content.Children.Add(instruction);

        var detail = new TextBlock
        {
            FontSize = 15,
            TextAlignment = TextAlignment.Center,
            Foreground = (Brush)FindResource("Muted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 25)
        };
        content.Children.Add(detail);
        content.Children.Add(new ProgressBar
        {
            Height = 3,
            Width = 210,
            IsIndeterminate = true,
            Foreground = (Brush)FindResource("Accent"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12)
        });
        var waiting = new TextBlock
        {
            Foreground = (Brush)FindResource("Muted"),
            FontSize = 13,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetLiveSetting(waiting, AutomationLiveSetting.Polite);
        content.Children.Add(waiting);

        var cancel = new Button
        {
            Content = "Cancel",
            Style = (Style)FindResource("QuietButton"),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 28, 0, 0)
        };
        cancel.Click += (_, _) =>
        {
            cancel.IsEnabled = false;
            waiting.Text = "Stopping…";
            request.Cancel();
        };
        content.Children.Add(cancel);

        void Show(string message)
        {
            var step = RegistrationOperationPresentation.From(message);
            instruction.Text = step.Heading;
            detail.Text = step.Description;
            waiting.Text = step.Waiting;
            glyph.Data = IconGeometry(step.Icon);
            AutomationProperties.SetLiveSetting(instruction,
                step.InteractionLocked ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
            // During a blocking physical touch or in-flight Graph submission,
            // cancelling cannot guarantee that the operation was rolled back.
            cancel.IsEnabled = !step.InteractionLocked;
            cancel.Content = step.InteractionLocked
                ? (step.Icon == "cloud" ? "Finishing registration" : "Awaiting YubiKey")
                : "Cancel";
        }

        Show(initialStatus);
        var progress = new Progress<string>(message =>
        {
            if (ReferenceEquals(_nativeOperation, request) && !request.IsCancellationRequested)
                Show(message);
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

    private static Geometry IconGeometry(string name) => Geometry.Parse(name switch
    {
        "remove" => "M26,8 L38,8 L38,30 L26,30 Z M30,8 L30,3 M34,8 L34,3 M32,30 L32,48 M22,39 L32,49 L42,39",
        "insert" => "M26,31 L38,31 L38,54 L26,54 Z M30,31 L30,26 M34,31 L34,26 M32,6 L32,21 M23,13 L32,4 L41,13",
        "touch" => "M26,49 L26,25 C26,19 36,19 36,25 L36,38 L39,34 C42,31 45,31 48,34 L52,39 C55,42 55,46 52,50 L48,58 L28,58 L16,44 C13,40 17,36 21,39 L26,43 M23,15 C28,10 36,10 41,15 M28,10 C31,8 34,8 37,10",
        "cloud" => "M20,50 L46,50 C61,50 61,28 48,26 C42,10 21,12 15,25 C1,27 2,50 20,50 Z M24,37 L31,44 L44,29",
        _ => "M20,27 L44,27 L44,55 L20,55 Z M26,27 L26,18 C26,7 38,7 38,18 L38,27 M28,39 L36,39 M32,36 L32,43"
    });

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
