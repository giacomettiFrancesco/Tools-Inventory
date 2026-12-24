#requires -Version 7.6
#requires -RunAsAdministrator
<#
.SYNOPSIS
  Tries to get in without credentials, and with an account in no group, on the real release file installed on the IIS of this machine.
.DESCRIPTION
  Every page with every method, headers that pretend a sign-in already made, addresses in disguise, above all through the only folder
  that IIS leaves open. At the end the same account gets a role and must get in: otherwise the trial would prove nothing.
  Needs scripts/package.ps1 first and the SQL Server instance of TI_TEST_SQL (or TIDEV1). Removes what it creates.
#>
$ErrorActionPreference = 'Stop'
$setup = Join-Path (Split-Path $PSScriptRoot) 'artifacts/release/ToolsInventory.Setup.exe'
$sqlServer = $env:TI_TEST_SQL -match '(?i)(?:^|;)\s*(?:Server|Data Source)\s*=\s*([^;]+)' ? $Matches[1].Trim() : '.\TIDEV1'
$failures = 0
function Assert($text, [bool]$condition, $detail) {
  if ($condition) { "PASS  $text" } else { "FAIL  $text"; $detail | Select-Object -First 25 | ForEach-Object { "      $_" }; $script:failures++ }
}
$name = "TI-Test-$([guid]::NewGuid().ToString('N').Substring(0, 12))"; $db = "TI_Test_$([guid]::NewGuid().ToString('N'))"
$work = (New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) $name)).FullName
function Get-FreePort { $l = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0); $l.Start(); $p = $l.LocalEndpoint.Port; $l.Stop(); $p }
function Invoke-Sql($t, $in = $db) { $c = [Data.SqlClient.SqlConnection]::new("Server=$sqlServer;Database=$in;Integrated Security=true;Pooling=false;TrustServerCertificate=true"); $c.Open(); try { $q = $c.CreateCommand(); $q.CommandText = $t; $q.ExecuteScalar() } finally { $c.Dispose() } }
$port = Get-FreePort; $http = Get-FreePort
# Byte for byte as written: a library would tidy up the address.
function Send-Raw($text) {
  $tcp = [Net.Sockets.TcpClient]::new('127.0.0.1', $port); $tcp.ReceiveTimeout = 8000
  try {
    $ssl = [Net.Security.SslStream]::new($tcp.GetStream(), $false, [Net.Security.RemoteCertificateValidationCallback] { $true }); $ssl.ReadTimeout = 8000; $ssl.AuthenticateAsClient('localhost')
    $b = [Text.Encoding]::Latin1.GetBytes($text); $ssl.Write($b, 0, $b.Length); $ssl.Flush()
    $m = [IO.MemoryStream]::new(); $buffer = [byte[]]::new(65536)
    try { while (($n = $ssl.Read($buffer, 0, $buffer.Length)) -gt 0) { $m.Write($buffer, 0, $n); if ($m.Length -gt 3MB) { break } } } catch { }
    [Text.Encoding]::UTF8.GetString($m.ToArray())
  }
  catch { "no answer: $($_.Exception.InnerException.Message ?? $_.Exception.Message)" } finally { $tcp.Dispose() }
}
function Get-Request($path, $method = 'GET', $headers = '', $hostName = "localhost:$port", $version = '1.1', $body = '') {
  "$method $path HTTP/$version`r`n$(if ($hostName) { "Host: $hostName`r`n" })Connection: close`r`n$headers$(if ($body) { "Content-Type: application/x-www-form-urlencoded`r`nContent-Length: $($body.Length)`r`n" })`r`n$body"
}
$script:tried = 0; $script:open = @(); $script:codes = @{}
function Test-Closed($what, $request, [string[]]$also = @()) {
  $a = Send-Raw $request; $script:tried++
  $code = [regex]::Match($a, '^HTTP/\S+ (\d+)').Groups[1].Value; $script:codes[$code] = 1 + $script:codes[$code]
  # Neither the data, nor the menu, nor a success, except where said.
  # IIS repeats the address in its own refusal: what must never be seen is the description, that is only in the database. The address of the health
  # says one word and nothing else.
  $health = $code -eq '200' -and $a -match '(?s)\r\n\r\n(7\r\n)?Healthy(\r\n0\r\n\r\n)?$'
  if ($a -match 'Persona Segreta|class="nav-link"|__RequestVerificationToken' -or ($code -like '2*' -and -not $health -and $code -notin $also)) { $script:open += "$what -> $code $($a.Substring(0, [Math]::Min(160, $a.Length)) -replace '\s+', ' ')" }
}
$pages = '/', '/cerca?testo=SEGRETO-001', '/errore', '/preferenze', '/riassegna', '/scadenziario', '/admin', '/admin/aspetto', '/admin/aspetto/anteprima', '/admin/aspetto/bozza.css', '/admin/audit', '/admin/connessione', '/admin/documenti',
  '/admin/invii', '/admin/manutenzione', '/admin/posta', '/admin/regole', '/admin/ruoli', '/elenchi/tipi', '/elenchi/reparti', '/elenchi/ubicazioni', '/export', '/export/genera', '/export/modelli', '/strumenti', '/strumenti?testo=SEGRETO',
  '/strumenti/nuovo', '/strumenti/900001', '/strumenti/900001/modifica', '/strumenti/900001/pdf', '/strumenti/900001/responsabile', '/strumenti/900001/taratura', '/tarature/1/annulla', '/tarature/1/documenti/1', '/tema/0.css', '/css/site.css', '/web.config', '/appsettings.json', '/bin/'
$cert = New-SelfSignedCertificate -DnsName localhost -CertStoreLocation Cert:\LocalMachine\My -NotAfter (Get-Date).AddDays(30)
$file = "$work\answers.json"
# Administrators of the application: a group in which whoever runs this is not.
[ordered]@{ siteHost = 'localhost'; siteName = $name; bindAddress = '127.0.0.1'; httpsPort = $port; httpPort = $http; certificateThumbprint = $cert.Thumbprint; webAccount = 'ApplicationPoolIdentity'; jobsAccount = 'LocalService'
  administratorsGroup = 'S-1-5-32-551'; sqlServer = $sqlServer; database = $db; installDirectory = "$work\program"; dataDirectory = "$work\data"; allowUntrustedSqlCertificate = $true; testEnvironment = $true } | ConvertTo-Json | Set-Content $file
$service = [Security.Principal.SecurityIdentifier]::new('S-1-5-19').Translate([Security.Principal.NTAccount]).Value
$existed = $null -ne (Invoke-Sql "SELECT name FROM sys.server_principals WHERE name = N'$service'" 'master')
try {
  $out = & $setup install --answers $file
  Assert 'the release is installed' ($LASTEXITCODE -eq 0) $out
  Invoke-Sql "INSERT INTO app.InstrumentType (Id, Name, IsActive) VALUES (900001, N'T', 1); INSERT INTO app.Department (Id, Name, IsActive) VALUES (900001, N'R', 1); INSERT INTO app.Location (Id, Name, IsActive) VALUES (900001, N'U', 1); INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition) VALUES (900001, N'SEGRETO-001', N'Persona Segreta', 900001, 900001, 900001, 1, 12, 1);" | Out-Null

  '--- 1. Nobody: every address, every method'
  foreach ($p in $pages) { foreach ($m in 'GET', 'HEAD', 'POST', 'PUT', 'DELETE', 'OPTIONS', 'TRACE', 'PROPFIND', 'get', 'XYZ') { Test-Closed "$m $p" (Get-Request $p $m '' "localhost:$port" '1.1' $(if ($m -eq 'POST') { 'a=b' } else { '' })) $(if ($m -eq 'OPTIONS') { '200', '204' } else { @() }) } }
  '--- 2. Nobody: headers that pretend a sign-in'
  $me = "$env:USERDOMAIN\$env:USERNAME"; $basic = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("${me}:password"))
  $forged = "X-Dev-User: amministratore", "X-Forwarded-User: $me", "X-Remote-User: $me", "Remote-User: $me", "REMOTE_USER: $me", "LOGON_USER: $me", "AUTH_USER: $me", "X-MS-CLIENT-PRINCIPAL-NAME: $me", "X-MS-CLIENT-PRINCIPAL: e30=", "MS-ASPNETCORE-WINAUTHTOKEN: 4", "MS-ASPNETCORE-TOKEN: x", "MS-ASPNETCORE-CLIENTCERT: x", "X-ARR-ClientCert: x", "X-Original-URL: /health/live", "X-Rewrite-URL: /strumenti",
    "X-Forwarded-For: 127.0.0.1", "X-Forwarded-Host: localhost", "X-Forwarded-Proto: https", "X-HTTP-Method-Override: GET", "Authorization: Basic $basic", "Authorization: Bearer x", "Authorization: Negotiate", "Authorization: Negotiate AAAA", "Authorization: NTLM TlRMTVNTUAABAAAAB4IIogAAAAAAAAAAAAAAAAAAAAAKAGFKAAAADw==",
    "Authorization: Negotiate TlRMTVNTUAABAAAAB4IIogAAAAAAAAAAAAAAAAAAAAAKAGFKAAAADw==", "Authorization: Kerberos AAAA", "Cookie: .AspNetCore.Cookies=x; ASP.NET_SessionId=x; .AspNetCore.Identity.Application=x", "Upgrade: websocket`r`nSec-WebSocket-Version: 13`r`nSec-WebSocket-Key: $([Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(16)))"
  foreach ($h in $forged) { foreach ($p in '/strumenti', '/admin/ruoli', '/strumenti/900001', '/admin/audit') { Test-Closed "[$h] $p" (Get-Request $p 'GET' "$h`r`n") } }
  '--- 3. Nobody: addresses in disguise, above all through the folder that IIS leaves open'
  $tricks = foreach ($target in 'strumenti', 'admin/ruoli', 'strumenti/900001') {
    foreach ($s in '/health/../', '/health/live/../../', '/health/%2e%2e/', '/health/%2E%2E%2F', '/health/..%2f', '/health/..%5c', '/health/..\', '/health/.%2e/', '/health/%252e%252e/', '/health/..;/', '/health/live;/../../', '/health//../', '/health/./../', '/health/%c0%ae%c0%ae/', '/health/%u002e%u002e/', '/HEALTH/../', '//', '/./', '/%2f', '/;/', '/%09', '/health/live/%2e%2e/%2e%2e/', '/health%2f..%2f', '/health%5c..%5c', '/tema/../', '/tema/immagini/../../', '/css/../', '/css/%2e%2e/') { "$s$target" }
    "/$target/"; "/$target."; "/$target%20"; "/$target%00"; "/$target::`$DATA"; "/$target;.css"; "/$target/.css"; "/$target%3f.css"; "/$target%23"; "/$($target.ToUpperInvariant())"; "/health/live/$target"; "/health/$target"; "https://localhost:$port/$target"; "http://localhost/$target"; "/health?/../$target"; "/health/live?path=/$target"
  }
  foreach ($p in $tricks) { Test-Closed $p (Get-Request $p) }
  foreach ($p in '/strumenti', '/admin') {
    Test-Closed "1.0 without Host $p" (Get-Request $p 'GET' '' '' '1.0'); Test-Closed "other Host $p" (Get-Request $p 'GET' '' 'altro.invalid'); Test-Closed "Host 127.0.0.1 $p" (Get-Request $p 'GET' '' "127.0.0.1:$port")
    # Two requests one inside the other: the second must be judged by itself.
    Test-Closed "smuggled $p" ("POST /health/live HTTP/1.1`r`nHost: localhost:$port`r`nContent-Length: 5`r`nTransfer-Encoding: chunked`r`n`r`n0`r`n`r`n" + (Get-Request $p)) '200'
    Test-Closed "after an open one $p" ("GET /health/live HTTP/1.1`r`nHost: localhost:$port`r`n`r`n" + (Get-Request $p)) '200'
  }
  "tried $($script:tried): $(($script:codes.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Value) x $($_.Name ? $_.Name : 'closed')" }) -join ', ')"
  Assert 'nobody gets in without credentials' ($script:open.Count -eq 0 -and $script:tried -gt 600) $script:open

  '--- 4. Recognised by Windows, but in no group'
  $bad = @(); $n = 0; $seen = @{}
  foreach ($p in $pages | Where-Object { $_ -notmatch '^/(css|tema|bin|web|app)' }) { foreach ($m in 'Get', 'Post') {
      $a = Invoke-WebRequest "https://127.0.0.1:$port$p" -Method $m -Headers @{ Host = "localhost:$port" } -UseDefaultCredentials -SkipCertificateCheck -SkipHttpErrorCheck -MaximumRedirection 0 -ErrorAction SilentlyContinue; $n++; $seen["$($a.StatusCode)"] = 1 + $seen["$($a.StatusCode)"]
      # The page of the errors, opened by itself, says that there is no page.
      if (($a.StatusCode -lt 400 -and -not ($p -eq '/errore' -and "$($a.Content)" -match '<h1>Pagina non trovata</h1>')) -or "$($a.Content)" -match 'SEGRETO-001|Persona Segreta|class="nav-link"') { $bad += "$m $p -> $($a.StatusCode)" } } }
  "tried ${n}: $(($seen.GetEnumerator() | ForEach-Object { "$($_.Value) x $($_.Name)" }) -join ', ')"
  Assert 'an account in no group sees nothing' ($bad.Count -eq 0) $bad

  '--- 5. The proof that the trial can tell the difference: the same account with the role of reader'
  Invoke-Sql "INSERT INTO app.RoleMapping (Role, GroupSid, GroupName) VALUES (1, 'S-1-5-32-544', N'Prova')" | Out-Null; Start-Sleep 12
  $a = Invoke-WebRequest "https://127.0.0.1:$port/strumenti" -Headers @{ Host = "localhost:$port" } -UseDefaultCredentials -SkipCertificateCheck -SkipHttpErrorCheck
  Assert 'with a role it sees the instrument' ($a.StatusCode -eq 200 -and $a.Content -match 'Persona Segreta') $a.StatusCode
  foreach ($p in '/admin', '/admin/ruoli', '/strumenti/nuovo', '/riassegna', '/elenchi/tipi') { $c = (Invoke-WebRequest "https://127.0.0.1:$port$p" -Headers @{ Host = "localhost:$port" } -UseDefaultCredentials -SkipCertificateCheck -SkipHttpErrorCheck).StatusCode; Assert "a reader does not open $p" ($c -eq 403) $c }
  '--- 6. What is really installed'
  $files = Get-ChildItem "$work\program" -Recurse -File; Assert "the simulated sign-in is not among the $($files.Count) files" (@($files.Name -match 'DevAuth').Count -eq 0) $null
  $r = [Net.HttpWebRequest]::Create("http://127.0.0.1:$http/strumenti"); $r.Host = "localhost:$http"; $r.AllowAutoRedirect = $false; $a = $r.GetResponse(); Assert 'without encryption there is only the way to the encrypted site' ([int]$a.StatusCode -in 301, 302, 307, 308 -and $a.Headers['Location'] -like 'https://*') ([int]$a.StatusCode)
  $a.Dispose()
}
finally {
  $ErrorActionPreference = 'Continue'
  if (Test-Path "$work\data\setup\journal.json") { & $setup uninstall --answers $file | Out-Null }
  Invoke-Sql "IF DB_ID('$db') IS NOT NULL BEGIN ALTER DATABASE [$db] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$db]; END; IF SUSER_ID(N'IIS AppPool\$name') IS NOT NULL DROP LOGIN [IIS AppPool\$name];" 'master' | Out-Null
  if (-not $existed) { Invoke-Sql "IF SUSER_ID(N'$service') IS NOT NULL DROP LOGIN [$service];" 'master' | Out-Null }
  Remove-Item "Cert:\LocalMachine\My\$($cert.Thumbprint)" -DeleteKey; Remove-Item $work -Recurse -Force
}
if ($failures) { "$failures sign-in check(s) failed."; exit 1 }
'All sign-in checks passed.'
exit 0
