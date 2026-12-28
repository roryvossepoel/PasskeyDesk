/*
Reference implementation copyright (c) 2024, Yubico AB.
BSD 2-Clause License

Copyright (c) 2024, Yubico Labs

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

*/
using System.Formats.Cbor;
using System.Text.Json;
using Yubico.YubiKey.Fido2;

namespace YubiEnroll.Core;

// Enrollment extension mapping based on YubicoLabs/entraId-register-passkeys-on-behalf-of-users,
// bulkRegistration/step2CreateAndActivateCredential.py (BSD-2-Clause, see THIRD-PARTY-NOTICES.md).
// The server supplies the policy; do not copy the sample's hard-coded creation options.
public sealed record NativeEnrollmentExtensionPlan(bool HmacSecret, int CredProtect);
public sealed record NativeEnrollmentExtensionResults(bool? HmacSecret, int? CredProtect);

public sealed record NativeEnrollmentExtensions(bool HmacCreateSecret, int CredentialProtectionPolicy,
    bool EnforceCredentialProtectionPolicy, bool CredProps)
{
    internal static NativeEnrollmentExtensions Parse(JsonElement key)
    {
        if (!key.TryGetProperty("extensions", out var extensions) || extensions.ValueKind == JsonValueKind.Null)
            return new(false, 0, false, false);
        if (extensions.ValueKind != JsonValueKind.Object)
            throw Invalid("Invalid WebAuthn extensions object.");
        bool hmac = false, enforce = false, credProps = false;
        int policy = 0;
        foreach (var field in extensions.EnumerateObject())
        {
            if (field.Name == "@odata.type" || field.Value.ValueKind == JsonValueKind.Null) continue;
            switch (field.Name)
            {
                case "hmacCreateSecret":
                    hmac = ReadBool(field);
                    break;
                case "enforceCredentialProtectionPolicy":
                    enforce = ReadBool(field);
                    break;
                case "credProps":
                    credProps = ReadBool(field);
                    break;
                case "credentialProtectionPolicy":
                    policy = field.Value.ValueKind == JsonValueKind.String ? field.Value.GetString() switch
                    {
                        "userVerificationOptional" => 1,
                        "userVerificationOptionalWithCredentialIDList" => 2,
                        "userVerificationRequired" => 3,
                        _ => throw Invalid("Invalid credential protection policy.")
                    } : throw Invalid("Invalid credential protection policy.");
                    break;
                default:
                    // Report identifier only, never raw Graph data or extension values.
                    var name = field.Name.Length is > 0 and <= 64 &&
                        field.Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? field.Name : "(unrecognized)";
                    throw Invalid($"Unsupported WebAuthn extension: {name}.");
            }
        }
        if (enforce && policy == 0) throw Invalid("Credential protection enforcement requires a policy.");
        return new(hmac, policy, enforce, credProps);
    }

    private static bool ReadBool(JsonProperty field) => field.Value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw Invalid($"Invalid WebAuthn extension value: {field.Name}.")
    };

    // As in the Yubico reference client, level 1 is the baseline even on older CTAP2
    // keys without credProtect support. Never silently downgrade an enforced level 2/3.
    // hmacCreateSecret is a client request, not a mandatory authenticator capability.
    public NativeEnrollmentExtensionPlan Resolve(bool supportsHmacSecret, bool supportsCredProtect)
    {
        if (EnforceCredentialProtectionPolicy && CredentialProtectionPolicy > 1 && !supportsCredProtect)
            throw new InvalidDataException("The selected YubiKey does not support Microsoft's required credential protection policy.");
        return new(HmacCreateSecret && supportsHmacSecret, supportsCredProtect ? CredentialProtectionPolicy : 0);
    }

    // Exercise the same SDK parameter construction in automated tests and on hardware.
    public void ApplyToSdk(MakeCredentialParameters parameters, AuthenticatorInfo info)
    {
        var plan = Resolve(info.IsExtensionSupported(Extensions.HmacSecret), info.IsExtensionSupported(Extensions.CredProtect));
        if (plan.HmacSecret) parameters.AddHmacSecretExtension(info);
        if (plan.CredProtect != 0)
            parameters.AddCredProtectExtension((CredProtectPolicy)plan.CredProtect, info);
    }

    // The Yubico SDK returns encoded CBOR extension values. Only expose the two
    // understood registration outputs, never arbitrary extensions or key material.
    public NativeEnrollmentExtensionResults ReadResults(IReadOnlyDictionary<string, byte[]>? encoded)
    {
        bool? hmac = null;
        int? protect = null;
        try
        {
            if (HmacCreateSecret && encoded != null && encoded.TryGetValue("hmac-secret", out var value))
            {
                var reader = new CborReader(value);
                hmac = reader.ReadBoolean();
                if (reader.BytesRemaining != 0) throw new InvalidDataException("Invalid hmac-secret registration output.");
            }
            if (CredentialProtectionPolicy != 0 && encoded != null && encoded.TryGetValue("credProtect", out var protection))
            {
                var reader = new CborReader(protection);
                protect = reader.ReadInt32();
                if (reader.BytesRemaining != 0 || protect is < 1 or > 3)
                    throw new InvalidDataException("Invalid credential protection registration output.");
            }
        }
        catch (Exception ex) when (ex is CborContentException or InvalidOperationException or OverflowException)
        {
            throw new InvalidDataException("The YubiKey returned malformed WebAuthn extension output.");
        }
        var results = new NativeEnrollmentExtensionResults(hmac, protect);
        ValidateResults(results);
        return results;
    }

    private void ValidateResults(NativeEnrollmentExtensionResults? results)
    {
        if (results?.HmacSecret != null && !HmacCreateSecret ||
            results?.CredProtect != null && (CredentialProtectionPolicy == 0 || results.CredProtect is < 1 or > 3))
            throw new InvalidDataException("Unexpected WebAuthn extension output.");
        if (EnforceCredentialProtectionPolicy && CredentialProtectionPolicy > 1 &&
            (results?.CredProtect is not int level || level < CredentialProtectionPolicy))
            throw new InvalidDataException("The YubiKey did not return the required credential protection policy.");
    }

    // Match the native CTAP output names in the YubicoLabs Graph submission;
    // credProps is client-generated and discoverability is explicitly requested
    // through rk=true by the native enrollment engine.
    public Dictionary<string, object> BuildGraphResults(NativeEnrollmentExtensionResults? results)
    {
        ValidateResults(results);
        var output = new Dictionary<string, object>
        {
            ["@odata.type"] = "#microsoft.graph.webauthnAuthenticationExtensionsClientOutputs"
        };
        if (results?.HmacSecret is bool hmac) output["hmac-secret"] = hmac;
        if (results?.CredProtect is int policy) output["credProtect"] = policy;
        if (CredProps) output["credProps"] = new Dictionary<string, bool> { ["rk"] = true };
        return output;
    }

    private static InvalidDataException Invalid(string reason) =>
        new("Microsoft Entra returned invalid registration options. " + reason);
}
