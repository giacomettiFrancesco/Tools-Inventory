#requires -Version 7.6
<#
.SYNOPSIS
  Starts the site locally with simulated sign-in, on the loopback address only.
.PARAMETER User
  Simulated user: lettore, operatore, gestore, amministratore, esterno, disabilitato.
.PARAMETER Demo
  Another database, filled the first time with an invented archive. Every role has its own address. See docs/DEMO.md.
.PARAMETER Fresh
  Deletes the database of the demonstration first, to start again after a rehearsal.
.PARAMETER DemoFiles
  Only writes that archive in a folder, in the format of the import, for a trial server.
#>
[CmdletBinding(DefaultParameterSetName = 'Site')]
param(
  [Parameter(ParameterSetName = 'Site')]
  [ValidateSet('lettore', 'operatore', 'gestore', 'amministratore', 'esterno', 'disabilitato')][string]$User = 'gestore',
  [Parameter(ParameterSetName = 'Site')][Parameter(ParameterSetName = 'Demo')][ValidateRange(1024, 65535)][int]$Port = 5080,
  [Parameter(ParameterSetName = 'Site')][Parameter(ParameterSetName = 'Demo')][string]$Server = '.\TIDEV1',
  [Parameter(ParameterSetName = 'Demo', Mandatory)][switch]$Demo,
  [Parameter(ParameterSetName = 'Demo')][switch]$Fresh,
  [Parameter(ParameterSetName = 'Files', Mandatory)][string]$DemoFiles
)
$root = Split-Path $PSScriptRoot
$env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$project = "$root/src/ToolsInventory.DevAuth"
if ($DemoFiles) {
  dotnet run --project $project -- demo-files $PSCmdlet.GetUnresolvedProviderPathFromPSPath($DemoFiles)
  exit $LASTEXITCODE
}

if ($Demo) {
  'gestore', 'operatore', 'lettore', 'amministratore' | ForEach-Object { "http://$_.localhost:$Port" }
}

$database = $Demo ? 'ToolsInventory_Demo' : 'ToolsInventory_Dev'
dotnet run --project $project -- --environment Development --urls "http://127.0.0.1:$Port" `
  --contentRoot "$root/src/ToolsInventory.Web" --DevUser $User --Demo $Demo.ToString() --Fresh $Fresh.ToString() `
  --ConnectionStrings:Inventory "Server=$Server;Database=$database;Integrated Security=true;Encrypt=Mandatory;TrustServerCertificate=true"
exit $LASTEXITCODE
