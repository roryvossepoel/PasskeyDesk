# Develop Passkey Desk

Fork this repository on GitHub, clone your fork, and create a branch for your change. Start from the default branch. The first public source import corresponds to app version 0.11.20.

## Build on Windows

Use Windows x64, PowerShell and the .NET 10 **SDK**. The SDK selection is in `global.json`. Restore requires access to NuGet packages. To run the application against a key, install the [runtime requirements](README.md#system-requirements) and start Passkey Desk with local administrator rights.

From the repository root, build the app and run its .NET tests:

```powershell
.\build.ps1
```

Run `artifacts\win-x64\app\PasskeyDesk.exe` to try your build. The script also produces a portable ZIP. To build the MSI, use:

```powershell
.\build.ps1 -IncludeMsi
```

Find the MSI in `artifacts\win-x64\installer\`. The installer project restores its pinned WiX SDK and UI extension through NuGet. A signing certificate is optional for local builds.

## Find the code

| Directory | Contents |
| --- | --- |
| `src/YubiEnroll.UI` | Windows desktop interface (WPF), enrollment screens and handover |
| `src/YubiEnroll.Core` | Tenant and profile configuration, policy, key operations and logging |
| `src/YubiEnroll.ConsoleHost` | Companion executable for console operations |
| `installer` | WiX project, MSI definition and setup artwork script |
| `tests` | .NET tests, Python probe tests and Windows integration checks |

## Test and contribute

Run the .NET tests independently with `dotnet run --project tests/YubiEnroll.Tests -c Release`. With Python 3 installed, run the probe tests with `python -m unittest discover -s tests -p "test_*.py"`. For a manual enrollment or reset test, use a dedicated test tenant and a disposable test key.

Push your branch to your fork and open a pull request against `main`. Explain what changed and how you tested it. Use fictional tenant and user details in examples. Keep live configuration, registration logs, PINs and signing credentials out of commits.
