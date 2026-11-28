![Passkey Desk for YubiKeys, Windows USB and NFC enrollment](assets/passkey-desk-header.svg)

# Passkey Desk for YubiKeys

Passkey Desk is a Windows GUI for IT teams that issue YubiKeys to Microsoft Entra ID users. Register one key at a service desk or work through a batch of recipients. Each registration ties a physical key to a verified user and gives the operator a handover step before moving on.

The app uses **YubiEnroll CLI** for enrollment and **YubiKey Manager CLI** (`ykman`) for key operations. Both are required and remain available for independent command-line use. **Intune and Group Policy are optional.**

[Quick start](#quick-start) · [Releases](../../releases) · [System requirements](#system-requirements) · [Central management](#optional-central-management) · [FAQ](docs/FAQ.md) · [Report a bug](#report-a-bug)

![Passkey Desk Home screen with single and batch setup, passkey management and FIDO reset actions](assets/home.png)

## Quick start

1. Install the [system requirements](#system-requirements) on the issuing workstation.
2. Prepare the Entra app registration and permissions for the tenant. [Yubico’s Entra setup guide](https://docs.yubico.com/software/yubikey/tools/yubienroll/yubienroll-entra.html)
3. Install Passkey Desk using the Windows x64 MSI, or extract the portable ZIP and keep its files together. Right-click **Passkey Desk** and select **Run as administrator**. Open **Settings → Help & About → System requirements** to check the detected versions and installation status.
4. Add a tenant and configuration profile in Settings, or start the app with those entries supplied by policy. Select **Set up a YubiKey** for your first registration.

## System requirements

**Local administrator rights are required to use Passkey Desk.** Running the app through Microsoft Intune Endpoint Privilege Management (EPM) did not work in our test. The cause is under investigation.

Install these three prerequisites on the Windows x64 workstation that runs Passkey Desk.

| Required component | Tested version | Used for | Download |
| --- | --- | --- | --- |
| YubiEnroll CLI | 1.2.0 | Applies enrollment profiles and registers YubiKeys for Entra users. | [Yubico downloads](https://www.yubico.com/support/download/#h-yubienroll) |
| YubiKey Manager CLI (`ykman`) | 5.9.2 | Identifies connected keys, inspects FIDO settings and performs FIDO resets. | [YubiKey Manager CLI releases](https://developers.yubico.com/yubikey-manager/Releases/) |
| .NET Desktop Runtime (x64) | 10.0.10 | Runs the Windows desktop interface. Select **.NET Desktop Runtime 10** and the **Windows x64** installer. | [Microsoft .NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) |

## Issue keys and hand them over

**Register one key.** Choose a tenant, recipient and profile. Review the selected key before registration. The summary shows who the key belongs to, its serial number and any generated temporary PIN.

**Issue a batch.** Paste sign-in names or import a CSV. Passkey Desk verifies the recipients, then guides the operator through one key per person. The final results can be exported. [CSV example and batch questions](docs/FAQ.md#how-do-i-import-a-batch-and-what-if-a-row-is-highlighted)

**Hand over the key.** After each registration, open the handover message to review the recipient and pickup instructions. Copy the message or open an email draft. Teams can customise the template locally or by policy.

![Example handover message with pickup instructions for a fictional recipient](assets/handover-example.svg)

## Manage keys and registrations

| Task | What the operator can do |
| --- | --- |
| Inspect a YubiKey | View passkeys on the connected key. The key selection shows its serial, firmware and connection. |
| Manage a user’s passkeys | Find a user in the selected Entra tenant, review their registered keys and remove a registration when needed. |
| Clear passkeys and PIN | Reset FIDO on the selected physical key, then verify its PIN status. A reset erases the key’s FIDO credentials. Existing registrations in Entra require separate removal. |
| Choose a configuration profile | Set options such as generated PIN length or a mandatory PIN change at first use. The app flags profiles that require capabilities the selected key lacks. |
| Review issuance history | Search the activity and registration logs and export filtered records. Configure the log location, retention and whether generated PINs are saved. |

## Tested NFC reader

Passkey Desk supports the **HID OMNIKEY 5022**. On Windows, we tested key detection, batch enrollment and FIDO reset with a **YubiKey 5C NFC (firmware 5.7.4)**. [NFC test results](docs/FAQ.md#which-nfc-reader-has-been-tested)

## Optional central management

On one workstation you can manage tenants, profiles and preferences directly in the GUI. Across provisioning stations, import the [ADMX](policy/PasskeyDesk.admx) and its [English ADML](policy/en-US/PasskeyDesk.adml) into Intune or deploy them through Active Directory Group Policy. Passkey Desk reads machine policy at startup. The **Policy mode** indicator identifies managed settings, while settings outside the policy remain editable.

![Illustrated App settings showing Policy mode beside centrally managed settings](assets/managed-settings.svg)

Policy covers ten tenant slots and ten configuration profile slots, log retention and PIN logging, handover templates, terminal preference and update checks. [Policy rollout and slot precedence](docs/FAQ.md#can-i-use-slot-10-without-filling-the-earlier-slots)

## Common questions

[Browse the full FAQ](docs/FAQ.md) for sign-in, firmware compatibility, batch CSVs, PIN handling, NFC, resets and deployment.

## Report a bug

[Open the bug report form](https://github.com/roryvossepoel/PasskeyDesk/issues/new?template=bug-report.yml) or go to **Issues → New issue → Bug report**. From the app, **Settings → Help & About → Report an issue** opens the same issue tracker.

1. [Check existing issues](https://github.com/roryvossepoel/PasskeyDesk/issues) for the same problem. If you find a match, add your version and any new steps there.
2. For a new report, give it a short title, list the steps leading up to the problem and describe what you expected and what actually happened. Copy your Passkey Desk version from **Help & About**.
3. For a key-specific problem, include the model, firmware and connection (USB or NFC). For an enrollment or CLI error, the tool versions in **Help & About → System requirements** and the exact error text are useful.

Issues are public. Use fictional users and tenant names. Remove PINs, tokens, email addresses, tenant IDs and key serial numbers from text, screenshots and log excerpts before submitting.

## Project

Passkey Desk is an independent, MIT-licensed community project built with AI assistance. The project combines automated tests with hands-on Windows, Intune and YubiKey testing. It is unaffiliated with Yubico. YubiKey is a trademark of Yubico.

[MIT license](LICENSE) · [SVG logo](assets/passkey-desk.svg) · [PNG logo for deployment portals](assets/passkey-desk-1024.png)
