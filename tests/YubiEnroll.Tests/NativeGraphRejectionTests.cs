using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using YubiEnroll.Core;

internal static class NativeGraphRejectionTests
{
    private static HttpResponseMessage Failure(string message) => new(HttpStatusCode.BadRequest)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        {
            error = new
            {
                code = "badRequest",
                message,
                innerError = new
                {
                    code = "InvalidRequest",
                    requestId = "d2445634-abcd-4555-8000-0123456789ab"
                }
            }
        }), Encoding.UTF8, "application/json")
    };

    internal static async Task Run(Action<bool, string> check)
    {
        const string serverMessage = "The request is missing a fido2AuthenticationMethod entity with a displayName and publicKeyCredential in the request body.";
        using (var response = Failure(serverMessage))
        {
            var details = await NativeGraphRejection.DescribeAsync(response, default);
            check(details.Contains("Microsoft Graph message: " + serverMessage) &&
                details.Contains("Graph error code: badRequest") && details.Contains("inner code: InvalidRequest") &&
                details.Contains("d2445634-abcd-4555-8000-0123456789ab") &&
                !details.Contains("reason category") && !details.Contains("possible OData") &&
                !details.Contains("permissions"),
                "Graph diagnostics preserve the actual service explanation without guessing its cause");
        }

        const string jwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJwcmV2aWV3LXRlc3QifQ.QWxwaGFCZXRhR2FtbWFEZWx0YQ";
        var binary = new string('A', 80) + "_credential";
        using (var response = Failure("Validation failed for alex@example.test; token=short-secret; " +
            "Authorization: Bearer bearer-secret; detached " + jwt + "; bytes " + binary +
            "; pin='923146'; password=temporary-secret; client_secret=client-secret; " +
            "\"clientDataJSON\":\"private-client-data\"; attestationObject='private-attestation'; " +
            "credentialId=credential-secret; challenge=challenge-secret; userHandle=handle-secret."))
        {
            var details = await NativeGraphRejection.DescribeAsync(response, default);
            check(details.Contains("Validation failed") && details.Contains("[redacted]") &&
                new[] { "alex@example.test", "short-secret", "bearer-secret", jwt, binary, "923146",
                    "temporary-secret", "client-secret", "private-client-data", "private-attestation",
                    "credential-secret", "challenge-secret", "handle-secret" }
                    .All(secret => !details.Contains(secret, StringComparison.Ordinal)),
                "Server messages redact accounts, bearer tokens, JWTs, encoded credentials and named secret values");
        }

        using (var response = Failure("Value rejected.\r\nNext\tline\0\u202e remains diagnostic text."))
        {
            var details = await NativeGraphRejection.DescribeAsync(response, default);
            check(details.Contains("Value rejected.") && details.Contains("remains diagnostic text.") &&
                !details.Any(character => char.IsControl(character) ||
                    char.GetUnicodeCategory(character) == UnicodeCategory.Format),
                "Server messages cannot inject control characters or bidirectional formatting into diagnostics");
        }

        using (var response = Failure(string.Concat(Enumerable.Repeat("A useful diagnostic sentence. ", 160))))
        {
            var details = await NativeGraphRejection.DescribeAsync(response, default);
            check(details.Contains("A useful diagnostic sentence.") && details.Contains("[truncated]") &&
                details.Length < 1300 && details.Contains("d2445634-abcd-4555-8000-0123456789ab"),
                "Long service explanations are bounded without losing the support request ID");
        }

        using (var response = Failure(string.Concat(Enumerable.Repeat("Normal context. ", 62)) +
            "access_token=" + new string('T', 180)))
        {
            var details = await NativeGraphRejection.DescribeAsync(response, default);
            check(!details.Contains(new string('T', 10)) && details.Contains("[redacted]"),
                "Redaction precedes truncation so a long secret cannot leak a prefix at the length limit");
        }

        const string headerRequestId = "10234567-89ab-4cde-8f01-23456789abcd";
        using (var response = Failure("The request is invalid."))
        {
            response.Headers.TryAddWithoutValidation("request-id", headerRequestId);
            var details = await NativeGraphRejection.DescribeAsync(response, default);
            check(details.Contains(headerRequestId) && !details.Contains("d2445634-abcd-4555-8000-0123456789ab"),
                "The validated response request ID takes precedence over an embedded ID");
        }

        foreach (var body in new[]
        {
            "not-json private-response-body", "[]", "{\"error\":null}",
            "{\"error\":{\"code\":\"bad<script>\",\"message\":{\"token\":\"private-value\"}}}",
            new string('Z', 20 * 1024)
        })
        {
            using var response = new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            response.Headers.TryAddWithoutValidation("request-id", headerRequestId);
            var details = await NativeGraphRejection.DescribeAsync(response, default);
            check(details == "Graph request ID: " + headerRequestId,
                "Malformed or oversized Graph bodies retain the support ID without a raw-body fallback");
        }
    }
}
