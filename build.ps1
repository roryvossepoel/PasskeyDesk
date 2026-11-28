[CmdletBinding()]
param(
    [ValidateSet('win-x64')][string]$Runtime = 'win-x64',
    [switch]$SkipTests,
    [switch]$IncludeMsi,
    [string]$SigningCertificateThumbprint,
    [string]$TimestampServer
)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    function Invoke-Dotnet {
        & dotnet @args
        if ($LASTEXITCODE -ne 0) { throw "dotnet failed with exit code $LASTEXITCODE" }
    }
    if (-not $SkipTests) { Invoke-Dotnet run --project tests/YubiEnroll.Tests -c Release }
    $out = Join-Path $PSScriptRoot "artifacts/$Runtime"
    if (Test-Path $out) { Remove-Item -LiteralPath $out -Recurse -Force }
    $version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $bundle = @('-p:SelfContained=false', '-p:PublishSelfContained=false', '-p:PublishSingleFile=true', '-p:PublishTrimmed=false', '-p:DebugType=None', '-p:DebugSymbols=false')
    Invoke-Dotnet publish src/YubiEnroll.UI -c Release -r $Runtime @bundle -o "$out/app"
    Invoke-Dotnet publish src/YubiEnroll.ConsoleHost -c Release -r $Runtime @bundle -o "$out/host"
    # Bundle application assemblies only; .NET 10 Desktop Runtime is a prerequisite.
    Move-Item -LiteralPath "$out/host/PasskeyDesk.ConsoleHost.exe" -Destination "$out/app/PasskeyDesk.ConsoleHost.exe"
    Copy-Item LICENSE, THIRD-PARTY-NOTICES.md -Destination "$out/app"
    $files = @(Get-ChildItem -LiteralPath "$out/app" -Recurse -File)
    if ($files.Count -ne 5 -or !(Test-Path "$out/app/e_sqlite3.dll")) { throw "Expected two executables, e_sqlite3.dll and two license files; got $($files.Count) files." }
    if ($TimestampServer -and -not $SigningCertificateThumbprint) { throw 'TimestampServer requires SigningCertificateThumbprint.' }
    if ($SigningCertificateThumbprint) {
        & "$PSScriptRoot/scripts/Sign-App.ps1" -AppDirectory "$out/app" -CertificateThumbprint $SigningCertificateThumbprint -TimestampServer $TimestampServer
    }
    Copy-Item -Recurse -LiteralPath policy -Destination "$out/app/policy"
    Compress-Archive -Path "$out/app/*" -DestinationPath "$out/PasskeyDesk-for-YubiKeys-$version-$Runtime.zip" -Force
    if ($IncludeMsi) {
        & "$PSScriptRoot/installer/New-SetupArtwork.ps1" -Destination "$out/installer-assets"
        Invoke-Dotnet build installer/PasskeyDesk.wixproj -c Release "-p:OutputPath=$out/installer"
    }
} finally { Pop-Location }
