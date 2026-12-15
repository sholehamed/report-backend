# Package a trusted, already provisioned OTS distribution on a matching build host.
# This script never downloads executables and does not run during app startup.
param(
    [Parameter(Mandatory=$true)][string]$Source,
    [Parameter(Mandatory=$true)][string]$Output
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if (-not ($IsWindows -or $IsLinux) -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') { throw 'Supported targets: Windows x64, Linux x64.' }
$rid=if ($IsWindows) {'win-x64'} else {'linux-x64'}
$exe=if ($IsWindows) {'ots-sanitize.exe'} else {'ots-sanitize'}
$sourcePath=[IO.Path]::GetFullPath($Source)
$outputPath=[IO.Path]::GetFullPath($Output)
if (-not (Test-Path -LiteralPath $sourcePath -PathType Container)) { throw 'Trusted source directory is required.' }
$sourcePath=[IO.Path]::TrimEndingDirectorySeparator($sourcePath)
$outputPath=[IO.Path]::TrimEndingDirectorySeparator($outputPath)
$compare=if ($IsWindows) {[StringComparison]::OrdinalIgnoreCase} else {[StringComparison]::Ordinal}
if ($sourcePath.Equals($outputPath,$compare) -or $outputPath.StartsWith($sourcePath+[IO.Path]::DirectorySeparatorChar,$compare)) { throw 'Use an output directory outside source.' }
if ((Get-Item -LiteralPath $sourcePath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked source directory is not supported.' }
if (Test-Path -LiteralPath $outputPath) { throw 'Output must not exist.' }
$files=@(Get-ChildItem -LiteralPath $sourcePath -Force)
if ($files.Count -lt 2 -or $files.Count -gt 128 -or -not ($files.Name -ccontains $exe) -or -not ($files.Name -ccontains 'LICENSE.txt')) { throw 'Supply the OTS executable, redistribution notices as LICENSE.txt, and required colocated runtime files.' }
$names=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$total=0L
foreach ($file in $files) {
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $file.Name -cnotmatch '^[A-Za-z0-9_-][A-Za-z0-9_.-]{0,127}$' -or $file.Name.EndsWith('.') -or $file.Name -ieq 'ots-bundle.json' -or -not $names.Add($file.Name) -or $file.Length -lt 1 -or $file.Length -gt 128000000) { throw 'Invalid sanitizer source asset.' }
    $total+=$file.Length
    if ($total -gt 512000000) { throw 'Sanitizer bundle exceeds size budget.' }
}
$parent=Split-Path -Parent $outputPath
New-Item -ItemType Directory -Force -Path $parent | Out-Null
$stage=Join-Path $parent ('.ots-stage-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    $assets=@(foreach ($file in $files) {
        $target=Join-Path $stage $file.Name
        Copy-Item -LiteralPath $file.FullName -Destination $target
        @{name=$file.Name;sha256=(Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()}
    })
    if ($IsLinux) {
        & chmod 755 (Join-Path $stage $exe)
        if ($LASTEXITCODE -ne 0) { throw 'Could not set executable permissions.' }
    }
    @{version=1;runtime=$rid;executable=$exe;files=$assets} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $stage 'ots-bundle.json') -Encoding utf8NoBOM
    [IO.Directory]::Move($stage,$outputPath)
    Write-Host "Offline OTS bundle: $outputPath"
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
