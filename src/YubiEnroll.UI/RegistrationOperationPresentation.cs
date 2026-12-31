namespace YubiEnroll.UI;

// Presentation-only mapping for the strings emitted by the proven 0.13.20 SDK path.
// No FIDO/Graph commands, timing, retries or cancellation semantics are changed here.
// Unknown stages stay readable instead of guessing that a hardware action is pending.
internal sealed record RegistrationOperationPresentation(
    string Heading, string Description, string Waiting, string Icon, bool InteractionLocked = false)
{
    internal static RegistrationOperationPresentation From(string message)
    {
        if (message.StartsWith("Complete the sign-in in your browser.", StringComparison.Ordinal))
            return new("Complete the sign-in", "Finish signing in to Microsoft Entra in your browser.",
                "Waiting for Microsoft Entra…", "cloud");
        if (message.StartsWith("Remove the YubiKey from the NFC reader", StringComparison.Ordinal))
            return new("Remove the YubiKey", "Take the YubiKey off the NFC reader.",
                "Waiting for the YubiKey to be removed…", "nfc-remove");
        if (message.StartsWith("Unplug the selected YubiKey", StringComparison.Ordinal))
            return new("Remove the YubiKey", "Unplug the selected YubiKey from the USB port.",
                "Waiting for the YubiKey to be removed…", "remove");
        if (message.StartsWith("Removal confirmed. Now put the same YubiKey back on the NFC reader", StringComparison.Ordinal))
            return new("Place the YubiKey back on the reader",
                "Place the same YubiKey on the NFC reader and keep it there.",
                "Waiting for the same YubiKey…", "nfc-insert");
        if (message.StartsWith("Removal confirmed. Reinsert the same YubiKey", StringComparison.Ordinal))
            return new("Reconnect the YubiKey", "Plug the same YubiKey back into the USB port.",
                "Waiting for the same YubiKey…", "insert");
        if (message.StartsWith("Reinsertion detected.", StringComparison.Ordinal))
            return new("Checking the YubiKey", "Verifying the reconnected YubiKey before continuing.",
                "Checking connection…", "key");

        var nfcTouch = message.StartsWith("KEEP THE YUBIKEY ON THE NFC READER", StringComparison.Ordinal);
        var usbTouch = message.StartsWith("TOUCH THE YUBIKEY NOW", StringComparison.Ordinal) ||
                       message.StartsWith("TOUCH AND HOLD THE YUBIKEY NOW", StringComparison.Ordinal);
        if (nfcTouch || usbTouch)
        {
            var creatingPasskey = message.Contains("create the passkey", StringComparison.OrdinalIgnoreCase);
            var secondTouch = message.Contains("SECOND TOUCH", StringComparison.Ordinal);
            if (creatingPasskey)
                return nfcTouch
                    ? new("Keep the YubiKey on the reader",
                        "Hold the YubiKey steadily on the NFC reader while the passkey is created.",
                        "Waiting for passkey confirmation…", "nfc-touch", true)
                    : new(secondTouch ? "Touch the YubiKey again" : "Touch the YubiKey",
                        secondTouch
                            ? "Touch the flashing contact again to create the new passkey."
                            : "Touch the flashing contact to create the new passkey.",
                        "Waiting for passkey confirmation…", secondTouch ? "touch-again" : "touch", true);
            return nfcTouch
                ? new("Keep the YubiKey on the reader",
                    "Keep the YubiKey on the NFC reader to confirm the FIDO reset.",
                    "Waiting for reset confirmation…", "nfc-touch", true)
                : new("Touch the YubiKey",
                    message.StartsWith("TOUCH AND HOLD", StringComparison.Ordinal)
                        ? "Touch and hold the flashing contact to confirm the FIDO reset."
                        : "Touch the flashing contact to confirm the FIDO reset.",
                    "Waiting for reset confirmation…", "touch", true);
        }

        if (message.StartsWith("Submitting the new passkey to Microsoft Entra", StringComparison.Ordinal))
            return new("Registering with Microsoft Entra",
                "The passkey has been created. Microsoft Entra is confirming the registration.",
                "Finishing registration…", "cloud", true);
        if (message.StartsWith("Setting the new FIDO2 PIN", StringComparison.Ordinal))
            return new("Setting the FIDO PIN", "Applying the PIN settings to the selected YubiKey.",
                "Configuring the YubiKey…", "pin");
        if (message.StartsWith("Applying the selected FIDO2 configuration profile", StringComparison.Ordinal) ||
            message.StartsWith("Opening the YubiKey to apply the FIDO profile", StringComparison.Ordinal) ||
            message.StartsWith("FIDO reset confirmed", StringComparison.Ordinal))
            return new("Configuring the YubiKey",
                "Applying the PIN and security settings to the selected YubiKey.",
                "Configuring the YubiKey…", "key");
        if (message.StartsWith("Preparing YubiKey and creating the FIDO2 credential", StringComparison.Ordinal))
            return new("Preparing your YubiKey", "Preparing the key to create a passkey.",
                "Working with the YubiKey…", "key");
        if (message.StartsWith("Checking", StringComparison.Ordinal) ||
            message.StartsWith("Requesting Microsoft Entra", StringComparison.Ordinal) ||
            message.StartsWith("Reopening the selected YubiKey", StringComparison.Ordinal))
            return new("Checking registration", "Verifying the selected key and registration requirements.",
                "Checking…", "key");

        // For unfamiliar messages show the reported stage without claiming the device is ready.
        return new("Preparing your YubiKey", message, "Working…", "key");
    }
}
