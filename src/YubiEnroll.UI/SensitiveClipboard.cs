using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace YubiEnroll.UI;

internal static class SensitiveClipboard
{
    private const int LifetimeMs = 10000;
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private static event Action<double>? Changed;
    private static long deadline;
    private static uint sequence;
    private static IntPtr owner;
    private static object? noticeToken;

    static SensitiveClipboard()
    {
        Timer.Tick += (_, _) => Check();
        Application.Current.Exit += (_, _) => Clear();
    }

    internal static FrameworkElement Notice(object token)
    {
        var label = new TextBlock();
        var bar = new ProgressBar { Height = 4, Maximum = LifetimeMs, Foreground = Brushes.Green, Margin = new Thickness(0,4,0,0) };
        var panel = new StackPanel { Name = "ClipboardCountdown", Margin = new Thickness(0,0,16,0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Hidden };
        panel.Children.Add(label);
        panel.Children.Add(bar);
        void Update(double ms)
        {
            panel.Visibility = sequence != 0 && ReferenceEquals(token, noticeToken) ? Visibility.Visible : Visibility.Hidden;
            var seconds = Math.Ceiling(ms / 1000);
            label.Text = ms > 0 ? $"Clearing clipboard in {seconds} {(seconds == 1 ? "second" : "seconds")}" : "Clipboard busy. Retrying cleanup…";
            bar.Value = Math.Max(0, ms);
        }
        panel.Loaded += (_, _) => { Changed += Update; Update(deadline - Environment.TickCount64); };
        panel.Unloaded += (_, _) => Changed -= Update;
        return panel;
    }

    internal static void Copy(string text, bool sensitive, object? token = null)
    {
        if (!sensitive) { Clipboard.SetText(text); Stop(); return; }
        owner = new WindowInteropHelper(Application.Current.MainWindow).EnsureHandle();
        var exclude = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
        if (exclude == 0 || !OpenClipboard(owner)) throw new ExternalException();
        try
        {
            if (!EmptyClipboard()) throw new ExternalException();
            // The exclusion and Unicode text are published under the same clipboard lock.
            Set(exclude, [1, 0, 0, 0]);
            Set(13, System.Text.Encoding.Unicode.GetBytes(text + "\0"));
        }
        finally { CloseClipboard(); }
        // Windows can add synthesized text formats when the clipboard is closed.
        // Snapshot the published sequence, then verify the owner again under lock when clearing.
        sequence = GetClipboardSequenceNumber();
        if (GetClipboardOwner() != owner) { Stop(); return; }
        noticeToken = token;
        deadline = Environment.TickCount64 + LifetimeMs;
        Timer.Start();
        Check();
    }

    private static void Set(uint format, byte[] bytes)
    {
        var handle = GlobalAlloc(2, (nuint)bytes.Length);
        try
        {
            var data = GlobalLock(handle);
            if (data == IntPtr.Zero) throw new ExternalException();
            try { Marshal.Copy(bytes, 0, data, bytes.Length); }
            finally { GlobalUnlock(handle); }
            if (SetClipboardData(format, handle) == IntPtr.Zero) throw new ExternalException();
            handle = IntPtr.Zero; // Windows owns the memory.
        }
        finally
        {
            if (handle != IntPtr.Zero) GlobalFree(handle);
            Array.Clear(bytes);
        }
    }

    private static void Stop() { Timer.Stop(); sequence = 0; noticeToken = null; Changed?.Invoke(0); }
    private static void Check()
    {
        if (sequence != GetClipboardSequenceNumber()) { Stop(); return; }
        var ms = deadline - Environment.TickCount64;
        if (ms <= 0) Clear();
        Changed?.Invoke(ms);
    }

    internal static void Clear()
    {
        if (sequence == 0 || !OpenClipboard(IntPtr.Zero)) return;
        try
        {
            if (GetClipboardSequenceNumber() != sequence || GetClipboardOwner() != owner || EmptyClipboard()) Stop();
        }
        finally { CloseClipboard(); }
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr handle);
}
