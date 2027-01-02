namespace YubiEnroll.Core;

/// <summary>
/// A bounded recovery for a transient, malformed CTAP2 response while opening
/// a newly reinserted NFC YubiKey (observed with OMNIKEY 5022 / SDK 1.18.2).
/// The caller may pass only the read-only Open/identity verification operation.
/// This code does not send ResetCommand, set a PIN, create a credential or retry
/// any operation with side effects. USB behavior is always unchanged.
/// </summary>
internal static class NfcReadOnlyReopen
{
    // At most six brief reopens, or 720 ms of scheduled pauses. The CTAP reset
    // must still start within 10 seconds after NFC reinsertion.
    private const int MaxReadOnlyRetries = 6;
    private const int ReconnectPauseMs = 120;

    internal static T TryOpen<T>(bool viaNfc, Func<T> open, CancellationToken ct,
        Action? waitForRetry = null)
    {
        ArgumentNullException.ThrowIfNull(open);
        var retries = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return open(); }
            // In SDK 1.18.2, a just-placed card can return an empty/incomplete
            // CTAP2 APDU and the converter throws ArgumentOutOfRangeException.
            // Never catch broad hardware, identity or cancellation errors here.
            catch (ArgumentOutOfRangeException) when (viaNfc && retries < MaxReadOnlyRetries)
            {
                retries++;
                ct.ThrowIfCancellationRequested();
                if (waitForRetry != null) waitForRetry();
                else ct.WaitHandle.WaitOne(ReconnectPauseMs);
                ct.ThrowIfCancellationRequested();
            }
        }
    }
}
