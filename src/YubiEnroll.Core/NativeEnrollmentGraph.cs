using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace YubiEnroll.Core;

public sealed record NativeEnrollmentCredential(byte[] CredentialId, byte[] AttestationObject,
    NativeEnrollmentExtensionResults? ExtensionResults = null);

public sealed class NativeEnrollmentSubmissionException : InvalidOperationException
{
    internal NativeEnrollmentSubmissionException(bool outcomeUnknown, string message, Exception? inner = null)
        : base(message, inner) => OutcomeUnknown = outcomeUnknown;

    public bool OutcomeUnknown { get; }
}

public sealed class NativeEnrollmentOptions
{
    private readonly byte[] _userHandle;
    private readonly byte[] _clientDataHash;
    private readonly IReadOnlyList<byte[]> _excludedCredentialIds;
    private readonly TimeProvider _clock;
    private int _submitted;

    internal NativeEnrollmentOptions(NativeEnrollmentGraph owner, TimeProvider clock, Guid userObjectId,
        string relyingPartyId, string relyingPartyName, string userName, string userDisplayName, byte[] userHandle, byte[] clientDataJson,
        int[] algorithms, IReadOnlyList<byte[]> excludedCredentialIds, string attestation,
        bool residentKeyRequired, bool userVerificationRequired, DateTimeOffset expiresAt, NativeEnrollmentExtensions extensions)
    {
        Owner = owner;
        _clock = clock;
        UserObjectId = userObjectId;
        RelyingPartyId = relyingPartyId;
        RelyingPartyName = relyingPartyName;
        UserName = userName;
        UserDisplayName = userDisplayName;
        _userHandle = userHandle;
        ClientDataJson = clientDataJson;
        _clientDataHash = SHA256.HashData(clientDataJson);
        Algorithms = Array.AsReadOnly(algorithms);
        _excludedCredentialIds = excludedCredentialIds;
        Attestation = attestation;
        ResidentKeyRequired = residentKeyRequired;
        UserVerificationRequired = userVerificationRequired;
        ExpiresAt = expiresAt;
        Extensions = extensions;
    }

    internal NativeEnrollmentGraph Owner { get; }
    internal ReadOnlyMemory<byte> ClientDataJson { get; }
    public Guid TenantId => Owner.TenantId;
    public Guid UserObjectId { get; }
    public string RelyingPartyId { get; }
    public string RelyingPartyName { get; }
    public string UserName { get; }
    public string UserDisplayName { get; }
    public byte[] UserHandle => _userHandle.ToArray();
    public byte[] ClientDataHash => _clientDataHash.ToArray();
    public IReadOnlyList<int> Algorithms { get; }
    public IReadOnlyList<byte[]> ExcludedCredentialIds => _excludedCredentialIds.Select(id => id.ToArray()).ToArray();
    public string Attestation { get; }
    public bool ResidentKeyRequired { get; }
    public bool UserVerificationRequired { get; }
    public DateTimeOffset ExpiresAt { get; }
    public NativeEnrollmentExtensions Extensions { get; }

    public void ThrowIfUnavailable()
    {
        if (Volatile.Read(ref _submitted) != 0)
            throw new InvalidOperationException("The selected registration challenge has already been used.");
        if (_clock.GetUtcNow() >= ExpiresAt)
            throw new InvalidOperationException("The Microsoft Entra registration challenge expired.");
    }

    internal bool IsExcluded(byte[] credentialId) =>
        _excludedCredentialIds.Any(id => id.AsSpan().SequenceEqual(credentialId));

    internal void ClaimForSubmission()
    {
        ThrowIfUnavailable();
        if (Interlocked.Exchange(ref _submitted, 1) != 0)
            throw new InvalidOperationException("The selected registration challenge has already been used.");
    }
}

/// <summary>Registers a key with Graph v1.0 using the delegated session selected at Connect.</summary>
public sealed class NativeEnrollmentGraph
{
    // Graph v1.0 examples use the first RP; Microsoft's RP entity documentation also uses the second.
    // An unrecognized RP must never reach the YubiKey or influence clientDataJSON.
    internal const string EntraRelyingParty = "login.microsoftonline.com";
    internal const string AlternateEntraRelyingParty = "login.microsoft.com";
    // Graph challenges are opaque server data, not CTAP credential IDs. WebAuthn
    // hashes the clientDataJSON to 32 bytes before passing it to the authenticator.
    // Keep an explicit resource bound without imposing a 1 KiB protocol limit.
    private const int MaxChallengeBytes = 64 * 1024;
    private const int MaxCredentialIdBytes = 1023;
    private const int MaxAttestationBytes = 128 * 1024;
    private static readonly JsonDocumentOptions Options = new() { AllowDuplicateProperties = false };
    private readonly HttpClient _http;
    private readonly Func<CancellationToken, Task<string>> _silentToken;
    private readonly TimeProvider _clock;

    // The caller supplies the same redirect-disabled HttpClient and account-bound token callback as
    // ManagementGraph. No continuation URI, token or account can be supplied by a Graph response.
    public NativeEnrollmentGraph(HttpClient http, Guid tenantId, Func<CancellationToken, Task<string>> silentToken,
        TimeProvider? timeProvider = null)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("Select a valid Entra tenant.", nameof(tenantId));
        _http = http;
        _silentToken = silentToken;
        _clock = timeProvider ?? TimeProvider.System;
        TenantId = tenantId;
    }

    public Guid TenantId { get; }

    public async Task<NativeEnrollmentOptions> GetCreationOptionsAsync(Guid user, string expectedUpn, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(expectedUpn) || expectedUpn.Any(char.IsControl))
            throw new ArgumentException("Select a verified Entra sign-in name.", nameof(expectedUpn));
        var uri = new Uri(Methods(user).AbsoluteUri + "/creationOptions");
        ct.ThrowIfCancellationRequested();
        var token = await _silentToken(ct).ConfigureAwait(false);
        using var request = Request(HttpMethod.Get, uri, token);
        var issuedNoEarlierThan = _clock.GetUtcNow();
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Microsoft Entra did not issue registration options (HTTP {(int)response.StatusCode}).");

        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), Options);
            return ParseOptions(json.RootElement, user, expectedUpn, issuedNoEarlierThan);
        }
        catch (JsonException)
        {
            throw InvalidOptions();
        }
    }

    public async Task<string> RegisterAsync(NativeEnrollmentOptions options, NativeEnrollmentCredential credential,
        string displayName, CancellationToken ct, Func<bool>? stillCurrent = null)
    {
        if (!ReferenceEquals(options.Owner, this))
            throw new ArgumentException("These registration options belong to a different Entra session.", nameof(options));
        ct.ThrowIfCancellationRequested();
        options.ThrowIfUnavailable();
        if (credential.CredentialId is not { Length: > 0 and <= MaxCredentialIdBytes } ||
            credential.AttestationObject is not { Length: > 0 and <= MaxAttestationBytes } ||
            options.IsExcluded(credential.CredentialId))
            throw new ArgumentException("The key did not return valid attestation for a new passkey.", nameof(credential));
        displayName = displayName.Trim();
        if (displayName.Any(char.IsControl))
            throw new ArgumentException("The registration name contains an invalid character.", nameof(displayName));

        // Microsoft Graph expects the same client data bytes hashed for MakeCredential. The POST
        // contains the public credential and its attestation. The key's PIN stays on the client.
        // Interoperability pilot: Graph's older reported "missing entity" 400
        // was bypassed with a minimal unannotated POST. Removing only the root
        // @odata.type in 0.13.17 did not help on real hardware. Match the sparse
        // WebAuthn structure without ANY nested @odata.type annotations.
        // Keep the original signed credential data and extension result values.
        var publicKeyCredential = new Dictionary<string, object>
        {
            ["id"] = Encode(credential.CredentialId),
            ["response"] = new Dictionary<string, string>
            {
                ["clientDataJSON"] = Encode(options.ClientDataJson.Span),
                ["attestationObject"] = Encode(credential.AttestationObject)
            }
        };
        var extensions = options.Extensions.BuildGraphResults(credential.ExtensionResults);
        extensions.Remove("@odata.type");
        if (extensions.Count != 0)
            publicKeyCredential["clientExtensionResults"] = extensions;
        // DisplayName is optional according to Graph v1.0; the real enrollment
        // wizard always supplies it. Do not retry if the service rejects the POST.
        var payload = new Dictionary<string, object>
        {
            ["publicKeyCredential"] = publicKeyCredential
        };
        if (displayName.Length != 0) payload["displayName"] = displayName;
        // The last target check can read desktop selection state. Resume in the caller's context
        // and keep the check adjacent to dispatching the POST.
        using var request = Request(HttpMethod.Post, Methods(options.UserObjectId), await _silentToken(ct));
        request.Content = JsonContent.Create(payload);
        ct.ThrowIfCancellationRequested();
        if (stillCurrent != null && !stillCurrent())
            throw new InvalidOperationException("The selected key or account changed. Entra registration was not submitted.");
        options.ClaimForSubmission();

        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.Created)
            {
                // Auth and validation failures are explicit rejections. For other outcomes such as
                // a server error, the caller must check Entra and the key before trying again.
                var rejected = response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or
                    HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Conflict;
                var reason = $"HTTP {(int)response.StatusCode}";
                var diagnostic = await NativeGraphRejection.DescribeAsync(response, ct).ConfigureAwait(false);
                throw rejected
                    ? new NativeEnrollmentSubmissionException(false,
                        $"Microsoft Entra rejected the registration ({reason}). {diagnostic} Check the locally created passkey before any retry.")
                    : Unknown(reason + "; " + diagnostic);
            }
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), Options);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 and <= 4096 } methodId ||
                string.IsNullOrWhiteSpace(methodId) || methodId.Any(char.IsControl))
                throw Unknown("Missing registration ID");
            return methodId;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or JsonException)
        {
            throw Unknown(null, ex);
        }
    }

    private NativeEnrollmentOptions ParseOptions(JsonElement root, Guid user, string expectedUpn, DateTimeOffset issuedNoEarlierThan)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("challengeTimeoutDateTime", out var expires) ||
            expires.ValueKind != JsonValueKind.String || !expires.TryGetDateTimeOffset(out var expiresAt))
            throw InvalidOptions("The challenge has no valid expiry.");
        var latestExpiry = issuedNoEarlierThan.AddMinutes(5);
        if (expiresAt > latestExpiry) expiresAt = latestExpiry;
        if (expiresAt <= _clock.GetUtcNow()) throw InvalidOptions("The registration challenge expired.");

        var key = Property(root, "publicKey", JsonValueKind.Object);
        var relyingParty = Property(key, "rp", JsonValueKind.Object);
        var relyingPartyId = Text(relyingParty, "id");
        if (relyingPartyId is not (EntraRelyingParty or AlternateEntraRelyingParty))
            throw InvalidOptions("The relying party is not Microsoft Entra.");
        var account = Property(key, "user", JsonValueKind.Object);
        var userName = Text(account, "name");
        if (!userName.Equals(expectedUpn, StringComparison.OrdinalIgnoreCase))
            throw InvalidOptions("The response does not match the reviewed sign-in name.");

        // Graph documents unpadded Base64URL. Also tolerate structurally valid legacy
        // Base64/padded responses, but sign the canonical WebAuthn Base64URL representation.
        var challenge = Encode(DecodeGraphBinary(Text(key, "challenge"), 16, MaxChallengeBytes, "challenge"));
        var clientDataJson = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "webauthn.create",
            challenge,
            origin = "https://" + relyingPartyId,
            crossOrigin = false
        });

        var algorithms = Property(key, "pubKeyCredParams", JsonValueKind.Array).EnumerateArray().Select(ReadAlgorithm).Distinct().ToArray();
        if (algorithms.Length == 0) throw InvalidOptions("No credential algorithm was offered.");
        var excluded = new List<byte[]>();
        if (key.TryGetProperty("excludeCredentials", out var exclusions) && exclusions.ValueKind != JsonValueKind.Null)
        {
            if (exclusions.ValueKind != JsonValueKind.Array) throw InvalidOptions("Invalid excluded credentials.");
            foreach (var item in exclusions.EnumerateArray())
            {
                if (Text(item, "type") != "public-key") throw InvalidOptions("Unexpected excluded credential type.");
                foreach (var id in DecodeExcludedCredential(Text(item, "id")))
                    if (!excluded.Any(existing => existing.AsSpan().SequenceEqual(id)))
                        excluded.Add(id);
            }
        }

        var (residentKeyRequired, userVerificationRequired) = ReadSelection(key);
        var attestation = OptionalText(key, "attestation") ?? "none";
        if (attestation is not ("none" or "indirect" or "direct" or "enterprise"))
            throw InvalidOptions("Unknown attestation preference.");
        var extensions = NativeEnrollmentExtensions.Parse(key);

        return new(this, _clock, user, relyingPartyId, Text(relyingParty, "name"), userName, OptionalText(account, "displayName") ?? userName,
            DecodeGraphBinary(Text(account, "id"), 1, 64, "user handle", allowNonzeroPadBits: true), clientDataJson, algorithms, excluded,
            attestation, residentKeyRequired, userVerificationRequired, expiresAt, extensions);
    }

    private static (bool ResidentKeyRequired, bool UserVerificationRequired) ReadSelection(JsonElement key)
    {
        if (!key.TryGetProperty("authenticatorSelection", out var selection) || selection.ValueKind == JsonValueKind.Null)
            return (false, false);
        if (selection.ValueKind != JsonValueKind.Object) throw InvalidOptions("Invalid authenticator selection.");
        var attachment = OptionalText(selection, "authenticatorAttachment");
        // The v1.0 Entra example advertises "platform". This endpoint explicitly provisions roaming
        // security keys through CTAP, with physical device selection enforced by the application.
        if (attachment is not (null or "platform" or "cross-platform"))
            throw InvalidOptions("Unknown authenticator attachment.");
        var resident = OptionalText(selection, "residentKey");
        var verification = OptionalText(selection, "userVerification");
        if (resident is not (null or "required" or "preferred" or "discouraged") ||
            verification is not (null or "required" or "preferred" or "discouraged"))
            throw InvalidOptions("Unknown authenticator selection requirement.");
        var required = selection.TryGetProperty("requireResidentKey", out var field) && (field.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False or JsonValueKind.Null => false,
            _ => throw InvalidOptions("Invalid resident key requirement.")
        });
        return (resident == "required" || required, verification == "required");
    }

    private static int ReadAlgorithm(JsonElement value)
    {
        if (Text(value, "type") != "public-key" || !value.TryGetProperty("alg", out var alg) ||
            alg.ValueKind != JsonValueKind.Number || !alg.TryGetInt32(out var id))
            throw InvalidOptions("Invalid public-key algorithm.");
        return id;
    }

    private static Uri Methods(Guid user)
    {
        if (user == Guid.Empty) throw new ArgumentException("Select a valid Entra user.", nameof(user));
        return new($"https://graph.microsoft.com/v1.0/users/{user:D}/authentication/fido2Methods");
    }

    private static HttpRequestMessage Request(HttpMethod method, Uri uri, string token) =>
        new(method, uri) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) } };

    private static JsonElement Property(JsonElement owner, string name, JsonValueKind kind) =>
        owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out var value) && value.ValueKind == kind
            ? value
            : throw InvalidOptions();

    private static string Text(JsonElement owner, string name) =>
        OptionalText(owner, name) ?? throw InvalidOptions();

    private static string? OptionalText(JsonElement owner, string name)
    {
        if (owner.ValueKind != JsonValueKind.Object) throw InvalidOptions();
        if (!owner.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } text ||
            string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))
            throw InvalidOptions();
        return text;
    }

    private static string Encode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // Graph's v1.0 creationOptions documentation describes unpadded Base64URL,
    // but the beta creationOptions and v1.0 fido2Methods GET documentation also
    // describe Entra's URL-token encoding: the final digit is the padding count.
    // In practice both formats occur. A suffix of 1 can be ambiguous with an
    // ordinary valid Base64URL ID. Preserve both possible binary exclusions
    // rather than silently dropping a credential or guessing its identity.
    private static IReadOnlyList<byte[]> DecodeExcludedCredential(string text)
    {
        const string field = "excluded credential";
        var candidates = new List<byte[]>();
        InvalidDataException? standardFailure = null;
        try
        {
            candidates.Add(DecodeGraphBinary(text, 1, MaxCredentialIdBytes, field));
        }
        catch (InvalidDataException ex)
        {
            standardFailure = ex;
        }

        if (text.Length > 1 && text.Length <= ((MaxCredentialIdBytes + 2) / 3) * 4 + 1 &&
            (text[^1] is '0' or '1' or '2'))
        {
            var padding = text[^1] - '0';
            var payload = text[..^1];
            if (payload.Length % 4 != 1 && (4 - payload.Length % 4) % 4 == padding &&
                payload.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            {
                try
                {
                    var legacy = DecodeGraphBinary(payload + new string('=', padding), 1, MaxCredentialIdBytes, field);
                    if (!candidates.Any(id => id.AsSpan().SequenceEqual(legacy)))
                        candidates.Add(legacy);
                }
                catch (InvalidDataException)
                {
                    // Not a valid URL token; an independently valid standard ID
                    // is still usable. If neither format works, fail closed below.
                }
            }
        }

        if (candidates.Count == 0)
            throw standardFailure ?? InvalidOptions("Invalid excluded credential encoding.");
        return candidates;
    }

    // Graph's binary fields use Base64URL. Valid standard Base64 and correctly
    // padded variants carry the same bytes; decode all of these fields consistently.
    // RFC 4648 §3.5 permits decoders to accept unused nonzero pad bits.
    // The compatibility option is restricted to the opaque user handle; challenges
    // and excluded credential candidates use canonical bits and explicit formats.
    // Malformed alphabet, padding, and sizes still fail closed.
    private static byte[] DecodeGraphBinary(string text, int minLength, int maxLength, string field,
        bool allowNonzeroPadBits = false)
    {
        var maxEncodedLength = ((maxLength + 2) / 3) * 4;
        if (text.Length > maxEncodedLength)
            throw InvalidOptions($"Invalid {field} encoding (encoded length {text.Length} exceeds limit {maxEncodedLength}).");

        var unpadded = text.TrimEnd('=');
        var padding = text.Length - unpadded.Length;
        var hasUrlAlphabet = unpadded.Contains('-') || unpadded.Contains('_');
        var hasStandardAlphabet = unpadded.Contains('+') || unpadded.Contains('/');
        if (unpadded.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '+' or '/')) ||
            (hasUrlAlphabet && hasStandardAlphabet))
            throw InvalidOptions($"Invalid {field} encoding (encoded length {text.Length}; unexpected or mixed alphabet).");

        var remainder = unpadded.Length % 4;
        var expectedPadding = (4 - remainder) % 4;
        if (remainder == 1 || (padding != 0 && (expectedPadding == 0 || padding != expectedPadding)))
            throw InvalidOptions($"Invalid {field} encoding (encoded length {text.Length}; invalid padding).");

        var canonical = unpadded.Replace('+', '-').Replace('/', '_');
        byte[] bytes;
        try
        {
            var base64 = canonical.Replace('-', '+').Replace('_', '/');
            bytes = Convert.FromBase64String(base64.PadRight(base64.Length + expectedPadding, '='));
        }
        catch (FormatException)
        {
            throw InvalidOptions($"Invalid {field} encoding (encoded length {text.Length}; invalid Base64).");
        }

        if (bytes.Length < minLength || bytes.Length > maxLength)
            throw InvalidOptions($"Invalid {field} encoding (decoded length {bytes.Length} outside {minLength}–{maxLength} bytes).");
        if (!allowNonzeroPadBits && Encode(bytes) != canonical)
            throw InvalidOptions($"Invalid {field} encoding (encoded length {text.Length}; noncanonical bits).");
        return bytes;
    }

    private static InvalidDataException InvalidOptions(string? reason = null) =>
        new(reason == null ? "Microsoft Entra returned invalid registration options." : "Microsoft Entra returned invalid registration options. " + reason);

    private static NativeEnrollmentSubmissionException Unknown(string? detail = null, Exception? inner = null) =>
        new(true, (detail == null ? "" : $"{detail}. ") + "The Entra registration outcome is unknown. Check the recipient and key before trying again.", inner);
}
