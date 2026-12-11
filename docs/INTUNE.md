# Deploy Passkey Desk with Intune

Deploy the Windows x64 MSI to the workstations where operators issue keys. Device policy is optional. To have managed settings available on first launch, let the device receive its configuration profile before opening Passkey Desk.

## Install the app

Download the Passkey Desk MSI from [GitHub Releases](https://github.com/roryvossepoel/PasskeyDesk/releases). Choose the deployment method based on how your workstations receive the [prerequisites](../README.md#system-requirements).

- **Win32 app with dependencies** — Use this when Intune should install missing prerequisites before Passkey Desk. Package each of the four installers separately as a `.intunewin` file: the Passkey Desk MSI, the YubiEnroll CLI MSI, the YubiKey Manager CLI MSI and the .NET Desktop Runtime 10.0.10 or later (x64) EXE. Add each as a Windows app (Win32), or reuse existing Win32 entries. Under **Passkey Desk → Dependencies**, add the three prerequisites and set **Automatically install** to **Yes** for each. Assign Passkey Desk to the issuing devices. [Microsoft’s Win32 deployment guide](https://learn.microsoft.com/en-us/intune/app-management/deployment/add-win32)
- **Line-of-business (LOB) app** — Use this when the three prerequisites are already installed on the issuing devices. Upload the Passkey Desk MSI directly as a Windows line-of-business app and assign it to those devices. This app type has no dependency settings. [Microsoft’s MSI deployment guide](https://learn.microsoft.com/en-us/intune/app-management/deployment/add-lob-windows)

Check the app’s installation status in Intune. On the device, look for **Passkey Desk for YubiKeys** in Installed apps. Launch **Passkey Desk** as a local administrator and open **Settings → Help & About** to verify the installed version and prerequisites.

### MSI detection and upgrades

For a **Win32 app**, choose one detection rule:

- **File version** — Select **File**, enter `%ProgramFiles%\Passkey Desk` as the path and `PasskeyDesk.exe` as the file. Select **Version** and **Greater than or equal to**. Use the **File version** shown under the executable’s **Properties → Details** for the build you are deploying. Set **Associated with a 32-bit app on 64-bit clients** to **No**. A newer installed version also satisfies this rule.
- **MSI product code** — Select **MSI** and enter the product code for the MSI you are deploying. The MSI’s **Property** table lists it as **ProductCode**. The Windows x64 MSI for **0.12.1** uses `{6E5F8ADB-3EF3-4650-9485-9DD7331FA39A}`.

For a **line-of-business app**, Intune reads the detection metadata from the uploaded MSI.

For a line-of-business app upgrade, edit the app and replace its package with the newer MSI. After device sync, verify the new version in **Help & About**. For Win32 deployments, update the detection rule for the new package.

## Apply centrally managed settings

1. In Intune’s Windows configuration settings, open **Import ADMX**, upload [PasskeyDesk.admx](../policy/PasskeyDesk.admx) with its matching [English ADML](../policy/en-US/PasskeyDesk.adml), and wait for the import to complete.
2. Create a Windows configuration profile using **Imported Administrative templates**. For a pilot, configure one tenant or one YubiKey profile with a recognisable display name. Assign the configuration profile to your pilot workstation group. [Microsoft’s ADMX import guide](https://learn.microsoft.com/en-us/intune/device-configuration/settings-catalog/import-custom-admx-templates)
3. Sync the device and confirm the profile was applied in Intune. Start or restart Passkey Desk. In **Settings → Tenants** or **Settings → Profiles**, verify both the configured name and the **Policy mode** indicator.

If an entry is missing, verify assignment and device sync first. If you configured both numbered slots and a JSON list, [check which takes precedence](FAQ.md#can-i-use-slot-10-without-filling-the-earlier-slots).

**Passkey Desk app settings → Enable handover messages** controls the feature. Use the matching templates from the [0.12.1 release package](https://github.com/roryvossepoel/PasskeyDesk/releases/tag/v0.12.1). **Enabled** allows profile messages. **Disabled** hides the editor and all handover actions. **Not configured** uses the local app preference, which defaults to off.

Under **Enrollment & handover → YubiKey profiles**, each of the ten **Configuration profile** forms has an optional **Handover message**. Enter `\n` for line breaks. The **Configuration profiles (JSON)** policy accepts `handoverMessage` with JSON newline escapes. A blank message disables the handover button for that profile. Use a separate profile for each language. [Example profile](../policy/profiles.example.json)

The machine switch is the `Enabled` DWORD under `HKLM\Software\Policies\PasskeyDesk\AppSettings\Handover`. The numbered text fields are `HandoverMessage` strings under `HKLM\Software\Policies\PasskeyDesk\YubiEnroll\Profiles\Profile1` through `Profile10`.
