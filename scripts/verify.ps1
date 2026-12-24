#requires -Version 7.6
<#
.SYNOPSIS
  Runs locally the same checks as CI (brief 13.7). Exit code 0 only when every check passed.
.DESCRIPTION
  Restore, build and publish run in sequence; the independent checks then run in parallel.
  SQL Server: TI_TEST_SQL, or the local instance TIDEV1. The IIS trial needs Windows, IIS and an elevated shell;
  elsewhere it is reported as SKIP, never as passed.
.PARAMETER SelfTest
  Proves that every custom check can fail, using invented bad data. Builds nothing.
#>
[CmdletBinding()]
param([switch]$SelfTest)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:TESTINGPLATFORM_TELEMETRY_OPTOUT = '1'
$root = Split-Path $PSScriptRoot
Set-Location $root
Import-Module "$PSScriptRoot/checks.psm1" -Force

if ($SelfTest) { & "$PSScriptRoot/verify.selftest.ps1"; exit $LASTEXITCODE }

$results = [Collections.Generic.List[object]]::new()
function Add-Result($name, $status, $seconds, $output) {
  $results.Add([pscustomobject]@{ Check = $name; Result = $status; Seconds = [math]::Round($seconds, 1) })
  "{0,-5} {1} ({2:n1}s)" -f $status, $name, $seconds
  # A test that could not run here has proved nothing: it is named, never lost among those that passed.
  $output | Out-String -Stream -Width 400 | Where-Object { $_ -match '^skipped (.+?) \(\d' } | ForEach-Object { "      skipped: $($Matches[1])" }
  if ($status -ne 'PASS' -and $output) {
    $lines = ($output | Out-String -Width 400).Trim() -split "`r?`n"
    # Failed tests first: their names would drown among the messages of the application.
    $failed = for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -match '^failed ') { $lines[$i..[math]::Min($i + 8, $lines.Count - 1)] } }
    ($failed ? @($failed | Select-Object -First 80) : @($lines | Select-Object -Last 60)) | ForEach-Object { "      $_" }
  }
}
function Invoke-Step($name, [scriptblock]$action) {
  $watch = [Diagnostics.Stopwatch]::StartNew()
  $output = & $action 2>&1
  $ok = $LASTEXITCODE -eq 0
  Add-Result $name ($ok ? 'PASS' : 'FAIL') $watch.Elapsed.TotalSeconds $output | Out-Host
  if (-not $ok) { Write-Host "Stopped: the other checks need this step."; exit 1 }
}

Remove-Item artifacts/publish, artifacts/coverage, artifacts/sbom -Recurse -Force -ErrorAction SilentlyContinue
Invoke-Step 'restore: lock files, vulnerability audit' { dotnet restore ToolsInventory.slnx --locked-mode; if (-not $LASTEXITCODE) { dotnet tool restore } }
Invoke-Step 'build: warnings are errors, security analysers' { dotnet build ToolsInventory.slnx --no-restore }
Invoke-Step 'publish' {
  dotnet publish src/ToolsInventory.Web -c Release --no-restore -o artifacts/publish/web
  if (-not $LASTEXITCODE) { dotnet publish src/ToolsInventory.Jobs -c Release --no-restore -o artifacts/publish/jobs }
}

$canTryIis = $IsWindows -and (Test-Path "$env:windir/system32/inetsrv/appcmd.exe") -and
  ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$env:TI_PACKAGE = ''
if ($canTryIis) {
  Invoke-Step 'package for the Setup tests' { & scripts/package.ps1 -PayloadOnly }
  $env:TI_PACKAGE = Join-Path $root 'artifacts/payload.zip'
}

$checks = [ordered]@{
  # The third part of the tool, the analysers, would only repeat the build, where every warning is already an error, in half of its time.
  'format' = {
    dotnet format whitespace ToolsInventory.slnx --verify-no-changes --no-restore
    if (-not $LASTEXITCODE) { dotnet format style ToolsInventory.slnx --verify-no-changes --no-restore }
  }
  'tests: unit, domain coverage' = {
    & "tests/Unit/bin/Debug/net10.0/ToolsInventory.Tests.Unit$exe" --progress off --no-ansi --results-directory artifacts/coverage --coverlet --coverlet-output-format cobertura
    if (-not $LASTEXITCODE) {
      $report = Get-ChildItem artifacts/coverage -Recurse -Filter *cobertura*.xml | Select-Object -First 1
      Get-Problems { if ($report) { Test-Coverage $report.FullName 'ToolsInventory.Domain' 80 } else { 'No coverage report was produced.' } }
    }
  }
  'tests: integration' = { & "tests/Integration/bin/Debug/net10.0/ToolsInventory.Tests.Integration$exe" --progress off --no-ansi }
  'tests: security' = { & "tests/Security/bin/Debug/net10.0/ToolsInventory.Tests.Security$exe" --progress off --no-ansi }
  'tests: browser' = { & "tests/E2E/bin/Debug/net10.0/ToolsInventory.Tests.E2E$exe" --progress off --no-ansi }
  'secrets: gitleaks on the history' = { gitleaks git --redact --no-banner --log-level warn . }
  'hooks' = { & scripts/test-hooks.ps1 }
  'licences and versions' = {
    $log = dotnet dotnet-CycloneDX ToolsInventory.slnx -o artifacts/sbom -fn sbom.json -F Json -dpr
    if ($LASTEXITCODE) { $log } else {
      Get-Problems {
        $packages = @(Get-SbomPackages artifacts/sbom/sbom.json)
        if ($packages.Count -lt 20) { "The SBOM lists only $($packages.Count) packages: it is not reliable." }
        Test-Components $packages (Get-ShippedIds src) (Get-Content scripts/allowed-components.json -Raw | ConvertFrom-Json)
      }
    }
  }
  'package content' = { Get-Problems { Test-PackageContent artifacts/publish/web; Test-PackageContent artifacts/publish/jobs ToolsInventory.Jobs.dll } }
  'traceability' = { Get-Problems { Test-Traceability docs/BRIEF.md tests (Get-Content scripts/traceability.json -Raw | ConvertFrom-Json) } }
  'direct colours' = { Get-Problems { Test-DirectColors src/ToolsInventory.Web } }
}
if ($IsWindows) {
  $checks['tests: setup'] = { & tests/Setup/bin/Debug/net10.0-windows/ToolsInventory.Tests.Setup.exe --progress off --no-ansi }
}

# On a small machine, like those of GitHub, the browser goes last and alone: next to the other suites it would wait for minutes for
# what takes seconds, and a slow machine would look like a fault.
$last = [Environment]::ProcessorCount -lt 8 ? @('tests: browser') : @()
$all = $checks.GetEnumerator() | ForEach-Object { [pscustomobject]@{ Name = $_.Key; Text = $_.Value.ToString() } }
foreach ($group in @($all | Where-Object Name -NotIn $last), @($all | Where-Object Name -In $last)) {
  $group | ForEach-Object -ThrottleLimit 6 -Parallel {
    $ErrorActionPreference = 'Stop'
    Set-Location $using:root
    Import-Module "$using:root/scripts/checks.psm1"
    $exe = $IsWindows ? '.exe' : ''
    # Turns a list of problems into the exit code the caller looks at.
    function Get-Problems([scriptblock]$check) { $found = @(& $check); $found; $global:LASTEXITCODE = $found.Count ? 1 : 0 }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $global:LASTEXITCODE = 0
    try { $output = . ([scriptblock]::Create($_.Text)) 2>&1; $ok = $LASTEXITCODE -eq 0 }
    catch { $output = $_.ToString(); $ok = $false }
    [pscustomobject]@{ Name = $_.Name; Ok = $ok; Seconds = $watch.Elapsed.TotalSeconds; Output = $output }
  } | ForEach-Object { Add-Result $_.Name ($_.Ok ? 'PASS' : 'FAIL') $_.Seconds $_.Output }
}

if (-not $canTryIis) { Add-Result 'installation on IIS' 'SKIP' 0 'Needs Windows with IIS and an elevated shell.' }

$failed = @($results | Where-Object Result -EQ 'FAIL')
''
if ($failed) { "FAILED: $($failed.Check -join '; ')"; exit 1 }
$skipped = @($results | Where-Object Result -EQ 'SKIP')
"All $($results.Count - $skipped.Count) checks passed.$($skipped ? " Skipped: $($skipped.Check -join '; ')." : '')"
exit 0
