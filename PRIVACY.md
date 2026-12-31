# Passkey Desk privacy policy

**Effective date:** 31 December 2026  
**Applies to:** Passkey Desk for YubiKeys, stable release 0.12.1. Development and preview builds may differ.

Passkey Desk is an independent Windows application maintained by Rory Vossepoel. It helps authorised IT operators prepare YubiKeys and manage FIDO2 passkey registrations in Microsoft Entra ID. The application does not collect or transmit usage telemetry, advertising data or analytics, and does not upload registration records or diagnostics to a service operated by the Passkey Desk maintainer.

## Information processed and why

| Information | Purpose |
| --- | --- |
| Tenant name and ID, public application (client) ID, redirect URI, key configuration profiles and optional handover templates | Connect to the selected organisation and apply the chosen enrollment workflow. |
| Administrator sign-in and authentication tokens | Authenticate to the selected Entra tenant and authorise requested operations. |
| Recipient name, sign-in name (UPN), email address, Entra user object ID and batch recipient lists | Find and verify the intended person, register or manage their passkeys and prepare optional handover information. |
| Key model, serial number, credential identifiers and registration details (including registration name and dates where available) | Identify the connected security key, inspect or manage passkeys and record the outcome of an operation. |
| PINs entered or generated during a key operation | Unlock or configure the key and, where selected, prepare a temporary PIN for handover. Existing PINs are not recorded in the registration log. |

Recipient information can be entered, pasted, imported from a CSV or obtained from the selected Entra tenant. Local key operations can also be performed without a tenant sign-in. Passkey Desk is not a password or private-key backup service.

## Network connections and third parties

- **Microsoft Entra ID and Microsoft Graph:** when an operator connects, searches for recipients, registers, inspects or removes a passkey, the application and its enrollment dependency communicate with the selected tenant's Microsoft services. Authentication, recipient identifiers, registration information and the requests needed to perform the selected operation are processed by Microsoft. Sign-in uses browser-based authentication; the application does not ask for or store the operator's Microsoft account password. See the [Microsoft privacy statement](https://privacy.microsoft.com/privacystatement).
- **Yubico tools:** the stable release calls the separately installed YubiEnroll CLI and YubiKey Manager CLI. They process the account, device, authentication and key information necessary for their respective operations. YubiEnroll may maintain its own sign-in cache. Configuration export does not copy this cache. See the [YubiEnroll documentation](https://docs.yubico.com/software/yubikey/tools/yubienroll/) and [Yubico's privacy notice](https://www.yubico.com/support/terms-conditions/privacy-notice/).
- **GitHub:** automatic release checks are enabled by default and can be disabled in app settings or managed by policy. When enabled, Passkey Desk requests public release information from the GitHub API and sends its installed version in the request's user agent. The request does not include tenant, recipient, key, credential or PIN details. GitHub may receive ordinary connection metadata such as an IP address. Opening downloads, documentation or support links in a browser is subject to the destination's privacy practices. See the [GitHub general privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement).

Passkey Desk does not send local logs, handover messages or recipient lists to GitHub for update checks. No registration information is sent to the project maintainer as part of normal application operation. A user's organisation and the services it uses may independently maintain their own authentication, security and audit records.

## Local storage and retention

| Storage | Default location and handling |
| --- | --- |
| Tenants and profiles | `%APPDATA%\Yubico\yubienroll\yubienroll.toml`, or an existing `%APPDATA%\yubienroll\yubienroll.toml`. Configuration changes may create exact backups beside the TOML file; the app retains the ten most recent backups. |
| Application preferences | `%LOCALAPPDATA%\Passkey Desk\Settings\settings.json`, per Windows user. Managed settings can also be read from Windows device policy. |
| Activity log | `%ProgramData%\Passkey Desk\Logs\activity.db`. Records local actions, warnings, errors and limited diagnostic details, such as a key serial number or operation result. Raw CLI transcripts and tokens are not recorded as activity diagnostics. |
| Registration log | `%ProgramData%\Passkey Desk\Logs\registrations.db`. Records recipient and tenant details, key model and serial, profile and registration name, attempt timestamps, outcome and configuration choices. |
| User-initiated exports | Activity TXT, registration/batch CSV and configuration TOML files are saved in the locations selected by the operator. They are separate copies outside the app's automatic retention. |

On a fresh installation, activity and registration logging are enabled with a 30-day retention period. Saving generated PINs is disabled by default. When explicitly enabled through settings or policy, generated temporary PINs may be saved in the registration database; their default retention is seven days, capped by the registration retention period. A shorter retention period and manual removal of stored PINs are available. Cleanup runs when the enabled log is opened or used; it does not automatically purge exported files or backups. Existing preferences and managed policies may override these defaults.

The log location and retention periods can be configured under **Settings → App settings → Log settings** or by the organisation's device policy. Logs use local SQLite databases, not application-level encrypted vaults. The app applies restricted Windows access permissions when creating the default shared log directory; an existing or custom directory may have different permissions. Organisations should restrict access, use appropriate device/storage encryption and protect copied records and exports.

## Handover and operator choices

Optional handover messages can contain recipient information and a temporary PIN. Choosing **Copy message** puts the displayed text on the Windows clipboard. For PIN-bearing messages and registration rows, Passkey Desk requests exclusion from clipboard history and synchronisation and attempts to clear its own clipboard entry after ten seconds or on normal exit. This is not a guarantee against other applications reading or retaining the clipboard. CSV exports omit the PIN column unless the operator selects **Include PINs** for that export. Treat such files as sensitive and remove them when no longer needed.

The operator or organisation can manage local settings, disable either log, disable the optional PIN logging and handover feature, and turn off automatic update checks, subject to managed policy. Turning off logging does not itself delete existing records. Administrators should review the configured log location, exports, configuration backups and any separate CLI caches when retiring a workstation or responding to a data access or deletion request. Removing an Entra registration or resetting a physical key is a separate operation; neither automatically removes local logs.

## Questions and requests

For recipient or employee information processed in an organisation's tenant or on its workstations, contact the organisation's IT administrator or privacy contact for access, correction, retention or deletion requests. The Passkey Desk maintainer has no access to those records through the application.

General product privacy questions can be raised through the [Passkey Desk issue tracker](https://github.com/roryvossepoel/PasskeyDesk/issues). It is public: do not post PINs, authentication tokens, tenant or user identifiers, key serial numbers or unredacted logs. This document will be updated when the stable application changes how it handles information.

See also the [FAQ](docs/FAQ.md#privacy) and [third-party notices](THIRD-PARTY-NOTICES.md).
