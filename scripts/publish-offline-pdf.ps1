# Run on a connected build machine matching the target OS/architecture.
# Nothing in this script runs during application startup or ordinary dotnet publish.
param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (-not ($IsWindows -or $IsLinux)) { throw 'Supported targets: Windows x64, Linux x64.' }
if ([Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') { throw 'This packaging script currently supports x64 only.' }
$rid = if ($IsWindows) { 'win-x64' } else { 'linux-x64' }
$out = [IO.Path]::GetFullPath($Output)
if ((Test-Path -LiteralPath $out) -and @(Get-ChildItem -LiteralPath $out -Force).Count -ne 0) { throw 'Use an empty output directory.' }
New-Item -ItemType Directory -Force -Path $out | Out-Null
& dotnet publish (Join-Path $root 'web/web.csproj') -c Release -r $rid --self-contained false -o $out
if ($LASTEXITCODE -ne 0) { throw 'Backend publish failed.' }
$installer = Join-Path $out 'playwright.ps1'
if (-not (Test-Path -LiteralPath $installer)) {
    $installer = Join-Path $root "web/bin/Release/net9.0/$rid/playwright.ps1"
}
if (-not (Test-Path -LiteralPath $installer)) { throw 'Playwright CLI script not found in build/publish output.' }
if (-not (Test-Path -LiteralPath (Join-Path $out '.playwright'))) { throw 'Published Playwright driver missing.' }
$resources = Join-Path $out 'Resources'
$browsers = Join-Path $resources 'Browsers'
$fonts = Join-Path $resources 'Fonts/Vazirmatn'
New-Item -ItemType Directory -Force -Path $browsers,$fonts | Out-Null
$previous = $env:PLAYWRIGHT_BROWSERS_PATH
$previousGc = $env:PLAYWRIGHT_SKIP_BROWSER_GC
try {
    $env:PLAYWRIGHT_BROWSERS_PATH = $browsers
    $env:PLAYWRIGHT_SKIP_BROWSER_GC = '1'
    & pwsh -NoProfile -File $installer install chromium --no-shell
    if ($LASTEXITCODE -ne 0) { throw 'Chromium installation failed.' }
} finally {
    $env:PLAYWRIGHT_BROWSERS_PATH = $previous
    $env:PLAYWRIGHT_SKIP_BROWSER_GC = $previousGc
}
# Installer bookkeeping is not necessary for execution of the explicit bundled executable.
$links = Join-Path $browsers '.links'
if (Test-Path -LiteralPath $links) { Remove-Item -LiteralPath $links -Recurse -Force }
$exeName = if ($IsWindows) { 'chrome.exe' } else { 'chrome' }
$executables = @(Get-ChildItem -LiteralPath $browsers -Recurse -File | Where-Object {
    $_.Name -ceq $exeName -and $_.FullName -match 'chromium-[0-9]+'
})
if ($executables.Count -ne 1) { throw 'Expected one full Chromium executable.' }
$base = 'https://raw.githubusercontent.com/rastikerdar/vazirmatn/v33.003'
$regular = Join-Path $fonts 'Regular.woff2'
$bold = Join-Path $fonts 'Bold.woff2'
$license = Join-Path $fonts 'OFL.txt'
Invoke-WebRequest -Uri "$base/fonts/webfonts/Vazirmatn-Regular.woff2" -OutFile $regular
Invoke-WebRequest -Uri "$base/fonts/webfonts/Vazirmatn-Bold.woff2" -OutFile $bold
Invoke-WebRequest -Uri "$base/OFL.txt" -OutFile $license
foreach ($font in @($regular,$bold)) {
    $bytes = [IO.File]::ReadAllBytes($font)
    if ($bytes.Length -lt 48 -or [Text.Encoding]::ASCII.GetString($bytes,0,4) -cne 'wOF2') { throw 'Invalid WOFF2 download.' }
}
if ((Get-Content -LiteralPath $license -Raw) -notmatch 'SIL OPEN FONT LICENSE') { throw 'Font license missing.' }
function Asset([string]$Path) {
    return @{path=[IO.Path]::GetRelativePath($resources,$Path).Replace('\','/');sha256=(Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()}
}
$manifest = @{
    version=1
    runtime=$rid
    browser=(Asset $executables[0].FullName)
    regular=(Asset $regular)
    bold=(Asset $bold)
    fontLicense=(Asset $license)
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $resources 'pdf-bundle.json') -Encoding utf8NoBOM
Write-Host "Offline PDF backend published: $out"
Write-Host 'Keep the entire directory (including hidden .playwright and browser files). Enable ReportExport:Pdf:Enabled at deployment.'
