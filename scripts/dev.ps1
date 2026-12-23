#requires -Version 7.6
<#
.SYNOPSIS
  Starts the site locally with simulated sign-in, on the loopback address only.
.PARAMETER User
  Simulated user: lettore, operatore, gestore, amministratore, esterno, disabilitato.
#>
param(
  [ValidateSet('lettore', 'operatore', 'gestore', 'amministratore', 'esterno', 'disabilitato')][string]$User = 'gestore',
  [ValidateRange(1024, 65535)][int]$Port = 5080,
  [string]$Server = '.\TIDEV1'
)
$root = Split-Path $PSScriptRoot
$env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet run --project "$root/src/ToolsInventory.DevAuth" -- --environment Development --urls "http://127.0.0.1:$Port" `
  --contentRoot "$root/src/ToolsInventory.Web" --DevUser $User `
  --ConnectionStrings:Inventory "Server=$Server;Database=ToolsInventory_Dev;Integrated Security=true;Encrypt=Mandatory;TrustServerCertificate=true"
exit $LASTEXITCODE
