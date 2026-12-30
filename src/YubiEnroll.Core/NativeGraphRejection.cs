using System.Net;
using System.Text;
using System.Text.Json;

namespace YubiEnroll.Core;

// Graph's response body can contain user identifiers, credential values,
// tokens or implementation details. Parse it in memory, show only a strictly
// validated Graph error identifier and a fixed, non-sensitive reason category.
public static class NativeGraphRejection
{
    private const int MaxErrorBodyBytes = 16 * 1024;

    public static async Task<string> DescribeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        var requestId = HeaderRequestId(response);
        string? code = null, subcode = null, category = null;
        if (response.Content is { Headers.ContentLength: null or <= MaxErrorBodyBytes } content)
        {
            try
            {
                await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                var buffer = new byte[MaxErrorBodyBytes + 1];
                var total = 0;
                while (total < buffer.Length)
                {
                    var n = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
                    if (n == 0) break;
                    total += n;
                }
                if (total > 0 && total <= MaxErrorBodyBytes)
                {
                    using var parsed = JsonDocument.Parse(buffer.AsMemory(0, total),
                        new JsonDocumentOptions { MaxDepth = 12, AllowTrailingCommas = false });
                    var root = parsed.RootElement;
                    if (TryObject(root, "error", out var error))
                    {
                        code = Identifier(error, "code");
                        category = Classify(SafeText(error, "message"));
                        if (TryObject(error, "innerError", out var inner) ||
                            TryObject(error, "innererror", out inner))
                        {
                            subcode = Identifier(inner, "code");
                            requestId ??= RequestId(inner);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or DecoderFallbackException)
            {
                // A missing or malformed Graph error body cannot block diagnostics
                // or cause private raw server content to be written to local logs.
            }
        }

        // No raw Graph message, response body or authentication data is emitted.
        var parts = new List<string>();
        if (code != null) parts.Add("Graph error code: " + code);
        if (subcode != null) parts.Add("inner code: " + subcode);
        if (category != null) parts.Add("reason category: " + category);
        if (requestId != null) parts.Add("Graph request ID: " + requestId);
        return parts.Count == 0 ? "No usable Graph error details were returned." : string.Join("; ", parts);
    }

    private static string? HeaderRequestId(HttpResponseMessage response)
    {
        foreach (var name in new[] { "request-id", "x-ms-request-id" })
            if (response.Headers.TryGetValues(name, out var values))
                foreach (var value in values)
                    if (Guid.TryParseExact(value, "D", out var id)) return id.ToString("D");
        return null;
    }

    private static string? RequestId(JsonElement owner)
    {
        foreach (var name in new[] { "request-id", "requestId" })
            if (owner.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
                Guid.TryParseExact(value.GetString(), "D", out var id))
                return id.ToString("D");
        return null;
    }

    private static bool TryObject(JsonElement owner, string name, out JsonElement value)
    {
        value = default;
        return owner.ValueKind == JsonValueKind.Object &&
            owner.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object;
    }

    private static string? Identifier(JsonElement owner, string name)
    {
        if (owner.ValueKind != JsonValueKind.Object ||
            !owner.TryGetProperty(name, out var field) || field.ValueKind != JsonValueKind.String ||
            field.GetString() is not { Length: > 0 and <= 100 } value ||
            value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')))
            return null;
        return value;
    }

    private static string SafeText(JsonElement owner, string name)
    {
        if (owner.ValueKind != JsonValueKind.Object ||
            !owner.TryGetProperty(name, out var field) || field.ValueKind != JsonValueKind.String)
            return "";
        // Match keywords only. Never copy error.message into a log or UI surface.
        return field.GetString() is { Length: <= 8192 } message ? message : "";
    }

    private static string? Classify(string message)
    {
        if (message.Length == 0) return null;
        var text = message.ToLowerInvariant();
        if (Has(text, "attestation", "certificate", "aaguid"))
            return "Authenticator attestation, certificate or AAGUID validation.";
        if (Has(text, "challenge", "expired", "expiration", "nonce"))
            return "WebAuthn challenge or expiry validation.";
        if (text.Contains("missing a fido2authenticationmethod entity", StringComparison.Ordinal) ||
            text.Contains("missing a fido2authenticationmethod", StringComparison.Ordinal))
            return "Graph did not recognize the POST body as a FIDO2 registration entity (possible OData discriminator issue).";
        if (Has(text, "self-service", "policy", "not enabled", "not allowed", "disabled"))
            return "Authentication method policy or enrollment eligibility.";
        if (Has(text, "already exists", "already registered", "duplicate credential"))
            return "Credential already exists or is duplicated.";
        if (Has(text, "relying party", "rp id", "rpId", "origin"))
            return "WebAuthn relying party or origin validation.";
        if (Has(text, "clientdata", "client data", "webauthn", "credential data"))
            return "WebAuthn client data or credential validation.";
        if (Has(text, "verification", "uv required", "user presence"))
            return "Authenticator user verification or presence.";
        // Do not match the generic word "authentication": it appears inside
        // Graph's own fido2AuthenticationMethod type and causes a false
        // permissions diagnosis for a malformed payload response.
        if (Has(text, "not authorized", "unauthorized", "insufficient permission",
            "insufficient privilege", "permission denied", "access denied",
            "missing permission", "requires authentication administrator"))
            return "Caller authorization, privileges or permissions.";
        return "Graph rejected the registration; no specific reason category identified.";
    }
    private static bool Has(string message, params string[] terms) =>
        terms.Any(term => message.Contains(term, StringComparison.OrdinalIgnoreCase));
}
