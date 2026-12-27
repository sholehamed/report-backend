# PowerShell 7: compare the deployed RPT-42 host's Swagger to the seed inventory.
param([string]$BaseUrl='http://127.0.0.1:1006')
$ErrorActionPreference='Stop'
$manifest=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'report-api-manifest.json') -Raw | ConvertFrom-Json
$doc=Invoke-RestMethod -Uri ($BaseUrl.TrimEnd('/')+'/api/specification.json') -TimeoutSec 30
$expected=@($manifest | ForEach-Object { "$($_.method.ToLowerInvariant()) $($_.path)" })
$actual=@(foreach($path in $doc.paths.PSObject.Properties) {
    if($path.Name -notlike '/Report/*'){continue}
    foreach($verb in $path.Value.PSObject.Properties) {
        if($verb.Name -in @('get','post','put','delete','patch','head','options','trace')) {
            "$($verb.Name.ToLowerInvariant()) $($path.Name)"
        }
    }
})
$diff=@(Compare-Object -ReferenceObject $expected -DifferenceObject $actual -CaseSensitive)
if($diff.Count -gt 0) {
    $diff | Format-Table -AutoSize
    throw 'Swagger differs from seed manifest. <= expected only; => Swagger only. Do not apply; review versions.'
}
if($actual.Count -ne 176 -or ($actual | Sort-Object -Unique).Count -ne 176){throw 'Unexpected API inventory.'}
Write-Host "Verified 176 exact live Report method/path pairs. Review gateway configuration before applying SQL."
