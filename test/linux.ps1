#requires -Version 7
# Tests what the app does inside Linux (WSL). Writes one shell script that plants a fake login for every line of src/logins.txt in a
# temporary folder, runs the script of the app there, and checks the result. That script runs in WSL, on any Linux and in a container.
#   pwsh test/linux.ps1 out/Win-Dev-Cleaner.exe linux-test.sh ; sudo sh linux-test.sh
param([Parameter(Mandatory)][string]$App, [Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'

$env:WINDEVCLEANER_TEST = '1'
$linux = [Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $App).Path).GetType('WinDevCleaner.Linux')
$script = $linux.GetProperty('Logins', [Reflection.BindingFlags]'Public, Static').GetValue($null).Replace("`r", '')

# the same fake settings files as in the Windows test
$text = [IO.File]::ReadAllText("$PSScriptRoot/logins.ps1").Replace("`r`n", "`n")
function Get-Part([string]$from, [string]$to) { $a = $text.IndexOf($from); $text.Substring($a, $text.IndexOf($to) - $a) }
Invoke-Expression ((Get-Part '$dice =' '# One example of every key format') + (Get-Part '# A settings file with keys' 'function New-Cookies'))

$plant = [Text.StringBuilder]::new(); $files = 0; $stay = 0
foreach ($m in [regex]::Matches($script, '(?m)^([DKS])\|([^|]+)\|(.+)$')) {
    $file = $m.Groups[3].Value.Replace('*', 'x1'); $kind = $m.Groups[1].Value; $files++
    $content = if ($kind -eq 'D') { New-Secret } elseif ($kind -eq 'S') { New-Script } else { New-Settings $file }
    if ($kind -eq 'D' -and $file -match '(^|/)(cache|legacy_credentials|auth|fallback|mcp-oauth-config|\.mcp-auth|dpapi_store|keyring)$') { $file += '/sub/x' }
    $stay += [regex]::Matches($content, 'STAY').Count
    [void]$plant.Append("mkdir -p `"`$(dirname `"`$me/$file`")`"; echo '$([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($content)))' | base64 -d > `"`$me/$file`"`n")
}

$all = @"
work=`$(mktemp -d); me=`$work/me; mkdir -p `$me/.ssh; bad=0
$plant
echo STAY > `$me/.ssh/id_ed25519; chmod 600 `$me/.npmrc; chown -R 1000:1000 `$me
echo "me:x:1000:1000::`$me:/bin/sh" > `$work/passwd; PASSWD=`$work/passwd; export PASSWD
cat > `$work/secrets <<'END_OF_SECRETS'
$($secrets -join "`n")
END_OF_SECRETS
cat > `$work/app.sh <<'END_OF_APP'
$script
END_OF_APP
check() { if [ "`$2" = "`$3" ]; then echo "ok      `$1"; else echo "FAILED  `$1: `$2 instead of `$3"; bad=1; fi; }
secrets() { n=0; while read -r s; do grep -rqF -- "`$s" `$me && n=`$((n+1)); done < `$work/secrets; echo `$n; }
logins() { grep -c '^LOGIN' `$work/log; }
check 'logins planted' `$(secrets) $($secrets.Count)
sh `$work/app.sh list > `$work/log; check 'places found' `$(logins) $files; check 'looking changes nothing' `$(secrets) $($secrets.Count)
sh `$work/app.sh clean > `$work/log; check 'places cleaned' `$(logins) $files; check 'the script came to its end' `$(tail -n 1 `$work/log) DONE
check 'logins that a thief still finds' `$(secrets) 0; check 'settings that stay' `$(grep -rho STAY `$me | wc -l | tr -d ' ') $($stay + 1)
check 'owner and rights stay' "`$(stat -c '%u %a' `$me/.npmrc)" '1000 600'
sh `$work/app.sh list > `$work/log; check 'places left' `$(logins) 0
rm -rf `$work; exit `$bad
"@
[IO.File]::WriteAllText($Out, $all.Replace("`r", '') + "`n")
Write-Host "$files places, $($secrets.Count) logins"
