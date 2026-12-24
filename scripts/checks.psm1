#requires -Version 7.6
<#
  Pure checks used by verify.ps1. Each one returns the list of problems it finds: an empty list means it passed.
  They take data as parameters, so verify.ps1 -SelfTest can prove that each of them is able to fail.
#>
Set-StrictMode -Version 3.0

function Find-ComponentRule([string]$Id, [object[]]$Rules) {
  foreach ($rule in $Rules) { if ($Id -like $rule.id) { return $rule } }
}

function Test-Components {
  <#
    .PARAMETER Packages  Objects with Id, Version, License (SPDX or empty).
    .PARAMETER ShippedIds  Packages whose files reach the output of a project in src.
  #>
  param([object[]]$Packages, [string[]]$ShippedIds, [object]$Allowed)

  $excluded = @($Allowed.excludedFromOutput.id)
  $product = @($Allowed.product); $test = @($Allowed.testOnly); $fallback = @($Allowed.productFallback)
  foreach ($package in $Packages) {
    $name = "$($package.Id) $($package.Version)"
    $shipped = $ShippedIds -contains $package.Id
    if ($excluded -contains $package.Id) {
      if ($shipped) { "$name must be excluded from the output (set UsesSqlClient in the project)." }
      continue
    }

    if ($package.Version -match '-') { "$name is a preliminary version." }
    if ($package.Version -match '^0\.') { "$name is a 0.x version." }

    $rule = Find-ComponentRule $package.Id $product
    $testRule = if ($rule) { $null } else { Find-ComponentRule $package.Id $test }
    if (-not $rule) { $rule = $testRule }
    if (-not $rule) { $rule = Find-ComponentRule $package.Id $fallback }
    if (-not $rule) { "$name is not in allowed-components.json." }
    elseif (-not "$($package.Version).".StartsWith("$($rule.line).")) { "$name is outside the allowed line $($rule.line)." }
    if ($testRule -and $shipped) { "$name is allowed only in tests, but it reaches the product." }

    $exception = @($Allowed.licenseExceptions | Where-Object id -EQ $package.Id)
    # In a choice (A OR B) one allowed licence is enough. Anything that cannot be read is a problem.
    # Mixed expressions are refused too: they need a person, not a parser.
    $mixed = $package.License -match '\sAND\s' -and $package.License -match '\sOR\s'
    $choices = "$($package.License)".Trim('(', ')') -split '\s+OR\s+'
    if (-not $exception -and ($mixed -or -not ($choices | Where-Object { $Allowed.licenses -ccontains $_ }))) {
      "$name has a licence outside the list: '$($package.License)'."
    }
  }
}

function Get-SbomPackages([string]$Path) {
  foreach ($component in (Get-Content $Path -Raw | ConvertFrom-Json -AsHashtable).components) {
    $licenses = foreach ($entry in @($component['licenses'])) {
      if ($entry -and $entry['expression']) { $entry['expression'] } elseif ($entry -and $entry['license']) { $entry['license']['id'] }
    }
    [pscustomobject]@{ Id = $component.name; Version = $component.version; License = (@($licenses) -join ' AND ') }
  }
}

function Get-ShippedIds([string]$SourceDirectory) {
  $ids = foreach ($file in Get-ChildItem $SourceDirectory -Recurse -Filter project.assets.json) {
    $assets = Get-Content $file -Raw | ConvertFrom-Json -AsHashtable
    foreach ($target in $assets.targets.Values) {
      foreach ($key in $target.Keys) {
        $library = $target[$key]
        if ($library.type -ne 'package') { continue }
        $files = foreach ($kind in 'runtime', 'native', 'runtimeTargets', 'resource') { if ($library[$kind]) { $library[$kind].Keys } }
        if (@($files | Where-Object { $_ -notlike '*/_._' }).Count) { $key.Split('/')[0] }
      }
    }
  }
  @($ids | Sort-Object -Unique)
}

function Test-PackageContent([string]$Directory, [string]$Program = 'ToolsInventory.Web.dll') {
  $forbidden = 'ToolsInventory.DevAuth*', 'ToolsInventory.Test*', 'msalruntime*', 'Microsoft.Identity.Client.NativeInterop*',
    'Microsoft.Identity.Client.Broker*', 'xunit*', '*.pfx', 'appsettings.Development.json', 'host.json', 'connection.json'
  $files = @(Get-ChildItem $Directory -Recurse -File)
  if (-not ($files | Where-Object Name -EQ $Program)) { "$Directory does not contain the application." }
  foreach ($file in $files) {
    foreach ($pattern in $forbidden) { if ($file.Name -like $pattern) { "$($file.Name) must not be in the package." } }
  }
}

function Test-Traceability([string]$BriefPath, [string]$TestsDirectory, [object]$Plan) {
  $phases = @{}
  foreach ($line in Get-Content $BriefPath) {
    if ($line -match '^\|\s*(FR-\d{3})\s*\|[^|]*\|\s*(\d)\s*\|') { $phases[$Matches[1]] = [int]$Matches[2] }
    # Non-functional requirements concern every phase: they can be declared, and are never missing from a phase.
    elseif ($line -match '^\|\s*(NFR-\d{2})\s*\|') { $phases[$Matches[1]] = [int]::MaxValue }
  }
  if ($phases.Count -lt 1) { "No requirement found in $BriefPath." }
  foreach ($phase in $Plan.security.PSObject.Properties) { foreach ($id in $phase.Value) { $phases[$id] = [int]$phase.Name } }

  $covered = Get-ChildItem $TestsDirectory -Recurse -Filter *.cs | Where-Object FullName -NotMatch '[\\/](obj|bin)[\\/]' |
    Select-String -Pattern 'Trait\("Req",\s*"([^"]+)"\)' -AllMatches | ForEach-Object { $_.Matches } | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
  foreach ($id in $covered) { if (-not $phases.ContainsKey($id)) { "A test declares $id, which the brief does not define." } }
  foreach ($id in $phases.Keys | Sort-Object) {
    if ($phases[$id] -le $Plan.closedPhase -and $covered -notcontains $id -and $Plan.verifiedByCustomer -notcontains $id) {
      "$id belongs to closed phase $($phases[$id]) and has no test."
    }
  }
}

function Test-DirectColors([string]$WebDirectory) {
  $pattern = '(?i)(?<!href=")(?<![\w&])#(?:[0-9a-f]{3,4}|[0-9a-f]{6}|[0-9a-f]{8})\b|\b(?:rgb|hsl)a?\((?!var\()'
  Get-ChildItem $WebDirectory -Recurse -File -Include *.css, *.cshtml, *.js |
    Where-Object { $_.FullName -notmatch '[\\/](obj|bin|lib)[\\/]' -and $_.Name -ne 'variables.css' } |
    Select-String -Pattern $pattern | ForEach-Object { "$($_.Filename):$($_.LineNumber) sets a colour directly: use a variable." }
}

function Test-Coverage([string]$ReportPath, [string]$Assembly, [double]$Minimum) {
  [xml]$report = Get-Content $ReportPath -Raw
  $package = $report.SelectSingleNode("//package[@name='$Assembly']")
  if (-not $package) { return "The coverage report has no data for $Assembly." }
  $rate = [double]::Parse($package.GetAttribute('line-rate'), [cultureinfo]::InvariantCulture) * 100
  if ($rate -lt $Minimum) { "Coverage of $Assembly is $([math]::Round($rate, 1))%, below $Minimum%." }
}

# NFR-05: durations more than 25% above the recorded ones. Only on a machine like the one of the recording, and only for
# differences that a person could notice: a few milliseconds change from one run to the next.
function Test-Benchmark($Recorded, $Measured) {
  if ($Recorded.processors -ne $Measured.processors) { return }
  foreach ($measure in $Measured.measures | Where-Object unit -In 'ms', 's') {
    $before = $Recorded.measures | Where-Object name -EQ $measure.name | ForEach-Object value # None for a new measure.
    $noise = $measure.unit -eq 's' ? 1 : 50
    if ($null -ne $before -and $measure.value -gt $before * 1.25 -and $measure.value - $before -gt $noise) {
      "$($measure.name): $before -> $($measure.value) $($measure.unit)"
    }
  }
}
Export-ModuleMember -Function Test-*, Get-SbomPackages, Get-ShippedIds
