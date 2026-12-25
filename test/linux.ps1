#requires -Version 7
# Tests what the app does inside Linux (WSL), on a real Linux system: plants made-up keys in a temporary home folder, lets the scripts of the
# app read it, applies the rules of the app, lets the scripts write the result, and looks for the keys again.
#   pwsh test/linux.ps1 out/Win-Dev-Cleaner.exe 'sudo sh -s'
#   pwsh test/linux.ps1 out/Win-Dev-Cleaner.exe 'docker exec -i <container> sh -s'
#   pwsh test/linux.ps1 out/Win-Dev-Cleaner.exe 'wsl.exe -d Debian -u root -e sh -s'
param([Parameter(Mandatory)][string]$App, [Parameter(Mandatory)][string]$Shell)
$ErrorActionPreference = 'Stop'; $script:failed = 0
function Check([string]$what, $is, $want) { if ("$is" -eq "$want") { Write-Host "ok      $what" } else { $script:failed++; Write-Host "FAILED  ${what}: $is instead of $want" -ForegroundColor Red } }

$env:WINDEVCLEANER_TEST = 'linux'
$code = [Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $App).Path); $any = [Reflection.BindingFlags]'Public, NonPublic, Static'
function Call([string]$class, [string]$name, [object[]]$with, [type[]]$types) { $t = $code.GetType("WinDevCleaner.$class"); $m = if ($types) { $t.GetMethod($name, $any, $null, $types, $null) } else { $t.GetMethod($name, $any) }
    $real = [object[]]::new($with.Count); for ($i = 0; $i -lt $with.Count; $i++) { if ($with[$i] -is [byte[]]) { $real[$i] = $with[$i] } else { $real[$i] = $with[$i].PSObject.BaseObject } }; , $m.Invoke($null, $real) }
$bytes = [Text.Encoding]::GetEncoding(28591)

function Invoke-Linux([string]$script) {
    $program, $rest = $Shell.Split(' ', 2); $s = [Diagnostics.ProcessStartInfo]::new($program, $rest); $s.RedirectStandardInput = $true; $s.RedirectStandardOutput = $true; $s.UseShellExecute = $false
    $x = [Diagnostics.Process]::Start($s); $out = $x.StandardOutput.ReadToEndAsync(); $data = [Text.UTF8Encoding]::new($false).GetBytes($script.Replace("`r", '') + "`n")
    $x.StandardInput.BaseStream.Write($data, 0, $data.Length); $x.StandardInput.Close(); if (-not $x.WaitForExit(120000)) { $x.Kill(); throw 'Linux did not answer' }; $out.Result
}

# the same made-up files as on the fake Windows PC
$text = [IO.File]::ReadAllText("$PSScriptRoot/fake-pc.ps1").Replace("`r`n", "`n")
function Get-Part([string]$from, [string]$to) { $a = $text.IndexOf($from); $text.Substring($a, $text.IndexOf($to, $a) - $a) }
Invoke-Expression ((Get-Part '$dice =' '# One example of every key format') + (Get-Part '# A settings file with keys' '# ---------------------------------------------------------------- the fake PC'))

$plant = [Text.StringBuilder]::new(); $want = @{}; $stay = 0; $all = [Collections.Generic.List[string]]::new()
function Add-File([string]$kind, [string]$file, [string]$content) {
    $script:want[$kind] = 1 + $script:want[$kind]; $script:stay += [regex]::Matches($content, 'STAY|KEEP').Count
    [void]$plant.Append("mkdir -p `"`$(dirname `"`$me/$file`")`"; echo '$([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($content)))' | base64 -d > `"`$me/$file`"`n")
}
foreach ($line in $code.GetType('WinDevCleaner.Table').GetProperty('ForLinux', $any).GetValue($null).Split("`n")) {
    $kind, $tool, $file = $line.Split('|'); $file = $file.Replace('*', 'x1'); if ($all.Contains($file)) { continue }; $all.Add($file)
    if ($kind -eq 'D' -and $file -match '(^|/)(cache|legacy_credentials|auth|oauth|fallback|mcp-oauth-config|mcp-secrets|\.mcp-auth|dpapi_store|keyring|credentials)$' -and $file -notmatch '\.(aws|cargo|gem)/credentials$|git/credentials$|share/gem') { $file += '/sub/x' }
    if ($file -like '*paste-cache') { Add-File P "$file/key.txt" "API_KEY=$(New-Secret)"; continue }
    Add-File $kind $file $(switch ($kind) { 'D' { New-Secret } 'S' { New-Script } 'P' { New-Prompts $file } default { New-Settings $file } })
}
foreach ($f in '.bash_history', '.zsh_history', '.python_history', '.local/share/powershell/PSReadLine/ConsoleHost_history.txt', 'moved/history here') { Add-File H $f (New-Prompts $f) }
Add-File E '.ssh/id_ed25519' (New-SshKey $false); Add-File E '.ssh/work key' (New-SshKey $true)
Add-File U '.new-agent/auth.json' (New-Settings 'x.json'); Add-File U '.config/new tool/settings.yaml' "name: STAY`nkey: $(New-Secret 'ghp_' 36)`n"
Add-File V 'work/api/.env' (New-Env); Add-File V 'work/web/apps/one/.env.local' (New-Env)

[void](Invoke-Linux @"
rm -rf /tmp/wdc-test; me=/tmp/wdc-test/home; mkdir -p `$me/.ssh `$me/work/node_modules/x
$plant
echo 'HISTFILE="`$HOME/moved/history"' >> `$me/.zshrc; mv "`$me/moved/history here" `$me/moved/history; echo 'STAY token = abcdefghijklmnopqrstuvwxyz0123456789' > `$me/.ssh/known_hosts; echo 'API_KEY=STAY$('a1' * 12)' > `$me/work/node_modules/x/.env
ln -s ../.npmrc `$me/.config/linked; chmod 600 `$me/.npmrc; chown -R 1000:1000 `$me; echo "me:x:1000:1000::`$me:/bin/sh" > /tmp/wdc-test/passwd
cat > /tmp/wdc-test/secrets <<'END'
$($secrets -join "`n")
END
"@); $stay += 2
$count = "n=0; while read -r s; do grep -rqF -- `"`$s`" /tmp/wdc-test/home && n=`$((n+1)); done < /tmp/wdc-test/secrets; echo `"left `$n`"; echo `"stay `$(grep -rhoE 'STAY|KEEP' /tmp/wdc-test/home | wc -l | tr -d ' ')`"; echo `"rights `$(stat -c '%u %a' /tmp/wdc-test/home/.npmrc)`""
function Get-Number([string]$out, [string]$name) { [regex]::Match($out, "(?m)^$name (.*?)\s*$").Groups[1].Value }

$look = "PASSWD=/tmp/wdc-test/passwd; export PASSWD`n" + $code.GetType('WinDevCleaner.Linux').GetProperty('ReadScript', $any).GetValue($null)
$out = Invoke-Linux $count; Check 'keys planted' (Get-Number $out 'left') $secrets.Count; $words = [int](Get-Number $out 'stay'); Check 'words that have to stay are there' ($words -ge $stay) $true      # a very small Linux counts them differently
$out = Invoke-Linux $look; Check 'the script comes to its end' ($out -match '(?m)^DONE') $true; $files = Call Linux Understand @('Test', $out)
foreach ($k in $want.Keys | Sort-Object) { $n = @($files | Where-Object { $_.Kind -eq $k } | Select-Object -ExpandProperty Path -Unique); if ($k -eq 'U') { $n = @($n | Where-Object { $_ -match 'new-agent|new tool' }) }; if ($k -eq 'V') { $n = @($n | Where-Object { $_ -notmatch 'home/\.env$' }) }; Check "places of kind $k" $n.Count $want[$k] }
Check 'looking changes nothing' (Get-Number (Invoke-Linux $count) 'left') $secrets.Count

# what the app does with every kind of place when everything is selected with "only with a key"
$done = [Collections.Generic.HashSet[string]]::new(); $scripts = [Text.StringBuilder]::new()
foreach ($f in $files | Sort-Object { $_.Kind -eq 'U' }) {
    if (-not $done.Add($f.Path)) { continue }
    if ($f.Kind -in 'D', 'E') { [void]$scripts.Append((Call Linux DeleteScript @($f)) + "`n"); continue }
    $old = $bytes.GetString($f.Data)
    $new = switch ($f.Kind) {
        'S' { Call Keys EmptyScript @($old) } 'V' { Call Keys EmptyEnv @($old) } 'U' { Call Keys EmptyCertain @((Call Keys Empty @($old))) }
        { $_ -in 'P', 'H' } { if ($f.Path -like '*/paste-cache/*') { '' } else { $bytes.GetString((Call Entries WithoutKeys @($f.Path, [byte[]]$f.Data) @([string], [byte[]]))) } } default { Call Keys Empty @($old) }
    }
    if ($new -cne $old) { [void]$scripts.Append("(`n" + (Call Linux WriteScript @($f, $bytes.GetBytes([string]$new))) + "`n)`n") }
}
$answers = [regex]::Matches((Invoke-Linux $scripts.ToString()), 'DONE').Count; Check 'every change was confirmed' $answers ([regex]::Matches($scripts.ToString(), 'echo DONE').Count)
$out = Invoke-Linux $count; Check 'keys that a thief still finds' (Get-Number $out 'left') 0; Check 'everything else stays' (Get-Number $out 'stay') $words; Check 'owner and rights stay' (Get-Number $out 'rights') '1000 600'
[void](Invoke-Linux 'rm -rf /tmp/wdc-test')
Write-Host "$($all.Count) places, $($secrets.Count) keys$(if ($script:failed) { ", $($script:failed) checks FAILED" } else { ', all checks passed' })"; exit $(if ($script:failed) { 1 } else { 0 })
