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
    $build = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup
    $version = $build.Version
    $runtimeVersion = $build.BundledRuntimeVersion
    Invoke-Dotnet publish src/YubiEnroll.UI -c Release -r $Runtime --self-contained true `
        "-p:RuntimeFrameworkVersion=$runtimeVersion" '-p:PublishSingleFile=false' '-p:PublishTrimmed=false' `
        '-p:DebugType=None' '-p:DebugSymbols=false' -o "$out/app"
    Copy-Item LICENSE, THIRD-PARTY-NOTICES.md -Destination "$out/app"
    # Include the established production ADMX/ADML and examples with the SDK build.
    Copy-Item -Path "$PSScriptRoot/policy" -Destination "$out/app/policy" -Recurse -Force
    if (!(Test-Path -LiteralPath "$out/app/policy/PasskeyDesk.admx")) { throw 'Missing production administrative template.' }
    foreach ($name in @('PasskeyDesk.exe', 'hostfxr.dll', 'coreclr.dll', 'PresentationFramework.dll',
        'Yubico.YubiKey.dll', 'Yubico.Core.dll', 'Yubico.NativeShims.dll', 'e_sqlite3.dll')) {
        if (!(Test-Path -LiteralPath "$out/app/$name" -PathType Leaf)) { throw "Missing application payload: $name" }
    }
    # Keep notices from the exact restored runtime packs and packages.
    $assets = Get-Content src/YubiEnroll.UI/obj/project.assets.json -Raw | ConvertFrom-Json
    $runtimePacks = @("microsoft.netcore.app.runtime.$Runtime/$runtimeVersion", "microsoft.windowsdesktop.app.runtime.$Runtime/$runtimeVersion")
    $packages = @($assets.libraries.PSObject.Properties.Value |
        Where-Object type -eq 'package' | ForEach-Object path)
    foreach ($packagePath in (($runtimePacks + $packages) | Sort-Object -Unique)) {
        $packDir = $assets.packageFolders.PSObject.Properties.Name |
            ForEach-Object { Join-Path $_ $packagePath } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Container } |
            Select-Object -First 1
        if (!$packDir) { throw "Could not locate restored package $packagePath." }
        $pack = $packagePath.Split('/')[0]
        $notices = @(Get-ChildItem -LiteralPath $packDir -File | Where-Object { $_.Name -match '^(LICENSE|THIRD.PARTY.NOTICES)(\..+)?$' })
        if (!$notices) {
            if ($packagePath -in $runtimePacks) { throw "No license notices found for $packagePath." }
            continue
        }
        $noticeDir = New-Item -ItemType Directory -Path "$out/app/notices/$pack"
        $notices | Copy-Item -Destination $noticeDir.FullName
    }
    if ($TimestampServer -and -not $SigningCertificateThumbprint) { throw 'TimestampServer requires SigningCertificateThumbprint.' }
    if ($SigningCertificateThumbprint) {
        & "$PSScriptRoot/scripts/Sign-App.ps1" -AppDirectory "$out/app" -CertificateThumbprint $SigningCertificateThumbprint -TimestampServer $TimestampServer
    }
    # The production MSI upgrades the installed 0.12.1 product family.
    if ($IncludeMsi) {
        & "$PSScriptRoot/installer/New-SetupArtwork.ps1" -Destination "$out/installer-assets"
        Invoke-Dotnet build installer/PasskeyDesk.wixproj -c Release "-p:OutputPath=$out/installer"
    } else {
        Compress-Archive -Path "$out/app/*" -DestinationPath "$out/PasskeyDesk-for-YubiKeys-$version-$Runtime.zip" -Force
    }
} finally { Pop-Location }
