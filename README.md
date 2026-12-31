![Passkey Desk – YubiKey enrollment for Microsoft Entra ID on Windows via USB or NFC](assets/passkey-desk-header.svg)

# Passkey Desk for YubiKeys

Passkey Desk brings YubiEnroll CLI and YubiKey Manager CLI together in a Windows GUI. You can prepare and register a YubiKey on behalf of a Microsoft Entra ID user, or issue keys to a list of recipients imported from a CSV. Each enrollment profile can supply an optional handover message for the recipient. Already using a YubiKey? Choose **Add a passkey** to register an additional passkey without resetting the key. Its existing passkeys and PIN stay in place.

**[Download the Windows x64 MSI for 0.12.1](https://github.com/roryvossepoel/PasskeyDesk/releases/download/v0.12.1/PasskeyDesk-0.12.1-win-x64.msi)** · [Complete ZIP](https://github.com/roryvossepoel/PasskeyDesk/releases/download/v0.12.1/PasskeyDesk-0.12.1-win-x64.zip) · [Release notes](https://github.com/roryvossepoel/PasskeyDesk/releases/tag/v0.12.1) · [All releases](https://github.com/roryvossepoel/PasskeyDesk/releases)

[System requirements](#system-requirements) · [Quick start](#quick-start) · [Your first registration](#your-first-registration) · [Batch enrollment](#batch-enrollment) · [Configure settings by policy](#configure-settings-with-group-policy-or-intune) · [Help & feedback](#help--feedback)

![Passkey Desk Home screen showing single-key setup, batch setup and passkey management](assets/home.png)

## System requirements

**Windows x64 and local administrator rights are required.**

Both CLIs can also be used independently. YubiKey Manager CLI and the .NET Desktop Runtime accept all stable versions from the tested minimum onward, including later major versions. Future major versions still need hands-on testing.

| Required component | Tested version | Used for | Download |
| --- | --- | --- | --- |
| YubiEnroll CLI | 1.2.0 | Applies enrollment profiles and registers YubiKeys for Entra users. | [Yubico downloads](https://www.yubico.com/support/download/#h-yubienroll) |
| YubiKey Manager CLI (`ykman`) | 5.9.2 | Identifies connected keys, inspects FIDO settings and performs FIDO resets. | [YubiKey Manager CLI releases](https://developers.yubico.com/yubikey-manager/Releases/) |
| .NET Desktop Runtime (x64) | 10.0.10 | Runs the Windows desktop interface. Select **.NET Desktop Runtime 10.0.10 or later** and the **Windows x64** installer. | [Microsoft .NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) |

## Quick start

1. **Prepare your workstation.** Install the three components listed above, then install the Passkey Desk MSI linked above.
2. **Prepare your tenant.** Configure the Entra app registration and permissions following [Yubico’s Entra setup guide](https://docs.yubico.com/software/yubikey/tools/yubienroll/yubienroll-entra.html).
3. **Open Passkey Desk.** Right-click **Passkey Desk** and select **Run as administrator**. Under **Settings → Help & About**, check that all three components appear as installed.

## Set up tenants and YubiKey profiles

Passkey Desk provides a graphical way to configure YubiEnroll CLI. It writes your Entra tenants and YubiKey profiles to `yubienroll.toml`, the configuration file YubiEnroll CLI uses for the current Windows user. The same tenants and profiles are available when you run the CLI directly.

1. **Settings → Tenants** — Add the Microsoft Entra tenant where you want to register keys. Give it a recognisable name and enter the tenant ID, client ID and redirect URI from your Entra setup.
   - **One multitenant app registration** — Register YubiEnroll in your management tenant for accounts in any organisational directory. Grant admin consent for the app’s delegated Microsoft Graph permissions in each customer tenant. In Passkey Desk, add one entry per customer using that customer’s **tenant ID** and the central app’s **client ID and redirect URI**. Selecting the entry signs you in to that customer tenant using the shared app. [Microsoft’s guide to cross-tenant consent](https://learn.microsoft.com/en-us/entra/identity/enterprise-apps/create-service-principal-cross-tenant)
   - **One app registration per tenant** — Register YubiEnroll separately in each tenant and grant consent there. For each Passkey Desk entry, use that tenant’s **tenant ID** and its own app’s **client ID and redirect URI**.

   In both setups, the person registering keys needs the appropriate Entra role in the target tenant. [YubiEnroll permissions](https://docs.yubico.com/software/yubikey/tools/yubienroll/yubienroll-entra.html#configuring-permissions)
2. **Settings → Profiles** — Create and name a YubiKey configuration profile. Choose what happens during setup, for example whether to keep existing passkeys or reset FIDO, and whether to generate a temporary PIN.

To make the same tenants and profiles available on multiple workstations, you can distribute them centrally with the optional ADMX template through Group Policy or an Intune configuration profile. They then appear in Passkey Desk, ready to select during registration. [Configure settings with Group Policy or Intune](#configure-settings-with-group-policy-or-intune)

## Your first registration

1. From **Home**, choose **Set up a YubiKey**. Sign in to the intended tenant and verify the recipient’s sign-in name.
2. Connect the recipient’s key via **USB**, or place an NFC-enabled key on the [HID OMNIKEY 5022 reader](https://www.hidglobal.com/products/omnikey-5022-reader). Select the recipient’s YubiKey in Passkey Desk. Check its serial number and review the profile before confirming. A FIDO reset erases the selected key’s existing FIDO passkeys and PIN.
3. Follow the prompts. On success, check the recipient and serial number together on the summary, then label the key. If the profile generated a temporary PIN, press and hold the eye to reveal it here.
4. If handover messages are enabled and the profile has a message, choose **Handover message** and select **Copy message** to copy the instructions for this recipient.

![Registration summary with a masked temporary PIN and the Handover message action for a fictional user](assets/screenshots/enroll-result.png)

[See an example handover message](docs/FAQ.md#how-do-i-configure-and-copy-a-handover-message)

## Batch enrollment

1. Choose **Set up multiple YubiKeys**. Select a tenant and profile, paste sign-in names or import a CSV, then check and review the recipients.
2. Select a key for each recipient. Label the registered key before choosing **Next user**. Swap it for a different key. Passkey Desk blocks keys already used in the batch.
3. In **Batch results**, search by name, UPN or serial and filter by status. Use the document icon to reopen a registered recipient’s handover message. **Export CSV…** exports the matching rows. PINs are opt-in for each export.

![Batch results with two registrations, masked PINs and handover icons](assets/screenshots/batch-results.png)

[CSV example and batch workflow](docs/FAQ.md#how-do-i-import-a-batch-and-what-if-a-row-is-highlighted)

## Manage keys and registrations

| If you need to… | Choose |
| --- | --- |
| Add a credential to an existing key and keep its other passkeys and PIN | **Add a passkey** |
| Inspect or remove a passkey stored on a connected key | **Passkeys on a YubiKey** |
| Inspect or remove a user’s registration in Microsoft Entra | **Manage user passkeys** |
| Clear all FIDO passkeys and the PIN on the physical key | **Clear passkeys & PIN**. Entra registrations remain on the account. |

On **Manage user passkeys**, choose **Check connected YubiKey…** to compare the selected user’s registrations with one USB or NFC key. An exact credential match enables an optional second removal. Confirm with the key’s FIDO PIN. The app verifies the key and passkey before submitting the Entra removal. It only attempts local removal after verifying the change in Entra. If Entra removal succeeds but the app cannot verify removal from the key, an amber result identifies what to check. [Passkey removal and NFC reset troubleshooting](docs/FAQ.md#what-do-the-passkey-removal-results-mean) **Passkeys on a YubiKey** still works without a tenant sign-in.

## Privacy

Passkey Desk does not collect or send usage telemetry. [Privacy policy](PRIVACY.md) · [Data handling, logging defaults and update checks](docs/FAQ.md#what-data-does-passkey-desk-process-and-share)

## Activity and registration logs

- **Settings → Activity log** records actions, warnings and errors. Search by key serial number to trace an operation, such as a FIDO reset.
- **Settings → Registration log** shows which key was registered for which recipient, when, and with what result. Search by user, tenant or serial number, then export the filtered records to CSV.

Under **Settings → App settings → Log settings**, you can enable each log independently. To keep generated temporary PINs, enable **Save registration records** and **Save generated PINs**. Saving generated PINs is off by default. PIN retention defaults to seven days and is limited by the record retention period. Both CSV exports omit the PIN column unless **Include PINs** is selected for that export. Existing PINs are never recorded.

## Configure settings with Group Policy or Intune

Use the same [ADMX template](policy/PasskeyDesk.admx) and [English ADML](policy/en-US/PasskeyDesk.adml) to configure Passkey Desk through Group Policy or an Intune configuration profile.

- **Entra tenants** — Choose which tenants are available for registration.
- **YubiKey configuration profiles** — Create your own named profiles and choose settings such as FIDO reset, temporary PIN generation and PIN change on first use.
- **Handover messages** — Control availability through app policy and supply message text per profile.
- **Logging** — Choose the log folder and retention period, enable activity and registration logging independently, and decide whether to save generated PINs in registration records.

Passkey Desk reads the current policy settings from the Windows registry each time it starts. Once Group Policy or Intune has applied a change to the device, reopen Passkey Desk to use the updated settings.

[Deploy Passkey Desk with Intune](docs/INTUNE.md)

## Help & feedback

- [FAQ](docs/FAQ.md) — Answers about sign-in, PINs, hardware and deployment.
- [Discussions](https://github.com/roryvossepoel/PasskeyDesk/discussions) — Ask a question, share a deployment experience or suggest a feature.
- [Report a bug](https://github.com/roryvossepoel/PasskeyDesk/issues/new?template=bug-report.yml) — Describe a reproducible problem. You can also open the tracker from **Settings → Help & About → Report an issue**.

Remove PINs, tokens, serial numbers and identifying user or tenant details before posting screenshots or logs.

## Project

Passkey Desk is an independent, MIT-licensed community project built with AI assistance. The project combines automated tests with hands-on Windows, Intune and YubiKey testing. It is unaffiliated with Yubico. YubiKey is a trademark of Yubico.

[Fork, build and contribute](CONTRIBUTING.md) · [MIT license](LICENSE) · [SVG logo](assets/passkey-desk.svg) · [PNG logo for deployment portals](assets/passkey-desk-1024.png)
