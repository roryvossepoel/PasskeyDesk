# Windows GitHub Actions only. Installs the genuine published 0.12.1 MSI,
# then performs an in-place MajorUpgrade to the native SDK candidate.
# All user configuration fixtures contain synthetic values; no YubiKeys are touched.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Package,
    [string]$PreviousPackage,
    [string]$DiagnosticsDirectory = (Join-Path $env:TEMP 'PasskeyDesk-production-upgrade-tests')
)
$ErrorActionPreference = 'Stop'
[xml]$meta = Get-Content -Raw (Join-Path $PSScriptRoot '../Directory.Build.props')
$expected = $meta.Project.PropertyGroup
if ($expected.Product -ne 'Passkey Desk for YubiKeys') {
    throw 'Refusing to run the production upgrade test against an SDK Preview package.'
}
$installDir = Join-Path $env:ProgramFiles 'Passkey Desk'
$shortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Passkey Desk.lnk'
$uninstallKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
$policyRoot = 'HKLM:\SOFTWARE\Policies\PasskeyDesk'
$oldConfig = Join-Path $env:APPDATA 'Yubico\yubienroll\yubienroll.toml'
$oldPrefs = Join-Path $env:LOCALAPPDATA 'Passkey Desk\Settings\settings.json'
$fixtureHashes = @{}
$newWasInstalled = $false
$oldWasInstalled = $false

function Get-Product {
    @(Get-ItemProperty "$uninstallKey\*" | Where-Object { $_.DisplayName -eq $expected.Product })
}
function Assert-NotInstalled {
    if ((Get-Product).Count -ne 0 -or (Test-Path -LiteralPath $shortcut) -or
        (Test-Path -LiteralPath $installDir)) {
        throw 'A production installation is already present or was not completely uninstalled.'
    }
}
function Invoke-Msi([string]$Action, [string]$Msi, [string]$LogName) {
    $log = Join-Path $DiagnosticsDirectory $LogName
    $args = @($Action, ('"{0}"' -f $Msi), '/qn', '/norestart', '/l*v', ('"{0}"' -f $log)) -join ' '
    $proc = Start-Process msiexec.exe -ArgumentList $args -Wait -PassThru
    if ($proc.ExitCode -notin 0,3010) { throw "msiexec $Action returned $($proc.ExitCode). See $log." }
}
function Initialize-LegacyFixtures {
    foreach ($path in @($oldConfig,$oldPrefs)) {
        if (Test-Path -LiteralPath $path) { throw "Expected a clean CI profile: $path" }
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
    }
    @'
active_provider = "ci-upgrade"

[providers.ci-upgrade]
provider = "ENTRA"
tenant_id = "11111111-2222-3333-4444-555555555555"
client_id = "66666666-7777-8888-9999-aaaaaaaaaaaa"
redirect_uri = "http://localhost/yubienroll-redirect"
profile = "ci-profile"

[profiles.ci-profile]
reset = true
min_pin_length = 6
random_pin = true
random_pin_length = 6
force_pin_change = true
require_always_uv = false
require_ea = false
'@ | Set-Content -LiteralPath $oldConfig -Encoding utf8
    @{
        Storage = @{ BaseFolder = (Join-Path $env:LOCALAPPDATA 'Passkey Desk\Logs'); RetentionDays = 17 }
        SaveActivity = $true
        SaveRegistrations = $true
        SavePins = $false
        AllowHandoverMessages = $true
        AutomaticUpdateChecks = $false
    } | ConvertTo-Json | Set-Content -LiteralPath $oldPrefs -Encoding utf8

    # An existing policy must not be deleted or relocated by Windows Installer.
    if (Test-Path $policyRoot) { throw "Clean test runner expected; production policy exists." }
    $tenantKey = Join-Path $policyRoot 'YubiEnroll\Tenants'
    $profileKey = Join-Path $policyRoot 'YubiEnroll\Profiles'
    New-Item -Path $tenantKey -Force | Out-Null
    New-Item -Path $profileKey -Force | Out-Null
    $tenantJson = '[{"name":"CI Managed","tenantId":"11111111-2222-3333-4444-555555555555","clientId":"66666666-7777-8888-9999-aaaaaaaaaaaa","redirectUri":"http://localhost/yubienroll-redirect"}]'
    $profileJson = '[{"name":"CI Profile","reset":true,"minPinLength":6,"randomPin":true,"randomPinLength":6,"forcePinChange":true,"alwaysUv":false,"requireEa":false}]'
    New-ItemProperty -Path $tenantKey -Name TenantsJson -PropertyType String -Value $tenantJson -Force | Out-Null
    New-ItemProperty -Path $profileKey -Name ProfilesJson -PropertyType String -Value $profileJson -Force | Out-Null
    foreach ($path in @($oldConfig,$oldPrefs)) {
        $fixtureHashes[$path] = (Get-FileHash -LiteralPath $path).Hash
    }
}
function Assert-Fixtures {
    if (!$PreviousPackage) { return }
    foreach ($path in $fixtureHashes.Keys) {
        if (!(Test-Path -LiteralPath $path) -or
            (Get-FileHash -LiteralPath $path).Hash -ne $fixtureHashes[$path]) {
            throw "In-place upgrade modified legacy per-user configuration: $path"
        }
    }
    if (!(Get-ItemProperty (Join-Path $policyRoot 'YubiEnroll\Tenants')).TenantsJson.Contains('"CI Managed"') -or
        !(Get-ItemProperty (Join-Path $policyRoot 'YubiEnroll\Profiles')).ProfilesJson.Contains('"CI Profile"')) {
        throw 'In-place upgrade changed the existing ADMX registry values.'
    }
}
function Assert-InstalledPayload {
    $exe = Join-Path $installDir 'PasskeyDesk.exe'
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'New production executable is missing.' }
    foreach ($name in @('coreclr.dll','hostfxr.dll','PresentationFramework.dll',
        'PasskeyDesk.runtimeconfig.json','Yubico.YubiKey.dll','Yubico.Core.dll',
        'Yubico.NativeShims.dll','e_sqlite3.dll','policy\PasskeyDesk.admx',
        'policy\en-US\PasskeyDesk.adml')) {
        if (!(Test-Path -LiteralPath (Join-Path $installDir $name) -PathType Leaf)) {
            throw "Missing installed SDK payload or ADMX: $name"
        }
    }
    foreach ($name in @('yubienroll.exe','ykman.exe','PasskeyDesk.ConsoleHost.exe')) {
        if (Get-ChildItem -LiteralPath $installDir -Filter $name -Recurse -File) {
            throw "Unexpected external command dependency: $name"
        }
    }
    foreach ($file in @('policy\PasskeyDesk.admx','policy\en-US\PasskeyDesk.adml')) {
        if ((Get-FileHash -LiteralPath (Join-Path $installDir $file)).Hash -ne
            (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot "..\$file")).Hash) {
            throw "Production policy template differs from established ADMX/ADML: $file"
        }
    }
    $runtime = (Get-Content -LiteralPath (Join-Path $installDir 'PasskeyDesk.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions
    if ($runtime.framework -or $runtime.frameworks) { throw 'Production upgrade requires a shared .NET installation.' }
    foreach ($name in @('Microsoft.NETCore.App','Microsoft.WindowsDesktop.App')) {
        $actual = @($runtime.includedFrameworks | Where-Object Name -eq $name)
        if ($actual.Count -ne 1 -or $actual[0].version -ne $expected.BundledRuntimeVersion) {
            throw "Incorrect bundled framework: $name"
        }
    }
    $installed = @(Get-Product)
    if ($installed.Count -ne 1 -or $installed[0].DisplayVersion -ne $expected.Version -or
        $installed[0].Publisher -ne $expected.Company -or
        $installed[0].DisplayIcon -ne ('"{0}",0' -f $exe) -or
        !(Test-Path -LiteralPath $shortcut)) {
        throw 'The old production MSI was not correctly upgraded to one registered product.'
    }
}
New-Item -ItemType Directory -Path $DiagnosticsDirectory -Force | Out-Null
Assert-NotInstalled
try {
    if ($PreviousPackage) {
        Invoke-Msi '/i' $PreviousPackage 'install-0121.log'
        $oldWasInstalled = $true
        if ((Get-Product).Count -ne 1 -or (Get-Product)[0].DisplayVersion -ne '0.12.1') {
            throw 'The published 0.12.1 installer did not install as expected.'
        }
        Initialize-LegacyFixtures
        $oldHash = (Get-FileHash -LiteralPath (Join-Path $installDir 'PasskeyDesk.exe')).Hash
    }
    Invoke-Msi '/i' $Package ($PreviousPackage ? 'upgrade-to-native-sdk.log' : 'clean-install.log')
    $newWasInstalled = $true
    Assert-InstalledPayload
    Assert-Fixtures
    if ($PreviousPackage) {
        $admxResult = Join-Path $DiagnosticsDirectory 'restored-admx-policy.toml'
        dotnet run --project (Join-Path $PSScriptRoot 'YubiEnroll.Tests') -c Release -- --verify-production-admx $admxResult
        if ($LASTEXITCODE -ne 0) { throw 'Existing production ADMX failed to reconstruct managed config after upgrade.' }
    }
    if ($PreviousPackage -and (Get-FileHash -LiteralPath (Join-Path $installDir 'PasskeyDesk.exe')).Hash -eq $oldHash) {
        throw 'The installed executable was not replaced by the SDK production candidate.'
    }
    if (Test-Path -LiteralPath (Join-Path $env:ProgramFiles 'Passkey Desk SDK Preview')) {
        throw 'A production upgrade must not install a second SDK Preview application.'
    }
    Write-Host ('PASS: ' + ($PreviousPackage ? '0.12.1 in-place upgrade' : 'clean production install'))
}
finally {
    if ($newWasInstalled -and (Get-Product).Count -gt 0) {
        Invoke-Msi '/x' $Package 'uninstall-new.log'
    }
    if ($oldWasInstalled -and (Get-Product).Count -gt 0) {
        Invoke-Msi '/x' $PreviousPackage 'uninstall-old-after-failure.log'
    }
    Assert-NotInstalled
    if ($PreviousPackage) {
        Assert-Fixtures
        Remove-Item -LiteralPath $policyRoot -Recurse -Force -ErrorAction SilentlyContinue
        foreach ($path in $fixtureHashes.Keys) {
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
        }
    }
}
