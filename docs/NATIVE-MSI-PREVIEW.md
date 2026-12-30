# Passkey Desk SDK Preview 0.13.20 standalone MSI test

**Isolated pilot.** SDK Preview has its own MSI UpgradeCode, install directory, Start
menu shortcut, taskbar identity, ProgramData TOML and per-user settings/logs.
It does not replace, migrate or read the published 0.12.1 configuration.

- Installed application: C:\Program Files\Passkey Desk SDK Preview
- Machine configuration: C:\ProgramData\PasskeyDesk-SDK-Preview\passkeydesk.toml
- Personal settings and logs: %LOCALAPPDATA%\Passkey Desk SDK Preview
- Preview policy registry: HKLM\SOFTWARE\Policies\PasskeyDeskSdkPreview
- Legacy %APPDATA%\Yubico\yubienroll\yubienroll.toml is never imported automatically.

The shared TOML directory is created with administrator/SYSTEM modification
rights and read-only access for local users. Run SDK Preview elevated to edit.
Preview administrative templates are intentionally not distributed. The same
Entra app registration as the installed-prerequisite variant can be used when
its delegated permissions and localhost callback are configured.

Browser sign-in uses MSAL with a static local success/error landing page and
does not bypass authentication. Users close the browser tab manually.



Use the 0.13.20 test MSI on Windows 11 x64. The MSI includes the .NET Desktop Runtime, Yubico SDK and Entra registration code. A clean test machine requires only the Passkey Desk MSI.

## Installation

- On a clean machine, install the MSI and open Passkey Desk as an administrator. Under **Settings → Help & About**, verify version **0.13.20** and the included SDK and runtime.
- On a machine with 0.12.1, **install the SDK Preview alongside** it. Confirm that both Start menu shortcuts and both entries in Installed apps remain present. The Preview starts with an empty tenant list and does **not** reuse production configuration. Set up a separate preview tenant/profile or deliberately import a vetted export. After uninstalling the Preview, verify that 0.12.1 and its configuration remain unchanged.
- Use a public-cloud Entra test tenant and test accounts in scope of its Passkey (FIDO2) policy. The policy must allow self-service setup for the Graph provisioning API. Use the configured Entra app registration with the required delegated Graph permissions and the `http://localhost` desktop redirect URI. An existing working YubiEnroll registration can be reused; creating another registration is not required. Do not remove redirect URIs from the production registration. The signing-in operator needs an Entra role that can manage authentication methods for the test user. [Microsoft Entra setup](https://learn.microsoft.com/en-us/entra/identity/authentication/how-to-enable-passkey-fido2)

## Graph binary encoding

The preview accepts valid padded Base64URL and standard Base64 challenge encodings alongside the documented unpadded Base64URL form, normalizing the challenge to canonical WebAuthn Base64URL before hashing. The application supports decoded challenges from 16 bytes through 64 KiB, including challenges exceeding the former 1 KiB limit. Only the fixed 32-byte SHA-256 client-data hash is given to the authenticator. The same decoder handles excluded credential IDs and user handles, accepting equivalent Base64 forms without dropping exclusions or altering the decoded IDs. Excluded credential IDs support both ordinary Base64URL and Microsoft's documented URL-token representation with a trailing padding-count digit (0, 1 or 2). Strictly valid ambiguous IDs retain both possible binary exclusions, and duplicate byte values are removed. Nonzero unused pad bits are not treated as an alternative credential encoding. The challenge retains strict canonical pad-bit validation; the opaque user handle retains its independent compatibility decoder. Their existing maximum lengths (1023 and 64 bytes) remain in effect. Malformed or out-of-range values are still rejected, with field-specific length/format-only diagnostics that omit credential and challenge data. Production 0.12.1 is unchanged.

## USB and NFC

1. Connect a spare YubiKey over **USB**. Sign in, disconnect any key used for administrator sign-in, and choose the intended target by its serial number. Use a test profile compatible with the target firmware.
2. Register the key to a test user. Confirm the result in Passkey Desk and check that the new registration appears under the intended user in **Manage user passkeys**. Verify that the recipient can sign in with the issued key. For a profile that sets a temporary PIN, confirm the applicable first-use PIN behavior and the handover message.
3. Repeat with a spare YubiKey on the **HID OMNIKEY 5022**, checking that Passkey Desk identifies the NFC connection. Keep the key on the reader during enrollment except when Passkey Desk asks for reinsertion. Test firmware **5.4.3** with a compatible basic profile and **5.7.4** with the profile settings used in the existing deployment.
4. On a test key that already has a working FIDO PIN, try **Add a passkey**. Verify that the old passkey and PIN still work. In a short batch, verify that each registration appears for the intended recipient and that a key already used in the batch cannot be issued again.

## Cancel and reset

- Cancel one sign-in and one PIN prompt to verify that the app returns control. If enrollment stops after the key was changed, check both the key and the user's Entra registrations before retrying.
- Test **Clear passkeys & PIN** only on a spare key whose FIDO credentials may be erased. Verify the selected key and acknowledge the reset before proceeding. When prompted, reconnect the same key. Verify the PIN status after the reset. A local reset leaves the user's Entra registrations in place.

If a test fails, record the connection type, reader model, key model and firmware, operation and displayed outcome. Omit tenant and user identifiers, key serial numbers, PINs and tokens when sharing results publicly.

## Enrollment extension processing (introduced in 0.13.6)

The native client maps the Entra creation options to CTAP using the [YubicoLabs reference implementation](https://github.com/YubicoLabs/entraId-register-passkeys-on-behalf-of-users) and the official YubiKey .NET SDK, without a Python runtime or CLI. It honors the received HMAC and credential protection options rather than hard-coding the reference's policies. Level 1 remains compatible with older CTAP2 keys; enforced higher protection must be supported and confirmed in the authenticator output. The signed authenticator data is retained and the relevant decoded outputs are supplied to the Graph provisioning endpoint (beta starting with 0.13.19). Unrecognized or malformed extension inputs are rejected by name before key changes, with no raw values logged. Existing challenge, exclusion, target and expiry safeguards remain in place. Real USB/NFC registration in the pilot tenant is still required.


## Registration diagnosis and progress screen (0.13.7)

- The native operation screen now paints an opaque white backdrop so that key removal, reinsertion and touch instructions do not overlap the underlying wizard. The live progress step is visually prominent.
- A failed registration reports whether the **Microsoft Entra submission was reached**. If the operation failed before that step, the app did not send a registration POST, but the key's local FIDO state might still have changed. Check the key before any retry.
- SDK errors from FIDO2 carry their CTAP status and NFC command errors carry their APDU status, without disclosing PINs, challenges or credentials. **Settings → Activity log** records the failure stage, exception type and HRESULT. The registration summary is the single error surface.
- CI captures **native-sdk-progress.png**, validates the opaque background and updated NFC instruction, and tests the two different summary messages. These are synthetic Windows tests, **not** evidence that real USB or NFC registration works.
- No changes were made to production 0.12.1. Real registration with a spare key remains mandatory before considering SDK Preview ready.

## NFC removal/reinsertion detection (0.13.8)

- Uses the live Windows PC/SC state of the selected NFC reader (`SCardGetStatusChangeW`) instead of an SDK-enumerated ATR.
- Two absent states are required before the app asks for reinsertion, and two present states are required afterward. The existing `Open(key)` check then verifies the same serial, firmware and FIDO capability before any ResetCommand.
- Missing or unavailable reader, ambiguous PC/SC state and timeouts all stop without sending a reset command. USB detection is unchanged and production 0.12.1 remains untouched.
- Hardware-free Windows CI tests state decoding and a simulated remove/return/cancel sequence. Actual NFC registration still requires a successful real hardware test.

## Native SDK step diagnostics (0.13.9)

- The previous generic hardware error did not say which YubiKey SDK operation failed. The native enrollment path now labels opening the key, preflight status, NFC reconnection after removal, sending the reset command, reopening the key after reset, setting a new PIN, applying profile settings, verifying PIN and creating the FIDO2 credential.
- Failures show the **fixed operation label**, SDK exception type and numeric HRESULT (or CTAP/APDU status) without copying SDK exception messages, PINs, challenge data, Graph tokens or attestation bytes.
- Live operation progress also identifies verification, reset command and PIN configuration steps. No extra FIDO reset attempts or commands were introduced; no automatic retry of a destructive operation.
- CI tests that synthetic secret-bearing exception messages do **not** enter the diagnostic. This build is diagnostic and a real physical registration is still not verified. Production 0.12.1 remains unchanged.

## SDK method diagnostics and CTAP encoding regression tests (0.13.10)

- The previous USB-C test reached `session.MakeCredential(parameters)` and failed with `InvalidOperationException`, HRESULT `0x80131509`, without reaching the Graph POST. The existing diagnostic lacked the underlying SDK method.
- Native exceptions now include up to three allowlisted Yubico SDK, CBOR or cryptographic **method names** extracted from the exception stack. Messages, tokens, user values, PINs, challenge bytes and file paths are not copied.
- CI additionally exercises **actual Yubico SDK CBOR encoding** of synthetic Entra creation options with a long challenge, WebAuthn extensions, algorithms and exclusions. No device writes are needed.
- This is a diagnostic release and does not change registration or reset commands. Confirm the key's current FIDO state and avoid repeating a reset profile while investigating. Use an existing-PIN `Add a passkey` flow on a disposable test key where appropriate.
- Production 0.12.1 remains unchanged. Real USB/NFC registration in the pilot tenant is still required.

## CTAPHID response classification and Entra algorithm fidelity (0.13.11)

- The hardware screenshot of 0.13.10 showed `Yubico.YubiKey.Fido2.Commands.MakeCredentialResponse.GetData` throwing `InvalidOperationException`, after an USB-C makeCredential/touch operation. The original CTAP status was not recorded. No Graph submission occurred.
- Yubico SDK 1.18.2 computes `CtapStatus` from the low byte of `StatusWord`. An underlying CTAPHID_ERROR can be mapped to ISO 0x6700, 0x6A00, 0x6900 or 0x6F00. Those all end with 0x00 and may be treated as CTAP Ok before `GetData()` rejects the response. A synthetic SDK test reproduces this misclassification. An application error report now identifies the corresponding **known status class** when the SDK returns its exact fixed resource string. Unknown or localized messages remain undisclosed.
- Previous application code used the Yubico SDK constructor which inserted default ES256 and then appended Entra's offered algorithms. This could duplicate ES256 or add an algorithm not offered by Entra. `BuildCredentialParameters` now uses the SDK's explicit-algorithm constructor, exactly once per unique Entra algorithm.
- The real production request builder is exercised directly in synthetic tests, including a request that does **not** offer ES256, and no longer merely mimicked by a test-only duplicate. This fixes a definite input bug but has not yet been shown to fix the end-to-end hardware registration.
- No changes to FIDO reset sequences, touch handling, PIN policy, Graph submission or production 0.12.1. Do not retry a destructive profile when a no-reset Add a passkey flow on a disposable already-PIN-configured key is available.

## Read-only CTAP request check (0.13.12)

At **Review**, use **Check CTAP request (read-only)**. This performs an authenticated Graph `creationOptions` GET and reads the selected YubiKey's FIDO2 GetInfo properties. It encodes the request with the official Yubico SDK using an inert PIN-auth placeholder purely to measure it. It **does not reset FIDO, change a PIN, create a credential or POST registration to Entra**. The output shows only byte counts and limits. It never includes credentials, raw challenges, PINs or access tokens.

Normal enrollment repeats the same preflight **before any FIDO reset or PIN change**, and refuses oversized messages. Passing this check does not prove the USB HID transport will work. Version 0.13.11 still returned invalid HID length (0x6700) on real USB-C hardware; the precise cause is not yet demonstrated.

To avoid repeat destructive attempts, run the read-only request check first. Production 0.12.1 remains unchanged.


## Exclusion handling for verified FIDO reset (0.13.13)

- Real hardware preflight with firmware 5.8.0 reported a 1938-byte CTAP creation request against a 1536-byte device maximum, with 26 Entra exclusion credential candidates against a maximum of 8. This explains why SDK Preview 0.13.12 blocked BEFORE reset.
- Entra's complete exclusion candidates remain in memory. An oversized request is not blindly truncated.
- Normal **non-reset enrollment** and **Add a passkey** continue to use all exclusions and fail closed on an excessive list. A future batched GetAssertion probe (as implemented by Chromium) may permit these flows without removing exclusions.
- For an explicitly confirmed **reset profile**, if the full request does not fit, read-only preflight measures a *hypothetical* post-reset request without exclusions and reports both request lengths. The user must still confirm the destructive reset.
- During actual enrollment, the full FIDO reset must succeed on the selected serial, and a fresh GetInfo must confirm the PIN is now unset. The request size and limits are checked again on that same key before any new PIN is set. Only then may the credential request omit the old Entra exclusions, which cannot remain on the newly reset key.
- The original Entra exclusions are still checked against the new credential ID before any Graph POST. The Graph challenge, RP, user, public-key algorithms, attestation requirements and extensions are unchanged.
- Synthetic tests cover 26 exclusions / 1536-byte limit / 8-entry limit, enforce blocking of unreset and Add a passkey modes, and permit the shorter request only for a confirmed reset plan. An end-to-end physical registration is still required; no release to production.


## Physical FIDO reset touch prompt and CTAP status (0.13.14)

- On 0.13.13 hardware, the YubiKey continued blinking during the reset but the UI never explicitly asked the operator to touch it. The direct `ResetCommand` call blocks while waiting for physical presence and does not invoke `Fido2Session.KeyCollector`. This was a real missing UI instruction, unrelated to the Entra exclusion-list sizing fix.
- Immediately before `SendCommand(new ResetCommand())`, the SDK preview now displays **TOUCH THE YUBIKEY NOW** for USB, or **TOUCH AND HOLD** if the firmware advertises `LongTouchForReset`. On NFC, it instructs the operator to keep the key steady in the reader.
- The physical-confirmation message stays on the progress surface for the duration of a pending reset command. No extra modal confirmation, sleep, automatic reset retry or additional USB/NFC transport switch has been added.
- The UI no longer presents a misleading cancellable action while direct ResetCommand is already in progress. Existing cancellation before submission and the explicit destructive confirmation are unaffected.
- When the reset fails, the result reports the exact safe CTAP status (e.g. `ActionTimeout`, `NotAllowed`), its numeric code and ISO status word. No raw APDU payload, PIN or credential material is disclosed.
- Unit tests cover USB quick/long touch guidance and simulated reset responses. Windows UI smoke tests retain and screenshot the pending touch prompt; CI requires `native-sdk-reset-touch.png`. A successful hardware reset and completed Entra registration are **not yet validated**. Production version 0.12.1 remains untouched.


## Graph HTTP 400 diagnostics (0.13.15)

- The hardware pilot of 0.13.14 completed reset, PIN configuration and FIDO2 MakeCredential with two expected touches, but Microsoft Graph POST rejected the new key with **HTTP 400**. The app discarded the Graph error JSON, exposing only the status code. The underlying cause cannot be reconstructed from the old generic log.
- The response parser now reads a bounded 16 KiB Graph error body in memory, reports strict safe error/inner codes, an optional validated Graph request ID, and a **fixed reason category** such as policy, attestation, challenge, or credential validation. It does **not** show or save raw Graph error messages, request JSON, credentials, token values, email addresses or personal identifiers.
- A failed Graph POST after local MakeCredential now explicitly states that a new credential **may remain on the physical key** and asks the operator to inspect its local state and the Entra user's methods before attempting a new ceremony.
- Existing rejection semantics are retained: HTTP 400/403/409 are explicit rejections, not a basis for a replay of the same registration POST or a destructive FIDO reset. Timeout/server failures remain unknown outcomes.
- CI tests a synthetic HTTP 400 containing an email and fake secret, checks that only safe identifiers and categories appear, and verifies that the Graph POST cannot be replayed. Production 0.12.1 and FIDO/USB/NFC registration code remain unchanged.
- Entra v1.0 FIDO2 provisioning requires **Allow self-service setup** enabled in the Passkey (FIDO2) policy, per Microsoft Graph known issues. Check it as a policy prerequisite, but do not assume it explains this particular 400 without the error code. This release does not claim a successful hardware-to-Entra registration.


## Second physical touch for MakeCredential (0.13.16)

- On 0.13.15 USB-C, the first FIDO reset touch was clear, but the second MakeCredential touch was announced only with the vague string `Touch the selected YubiKey when prompted.` The SDK timed out in `Fido2Session.MakeCredential` with `TimeoutException (0x80131505)`. No Entra POST was reached.
- The Yubico .NET SDK `TouchFingerprintTask` invokes KeyCollector's `TouchRequest` on a worker thread. The notification may arrive only after a keep-alive is received, while MakeCredential is already blocking. It must not be relied upon as the first actionable GUI instruction.
- SDK Preview now sends an explicit **TOUCH THE YUBIKEY NOW — SECOND TOUCH** prompt **before** invoking synchronous MakeCredential after a confirmed FIDO reset, and again from the TouchRequest callback. The prompt stays visible while waiting, clearly distinct from the earlier FIDO-reset touch. For non-reset **Add a passkey**, the prompt correctly says to touch once, not second touch. NFC still instructs the operator to hold the key against the reader.
- No new UI confirmation click, artificial delay, repeated reset, altered PIN behavior, changed FIDO2 request or Graph submission. No destructive operation runs during tests. A MakeCredential touch timeout is now expressed as an actionable diagnostic.
- Unit tests cover the USB, NFC, after-reset and no-reset prompts. Windows UI smoke tests screenshot a simulated pending second touch in `native-sdk-passkey-touch.png`, required by the CI workflow. Actual physical confirmation and successful Entra registration remain to be established. Production 0.12.1 remains unchanged.


## Microsoft Graph FIDO2 POST interoperability test (0.13.17)

- The hardware pilot of 0.13.16 confirmed the second touch, generated a local credential, then received HTTP 400, `badRequest`. The app's previous `Caller authentication, privileges or permissions` category was a heuristic, not evidence of missing Graph rights.
- The previous diagnostic incorrectly matched the substring `authentication` in the literal type name `fido2AuthenticationMethod`, which can falsely classify a **missing entity** parsing error as a permission failure.
- GitHub [microsoftgraph/msgraph-beta-sdk-dotnet#941](https://github.com/microsoftgraph/msgraph-beta-sdk-dotnet/issues/941) documents an older Graph FIDO2 POST issue where **a top-level `@odata.type` field triggered a `badRequest` saying the request had no FIDO2 entity**. The report's workaround was to omit this discriminator. The current Microsoft Graph v1.0 docs still show the discriminator; this difference is therefore an **interoperability hypothesis**, not a proven v1.0 fix.
- This SDK Preview variant removes **only the root** `@odata.type` from the POST. It keeps the nested `webauthnPublicKeyCredential`, attestation response and extension output `@odata.type` fields unchanged, and keeps the original WebAuthn credential data, challenge, client origin, PIN and reset logic untouched.
- The diagnostics now explicitly identify a **missing FIDO2 entity** error and do not label it as a privileges issue merely because the error contains the string `fido2AuthenticationMethod`.
- CI mocks a Graph backend returning the exact known `badRequest` on top-level `@odata.type`, validates that the test-only request variant includes all required nested structures, and verifies **a single POST only**, never an automatic retry of a rejected registration.
- This change does not prove that the current Graph v1.0 service accepts the modified payload. Before any new hardware test, check for locally created Microsoft credentials on the test YubiKey and the corresponding Entra user's passkey methods. Prefer **Add a passkey** using an existing PIN rather than a destructive `Profile1` reset.
- Production 0.12.1 remains completely unchanged.


## Sparse Graph POST variant (0.13.18)

- The 0.13.17 hardware test failed with the same Microsoft Graph HTTP 400 / `badRequest` / **missing fido2AuthenticationMethod entity** message for an independent second test account, despite removing the root `@odata.type`.
- Our POST still included nested `@odata.type` annotations for `publicKeyCredential`, its attestation response and `clientExtensionResults`. An older Microsoft Graph beta SDK issue [#941](https://github.com/microsoftgraph/msgraph-beta-sdk-dotnet/issues/941) contains a minimal request that passed the initial entity-parsing error when those annotations were absent (it then failed later validation due to deliberately invalid sample credentials). The **current v1.0 documentation still shows annotations**, so this is strictly an interoperability test and not proof of a server-side fix.
- This SDK Preview version removes **all** OData type annotations from the POST. It sends `displayName`, `publicKeyCredential.id`, `publicKeyCredential.response.clientDataJSON`, and `publicKeyCredential.response.attestationObject` with the exact same values as before. If there are actual WebAuthn client extension output values, it still includes `clientExtensionResults` with those values but without the annotation; if no extension output is present, it omits the empty object.
- No changes to the key, FIDO PIN, NFC reader, reset, MakeCredential, AAGUID, attestation bytes, challenge, client origin, Graph endpoint or token. No retry or replay of rejected POST requests.
- CI tests a synthetic service that rejects annotated payloads with the exact known `badRequest` and accepts a sparse correctly shaped payload, including the original CBOR and client-data values. It also checks extension outputs and the single-POST rule. This does **not** establish that the live v1.0 service will accept the new request.
- Before a further physical test, inspect the existing local `login.microsoftonline.com` passkeys on the spare YubiKey and the methods stored in Entra. Prefer **Add a passkey** with an existing valid PIN instead of another destructive reset. Stop after one test. Production 0.12.1 remains unchanged.


## Released YubiEnroll contract alignment (0.13.19)

The operator confirmed the installed-prerequisite variant still works with the same app registration. The official released **YubiEnroll 1.2.0** MSI was therefore inspected directly. This comparison is distinct from the earlier YubicoLabs sample and the historical Graph issue. See [the evidence and comparison](YUBIENROLL-1.2.0-COMPATIBILITY.md).

- Both provisioning calls now use `/beta`, matching the released CLI. Other directory and management calls retain their existing endpoints. No automatic API-version fallback or repeated registration POST is introduced.
- MSAL now requests the same two delegated Graph permissions explicitly and shows account selection. MSAL supplies `offline_access` itself. App registration, tenant validation and account binding are unchanged.
- The POST always includes `displayName` and `clientExtensionResults`. The latter contains decoded authenticator extension results or `null`; it does not invent a `credProps` result. A buffered JSON body supplies an explicit content length.
- The WebAuthn attestation wrapper preserves the authenticator's format, original authenticator data (including AAGUID), and full attestation statement. It no longer substitutes `none` or clears AAGUID for an administrative provisioning request.
- A bounded, redacted Microsoft Graph error message is retained alongside the error code and request ID. It is labelled as the server message, not interpreted as a guessed permission or policy diagnosis.
- Regression checks compare the outgoing contract and original attestation bytes against the observed released-CLI behavior. These checks do **not** simulate proof that Microsoft accepts a registration.

**Validation limit:** this change corrects verified differences from the working CLI, but the cause of the last live HTTP 400 is still unproven because 0.13.18 discarded the actual server message. USB/NFC hardware and a real tenant are required to establish completed registration. Existing confirmed-reset, PIN, touch, target, expiry and no-replay rules remain in force. In particular, Add a passkey still stops if the user's exclusion list exceeds the authenticator's size limits; this change does not bypass that guard.


## CTAP2 canonical attestation encoding (0.13.20)

The live 0.13.19 registration still failed with HTTP 400 and the server message `ADRS operation CreatePasskeyAsync failed with HTTP status code 400 (BadRequest)`. That message identifies an unsuccessful service operation but does not name a rejected field.

A separate, reproducible protocol defect was then found in the outgoing attestation wrapper. The default .NET `CborWriter` uses `Strict` conformance. It accepts map keys in insertion order, so the wrapper emitted `fmt`, `authData`, `attStmt`. Both [WebAuthn Level 2 section 2.4](https://www.w3.org/TR/webauthn-2/#sctn-conformance-all) and [Level 3 section 2.4](https://www.w3.org/TR/2026/REC-webauthn-3-20260825/#sctn-conformance-all) require CTAP2 canonical CBOR. The released YubiEnroll client encodes the same outer map in the canonical order `fmt`, `attStmt`, `authData`.

- The attestation wrapper now uses `CborConformanceMode.Ctap2Canonical` explicitly.
- The original format, signed authenticator data and complete attestation statement remain unchanged. The change concerns the CBOR wrapper encoding.
- Regression checks reject the former wrapper with an independent CTAP2 canonical reader and validate the encoded attestation in the actual Graph POST. The existing preservation checks continue to exercise both `direct` and `none` creation options.
- Graph endpoints, token scopes, JSON properties, PIN configuration and key-reset behavior are unchanged from 0.13.19.

**Validation limit:** a strict local parser reproduces the defect and accepts the corrected encoding. This establishes a protocol correction, not proof that Microsoft's observed HTTP 400 was caused only by that defect. Hardware-to-Entra registration remains the required acceptance test.
