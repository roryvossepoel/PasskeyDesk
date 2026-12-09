using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace YubiEnroll.UI;

// A normal click or automation toggle must never latch a PIN open.
public sealed class HoldPinButton : ToggleButton
{
    private static HoldPinButton? active;
    private Window? owner;
    private TouchDevice? finger;

    public HoldPinButton()
    {
        Unloaded += (_, _) => Mask();
        DataContextChanged += (_, _) => Mask();
        IsVisibleChanged += (_, _) => { if (!IsVisible) Mask(); };
        IsEnabledChanged += (_, _) => { if (!IsEnabled) Mask(); };
        LostKeyboardFocus += (_, _) => Mask();
        MouseLeave += (_, _) => Mask();
        LostMouseCapture += (_, _) => Mask();
        LostTouchCapture += (_, _) => Mask();
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            Focus();
            if (CaptureMouse()) IsChecked = true;
        };
        PreviewMouseLeftButtonUp += (_, e) => { e.Handled = true; Mask(); };
        PreviewTouchDown += (_, e) =>
        {
            e.Handled = true;
            if (finger != null) return;
            Focus();
            if (CaptureTouch(e.TouchDevice)) { finger = e.TouchDevice; IsChecked = true; }
        };
        PreviewTouchMove += (_, e) =>
        {
            if (finger == e.TouchDevice && !new Rect(RenderSize).Contains(e.GetTouchPoint(this).Position)) Mask();
        };
        PreviewTouchUp += (_, e) => { e.Handled = true; if (finger == e.TouchDevice) Mask(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Space) return;
            e.Handled = true;
            if (!e.IsRepeat) IsChecked = true;
        };
        PreviewKeyUp += (_, e) => { if (e.Key == Key.Space) { e.Handled = true; Mask(); } };
    }

    protected override void OnToggle() { }
    internal static void HidePin() => active?.Mask();
    private void Mask() => IsChecked = false;
    private void Deactivated(object? sender, EventArgs e) => Mask();

    protected override void OnChecked(RoutedEventArgs e)
    {
        if (active != this) HidePin();
        active = this;
        owner = Window.GetWindow(this);
        if (owner != null) owner.Deactivated += Deactivated;
        base.OnChecked(e);
    }

    protected override void OnUnchecked(RoutedEventArgs e)
    {
        if (owner != null) owner.Deactivated -= Deactivated;
        owner = null;
        if (active == this) active = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (finger != null) { var device = finger; finger = null; ReleaseTouchCapture(device); }
        base.OnUnchecked(e);
    }
}
