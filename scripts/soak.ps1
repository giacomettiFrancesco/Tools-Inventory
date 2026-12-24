#requires -Version 7.6
<#
.SYNOPSIS
  Many people at work for a long time while things break, then the comparison between what they have been told and what is saved.
.DESCRIPTION
  Starts the real site in a process of its own, with a database of its own, and invented people who search, download, export,
  record calibrations with PDFs and void them. Some close the browser, lose the network in the middle of an upload or send a form
  twice. Meanwhile, at random: connections cut, database offline, read only, for one user, tables locked, site frozen or killed
  (only in the first third, so that later its memory can be judged), jobs killed, a mail server that breaks after taking a message.
  At the end every calibration confirmed to somebody must be there once, with the exact hash of its PDFs, and none that was refused.
  Nothing outside the database and the processes of the trial is touched. Not part of the CI: it lasts too long.
  In artifacts/soak/<time>: report.txt, measures.csv (memory, handles, threads, connections, files, times every 15 seconds),
  account.jsonl (what each person has been told). Exit code 0 only if the two accounts agree.
.PARAMETER Minutes
  Duration of the work. Five minutes find a mistake of integrity; to see whether something grows it takes at least 45.
.PARAMETER People
  How many people at the same time.
.PARAMETER Server
  Instance of SQL Server, with the Windows sign-in of whoever runs this, who must be able to create databases.
#>
param(
  [ValidateRange(1, 1440)][double]$Minutes = 5,
  [ValidateRange(1, 500)][int]$People = 30,
  [string]$Server
)
$root = Split-Path $PSScriptRoot
Set-Location $root
$env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
if ($Server) { $env:TI_TEST_SQL = "Server=$Server;Integrated Security=true;Encrypt=Mandatory;TrustServerCertificate=true" }
foreach ($project in 'src/ToolsInventory.Jobs', 'tests/Soak') {
  dotnet build $project -c Release -v q
  if ($LASTEXITCODE) { exit 1 }
}
$time = Get-Date -Format 'yyyyMMdd-HHmmss'
& "tests/Soak/bin/Release/net10.0/ToolsInventory.Soak$($IsWindows ? '.exe' : '')" run "$root/artifacts/soak/$time" `
  $Minutes.ToString([cultureinfo]::InvariantCulture) $People "TI_Test_Soak_$($time.Replace('-', '_'))"
exit $LASTEXITCODE
