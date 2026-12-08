using YubiEnroll.Core;
using System.Windows;
using System.Windows.Controls;

namespace YubiEnroll.UI;

public partial class RegistrationReceiptCard : UserControl
{
    private string? _pin;
    private bool _revealed;
    public event RoutedEventHandler? Handover;

    public RegistrationReceiptCard()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (!IsVisible) MaskPin(); };
    }

    private void Handover_Click(object sender, RoutedEventArgs e) => Handover?.Invoke(this, e);

    internal void SetPin(string? pin, bool forceChange, bool expected)
    {
        _pin = pin;
        MaskPin();
        ReceiptPinPanel.Visibility = pin == null ? Visibility.Collapsed : Visibility.Visible;
        ReceiptPinLabel.Text = HandoverMessage.PinLabel(forceChange);
        ReceiptNextStep.Text = string.Join(" ", new[] {
            expected && pin == null ? "PIN unavailable in this summary." : "",
            forceChange ? "You must change this PIN on first use." : ""
        }.Where(s => s.Length > 0));
        ReceiptNextStep.Visibility = ReceiptNextStep.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void SetHandover(bool visible, string? template)
    {
        ReceiptCopyHandover.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        var configured = !string.IsNullOrWhiteSpace(template);
        ReceiptCopyHandover.IsEnabled = visible && configured;
        ReceiptCopyHandover.ToolTip = visible && !configured ? "No handover message is configured for this profile." : null;
    }

    private void MaskPin()
    {
        _revealed = false;
        ReceiptPin.Text = _pin == null ? "" : "••••••";
        RevealPin.Content = "Show PIN";
    }

    private void RevealPin_Click(object sender, RoutedEventArgs e)
    {
        if (_pin == null) return;
        _revealed = !_revealed;
        ReceiptPin.Text = _revealed ? _pin : "••••••";
        RevealPin.Content = _revealed ? "Hide PIN" : "Show PIN";
    }
}
