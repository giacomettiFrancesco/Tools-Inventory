#requires -Version 7.6
# What scripts/package.ps1 needs to say what is inside the release, and to be sure that nothing of this computer is.

<#
.SYNOPSIS
  The packages whose files are really in the release, read from what the compiler has written next to each program.
#>
function Get-ShippedComponents([string[]]$DepsFiles) {
  $all = foreach ($file in $DepsFiles) {
    $deps = Get-Content $file -Raw | ConvertFrom-Json -AsHashtable
    foreach ($key in $deps.libraries.Keys) {
      $id, $version = $key.Split('/'); $kind = $deps.libraries[$key].type
      if ($kind -eq 'project') { continue }
      [pscustomobject]@{ Id = $id -replace '^runtimepack\.', ''; Version = $version; IsRuntime = $kind -eq 'runtimepack' }
    }
  }
  @($all | Sort-Object Id, Version -Unique)
}

<#
.SYNOPSIS
  Leaves in the SBOM only what is shipped: the tool lists the whole solution, tests included.
#>
function Limit-Sbom([string]$Path, [object[]]$Shipped) {
  $sbom = Get-Content $Path -Raw | ConvertFrom-Json -AsHashtable
  $names = @($Shipped | ForEach-Object { "$($_.Id)/$($_.Version)" })
  $sbom.components = @($sbom.components | Where-Object { $names -contains "$($_.name)/$($_.version)" })
  $refs = @($sbom.components | ForEach-Object { $_['bom-ref'] }) + $sbom.metadata.component['bom-ref']
  $sbom.dependencies = @($sbom.dependencies | Where-Object { $refs -contains $_.ref } | ForEach-Object {
      if ($_['dependsOn']) { $_['dependsOn'] = @($_['dependsOn'] | Where-Object { $refs -contains $_ }) }; $_ })
  $sbom | ConvertTo-Json -Depth 30 | Set-Content $Path -Encoding utf8NoBOM
}

<#
.SYNOPSIS
  Files that say in which folder of which computer they were made.
#>
function Test-LocalPaths([string]$Directory, [string[]]$Words) {
  foreach ($file in Get-ChildItem $Directory -Recurse -File) {
    $bytes = [IO.File]::ReadAllBytes($file.FullName)
    $texts = [Text.Encoding]::Latin1.GetString($bytes), [Text.Encoding]::Unicode.GetString($bytes)
    foreach ($word in $Words) {
      if ($texts | Where-Object { $_.Contains($word, [StringComparison]::OrdinalIgnoreCase) }) { "$($file.Name) contains '$word'."; break }
    }
  }
}

<#
.SYNOPSIS
  Writes the licences of everything that is in the release. Stops if one is not known.
#>
function Write-Notices([string]$Path, [object[]]$Shipped, [string]$Root) {
  $cache = (dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', ''
  $rows = [Collections.Generic.List[string]]::new(); $texts = [ordered]@{}
  function Add-Text([string]$name, [string]$text) {
    $clean = $text.Replace("`r`n", "`n").Trim()
    if ($texts.Contains($clean)) { $texts[$clean] += $name } else { $texts[$clean] = @($name) }
  }

  foreach ($component in $Shipped) {
    $folder = Join-Path $cache $component.Id.ToLowerInvariant() $component.Version.ToLowerInvariant()
    $about = ([xml](Get-Content (Get-ChildItem $folder -Filter *.nuspec | Select-Object -First 1) -Raw)).package.metadata
    $files = @(Get-ChildItem $folder -File | Where-Object Name -Match '^(licen[cs]e|third-?party-?notices?)(\.(txt|md))?$')
    $licence = "$($about.license.type)" -eq 'expression' ? $about.license.'#text' : ''
    if (-not $files -and $licence -notin 'MIT', 'Apache-2.0') { throw "The licence of $($component.Id) $($component.Version) is not known: '$licence'." }
    $owner = "$($about.copyright)".Trim() ? "$($about.copyright)".Trim() : "Copyright (c) $($about.authors)"
    $rows.Add("- $($component.Id) $($component.Version): $($licence ? $licence : 'see its text below'). $owner")
    foreach ($file in $files) { Add-Text "$($component.Id) $($component.Version), $($file.Name)" (Get-Content $file -Raw) }
  }

  $rows.Add('- Bootstrap 5.3.9 (CSS only): MIT.'); Add-Text 'Bootstrap 5.3.9' (Get-Content "$Root/src/ToolsInventory.Web/wwwroot/lib/bootstrap/LICENSE" -Raw)
  $rows.Add('- IBM Plex Sans and Source Sans 3 (fonts): OFL-1.1.')
  Add-Text 'IBM Plex Sans' (Get-Content "$Root/src/ToolsInventory.Infrastructure/Export/Fonts/IBMPlexSans-LICENSE.txt" -Raw)
  Add-Text 'Source Sans 3' (Get-Content "$Root/src/ToolsInventory.Infrastructure/Export/Fonts/SourceSans3-LICENSE.md" -Raw)
  Add-Text 'MIT, for the components above that have no text of their own. The copyright is that of each one' (Get-Content "$Root/deploy/licences/MIT.txt" -Raw)
  Add-Text 'Apache-2.0' (Get-Content "$Root/deploy/licences/Apache-2.0.txt" -Raw)
  Add-Text 'Microsoft .NET Library' (Get-Content "$Root/deploy/licences/Microsoft-NET-Library.txt" -Raw)

  $line = '=' * 100
  $all = @(Get-Content "$Root/deploy/licences/introduction.txt" -Raw) + ($rows -join "`n") + ($texts.Keys | ForEach-Object { "$line`n$($texts[$_] -join "`n")`n$line`n`n$_" })
  ($all -join "`n`n").Replace("`r`n", "`n") + "`n" | Set-Content $Path -Encoding utf8NoBOM -NoNewline
}

<#
.SYNOPSIS
  The notes of a version: its part of the changelog inside deploy/release-notes.md. Stops if tag, version and changelog do not agree.
#>
function Get-ReleaseNotes([string]$Version, [string]$Tag, [string]$Changelog, [string]$Template) {
  if ($Tag -cne "v$Version") { throw "The tag is $Tag and the version of the sources is $Version." }
  $parts = $Changelog.Replace("`r`n", "`n") -split '(?m)^## '
  if ($parts.Count -lt 2 -or $parts[1] -notmatch "^$([regex]::Escape($Version))\n") { throw "The first version in the changelog is not $Version." }
  $changes = $parts[1].Substring($Version.Length).Trim()
  if (-not $changes) { throw "The changelog says nothing of $Version." }
  $Template.Replace("`r`n", "`n").Replace('{changes}', $changes).Replace('{tag}', $Tag)
}

Export-ModuleMember -Function *-*
