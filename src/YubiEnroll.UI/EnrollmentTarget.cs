using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class MainWindow
{
    private async Task<KeyStatus> CheckEnrollmentTargetAsync(ResetKey target, ProfileSetup profile, EnrollmentBatch? batch = null)
    {
        if (batch == null && (_choosingTarget || _selectedKey?.Key != target))
            throw new InvalidOperationException("Confirm the target key before starting enrollment.");
        InvalidateDeviceInventory();
        var generation = _deviceGeneration;
        try
        {
            var inventory = await NativeYubiKey.DiscoverAsync();
            EnrollmentTargetGuard.Require(target, inventory);
            var status = await NativeYubiKey.ReadStatusAsync(target);
            if (status.Key != target)
                throw new InvalidOperationException("The selected key changed during verification. Refresh the connected keys and review the target again.");
            if (!TryApplyInventory(inventory.Keys.Select(k => k == target ? status : new KeyStatus(k, FidoPinState.Unknown)).ToArray(), inventory.Unavailable, generation, inventory.ReaderStates))
                throw new InvalidOperationException("Connected keys changed during verification. Wait for automatic refresh and review the target again.");
            if (batch?.StillConnected(inventory.Keys) is { } previous)
                throw new InvalidOperationException($"Remove previously attempted key {previous} before issuing another YubiKey.");
            if (batch != null && !EnrollmentBatch.AllowsPin(profile.Reset, status.Pin))
                throw new InvalidOperationException("The current PIN state does not allow batch setup with this profile.");
            var capabilities = status.Capabilities ?? throw new InvalidOperationException("The selected key's FIDO2 capabilities could not be verified. Refresh the connected keys before registering.");
            var compatibility = _addPasskey ? PasskeyAddition.Evaluate(capabilities, status.Pin) : ProfileCompatibility.Evaluate(profile, capabilities, status.Pin);
            if (_addPasskey && profile != PasskeyAddition.Settings(capabilities))
                throw new InvalidOperationException("The key settings changed. Review the key again before adding a passkey.");
            if (!compatibility.Compatible) throw new InvalidOperationException(compatibility.Message);
            return status;
        }
        catch
        {
            // Failed discovery cannot leave an old inventory enabled. A rejected fresh
            // inventory remains visible so the operator can correct the physical setup.
            if (_inventoryDirty) TryApplyInventory(Array.Empty<KeyStatus>(), 0, generation);
            throw;
        }
    }
}
