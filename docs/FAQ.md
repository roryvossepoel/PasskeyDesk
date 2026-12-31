# Passkey Desk FAQ

[Back to the quick start](../README.md#quick-start) · [Report a bug](https://github.com/roryvossepoel/PasskeyDesk/issues/new?template=bug-report.yml)

## Setup and sign-in

### Can I run Passkey Desk with Intune Endpoint Privilege Management (EPM)?

Passkey Desk requires local administrator rights. In our test, running the app through Microsoft Intune Endpoint Privilege Management (EPM) did not work. The cause is under investigation.

### Why might I be asked to sign in twice?

Passkey Desk uses Microsoft Graph to look up users and registrations. YubiEnroll runs its own sign-in flow for enrollment.

```mermaid
flowchart TD
    Desk["Passkey Desk GUI"] -->|Find users and registrations| Graph["Microsoft Graph"]
    Desk -->|Run enrollment profile| Enroll["YubiEnroll CLI"]
    Desk -->|Inspect or reset FIDO| Manager["YubiKey Manager CLI"]
    Enroll -->|Create credential| Key["Selected YubiKey"]
    Manager --> Key
    Enroll -->|Register for recipient| Entra["Microsoft Entra ID"]
```

### Can I still use YubiEnroll or ykman directly?

Yes. Both CLIs remain independently usable. Passkey Desk and YubiEnroll share the tenant and profile entries in the YubiEnroll TOML configuration for the Windows account running them. When those entries are managed, Passkey Desk reapplies machine policy at startup.

### Where can I check the installed tool versions?

Open **Settings → Help & About → System requirements** to see which components the app detected and their versions. The [requirements table](../README.md#system-requirements) includes downloads and the versions used in testing.

## Issuing and handing over keys

### Which action keeps the passkeys already on a key?

Choose **Add a passkey** to add a credential while keeping the existing passkeys and PIN. When issuing a key through **Set up a YubiKey**, review the selected profile carefully. A profile with FIDO reset enabled clears the existing FIDO credentials and PIN.

### Why is my key marked “Unsupported for this profile”?

Read the explanation on the key card. For example, in testing, a YubiKey 5C NFC with firmware 5.4.3 could not apply a profile that specified a configurable minimum PIN length and a mandatory PIN change on first use. Select a compatible key, or use a profile whose settings match the key and your issuance requirements.

### How do I import a batch, and what if a row is highlighted?

Select one tenant and profile for the batch. Paste one sign-in name per line or import a CSV with this header:

```csv
UserPrincipalName
demo.user1@example.com
demo.user2@example.com
```

If **Check users** reports “no unique exact match”, check the highlighted sign-in name against the selected tenant. Correct or remove the row, then run the check again. Review the verified recipients before starting. Expand **Profile settings** to check the PIN and handover options. If the profile resets FIDO, the review shows a warning above the recipients.

![Batch review with the reset warning above the verified recipients](../assets/screenshots/batch-review-reset.png)

### What happens between recipients in a batch?

Select the connected YubiKey for the current recipient. If a previously issued key is still connected, the yellow card identifies the key and previous recipient. Disconnect it from USB or lift it off the NFC reader and connect a different key.

![Blocked key card showing why a key already issued in this batch cannot be selected](../assets/screenshots/batch-used-key.png)

After each successful registration, check the recipient and serial number and label the key. Choose **Next user** to continue. After the last recipient, choose **View results**. If handover messages are enabled and the profile has a message, choose the document icon in the **Handover** column of a registered row to reopen it before leaving the batch.

The three counters cover the whole batch. Search by name, UPN or serial number and filter by **Registered**, **Check required** or **Skipped**. Review any uncertain registrations in Entra before retrying. Drag a column divider to resize it.

**Export CSV…** exports the matching rows. Clear the search and select **All results** to export the entire batch. Each export starts without a PIN column. When generated PINs are available, selecting **Include PINs** writes readable PINs to that file only.

**Start another batch** keeps the tenant and profile when available. It clears the current recipients, results, filters and session PINs. If PIN logging is off, complete any handovers that need those PINs before leaving the results.

![Example batch results for two fictional recipients](../assets/screenshots/batch-results.png)

### How do I configure and copy a handover message?

Select **Enable handover messages** in App settings. In **Settings → Profiles**, enter the message for each profile and expand **Show preview** to see it with example data. The available fields are `{DisplayName}`, `{UserPrincipalName}`, `{SerialNumber}`, `{Pin}`, `{PinLabel}` and `{PinChangeInstruction}`. The PIN label follows the profile’s first-use setting. The PIN-change instruction is in English and appears when the profile requires a change at first use. For a translated message, write the corresponding instruction in the profile. For example:

> Hello {DisplayName},  
> Your YubiKey is ready for pickup. Please bring your staff ID to the service desk.  
> When you first use the key, choose your own PIN.

After a successful single or batch setup, choose **Handover message** to read the completed text and **Copy message** to place it on the clipboard. An empty profile message leaves the action disabled. In **Batch results**, select the document icon in the **Handover** column. When you copy a PIN-bearing message, the countdown appears beside the copy button. You can close the dialog while the timer runs.

Include `{Pin}` only when issuing a generated PIN. The field is empty when the registration did not return one.

![Handover dialog with fictitious test data and a countdown next to Copied](../assets/screenshots/handover-countdown.png)

### What appears before a reset and registration?

The **Reset and register YubiKey** dialog shows the selected serial, tenant, tenant ID, user and UPN. Verify those details before confirming, since the reset erases existing FIDO passkeys and the PIN on that key.

![Reset and register confirmation with separate tenant, tenant ID, user and UPN rows](../assets/screenshots/reset-registration.png)

### What happens to a temporary PIN?

Hold the eye or press and hold Space while the eye has focus to view a generated PIN. Releasing it hides the PIN. New profiles require a PIN change at first use by default. **Save generated PINs** is optional. CSV files omit the PIN column unless **Include PINs** is selected for that export.

## Hardware and troubleshooting

### Which NFC reader has been tested?

Passkey Desk supports the **[HID OMNIKEY 5022](https://www.hidglobal.com/products/omnikey-5022-reader)** for contactless YubiKey enrollment and FIDO reset on Windows. We tested the reader with a **YubiKey 5C NFC (firmware 5.7.4)**.

| Workflow | Observed in testing |
| --- | --- |
| Key selection | Passkey Desk showed the model, firmware and serial number of the key on the reader and identified its connection as **NFC via OMNIKEY 5022**. |
| Batch enrollment | The operator registered keys for two recipients. The batch summary showed both registrations as **Registered**. |
| FIDO reset | The operator removed and replaced the key when prompted. After the reset, Passkey Desk verified that the key had no FIDO PIN set. |

### What if an NFC reset ends with 0x6D00?

The embedded terminal recognizes this NFC communication error. Keep the same key on the reader and choose **View reset result**. Passkey Desk checks the FIDO PIN status against the selected key and reader after the command exits, including after a failure. If the status is unavailable, reconnect the same key and choose **Refresh key status**. An unset PIN alone cannot confirm a failed reset. The app never repeats the erase command automatically. If a reset is still needed, consider using USB.

![Reset result after a simulated NFC communication error with the PIN still set](../assets/screenshots/reset-nfc-error.png)

### What do the passkey removal results mean?

In **Manage user passkeys**, use **Check connected YubiKey…** to identify an exact match. An **On connected YubiKey** badge appears next to the registration name. In the removal dialog, confirm the tenant, tenant ID, user and UPN. Expand **Details** to inspect the user and registration IDs.

A green result identifies where the passkey was removed. An amber result means the Entra registration was removed and removal from the connected key could not be verified. Check the key in **Passkeys on a YubiKey** before retrying.

![Amber feedback after Entra removal when removal from the connected YubiKey is unverified](../assets/screenshots/removal-partial.png)

### Does resetting FIDO also remove the registration in Entra?

A FIDO reset clears the passkeys and FIDO PIN on the physical key. The Entra registration remains on the user’s account. If you also need to remove that registration, open **Manage user passkeys**, select the user and review the registration before removing it.

### Where can I check what happened to a particular key?

Open **Settings → Activity log** and search for the serial to find actions such as key selection and reset completion. Use **Registration log** to look up issuance by user, tenant or serial. When sharing a problem publicly, use a redacted excerpt and remove PINs and identifying details.

### What can I see in the two logs?

The **Activity log** shows actions and technical diagnostics. The **Registration log** shows each recorded enrollment with its recipient, key, profile, PIN status and result. Both tables include seconds in the **Date/time** column and remember column widths for that workstation user. In a narrow window, the date and time can wrap onto two lines.

![Activity log with complete timestamps, filters and a visible diagnostic](../assets/screenshots/activity-log.png)

**Succeeded** indicates a successful YubiEnroll result. Hover over the badge for the full label. When a saved PIN is removed manually or by retention, the row shows the removal reason and hides the first-use instruction for that PIN.

![Registration log with separate outcome badges and readable timestamps including seconds](../assets/screenshots/settings-registration-log.png)

## Privacy

### What data does Passkey Desk process and share?

See the [Passkey Desk privacy policy](../PRIVACY.md) for the full product-specific notice.

- **Usage reporting.** Passkey Desk does not collect or send usage telemetry.
- **Sign-in and enrollment.** Passkey Desk uses Microsoft Entra ID and Microsoft Graph to find recipients and manage their registrations in the selected tenant. YubiEnroll CLI performs enrollment. These operations use the account and key details needed for the task.
- **Logs and exports.** Activity and registration logging start enabled with 30 days of retention. Saving generated PINs starts disabled. **Settings → App settings** and the optional log policy allow a shorter PIN retention period (default 7 days). Cleanup runs on opening or using the enabled log and removes old PINs independently of the records. The registration log distinguishes manual removal from retention cleanup. Existing preferences and policies still apply. [Storage locations](#where-does-passkey-desk-store-files-and-which-locations-can-i-change)
- **Update checks.** When enabled, the app requests release information from GitHub and includes the installed app version in the request. This request contains no tenant, recipient, key or PIN details. [Update check settings](#when-does-the-app-check-for-updates)
- **Handover.** Choosing **Copy message** places the displayed text on the Windows clipboard, including the generated PIN if the profile uses that field. For PIN-bearing messages and registration rows, the app requests exclusion from clipboard history and sync. The countdown appears next to **Copy message** in the handover dialog. Closing the dialog leaves the timer running. The app clears its own clipboard entry after 10 seconds or on normal exit. Copying something else cancels the previous countdown.

## Deployment and policy

### Where does Passkey Desk store files, and which locations can I change?

| What | Default Windows location | Can I change the location? |
| --- | --- | --- |
| Activity and registration logs | `%ProgramData%\Passkey Desk\Logs\activity.db` and `%ProgramData%\Passkey Desk\Logs\registrations.db` | Yes. Both databases share one base folder. Set it under **Settings → App settings → Log settings**, or distribute it using the ADMX log settings. |
| YubiEnroll tenants and profiles | `%APPDATA%\Yubico\yubienroll\yubienroll.toml` | Passkey Desk detects the file automatically. If this file is absent, it also checks for an existing `%APPDATA%\yubienroll\yubienroll.toml`. |
| Automatic TOML backups | Beside the active TOML file, as `yubienroll.toml.*.bak` | The backup folder follows the TOML file. Passkey Desk keeps the ten most recent backups. |
| Local app preferences | `%LOCALAPPDATA%\Passkey Desk\Settings\settings.json` | Fixed per Windows user. Change the preferences themselves in **Settings**. |
| Manual exports | The location you select in the save dialog | Yes, each time you export an activity log (TXT), registration or batch results (CSV), or configuration (TOML). |

For example, a log base folder of `D:\PasskeyDesk` puts both databases in `D:\PasskeyDesk\Logs`. Choose **Open log folder** in **Log settings** to see the active location. If your organisation manages the base folder, change it in Group Policy or Intune.

The app reads device policy from the fixed registry key `HKLM\SOFTWARE\Policies\PasskeyDesk` at startup. The per-user paths above belong to the Windows account running Passkey Desk.

### Do I need Intune or Group Policy?

You can configure a standalone workstation in Settings. For centrally managed workstations, import the [ADMX](../policy/PasskeyDesk.admx) and matching [English ADML](../policy/en-US/PasskeyDesk.adml) into Intune, or deploy them using Group Policy. **Policy mode** marks settings controlled by the organisation. Select a managed tenant or profile and choose **View tenant** or **View profile** to inspect its settings. Double-clicking an entry or pressing Enter opens the same read-only view.

### Can I use slot 10 without filling the earlier slots?

Yes. The ten tenant slots and ten configuration profile slots work independently. For example, assign **Configuration profile 10** in Intune, wait for device policy sync and restart Passkey Desk. Its name should appear under **Settings → Profiles**. A configured profiles JSON list takes precedence over the numbered profile slots. Tenant JSON works the same way for tenant slots.

### When does the app check for updates?

With **Automatically check for updates** enabled, opening **Help & About** triggers the release check. With it disabled, you can look up releases on the [GitHub releases page](https://github.com/roryvossepoel/PasskeyDesk/releases). The operator or deployment administrator installs the selected version. The update-check preference can also be managed by policy.
