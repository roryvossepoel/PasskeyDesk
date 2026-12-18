# Runs on a clean, disposable Windows runner. The optional previous MSI tests a real major upgrade.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Package,
    [string]$PreviousPackage,
    [string]$DiagnosticsDirectory = (Join-Path $env:TEMP 'PasskeyDesk-msi-tests')
)
$ErrorActionPreference = 'Stop'
$directory = Join-Path $env:ProgramFiles 'Passkey Desk'
$shortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Passkey Desk.lnk'
$uninstallKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
$fixtureHashes = @{}
[xml]$metadata = Get-Content -Raw (Join-Path $PSScriptRoot '../Directory.Build.props')
$expected = $metadata.Project.PropertyGroup

function Get-ProductRegistration {
    Get-ItemProperty "$uninstallKey\*" | Where-Object { $_.DisplayName -eq $expected.Product }
}

function Invoke-Installer([string]$Action, [string]$Path, [string]$LogName) {
    $logPath = Join-Path $DiagnosticsDirectory $LogName
    $result = Start-Process msiexec.exe -ArgumentList "$Action `"$Path`" /qn /norestart /l*v `"$logPath`"" -PassThru -Wait
    if ($result.ExitCode -notin 0, 3010) { throw "msiexec $Action returned $($result.ExitCode). See $logPath." }
}

function Assert-AppNotInstalled {
    if ((Test-Path -LiteralPath $directory) -or (Test-Path -LiteralPath $shortcut) -or (Get-ProductRegistration)) {
        throw 'Passkey Desk app files, shortcut or uninstall registration are present.'
    }
}

function Assert-Payload {
    $exe = Get-Item -LiteralPath (Join-Path $directory 'PasskeyDesk.exe')
    foreach ($path in @('hostfxr.dll', 'coreclr.dll', 'PresentationFramework.dll', 'PasskeyDesk.runtimeconfig.json',
        'Yubico.YubiKey.dll', 'Yubico.Core.dll', 'Yubico.NativeShims.dll', 'e_sqlite3.dll',
        'policy/PasskeyDesk.admx', 'policy/en-US/PasskeyDesk.adml')) {
        if (!(Test-Path -LiteralPath (Join-Path $directory $path) -PathType Leaf)) { throw "Missing installed file: $path" }
    }
    foreach ($name in @('yubienroll.exe', 'ykman.exe', 'PasskeyDesk.ConsoleHost.exe')) {
        if (Get-ChildItem -LiteralPath $directory -Filter $name -Recurse -File) { throw "Unexpected CLI payload: $name" }
    }
    foreach ($pack in @('microsoft.netcore.app.runtime.win-x64', 'microsoft.windowsdesktop.app.runtime.win-x64')) {
        $license = Get-ChildItem -LiteralPath (Join-Path $directory "notices/$pack") -File |
            Where-Object { $_.Name -match '^LICENSE(\..+)?$' }
        if (!$license) { throw "Missing installed license for $pack." }
    }

    $runtimeOptions = (Get-Content -LiteralPath (Join-Path $directory 'PasskeyDesk.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions
    if ($runtimeOptions.framework -or $runtimeOptions.frameworks) { throw 'Installed app depends on a shared .NET runtime.' }
    foreach ($framework in @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App')) {
        $included = @($runtimeOptions.includedFrameworks | Where-Object Name -eq $framework)
        if ($included.Count -ne 1 -or $included[0].version -ne $expected.BundledRuntimeVersion) {
            throw "Incorrect bundled framework: $framework."
        }
    }

    if (!(Test-Path -LiteralPath $shortcut)) { throw 'Missing all-users Start menu shortcut.' }
    $registration = @(Get-ProductRegistration)
    if ($registration.Count -ne 1 -or $registration[0].Publisher -ne $expected.Company -or
        $registration[0].DisplayVersion -ne $expected.Version -or
        !$registration[0].UninstallString -or $registration[0].DisplayIcon -ne ('"{0}",0' -f $exe.FullName)) {
        throw 'Programs and Features metadata does not match the application release metadata.'
    }
}

function Assert-SmokeTest {
    $smokeReport = Join-Path $env:TEMP 'PasskeyDesk-native-smoke.txt'
    if (Test-Path -LiteralPath $smokeReport) { Remove-Item -LiteralPath $smokeReport }
    $app = Start-Process -FilePath (Join-Path $directory 'PasskeyDesk.exe') -ArgumentList '--native-smoke-test' -PassThru
    try {
        if (!$app.WaitForExit(90000)) {
            Stop-Process -Id $app.Id -Force
            $app.WaitForExit()
            throw 'The installed app did not complete its native startup check within 90 seconds.'
        }
        if ($app.ExitCode -ne 0 -or !(Test-Path -LiteralPath $smokeReport -PathType Leaf)) {
            throw "The installed app's native startup check failed with exit code $($app.ExitCode)."
        }
    } finally {
        if (Test-Path -LiteralPath $smokeReport) {
            Copy-Item -LiteralPath $smokeReport -Destination (Join-Path $DiagnosticsDirectory 'startup-report.txt')
        }
    }
}

function Initialize-UpgradeFixtures {
    $settingsDir = Join-Path $env:LOCALAPPDATA 'Passkey Desk/Settings'
    $configDir = Join-Path $env:APPDATA 'Yubico/yubienroll'
    $settings = Join-Path $settingsDir 'settings.json'
    $config = Join-Path $configDir 'yubienroll.toml'
    foreach ($path in @($settings, $config)) {
        if (Test-Path -LiteralPath $path) { throw "The upgrade test requires a clean user profile: $path exists." }
    }
    New-Item -ItemType Directory -Force -Path $settingsDir, $configDir | Out-Null
    @{
        Storage = @{ BaseFolder = (Join-Path $env:TEMP 'Passkey Desk upgrade logs'); RetentionDays = 17 }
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

function Assert-UpgradeFixtures {
    foreach ($path in $fixtureHashes.Keys) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-FileHash -LiteralPath $path).Hash -ne $fixtureHashes[$path]) {
            throw "Upgrade or removal modified user settings: $path."
        }
    }
}

Assert-AppNotInstalled
New-Item -ItemType Directory -Path $DiagnosticsDirectory -Force | Out-Null
try {
    if ($PreviousPackage) {
        Invoke-Installer '/i' $PreviousPackage 'install-previous.log'
        $previous = @(Get-ProductRegistration)
        if ($previous.Count -ne 1 -or $previous[0].DisplayVersion -ne '0.12.1') { throw 'Expected the original 0.12.1 installation.' }
        Initialize-UpgradeFixtures
    }
    Invoke-Installer '/i' $Package 'install-current.log'
    Assert-Payload
    Assert-UpgradeFixtures
    Assert-SmokeTest
    Assert-UpgradeFixtures
} finally {
    $installed = @(Get-ProductRegistration)
    if ($installed.DisplayVersion -contains $expected.Version) {
        Invoke-Installer '/x' $Package 'uninstall-current.log'
    }
    if ($PreviousPackage -and $installed.DisplayVersion -contains '0.12.1') {
        Invoke-Installer '/x' $PreviousPackage 'uninstall-previous.log'
    }
    try {
        Assert-UpgradeFixtures
    } finally {
        foreach ($path in $fixtureHashes.Keys) {
            if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path }
        }
    }
}
Assert-AppNotInstalled
Write-Host "Verified installation, startup and removal of the self-contained MSI. Upgrade tested: $([bool]$PreviousPackage)."
