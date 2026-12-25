#requires -Version 7
# Tests Win-Dev-Cleaner.exe on a fake PC with fake tools. Nothing of the real user is touched. The parts run at the same time,
# after the part that presses keys: that one needs a computer that answers quickly.
#   pwsh test/test.ps1 out/Win-Dev-Cleaner.exe              all parts
#   pwsh test/test.ps1 out/Win-Dev-Cleaner.exe defaults     one part
param([Parameter(Mandatory)][string]$App, [string]$Part = '')
$ErrorActionPreference = 'Stop'
$App = (Resolve-Path -LiteralPath $App).Path

if (-not $Part) {
    $shares = [math]::Clamp([Environment]::ProcessorCount - 1, 2, 8)
    $parts = @('defaults', 'everything', 'other', 'linux') + (1..$shares | ForEach-Object { "lines $_/$shares" })
    $folder = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) "win-dev-cleaner-results-$PID")).FullName; $clock = [Diagnostics.Stopwatch]::StartNew()
    function Start-Part([string]$n) { $file = Join-Path $folder ($n -replace '[ /]', '-'); $run = Start-Process pwsh -ArgumentList '-NoProfile', '-File', "`"$PSCommandPath`"", "`"$App`"", "`"$n`"" -RedirectStandardOutput $file -NoNewWindow -PassThru; [void]$run.Handle; [pscustomobject]@{ Name = $n; File = $file; Run = $run } }
    $runs = @(Start-Part 'keys'); $runs[0].Run.WaitForExit(); $runs += foreach ($n in $parts) { Start-Part $n }
    foreach ($x in $runs) { $x.Run.WaitForExit(); Write-Host ([IO.File]::ReadAllText($x.File).TrimEnd()) }
    . "$PSScriptRoot\fake-pc.ps1"; foreach ($x in $runs) { Remove-Entries "$($x.Run.Id)" }       # in case a part stopped before it could clean up
    $bad = @($runs | Where-Object { $_.Run.ExitCode -ne 0 }); [IO.Directory]::Delete($folder, $true)
    Write-Host "`n$(if ($bad) { "FAILED: $($bad.Name -join ', ')" } else { 'All checks passed' }), $([math]::Round($clock.Elapsed.TotalSeconds)) seconds"; exit $(if ($bad) { 1 } else { 0 })
}

$base = Join-Path ([IO.Path]::GetTempPath()) "win-dev-cleaner-test-$PID"
. "$PSScriptRoot\fake-pc.ps1"

$entries = 'entry', 'variable'; $gone = 'login', 'cookies', 'browserlogin', 'browseraccount', 'browserhistory', 'chat', 'copy', 'log', 'aiderchat', 'cache', 'toolunused', 'sshopen', 'editorlogin', 'editor', 'command', 'prompt', 'screen',
    'linuxlogin', 'linuxprompt', 'linuxcommand', 'linuxsshopen', 'week' + $entries

# The line of the list that a thing belongs to
function Get-Line($t) {
    switch -Regex ($t.Kind) {
        '^(prompt|linuxprompt|aiderchat)$' { "$($t.Tool) prompts" } '^chat$' { "$($t.Tool) sessions" } '^copy$' { "$($t.Tool) file history" } '^log$' { "$($t.Tool) logs" } '^editor$' { "$($t.Tool) terminal" }
        '^keep$' { '' } default { $t.Tool }
    }
}
function Test-Asked($p, [string[]]$want) { $asked = if (Test-Path -LiteralPath $p.Asked) { [IO.File]::ReadAllLines($p.Asked).Trim() } else { @() }; Check "the tools were asked for: $($asked -join ', ')" ((($asked | Sort-Object) -join '|') -eq (($want | Sort-Object) -join '|')) }
function Test-Log($p, $run) {
    $log = if (Test-Path -LiteralPath $p.Log) { [IO.File]::ReadAllText($p.Log) } else { '' }
    Check 'the log is complete' ($log -match 'This will be cleaned' -and $log -match 'uv cache\s+\.\.\.' -and $log -match 'Checking again' -and $log -match 'Done\. Freed' -and $run.Text -match 'Log: ')
    Check 'the log contains no key' (-not ($secrets | Where-Object { $log.Contains($_) })); Check 'the log contains nothing that was typed or removed' ($log -cnotmatch 'KEEP|plain prompt|typed-by-mistake|old screen'); Check 'the log does not grow for ever' ($log.Length -lt 200KB)
}

try {
    # People download only this one file, so it has to work without anything else that was built next to it.
    $App = (Copy-Item -LiteralPath $App -Destination ([IO.Directory]::CreateDirectory("$base\app").FullName) -PassThru).FullName
    if ((Start-App (New-PC 'empty-first') @() '--list').Text -match '\(Linux\)') { throw 'test mode is not active in this app' }      # otherwise it would look into the real Linux of this computer
    $user = Start-Process pwsh -ArgumentList '-NoProfile', '-Command', "Start-Sleep 600 # inuse$PID" -PassThru -WindowStyle Hidden       # "uses" one of the npx packages
    $p = $null; $clock = [Diagnostics.Stopwatch]::StartNew()

    switch -Regex ($Part) {
        '^defaults$' {      # the keys 1 and 2: all logins and keys, all free space, every line at its first careful option
            $p = New-PC 'defaults'; $lock = [IO.File]::Open("$($p.Temp)\locked.tmp", 'Open', 'Read', 'None'); New-File $p.Log ('old log ' * 150KB)
            $run = Start-App $p 'logins', 'space', 'typed-by-mistake', '', 'typed-by-mistake', 'DELETE'; $lock.Close()
            Check "exit code 0 (got $($run.Code))" ($run.Code -eq 0); Check 'no step reported a problem' ($run.Text -notmatch 'problem:')
            $withLogin = @($p.Things | Where-Object { $_.Kind -in 'login', 'entry', 'cookies', 'editorlogin' }).Tool | Sort-Object -Unique
            foreach ($t in $p.Things) { Test-Thing $t ($t.Tool -ne 'pwsh' -and ($t.Kind -in $gone -or ($t.Kind -eq 'api' -and $t.Tool -notin $withLogin))) }
            Test-Chat $p; Test-Log $p $run
            Test-Asked $p 'npm cache verify', 'uv cache prune', 'pnpm store prune', 'conda clean --tarballs --index-cache --yes', 'docker builder prune --all --force'
            Check 'the link to a moved cache is kept' (Test-Path -LiteralPath "$($p.Local)\pip\cache\selfcheck")
            Check 'the open editor is reported' ($run.Text -match 'pwsh terminal\s+only with a key: is open, skipped' -and $run.Text -match 'pwsh\s+sign out: is open')
            $left = @($run.Text -split "`n" -match 'still there'); Check "the check at the end sees the open editor, and nothing else: $($left -join ' ')" ($left.Count -eq 2 -and -not ($left -notmatch '^\s+pwsh'))
            Check 'every program that nobody knows has a line' ($run.Text -match 'FreshTool\s+only list them' -and $run.Text -match 'new-agent logs\s+cover the keys: covered 4 keys' -and $run.Text -match 'Super Browser\s+sign out: signed out')
            Check 'files are listed without changing them' ($run.Text -match '\.env files\s+only list them: nothing changed, [23] files' -and $run.Text -match 'projects\\web\\\.env')
        }

        '^everything$' {    # every line at its last option
            $p = New-PC 'everything'; $lock = [IO.File]::Open("$($p.Temp)\locked.tmp", 'Open', 'Read', 'None'); $run = Start-App $p 'everything', '', 'DELETE'; $lock.Close()
            Check "exit code 0 (got $($run.Code))" ($run.Code -eq 0); Check 'no step reported a problem' ($run.Text -notmatch 'problem:')
            foreach ($t in $p.Things) { Test-Thing $t ($t.Kind -notin 'keep', 'locked' -and $t.Tool -ne 'pwsh') $true }
            foreach ($t in $p.Things | Where-Object { $_.Kind -eq 'command' -and $_.File -match '\.(db|sqlite3?)$' }) { Check "only the commands are gone: $($t.File)" ([Files]::Count($t.File, @('KEEP')) -eq 0 -and [Files]::Count($t.File, @('STAY')) -eq 1) }
            Test-Chat $p; Test-Log $p $run
            Test-Asked $p 'npm cache clean --force', 'uv cache clean', 'pnpm store prune', 'conda clean --tarballs --index-cache --yes', 'docker system prune --all --force'
            $left = @([Files]::Search($p.Root, $secrets) | Where-Object { $_ -notlike '*\pwsh\*' }); Check "a thief still finds $($left.Count) of $($secrets.Count) keys:`n    $(($left | Select-Object -First 12) -join "`n    ")" ($left.Count -eq 0)
        }

        '^(lines (\d+)/(\d+)|linux)$' {     # cleans every line on its own. Only the files of this line may change. "linux" does that for the lines that reach into Linux.
            $forLinux = $Part -eq 'linux'; $share, $shares = if ($forLinux) { 1, 1 } else { [int]$Matches[2], [int]$Matches[3] }
            $p = New-PC $(if ($forLinux) { 'linux' } else { 'lines' }) -NoWindows:($forLinux -or $share -ne 1) -NoLinux:(-not $forLinux)
            if ($forLinux -and -not $p.Linux) { Write-Host 'linux: skipped, because this computer has no shell that can play the part of Linux'; break }
            $list = Start-App $p (@(1..400 | ForEach-Object { "$_" }) + 'quit'); $names = @([regex]::Matches($list.Text, '(?m)Selected: (.+?) = [^=\r\n]+?\r?$') | ForEach-Object { $_.Groups[1].Value })
            Check "the list is long enough ($($names.Count))" ($names.Count -gt 180); $done = @{}; $tested = 0
            for ($i = $share - 1; $i -lt $names.Count; $i += $shares) {
                $name = $names[$i]; $line = ($name -split ' > ')[-1]; $group = ($name -split ' > ')[0]
                if ($line -like 'pwsh*') { continue }
                $own = @($p.Things | Where-Object { (Get-Line $_) -eq $line -and (($_.Kind -in 'cache', 'toolunused', 'toolall', 'week', 'day', 'locked') -eq ($group -eq 'Free space')) })
                if ($forLinux -and -not ($own.Kind -like 'linux*')) { continue }
                $before = [Files]::Snapshot($p.Root); $run = Start-App $p "$name = last", '', 'DELETE'; $after = [Files]::Snapshot($p.Root); $tested++
                Check "${name}: exit code 0, no problem" ($run.Code -eq 0 -and $run.Text -notmatch 'problem:' -and $run.Text -match 'Done\. Freed')
                $also = @($p.Things | Where-Object { $_.Also -eq $line })      # files that this line removes although they belong to another line
                $files = @(($own + $also).File | ForEach-Object { $_ -replace '^\\\\\?\\', '' }) + @($own.File | ForEach-Object { "$_.backup", "$_-wal", "$_-shm" }); $changed = @(foreach ($f in $before.Keys) { if ($after[$f] -ne $before[$f]) { $f } }) + @($after.Keys | Where-Object { -not $before.ContainsKey($_) })
                $wrong = @($changed | Where-Object { $_ -notin $files -and $_ -ne $p.Log -and $_ -ne $p.Asked -and $_ -notmatch '\\Temp\\tmp\.' });      # tmp.* are working files of the pretend Linux Check "${name}: changed something else: $(($wrong | Select-Object -First 5) -join ', ')" ($wrong.Count -eq 0)
                foreach ($t in $own) { $done[$t] = $true; Test-Thing $t $true $true }
                foreach ($t in $p.Things) { if (-not $done[$t] -and $t.File -in $files -and $t -notin $also) { Test-Thing $t $false } }      # the same file can belong to two lines
                Check "${name}: something was planted for this line, or it is a tool with a command" ($own.Count -gt 0 -or $line -in 'Docker', 'pnpm packages', 'Conda downloads'); if ($own.Count -and $group -ne 'Free space') { Check "${name}: nothing is left" ($run.Text -match 'Nothing is left of what you selected') }
            }
            Write-Host "$tested lines cleaned one by one"
        }

        '^other$' {
            $p = New-PC 'untouched' -NoLinux; $before = [Files]::Snapshot($p.Root)
            foreach ($try in @{ a = 'none', '' }, @{ a = 'quit' }, @{ a = @() }, @{ a = '', '' }, @{ a = 'everything' }, @{ a = 'everything', '' }, @{ a = 'everything', '', '' }, @{ a = 'everything', '', 'yes', 'y', '' }, @{ a = 'NoSuchThing', 'Chrome = no such option', '' }, @{ a = @(); g = '--list' }, @{ a = @(); g = '--help' }) {
                $run = Start-App $p $try.a $try.g; $after = [Files]::Snapshot($p.Root)
                Check "exit code 0 (got $($run.Code)) with [$($try.a)] $($try.g)" ($run.Code -eq 0); Check "nothing changed with [$($try.a)] $($try.g)" ($after.Count -eq $before.Count -and -not (@($before.Keys | Where-Object { $after[$_] -ne $before[$_] })))
            }
            Check 'no tool was asked to clean' (-not (Test-Path -LiteralPath $p.Asked)); Check 'an unknown name is reported' ((Start-App $p 'NoSuchThing', 'quit').Text -match 'Not in the list'); Check 'a locked line cannot be selected' ((Start-App $p 'Password managers', 'quit').Text -match 'This is locked')
            $list = (Start-App $p @() '--list').Text; foreach ($n in 'Super Browser', 'Firefox 2', 'new-agent logs', 'brandnew', 'FreshTool', 'dotfile', 'SomeApp', 'Codex prompts', 'fish', 'Crypto wallets') { Check "--list shows $n" ($list -match "(?m)^\s+$([regex]::Escape($n))\s") }; Check '--list shows no key' (-not ($secrets | Where-Object { $list.Contains($_) }))

            # an open browser is left alone completely
            $file = "$($p.Roaming)\Mozilla\Firefox\Profiles\p1\parent.lock"; New-File $file ''; $lock = [IO.File]::Open($file, 'Open', 'ReadWrite', 'None'); $run = Start-App $p 'Firefox = everything', '', 'DELETE'; $lock.Close(); [IO.File]::Delete($file)
            Check 'the open browser is reported' ($run.Text -match 'Firefox\s+everything: is still open'); foreach ($t in $p.Things | Where-Object Tool -eq 'Firefox') { Test-Thing $t $false }

            foreach ($server in 'ssh://me@server', 'tcp://10.0.0.5:2376', 'npipe:////server/pipe/docker_engine') { $run = Start-App $p 'Free space > Docker = 3', '', 'DELETE' -Docker $server; Check "Docker on another computer is left alone: $server" ($run.Text -match 'Not in the list' -and -not (Test-Path -LiteralPath $p.Asked)) }

            Remove-Entries; $p = New-PC 'empty'; $run = Start-App $p 'everything', '', 'DELETE'; Check "a PC with none of these programs (exit code $($run.Code))" ($run.Code -eq 0 -and $run.Text -match 'Temp files\s+older than 1 day: removed 0 MB' -and $run.Text -notmatch 'problem:|sign out|npm|Docker')
            New-File "$($p.Home)\.npmrc" "//registry.npmjs.org/:_authToken=$(New-Secret)"; Remove-Item -LiteralPath "$($p.Local)\Win-Dev-Cleaner" -Recurse; New-File "$($p.Local)\Win-Dev-Cleaner" 'This file is in the way, so the log cannot be saved. The app must work anyway.'
            $run = Start-App $p 'npm', '', ''; Check 'it works without a log, and does not claim that there is one' ($run.Text -match 'Done\. Freed' -and $run.Text -notmatch 'Log: ' -and $run.Text -match 'npm\s+sign out: removed')
        }

        '^keys$' {      # presses real keys in a real terminal
            Add-Type -Path "$PSScriptRoot\Terminal.cs"
            $p = New-PC 'keys' -NoWindows -NoLinux; $x = [Terminal]::new("`"$App`"", 120, 30, (Get-Variables $p))
            function Sees([string]$pattern) { [bool]($x.Rows -match $pattern) }
            function Soon([scriptblock]$is, [int]$seconds = 20) { for ($end = [DateTime]::UtcNow.AddSeconds($seconds); [DateTime]::UtcNow -lt $end; Start-Sleep -Milliseconds 50) { if (& $is) { return $true } }; [bool](& $is) }      # a slow computer needs a moment to draw
            function Last { $x.Rows | Where-Object { $_ } | Select-Object -Last 1 }
            # What the app does next is the proof that it is back in its list. What the screen shows is only written down, because old versions of Windows draw it in another way.
            function Note([string]$what) { Write-Host "  note: $what. The next check shows whether the app works anyway. The screen was:`n$(($x.Rows | Where-Object { $_ }) -join "`n")`n  and the last text from the app: $($x.Raw)" }
            function After([string]$start, [string]$pattern) { $rows = $x.Rows; $at = -1; for ($i = 0; $i -lt $rows.Count; $i++) { if ($rows[$i] -match $start) { $at = $i } }; $at -ge 0 -and [bool]($rows[$at..($rows.Count - 1)] -match $pattern) }      # only what came after the last line with $start
            function Row([string]$name) { $x.Rows | Where-Object { $_ -match "^\s*\d+ .{3} $([regex]::Escape($name)) " } | Select-Object -First 1 }
            try {
                Check 'the list opens' ($x.WaitFor('What should be cleaned', 120)); [void]$x.WaitFor('(?s)^((?!Still searching).)*$', 60)
                Check 'nothing is selected at the start' (Soon { (Sees 'Nothing selected yet') -and -not (Sees '\[\*\]') }); Check 'the first line is the current one, with its description' (Soon { $x.Rows[2] -match '\[ \] Browsers' -and (Sees 'old copies of the') })
                $x.Press('Space'); Check 'Space selects' (Soon { (Row 'Chrome') -match '\[\*\] Chrome\s+. sign out .' }); Check 'and shows how many are selected' (Soon { Sees 'Selected: 1 of \d+' })
                $x.Press('Right', 'Right'); Check 'the right arrow goes to the last option' (Soon { (Row 'Chrome') -match '. everything .' }); Check 'what cannot be restored is counted' (Soon { Sees '1 cannot be restored' }); Check 'and explained' (Soon { ($x.Rows -join ' ') -match 'Saved passwords cannot be' })
                $x.Press('Right'); Check 'after the last option comes the first' (Soon { (Row 'Chrome') -match '. cache only .' }); $x.Press('Left', 'Left'); Check 'the left arrow goes back' (Soon { (Row 'Chrome') -match '. sign out \+ passwords .' })
                $x.Press('Space'); Check 'Space takes it out again' (Soon { (Row 'Chrome') -match '\[ \]' })
                $x.Press('Up', 'Up', 'Space', 'Right'); Check 'a heading selects all its lines and changes their option' (Soon { $x.Rows[2] -match '\[\*\] Browsers' -and (Row 'Chrome') -match '\[\*\].*everything' -and (Row 'Super Browser') -match '\[\*\].*everything' })
                $x.Press('n'); Check 'N selects nothing' (Soon { Sees 'Nothing selected yet' }); $x.Press('2'); Check '2 selects the free space and the caches of browsers' (Soon { (Row 'Chrome') -match '\[\*\].*cache only' -and (Sees 'Frees about') })
                $x.Press('1'); Check '1 selects all logins and keys' (Soon { (Row 'Chrome') -match '\[\*\].*sign out' }); $x.Press('n', 'End'); Check 'End goes to the last line, which is locked' (Soon { ($x.Rows -join ' ') -match 'never removed' }); $x.Press('Space'); Check 'a locked line says so' (Soon { Sees 'locked and cannot be selected' })
                $x.Press('Enter'); Check 'Enter without a selection does nothing' (Soon { Sees 'Select at least one line' }); $x.Press('Home', 'Down', 'Space', 'Enter')
                Check 'the overview comes, on the normal page of the terminal' ($x.WaitFor('Please check your selection', 60) -and ($x.PageChanges % 2) -eq 0); $x.Press('Esc'); if (-not $x.WaitFor('What should be cleaned', 30)) { Note 'after Esc the list was not seen within 30 seconds' }
                $x.Press('Left', 'Enter'); Check 'Esc went back to the list with the selection, and without anything red Enter is enough' (Soon { (Last) -match 'Press Enter to start' -and (After 'Please check your selection' 'Chrome\s+cache only') } 90); $x.Press('Enter'); Check 'it cleans and checks' ($x.WaitForLast('Press Enter to look again', 180) -and (After 'Cleaning \(' 'Nothing is left of what you selected'))
                foreach ($t in $p.Things | Where-Object { $_.Tool -eq 'Chrome' }) { Test-Thing $t ($t.Kind -eq 'browsercache') }
                $x.Press('Enter'); if (-not $x.WaitFor('What should be cleaned', 120)) { Note 'after Enter the new list was not seen within 2 minutes' }
                $x.Press('Down', 'Up', 'Space', 'Right', 'Right', 'Enter'); Check 'Enter looked again, and red lines need a word' (Soon { (Last) -match 'Type DELETE' -and (After 'Please check your selection' 'Chrome\s+everything') } 90)
                $x.Press('delet', 'Back', 'te', 'Enter'); Check 'typed text can be corrected, and it cleans' ($x.WaitForLast('Press Enter to look again', 180) -and (After 'Cleaning \(' 'Nothing is left of what you selected')); foreach ($t in $p.Things | Where-Object { $_.Tool -eq 'Chrome' -and $_.Kind -ne 'keep' }) { Test-Thing $t $true $true }
                $x.Press('Esc'); $code = $x.Exit(30); Check "Esc closes the app (exit code $code)" ($code -eq 0)
            } finally { if ($script:failed) { Write-Host (($x.Rows | Where-Object { $_ }) -join "`n") }; $x.Dispose() }
            foreach ($size in @(80, 25), @(60, 15), @(200, 60)) {
                $x = [Terminal]::new("`"$App`"", $size[0], $size[1], (Get-Variables $p))
                try { Check "a window of $($size -join ' x ')" ($x.WaitFor('What should be', 120) -and $x.WaitFor('Enter start', 60)); $x.Press('Down', 'Down', 'PageDown', 'End', 'Home'); Check "the list fits, $($size -join ' x ')" (Soon { $x.Rows[0] -match 'WIN DEV CLEANER' -and $x.Rows[-1] -match 'Esc close' -and $x.Rows[2] -match 'Browsers' }); $x.Press('Ctrl+C'); $code = $x.Exit(30); Check "Ctrl+C closes the app (exit code $code)" ($code -eq 0) }
                finally { $x.Dispose() }
            }
        }
        default { throw "there is no part called $Part" }
    }
    Write-Host "$Part`: $(if ($script:failed) { "$($script:failed) checks FAILED" } else { 'passed' }) after $([math]::Round($clock.Elapsed.TotalSeconds)) s"
    if ($script:failed) { if ($run) { Write-Host "Output of the last run:`n$(($run.Text -split "`n" | Select-Object -Last 60) -join "`n")" }; exit 1 }
} catch {
    Write-Host "$Part`: the test itself stopped: $_ (line $($_.InvocationInfo.ScriptLineNumber) of $(Split-Path $_.InvocationInfo.ScriptName -Leaf))" -ForegroundColor Red; exit 1
} finally {
    if ($user) { $user | Stop-Process -Force -ErrorAction Ignore }; Remove-Entries
    if (Test-Path -LiteralPath $base) {
        Get-ChildItem -LiteralPath $base -Recurse -Directory -Force | Where-Object LinkType | ForEach-Object { [IO.Directory]::Delete($_.FullName) }
        try { [IO.Directory]::Delete("\\?\$base", $true) } catch { }
    }
}
