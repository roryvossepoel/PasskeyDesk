![Passkey Desk – YubiKey enrollment for Microsoft Entra ID on Windows via USB or NFC](assets/passkey-desk-header.svg)

# Passkey Desk for YubiKeys

Use this Windows GUI to prepare a YubiKey for a Microsoft Entra ID user, register it on their behalf and hand it over with a personal message. At a service desk, you can issue one key at a time or work through a CSV of recipients. You can also inspect an existing key or manage a user’s registered passkeys.

**[Download the Windows x64 MSI for 0.11.20](https://github.com/roryvossepoel/PasskeyDesk/releases/download/v0.11.20/PasskeyDesk-0.11.20-win-x64.msi)** · [All releases](https://github.com/roryvossepoel/PasskeyDesk/releases)

[Quick start](#quick-start) · [System requirements](#system-requirements) · [Configure settings by policy](#configure-settings-with-group-policy-or-intune) · [FAQ](docs/FAQ.md) · [Report a bug](#report-a-bug)

![Passkey Desk Home screen showing single-key setup, batch setup and passkey management](assets/home.png)

## Quick start

1. **Prepare the issuing workstation.** Use Windows x64 with local administrator rights. Install the three [required components](#system-requirements).
2. **Prepare your tenant.** Configure the Entra app registration and permissions following [Yubico’s Entra setup guide](https://docs.yubico.com/software/yubikey/tools/yubienroll/yubienroll-entra.html).
3. **Open Passkey Desk.** Install the MSI, then right-click **Passkey Desk** and select **Run as administrator**. Under **Settings → Help & About**, check that all three components appear as installed.
4. **Choose your settings.** Add your tenant and a configuration profile under **Settings**, or use the entries your organisation supplies by policy. The profile determines what happens to the key, including whether setup resets FIDO or generates a temporary PIN.

## Your first registration

1. From **Home**, choose **Set up a YubiKey**. Sign in to the intended tenant and verify the recipient’s sign-in name.
2. After administrator sign-in, disconnect the administrator key. Connect the recipient’s key over USB or place it on the NFC reader. Check the serial number and review the profile before confirming. A FIDO reset erases the selected key’s existing FIDO passkeys and PIN.
3. Follow the prompts. On success, check the recipient and serial number together on the summary, then label the key. If the profile generated a temporary PIN, you can reveal it here.
4. Choose **Handover message** to review the recipient and instructions. Copy the text or open an email draft for review and sending.

![Illustrated registration summary showing the recipient, key serial, masked temporary PIN and handover action](assets/registration-summary.svg)

### Issuing several keys?

Choose **Set up multiple YubiKeys**. Select the tenant and profile once, paste sign-in names or import a CSV, then review the verified recipients. Complete the registration and handover for each person before choosing **Next user**. The results table records which key went to whom and can be exported. [CSV example](docs/FAQ.md#how-do-i-import-a-batch-and-what-if-a-row-is-highlighted) · [Batch results example](docs/FAQ.md#what-happens-between-recipients-in-a-batch)

## Manage keys and registrations

| If you need to… | Choose |
| --- | --- |
| Add a credential to an existing key and keep its other passkeys and PIN | **Add a passkey** |
| Inspect or remove a passkey stored on a connected key | **Passkeys on a YubiKey** |
| Inspect or remove a user’s registration in Microsoft Entra | **Manage user passkeys** |
| Clear all FIDO passkeys and the PIN on the physical key | **Clear passkeys & PIN**. Entra registrations remain on the account. |
| Trace an operation or look up an issued key | **Settings → Activity log** for actions and errors, or **Registration log** for issuance records |

## System requirements

**Windows x64 and local administrator rights are required.** Elevation through Intune Endpoint Privilege Management (EPM) did not work in our test. The cause is under investigation.

Passkey Desk runs YubiEnroll for enrollment and YubiKey Manager for key operations. Both CLIs can also be used independently.

| Required component | Tested version | Used for | Download |
| --- | --- | --- | --- |
| YubiEnroll CLI | 1.2.0 | Applies enrollment profiles and registers YubiKeys for Entra users. | [Yubico downloads](https://www.yubico.com/support/download/#h-yubienroll) |
| YubiKey Manager CLI (`ykman`) | 5.9.2 | Identifies connected keys, inspects FIDO settings and performs FIDO resets. | [YubiKey Manager CLI releases](https://developers.yubico.com/yubikey-manager/Releases/) |
| .NET Desktop Runtime (x64) | 10.0.10 | Runs the Windows desktop interface. Select **.NET Desktop Runtime 10** and the **Windows x64** installer. | [Microsoft .NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) |

## Tested NFC reader

Passkey Desk supports the **HID OMNIKEY 5022**. On Windows, we tested key detection, batch enrollment and FIDO reset with a **YubiKey 5C NFC (firmware 5.7.4)**. [NFC test results](docs/FAQ.md#which-nfc-reader-has-been-tested)

## Configure settings with Group Policy or Intune

You can configure Passkey Desk locally in **Settings**. To apply the same settings across issuing workstations, use the [Passkey Desk ADMX template](policy/PasskeyDesk.admx) and its [English ADML language file](policy/en-US/PasskeyDesk.adml). Both deployment options use these same files.

| Deployment option | How to apply the settings |
| --- | --- |
| **Active Directory Group Policy** | Add the template and language file to your administrative templates. Configure the Passkey Desk computer settings in a Group Policy Object (GPO) and link it to the organisational unit containing the issuing workstations. |
| **Microsoft Intune** | Import the template and language file, then create a Windows configuration profile using **Imported Administrative templates**. Configure the Passkey Desk settings and assign the profile to the issuing devices. |

### Example: give every issuing desk the same tenant and YubiKey profile

In your GPO or Intune policy, enable **Entra tenant 1** and name it **Demo tenant**. Enter your directory’s **Tenant ID**, then the **Client ID** and **Redirect URI** from the Entra app registration used for YubiEnroll.

Enable **Configuration profile 1** and name it **New key – temporary PIN**. Turn on **Generate a random PIN**, set **Generated PIN length** to **6**, and enable **Require PIN change at first use** for compatible keys.

![Example ADMX entries: Demo tenant supplies the Entra connection and New key – temporary PIN supplies the settings applied to each YubiKey.](assets/tenant-profile-policy.svg)

After policy sync, restart Passkey Desk. The operator can find **Demo tenant** under **Settings → Tenants** and **New key – temporary PIN** under **Settings → Profiles**, then select both for a single registration or a batch. **Policy mode** identifies the centrally managed settings.

You can deploy up to ten numbered tenant entries and ten configuration profiles, or supply JSON lists. Policy also covers log retention, PIN logging, the handover template, terminal preference and update checks. [Policy and deployment FAQ](docs/FAQ.md#deployment-and-policy)

## Common questions

[Why am I asked to sign in twice?](docs/FAQ.md#why-might-i-be-asked-to-sign-in-twice) · [What happens to a temporary PIN?](docs/FAQ.md#what-happens-to-a-temporary-pin) · [Browse the full FAQ](docs/FAQ.md)

## Report a bug

[Check existing issues](https://github.com/roryvossepoel/PasskeyDesk/issues), then [open a bug report](https://github.com/roryvossepoel/PasskeyDesk/issues/new?template=bug-report.yml). You can also use **Settings → Help & About → Report an issue**. Include the app version, steps to reproduce, expected outcome and actual result. For hardware issues, include the model, firmware and connection type.

Issues are public. Replace user and tenant details with fictional examples and remove PINs, tokens and serial numbers from text, screenshots and log excerpts.

## Project

Passkey Desk is an independent, MIT-licensed community project built with AI assistance. The project combines automated tests with hands-on Windows, Intune and YubiKey testing. It is unaffiliated with Yubico. YubiKey is a trademark of Yubico.

[MIT license](LICENSE) · [SVG logo](assets/passkey-desk.svg) · [PNG logo for deployment portals](assets/passkey-desk-1024.png)
