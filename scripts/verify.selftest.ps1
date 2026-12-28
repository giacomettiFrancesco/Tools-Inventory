#requires -Version 7.6
<#
.SYNOPSIS
  Shows that each custom check of verify.ps1 reports bad data and accepts good data. Called by verify.ps1 -SelfTest.
#>
$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot/checks.psm1", "$PSScriptRoot/release.psm1" -Force
$root = Split-Path $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) "ti-verify-$([guid]::NewGuid().ToString('N'))"
$script:failures = 0

function Expect($name, [string]$pattern, [object[]]$problems) {
  $ok = $pattern ? [bool]($problems -match $pattern) : ($problems.Count -eq 0)
  if ($ok) { "PASS  $name" } else { "FAIL  $name -> $($problems -join ' | ')"; $script:failures++ }
}
function Put($path, $text) { New-Item -ItemType Directory -Force (Split-Path "$work/$path") | Out-Null; Set-Content "$work/$path" $text }

$allowed = Get-Content "$PSScriptRoot/allowed-components.json" -Raw | ConvertFrom-Json
function Check($id, $version, $license, [string[]]$shipped = @($id)) {
  @(Test-Components @([pscustomobject]@{ Id = $id; Version = $version; License = $license }) $shipped $allowed)
}

try {
  Expect 'an allowed package passes' '' (Check 'MailKit' '4.18.2' 'MIT')
  Expect 'a package outside the list fails' 'not in allowed-components' (Check 'QuestPDF' '2026.1.0' 'MIT')
  Expect 'a 0.x version fails' '0\.x version' (Check 'MailKit' '0.9.0' 'MIT')
  Expect 'a preliminary version fails' 'preliminary' (Check 'MailKit' '4.19.0-beta.1' 'MIT')
  Expect 'another major line fails' 'outside the allowed line' (Check 'Microsoft.Data.SqlClient' '7.0.1' 'MIT')
  Expect 'a longer number is not the same line' 'outside the allowed line' (Check 'MailKit' '40.1.0' 'MIT')
  Expect 'an STS System package fails' 'outside the allowed line' (Check 'System.Text.Json' '11.0.0' 'MIT')
  Expect 'a forbidden licence fails' 'licence outside' (Check 'MailKit' '4.18.2' 'AGPL-3.0-only')
  Expect 'a missing licence fails' 'licence outside' (Check 'MailKit' '4.18.2' '')
  Expect 'a licence that adds a forbidden one fails' 'licence outside' (Check 'MailKit' '4.18.2' 'MIT AND AGPL-3.0-only')
  Expect 'a mixed licence expression fails' 'licence outside' (Check 'MailKit' '4.18.2' '(MIT OR GPL-3.0-only) AND AGPL-3.0-only')
  Expect 'a choice with an allowed licence passes' '' (Check 'MailKit' '4.18.2' '(GPL-2.0-only OR MIT)')
  Expect 'a test package in the product fails' 'only in tests' (Check 'xunit.v3' '4.0.4' 'Apache-2.0')
  Expect 'a test package in tests passes' '' (Check 'xunit.v3' '4.0.4' 'Apache-2.0' @('none'))
  Expect 'an excluded package in the output fails' 'must be excluded' (Check 'Microsoft.Identity.Client.NativeInterop' '0.20.6' '')
  Expect 'an excluded package out of the output passes' '' (Check 'Microsoft.Identity.Client.NativeInterop' '0.20.6' '' @('none'))

  Put 'good/ToolsInventory.Web.dll' 'x'
  Expect 'a clean package passes' '' @(Test-PackageContent "$work/good")
  Put 'bad/ToolsInventory.Web.dll' 'x'; Put 'bad/ToolsInventory.DevAuth.dll' 'x'
  Expect 'the development host in the package fails' 'DevAuth' @(Test-PackageContent "$work/bad")
  New-Item -ItemType Directory "$work/empty" | Out-Null
  Expect 'an empty package fails' 'does not contain' @(Test-PackageContent "$work/empty")

  Put 'clean/a.dll' '/_/src/A.cs'; Put 'dirty/a.dll' 'C:\Somebody\repo\src\A.cs'
  Expect 'a release without folders of this computer passes' '' @(Test-LocalPaths "$work/clean" 'C:\Somebody')
  Expect 'a folder of this computer in the release fails' 'Somebody' @(Test-LocalPaths "$work/dirty" 'C:\Somebody')
  Put 'a.deps.json' '{ "libraries": { "ToolsInventory.Web/1.0.0": { "type": "project" }, "MailKit/4.18.2": { "type": "package" }, "runtimepack.Some.Runtime/10.0.1": { "type": "runtimepack" } } }'
  $shipped = Get-ShippedComponents "$work/a.deps.json"
  Expect 'what is shipped is read from the program' '^MailKit 4.18.2, Some.Runtime 10.0.1$' @(($shipped | ForEach-Object { "$($_.Id) $($_.Version)" }) -join ', ')
  Put 'sbom.json' '{ "metadata": { "component": { "bom-ref": "all" } }, "components": [ { "name": "MailKit", "version": "4.18.2", "bom-ref": "m" }, { "name": "xunit.v3", "version": "4.0.4", "bom-ref": "x" } ], "dependencies": [ { "ref": "all", "dependsOn": [ "m", "x" ] }, { "ref": "x" } ] }'
  Limit-Sbom "$work/sbom.json" $shipped
  Expect 'the SBOM of the release has only what is shipped' '^MailKit$' @(@(Get-SbomPackages "$work/sbom.json").Id -join ',')

  $log = "# Changelog`n`n## 1.2.0`n`n- New`n`n## 1.1.0`n`n- Old`n"
  function Notes($version, $tag, $text = $log) { try { Get-ReleaseNotes $version $tag $text '{tag}: {changes}' } catch { "refused: $($_.Exception.Message)" } }
  Expect 'the notes of a release are its part of the changelog' '^v1\.2\.0: - New$' @(Notes '1.2.0' 'v1.2.0')
  Expect 'a tag of another version is refused' 'refused: The tag is v1\.1\.0' @(Notes '1.2.0' 'v1.1.0')
  Expect 'a version that is not in the changelog is refused' 'refused: The first version' @(Notes '1.3.0' 'v1.3.0')
  Expect 'a version without a word in the changelog is refused' 'refused: The changelog says nothing' @(Notes '1.2.0' 'v1.2.0' "## 1.2.0`n`n## 1.1.0`n- Old")

  Put 'brief.md' "| FR-001 | Elenco | 1 | Criterio |`n| FR-050 | Import | 5 | Criterio |"
  Put 'tests/A.cs' '[Trait("Req", "FR-050")]'
  $plan = [pscustomobject]@{ closedPhase = 1; security = [pscustomobject]@{}; verifiedByCustomer = @() }
  Expect 'a closed requirement without tests fails' 'FR-001 belongs to closed phase' @(Test-Traceability "$work/brief.md" "$work/tests" $plan)
  $plan.closedPhase = 0
  Expect 'open requirements need no test' '' @(Test-Traceability "$work/brief.md" "$work/tests" $plan)
  Put 'tests/B.cs' '[Trait("Req", "FR-999")]'
  Expect 'an unknown requirement fails' 'FR-999' @(Test-Traceability "$work/brief.md" "$work/tests" $plan)

  Put 'web/ok.css' 'a { color: var(--ti-ink); border-color: rgba(var(--ti-ink-rgb), 0.3); }'; Put 'web/variables.css' ':root { --ti-ink: #112233; }'
  Put 'web/ok.cshtml' '<a href="#dettagli">&#128;</a>'
  Expect 'variables are accepted' '' @(Test-DirectColors "$work/web")
  Put 'web/bad.css' 'a { color: #fff; }'
  Expect 'a direct hex colour fails' 'bad\.css:1' @(Test-DirectColors "$work/web")
  Put 'web/bad.css' 'a { color: rgb(1, 2, 3); }'
  Expect 'a direct rgb colour fails' 'bad\.css:1' @(Test-DirectColors "$work/web")

  $before = '{"processors":4,"measures":[{"name":"a","value":200,"unit":"ms"},{"name":"b","value":10,"unit":"ms"},{"name":"size","value":10,"unit":"KB"}]}' | ConvertFrom-Json
  $after = '{"processors":4,"measures":[{"name":"a","value":260,"unit":"ms"},{"name":"b","value":20,"unit":"ms"},{"name":"size","value":99,"unit":"KB"}]}' | ConvertFrom-Json
  Expect 'a slowdown of more than 25% fails' '^a: 200 -> 260 ms$' @(Test-Benchmark $before $after)
  Expect 'the same duration passes' '' @(Test-Benchmark $before $before)
  $after.measures[0].name = 'new'
  Expect 'a measure that was not there before is not compared' '' @(Test-Benchmark $before $after)
  $after.processors = 8
  Expect 'another machine is not compared' '' @(Test-Benchmark $before $after)

  Put 'cov.xml' '<coverage><packages><package name="D" line-rate="0.79" /></packages></coverage>'
  Expect 'low coverage fails' 'below 80' @(Test-Coverage "$work/cov.xml" 'D' 80)
  Expect 'enough coverage passes' '' @(Test-Coverage "$work/cov.xml" 'D' 79)
  Expect 'missing coverage fails' 'no data' @(Test-Coverage "$work/cov.xml" 'X' 80)

  $properties = (dotnet msbuild "$root/src/ToolsInventory.Web/ToolsInventory.Web.csproj" -getProperty:NuGetAudit -getProperty:NuGetAuditMode -getProperty:NuGetAuditLevel -getProperty:TreatWarningsAsErrors -getProperty:AnalysisModeSecurity | ConvertFrom-Json).Properties
  $strict = $properties.NuGetAudit -eq 'true' -and $properties.NuGetAuditMode -eq 'all' -and $properties.NuGetAuditLevel -eq 'low' -and
    $properties.TreatWarningsAsErrors -eq 'true' -and $properties.AnalysisModeSecurity -eq 'All'
  Expect 'audit, warnings and security rules are at their strictest' '' @($strict ? @() : 'a build setting has been weakened')
}
finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }

if ($script:failures) { "$($script:failures) self-test(s) failed."; exit 1 }
'All self-tests passed.'
exit 0
