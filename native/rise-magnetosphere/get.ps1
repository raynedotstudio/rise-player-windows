# Makes the visualiser extension with the original Magnetosphere in it, for use on this computer only.
# It builds rise-magnetosphere, and takes Apple's VisualizerService out of the iTunes 12.6.5
# installer, which it downloads from Apple (some 300 MB) unless it is given with -Installer.
# Needs Rust with its x64 target, 7-Zip, and what docs/EXTENSIONS.md asks for to sign an extension.
# Do not pass the package on, nor put it in dist or BundledExtensions: Apple's file is in it.
param([string]$Installer)

$ErrorActionPreference = 'Stop'
$source = 'https://secure-appldnld.apple.com/itunes12/091-87821-20180912-69177170-B085-11E8-B6AB-C1D03409AD2A/iTunes12.6.5.dmg'
$installerDigest = '7404f9b766075f45f8441cd0657f51ac227249cf205281212618dffa371c50f0'
$componentDigest = 'e720694615a4d684c19bb424e7f8ad8ce07254333e72b8dc37104dc6deb918e0'
$component = './Applications/iTunes.app/Contents/XPCServices/VisualizerService.xpc/Contents/MacOS/VisualizerService'
$native = Split-Path $PSScriptRoot
$folder = Join-Path $native 'target\magnetosphere'
$extension = Join-Path (Split-Path $native) 'extensions\visualiser'
$target = Join-Path $folder 'VisualizerService'

function Test-Digest([string]$file, [string]$digest) {
    (Test-Path -LiteralPath $file) -and (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -eq $digest
}

New-Item -ItemType Directory -Force $folder | Out-Null

Push-Location $native
try {
    cargo build --release --target x86_64-pc-windows-msvc -p rise-magnetosphere
    if ($LASTEXITCODE) { throw 'rise-magnetosphere could not be built.' }
    $built = 'target\x86_64-pc-windows-msvc\release\rise-magnetosphere.exe'
    Copy-Item -LiteralPath $built $folder -Force
}
finally { Pop-Location }

if (-not (Test-Digest $target $componentDigest)) {
    $zip = Join-Path $env:ProgramFiles '7-Zip\7z.exe'
    if (-not (Test-Path -LiteralPath $zip)) { throw 'Install 7-Zip first, which can read the installer.' }
    $work = Join-Path ([IO.Path]::GetTempPath()) ('magnetosphere-' + [guid]::NewGuid())
    New-Item -ItemType Directory $work | Out-Null
    try {
        if (-not $Installer) {
            $Installer = Join-Path $work 'iTunes.dmg'
            curl.exe --fail --location --retry 2 --output $Installer $source
            if ($LASTEXITCODE) { throw 'iTunes could not be downloaded.' }
        }
        if (-not (Test-Digest $Installer $installerDigest)) { throw 'This is not the iTunes 12.6.5 installer for Mac.' }
        # Nothing of the installer is run. PowerShell would change the bytes between the programs.
        $taken = Join-Path $work 'VisualizerService'
        $script = Join-Path $work 'take.cmd'
        $tar = Join-Path $env:SystemRoot 'System32\tar.exe'
        Set-Content -LiteralPath $script -Encoding Default -Value @(
            '@echo off'
            "`"$zip`" e -so -bd `"$((Resolve-Path -LiteralPath $Installer).Path)`" `"iTunes/Install iTunes.pkg`" 2>nul | `"$tar`" -xOf - iTunesX.pkg/Payload | `"$tar`" -xOf - $component > `"$taken`""
        )
        cmd.exe /d /c $script
        if (-not (Test-Digest $taken $componentDigest)) { throw 'The visualiser could not be taken out of the installer.' }
        Move-Item -LiteralPath $taken $target -Force
    }
    finally { Remove-Item -LiteralPath $work -Recurse -Force }
}

dotnet build (Join-Path $extension 'risems_ex_visualiser.csproj') -c Release -p:Platform=x64 "-p:MagnetosphereFolder=$folder"
if ($LASTEXITCODE) { throw 'The extension could not be built.' }
$package = Join-Path $extension 'obj\private\risems-ex-visualiser.rmpx'
Write-Host "Import $package in the player's settings, under Extensions. Magnetosphere is then one of the visualisers."
