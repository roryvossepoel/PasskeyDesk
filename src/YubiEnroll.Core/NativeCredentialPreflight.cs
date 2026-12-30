using Yubico.YubiKey.Fido2;
using Yubico.YubiKey.Fido2.PinProtocols;

namespace YubiEnroll.Core;

// A read-only analysis of Entra's CTAP creation parameters and the selected
// authenticator's getInfo capabilities. No credential command or PIN is sent.
public sealed record NativeCredentialPreflight(
    int RequestBytes, int AuthenticatorLimit, int EffectiveLimit,
    int ExclusionCount, int TotalExcludedBytes, int LongestExcludedId,
    int? MaximumExclusionCount, int? MaximumCredentialId, bool UnsupportedProtocol)
{
    public bool IsWithinLimits => !UnsupportedProtocol && RequestBytes <= EffectiveLimit &&
        (MaximumExclusionCount is null || ExclusionCount <= MaximumExclusionCount) &&
        (MaximumCredentialId is null || LongestExcludedId <= MaximumCredentialId);

    public string Summary => $"CTAP request: {RequestBytes} bytes; authenticator limit: {AuthenticatorLimit} bytes; " +
        $"effective limit: {EffectiveLimit} bytes. Exclusion IDs: {ExclusionCount}; " +
        $"total excluded ID data: {TotalExcludedBytes} bytes; largest ID: {LongestExcludedId} bytes; " +
        $"maximum exclusion count: {MaximumExclusionCount?.ToString() ?? "not reported"}; " +
        $"maximum credential ID: {MaximumCredentialId?.ToString() ?? "not reported"}. " +
        (IsWithinLimits
            ? "The request fits the reported limits, but this does not prove that the USB-HID exchange succeeds."
            : "The request exceeds a reported limit or has unsupported PIN protocol metadata. No changes were made to the key.");

    public static NativeCredentialPreflight Inspect(NativeEnrollmentOptions options,
        AuthenticatorInfo info, ProfileSetup profile, bool addPasskey)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(profile);
        options.ThrowIfUnavailable();

        var parameters = NativeYubiKey.BuildCredentialParameters(options);
        var requiresEnterprise = options.Attestation == "enterprise" ||
            (!addPasskey && profile.RequireEa == true);
        if (requiresEnterprise) parameters.EnterpriseAttestation = EnterpriseAttestation.VendorFacilitated;
        options.Extensions.ApplyToSdk(parameters, info);

        var protocols = info.PinUvAuthProtocols;
        var protocol = protocols is { Count: > 0 } ? protocols[0] : PinUvAuthProtocol.ProtocolOne;
        var unsupported = protocols is { Count: 0 } ||
            protocol is not (PinUvAuthProtocol.ProtocolOne or PinUvAuthProtocol.ProtocolTwo);
        parameters.Protocol = protocol;
        // An inert placeholder models the full payload size after PIN verification.
        // It is used only for CBOR encoding and never transmitted.
        parameters.PinUvAuthParam = new byte[protocol == PinUvAuthProtocol.ProtocolTwo ? 32 : 16];
        int requestBytes = checked(1 + parameters.CborEncode().Length); // CTAP command byte included

        var deviceLimit = info.MaximumMessageSize ?? AuthenticatorInfo.DefaultMaximumMessageSize;
        if (deviceLimit < 1)
            throw new InvalidDataException("The selected YubiKey reported an invalid CTAP maximum message size.");

        // FidoTransform in SDK 1.18.x rejects messages with length >= 7609.
        const int sdkLimit = 7608;
        var excluded = options.ExcludedCredentialIds;
        return new(requestBytes, deviceLimit, Math.Min(deviceLimit, sdkLimit),
            excluded.Count, excluded.Sum(e => e.Length), excluded.Count == 0 ? 0 : excluded.Max(e => e.Length),
            info.MaximumCredentialCountInList, info.MaximumCredentialIdLength, unsupported);
    }
}
