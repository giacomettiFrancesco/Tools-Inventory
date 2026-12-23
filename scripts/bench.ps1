#requires -Version 7.6
<#
.SYNOPSIS
  Measures the requirements NFR-01 to NFR-03 and the duration of the import. The trials run one at a time: in parallel they would disturb each other.
.PARAMETER Save
  Writes the results to docs/benchmark. Without it, they go to artifacts/benchmark.
#>
param([switch]$Save)
$root = Split-Path $PSScriptRoot
Set-Location $root
$env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet build tests/Benchmarks -c Release -v q
if ($LASTEXITCODE) { exit 1 }
$folder = $Save ? 'docs/benchmark' : 'artifacts/benchmark'
$failed = foreach ($trial in 'list', 'export', 'document', 'import') {
  dotnet tests/Benchmarks/bin/Release/net10.0/ToolsInventory.Benchmarks.dll $trial $folder | Out-Host
  if ($LASTEXITCODE) { $trial }
}
if ($failed) { "Over the limit: $($failed -join ', ')"; exit 1 }
exit 0
