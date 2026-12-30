# Registration contract observed in released YubiEnroll 1.2.0

## Evidence

The operator confirmed the installed-prerequisite application still registers keys with the same Entra app registration. On 2026-12-30 the published Windows MSI was downloaded from the link on [Yubico Downloads](https://www.yubico.com/support/download/) and inspected without running enrollment, signing in, or accessing hardware. [Yubico installation documentation](https://docs.yubico.com/software/yubikey/tools/yubienroll/installation.html) identifies the Windows MSI distribution.

- Package: `https://downloads.yubico.com/support/yubienroll-1.2.0-win64.msi`
- MSI SHA-256: `da71ed2ccebe58735b087a42881c6edc93d796812427199ab3cb3d743233d095`
- Bundled executable SHA-256: `4fe22d45191c35653920962f26e4facc2d760b3052e74bdeaed984b5b8fb9f96`
- Package metadata: `yubienroll`, version `1.2.0`, `Apache-2.0`.
- The bundled `yubienroll.clients.entra`, `yubienroll.helper.authenticator`, and `fido2.client` modules were inspected as Python bytecode. The observed behavior below is from the actual released CLI, not an assumption about the separate YubicoLabs sample. No CLI binary or Python runtime is bundled into SDK Preview.

## Observed contract and changes

| Part | Released YubiEnroll 1.2.0 | SDK Preview 0.13.20 |
| --- | --- | --- |
| Provisioning base | Graph base URL plus `/beta` | Same public-cloud beta provisioning route |
| Creation options | `GET /users/{id}/authentication/fido2Methods/creationOptions` | Same endpoint, selected-user binding retained |
| Registration | `POST /users/{id}/authentication/fido2Methods` | Same endpoint, one submission only |
| Permissions | Explicit `UserAuthenticationMethod.ReadWrite.All`, `User.ReadBasic.All`, `offline_access` | Same delegated Graph scopes; MSAL manages its reserved OIDC scopes |
| Account selection | `prompt=select_account` | MSAL `Prompt.SelectAccount` |
| POST envelope | Always `displayName` and `publicKeyCredential` | Same |
| Credential fields | `id`, `response`, `clientExtensionResults` | Same, with no OData annotations |
| Empty extensions | Raw authenticator extensions or null | Null without an authenticator extensions map; empty map stays empty |
| Nonempty extensions | Raw CTAP map | Understood CTAP outputs `hmac-secret` and `credProtect`, validated and preserved; unsupported outputs stop instead of being silently dropped |
| Client `credProps` | Requested locally but not copied into Graph payload | No synthetic `credProps` in Graph payload |
| Attestation | Original format, authenticator data, full statement | Original values preserved, including when creation options say `none` |
| Attestation CBOR encoding | CTAP2 canonical, with outer keys `fmt`, `attStmt`, `authData` | Explicit CTAP2 canonical writer; original authenticator data and statement bytes retained |
| Client-data origin | `https://` plus RP ID | Same, within the accepted Entra RP IDs |
| Client-data JSON | Type, canonical challenge, origin, crossOrigin false | Same fields; exactly the bytes hashed for MakeCredential are submitted |
| HTTP body | Buffered JSON with content length | Buffered UTF-8 JSON with content length |

The original SDK branch instead used `/v1.0`, `.default`, optional/modified extension output, and a browser-style `none` attestation conversion that changed authenticator data. `/v1.0` itself is documented by Microsoft; its existence was not an invalid assumption. The issue is that the preview had not matched the actual working CLI's complete request contract.

The native SDK retains explicit target checks, user verification, user presence, RP verification, expiry, anti-replay behavior, and mandatory credential protection enforcement. It does not copy the CLI's forgiving exclusion-list repair: ambiguous legacy encodings still retain both candidate exclusions, and excessive lists remain blocked unless a reset has already been explicitly confirmed and completed.

## Verification and limits

Automated tests assert the selected-user beta paths, body framing, envelope/null representation, decoded CTAP values, absence of invented fields, and preservation of original SDK attestation data for both `direct` and `none` creation options. Test credentials and service responses are synthetic. They verify conversion and request behavior; they cannot establish acceptance by Microsoft Entra.

The previous parser threw away `error.message`, so the last live HTTP 400 cannot be assigned a verified cause from the existing screenshot or logs. SDK Preview now retains a bounded redacted server message with its error code and request ID, without classifying the message into a guessed permission or policy error.

A real hardware-to-Entra registration is still required. There is no claim here that the API version, attestation conversion, or extensions alone caused the failure. Production 0.12.1 remains a separate working application.


## Follow-up after the 0.13.19 hardware test

The 0.13.19 hardware attempt still returned a generic ADRS `CreatePasskeyAsync` HTTP 400. Comparing decoded field values had missed the outer CBOR map ordering: `fmt`, `authData`, `attStmt` was not CTAP2 canonical. The default .NET writer and reader use `Strict`, which does not enforce canonical ordering. A reader configured with `CborConformanceMode.Ctap2Canonical` rejects the old wrapper.

Version 0.13.20 explicitly uses CTAP2 canonical encoding. This satisfies [WebAuthn section 2.4](https://www.w3.org/TR/webauthn-2/#sctn-conformance-all) and matches the released Python client for the outer attestation map. The original authenticator data and attestation statement are preserved. The regression test now checks the encoded representation in addition to the decoded values. The remaining live acceptance limit above still applies.
