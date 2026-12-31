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

    // The operation uses the same top-aligned wizard and card as Registration summary.
    // These are presentation-only changes. SDK calls, PIN, reset, Graph and retry rules
    // are untouched; indeterminate progress never implies a measured completion ratio.
    private async Task<T> RunNativeOperationAsync<T>(string title, string context, string initialStatus,
        Func<IProgress<string>, CancellationToken, Task<T>> run, TimeSpan? timeout = null)
    {
        using var request = new CancellationTokenSource();
        if (timeout.HasValue) request.CancelAfter(timeout.Value);
        _nativeOperation = request;

        var isEnrollment = title is "Register a YubiKey" or "Add a passkey";
        var isSignIn = title == "Connect to Microsoft Entra";
        var isReset = title == "Clear passkeys & PIN";

        var root = new DockPanel { LastChildFill = true, Background = Brushes.White };
        // Same fixed bottom bar as the receipt, without a duplicate progress
        // indicator or repeated "automatic continuation" instruction.
        var footer = new Border
        {
            Style = (Style)FindResource("WizardActionBar"),
            MinHeight = 68
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        var cancel = new Button
        {
            Content = "Cancel",
            Style = (Style)FindResource("QuietButton"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0)
        };
        cancel.Click += (_, _) =>
        {
            cancel.IsEnabled = false;
            request.Cancel();
        };
        footer.Child = cancel;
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
        var steps = new Grid { Style = (Style)FindResource("WizardSteps") };
        if (isEnrollment)
            RenderProgress(steps, EnrollmentStepLabels, EnrollmentStepLabels.Length);
        else if (isReset)
            RenderProgress(steps, ["Key", "Confirm", "Result"], Math.Min(_resetStep, 2));
        else if (isSignIn)
            RenderProgress(steps, EnrollmentStepLabels, Math.Min(_enrollStep, ReviewStep));
        if (isEnrollment || isReset || isSignIn)
            page.Children.Add(steps);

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
        // Device and recipient are shown once, directly beneath the page title.
        page.Children.Add(new TextBlock
        {
            Text = context.ReplaceLineEndings(" · "),
            FontSize = 15,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("Muted"),
            Margin = new Thickness(0, 13, 0, 22)
        });

        var card = new Border
        {
            Style = (Style)FindResource("Card"),
            Padding = new Thickness(22, 21, 22, 24)
        };
        var cardBody = new StackPanel();
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 15)
        };
        var statusDot = new Border
        {
            Background = (Brush)FindResource("Accent"),
            Width = 8, Height = 8,
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        header.Children.Add(statusDot);
        var stageLabel = new TextBlock
        {
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("Heading")
        };
        header.Children.Add(stageLabel);
        cardBody.Children.Add(header);
        cardBody.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(229, 233, 234)),
            Height = 1
        });

        var actionRow = new Grid { Margin = new Thickness(4, 29, 4, 26), MinHeight = 160 };
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        actionRow.ColumnDefinitions.Add(new ColumnDefinition());
        var tile = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(240, 247, 229)),
            CornerRadius = new CornerRadius(17),
            Width = 88, Height = 88,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = RegistrationActionIcons.Create("key")
        };
        actionRow.Children.Add(tile);
        var actionText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var instruction = new TextBlock
        {
            FontSize = 23,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("Heading"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        AutomationProperties.SetLiveSetting(instruction, AutomationLiveSetting.Polite);
        actionText.Children.Add(instruction);
        var detail = new TextBlock
        {
            FontSize = 16,
            Foreground = (Brush)FindResource("Muted"),
            TextWrapping = TextWrapping.Wrap
        };
        actionText.Children.Add(detail);
        Grid.SetColumn(actionText, 1);
        actionRow.Children.Add(actionText);
        cardBody.Children.Add(actionRow);

        cardBody.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(229, 233, 234)),
            Height = 1
        });

        // One full-width indeterminate progress bar and one brief status line.
        var progressSection = new StackPanel { Margin = new Thickness(4, 22, 4, 0) };
        var progressBar = new ProgressBar
        {
            Height = 6,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsIndeterminate = true,
            Foreground = (Brush)FindResource("Accent"),
            Background = new SolidColorBrush(Color.FromRgb(230, 236, 238)),
            BorderThickness = new Thickness(0)
        };
        AutomationProperties.SetName(progressBar, "Registration in progress");
        progressSection.Children.Add(progressBar);
        var waiting = new TextBlock
        {
            FontSize = 14,
            Foreground = (Brush)FindResource("Muted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 13, 0, 0)
        };
        AutomationProperties.SetLiveSetting(waiting, AutomationLiveSetting.Polite);
        progressSection.Children.Add(waiting);
        cardBody.Children.Add(progressSection);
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
            tile.Child = RegistrationActionIcons.Create(stage.Icon);
            tile.Background = stage.Icon == "cloud"
                ? new SolidColorBrush(Color.FromRgb(237, 245, 251))
                : new SolidColorBrush(Color.FromRgb(240, 247, 229));
            var physicalAction = stage.Icon is
                "remove" or "insert" or "nfc-remove" or "nfc-insert" or
                "touch" or "touch-again" or "nfc-touch";
            stageLabel.Text = physicalAction ? "Action required" : "In progress";
            statusDot.Background = physicalAction
                ? (Brush)FindResource("Accent")
                : new SolidColorBrush(Color.FromRgb(173, 194, 203));
            AutomationProperties.SetLiveSetting(instruction,
                stage.InteractionLocked ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
            // A submitted FIDO reset/touch or Graph POST cannot be reliably undone.
            // Hide Cancel in those phases rather than showing a disabled fake button.
            cancel.Visibility = stage.InteractionLocked ? Visibility.Collapsed : Visibility.Visible;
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
