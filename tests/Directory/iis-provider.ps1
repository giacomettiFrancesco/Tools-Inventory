<#
.SYNOPSIS
  Proves that with the provider written by Setup, Negotiate:Kerberos, IIS never starts an NTLM sign-in. Exit code 0 only then.
.DESCRIPTION
  Runs the modules of IIS inside this process, with their own settings, on a port of this computer: the IIS of the machine is not
  touched, and no credential is sent. Each form of NTLM is only announced; IIS shows whether it would go on. The same is done with
  the usual provider, which must go on: otherwise the trial could not fail. Needs the hostable core of IIS and an elevated shell.
#>
[CmdletBinding()]
param([switch]$Child, [string]$Provider, [bool]$KernelMode, [int]$Port)

$ErrorActionPreference = 'Stop'
$inetsrv = Join-Path $env:windir 'System32\inetsrv'

if (-not $Child) {
  if (-not (Test-Path "$inetsrv\hwebcore.dll") -or -not (Test-Path "$inetsrv\authsspi.dll")) { throw 'The hostable core of IIS or its Windows sign-in is missing.' }
  $failed = 0
  foreach ($kernelMode in $true, $false) {
    foreach ($case in @{ Provider = 'Negotiate'; GoesOn = $true }, @{ Provider = 'Negotiate:Kerberos'; GoesOn = $false }) {
      # Such a core can be started once for each process.
      $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0); $listener.Start(); $free = $listener.LocalEndpoint.Port; $listener.Stop()
      $answers = @(& (Get-Process -Id $PID).Path -NoProfile -Command "& '$PSCommandPath' -Child -Provider '$($case.Provider)' -KernelMode `$$kernelMode -Port $free")
      if ($LASTEXITCODE -or $answers.Count -ne 2) { throw "The trial has not run: $answers" }
      foreach ($answer in $answers) {
        $form, $status, $goesOn = $answer -split '\|'
        $good = $status -eq '401' -and [bool]::Parse($goesOn) -eq $case.GoesOn
        if (-not $good) { $failed++ }
        '{0} {1}, kernel mode {2}, {3}: status {4}, IIS goes on with NTLM: {5}' -f ($good ? 'PASS' : 'FAIL'), $case.Provider, $kernelMode, $form, $status, $goesOn
      }
    }
  }
  exit ($failed ? 1 : 0)
}

$folder = (New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) "ti-iis-$Port")).FullName
try {
  Set-Content "$folder\index.txt" 'ok'
  [xml]$machine = Get-Content "$inetsrv\config\applicationHost.config" -Raw # Only for the list of the known sections.
  $settings = @"
<?xml version="1.0" encoding="UTF-8"?>
<configuration>
  $($machine.configuration.configSections.OuterXml)
  <system.applicationHost>
    <applicationPools><add name="ti$Port" managedRuntimeVersion="" /></applicationPools>
    <sites><site name="ti$Port" id="1">
      <application path="/" applicationPool="ti$Port"><virtualDirectory path="/" physicalPath="$folder" /></application>
      <bindings><binding protocol="http" bindingInformation="127.0.0.1:${Port}:" /></bindings>
    </site></sites>
  </system.applicationHost>
  <system.webServer>
    <globalModules>
      <add name="StaticFileModule" image="$inetsrv\static.dll" />
      <add name="WindowsAuthenticationModule" image="$inetsrv\authsspi.dll" />
    </globalModules>
    <handlers accessPolicy="Read"><add name="StaticFile" path="*" verb="*" modules="StaticFileModule" resourceType="File" requireAccess="Read" /></handlers>
    <modules><add name="StaticFileModule" /><add name="WindowsAuthenticationModule" /></modules>
    <staticContent><mimeMap fileExtension=".txt" mimeType="text/plain" /></staticContent>
    <security><authentication>
      <anonymousAuthentication enabled="false" />
      <windowsAuthentication enabled="true" useKernelMode="$("$KernelMode".ToLowerInvariant())" useAppPoolCredentials="true">
        <providers><add value="$Provider" /></providers>
      </windowsAuthentication>
    </authentication></security>
  </system.webServer>
</configuration>
"@
  Set-Content "$folder\host.config" $settings -Encoding utf8
  Add-Type -Namespace TI -Name Core -MemberDefinition @"
[DllImport(@"$inetsrv\hwebcore.dll", CharSet = CharSet.Unicode)] public static extern int WebCoreActivate(string host, string root, string name);
[DllImport(@"$inetsrv\hwebcore.dll")] public static extern int WebCoreShutdown(uint immediate);
"@
  $result = [TI.Core]::WebCoreActivate("$folder\host.config", $null, "ti$Port")
  if ($result) { throw ('The core of IIS has not started: 0x{0:X8}.' -f $result) }

  # The opening message of NTLM, alone and inside the envelope of Negotiate.
  [byte[]]$ntlm = [Text.Encoding]::ASCII.GetBytes("NTLMSSP`0") + (1, 0, 0, 0, 0x07, 0x82, 0x08, 0xA2) + (, 0 * 16) + (10, 0, 0x7C, 0x4F, 0, 0, 0, 15)
  function Get-Der([byte]$Tag, [byte[]]$Value) { [byte[]](@($Tag, [byte]$Value.Length) + $Value) }
  [byte[]]$mechanism = 0x06, 0x0A, 0x2B, 6, 1, 4, 1, 0x82, 0x37, 2, 2, 0x0A
  [byte[]]$inside = (Get-Der 0xA0 (Get-Der 0x30 $mechanism)) + (Get-Der 0xA2 (Get-Der 0x04 $ntlm))
  [byte[]]$wrapped = Get-Der 0x60 ([byte[]](6, 6, 0x2B, 6, 1, 5, 5, 2) + (Get-Der 0xA0 (Get-Der 0x30 $inside)))
  function Get-Answer([string]$Header) {
    $client = [Net.Sockets.TcpClient]::new('127.0.0.1', $Port)
    try {
      $stream = $client.GetStream(); $stream.ReadTimeout = 15000
      $stream.Write([Text.Encoding]::ASCII.GetBytes("GET /index.txt HTTP/1.1`r`nHost: 127.0.0.1:$Port`r`n${Header}Connection: close`r`n`r`n"))
      [IO.StreamReader]::new($stream).ReadToEnd()
    }
    finally { $client.Dispose() }
  }
  [void](Get-Answer '') # IIS applies the settings of the sign-in at the first request, which is answered without them.
  foreach ($form in @{ Name = 'NTLM alone'; Token = $ntlm }, @{ Name = 'NTLM inside Negotiate'; Token = $wrapped }) {
    $answer = Get-Answer "Authorization: Negotiate $([Convert]::ToBase64String($form.Token))`r`n"
    $status = $answer -match '^HTTP/1\.1 (\d+)' ? $Matches[1] : '-'
    $goesOn = $answer -match '(?m)^WWW-Authenticate: Negotiate (\S+)' -and [Text.Encoding]::ASCII.GetString([Convert]::FromBase64String($Matches[1])).Contains('NTLMSSP')
    "$($form.Name)|$status|$goesOn"
  }
  [void][TI.Core]::WebCoreShutdown(1)
}
finally { Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue }
