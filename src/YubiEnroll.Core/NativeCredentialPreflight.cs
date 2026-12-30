using Yubico.YubiKey.Fido2;
using Yubico.YubiKey.Fido2.PinProtocols;

namespace YubiEnroll.Core;

// Read-only measurement of two possible requests. Omitting exclusions is allowed
// exclusively after a completed, same-device FIDO reset. No reset happens here.
public sealed record NativeCredentialPreflight(
    int RequestBytes, int AuthenticatorLimit, int EffectiveLimit,
    int ExclusionCount, int TotalExcludedBytes, int LongestExcludedId,
    int? MaximumExclusionCount, int? MaximumCredentialId, bool UnsupportedProtocol)
{
    public int FullRequestBytes { get; init; }
    public int TransmittedExclusionCount { get; init; }
    public bool RequiresConfirmedReset { get; init; }

    public bool IsWithinLimits => !UnsupportedProtocol && RequestBytes <= EffectiveLimit &&
        (MaximumExclusionCount is null || TransmittedExclusionCount <= MaximumExclusionCount) &&
        (MaximumCredentialId is null || (TransmittedExclusionCount == 0 || LongestExcludedId <= MaximumCredentialId));

    public string Summary =>
        $"Original CTAP request: {FullRequestBytes} bytes; " +
        (RequiresConfirmedReset
            ? $"request only after confirmed FIDO reset: {RequestBytes} bytes (no exclusions, because the reset key is empty). "
            : $"request to send: {RequestBytes} bytes. ") +
        $"Authenticator limit: {AuthenticatorLimit} bytes; effective limit: {EffectiveLimit} bytes. " +
        $"Entra exclusions: {ExclusionCount}; sent: {TransmittedExclusionCount}; " +
        $"total excluded ID data: {TotalExcludedBytes} bytes; largest ID: {LongestExcludedId} bytes; " +
        $"maximum exclusion count: {MaximumExclusionCount?.ToString() ?? "not reported"}; " +
        $"maximum credential ID: {MaximumCredentialId?.ToString() ?? "not reported"}. " +
        (IsWithinLimits
            ? RequiresConfirmedReset
                ? "This is only a prediction. Existing exclusions are retained unless a full FIDO reset succeeds and the PIN is verified unset. Read-only checking never resets the key."
                : "This request fits the limits. No key changes were made by the read-only check."
            : "Request limits are exceeded or PIN protocol metadata is invalid. No key changes were made by the read-only check.");

    public static NativeCredentialPreflight Inspect(NativeEnrollmentOptions options,
        AuthenticatorInfo info, ProfileSetup profile, bool addPasskey)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(profile);
        options.ThrowIfUnavailable();

        var protocols = info.PinUvAuthProtocols;
        var protocol = protocols is { Count: > 0 } ? protocols[0] : PinUvAuthProtocol.ProtocolOne;
        var unsupported = protocols is { Count: 0 } ||
            protocol is not (PinUvAuthProtocol.ProtocolOne or PinUvAuthProtocol.ProtocolTwo);
        var requiresEnterprise = options.Attestation == "enterprise" ||
            (!addPasskey && profile.RequireEa == true);

        int Measure(bool includeExclusions)
        {
            var parameters = NativeYubiKey.BuildCredentialParameters(options, includeExclusions);
            if (requiresEnterprise) parameters.EnterpriseAttestation = EnterpriseAttestation.VendorFacilitated;
            options.Extensions.ApplyToSdk(parameters, info);
            parameters.Protocol = protocol;
            // An inert placeholder models PIN-auth parameter length. Never transmitted.
            parameters.PinUvAuthParam = new byte[protocol == PinUvAuthProtocol.ProtocolTwo ? 32 : 16];
            return checked(1 + parameters.CborEncode().Length);
        }

        var deviceLimit = info.MaximumMessageSize ?? AuthenticatorInfo.DefaultMaximumMessageSize;
        if (deviceLimit < 1)
            throw new InvalidDataException("The selected YubiKey reported an invalid CTAP maximum message size.");

        // FidoTransform in SDK 1.18.x rejects messages with length >= 7609.
        var effectiveLimit = Math.Min(deviceLimit, 7608);
        var originalBytes = Measure(includeExclusions: true);
        var excluded = options.ExcludedCredentialIds;
        var maxList = info.MaximumCredentialCountInList;
        var maxId = info.MaximumCredentialIdLength;
        var maxLength = excluded.Count == 0 ? 0 : excluded.Max(e => e.Length);
        var fitsFull = originalBytes <= effectiveLimit &&
            (maxList is null || excluded.Count <= maxList) &&
            (maxId is null || maxLength <= maxId);

        // A profile with a confirmed FIDO reset creates a blank key. The only
        // safe time to exclude none is AFTER reset succeeded and PIN is unset.
        // Add a passkey and non-reset profiles never use this shortcut.
        var compactAfterReset = !fitsFull && !addPasskey && profile.Reset == true;
        var sentCount = compactAfterReset ? 0 : excluded.Count;
        return new(compactAfterReset ? Measure(includeExclusions: false) : originalBytes,
            deviceLimit, effectiveLimit, excluded.Count, excluded.Sum(e => e.Length),
            maxLength, maxList, maxId, unsupported)
        {
            FullRequestBytes = originalBytes,
            TransmittedExclusionCount = sentCount,
            RequiresConfirmedReset = compactAfterReset
        };
    }
}
