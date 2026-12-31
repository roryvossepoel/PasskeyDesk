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

    // The operation occupies the same top-aligned wizard area as Registration summary.
    // The actual SDK/FIDO/Graph flow remains untouched; this is only presentation.
    private async Task<T> RunNativeOperationAsync<T>(string title, string context, string initialStatus,
        Func<IProgress<string>, CancellationToken, Task<T>> run, TimeSpan? timeout = null)
    {
        using var request = new CancellationTokenSource();
        if (timeout.HasValue) request.CancelAfter(timeout.Value);
        _nativeOperation = request;

        var isEnrollment = title is "Register a YubiKey" or "Add a passkey";
        var isSignIn = title == "Connect to Microsoft Entra";
        var isReset = title == "Clear passkeys & PIN";

        // Match the exact WPF layout of the existing wizard: a top-aligned
        // scrollable content area plus a separate action bar at the window bottom.
        var root = new DockPanel { LastChildFill = true, Background = Brushes.White };
        var footer = new Border { Style = (Style)FindResource("WizardActionBar") };
        DockPanel.SetDock(footer, Dock.Bottom);
        var footerLayout = new Grid();
        footerLayout.ColumnDefinitions.Add(new ColumnDefinition());
        footerLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var footerHint = new TextBlock
        {
            Text = "Keep the YubiKey connected unless instructed otherwise.",
            FontSize = 13,
            Foreground = (Brush)FindResource("Muted"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        footerLayout.Children.Add(footerHint);
        var footerRight = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        var working = new TextBlock
        {
            Text = "Operation in progress",
            Foreground = (Brush)FindResource("Muted"),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        var cancel = new Button
        {
            Content = "Cancel",
            Style = (Style)FindResource("QuietButton"),
            Margin = new Thickness(12, 0, 0, 0)
        };
        cancel.Click += (_, _) =>
        {
            cancel.IsEnabled = false;
            footerHint.Text = "Stopping…";
            request.Cancel();
        };
        footerRight.Children.Add(working);
        footerRight.Children.Add(cancel);
        Grid.SetColumn(footerRight, 1);
        footerLayout.Children.Add(footerRight);
        footer.Child = footerLayout;
        root.Children.Add(footer);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var page = new StackPanel
        {
            Margin = new Thickness(40, 32, 40, 32),
            MaxWidth = 900,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var progressSteps = new Grid { Style = (Style)FindResource("WizardSteps") };
        // A new-key registration starts after the user's Review confirmation,
        // so all preceding wizard choices remain checked, just like the receipt.
        if (isEnrollment)
            RenderProgress(progressSteps, EnrollmentStepLabels, EnrollmentStepLabels.Length);
        else if (isReset)
            RenderProgress(progressSteps, ["Key", "Confirm", "Result"], Math.Min(_resetStep, 2));
        else if (isSignIn)
            RenderProgress(progressSteps, EnrollmentStepLabels, Math.Min(_enrollStep, ReviewStep));
        if (isEnrollment || isReset || isSignIn)
            page.Children.Add(progressSteps);

        page.Children.Add(new TextBlock
        {
            Text = title switch
            {
                "Register a YubiKey" => "SET UP A YUBIKEY",
                "Add a passkey" => "ADD A PASSKEY",
                "Connect to Microsoft Entra" => "CONNECT TO A TENANT",
                "Clear passkeys & PIN" => "CLEAR PASSKEYS & PIN",
                _ => "PASSKEY DESK"
            },
            Style = (Style)FindResource("WizardEyebrow")
        });
        page.Children.Add(new TextBlock
        {
            Text = title switch
            {
                "Register a YubiKey" => "Setting up your YubiKey",
                "Add a passkey" => "Adding a passkey",
                "Clear passkeys & PIN" => "Clearing passkeys & PIN",
                _ => title
            },
            Style = (Style)FindResource("PageTitle")
        });
        page.Children.Add(new TextBlock
        {
            Text = context.ReplaceLineEndings(" · "),
            FontSize = 15,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("Muted"),
            Margin = new Thickness(0, 13, 0, 18)
        });

        // A single compact action card, aligned exactly with the existing receipt.
        var card = new Border
        {
            Style = (Style)FindResource("Card"),
            Padding = new Thickness(18, 18, 18, 17)
        };
        var cardBody = new StackPanel();
        var cardHeading = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        cardHeading.ColumnDefinitions.Add(new ColumnDefinition());
        cardHeading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var headline = new StackPanel { Orientation = Orientation.Horizontal };
        var statusDot = new Border
        {
            Background = (Brush)FindResource("Accent"),
            Width = 7, Height = 7,
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        headline.Children.Add(statusDot);
        var stageLabel = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("Heading")
        };
        headline.Children.Add(stageLabel);
        cardHeading.Children.Add(headline);
        var keyMeta = new TextBlock
        {
            Text = context.Split('\n').LastOrDefault() ?? "",
            FontSize = 12,
            Foreground = (Brush)FindResource("Muted"),
            TextAlignment = TextAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 320,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        if (!context.Contains('\n')) keyMeta.Visibility = Visibility.Collapsed;
        Grid.SetColumn(keyMeta, 1);
        cardHeading.Children.Add(keyMeta);
        cardBody.Children.Add(cardHeading);
        cardBody.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(237, 240, 240)), Height = 1 });

        var actionRow = new Grid { Margin = new Thickness(8, 26, 8, 27) };
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        actionRow.ColumnDefinitions.Add(new ColumnDefinition());
        var glyph = new Path
        {
            Data = IconGeometry("key"),
            Stroke = (Brush)FindResource("Heading"),
            StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Stretch = Stretch.Uniform,
            Width = 40, Height = 40,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        actionRow.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(240, 247, 229)),
            CornerRadius = new CornerRadius(15),
            Width = 70, Height = 70,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = glyph
        });
        var actionText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var instruction = new TextBlock
        {
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("Heading"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        AutomationProperties.SetLiveSetting(instruction, AutomationLiveSetting.Polite);
        actionText.Children.Add(instruction);
        var detail = new TextBlock
        {
            FontSize = 15,
            Foreground = (Brush)FindResource("Muted"),
            TextWrapping = TextWrapping.Wrap
        };
        actionText.Children.Add(detail);
        Grid.SetColumn(actionText, 1);
        actionRow.Children.Add(actionText);
        cardBody.Children.Add(actionRow);
        cardBody.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(237, 240, 240)), Height = 1 });

        var cardBottom = new Grid { Margin = new Thickness(8, 16, 8, 0) };
        cardBottom.ColumnDefinitions.Add(new ColumnDefinition());
        cardBottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var automatic = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("Muted"),
            VerticalAlignment = VerticalAlignment.Center,
            Text = "Keep this window open while setup continues."
        };
        cardBottom.Children.Add(automatic);
        var waitingRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0) };
        waitingRow.Children.Add(new ProgressBar
        {
            Height = 3, Width = 34,
            IsIndeterminate = true,
            Foreground = (Brush)FindResource("Accent"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0)
        });
        var waiting = new TextBlock
        {
            FontSize = 12,
            Foreground = (Brush)FindResource("Muted"),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetLiveSetting(waiting, AutomationLiveSetting.Polite);
        waitingRow.Children.Add(waiting);
        Grid.SetColumn(waitingRow, 1);
        cardBottom.Children.Add(waitingRow);
        cardBody.Children.Add(cardBottom);
        card.Child = cardBody;
        page.Children.Add(card);
        scroll.Content = page;
        root.Children.Add(scroll);

        void Show(string message)
        {
            var stage = RegistrationOperationPresentation.From(message);
            instruction.Text = stage.Heading;
            detail.Text = stage.Description;
            waiting.Text = stage.Waiting;
            glyph.Data = IconGeometry(stage.Icon);
            var physicalAction = stage.Icon is "remove" or "insert" or "touch";
            stageLabel.Text = physicalAction ? "Action required" : "Registration in progress";
            statusDot.Background = physicalAction
                ? (Brush)FindResource("Accent")
                : new SolidColorBrush(Color.FromRgb(173, 194, 203));
            automatic.Text = physicalAction
                ? "The application continues automatically when this action is detected."
                : "Keep this window open while setup continues.";
            footerHint.Text = stage.InteractionLocked
                ? "Wait for the current security-key operation to finish."
                : stage.Icon is "remove" or "insert"
                    ? "The app detects removal and reconnection automatically."
                    : isSignIn
                        ? "Return to Passkey Desk after signing in."
                        : "Keep the YubiKey connected unless instructed otherwise.";
            AutomationProperties.SetLiveSetting(instruction,
                stage.InteractionLocked ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
            // Do not display a disabled Cancel button that looks like a broken control.
            // Cancellation is unavailable while a blocking touch or Graph POST is in flight.
            cancel.Visibility = stage.InteractionLocked ? Visibility.Collapsed : Visibility.Visible;
            working.Visibility = stage.InteractionLocked ? Visibility.Visible : Visibility.Collapsed;
        }

        Show(initialStatus);
        var progress = new Progress<string>(message =>
        {
            if (ReferenceEquals(_nativeOperation, request) && !request.IsCancellationRequested)
                Show(message);
        });

        TerminalOverlay.Content = root;
        TerminalOverlay.Visibility = Visibility.Visible;
        if (cancel.IsVisible) cancel.Focus();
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
