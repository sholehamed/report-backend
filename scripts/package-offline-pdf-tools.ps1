# Run on a trusted build machine. Supply a vetted, redistributable Poppler
# payload for the target OS; never download or execute native tools here.
param(
    [Parameter(Mandatory=$true)][string]$ResourcesRoot,
    [Parameter(Mandatory=$true)][string]$PayloadSource
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not ($IsWindows -or $IsLinux) -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Supported targets: Windows x64, Linux x64.'
}
$source = [IO.Path]::GetFullPath($PayloadSource)
$root = [IO.Path]::GetFullPath($ResourcesRoot)
function RequireDirectory([string]$Path) {
    for ($d = [IO.DirectoryInfo]::new($Path); $null -ne $d; $d = $d.Parent) {
        if (-not $d.Exists -or ($d.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Directories must exist and must not be links.'
        }
    }
}
RequireDirectory $source
RequireDirectory $root
$target = Join-Path $root 'PdfTools'
$manifest = Join-Path $root 'pdf-tools-bundle.json'
if ((Test-Path -LiteralPath $target) -or (Test-Path -LiteralPath $manifest)) {
    throw 'Use an output without an existing PDF tools payload.'
}
function Within([string]$Path,[string]$Base) {
    $relative = [IO.Path]::GetRelativePath($Base,$Path)
    return ($relative -eq '.' -or (-not [IO.Path]::IsPathRooted($relative) -and
        $relative -ne '..' -and -not $relative.StartsWith('..'+[IO.Path]::DirectorySeparatorChar)))
}
if ((Within $root $source) -or (Within $source $root)) { throw 'Source and resources must be separate trees.' }
$pending = [Collections.Generic.Stack[string]]::new()
$pending.Push($source)
$files = [Collections.Generic.List[object]]::new()
$names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$entries = 0
$total = 0L
while ($pending.Count -gt 0) {
    foreach ($item in Get-ChildItem -LiteralPath ($pending.Pop()) -Force) {
        $entries++
        if ($entries -gt 4096 -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Linked or excessive payload entries.' }
        $relative = [IO.Path]::GetRelativePath($source,$item.FullName).Replace('\','/')
        foreach ($segment in $relative.Split('/')) {
            if ($segment -eq '' -or $segment -in @('.','..') -or $segment.Contains(':') -or
                $segment.EndsWith('.') -or $segment.EndsWith(' ') -or
                $segment.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0) { throw 'Invalid payload path.' }
        }
        if ($item.PSIsContainer) { $pending.Push($item.FullName); continue }
        if ($files.Count -ge 1024 -or -not $names.Add($relative) -or $item.Length -lt 1 -or
            $item.Length -gt 1000000000L -or $item.Length -gt (2000000000L-$total)) { throw 'Invalid payload inventory or size.' }
        $total += $item.Length
        $files.Add([pscustomobject]@{ Relative=$relative; Source=$item.FullName })
    }
}
$extension = if ($IsWindows) { '.exe' } else { '' }
foreach ($required in @("bin/pdfunite$extension","bin/pdfinfo$extension",'LICENSES.txt')) {
    if (-not ($files.Relative -ccontains $required)) { throw "Required payload file missing: $required" }
}
if ($IsLinux) {
    foreach ($name in @('pdfunite','pdfinfo')) {
        $mode = [IO.File]::GetUnixFileMode((Join-Path $source "bin/$name"))
        if (-not ($mode -band ([IO.UnixFileMode]::UserExecute -bor [IO.UnixFileMode]::GroupExecute -bor [IO.UnixFileMode]::OtherExecute))) {
            throw 'Native tools must be executable.'
        }
    }
}
New-Item -ItemType Directory -Path $target | Out-Null
$inventory = @(
    foreach ($file in $files | Sort-Object Relative) {
        $destination = Join-Path $target $file.Relative
        New-Item -ItemType Directory -Force -Path ([IO.Path]::GetDirectoryName($destination)) | Out-Null
        Copy-Item -LiteralPath $file.Source -Destination $destination
        if ($IsLinux) { [IO.File]::SetUnixFileMode($destination,[IO.File]::GetUnixFileMode($file.Source)) }
        @{ path="PdfTools/$($file.Relative)";sha256=(Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant() }
    }
)
$rid = if ($IsWindows) { 'win-x64' } else { 'linux-x64' }
$json = @{version=1;runtime=$rid;files=$inventory} | ConvertTo-Json -Depth 5
if ([Text.Encoding]::UTF8.GetByteCount($json) -gt 1048576) { throw 'Payload manifest is too large.' }
$json | Set-Content -LiteralPath $manifest -Encoding utf8NoBOM -NoNewline
Write-Host "Offline PDF tools payload packaged: $target"
