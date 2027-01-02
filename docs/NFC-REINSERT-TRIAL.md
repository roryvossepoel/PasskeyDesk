# Passkey Desk SDK Preview 0.13.25 — targeted NFC reinsertion trial

## Why this test exists

SDK Preview 0.13.24 successfully completed USB registration. During NFC reset-and-register on an
OMNIKEY 5022 and YubiKey 5C NFC 5.8.0, the client returned `ArgumentOutOfRangeException`
from Yubico.YubiKey.Pipelines.CtapToApduResponse.ToCtap2ResponseApdu while *reopening the
NFC/USB YubiKey after reinsertion*. Graph passkey submission was never reached. Subsequent
read-only NFC discovery showed the original serial, and FIDO PIN remained **Set**.
These observations do **not** prove the NFC reset actually occurred (and code indicates the
ResetCommand had not yet run).

## Scope

- Retry only the **read-only Open(key)** operation used immediately after an observed NFC
  remove/reinsert, and only on `ArgumentOutOfRangeException` from that operation.
- Stop after at most six extra read-only opens with pauses of 120 ms (720 ms added).
  The reset deadline is 10 seconds after reinsertion; do not extend it with generic waits.
- Every retry verifies the same serial, reader and firmware using the existing Open logic.
- Never repeat `ResetCommand`, PIN updates, MakeCredential, Graph writes or any destructive
  operation. No automatic NFC-to-USB fallback. The USB code path remains unchanged.
- Under other errors (missing card, changed identity, cancellation) exit immediately.
- CI tests cover retries, stop after six, USB isolation, errors and cancellation using
  synthetic calls. **CI cannot prove a hardware timing problem is fixed.**

## Manual test procedure (on a disposable test key only)

1. Verify SDK Preview version **0.13.25** under Settings > Help & About.
2. Connect OMNIKEY 5022. Place the selected test YubiKey on it; keep USB disconnected.
3. Select **Set up a YubiKey** and verify model, firmware, reader and serial match.
4. Choose the **reset-enabled** disposable test profile and the permitted target account.
   Review the warning: this permanently deletes every local FIDO2 credential and PIN on the
   selected key. Remove any obsolete online test registration **only after verifying it belongs
   to this key**, or clean up afterwards. This app does not delete it automatically.
5. On explicit confirmation, remove/replace the **same key** only when asked. Hold it steady
   on the reader once replaced. The app attempts read-only session opens for at most 720 ms
   longer if the specific SDK length exception occurs before attempting FIDO reset.
6. If successful, record and securely store the new temporary PIN and test Entra sign-in.
7. If unsuccessful, **do not automatically re-run setup/reset**. Use **Clear passkeys & PIN >
   Review reset** only to read FIDO PIN status; do not press Erase. Report stage, any stable
   error codes and whether PIN is Set/Not set. Keep the 0.13.24 USB path as fallback.

This is an experimental mitigation for the observed CTAP2 parser error. Underlying firmware,
PC/SC reader state, and SDK behavior still require confirmation on actual hardware.
