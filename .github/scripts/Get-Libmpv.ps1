# Abstract:
#  Puts libmpv-2.dll in apps/Rise.Player.App/Native for each platform. Which release it is, and the checksums, are in NOTICE.txt there.

param(
    [string[]]$Platforms = @("x64", "ARM64")
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$native = Join-Path $PSScriptRoot "..\..\apps\Rise.Player.App\Native"
$notice = Get-Content (Join-Path $native "NOTICE.txt") -Raw
if ($notice -notmatch "Pinned upstream release: (\d+)") { throw "NOTICE.txt does not say which release of libmpv to use." }
$release = $Matches[1]

# The builds are taken down after about a month, so there is a copy of the one in use in github-resources.
$places = @(
    "https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/$release",
    "https://github.com/raynedotstudio/github-resources/releases/download/libmpv-$release"
)

$work = Join-Path ([System.IO.Path]::GetTempPath()) "rise-libmpv-$release"
New-Item -ItemType Directory -Force $work | Out-Null

foreach ($platform in $Platforms)
{
    $pattern = "(?s)(mpv-dev-\S+\.7z)\s+archive SHA-256: ([0-9a-f]{64})\s+Native\\$platform\\libmpv-2\.dll SHA-256: ([0-9a-f]{64})"
    if ($notice -notmatch $pattern) { throw "NOTICE.txt has no libmpv for $platform." }
    $name, $archiveSum, $librarySum = $Matches[1], $Matches[2], $Matches[3]
    $archive = Join-Path $work $name

    foreach ($place in $places)
    {
        try { Invoke-WebRequest "$place/$name" -OutFile $archive -UseBasicParsing }
        catch { Write-Host "Not at ${place}: $($_.Exception.Message)"; continue }
        if ((Get-FileHash $archive -Algorithm SHA256).Hash -eq $archiveSum) { break }
        Write-Host "$place/$name is not the file it was."
        Remove-Item $archive
    }
    if (-not (Test-Path $archive)) { throw "$name could not be downloaded. See libmpv in docs/BUILD.md." }

    $to = Join-Path $native $platform
    New-Item -ItemType Directory -Force $to | Out-Null
    7z e $archive "-o$to" libmpv-2.dll -y | Out-Null
    $library = Join-Path $to "libmpv-2.dll"
    if ($LASTEXITCODE -ne 0 -or (Get-FileHash $library -Algorithm SHA256).Hash -ne $librarySum) { throw "libmpv-2.dll for $platform is not the one in NOTICE.txt." }
    Write-Host "libmpv $release for $platform"
}
