#requires -Version 7.6
<#
.SYNOPSIS
  Proves that the Git hooks block what they must, in a disposable repository with a remote on disk.
  Never contacts GitHub: the visibility check is exercised by calling the hook with an unknown repository.
#>
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = Split-Path $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) "ti-hooks-$([guid]::NewGuid().ToString('N'))"
$failures = 0

function Assert($name, [bool]$condition, $detail) {
  if ($condition) { "PASS  $name" } else { "FAIL  $name`n      $detail"; $script:failures++ }
}

New-Item -ItemType Directory $work | Out-Null
try {
  git init -q --bare "$work/remote.git"
  git init -q -b main "$work/repo"
  Push-Location "$work/repo"
  try {
    git config user.name test; git config user.email test@example.invalid
    git config core.autocrlf false; git config commit.gpgsign false
    Copy-Item "$root/.githooks" .githooks -Recurse
    if (-not $IsWindows) { chmod +x .githooks/pre-commit .githooks/pre-push }
    git config core.hooksPath .githooks
    git remote add origin "$work/remote.git"

    'clean' | Set-Content a.txt; git add a.txt
    $out = git commit -q -m 'clean' 2>&1 | Out-String
    Assert 'a clean commit is accepted' ($LASTEXITCODE -eq 0) $out

    # Built at run time, so this file never contains anything that looks like a secret.
    $fake = 'ghp' + '_' + -join (1..36 | ForEach-Object { [char[]]'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789' | Get-Random })
    "token = `"$fake`"" | Set-Content b.txt; git add b.txt
    $out = git commit -q -m 'secret' 2>&1 | Out-String
    Assert 'a commit with a secret is blocked' ($LASTEXITCODE -ne 0 -and $out -match 'possible secret') $out
    Assert 'the secret is not printed' (-not $out.Contains($fake)) 'the hook output shows the secret'
    git reset -q --hard

    $out = git push origin main 2>&1 | Out-String
    Assert 'a push to main is blocked' ($LASTEXITCODE -ne 0 -and $out -match 'direct push to main') $out
    $out = git push origin HEAD:refs/heads/main 2>&1 | Out-String
    Assert 'a push to main through HEAD is blocked' ($LASTEXITCODE -ne 0 -and $out -match 'direct push to main') $out
    git switch -q -c dev
    $out = git push origin dev 2>&1 | Out-String
    Assert 'a push to dev is accepted' ($LASTEXITCODE -eq 0) $out

    $sh = if ($IsWindows) { Join-Path (Split-Path (Split-Path (Get-Command git).Source)) 'bin/sh.exe' } else { 'sh' }
    $line = "refs/heads/dev $(git rev-parse HEAD) refs/heads/dev $('0' * 40)"
    $project = 'https://github.com/giacomettiFrancesco/Tools-Inventory.git'
    $env:GH_CONFIG_DIR = "$work/gh"; $savedToken = $env:GH_TOKEN; $env:GH_TOKEN = ''
    try {
      $out = $line | & $sh .githooks/pre-push origin $project 2>&1 | Out-String
      Assert 'a push to the project repository is accepted' ($LASTEXITCODE -eq 0) $out
      $out = $line.Replace('refs/heads/dev 0', 'refs/heads/main 0') | & $sh .githooks/pre-push origin $project 2>&1 | Out-String
      Assert 'a push to main of the project repository is blocked' ($LASTEXITCODE -ne 0 -and $out -match 'direct push to main') $out
      $out = $line | & $sh .githooks/pre-push origin 'https://github.com/example-invalid/none.git' 2>&1 | Out-String
      Assert 'a push to a repository not verifiably private is blocked' ($LASTEXITCODE -ne 0 -and $out -match 'not verifiably private') $out
      $refused = 'https://example.invalid/github.com/giacomettiFrancesco/Tools-Inventory.git', 'github.com:someone/public.git', 'alias:public.git',
        'ssh://git@github.com/someone/public.git', 'git://example.invalid/x.git', 'ext::sh -c whoami', '//server/share/repo.git', '\\server\share\repo.git',
        'file://server/share/repo.git', ''
      foreach ($url in $refused) {
        $out = $line | & $sh .githooks/pre-push origin $url 2>&1 | Out-String
        Assert "a push to '$url' is blocked" ($LASTEXITCODE -ne 0 -and $out -match 'not an allowed destination') $out
      }

      # A secret that is already in the history must not be published, even if a later commit removed it.
      git config core.hooksPath .none
      "token = `"$fake`"" | Set-Content c.txt; git add c.txt; git commit -q -m 'leak'; git rm -q c.txt; git commit -q -m 'remove'
      $out = $line | & $sh .githooks/pre-push origin $project 2>&1 | Out-String
      Assert 'a secret in the history blocks the push' ($LASTEXITCODE -ne 0 -and $out -match 'secret in the history') $out
    }
    finally { $env:GH_TOKEN = $savedToken; Remove-Item Env:GH_CONFIG_DIR }
  }
  finally { Pop-Location }
}
finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }

if ($failures) { "$failures hook check(s) failed."; exit 1 }
'All hook checks passed.'
exit 0
