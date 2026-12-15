param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root ".verify\golden"
$project = Join-Path $root "tools\SpineRender\SpineRender.csproj"
$model = Join-Path $root "samples\assets\sample\sample.json"
$expected = "7E5F473790476FF30E585F7FA7DF49B3564F91614929AB392A6742F49FBF994C"

if (Test-Path $out) { Remove-Item -LiteralPath $out -Recurse -Force }

& dotnet run --project $project -c $Configuration -- $model --frames 1 --out $out
if ($LASTEXITCODE -ne 0) { throw "SpineRender failed with exit code $LASTEXITCODE" }

$png = Join-Path $out "sample_000.png"
if (-not (Test-Path $png)) { throw "SpineRender did not produce $png" }
$actual = (Get-FileHash -LiteralPath $png -Algorithm SHA256).Hash
if ($actual -ne $expected) {
    throw "Golden image mismatch: expected $expected, got $actual"
}

Write-Host "Golden image OK: $actual"
