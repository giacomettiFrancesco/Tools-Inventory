#requires -Version 7.6
#requires -RunAsAdministrator
<#
.SYNOPSIS
  Installs, verifies and removes the real release file on this machine, with local accounts and invented names.
  Needs scripts/package.ps1 first and the SQL Server instance of TI_TEST_SQL (or TIDEV1). Removes what it creates; IIS and the Hosting Bundle,
  when it is Setup that adds them, stay.
.PARAMETER Download
  Setup downloads the Hosting Bundle from Microsoft, if it is missing.
.PARAMETER SqlLogins
  Whoever installs, the site and the jobs sign in with logins of SQL Server. The instance must accept them.
#>
param([switch]$Download, [switch]$SqlLogins)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$setup = Join-Path $root 'artifacts/release/ToolsInventory.Setup.exe'
$name = "TI-Test-$([guid]::NewGuid().ToString('N').Substring(0, 12))"
$work = (New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) $name)).FullName
$sqlServer = $env:TI_TEST_SQL -match '(?i)(?:^|;)\s*(?:Server|Data Source)\s*=\s*([^;]+)' ? $Matches[1].Trim() : '.\TIDEV1'
$failures = 0
$consent = $Download ? @('--download') : @()

function Assert($text, [bool]$condition, $detail) {
  if ($condition) { "PASS  $text" } else { "FAIL  $text"; $detail | ForEach-Object { "      $_" }; $script:failures++ }
}
function Get-FreePort { $l = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0); $l.Start(); $p = $l.LocalEndpoint.Port; $l.Stop(); $p }
function Invoke-Sql($statement) {
  $c = [Data.SqlClient.SqlConnection]::new("Server=$sqlServer;Database=master;Integrated Security=true;Pooling=false;TrustServerCertificate=true"); $c.Open()
  try { $q = $c.CreateCommand(); $q.CommandText = $statement; $q.ExecuteScalar() } finally { $c.Dispose() }
}

$certificate = New-SelfSignedCertificate -DnsName localhost -CertStoreLocation Cert:\LocalMachine\My -NotAfter (Get-Date).AddDays(60)
$answers = [ordered]@{
  siteHost = 'localhost'; siteName = $name; bindAddress = '127.0.0.1'; httpsPort = Get-FreePort; httpPort = Get-FreePort
  certificateThumbprint = $certificate.Thumbprint; webAccount = 'ApplicationPoolIdentity'; jobsAccount = 'LocalService'
  administratorsGroup = 'S-1-5-32-544'; sqlServer = $sqlServer; database = "TI_Test_$([guid]::NewGuid().ToString('N'))"
  installDirectory = "$work\program"; dataDirectory = "$work\data"; allowUntrustedSqlCertificate = $true; testEnvironment = $true
}
$installer = "$name-setup"
if ($SqlLogins) { $answers.useSqlLogins = $true; $answers.sqlSetupLogin = $installer }
$file = "$work\answers.json"; $answers | ConvertTo-Json | Set-Content $file
$service = [Security.Principal.SecurityIdentifier]::new('S-1-5-19').Translate([Security.Principal.NTAccount]).Value
$loginExisted = $true
try {
  $loginExisted = $null -ne (Invoke-Sql "SELECT name FROM sys.server_principals WHERE name = N'$service'")
  if ($SqlLogins) {
    $password = 'aA1-' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
    Invoke-Sql "CREATE LOGIN [$installer] WITH PASSWORD = N'$password', CHECK_POLICY = OFF; GRANT CREATE ANY DATABASE TO [$installer]; GRANT ALTER ANY LOGIN TO [$installer];" | Out-Null
    $out = $null | & $setup install --answers $file --plan 2>&1
    Assert 'without a keyboard the missing password is asked for by the name of its variable' ($LASTEXITCODE -eq 2 -and "$out" -match 'TI_SQL_SETUP_PASSWORD') $out
    $env:TI_SQL_SETUP_PASSWORD = $password
  }

  $sums = Get-Content "$root/artifacts/release/SHA256SUMS" | Where-Object { $_ -match 'Setup\.exe$' }
  Assert 'the published SHA-256 matches' ($sums.Split(' ')[0] -eq (Get-FileHash $setup -Algorithm SHA256).Hash) $sums
  $out = & $setup install --answers $file --plan @consent
  Assert 'the plan changes nothing' ($LASTEXITCODE -eq 0 -and -not (Test-Path "$work\program") -and -not (Test-Path "$work\data")) $out
  $out = & $setup install --answers $file @consent
  Assert 'the installation completes and passes its verification' ($LASTEXITCODE -eq 0) $out
  Assert 'the report has been saved' (Test-Path "$work\data\setup\verify.txt") $out
  $out = & $setup verify --answers $file
  Assert 'the verification can be repeated' ($LASTEXITCODE -eq 0) $out
  # Only what changes, and where the installation is: the rest comes from its journal.
  $few = "$work\few.json"; @{ dataDirectory = "$work\data"; allowedSqlPorts = @(1433, 1500) } | ConvertTo-Json | Set-Content $few
  $out = & $setup configure --answers $few --plan
  Assert 'the plan of a change changes nothing' ($LASTEXITCODE -eq 0 -and (Get-Content "$work\data\host.json" -Raw) -notmatch '1500') $out
  $out = & $setup configure --answers $few
  Assert 'a change of the settings is applied and verified' ($LASTEXITCODE -eq 0 -and (Get-Content "$work\data\host.json" -Raw) -match '1500') $out
  $out = & $setup update --answers $few
  Assert 'the version in use is not installed twice' ($LASTEXITCODE -eq 0 -and "$out" -match 'già in uso') $out
  $out = & $setup rollback --answers $few
  Assert 'without a previous version there is nothing to go back to' ($LASTEXITCODE -eq 1 -and "$out" -match 'versione precedente') $out
  $out = & $setup activate --answers $few
  Assert 'the active server stays active' ($LASTEXITCODE -eq 0 -and "$out" -match 'già quello attivo') $out
  if ($SqlLogins) {
    $out = & $setup sql-passwords --answers $few
    Assert 'the passwords are replaced and the verification passes' ($LASTEXITCODE -eq 0) $out
    $written = Get-ChildItem $work -Recurse -File -Include *.json, *.txt, *.log, *.config | Where-Object { $content = [IO.File]::Open($_, 'Open', 'Read', 'ReadWrite, Delete'); try { [IO.StreamReader]::new($content).ReadToEnd().Contains($password) } finally { $content.Dispose() } }
    Assert 'the password is not in any file' (-not $written) $written
  }
  $out = & $setup uninstall --plan 2>&1
  Assert 'a removal is never mistaken for its plan' ($LASTEXITCODE -eq 2 -and (Test-Path "$work\program")) $out
  $out = & $setup uninstall --answers $file
  Assert 'the removal leaves no program files or settings' ($LASTEXITCODE -eq 0 -and -not (Test-Path "$work\program") -and -not (Test-Path "$work\data")) $out
  Assert 'the database is never deleted' ($null -ne (Invoke-Sql "SELECT name FROM sys.databases WHERE name = '$($answers.database)'")) $null
}
finally {
  # One failed clean-up must not prevent the others.
  $ErrorActionPreference = 'Continue'
  if (Test-Path "$work\data\setup\journal.json") { & $setup uninstall --answers $file | Out-Null }
  Invoke-Sql "IF DB_ID('$($answers.database)') IS NOT NULL BEGIN ALTER DATABASE [$($answers.database)] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$($answers.database)]; END; IF SUSER_ID(N'IIS AppPool\$name') IS NOT NULL DROP LOGIN [IIS AppPool\$name];" | Out-Null
  if ($SqlLogins) {
    $env:TI_SQL_SETUP_PASSWORD = $null
    foreach ($login in $installer, "${name}_$([Environment]::MachineName)_web", "${name}_$([Environment]::MachineName)_jobs") {
      Invoke-Sql "IF SUSER_ID(N'$login') IS NOT NULL DROP LOGIN [$login];" | Out-Null
    }
  }
  if (-not $loginExisted) { Invoke-Sql "IF SUSER_ID(N'$service') IS NOT NULL DROP LOGIN [$service];" | Out-Null }
  Remove-Item "Cert:\LocalMachine\My\$($certificate.Thumbprint)" -DeleteKey
  Remove-Item $work -Recurse -Force
}
if ($failures) { "$failures release check(s) failed."; exit 1 }
'All release checks passed.'
exit 0
