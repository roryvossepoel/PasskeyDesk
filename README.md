![Passkey Desk for YubiKeys, Windows USB and NFC enrollment](assets/project-banner.svg)

# Passkey Desk for YubiKeys

Passkey Desk is a Windows GUI for IT teams that issue YubiKeys to Microsoft Entra ID users. Register one key at a service desk or work through a batch of recipients. Each registration ties a physical key to a verified user and gives the operator a handover step before moving on.

The app uses **YubiEnroll CLI** for enrollment and **YubiKey Manager CLI** (`ykman`) for key operations. Both are required and remain available for independent command-line use. **Intune and Group Policy are optional.**

[Releases](../../releases) · [System requirements](#system-requirements) · [Tested NFC reader](#tested-nfc-reader) · [Quick start](#quick-start) · [Central management](#optional-central-management) · [Report a bug](https://github.com/roryvossepoel/PasskeyDesk/issues/new?template=bug-report.yml)

![Passkey Desk Home screen with single and batch setup, passkey management and FIDO reset actions](assets/home.png)

Start at **Home** and choose the job in front of you. **Set up a YubiKey** prepares a key for one recipient. **Set up multiple YubiKeys** keeps the tenant and profile selected while you move between recipients. **Add a passkey** is the starting point for adding a credential to an existing key. To investigate an issued key, open **Passkeys on a YubiKey** or **Manage user passkeys**.

## From a blank key to a handover

### Register one key

For a single registration, select the target key and a compatible profile, choose the tenant and user, then review the operation. The summary identifies the key, recipient, registration name and completion time. On USB or NFC, check the target serial before confirming a reset or registration.

![Illustrated registration summary for a fictional user with a masked PIN and a handover button](assets/registration-summary.svg)

A profile can generate a temporary PIN, require a PIN change on first use, or clear existing FIDO credentials before setup. Select a profile that matches the job: issuing a clean key and adding a credential to a key already in service have different consequences. The app checks key capabilities and asks for confirmation when the selected profile calls for a reset.

### Issue keys in batches

For a batch, select a tenant and profile once. Paste one sign-in name (UPN) per line or import a CSV with a `UserPrincipalName` column. Review the verified recipients and correct any highlighted rows. Connect a target key for each recipient in turn. After each success you can label the key and complete the handover while that recipient is still on screen.

![Illustrated batch results for two fictional recipients, with a separate key and registration status for each](assets/batch-example.svg)

For a CSV import, keep the literal column name shown here. In the interface this field is labelled **Sign-in name (UPN)**.

```csv
UserPrincipalName
demo.user1@example.com
demo.user2@example.com
```

The final results show which serial went to which user and can be exported as CSV.

## Give the recipient a handover message

When a successful setup produces a temporary PIN, select **Handover message** from the single-registration summary or the current batch recipient. Review the recipient, subject and message. **Copy message** copies the body. **Open email draft** opens it in the configured mail app for review and sending.

![Illustrated handover message addressed to a fictional user, with an example pickup instruction](assets/handover-example.svg)

Customise the message in Settings or distribute a template by policy. Fields such as `{DisplayName}`, `{SerialNumber}` and `{PinChangeInstruction}` let the same template describe each handover. Include `{Pin}` only if your process calls for the generated PIN in the message.

For a pickup-only template, a service desk could use:

> Hello {DisplayName},  
> Your YubiKey is ready for pickup. Please bring your staff ID to the service desk.  
> {PinChangeInstruction}

## Manage keys and registrations

| Task | What the operator can do |
| --- | --- |
| Inspect a YubiKey | View passkeys on the connected key. The key selection shows its serial, firmware and connection. |
| Manage a user’s passkeys | Find a user in the selected Entra tenant, review their registered keys and remove a registration when needed. |
| Clear passkeys and PIN | Reset FIDO on the selected physical key, then verify its PIN status. A reset erases the key’s FIDO credentials. Existing registrations in Entra require separate removal. |
| Choose a configuration profile | Set options such as generated PIN length or a mandatory PIN change at first use. The app flags profiles that require capabilities the selected key lacks. |
| Review issuance history | Search the activity and registration logs and export filtered records. Configure the log location, retention and whether generated PINs are saved. |

## Tested NFC reader

Passkey Desk supports the **HID OMNIKEY 5022** for contactless YubiKey enrollment and FIDO reset on Windows. We tested the reader with a **YubiKey 5C NFC (firmware 5.7.4)**.

| Workflow | Observed in testing |
| --- | --- |
| Key selection | Passkey Desk showed the model, firmware and serial number of the key on the reader and identified its connection as **NFC via OMNIKEY 5022**. |
| Batch enrollment | The operator registered keys for two recipients. The batch summary showed both registrations as **Registered**. |
| FIDO reset | The operator removed and replaced the key when prompted. After the reset, Passkey Desk verified that the key had no FIDO PIN set. |

## Optional central management

On one workstation you can manage tenants, profiles and preferences directly in the GUI. Across provisioning stations, import the [ADMX](policy/PasskeyDesk.admx) and its [English ADML](policy/en-US/PasskeyDesk.adml) into Intune or deploy them through Active Directory Group Policy. Passkey Desk reads machine policy at startup. The **Policy mode** indicator identifies managed settings, while settings outside the policy remain editable.

![Illustrated App settings showing Policy mode beside centrally managed settings](assets/managed-settings.svg)

| Policy area | Available settings |
| --- | --- |
| Tenants and configuration profiles | Ten slots for tenants and ten for profiles. A JSON list can replace the slots for either section independently. |
| Logging | Base folder, retention in days, activity logging, registration logging and storage of generated PINs. |
| Operator preferences | Handover message template, terminal preference and automatic update checks when opening Help & About. |

For example, deploy one approved profile across your issuing desks while allowing each operator to choose their terminal. Passkey Desk writes managed tenants and profiles to the operator’s regular YubiEnroll TOML configuration, so those entries are available when running YubiEnroll CLI directly.

**Example rollout.** Import the ADMX and its matching en-US ADML, create a device configuration profile and assign it to an issuing workstation. Configure **Configuration profile 10** on its own and restart Passkey Desk after policy sync. Its configured name appears under **Settings → Profiles**. The slots can be used independently. A configured profile JSON list takes precedence over the numbered profile slots.

## System requirements

Install these three prerequisites on the Windows x64 workstation that runs Passkey Desk.

| Required component | Tested version | Used for | Download |
| --- | --- | --- | --- |
| YubiEnroll CLI | 1.2.0 | Applies enrollment profiles and registers YubiKeys for Entra users. | [Yubico downloads](https://www.yubico.com/support/download/#h-yubienroll) |
| YubiKey Manager CLI (`ykman`) | 5.9.2 | Identifies connected keys, inspects FIDO settings and performs FIDO resets. | [YubiKey Manager CLI releases](https://developers.yubico.com/yubikey-manager/Releases/) |
| .NET Desktop Runtime (x64) | 10.0.10 | Runs the Windows desktop interface. Select **.NET Desktop Runtime 10** and the **Windows x64** installer. | [Microsoft .NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) |

## Quick start

1. Install the [system requirements](#system-requirements) on the issuing workstation.
2. Prepare the Entra app registration and permissions for the tenant. [Yubico’s Entra setup guide](https://docs.yubico.com/software/yubikey/tools/yubienroll/yubienroll-entra.html)
3. Install Passkey Desk using the Windows x64 MSI, or extract the portable ZIP and keep its files together. Launch the app with administrator rights. Open **Settings → Help & About → System requirements** to check the detected versions and installation status.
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

**Can I keep using the CLI?** Yes. Passkey Desk and the standalone YubiEnroll CLI use the same tenant and profile configuration for the Windows account running the tools. If those entries are centrally managed, the app reapplies policy when it starts.

**Does a key reset also remove the user’s Entra registration?** Resetting FIDO acts on the physical key. To remove a registration from a user’s account, use **Manage user passkeys** and review the registration before confirming removal.

**Does the app install updates automatically?** The optional check on Help & About reports release availability. The operator or deployment administrator installs the chosen release.

## Report a bug

[Open the bug report form](https://github.com/roryvossepoel/PasskeyDesk/issues/new?template=bug-report.yml) or go to **Issues → New issue → Bug report**. From the app, **Settings → Help & About → Report an issue** opens the same issue tracker.

1. [Check existing issues](https://github.com/roryvossepoel/PasskeyDesk/issues) for the same problem. If you find a match, add your version and any new steps there.
2. For a new report, give it a short title, list the steps leading up to the problem and describe what you expected and what actually happened. Copy your Passkey Desk version from **Help & About**.
3. For a key-specific problem, include the model, firmware and connection (USB or NFC). For an enrollment or CLI error, the tool versions in **Help & About → System requirements** and the exact error text are useful.

Issues are public. Use fictional users and tenant names. Remove PINs, tokens, email addresses, tenant IDs and key serial numbers from text, screenshots and log excerpts before submitting.

## Project

Passkey Desk is an independent, MIT-licensed community project built with AI assistance. The project combines automated tests with hands-on Windows, Intune and YubiKey testing. It is unaffiliated with Yubico. YubiKey is a trademark of Yubico.

[MIT license](LICENSE) · [SVG logo](assets/passkey-desk.svg) · [PNG logo for deployment portals](assets/passkey-desk-1024.png)
