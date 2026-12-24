#requires -Version 7.6
#requires -RunAsAdministrator
<#
.SYNOPSIS
  The server of the application is lost, the database is not. With the real release file: installs, imports a history with its PDFs,
  sends mail, then takes away everything that was on the server, as if the machine had never existed, and rebuilds it from the database.
.DESCRIPTION
  At the end every row and every PDF must be the same, the pages must show them, the mail must work without being configured again,
  and nobody must receive the same reminder twice.
  Needs scripts/package.ps1 first and the SQL Server instance of TI_TEST_SQL (or TIDEV1). The "new" server is this same machine, and
  the database is told that the lost one had another name. Uses local accounts and invented names, a mail server that keeps
  what it receives, and removes what it creates.
.PARAMETER Data
  Folder with a history to import (docs/FORMATO-IMPORT.md). The example of the repository if not given.
#>
param([string]$Data)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
if (-not $Data) { $Data = Join-Path $root 'samples/import' }
$setup = Join-Path $root 'artifacts/release/ToolsInventory.Setup.exe'
$name = "TI-Test-$([guid]::NewGuid().ToString('N').Substring(0, 12))"
$work = (New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) $name)).FullName
$sqlServer = $env:TI_TEST_SQL -match '(?i)(?:^|;)\s*(?:Server|Data Source)\s*=\s*([^;]+)' ? $Matches[1].Trim() : '.\TIDEV1'
$database = "TI_Test_$([guid]::NewGuid().ToString('N'))"
$appcmd = "$env:windir\System32\inetsrv\appcmd.exe"
$failures = 0

function Assert($text, [bool]$condition, $detail) {
  if ($condition) { "PASS  $text" } else { "FAIL  $text"; $detail | ForEach-Object { "      $_" }; $script:failures++ }
}
function Get-FreePort { $l = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0); $l.Start(); $p = $l.LocalEndpoint.Port; $l.Stop(); $p }
function Invoke-Sql($statement, $in = $database) {
  $c = [Data.SqlClient.SqlConnection]::new("Server=$sqlServer;Database=$in;Integrated Security=true;Pooling=false;TrustServerCertificate=true"); $c.Open()
  try {
    $q = $c.CreateCommand(); $q.CommandText = $statement; $q.CommandTimeout = 120
    $r = $q.ExecuteReader(); while ($r.Read()) { $r.FieldCount -eq 1 ? $r.GetValue(0) : , @(0..($r.FieldCount - 1) | ForEach-Object { $r.GetValue($_) }) }
  }
  finally { $c.Dispose() }
}
# One line for each table, and one for each PDF worked out again from its bytes.
function Get-Fingerprint {
  foreach ($table in Invoke-Sql "SELECT CONCAT(s.name, '.', t.name) FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE s.name IN ('app', 'audit') ORDER BY 1") {
    $count, $sum = (Invoke-Sql "SELECT COUNT_BIG(*), ISNULL(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0) FROM $table")
    "$table rows=$count sum=$sum"
  }
  Invoke-Sql "SELECT CONCAT('pdf ', CalibrationId, '/', Number, ' ', CONVERT(varchar(64), HASHBYTES('SHA2_256', Content), 2)) FROM app.CalibrationDocument ORDER BY CalibrationId, Number"
}
function Wait-Until([scriptblock]$condition, $seconds = 120) {
  $watch = [Diagnostics.Stopwatch]::StartNew()
  while (-not (& $condition)) { if ($watch.Elapsed.TotalSeconds -gt $seconds) { return $false }; Start-Sleep -Milliseconds 500 }
  $true
}
function Invoke-Task($command) { schtasks /Run /TN "\$name\$command" | Out-Null }
# As the browser of whoever runs this: Windows sign-in, and the token of the form that has been opened.
function Open-Page($path) { Invoke-WebRequest "$site$path" -Headers @{ Host = $hostName } -UseDefaultCredentials -SkipCertificateCheck -WebSession $session -SkipHttpErrorCheck }
function Send-Form($path, $page, $fields) {
  $fields['__RequestVerificationToken'] = [regex]::Match($page.Content, 'name="__RequestVerificationToken"[^>]*value="([^"]+)"').Groups[1].Value
  $fields['version'] = [Net.WebUtility]::HtmlDecode([regex]::Match($page.Content, 'name="version" value="([^"]*)"').Groups[1].Value)
  Invoke-WebRequest "$site$path" -Method Post -Body $fields -Headers @{ Host = $hostName } -MaximumRedirection 0 -ErrorAction SilentlyContinue -UseDefaultCredentials -SkipCertificateCheck -WebSession $session -SkipHttpErrorCheck
}
function Get-Recipients { $relay.Received | ForEach-Object { $_.Recipients } }
# The bytes of a certificate as the browser receives them, or nothing.
function Read-Pdf($path) {
  $answer = Open-Page $path; $bytes = $answer.RawContentStream.ToArray()
  if ($answer.StatusCode -eq 200 -and [Text.Encoding]::ASCII.GetString($bytes, 0, [Math]::Min(5, $bytes.Length)) -eq '%PDF-') { [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([byte[]]$bytes)) }
  else { Write-Host "      $path answered $($answer.StatusCode): $([regex]::Match($answer.Content, '(?s)<h1>.*?</h1>\s*<p>.*?</p>').Value)" }
}
function New-Certificate { New-SelfSignedCertificate -DnsName localhost -CertStoreLocation Cert:\LocalMachine\My -NotAfter (Get-Date).AddDays(60) }
# Not with Setup: a machine that breaks does not say goodbye. SQL Server is not told anything.
function Remove-Server {
  # First who is at work right now: the control of the site runs every minute, and would write its event after everything has gone.
  Get-ScheduledTask -TaskPath "\$name\" -ErrorAction Ignore | Stop-ScheduledTask
  Get-ScheduledTask -TaskPath "\$name\" -ErrorAction Ignore | Unregister-ScheduledTask -Confirm:$false
  Wait-Until { -not (Get-Process ToolsInventory.Jobs -ErrorAction Ignore | Where-Object { "$($_.Path)".StartsWith($work, 'OrdinalIgnoreCase') }) } 30 | Out-Null
  & $appcmd stop apppool "/apppool.name:$name" | Out-Null
  foreach ($process in (& $appcmd list wp "/apppool.name:$name" /text:WP.NAME)) { Stop-Process -Id $process -Force -ErrorAction Ignore }
  foreach ($kind in 'delete site', 'delete apppool') {
    foreach ($object in $name, "$name-http") { & $appcmd ($kind -split ' ') $object 2>&1 | Out-Null }
  }
  netsh http delete sslcert "ipport=127.0.0.1:$($answers.httpsPort)" | Out-Null
  netsh http delete sslcert "hostnameport=localhost:$($answers.httpsPort)" | Out-Null
  $folder = New-Object -ComObject Schedule.Service; $folder.Connect(); try { $folder.GetFolder('\').DeleteFolder($name, 0) } catch { }
  Remove-Item "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\$name" -Recurse -ErrorAction Ignore
  if ([Diagnostics.EventLog]::SourceExists($name)) { [Diagnostics.EventLog]::DeleteEventSource($name) }
  Wait-Until { try { Remove-Item "$work\program", "$work\data" -Recurse -Force -ErrorAction Stop; $true } catch { -not (Test-Path "$work\program") -and -not (Test-Path "$work\data") } } 30 | Out-Null
}

dotnet build "$root/tests/TestData" -c Release -o "$root/artifacts/testdata" -v q | Out-Null
if ($LASTEXITCODE) { 'FAIL  the mail server of the tests does not build'; exit 1 }
Add-Type -Path "$root/artifacts/testdata/ToolsInventory.TestData.dll"
$relay = [ToolsInventory.TestData.FakeRelay]::new()
$certificate = New-Certificate; $second = $null
$answers = [ordered]@{
  siteHost = 'localhost'; siteName = $name; bindAddress = '127.0.0.1'; httpsPort = Get-FreePort; httpPort = Get-FreePort
  certificateThumbprint = $certificate.Thumbprint; webAccount = 'ApplicationPoolIdentity'; jobsAccount = 'LocalService'
  administratorsGroup = 'S-1-5-32-544'; sqlServer = $sqlServer; database = $database
  installDirectory = "$work\program"; dataDirectory = "$work\data"; allowUntrustedSqlCertificate = $true; testEnvironment = $true
  allowUnencryptedMail = $true; allowedDnsSuffixes = @('localhost'); allowedMailPorts = @($relay.Port)
}
$file = "$work\answers.json"; $answers | ConvertTo-Json | Set-Content $file
# By address: "localhost" may mean ::1, where the site does not listen.
$site = "https://127.0.0.1:$($answers.httpsPort)"; $hostName = "localhost:$($answers.httpsPort)"
$service = [Security.Principal.SecurityIdentifier]::new('S-1-5-19').Translate([Security.Principal.NTAccount]).Value
$loginExisted = $true
try {
  $loginExisted = $null -ne (Invoke-Sql "SELECT name FROM sys.server_principals WHERE name = N'$service'" 'master')

  '--- The first server'
  $out = & $setup install --answers $file
  Assert 'the installation completes by itself and passes its verification' ($LASTEXITCODE -eq 0) $out
  Copy-Item "$Data\*" "$work\data\import" -Recurse
  # Without Active Directory nobody can be recognised, and the import rightly refuses to guess.
  $rows = Import-Csv "$Data\instruments.csv" -Delimiter ';'; $rows | ForEach-Object { $_.responsible_login = '' }
  $rows | Export-Csv "$work\data\import\instruments.csv" -Delimiter ';' -UseQuotes AsNeeded -Encoding utf8
  Invoke-Task 'import'
  $report = Wait-Until { Test-Path "$work\data\import-report\import-*.xlsx" } 300
  $documents = Invoke-Sql 'SELECT COUNT(*) FROM app.CalibrationDocument'
  Assert "the history is imported: $(Invoke-Sql 'SELECT COUNT(*) FROM app.Instrument') instruments, $(Invoke-Sql 'SELECT COUNT(*) FROM app.Calibration') calibrations, $documents documents" ($report -and [int]$documents -gt 0) (Get-Content "$work\data\logs\jobs-*.log" -Tail 10)
  # What the panel would do by looking for groups and people in Active Directory, that is not here.
  Invoke-Sql @"
INSERT INTO app.RoleMapping (Role, GroupSid, GroupName) VALUES (1, 'S-1-5-32-544', N'Prova'), (3, 'S-1-5-32-544', N'Prova');
DECLARE @person int = NEXT VALUE FOR app.Ids;
INSERT INTO app.Person (Id, ObjectGuid, Sid, DisplayName, AccountState, Mail) VALUES (@person, NEWID(), 'S-1-5-21-7-7-7-7', N'Persona di Prova', 1, 'persona@example.invalid');
UPDATE app.Assignment SET EndedAt = SYSUTCDATETIME() WHERE EndedAt IS NULL;
INSERT INTO app.Assignment (Id, InstrumentId, PersonId, PersonNameSnapshot, StartedAt, AssignedBy)
SELECT NEXT VALUE FOR app.Ids, Id, @person, N'Persona di Prova', SYSUTCDATETIME(), N'prova' FROM app.Instrument WHERE Condition <> 3; -- Not the retired ones.
"@
  $session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()

  '--- The mail'
  $page = Open-Page '/admin/posta'
  $answer = Send-Form '/admin/posta?handler=Save' $page @{ Server = 'localhost'; Port = $relay.Port; Encryption = 'None'; Sender = 'strumenti@example.invalid' }
  Assert 'the panel saves the mail server' ($answer.StatusCode -eq 302 -and (Invoke-Sql "SELECT COUNT(*) FROM app.Setting WHERE Value LIKE '%strumenti@example.invalid%'") -eq 1) (@($answer.StatusCode) + [regex]::Matches($answer.Content, '(?s)text-danger">.*?<|role="alert">.*?<').Value)
  $answer = Send-Form '/admin/posta?handler=Test' (Open-Page '/admin/posta') @{ recipient = 'it@example.invalid' }
  Assert 'the site sends the test message' ((Get-Recipients) -join ' ' -eq 'it@example.invalid') ([regex]::Match($answer.Content, '(?s)role="status">.*?<').Value)
  $rules = @{ MailOn = 'true'; ManagerAddresses = 'gestori@example.invalid'; DueSoonDays = '30'; ReminderDaysBefore = '30, 7, 0'; ReminderRepeatDays = '7'; MaximumDocumentMegabytes = '25' }
  Send-Form '/admin/regole' (Open-Page '/admin/regole') $rules | Out-Null
  $hour = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow, 'W. Europe Standard Time').Hour
  Invoke-Sql "DELETE FROM ops.JobRun WHERE Command = 'reminders'" # Setup has tried the jobs: for today they have been prepared.
  Invoke-Task 'run'
  $wanted = $hour -ge 7 ? 3 : 1 # The jobs write to people from seven in the morning.
  $arrived = Wait-Until { $relay.Received.Count -ge $wanted } 90
  $to = Get-Recipients | Group-Object | ForEach-Object { "$($_.Name) x$($_.Count)" }
  Assert "the jobs send reminders and weekly summary: $($to -join ', ')" ($arrived -and $relay.Received.Count -eq $wanted) (Get-Content "$work\data\logs\jobs-*.log" -Tail 10)
  Assert 'the whole queue has been delivered' ((Invoke-Sql 'SELECT COUNT(*) FROM ops.OutboxMail WHERE State = 0') -eq 0) (Invoke-Sql "SELECT CONCAT(Kind, ' ', State, ' ', LastError) FROM ops.OutboxMail")

  '--- The machine is lost'
  $path = Invoke-Sql "SELECT TOP (1) CONCAT('/tarature/', CalibrationId, '/documenti/', Number) FROM app.CalibrationDocument WHERE ContentType = 'application/pdf' ORDER BY Size DESC, CalibrationId, Number"
  $pdf = Read-Pdf $path
  Assert 'a certificate opens' ($null -ne $pdf) $path
  $before = @(Get-Fingerprint)
  Remove-Server
  Invoke-Sql "UPDATE ops.Installation SET ActiveHost = 'SERVER-PERSO'"
  Remove-Item "Cert:\LocalMachine\My\$($certificate.Thumbprint)" -DeleteKey
  $left = @(& $appcmd list site "/name:$name") + @(Get-ScheduledTask -TaskPath "\$name\" -ErrorAction Ignore) + @(Get-Item "$work\program", "$work\data" -ErrorAction Ignore)
  Assert 'nothing of the application is left on the server' ($left.Count -eq 0) $left

  '--- The new server'
  $second = New-Certificate
  $few = "$work\collega.json"
  # The first two are all that has to be known. Then the new certificate, and what only a trial has: an exception, and folders of its own.
  [ordered]@{ sqlServer = $sqlServer; database = $database; certificateThumbprint = $second.Thumbprint; allowUntrustedSqlCertificate = $true; installDirectory = "$work\program"; dataDirectory = "$work\data" } | ConvertTo-Json | Set-Content $few
  $watch = [Diagnostics.Stopwatch]::StartNew()
  $out = & $setup attach --answers $few
  Assert 'Setup finds the installation in the database and rebuilds the server by itself' ($LASTEXITCODE -eq 0) $out
  $waiting = Open-Page '/admin'
  Assert 'until it is activated it does not take the place of the other one' ($waiting.Content -match 'non è quello attivo|in attesa') $null
  $where = "$work\dove.json"; @{ dataDirectory = "$work\data" } | ConvertTo-Json | Set-Content $where
  $out = & $setup activate --answers $where
  Assert 'it asks for a confirmation, because the old one does not answer' ($LASTEXITCODE -ne 0 -and "$out" -match 'SERVER-PERSO' -and "$out" -match '--confirm') $out
  $out = & $setup activate --answers $where --confirm
  Assert "with the confirmation it is at work, after $([int]$watch.Elapsed.TotalSeconds) seconds in all" ($LASTEXITCODE -eq 0) $out
  $out = & $setup verify --answers $where
  Assert 'the verification passes' ($LASTEXITCODE -eq 0) $out

  '--- What was there before'
  $after = @(Get-Fingerprint)
  Assert "every table and every document is the same ($($before.Count) comparisons)" (-not (Compare-Object $before $after)) (Compare-Object $before $after | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" })
  $session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
  $list = Open-Page '/strumenti'; $code = Invoke-Sql 'SELECT TOP (1) Code FROM app.Instrument ORDER BY Code'
  Assert "the list shows the instruments, $code first" ($list.StatusCode -eq 200 -and $list.Content.Contains($code)) $list.StatusCode
  Assert 'the same certificate opens and is identical' ($null -ne $pdf -and (Read-Pdf $path) -eq $pdf) $path
  $count = $relay.Received.Count
  Invoke-Task 'run'
  $done = Wait-Until { ((Get-Content (Get-ChildItem "$work\data\logs\jobs-*.log")) -match 'run: Completed').Count -ge 2 } 90
  Assert 'the jobs work, and nobody receives the same reminder again' ($done -and $relay.Received.Count -eq $count) (Get-Content "$work\data\logs\jobs-*.log" -Tail 10)
  Send-Form '/admin/posta?handler=Test' (Open-Page '/admin/posta') @{ recipient = 'it@example.invalid' } | Out-Null
  Assert 'the mail works without being configured again' ($relay.Received.Count -eq $count + 1) $null
}
finally {
  # One failed clean-up must not prevent the others.
  $ErrorActionPreference = 'Continue'
  if (Test-Path "$work\data\setup\journal.json") { @{ dataDirectory = "$work\data" } | ConvertTo-Json | Set-Content "$work\fine.json"; & $setup uninstall --answers "$work\fine.json" | Out-Null }
  if ((& $appcmd list site "/name:$name") -or (Test-Path "$work\program")) { Remove-Server }
  Invoke-Sql "IF DB_ID('$database') IS NOT NULL BEGIN ALTER DATABASE [$database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$database]; END; IF SUSER_ID(N'IIS AppPool\$name') IS NOT NULL DROP LOGIN [IIS AppPool\$name];" 'master' | Out-Null
  if (-not $loginExisted) { Invoke-Sql "IF SUSER_ID(N'$service') IS NOT NULL DROP LOGIN [$service];" 'master' | Out-Null }
  foreach ($one in $certificate, $second) { if ($one) { Remove-Item "Cert:\LocalMachine\My\$($one.Thumbprint)" -DeleteKey -ErrorAction Ignore } }
  $relay.Stop()
  Remove-Item $work -Recurse -Force
}
if ($failures) { "$failures recovery check(s) failed."; exit 1 }
'All recovery checks passed.'
exit 0
