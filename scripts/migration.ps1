#requires -Version 7.6
<#
.SYNOPSIS
  Adds a schema migration after a change to the model. Never edit a migration that has been released.
#>
param([Parameter(Mandatory)][ValidatePattern('^[A-Z][A-Za-z0-9]+$')][string]$Name)
Set-Location (Split-Path $PSScriptRoot)
dotnet tool restore
dotnet restore tests/SchemaTool
if ($LASTEXITCODE) { exit 1 }
dotnet ef migrations add $Name --project src/ToolsInventory.Infrastructure --startup-project tests/SchemaTool --output-dir Persistence/Migrations
exit $LASTEXITCODE
