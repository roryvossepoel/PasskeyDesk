<img src="assets/passkey-desk.svg" width="64" height="64" alt="Passkey Desk logo">

# Passkey Desk for YubiKeys

Passkey Desk is a Windows GUI for IT teams that issue YubiKeys to Microsoft Entra ID users. Register one key at a service desk or work through a batch of recipients. Each registration ties a physical key to a verified user and gives the operator a handover step before moving on.

The app uses **YubiEnroll CLI** for enrollment and **YubiKey Manager CLI** (`ykman`) for key operations. Both are required and remain available for independent command-line use. **Intune and Group Policy are optional.**

[Releases](../../releases) · [Quick start](#quick-start) · [Central management](#optional-central-management) · [Report an issue](../../issues)

## Issue a key or a batch

For a single registration, select the target key and a compatible profile, choose the tenant and user, then review the operation. The summary identifies the key, recipient, registration name and completion time. On USB or NFC, check the target serial before confirming a reset or registration.

For a batch, select a tenant and profile once. Paste one sign-in name (UPN) per line or import a CSV with a `UserPrincipalName` column. Review the verified recipients and correct any highlighted rows. Connect a target key for each recipient in turn. After each success you can label the key and complete the handover while that recipient is still on screen.

![Illustrated batch results for two fictional recipients, with a separate key and registration status for each](assets/batch-example.svg)

The final results show which serial went to which user and can be exported as CSV.

## Hand over the key

When a successful setup produces a temporary PIN, select **Handover message** from the single-registration summary or the current batch recipient. Review the recipient, subject and message. **Copy message** copies the body. **Open email draft** opens it in the configured mail app for review and sending.

![Illustrated handover message addressed to a fictional user, with an example pickup instruction](assets/handover-example.svg)

Customise the message in Settings or distribute a template by policy. Fields such as `{DisplayName}`, `{SerialNumber}` and `{PinChangeInstruction}` let the same template describe each handover. Include `{Pin}` only if your process calls for the generated PIN in the message.

## Manage keys and registrations

| Task | What the operator can do |
| --- | --- |
| Inspect a YubiKey | View passkeys on the connected key. The key selection shows its serial, firmware and connection. NFC has been tested with the HID OMNIKEY 5022. |
| Manage a user’s passkeys | Find a user in the selected Entra tenant, review their registered keys and remove a registration when needed. |
| Clear passkeys and PIN | Reset FIDO on the selected physical key, then verify its PIN status. A reset erases the key’s FIDO credentials. Existing registrations in Entra require separate removal. |
| Choose a configuration profile | Set options such as generated PIN length or a mandatory PIN change at first use. The app flags profiles that require capabilities the selected key lacks. |
| Review issuance history | Search the activity and registration logs and export filtered records. Configure the log location, retention and whether generated PINs are saved. |

## Optional central management

On one workstation you can manage tenants, profiles and preferences directly in the GUI. Across provisioning stations, import the [ADMX](policy/PasskeyDesk.admx) and its [English ADML](policy/en-US/PasskeyDesk.adml) into Intune or deploy them through Active Directory Group Policy. Passkey Desk reads machine policy at startup. The **Policy mode** indicator identifies managed settings, while settings outside the policy remain editable.

| Policy area | Available settings |
| --- | --- |
| Tenants and configuration profiles | Ten slots for tenants and ten for profiles. A JSON list can replace the slots for either section independently. |
| Logging | Base folder, retention in days, activity logging, registration logging and storage of generated PINs. |
| Operator preferences | Handover message template, terminal preference and automatic update checks when opening Help & About. |

For example, deploy one approved profile across your issuing desks while allowing each operator to choose their terminal. Passkey Desk writes managed tenants and profiles to the operator’s regular YubiEnroll TOML configuration, so those entries are available when running YubiEnroll CLI directly.

## Quick start

1. On a Windows x64 workstation, install **YubiEnroll CLI**, **YubiKey Manager CLI** and the **.NET 10 Desktop Runtime (x64)**. The tested CLI versions are YubiEnroll 1.2.0 and ykman 5.9.2. [Yubico downloads](https://www.yubico.com/support/download/) · [.NET Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
2. Prepare the Entra app registration and permissions for the tenant. [Yubico’s Entra setup guide](https://docs.yubico.com/software/yubikey/tools/yubienroll/yubienroll-entra.html)
3. Install Passkey Desk using the Windows x64 MSI, or extract the portable ZIP and keep its files together. Launch the app with administrator rights. **Settings → Help & About** lists the detected prerequisites.
4. Add a tenant and configuration profile in Settings, or start the app with those entries supplied by policy. Select **Set up a YubiKey** for your first registration.

## How it works

```mermaid
flowchart TD
    Desk["Passkey Desk GUI"] -->|Find users and registrations| Graph["Microsoft Graph"]
    Desk -->|Run enrollment profile| Enroll["YubiEnroll CLI"]
    Desk -->|Inspect or reset FIDO| Manager["YubiKey Manager CLI"]
    Enroll -->|Create credential| Key["Selected YubiKey"]
    Manager --> Key
    Enroll -->|Register for recipient| Entra["Microsoft Entra ID"]
```

## Common questions

**Why might I be asked to sign in twice?** Passkey Desk uses Microsoft Graph for directory lookups. YubiEnroll handles enrollment through its own sign-in flow. After administrator sign-in, disconnect the administrator key before selecting the recipient’s target key.

**What happens to a generated PIN?** The registration summary masks the PIN and lets the operator reveal it. Saving generated PINs in the registration log and its CSV exports is configurable. Existing PINs are never recorded there.

**Does the app install updates automatically?** The optional check on Help & About reports release availability. The operator or deployment administrator installs the chosen release.

## Project

Passkey Desk is an independent, MIT-licensed community project built with AI assistance. The project combines automated tests with hands-on Windows, Intune and YubiKey testing. It is unaffiliated with Yubico. YubiKey is a trademark of Yubico.

[MIT license](LICENSE) · [SVG logo](assets/passkey-desk.svg) · [PNG logo for deployment portals](assets/passkey-desk-1024.png)
