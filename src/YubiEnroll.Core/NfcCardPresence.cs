using System.Runtime.InteropServices;
namespace YubiEnroll.Core;

// A fresh Windows PC/SC presence snapshot for the previously verified NFC reader.
// An SDK-enumerated ATR is card identity metadata, not a live remove/reinsert signal.
public sealed class NfcCardPresence : IDisposable
{
    private readonly string _reader;
    private IntPtr _context;

    public NfcCardPresence(string reader)
    {
        if (string.IsNullOrWhiteSpace(reader)) throw new ArgumentException("Select a verified NFC reader.", nameof(reader));
        _reader = reader;
        if (SCardEstablishContext(2, IntPtr.Zero, IntPtr.Zero, out _context) != 0 || _context == IntPtr.Zero)
            throw new NativeYubiKey.NativeKeyException("Windows Smart Card service is unavailable. No FIDO reset was sent.");
    }

    public bool IsPresent()
    {
        if (_context == IntPtr.Zero) throw new ObjectDisposedException(nameof(NfcCardPresence));
        var state = new[] { new ReaderState { Reader = _reader, CurrentState = 0, EventState = 0,
            Atr = new byte[36] } };
        if (SCardGetStatusChange(_context, 0, state, 1) != 0)
            throw new NativeYubiKey.NativeKeyException("Cannot read the selected NFC reader state. No FIDO reset was sent.");
        return DecodeReaderState(state[0].EventState);
    }

    // Public, pure decoder for hardware-free regression tests. High 16 bits are the event counter.
    public static bool DecodeReaderState(uint state)
    {
        state &= 0xffff;
        if ((state & 0x000c) != 0)
            throw new NativeYubiKey.NativeKeyException("The selected NFC reader is missing or unavailable. No FIDO reset was sent.");
        bool present = (state & 0x0020) != 0, empty = (state & 0x0010) != 0;
        if (present == empty)
            throw new NativeYubiKey.NativeKeyException("Windows returned an ambiguous NFC reader state. No FIDO reset was sent.");
        return present;
    }

    public void Dispose()
    {
        var old = Interlocked.Exchange(ref _context, IntPtr.Zero);
        if (old != IntPtr.Zero) _ = SCardReleaseContext(old);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ReaderState
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string Reader;
        public IntPtr UserData;
        public uint CurrentState;
        public uint EventState;
        public uint AtrLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 36)] public byte[] Atr;
    }
    [DllImport("winscard.dll")]
    private static extern int SCardEstablishContext(uint scope, IntPtr r1, IntPtr r2, out IntPtr context);
    [DllImport("winscard.dll")]
    private static extern int SCardReleaseContext(IntPtr context);
    [DllImport("winscard.dll", EntryPoint = "SCardGetStatusChangeW", CharSet = CharSet.Unicode)]
    private static extern int SCardGetStatusChange(IntPtr context, uint timeout, [In, Out] ReaderState[] states, uint count);
}
