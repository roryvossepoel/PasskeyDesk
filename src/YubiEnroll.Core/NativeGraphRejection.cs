using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace YubiEnroll.Core;

// Retain the service's diagnostic instead of inferring a cause from keywords.
// Only error.message is eligible for display, after redaction and length limits;
// never copy the response body, headers or authentication material to the log.
public static class NativeGraphRejection
{
    private const int MaxErrorBodyBytes = 16 * 1024;
    private const int MaxSourceMessageChars = 8192;
    private const int MaxMessageChars = 1024;
    private const string Redacted = "[redacted]";
    private static readonly RegexOptions RedactionOptions = RegexOptions.CultureInvariant |
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking;
    private static readonly TimeSpan RedactionTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly Regex BearerToken = new(
        @"\bBearer\s+[A-Za-z0-9._~+/=\-]+", RedactionOptions, RedactionTimeout);
    private static readonly Regex SensitiveAssignment = new(
        """(\b(?:access[_-]?token|refresh[_-]?token|id[_-]?token|token|client[_-]?secret|authorization|password|pin|pincode|clientDataJSON|attestationObject|credential(?:Id)?|rawId|challenge|userHandle|userId)\b["']?\s*[:=]\s*)(?:"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|[^\s,;}\]]+)""",
        RedactionOptions, RedactionTimeout);
    private static readonly Regex JwtToken = new(
        @"\b[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]+",
        RedactionOptions, RedactionTimeout);
    private static readonly Regex EmailAddress = new(
        @"[\p{L}\p{N}.!#$%&'*+/=?^_`{|}~\-]+@[\p{L}\p{N}.\-]+",
        RedactionOptions, RedactionTimeout);
    private static readonly Regex EncodedValue = new(
        @"[A-Za-z0-9_+/=\-]{48,}", RedactionOptions, RedactionTimeout);

    public static async Task<string> DescribeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        var requestId = HeaderRequestId(response);
        string? code = null, subcode = null, message = null;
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
                        message = SafeMessage(error);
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

        var parts = new List<string>();
        if (code != null) parts.Add("Graph error code: " + code);
        if (subcode != null) parts.Add("inner code: " + subcode);
        if (message != null) parts.Add("Microsoft Graph message: " + message);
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

    private static string? SafeMessage(JsonElement owner)
    {
        if (owner.ValueKind != JsonValueKind.Object ||
            !owner.TryGetProperty("message", out var field) || field.ValueKind != JsonValueKind.String ||
            field.GetString() is not { Length: > 0 and <= MaxSourceMessageChars } raw)
            return null;

        // Normalize control/format characters without joining adjacent token parts.
        var normalized = new StringBuilder(raw.Length);
        foreach (var character in raw)
            normalized.Append(char.IsControl(character) || char.IsWhiteSpace(character) ||
                char.GetUnicodeCategory(character) == UnicodeCategory.Format ? ' ' : character);

        try
        {
            var message = BearerToken.Replace(normalized.ToString(), "Bearer " + Redacted);
            message = SensitiveAssignment.Replace(message, match => match.Groups[1].Value + Redacted);
            message = JwtToken.Replace(message, Redacted);
            message = EmailAddress.Replace(message, Redacted);
            message = EncodedValue.Replace(message, Redacted).Trim();
            if (message.Length == 0) return null;
            // Redact before truncating so a cutoff cannot expose a token prefix.
            if (message.Length > MaxMessageChars)
            {
                var length = char.IsHighSurrogate(message[MaxMessageChars - 1])
                    ? MaxMessageChars - 1 : MaxMessageChars;
                message = message[..length] + "… [truncated]";
            }
            return message;
        }
        catch (RegexMatchTimeoutException)
        {
            // A diagnostic must remain optional; never fall back to the raw text.
            return "[message withheld: redaction could not complete]";
        }
    }
}
