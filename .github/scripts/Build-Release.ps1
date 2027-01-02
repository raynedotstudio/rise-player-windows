# Abstract:
#  Builds the signed .msixbundle for x64 and ARM64, and puts it in a folder with the certificate that people install.
#  The certificate the project names, with its private key, has to be in the current user's store already.

param(
    [Parameter(Mandatory)] [string]$Destination,
    # File names of the packages in BundledExtensions to put in the app, without .rmpx. The rest are deleted from there.
    [string[]]$Extensions = @()
)

$ErrorActionPreference = "Stop"

$app = (Resolve-Path (Join-Path $PSScriptRoot "..\..\apps\Rise.Player.App")).Path
$project = Join-Path $app "Rise.Player.App.csproj"

$thumbprint = ([xml](Get-Content $project -Raw)).SelectSingleNode("//PackageCertificateThumbprint").InnerText
$certificate = Get-Item "Cert:\CurrentUser\My\$thumbprint" -ErrorAction SilentlyContinue
if (-not $certificate -or -not $certificate.HasPrivateKey) { throw "The certificate that the project is signed with, $thumbprint, is not here." }
if ($certificate.NotAfter -lt (Get-Date)) { throw "The certificate ran out on $($certificate.NotAfter.ToString('d MMMM yyyy'))." }
if ($certificate.NotAfter -lt (Get-Date).AddDays(60)) { Write-Host "::warning::The certificate runs out on $($certificate.NotAfter.ToString('d MMMM yyyy'))." }

foreach ($platform in "x64", "ARM64")
{
    if (-not (Test-Path (Join-Path $app "Native\$platform\libmpv-2.dll"))) { throw "There is no libmpv for $platform. Run Get-Libmpv.ps1 first." }
}

$bundled = Join-Path $app "BundledExtensions"
foreach ($name in $Extensions)
{
    if (-not (Test-Path (Join-Path $bundled "$name.rmpx"))) { throw "There is no $name.rmpx in BundledExtensions." }
}
Get-ChildItem $bundled -Filter *.rmpx | Where-Object { $Extensions -notcontains $_.BaseName } | Remove-Item
Write-Host "Extensions in the app: $(if ($Extensions) { $Extensions -join ', ' } else { 'none' })"

$packages = Join-Path ([System.IO.Path]::GetTempPath()) "rise-packages"
if (Test-Path $packages) { Remove-Item $packages -Recurse }

msbuild $project -t:Restore -v:minimal -p:Configuration=Release -p:Platform=x64 -p:PublishReadyToRun=true
if ($LASTEXITCODE -ne 0) { throw "The packages it needs could not be restored." }

# With a timestamp, it can still be installed once the certificate has run out.
msbuild $project -t:Build -v:minimal -clp:ErrorsOnly `
    -p:GenerateAppxPackageOnBuild=true `
    -p:Configuration=Release `
    -p:Platform=x64 `
    "-p:AppxBundlePlatforms=x64|ARM64" `
    -p:AppxBundle=Always `
    -p:UapAppxPackageBuildMode=SideloadOnly `
    "-p:AppxPackageDir=$packages\" `
    -p:AppxPackageSigningTimestampServerUrl=http://timestamp.digicert.com
if ($LASTEXITCODE -ne 0) { throw "It did not build." }

$bundle = @(Get-ChildItem $packages -Recurse -Filter *.msixbundle)
if ($bundle.Count -ne 1) { throw "There should be one .msixbundle, and there are $($bundle.Count)." }
$signer = (Get-AuthenticodeSignature $bundle[0].FullName).SignerCertificate
if (-not $signer -or $signer.Thumbprint -ne $thumbprint) { throw "The .msixbundle is not signed with the right certificate." }

New-Item -ItemType Directory -Force $Destination | Out-Null
Copy-Item $bundle[0].FullName $Destination
Export-Certificate -Cert $certificate -FilePath (Join-Path $Destination "$($bundle[0].BaseName).cer") | Out-Null
Get-ChildItem $Destination | ForEach-Object { Write-Host "$($_.Name) ($([math]::Round($_.Length / 1MB, 1)) MB)" }
