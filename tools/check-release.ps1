<#
    Checks that the built installer version, the latest public GitHub Release tag, and the fixed
    Quark download destination agree. The GitHub Release is metadata/changelog only; it does not
    need an EXE, SHA256SUMS.txt, or a signature because the app never self-downloads or replaces itself.
#>
param(
    [string]$Exe = '',
    [string]$Repo = 'a756598009-cmyk/OpenNR-Installer-30X-nm'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
function Bad([string]$m) { Write-Host "  FAIL  $m" -ForegroundColor Red; $script:fail = $true }
function Ok([string]$m)  { Write-Host "  ok    $m" -ForegroundColor Green }
$fail = $false

$csproj = Join-Path $root 'src/AmdNr.App/AmdNr.App.csproj'
$declared = ([regex]'<Version>([^<]+)</Version>').Match((Get-Content $csproj -Raw)).Groups[1].Value
if (-not $declared) { Bad 'the csproj declares no <Version>' ; exit 1 }
Write-Host "csproj <Version>: $declared"

if (-not $Exe) { $Exe = Join-Path $root "artifacts/publish/win-x64/OpenNR-Installer.exe" }
if (Test-Path -LiteralPath $Exe) {
    $built = [version](Get-Item -LiteralPath $Exe).VersionInfo.FileVersion
    $says = if ($built.Revision -gt 0) { $built.ToString(4) } else { $built.ToString(3) }
    if ($says -eq $declared) { Ok "the built exe reports $declared" }
    else { Bad "the built exe reports $says, the csproj says $declared" }
} else {
    Write-Host "  skip  no exe at $Exe; run the normal dotnet publish first" -ForegroundColor Yellow
}

$downloadSource = Get-Content (Join-Path $root 'src/AmdNr.App/Services/AppUpdate.cs') -Raw
if ($downloadSource.Contains('https://pan.quark.cn/s/96256170ed6d?pwd=PTcf')) {
    Ok 'update download points to the configured Quark share'
} else { Bad 'AppUpdate.DownloadUrl does not point to the configured Quark share' }

$apiPath = "/repos/$Repo/releases/latest"
$releaseSources = @(
    @{ Name = 'GH-Proxy';   Url = "https://gh-proxy.com/https://api.github.com$apiPath" },
    @{ Name = 'GHFast';     Url = "https://ghfast.top/https://api.github.com$apiPath" },
    @{ Name = 'GHProxy.net';Url = "https://ghproxy.net/https://api.github.com$apiPath" },
    @{ Name = 'GitHub API'; Url = "https://api.github.com$apiPath" }
)
$headers = @{ 'User-Agent' = "OpenNR-Installer/$declared"; 'Accept' = 'application/vnd.github+json'; 'Cache-Control' = 'no-cache' }
$release = $null
$sourceUsed = $null
$sourceErrors = @()
foreach ($source in $releaseSources) {
    try {
        $candidate = Invoke-RestMethod -Uri $source.Url -Headers $headers -TimeoutSec 8
        $candidateTag = ([string]$candidate.tag_name) -replace '^[vV]', ''
        $expectedHtml = "https://github.com/$Repo/releases/tag/"
        $validRelease = ($candidateTag -match '^\d+\.\d+(\.\d+)?(\.\d+)?$') -and
            ([string]$candidate.html_url).StartsWith($expectedHtml, [StringComparison]::OrdinalIgnoreCase) -and
            (-not $candidate.draft) -and (-not $candidate.prerelease)
        if (-not $validRelease) {
            $sourceErrors += "$($source.Name): response is not valid metadata for $Repo"
            continue
        }
        $release = $candidate
        $sourceUsed = $source.Name
        break
    } catch {
        $sourceErrors += "$($source.Name): $($_.Exception.Message)"
    }
}

if ($null -eq $release) {
    Bad "all four release sources failed for $Repo : $($sourceErrors -join ' | ')"
} else {
    $tag = ([string]$release.tag_name) -replace '^[vV]', ''
    if ($tag -eq $declared) { Ok "the latest public release is $tag (source: $sourceUsed)" }
    else { Bad "latest public release is $tag but the project version is $declared (source: $sourceUsed)" }
    if ([string]::IsNullOrWhiteSpace([string]$release.body)) {
        Write-Host '  warn  the latest release has no release notes body' -ForegroundColor Yellow
    } else { Ok 'the latest release includes update notes' }
    Write-Host "release page: $($release.html_url)"
}

if ($fail) { Write-Host "`nDo not publish until the failures are fixed." -ForegroundColor Red; exit 1 }
Write-Host "`nLocal version and download destination agree." -ForegroundColor Green