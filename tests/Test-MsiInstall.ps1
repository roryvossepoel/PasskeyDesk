# Windows CI only. Validates that SDK Preview coexists with the published 0.12.1 MSI.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Package,
    [string]$PreviousPackage,
    [string]$DiagnosticsDirectory = (Join-Path $env:TEMP 'PasskeyDesk-preview-msi-tests')
)
$ErrorActionPreference = 'Stop'
$previewDirectory = Join-Path $env:ProgramFiles 'Passkey Desk SDK Preview'
$legacyDirectory = Join-Path $env:ProgramFiles 'Passkey Desk'
$previewShortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Passkey Desk SDK Preview.lnk'
$legacyShortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Passkey Desk.lnk'
$uninstallKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
$fixtureHashes = @{}
$legacyExeHash = $null
[xml]$metadata = Get-Content -Raw (Join-Path $PSScriptRoot '../Directory.Build.props')
$expected = $metadata.Project.PropertyGroup
if ($expected.Product -ne 'Passkey Desk SDK Preview') { throw 'Refusing to test a production-named installer as the preview.' }

function Get-Registration([string]$name) {
    @(Get-ItemProperty "$uninstallKey\*" | Where-Object { $_.DisplayName -eq $name })
}
function Invoke-Installer([string]$Action, [string]$Path, [string]$LogName) {
    $logPath = Join-Path $DiagnosticsDirectory $LogName
    $argsText = @($Action, ('"{0}"' -f $Path), '/qn', '/norestart', '/l*v', ('"{0}"' -f $logPath)) -join ' '
    $result = Start-Process msiexec.exe -ArgumentList $argsText -PassThru -Wait
    if ($result.ExitCode -notin 0,3010) { throw "msiexec $Action returned $($result.ExitCode). See $logPath." }
}
function Assert-PreviewAbsent {
    if ((Test-Path -LiteralPath $previewDirectory) -or (Test-Path -LiteralPath $previewShortcut) -or
        (Get-Registration $expected.Product).Count -ne 0) {
        throw 'SDK Preview installation files, shortcut or uninstall registration are still present.'
    }
}
function Assert-LegacyPreserved {
    if (!$PreviousPackage) { return }
    $legacy = @(Get-Registration 'Passkey Desk for YubiKeys')
    $exe = Join-Path $legacyDirectory 'PasskeyDesk.exe'
    if ($legacy.Count -ne 1 -or $legacy[0].DisplayVersion -ne '0.12.1' -or
        !(Test-Path -LiteralPath $exe -PathType Leaf) -or !(Test-Path -LiteralPath $legacyShortcut -PathType Leaf) -or
        (Get-FileHash -LiteralPath $exe).Hash -ne $legacyExeHash) {
        throw 'The preview installation or uninstallation changed the published 0.12.1 application.'
    }
    foreach ($path in $fixtureHashes.Keys) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf) -or
            (Get-FileHash -LiteralPath $path).Hash -ne $fixtureHashes[$path]) {
            throw "SDK Preview modified production per-user data: $path"
        }
    }
}
function Assert-Payload {
    $exe = Get-Item -LiteralPath (Join-Path $previewDirectory 'PasskeyDesk.exe')
    foreach ($path in @('hostfxr.dll', 'coreclr.dll', 'PresentationFramework.dll', 'PasskeyDesk.runtimeconfig.json',
        'Yubico.YubiKey.dll', 'Yubico.Core.dll', 'Yubico.NativeShims.dll', 'e_sqlite3.dll')) {
        if (!(Test-Path -LiteralPath (Join-Path $previewDirectory $path) -PathType Leaf)) {
            throw "Missing installed SDK Preview file: $path"
        }
    }
    foreach ($name in @('yubienroll.exe', 'ykman.exe', 'PasskeyDesk.ConsoleHost.exe')) {
        if (Get-ChildItem -LiteralPath $previewDirectory -Filter $name -Recurse -File) { throw "Unexpected CLI payload: $name" }
    }
    if (Test-Path -LiteralPath (Join-Path $previewDirectory 'policy/PasskeyDesk.admx')) {
        throw 'SDK Preview must not distribute the production administrative template.'
    }
    foreach ($pack in @('microsoft.netcore.app.runtime.win-x64', 'microsoft.windowsdesktop.app.runtime.win-x64')) {
        $license = Get-ChildItem -LiteralPath (Join-Path $previewDirectory "notices/$pack") -File |
            Where-Object { $_.Name -match '^LICENSE(\..+)?$' }
        if (!$license) { throw "Missing installed license for $pack." }
    }
    $runtimeOptions = (Get-Content -LiteralPath (Join-Path $previewDirectory 'PasskeyDesk.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions
    if ($runtimeOptions.framework -or $runtimeOptions.frameworks) { throw 'Installed app depends on a shared .NET runtime.' }
    foreach ($framework in @('Microsoft.NETCore.App','Microsoft.WindowsDesktop.App')) {
        $included = @($runtimeOptions.includedFrameworks | Where-Object Name -eq $framework)
        if ($included.Count -ne 1 -or $included[0].version -ne $expected.BundledRuntimeVersion) {
            throw "Incorrect bundled framework: $framework."
        }
    }
    if (!(Test-Path -LiteralPath $previewShortcut)) { throw 'Missing SDK Preview Start menu shortcut.' }
    $registration = @(Get-Registration $expected.Product)
    if ($registration.Count -ne 1 -or $registration[0].Publisher -ne $expected.Company -or
        $registration[0].DisplayVersion -ne $expected.Version -or
        !$registration[0].UninstallString -or $registration[0].DisplayIcon -ne ('"{0}",0' -f $exe.FullName)) {
        throw 'Preview Programs and Features metadata does not match the application release metadata.'
    }
}
function Assert-SmokeTest {
    $smokeReport = Join-Path $env:TEMP 'PasskeyDesk-native-smoke.txt'
    if (Test-Path -LiteralPath $smokeReport) { Remove-Item -LiteralPath $smokeReport }
    $app = Start-Process -FilePath (Join-Path $previewDirectory 'PasskeyDesk.exe') -ArgumentList '--native-smoke-test' -PassThru
    try {
        if (!$app.WaitForExit(90000)) {
            Stop-Process -Id $app.Id -Force
            $app.WaitForExit()
            throw 'The SDK Preview native startup check timed out.'
        }
        if ($app.ExitCode -ne 0 -or !(Test-Path -LiteralPath $smokeReport -PathType Leaf)) {
            throw "SDK Preview native startup check failed with exit code $($app.ExitCode)."
        }
    } finally {
        if (Test-Path -LiteralPath $smokeReport) {
            Copy-Item -LiteralPath $smokeReport -Destination (Join-Path $DiagnosticsDirectory 'startup-report.txt')
        }
    }
}
function Initialize-LegacyFixtures {
    $settingsDir = Join-Path $env:LOCALAPPDATA 'Passkey Desk/Settings'
    $configDir = Join-Path $env:APPDATA 'Yubico/yubienroll'
    $settings = Join-Path $settingsDir 'settings.json'
    $config = Join-Path $configDir 'yubienroll.toml'
    foreach ($path in @($settings, $config)) {
        if (Test-Path -LiteralPath $path) { throw "Side-by-side test requires a clean user profile: $path exists." }
    }
    New-Item -ItemType Directory -Force -Path $settingsDir, $configDir | Out-Null
    @{
        Storage = @{ BaseFolder = (Join-Path $env:TEMP 'Passkey Desk legacy logs'); RetentionDays = 17 }
        SaveActivity = $true
        SaveRegistrations = $true
        SavePins = $false
        AllowHandoverMessages = $true
        AutomaticUpdateChecks = $false
    } | ConvertTo-Json | Set-Content -LiteralPath $settings -Encoding utf8
    @'
active_provider = "ci-example"

[providers.ci-example]
provider = "ENTRA"
tenant_id = "11111111-2222-3333-4444-555555555555"
client_id = "66666666-7777-8888-9999-aaaaaaaaaaaa"
redirect_uri = "http://localhost"
profile = "ci-profile"

[profiles.ci-profile]
min_pin_length = 4
random_pin = false
'@ | Set-Content -LiteralPath $config -Encoding utf8
    foreach ($path in @($settings, $config)) { $fixtureHashes[$path] = (Get-FileHash -LiteralPath $path).Hash }
}
Assert-PreviewAbsent
New-Item -ItemType Directory -Path $DiagnosticsDirectory -Force | Out-Null
try {
    if ($PreviousPackage) {
        if ((Get-Registration 'Passkey Desk for YubiKeys').Count -ne 0 -or
            (Test-Path -LiteralPath $legacyDirectory)) { throw 'Legacy MSI must not be preinstalled on CI runner.' }
        Invoke-Installer '/i' $PreviousPackage 'install-legacy.log'
        $legacyExeHash = (Get-FileHash -LiteralPath (Join-Path $legacyDirectory 'PasskeyDesk.exe')).Hash
        Initialize-LegacyFixtures
        Assert-LegacyPreserved
    }
    Invoke-Installer '/i' $Package 'install-preview.log'
    Assert-Payload
    Assert-LegacyPreserved
    Assert-SmokeTest
    Assert-LegacyPreserved
} finally {
    if ((Get-Registration $expected.Product).Count -gt 0) {
        Invoke-Installer '/x' $Package 'uninstall-preview.log'
    }
    Assert-PreviewAbsent
    Assert-LegacyPreserved
    if ($PreviousPackage -and (Get-Registration 'Passkey Desk for YubiKeys').Count -gt 0) {
        Invoke-Installer '/x' $PreviousPackage 'uninstall-legacy.log'
    }
    foreach ($path in $fixtureHashes.Keys) {
        if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path }
    }
}
Write-Host "Verified isolated SDK Preview MSI and coexistence with legacy 0.12.1: $([bool]$PreviousPackage)."
