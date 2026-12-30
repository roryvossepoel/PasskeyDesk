using System.Net;
using System.Formats.Cbor;
using Yubico.YubiKey.Fido2;
using Yubico.YubiKey.Fido2.Cose;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using YubiEnroll.Core;

internal static class NativeEnrollmentGraphTests
{
    private const string Upn = "alex@example.test";
    private const string Challenge = "AAECAwQFBgcICQoLDA0ODw";

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            answer(request, cancellationToken);
    }

    private static HttpResponseMessage Reply(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string Fixture(Clock clock, string relyingPartyId = "login.microsoftonline.com") => $$"""
        {
            "challengeTimeoutDateTime": "{{clock.Now.AddMinutes(6):O}}",
            "publicKey": {
                "rp": {"id": "{{relyingPartyId}}", "name": "Microsoft"},
                "user": {"id": "AQID", "name": "{{Upn}}", "displayName": "Alex Example"},
                "challenge": "{{Challenge}}",
                "pubKeyCredParams": [{"type": "public-key", "alg": -7}, {"type": "public-key", "alg": -8}],
                "excludeCredentials": [{"type": "public-key", "id": "-_8"}],
                "authenticatorSelection": {"authenticatorAttachment": "platform", "requireResidentKey": true, "userVerification": "required"},
                "attestation": "direct",
                "extensions": {"@odata.type": "#microsoft.graph.webauthnAuthenticationExtensionsClientInputs"}
            }
        }
        """;

    internal static async Task Run(Action<bool, string> check)
    {
        var clock = new Clock();
        var person = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        var token = (CancellationToken _) => Task.FromResult("mock");
        var fixture = Fixture(clock);
        // The released YubiEnroll 1.2.0 Entra client uses /beta for both requests.
        // Assert that contract explicitly; an in-memory handler cannot establish live Graph acceptance.
        var endpoint = $"https://graph.microsoft.com/beta/users/{person:D}/authentication/fido2Methods";
        var credential = new NativeEnrollmentCredential([0xfb], [0, 0xff]);
        var calls = new List<string>();
        byte[]? expectedHash = null;
        using var http = new HttpClient(new Handler(async (req, ct) =>
        {
            calls.Add(req.Method.Method);
            check(req.Headers.Authorization?.Parameter == "mock", "Native enrollment uses the connected delegate token");
            if (req.Method == HttpMethod.Get)
            {
                check(req.RequestUri!.AbsoluteUri == endpoint + "/creationOptions", "Creation options use the released YubiEnroll beta route and selected user object");
                return Reply(HttpStatusCode.OK, fixture);
            }
            check(req.Method == HttpMethod.Post && req.RequestUri!.AbsoluteUri == endpoint, "Registration uses the same beta route and reviewed user as creation options");
            check(req.Content!.Headers.ContentType?.MediaType == "application/json", "Registration is sent as a JSON object");
            var requestBytes = await req.Content!.ReadAsByteArrayAsync(ct);
            check(req.Content.Headers.ContentLength == requestBytes.Length,
                "Registration buffers one JSON body with the exact Content-Length used by the released CLI HTTP client");
            using var json = JsonDocument.Parse(requestBytes);
            var root = json.RootElement;
            var key = root.GetProperty("publicKeyCredential");
            check(root.GetProperty("displayName").GetString() == "Office key" &&
                key.GetProperty("id").GetString() == "-w" &&
                !root.TryGetProperty("@odata.type", out _) &&
                !key.TryGetProperty("@odata.type", out _) &&
                !key.GetProperty("response").TryGetProperty("@odata.type", out _) &&
                key.GetProperty("clientExtensionResults").ValueKind == JsonValueKind.Null,
                "Released CLI payload contract has no OData annotations and includes null when authenticator extensions are absent");
            var answer = key.GetProperty("response");
            var clientData = answer.GetProperty("clientDataJSON").GetString()!.Replace('-', '+').Replace('_', '/');
            var bytes = Convert.FromBase64String(clientData.PadRight((clientData.Length + 3) / 4 * 4, '='));
            using var clientJson = JsonDocument.Parse(bytes);
            check(SHA256.HashData(bytes).SequenceEqual(expectedHash!) &&
                clientJson.RootElement.GetProperty("type").GetString() == "webauthn.create" &&
                clientJson.RootElement.GetProperty("origin").GetString() == "https://login.microsoftonline.com" &&
                clientJson.RootElement.GetProperty("challenge").GetString() == Challenge &&
                !clientJson.RootElement.GetProperty("crossOrigin").GetBoolean() &&
                answer.GetProperty("attestationObject").GetString() == "AP8",
                "Graph receives the exact WebAuthn data hashed for the selected YubiKey");
            return Reply(HttpStatusCode.Created, """{"id":"method-1"}""");
        }));

        var graph = new NativeEnrollmentGraph(http, tenant, token, clock);
        var options = await graph.GetCreationOptionsAsync(person, "ALEX@example.test", default);
        check(options.TenantId == tenant && options.UserObjectId == person && options.UserName == Upn &&
            options.RelyingPartyId == "login.microsoftonline.com" &&
            options.ExpiresAt == clock.Now.AddMinutes(5) && options.Attestation == "direct" &&
            options.ResidentKeyRequired && options.UserVerificationRequired &&
            options.Algorithms.SequenceEqual([-7, -8]) && options.UserHandle.SequenceEqual(new byte[] { 1, 2, 3 }) &&
            options.ExcludedCredentialIds.Single().SequenceEqual(new byte[] { 0xfb, 0xff }),
            "Challenge carries Graph's authenticator requirements, target user and allowed lifetime");
        expectedHash = options.ClientDataHash;
        options.ClientDataHash[0] ^= 0xff;
        options.UserHandle[0] = 0xff;
        options.ExcludedCredentialIds[0][0] = 0;
        check(options.ClientDataHash.SequenceEqual(expectedHash) && options.UserHandle[0] == 1 &&
            options.ExcludedCredentialIds[0][0] == 0xfb, "Callers cannot mutate challenge, user handle or exclusions");

        var secondSession = new NativeEnrollmentGraph(http, tenant, token, clock);
        await Reject<ArgumentException>(() => secondSession.RegisterAsync(options, credential, "", default));
        await Reject<ArgumentException>(() => graph.RegisterAsync(options, new([0xfb, 0xff], [0]), "", default));
        await Reject<InvalidOperationException>(() => graph.RegisterAsync(options, credential, "", default, () => false));
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            await Reject<OperationCanceledException>(() => graph.RegisterAsync(options, credential, "", canceled.Token));
        }
        check(calls.SequenceEqual(["GET"]), "Wrong session, excluded ID, target change and cancellation stop before POST");
        var method = await graph.RegisterAsync(options, credential, "Office key", default);
        await Reject<InvalidOperationException>(() => graph.RegisterAsync(options, credential, "", default));
        check(method == "method-1" && calls.SequenceEqual(["GET", "POST"]), "A successful registration is completed exactly once");

        var laterOptions = await graph.GetCreationOptionsAsync(person, Upn, default);
        clock.Now = laterOptions.ExpiresAt;
        await Reject<InvalidOperationException>(() => graph.RegisterAsync(laterOptions, credential, "", default));
        check(calls.SequenceEqual(["GET", "POST", "GET"]), "Expired options cannot trigger Entra registration");
        clock.Now = clock.Now.AddMinutes(-5);

        // Microsoft also documents login.microsoft.com as an Entra relying-party ID.
        // Confirm that both the authenticator RP and the data submitted to Graph use that exact ID.
        var alternateFixture = Fixture(clock, "login.microsoft.com");
        using (var alternateHttp = new HttpClient(new Handler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get) return Reply(HttpStatusCode.OK, alternateFixture);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
            var clientData = body.RootElement.GetProperty("publicKeyCredential")
                .GetProperty("response").GetProperty("clientDataJSON").GetString()!;
            var data = clientData.Replace('-', '+').Replace('_', '/');
            var bytes = Convert.FromBase64String(data.PadRight((data.Length + 3) / 4 * 4, '='));
            using var json = JsonDocument.Parse(bytes);
            check(json.RootElement.GetProperty("origin").GetString() == "https://login.microsoft.com" &&
                json.RootElement.GetProperty("type").GetString() == "webauthn.create" &&
                json.RootElement.GetProperty("challenge").GetString() == Challenge,
                "Alternative Entra RP uses the matching WebAuthn origin in the Graph submission");
            return Reply(HttpStatusCode.Created, """{"id":"alternate-method"}""");
        })))
        {
            var alternateGraph = new NativeEnrollmentGraph(alternateHttp, tenant, token, clock);
            var alternateOptions = await alternateGraph.GetCreationOptionsAsync(person, Upn, default);
            check(alternateOptions.RelyingPartyId == "login.microsoft.com" &&
                alternateOptions.RelyingPartyName == "Microsoft",
                "Alternative Entra RP reaches the native YubiKey credential options");
            check(await alternateGraph.RegisterAsync(alternateOptions, credential, "Office key", default) == "alternate-method",
                "Alternative Entra RP completes the Graph registration request");
        }

        // The challenge may arrive padded or using standard Base64. The authenticator
        // must always hash canonical, unpadded WebAuthn Base64URL, not the wire spelling.
        var binaryChallenge = Enumerable.Repeat((byte)0xfb, 16).ToArray();
        var standardChallenge = Convert.ToBase64String(binaryChallenge);
        var urlChallenge = standardChallenge.TrimEnd('=').Replace('+', '-').Replace('/', '_');
        foreach (var (wire, canonical) in new[]
        {
            (Challenge + "==", Challenge),
            (urlChallenge, urlChallenge),
            (urlChallenge + "==", urlChallenge),
            (standardChallenge, urlChallenge),
            (standardChallenge.TrimEnd('='), urlChallenge)
        })
        {
            var wireFixture = fixture.Replace(Challenge, wire);
            using var wireHttp = new HttpClient(new Handler((_, _) =>
                Task.FromResult(Reply(HttpStatusCode.OK, wireFixture))));
            var wireGraph = new NativeEnrollmentGraph(wireHttp, tenant, token, clock);
            var wireOptions = await wireGraph.GetCreationOptionsAsync(person, Upn, default);
            var expectedData = JsonSerializer.SerializeToUtf8Bytes(new
            {
                type = "webauthn.create",
                challenge = canonical,
                origin = "https://login.microsoftonline.com",
                crossOrigin = false
            });
            check(wireOptions.ClientDataHash.SequenceEqual(SHA256.HashData(expectedData)),
                "Graph challenge is normalized without changing the bytes hashed for WebAuthn");
        }

        // A server-generated challenge can exceed the old 1 KiB application limit.
        // Confirm that both the CTAP hash and the Graph POST preserve every byte.
        foreach (var length in new[] { 1025, 4096, 65536 })
        {
            var longChallenge = Convert.ToBase64String(Enumerable.Range(0, length)
                .Select(i => (byte)(i % 251)).ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var longFixture = fixture.Replace(Challenge, longChallenge);
            byte[]? hash = null;
            using var longHttp = new HttpClient(new Handler(async (request, ct) =>
            {
                if (request.Method == HttpMethod.Get) return Reply(HttpStatusCode.OK, longFixture);
                using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
                var encoded = body.RootElement.GetProperty("publicKeyCredential")
                    .GetProperty("response").GetProperty("clientDataJSON").GetString()!;
                var data = encoded.Replace('-', '+').Replace('_', '/');
                var bytes = Convert.FromBase64String(data.PadRight((data.Length + 3) / 4 * 4, '='));
                using var clientJson = JsonDocument.Parse(bytes);
                check(clientJson.RootElement.GetProperty("challenge").GetString() == longChallenge &&
                    hash is { Length: 32 } && SHA256.HashData(bytes).SequenceEqual(hash),
                    "Long Graph challenge and authenticator hash survive registration without truncation");
                return Reply(HttpStatusCode.Created, """{"id":"long-challenge-method"}""");
            }));
            var longGraph = new NativeEnrollmentGraph(longHttp, tenant, token, clock);
            var longOptions = await longGraph.GetCreationOptionsAsync(person, Upn, default);
            hash = longOptions.ClientDataHash;
            check(hash.Length == 32 && await longGraph.RegisterAsync(longOptions, credential, "", default) == "long-challenge-method",
                "Registration supports the full challenge length " + length);
        }

        foreach (var (wire, reason) in new[]
        {
            (Challenge + "=", "incorrect padding"),
            (Challenge + "===", "excess padding"),
            (Challenge.Insert(2, "="), "internal padding"),
            (Challenge.Insert(2, " "), "whitespace"),
            ("A", "impossible encoded length"),
            ("AQID", "short challenge"),
            (new string('A', 87385), "oversized encoded challenge"),
            (Convert.ToBase64String(new byte[65537]).TrimEnd('='), "oversized decoded challenge"),
            (Challenge[..^1] + "x", "noncanonical trailing bits"),
            (urlChallenge[..1].Replace('-', '+') + urlChallenge[1..], "mixed alphabets")
        })
        {
            using var wireHttp = new HttpClient(new Handler((_, _) =>
                Task.FromResult(Reply(HttpStatusCode.OK, fixture.Replace(Challenge, wire)))));
            var wireGraph = new NativeEnrollmentGraph(wireHttp, tenant, token, clock);
            var failure = await Reject<InvalidDataException>(() => wireGraph.GetCreationOptionsAsync(person, Upn, default));
            check(failure.Message.Contains("Invalid challenge encoding", StringComparison.Ordinal) &&
                (wire.Length < 8 || !failure.Message.Contains(wire, StringComparison.Ordinal)),
                "Graph challenge diagnostics reject " + reason + " without exposing the challenge");
        }

        // Exercise all three Graph binary fields in a single realistic response.
        // Every exclusion must survive decoding; matching IDs must block the POST.
        var realisticChallenge = Convert.ToBase64String(new byte[4096]);
        foreach (var wireId in new[] { "-_8", "-_8=", "+/8", "+/8=" })
        {
            var responseFixture = fixture.Replace(Challenge, realisticChallenge)
                .Replace("AQID", "+/9=")
                .Replace("\"-_8\"", "\"" + wireId + "\", \"transports\": [\"usb\", \"nfc\"]");
            var posts = 0;
            using var responseHttp = new HttpClient(new Handler((request, _) =>
            {
                if (request.Method == HttpMethod.Get) return Task.FromResult(Reply(HttpStatusCode.OK, responseFixture));
                posts++;
                return Task.FromResult(Reply(HttpStatusCode.Created, """{"id":"method-2"}"""));
            }));
            var responseGraph = new NativeEnrollmentGraph(responseHttp, tenant, token, clock);
            var responseOptions = await responseGraph.GetCreationOptionsAsync(person, Upn, default);
            check(responseOptions.UserHandle.SequenceEqual(new byte[] { 0xfb, 0xff }) &&
                responseOptions.ExcludedCredentialIds.Single().SequenceEqual(new byte[] { 0xfb, 0xff }) &&
                responseOptions.ClientDataHash.Length == 32,
                "Graph binary fields decode consistently without dropping excluded credentials");
            await Reject<ArgumentException>(() => responseGraph.RegisterAsync(responseOptions, new([0xfb, 0xff], [0]), "", default));
            check(posts == 0, "A padded or standard-Base64 existing credential remains excluded");
            check(await responseGraph.RegisterAsync(responseOptions, credential, "", default) == "method-2" && posts == 1,
                "A different credential may be registered with normalized Graph options");
        }

        // Microsoft URL-token encoding replaces the '=' padding with a trailing
        // count digit, including 0 when no '=' is needed. The real 23- and
        // 65-character errors are 16- and 48-byte IDs plus that digit.
        foreach (var size in new[] { 16, 47, 48 })
        {
            var existingId = Enumerable.Range(0, size).Select(i => (byte)i).ToArray();
            var paddedId = Convert.ToBase64String(existingId);
            var canonicalId = paddedId.TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var urlToken = canonicalId + (paddedId.Length - paddedId.TrimEnd('=').Length);
            var observedFixture = fixture.Replace("-_8", urlToken);
            using var observedHttp = new HttpClient(new Handler((request, _) =>
            {
                if (request.Method != HttpMethod.Get) throw new InvalidOperationException("Excluded credential must not reach Graph POST.");
                return Task.FromResult(Reply(HttpStatusCode.OK, observedFixture));
            }));
            var observedGraph = new NativeEnrollmentGraph(observedHttp, tenant, token, clock);
            var observed = await observedGraph.GetCreationOptionsAsync(person, Upn, default);
            check(observed.ExcludedCredentialIds.Any(id => id.SequenceEqual(existingId)) &&
                observed.ExcludedCredentialIds.Count == (size == 47 ? 2 : 1) &&
                urlToken.Length == (size == 16 ? 23 : size == 48 ? 65 : 64),
                "Entra URL-token IDs decode to the original bytes with the correct padding count");
            foreach (var excludedId in observed.ExcludedCredentialIds)
                await Reject<ArgumentException>(() => observedGraph.RegisterAsync(observed, new(excludedId, [0]), "", default));
            check(true, "All credible interpretations of an Entra exclusion block identical credential registration");
        }

        // A genuine standard Base64URL value ending in a digit is not blindly truncated.
        var normalId = Convert.FromBase64String("AAE0");
        using (var normalHttp = new HttpClient(new Handler((_, _) =>
            Task.FromResult(Reply(HttpStatusCode.OK, fixture.Replace("-_8", "AAE0"))))))
        {
            var normalGraph = new NativeEnrollmentGraph(normalHttp, tenant, token, clock);
            var normal = await normalGraph.GetCreationOptionsAsync(person, Upn, default);
            check(normal.ExcludedCredentialIds.Single().SequenceEqual(normalId),
                "Ordinary credential IDs ending in digits are preserved");
        }

        foreach (var (fieldFixture, field, reason) in new[]
        {
            (fixture.Replace("-_8", "-_8=="), "excluded credential", "incorrect padding"),
            (fixture.Replace("-_8", "+_8"), "excluded credential", "mixed alphabet"),
            (fixture.Replace("-_8", "-_9"), "excluded credential", "noncanonical bits without a valid suffix"),
            (fixture.Replace("-_8", new string('A', 64) + "2"), "excluded credential", "incorrect URL-token count"),
            (fixture.Replace("-_8", Convert.ToBase64String(new byte[1024])), "excluded credential", "oversized ID"),
            (fixture.Replace("AQID", "AQID="), "user handle", "incorrect padding"),
            (fixture.Replace("AQID", Convert.ToBase64String(new byte[65])), "user handle", "oversized handle")
        })
        {
            using var badHttp = new HttpClient(new Handler((_, _) =>
                Task.FromResult(Reply(HttpStatusCode.OK, fieldFixture))));
            var badGraph = new NativeEnrollmentGraph(badHttp, tenant, token, clock);
            var failure = await Reject<InvalidDataException>(() => badGraph.GetCreationOptionsAsync(person, Upn, default));
            check(failure.Message.Contains("Invalid " + field + " encoding", StringComparison.Ordinal),
                "Malformed Graph " + field + " fails closed with field-specific diagnostics: " + reason);
        }

        foreach (var (badFixture, reason) in new[]
        {
            (fixture.Replace(Upn, "another@example.test"), "user"),
            (fixture.Replace("login.microsoftonline.com", "example.test"), "relying party"),
            (Fixture(clock, "login.microsoft.com.attacker.example"), "lookalike relying party"),
            (Fixture(clock, "sub.login.microsoft.com"), "unrecognized Entra subdomain"),
            (Fixture(clock, "login.microsoftonline.com.attacker.example"), "Microsoft login domain suffix attack"),
            (fixture.Replace(Challenge, "*"), "challenge"),
            (fixture.Replace("AQID", "AQID="), "user handle"),
            (fixture.Replace("\"attestation\": \"direct\"", "\"attestation\": \"unknown\""), "attestation"),
            (fixture.Replace("\"@odata.type\":", "\"unsupportedExtension\":"), "unsupported extension"),
            (fixture.Insert(fixture.IndexOf("\"challenge\":", StringComparison.Ordinal), "\"challenge\": \"duplicate\","), "duplicate challenge"),
            (fixture.Replace(clock.Now.AddMinutes(6).ToString("O"), clock.Now.AddMinutes(-1).ToString("O")), "expired challenge")
        })
        {
            using var malformed = new HttpClient(new Handler((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, badFixture))));
            var invalid = new NativeEnrollmentGraph(malformed, tenant, token, clock);
            await Reject<InvalidDataException>(() => invalid.GetCreationOptionsAsync(person, Upn, default));
            check(true, "Graph challenge validation rejects " + reason);
        }

        await TestReferenceExtensions(check, fixture, clock, tenant, person, token, credential);
        await TestCliExtensionContract(check, fixture, clock, tenant, person, token, credential);
        await TestOriginalAttestation(check, fixture, clock, tenant, person, token);


        // Microsoft Graph returned HTTP 400 after a locally created credential.
        // Preserve the useful service diagnosis and request ID while redacting
        // account identifiers and authentication values from the message.
        const string graphError = """
            {
              "error": {
                "code": "InvalidAttestationData",
                "message": "Attestation certificate rejected for alex@example.test; token=eyJhbGciOiVerySecret",
                "innerError": {
                  "code": "InvalidAaguid",
                  "request-id": "d2445634-abcd-4555-8000-0123456789ab"
                }
              }
            }
            """;
        var diagnosticHttp = new HttpClient(new Handler((request, _) =>
            Task.FromResult(Reply(request.Method == HttpMethod.Get
                ? HttpStatusCode.OK : HttpStatusCode.BadRequest,
                request.Method == HttpMethod.Get ? fixture : graphError))));
        var diagnosticGraph = new NativeEnrollmentGraph(diagnosticHttp, tenant, token, clock);
        var diagnosticOptions = await diagnosticGraph.GetCreationOptionsAsync(person, Upn, default);
        var failure400 = await Reject<NativeEnrollmentSubmissionException>(
            () => diagnosticGraph.RegisterAsync(diagnosticOptions, credential, "", default));
        check(!failure400.OutcomeUnknown &&
              failure400.Message.Contains("HTTP 400") &&
              failure400.Message.Contains("InvalidAttestationData") &&
              failure400.Message.Contains("InvalidAaguid") &&
              failure400.Message.Contains("Attestation certificate rejected") &&
              failure400.Message.Contains("d2445634-abcd-4555-8000-0123456789ab") &&
              !failure400.Message.Contains("alex@example.test") &&
              !failure400.Message.Contains("VerySecret"),
              "Graph HTTP 400 preserves the service diagnosis and request ID after redacting token and account data");
        await Reject<InvalidOperationException>(
            () => diagnosticGraph.RegisterAsync(diagnosticOptions, credential, "", default));

        var malformedResponse = Reply(HttpStatusCode.BadRequest, """
            {"error":{"code":"Invalid<script>","message":"access_token=secret-pin"}}
            """);
        var malformedDetails = await NativeGraphRejection.DescribeAsync(malformedResponse, default);
        check(!malformedDetails.Contains("Invalid<script>") &&
              !malformedDetails.Contains("secret-pin"),
              "Graph response parsing rejects unsafe error codes and redacts secret values");


        // Recorded error text is a parser-diagnostic fixture only. This test does
        // not reproduce Microsoft's parser or prove what caused a live HTTP 400.
        const string knownParserRejection = """
            {
              "error": {
                "code": "badRequest",
                "message": "The request is missing a fido2AuthenticationMethod entity with a displayName and publicKeyCredential in the request body. All other properties will be ignored."
              }
            }
            """;
        var exactCategory = await NativeGraphRejection.DescribeAsync(
            Reply(HttpStatusCode.BadRequest, knownParserRejection), default);
        check(exactCategory.Contains("The request is missing a fido2AuthenticationMethod entity") &&
              !exactCategory.Contains("Caller authentication") &&
              !exactCategory.Contains("permissions") &&
              !exactCategory.Contains("possible OData discriminator issue"),
            "Graph missing-entity message remains intact without an invented cause or permissions diagnosis");
        var contractPosts = 0;
        using (var compatibilityHttp = new HttpClient(new Handler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                check(request.RequestUri!.AbsoluteUri == endpoint + "/creationOptions",
                    "CLI serialization fixture obtains options from the beta endpoint");
                return Reply(HttpStatusCode.OK, fixture);
            }
            contractPosts++;
            check(request.Method == HttpMethod.Post && request.RequestUri!.AbsoluteUri == endpoint,
                "CLI serialization fixture submits to the matching beta endpoint");
            using var json = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
            var body = json.RootElement;
            var pk = body.GetProperty("publicKeyCredential");
            var response = pk.GetProperty("response");
            var matchesCliContract =
                body.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(new[] { "displayName", "publicKeyCredential" }) &&
                pk.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(new[] { "clientExtensionResults", "id", "response" }) &&
                response.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(new[] { "attestationObject", "clientDataJSON" }) &&
                !body.TryGetProperty("@odata.type", out _) &&
                body.GetProperty("displayName").GetString() == "Interop test key" &&
                !pk.TryGetProperty("@odata.type", out _) &&
                !response.TryGetProperty("@odata.type", out _) &&
                pk.GetProperty("clientExtensionResults").ValueKind == JsonValueKind.Null &&
                pk.GetProperty("id").GetString() == "-w" &&
                response.GetProperty("clientDataJSON").GetString() is { Length: > 0 } &&
                response.GetProperty("attestationObject").GetString() == "AP8";
            check(matchesCliContract,
                "Serialized field set matches released CLI: display name, credential ID, original response and null extensions");
            // Return a fixed synthetic response. Deliberately do not simulate a
            // server rule that accepts or rejects guessed request shapes.
            return Reply(HttpStatusCode.Created, """{"id":"interop-method"}""");
        })))
        {
            var interopGraph = new NativeEnrollmentGraph(compatibilityHttp, tenant, token, clock);
            var interopOptions = await interopGraph.GetCreationOptionsAsync(person, Upn, default);
            var registered = await interopGraph.RegisterAsync(interopOptions, credential, "Interop test key", default);
            check(registered == "interop-method" && contractPosts == 1,
                "CLI serialization contract issues one POST and parses a synthetic 201 response");
        }
        // No fallback or automatic second POST: even an explicit validation 400
        // must never re-use the challenge or write a second local credential.
        foreach (var scenario in new[] { "rejected", "timeout", "server error", "missing ID", "unexpected success" })
        {
            var posts = 0;
            using var incomplete = new HttpClient(new Handler((request, _) =>
            {
                if (request.Method == HttpMethod.Get) return Task.FromResult(Reply(HttpStatusCode.OK, fixture));
                posts++;
                if (scenario == "timeout") throw new TaskCanceledException();
                return Task.FromResult(Reply(scenario switch
                {
                    "rejected" => HttpStatusCode.Forbidden,
                    "server error" => HttpStatusCode.BadGateway,
                    "unexpected success" => HttpStatusCode.OK,
                    _ => HttpStatusCode.Created
                }, "{}"));
            }));
            var failed = new NativeEnrollmentGraph(incomplete, tenant, token, clock);
            var request = await failed.GetCreationOptionsAsync(person, Upn, default);
            var error = await Reject<NativeEnrollmentSubmissionException>(() => failed.RegisterAsync(request, credential, "", default));
            await Reject<InvalidOperationException>(() => failed.RegisterAsync(request, credential, "", default));
            check(error.OutcomeUnknown == (scenario != "rejected") && posts == 1,
                "Native enrollment classifies partial outcome without replaying POST: " + scenario);
        }
    }

    private static async Task TestOriginalAttestation(Action<bool, string> check, string fixture, Clock clock,
        Guid tenant, Guid person, Func<CancellationToken, Task<string>> token)
    {
        // This synthetic SDK response tests the adapter's byte preservation.
        // It is not a hardware registration or a proof that Graph accepts it.
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = key.ExportParameters(false);
        var cose = new CborWriter();
        cose.WriteStartMap(5);
        cose.WriteInt32(1); cose.WriteInt32(2); // EC2
        cose.WriteInt32(3); cose.WriteInt32(-7); // ES256
        cose.WriteInt32(-1); cose.WriteInt32(1); // P-256
        cose.WriteInt32(-2); cose.WriteByteString(publicKey.Q.X!);
        cose.WriteInt32(-3); cose.WriteByteString(publicKey.Q.Y!);
        cose.WriteEndMap();

        var id = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        var aaguid = Enumerable.Range(17, 16).Select(i => (byte)i).ToArray();
        var authData = SHA256.HashData(Encoding.UTF8.GetBytes("login.microsoftonline.com"))
            .Concat(new byte[] { 0x45, 0, 0, 0, 0 }) // UP, UV, AT and counter
            .Concat(aaguid).Concat(new byte[] { 0, (byte)id.Length }).Concat(id).Concat(cose.Encode()).ToArray();
        var statement = new CborWriter();
        statement.WriteStartMap(2);
        statement.WriteTextString("alg"); statement.WriteInt32(-7);
        statement.WriteTextString("sig"); statement.WriteByteString(new byte[] { 0x30, 0x06, 0x02, 0x01, 0x01, 0x02, 0x01, 0x01 });
        statement.WriteEndMap();
        var statementBytes = statement.Encode();
        var ctap = new CborWriter();
        ctap.WriteStartMap(3);
        ctap.WriteInt32(1); ctap.WriteTextString("packed");
        ctap.WriteInt32(2); ctap.WriteByteString(authData);
        ctap.WriteInt32(3); ctap.WriteEncodedValue(statementBytes);
        ctap.WriteEndMap();
        var made = new MakeCredentialData(ctap.Encode());

        foreach (var requestedAttestation in new[] { "direct", "none" })
        {
            var responseFixture = fixture.Replace("\"attestation\": \"direct\"", "\"attestation\": \"" + requestedAttestation + "\"");
            var posts = 0;
            using var http = new HttpClient(new Handler(async (request, ct) =>
            {
                if (request.Method == HttpMethod.Get) return Reply(HttpStatusCode.OK, responseFixture);
                posts++;
                using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
                var response = body.RootElement.GetProperty("publicKeyCredential").GetProperty("response");
                var encoded = response.GetProperty("attestationObject").GetString()!;
                var value = encoded.Replace('-', '+').Replace('_', '/');
                var submitted = Convert.FromBase64String(value.PadRight((value.Length + 3) / 4 * 4, '='));
                // WebAuthn requires CTAP2 canonical CBOR. Consume every field,
                // including the nested attestation statement, under that mode.
                // The default reader accepts out-of-order map keys and cannot
                // detect the noncanonical wrapper produced by 0.13.19.
                var cbor = new CborReader(submitted, CborConformanceMode.Ctap2Canonical);
                var count = cbor.ReadStartMap() ?? throw new InvalidOperationException("Expected definite attestation map.");
                var fieldNames = new List<string>();
                string? format = null;
                byte[]? sentAuthData = null, sentStatement = null;
                for (var i = 0; i < count; i++)
                {
                    var field = cbor.ReadTextString();
                    fieldNames.Add(field);
                    switch (field)
                    {
                        case "fmt": format = cbor.ReadTextString(); break;
                        case "authData": sentAuthData = cbor.ReadByteString(); break;
                        case "attStmt": sentStatement = cbor.ReadEncodedValue(disableConformanceModeChecks: false).ToArray(); break;
                        default: throw new InvalidOperationException("Unexpected WebAuthn attestation field.");
                    }
                }
                cbor.ReadEndMap();
                check(fieldNames.SequenceEqual(["fmt", "attStmt", "authData"]) && cbor.BytesRemaining == 0,
                    "Complete attestation object uses CTAP2 canonical CBOR, including nested statement, when preference is " + requestedAttestation);
                check(count == 3 && cbor.BytesRemaining == 0 && format == "packed" &&
                    sentAuthData?.SequenceEqual(authData) == true && sentStatement?.SequenceEqual(statementBytes) == true &&
                    sentAuthData.AsSpan(37, 16).SequenceEqual(aaguid),
                    "Released CLI attestation contract preserves original format, AAGUID, authenticator data and statement when preference is " + requestedAttestation);
                return Reply(HttpStatusCode.Created, """{"id":"attestation-contract"}""");
            }));
            var graph = new NativeEnrollmentGraph(http, tenant, token, clock);
            var options = await graph.GetCreationOptionsAsync(person, Upn, default);
            check(options.Attestation == requestedAttestation, "Attestation preservation fixture retains the requested preference");
            var encodedAttestation = NativeYubiKey.EncodeWebAuthnAttestation(made);
            var credential = new NativeEnrollmentCredential(id, encodedAttestation);
            check(await graph.RegisterAsync(options, credential, "Attestation fixture", default) == "attestation-contract" && posts == 1,
                "Original authenticator attestation is serialized once without another ceremony");
        }
    }

    private static async Task TestCliExtensionContract(Action<bool, string> check, string fixture, Clock clock,
        Guid tenant, Guid person, Func<CancellationToken, Task<string>> token, NativeEnrollmentCredential credential)
    {
        const string metadata = "\"@odata.type\": \"#microsoft.graph.webauthnAuthenticationExtensionsClientInputs\"";
        // The released CLI sends auth_data.extensions, including null or an
        // empty map as returned. A requested credProps flag does not authorize
        // inventing a client result that is absent from the authenticator output.
        var responseFixture = fixture.Replace(metadata, metadata + ", \"credProps\": true");
        foreach (var scenario in new[] { "absent", "empty map", "returned values" })
        {
            using var http = new HttpClient(new Handler(async (request, ct) =>
            {
                if (request.Method == HttpMethod.Get) return Reply(HttpStatusCode.OK, responseFixture);
                using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
                var output = body.RootElement.GetProperty("publicKeyCredential").GetProperty("clientExtensionResults");
                if (scenario == "absent")
                    check(output.ValueKind == JsonValueKind.Null,
                        "CLI extension contract preserves absent authenticator outputs as explicit JSON null even when credProps was requested");
                else
                {
                    check(output.ValueKind == JsonValueKind.Object && !output.TryGetProperty("credProps", out _) &&
                        !output.TryGetProperty("@odata.type", out _),
                        "CLI extension contract adds no client-generated credProps or OData metadata");
                    if (scenario == "empty map")
                        check(!output.EnumerateObject().Any(), "CLI extension contract preserves an actual empty authenticator map");
                    else
                        check(output.EnumerateObject().Count() == 2 &&
                            !output.GetProperty("hmac-secret").GetBoolean() && output.GetProperty("credProtect").GetInt32() == 1,
                            "Returned authenticator extension values retain their original names and values even when not requested");
                }
                return Reply(HttpStatusCode.Created, """{"id":"extension-contract"}""");
            }));
            var graph = new NativeEnrollmentGraph(http, tenant, token, clock);
            var options = await graph.GetCreationOptionsAsync(person, Upn, default);
            IReadOnlyDictionary<string, byte[]>? encoded = scenario switch
            {
                "empty map" => new Dictionary<string, byte[]>(),
                "returned values" => new Dictionary<string, byte[]> { ["hmac-secret"] = [0xf4], ["credProtect"] = [0x01] },
                _ => null
            };
            var results = options.Extensions.ReadResults(encoded);
            check(options.Extensions.CredProps && results.HasAuthenticatorExtensions == (encoded != null),
                "Extension provenance distinguishes a missing map from a returned empty map");
            await graph.RegisterAsync(options, credential with { ExtensionResults = results }, "Extension fixture", default);
        }
    }

    private static async Task TestReferenceExtensions(Action<bool, string> check, string fixture, Clock clock,
        Guid tenant, Guid person, Func<CancellationToken, Task<string>> token, NativeEnrollmentCredential credential)
    {
        const string metadata = "\"@odata.type\": \"#microsoft.graph.webauthnAuthenticationExtensionsClientInputs\"";
        const string reference = "\"hmacCreateSecret\": true, \"enforceCredentialProtectionPolicy\": true, \"credentialProtectionPolicy\": \"userVerificationOptional\"";
        // Same extension values documented in Graph beta and observed in v1.0, combined
        // with the long challenge and URL-token exclusion that affected the hardware pilot.
        var realistic = fixture.Replace(metadata, metadata + ", " + reference)
            .Replace(Challenge, Convert.ToBase64String(new byte[4096])).Replace("-_8", "AAECAwQFBgcICQoLDA0ODw2")
            .Replace("\"platform\"", "\"cross-platform\"").Replace("login.microsoftonline.com", "login.microsoft.com");
        var posts = 0;
        using var http = new HttpClient(new Handler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get) return Reply(HttpStatusCode.OK, realistic);
            posts++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
            var output = body.RootElement.GetProperty("publicKeyCredential").GetProperty("clientExtensionResults");
            check(output.GetProperty("hmac-secret").GetBoolean() && output.GetProperty("credProtect").GetInt32() == 1,
                "The Graph POST carries returned CTAP extension values as the released YubiEnroll client does");
            check(!output.TryGetProperty("unrequested", out _) &&
                !output.TryGetProperty("@odata.type", out _),
                "Verified extension outputs remain intact but do not include an OData annotation");
            return Reply(HttpStatusCode.Created, """{"id":"reference-method"}""");
        }));
        var graph = new NativeEnrollmentGraph(http, tenant, token, clock);
        var options = await graph.GetCreationOptionsAsync(person, Upn, default);
        var ext = options.Extensions;
        check(ext.HmacCreateSecret && ext.CredentialProtectionPolicy == 1 && ext.EnforceCredentialProtectionPolicy &&
            options.ExcludedCredentialIds.Any(id => id.SequenceEqual(Enumerable.Range(0, 16).Select(i => (byte)i))),
            "Yubico reference extensions, long challenge and Entra legacy exclusions parse together");
        foreach (var hmac in new[] { false, true })
        foreach (var protect in new[] { false, true })
        {
            var plan = ext.Resolve(hmac, protect);
            check(plan.HmacSecret == hmac && plan.CredProtect == (protect ? 1 : 0),
                "Reference level 1 supports old and new authenticator capability combinations");
            var info = CreateAuthenticatorInfo(hmac, protect);
            // Exercise the exact production builder. The SDK's 2-argument
            // constructor silently adds ES256 and must not be used for Entra.
            var parameters = NativeYubiKey.BuildCredentialParameters(options);
            ext.ApplyToSdk(parameters, info);
            check(parameters.Algorithms.Select(x => (int)x.Item2).SequenceEqual(options.Algorithms),
                "Yubico MakeCredential algorithms match Entra exactly, without duplicate ES256 or unrequested fallback");
            var readOnly = NativeCredentialPreflight.Inspect(options, info, new ProfileSetup("Synthetic"), false);
            check(readOnly.IsWithinLimits && readOnly.AuthenticatorLimit == 4096 &&
                readOnly.ExclusionCount == options.ExcludedCredentialIds.Count && readOnly.RequestBytes > 0,
                "Read-only preflight measures Entra CBOR against authenticator maximum without changing a key");
            var encodedSdkRequest = parameters.CborEncode();
            check(options.ClientDataHash.Length == 32 && encodedSdkRequest.Length > 80 &&
                new CborReader(encodedSdkRequest, CborConformanceMode.Ctap2Canonical).ReadStartMap() is > 4,
                "Realistic Entra options produce a complete CTAP makeCredential CBOR request in the Yubico SDK");
            check((parameters.Extensions?.ContainsKey("hmac-secret") == true) == hmac &&
                (parameters.Extensions?.ContainsKey("credProtect") == true) == protect,
                "Actual SDK MakeCredential parameters contain only supported CTAP extensions");
        }

        var tight = new CborWriter();
        tight.WriteStartMap(3);
        tight.WriteInt32(1); tight.WriteStartArray(1); tight.WriteTextString("FIDO_2_0"); tight.WriteEndArray();
        tight.WriteInt32(3); tight.WriteByteString(new byte[16]);
        tight.WriteInt32(5); tight.WriteInt32(64);
        tight.WriteEndMap();
        var blocked = NativeCredentialPreflight.Inspect(options, new AuthenticatorInfo(tight.Encode()),
            new ProfileSetup("Synthetic"), false);
        check(!blocked.IsWithinLimits && blocked.RequestBytes > blocked.AuthenticatorLimit,
            "Oversize CTAP requests are blocked before any reset or credential creation");

        // Entra can send many exclusions for other registered physical keys.
        // A known-empty key AFTER a confirmed FIDO reset has none of them, but
        // unreset keys must retain all exclusions and fail closed.
        var exclusionItems = string.Join(", ", Enumerable.Range(0, 26).Select(i =>
            "{\"type\":\"public-key\",\"id\":\"" +
            Convert.ToBase64String(Enumerable.Repeat((byte)(i + 1), 48).ToArray())
                .TrimEnd('=').Replace('+', '-').Replace('/', '_') + "\"}"));
        var manyFixture = fixture.Replace(
            "[{\"type\": \"public-key\", \"id\": \"-_8\"}]", "[" + exclusionItems + "]");
        using (var manyHttp = new HttpClient(new Handler((_, _) =>
            Task.FromResult(Reply(HttpStatusCode.OK, manyFixture)))))
        {
            var manyGraph = new NativeEnrollmentGraph(manyHttp, tenant, token, clock);
            var manyOptions = await manyGraph.GetCreationOptionsAsync(person, Upn, default);
            var limited = CreateAuthenticatorInfo(false, false, 1536, 8, 128);
            var unreset = NativeCredentialPreflight.Inspect(manyOptions, limited,
                new ProfileSetup("NoReset", Reset: false), false);
            var addition = NativeCredentialPreflight.Inspect(manyOptions, limited,
                new ProfileSetup("Add", Reset: true), true);
            var predicted = NativeCredentialPreflight.Inspect(manyOptions, limited,
                new ProfileSetup("Reset", Reset: true), false);
            check(manyOptions.ExcludedCredentialIds.Count == 26 &&
                !unreset.IsWithinLimits && !unreset.RequiresConfirmedReset &&
                !addition.IsWithinLimits && !addition.RequiresConfirmedReset,
                "26 exclusions over the hardware limit block non-reset and Add passkey enrollment");
            check(predicted.IsWithinLimits && predicted.RequiresConfirmedReset &&
                predicted.TransmittedExclusionCount == 0 && predicted.ExclusionCount == 26 &&
                predicted.FullRequestBytes > 1536 && predicted.RequestBytes < 1536 &&
                NativeYubiKey.BuildCredentialParameters(manyOptions).ExcludeList?.Count == 26,
                "Only a confirmed-reset profile may use the smaller no-exclusions request; original exclusions stay available");
        }

        var encoded = new Dictionary<string, byte[]>
        {
            ["hmac-secret"] = [0xf5], ["credProtect"] = [0x01]
        };
        var results = ext.ReadResults(encoded);
        check(results.HmacSecret == true && results.CredProtect == 1, "Authenticator CBOR booleans and integers are decoded");
        check(ext.ReadResults(null) == new NativeEnrollmentExtensionResults(null, null),
            "An older CTAP2 authenticator may omit level-1 and optional HMAC outputs");
        check(await graph.RegisterAsync(options, credential with { ExtensionResults = results }, "Reference key", default) == "reference-method" && posts == 1,
            "Reference serialization is submitted once and parses the synthetic success response");

        // Entra may request an algorithm list without ES256. Our builder must
        // not insert the SDK's default ES256 behind the server's back.
        var eddsaOnly = fixture.Replace(
            """{"type": "public-key", "alg": -7}, {"type": "public-key", "alg": -8}""",
            """{"type": "public-key", "alg": -8}""");
        using (var eddsaHttp = new HttpClient(new Handler((_, _) =>
            Task.FromResult(Reply(HttpStatusCode.OK, eddsaOnly)))))
        {
            var eddsaGraph = new NativeEnrollmentGraph(eddsaHttp, tenant, token, clock);
            var request = await eddsaGraph.GetCreationOptionsAsync(person, Upn, default);
            var parameters = NativeYubiKey.BuildCredentialParameters(request);
            check(parameters.Algorithms.Count == 1 && (int)parameters.Algorithms[0].Item2 == -8,
                "Graph EdDSA-only request is not silently augmented with ES256");
        }

        foreach (var (policy, level) in new[] { ("userVerificationOptionalWithCredentialIDList", 2), ("userVerificationRequired", 3) })
        {
            var stricter = new NativeEnrollmentExtensions(true, level, true, true);
            await Reject<InvalidDataException>(() => Task.FromResult(stricter.Resolve(true, false)));
            await Reject<InvalidDataException>(() => Task.FromResult(stricter.ReadResults(null)));
            await Reject<InvalidDataException>(() => Task.FromResult(stricter.ReadResults(encoded)));
            await Reject<InvalidDataException>(() => Task.FromResult(stricter.BuildGraphResults(null)));
            var supported = stricter.Resolve(true, true);
            var answer = stricter.ReadResults(new Dictionary<string, byte[]> { ["credProtect"] = [(byte)level] });
            check(supported.CredProtect == level && answer.CredProtect == level &&
                stricter.BuildGraphResults(answer)?.ContainsKey("credProtect") == true &&
                stricter.BuildGraphResults(answer)?.ContainsKey("credProps") != true,
                "Enforced " + policy + " requires and preserves the returned protection level");
        }
        foreach (var wrong in new byte[][] { [0x01], [0xf5, 0x00], [0xff], [] })
            await Reject<InvalidDataException>(() => Task.FromResult(ext.ReadResults(new Dictionary<string, byte[]> { ["hmac-secret"] = wrong })));
        foreach (var wrong in new byte[][] { [0x00], [0x04], [0xf5], [0x01, 0x00] })
            await Reject<InvalidDataException>(() => Task.FromResult(ext.ReadResults(new Dictionary<string, byte[]> { ["credProtect"] = wrong })));
        await Reject<InvalidDataException>(() => Task.FromResult(ext.ReadResults(new Dictionary<string, byte[]> { ["unsupported-output"] = [0x01] })));
        check(true, "Malformed CBOR extension outputs fail before the POST");

        foreach (var (input, message) in new[]
        {
            ("\"hmacCreateSecret\": \"true\"", "hmacCreateSecret"),
            ("\"credProps\": 1", "credProps"),
            ("\"credentialProtectionPolicy\": \"unknown\"", "credential protection policy"),
            ("\"enforceCredentialProtectionPolicy\": true", "requires a policy"),
            ("\"unexpectedExtension\": \"do-not-log-this-value\"", "unexpectedExtension")
        })
        {
            using var badHttp = new HttpClient(new Handler((_, _) =>
                Task.FromResult(Reply(HttpStatusCode.OK, fixture.Replace(metadata, input)))));
            var badGraph = new NativeEnrollmentGraph(badHttp, tenant, token, clock);
            var failure = await Reject<InvalidDataException>(() => badGraph.GetCreationOptionsAsync(person, Upn, default));
            check(failure.Message.Contains(message, StringComparison.OrdinalIgnoreCase) && !failure.Message.Contains("do-not-log-this-value"),
                "Invalid or unknown extension fails with a safe targeted diagnostic");
        }
    }

    private static AuthenticatorInfo CreateAuthenticatorInfo(bool hmac, bool protect,
        int maxMessage = 4096, int? maxExclusions = null, int? maxIdLength = null)
    {
        var writer = new CborWriter();
        writer.WriteStartMap(5 + (maxExclusions.HasValue ? 1 : 0) + (maxIdLength.HasValue ? 1 : 0));
        writer.WriteInt32(1); writer.WriteStartArray(1); writer.WriteTextString("FIDO_2_0"); writer.WriteEndArray();
        writer.WriteInt32(2); writer.WriteStartArray((hmac ? 1 : 0) + (protect ? 1 : 0));
        if (hmac) writer.WriteTextString("hmac-secret");
        if (protect) writer.WriteTextString("credProtect");
        writer.WriteEndArray();
        writer.WriteInt32(3); writer.WriteByteString(new byte[16]);
        writer.WriteInt32(4); writer.WriteStartMap(1); writer.WriteTextString("rk"); writer.WriteBoolean(true); writer.WriteEndMap();
        writer.WriteInt32(5); writer.WriteInt32(maxMessage);
        if (maxExclusions is int exclusions) { writer.WriteInt32(7); writer.WriteInt32(exclusions); }
        if (maxIdLength is int length) { writer.WriteInt32(8); writer.WriteInt32(length); }
        writer.WriteEndMap();
        return new AuthenticatorInfo(writer.Encode());
    }

    private static async Task<T> Reject<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T rejected) { return rejected; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
