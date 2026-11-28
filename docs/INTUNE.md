# Deploy Passkey Desk with Intune

Deploy the Windows x64 MSI to the workstations where operators issue keys. Device policy is optional. To have managed settings available on first launch, let the device receive its configuration profile before opening Passkey Desk.

## Install the app

1. Deploy **.NET Desktop Runtime 10 (x64)**, **YubiEnroll CLI** and **YubiKey Manager CLI** to the workstation. The [requirements table](../README.md#system-requirements) lists the tested versions and downloads.
2. Download the MSI from [GitHub Releases](https://github.com/roryvossepoel/PasskeyDesk/releases). In Intune, add a **Windows line-of-business app**, select the MSI, review its details and assign it to the issuing devices. The MSI installs per machine. [Microsoft’s MSI deployment guide](https://learn.microsoft.com/en-us/intune/app-management/deployment/add-lob-windows)
3. Check the app’s installation status in Intune. On the device, look for **Passkey Desk for YubiKeys** in Installed apps. Launch **Passkey Desk** as a local administrator and open **Settings → Help & About** to verify the installed version and prerequisites.

### MSI detection and upgrades

For **0.11.20**, the MSI product code is `{C50101DB-084C-40D9-BF85-8434CBE7F6CB}`. Intune reads the MSI metadata when you upload a line-of-business app. If you package the installer as a **Win32 app** instead, use an MSI detection rule with the product code from the MSI you are deploying.

For a line-of-business app upgrade, edit the app and replace its package with the newer MSI. After device sync, verify the new version in **Help & About**. For Win32 deployments, update the detection rule for the new package.

## Apply centrally managed settings

1. In Intune’s Windows configuration settings, open **Import ADMX**, upload [PasskeyDesk.admx](../policy/PasskeyDesk.admx) with its matching [English ADML](../policy/en-US/PasskeyDesk.adml), and wait for the import to complete.
2. Create a Windows configuration profile using **Imported Administrative templates**. For a pilot, configure one tenant or one YubiKey profile with a recognisable display name. Assign the configuration profile to your pilot workstation group. [Microsoft’s ADMX import guide](https://learn.microsoft.com/en-us/intune/device-configuration/settings-catalog/import-custom-admx-templates)
3. Sync the device and confirm the profile was applied in Intune. Start or restart Passkey Desk. In **Settings → Tenants** or **Settings → Profiles**, verify both the configured name and the **Policy mode** indicator.

If an entry is missing, verify assignment and device sync first. If you configured both numbered slots and a JSON list, [check which takes precedence](FAQ.md#can-i-use-slot-10-without-filling-the-earlier-slots).
