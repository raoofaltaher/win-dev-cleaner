#requires -Version 7
# Tests Win-Dev-Cleaner.exe on a fake Windows profile with fake tools. Nothing of the real user is touched.
#   pwsh test/test.ps1 out/Win-Dev-Cleaner.exe
param([Parameter(Mandatory)][string]$App)
$ErrorActionPreference = 'Stop'

$App = (Resolve-Path -LiteralPath $App).Path
$base = Join-Path ([IO.Path]::GetTempPath()) "win-dev-cleaner-test-$PID"
$script:failed = 0
function Check([string]$what, [bool]$ok) { if (-not $ok) { $script:failed++; Write-Host "  FAILED: $what" -ForegroundColor Red } }

Add-Type -Namespace Test -Name Sqlite -MemberDefinition @'
[DllImport("winsqlite3")] public static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
[DllImport("winsqlite3")] public static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr a, IntPtr b, IntPtr c);
[DllImport("winsqlite3")] public static extern int sqlite3_changes(IntPtr db);
[DllImport("winsqlite3")] public static extern int sqlite3_close(IntPtr db);
'@
function Sql([string]$file, [string]$sql) {     # returns the number of changed rows
    $db = [IntPtr]::Zero; $text = { param($s) [Text.Encoding]::UTF8.GetBytes("$s`0") }
    [void][Test.Sqlite]::sqlite3_open_v2((& $text $file), [ref]$db, 6, 0)
    $code = [Test.Sqlite]::sqlite3_exec($db, (& $text $sql), 0, 0, 0); $n = [Test.Sqlite]::sqlite3_changes($db)
    [void][Test.Sqlite]::sqlite3_close($db)
    if ($code) { throw "SQL error $code in $file" }; $n
}
function New-File([string]$path, [string]$text) { [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)); [IO.File]::WriteAllText($path, $text) }

. "$PSScriptRoot\logins.ps1"

# Builds the fake profile. GONE = must disappear, STAY = must not change, PASSWORD = only after typing DELETE.
function New-Profile([string]$name) {
    $root = "$base\$name"; $h = "$root\Users\Me"; $r = "$h\AppData\Roaming"; $l = "$h\AppData\Local"; $t = "$l\Temp"
    [void][IO.Directory]::CreateDirectory($t); [void][IO.Directory]::CreateDirectory($r); [void][IO.Directory]::CreateDirectory("$root\tools")
    $p = @{ Root = $root; Home = $h; Roaming = $r; Local = $l; Temp = $t; Log = "$l\Win-Dev-Cleaner\log.txt"; Gone = @(); Stay = @(); Password = @(); Databases = @(); Prompts = @() }
    if ($name -like 'empty*') { return $p }

    $chrome = "$l\Google\Chrome\User Data"; $opera = "$r\Opera Software\Opera Stable"; $fire = "$r\Mozilla\Firefox"; $wt = "$l\Packages\Microsoft.WindowsTerminal_x\LocalState"
    $p.Gone = "$r\Microsoft\Windows\PowerShell\PSReadLine\ConsoleHost_history.txt", "$h\.bash_history", "$h\.python_history", "$h\.newtool_history", "$h\.bash_history-01234.tmp", "$h\custom\hist.txt",
        "$h\.ipython\profile_default\history.sqlite", "$r\nushell\history.txt", "$l\clink\clink_history", "$wt\buffer_1.txt", "$wt\elevated_2.txt",
        "$l\NuGet\v3-cache\a\b.nupkg", "$l\pip\cache\http-v2\a\b", "$l\pip\cache\wheels\c",
        "$chrome\Default\Network\Cookies", "$chrome\Profile 1\Network\Cookies", "$chrome\Default\Local Storage\leveldb\1.ldb", "$chrome\Default\IndexedDB\https_site_0.indexeddb.leveldb\a", "$chrome\Default\Service Worker\CacheStorage\a", "$chrome\Default\Network\Device Bound Sessions", "$chrome\Default\Vpn Tokens",
        "$opera\Network\Cookies", "$fire\Profiles\p1\cookies.sqlite", "$fire\Profiles\p1\storage\default\https+++site\a"
    $p.Caches = "$chrome\Default\Cache\Cache_Data\a", "$chrome\Profile 1\Code Cache\js\a", "$chrome\Default\Shared Dictionary\cache\a", "$chrome\GrShaderCache\a", "$chrome\component_crx_cache\a",
        "$opera\GPUCache\a", "$l\Opera Software\Opera Stable\Cache\Cache_Data\a", "$l\Mozilla\Firefox\Profiles\p1\cache2\a", "$l\Mozilla\Firefox\Profiles\p1\startupCache\a"
    $p.Gone += $p.Caches
    $p.Password = "$chrome\Default\Login Data", "$chrome\Profile 1\Login Data", "$opera\Login Data", "$fire\Profiles\p1\logins.json", "$fire\Profiles\p1\key4.db"
    $p.Stay = "$h\.viminfo", "$h\history.txt", "$h\.sometool\history", "$h\miniconda3\conda-meta\history", "$l\Python\Lib\idlelib\HISTORY.txt", "$r\App\usage-history.json", "$wt\settings.json",
        "$h\.claude\projects\p\session.jsonl", "$h\.codex\sessions\s.jsonl", "$l\pip\cache\something-else\a",
        "$chrome\Default\Bookmarks", "$chrome\Default\History", "$chrome\Default\Sessions\Tabs_1", "$chrome\Default\Local Extension Settings\abc\a", "$chrome\Default\Service Worker\Database\a", "$chrome\Default\Service Worker\ScriptCache\a",
        "$l\Opera Software\Opera Stable\other\a", "$r\Discord\Cache\Cache_Data\a",
        "$chrome\Default\IndexedDB\chrome-extension_abc_0.indexeddb.leveldb\a", "$fire\Profiles\p1\places.sqlite", "$fire\Profiles\p1\storage\default\moz-extension+++abc\a",
        "$r\Discord\Local State", "$r\Thunderbird\Profiles\m\cookies.sqlite", "$r\OtherMail\Profiles\m\cookies.sqlite", "$r\OtherMail\Profiles\m\ImapMail\a",
        "$root\outside\file.txt", "$root\Users\outside.txt"
    foreach ($f in $p.Gone + $p.Password) { New-File $f "GONE one`nGONE two`n" }
    foreach ($f in $p.Stay) { New-File $f "STAY password: x`n" }
    foreach ($f in "$chrome\Local State", "$opera\Local State") { New-File $f '{}' }
    New-File "$fire\profiles.ini" "[Profile0]`nIsRelative=1`nPath=Profiles/p1`n"
    foreach ($m in 'Thunderbird', 'OtherMail') { New-File "$r\$m\profiles.ini" "[Profile0]`nIsRelative=1`nPath=Profiles/m`n" }
    New-File "$h\.bashrc" "export HISTFILE=~/custom/hist.txt`n"; New-File "$h\.zshrc" "HISTFILE=~/../outside.txt`n"
    [void](Sql "$chrome\Default\Web Data" "PRAGMA encoding='UTF-8'; CREATE TABLE token_service(s TEXT, t TEXT); INSERT INTO token_service VALUES('a','ACCOUNTTOKEN'); CREATE TABLE autofill(n TEXT); INSERT INTO autofill VALUES('x');")

    # a path longer than 260 characters, and a link that leads out of the cache
    $long = "\\?\$l\pip\cache\wheels\" + ((1..8 | ForEach-Object { 'folder-with-a-long-name-' + $_ + ('x' * 20) }) -join '\'); New-File "$long\deep.txt" 'GONE'; $p.Gone += "$long\deep.txt"
    [void](New-Item -ItemType Junction -Path "$l\pip\cache\http-v2\link" -Target "$root\outside")
    # a cache that was moved to another place with a link: its content goes, the link stays
    New-File "$root\moved\a" 'GONE'; $p.Gone += "$root\moved\a"; [void](New-Item -ItemType Junction -Path "$l\pip\cache\selfcheck" -Target "$root\moved")

    # Temp: only files that are old in every way. "unpacked" has an old date but arrived today.
    $old = [DateTime]::Now.AddDays(-10)
    foreach ($f in 'old.tmp', 'sub\old.tmp', 'unpacked.tmp', 'locked.tmp', 'new.tmp') { New-File "$t\$f" 'x' }
    foreach ($f in 'old.tmp', 'sub\old.tmp', 'unpacked.tmp', 'locked.tmp') { [IO.File]::SetLastWriteTime("$t\$f", $old) }
    foreach ($f in 'old.tmp', 'sub\old.tmp', 'locked.tmp') { [IO.File]::SetCreationTime("$t\$f", $old) }
    [IO.Directory]::SetCreationTime("$t\sub", $old); [IO.Directory]::SetLastWriteTime("$t\sub", $old)
    $p.Gone += "$t\old.tmp", "$t\sub\old.tmp"; $p.TempStay = "$t\unpacked.tmp", "$t\locked.tmp", "$t\new.tmp"

    # Editors. One is called pwsh, which is running right now, so it must be skipped as open.
    foreach ($e in 'Code', 'Cursor', 'pwsh') { foreach ($d in "$r\$e\User\globalStorage", "$r\$e\User\workspaceStorage\abc") {
        [void][IO.Directory]::CreateDirectory($d)
        [void](Sql "$d\state.vscdb" "PRAGMA encoding='UTF-8'; CREATE TABLE ItemTable(key TEXT UNIQUE ON CONFLICT REPLACE, value BLOB); INSERT INTO ItemTable VALUES('terminal.history.entries.commands','GONE'),('terminal.integrated.bufferState','$('GONE screen ' * 2000)'),('terminal.integrated.layoutInfo','STAY'),('workbench.x','STAY');")
        if ($d -like '*globalStorage') { [void](Sql "$d\state.vscdb" "INSERT INTO ItemTable VALUES('secret://{x}','GONE'),('cursorAuth/accessToken','GONE');") }
        Copy-Item -LiteralPath "$d\state.vscdb" "$d\state.vscdb.backup"; $p.Databases += "$d\state.vscdb", "$d\state.vscdb.backup" } }

    # AI prompts, with bytes that are not valid UTF-8 and a last line without a line break. The keys are made up.
    $u = [Text.Encoding]::UTF8; $key = 'sk-' + ('a1' * 12)
    $plain = $u.GetBytes("{`"display`":`"plain prompt`"}`r`n"); $odd = [byte[]](0xFF, 0xC3, 0x28, 0x0A); $last = $u.GetBytes('{"display":"last line"}')
    $p.Original = [byte[]]($plain + $u.GetBytes("{`"display`":`"use $key now`"}`n") + $odd + $u.GetBytes("{`"display`":`"my password: x`"}`n") + $last); $p.Filtered = [byte[]]($plain + $odd + $last)
    $p.Prompts = "$h\.claude\history.jsonl", "$h\.codex\history.jsonl", "$h\.local\state\opencode\prompt-history.jsonl", "$h\.ollama\history"
    foreach ($f in $p.Prompts) { New-File $f ''; [IO.File]::WriteAllBytes($f, $p.Original) }
    New-File "$h\.claude\paste-cache\plain.txt" 'an ordinary text'; New-File "$h\.claude\paste-cache\key.txt" 'API_KEY=abc'

    # Fake tools. Docker writes down when it is asked to delete something.
    New-File "$l\uv\cache\a.bin" ('x' * 3MB)
    foreach ($f in 'free1', "inuse$PID", 'left.del-tmp') { New-File "$l\npm-cache\_npx\$f\node_modules\a\b.js" 'x' }
    New-File "$root\tools\npm.cmd" "@echo off`r`nif `"%1`"==`"config`" echo $l\npm-cache`r`nif `"%2`"==`"verify`" echo Content garbage-collected: 3 (3145728 bytes)`r`n"
    New-File "$root\tools\uv.cmd" "@echo off`r`nif `"%2`"==`"dir`" echo $l\uv\cache`r`nif `"%2`"==`"prune`" del `"$l\uv\cache\a.bin`"`r`n"
    if ($name -ne 'caches') { Add-Logins $p }
    New-File "$root\tools\docker.cmd" "@echo off`r`nif `"%1`"==`"context`" echo %FAKE_DOCKER%`r`nif `"%1`"==`"info`" echo 27.0`r`nif `"%2`"==`"df`" echo Images 1.5GB`r`nif `"%2`"==`"prune`" echo Total reclaimed space: 1.5GB& echo x> `"%~dp0prune-was-called`"`r`n"
    return $p
}

function Start-App($p, [string[]]$Answers, [string]$Arguments = '', [string]$Docker = 'npipe:////./pipe/docker_engine') {
    $s = [Diagnostics.ProcessStartInfo]::new($App, $Arguments); $s.UseShellExecute = $false; $s.RedirectStandardInput = $true; $s.RedirectStandardOutput = $true; $s.RedirectStandardError = $true
    $s.Environment.Clear()
    foreach ($e in @{ USERPROFILE = $p.Home; APPDATA = $p.Roaming; LOCALAPPDATA = $p.Local; TEMP = $p.Temp; TMP = $p.Temp; ProgramFiles = "$($p.Root)\Program Files"; PATH = "$($p.Root)\tools"
            SystemRoot = $env:SystemRoot; SystemDrive = $env:SystemDrive; ComSpec = $env:ComSpec; PATHEXT = '.COM;.EXE;.BAT;.CMD'; WINDEVCLEANER_TEST = '1'; FAKE_DOCKER = $Docker }.GetEnumerator()) { $s.Environment[$e.Key] = $e.Value }
    $x = [Diagnostics.Process]::Start($s); $out = $x.StandardOutput.ReadToEndAsync(); $err = $x.StandardError.ReadToEndAsync()
    foreach ($a in $Answers) { $x.StandardInput.WriteLine($a) }; $x.StandardInput.Close()
    if (-not $x.WaitForExit(120000)) { $x.Kill($true); throw 'the app did not finish within 2 minutes' }
    @{ Code = $x.ExitCode; Text = $out.Result + $err.Result }
}
function Get-Snapshot($p) { (Get-ChildItem -LiteralPath $p.Root -Recurse -File -Force | Where-Object Name -ne 'prune-was-called' | ForEach-Object { "$($_.FullName) $((Get-FileHash -LiteralPath $_.FullName).Hash)" } | Sort-Object) -join "`n" }
function Test-Gone([string]$f) { -not [IO.File]::Exists($f) -or [IO.FileInfo]::new($f).Length -eq 0 }

function Test-Result($p, $run, [bool]$all) {
    Check "exit code 0 (got $($run.Code))" ($run.Code -eq 0)
    Check 'no step reported a problem' ($run.Text -notmatch 'problem')
    foreach ($f in $p.Gone) { Check "removed: $f" (Test-Gone $f) }
    foreach ($f in $p.Stay) { Check "kept: $f" ([IO.File]::Exists($f) -and [IO.File]::ReadAllText($f) -eq "STAY password: x`n") }
    Check 'the link to a moved cache is kept' (Test-Path -LiteralPath "$($p.Local)\pip\cache\selfcheck")
    foreach ($f in $p.TempStay) { Check "kept: $f" ([IO.File]::Exists($f)) }
    foreach ($f in $p.Password) { Check "password file, all=${all}: $f" ((Test-Gone $f) -eq $all) }
    foreach ($f in $p.Databases) {
        $open = $f -like '*\pwsh\*'; $raw = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($f))
        Check "terminal text in editor database, open=${open}: $f" ($raw.Contains('GONE') -eq $open)
        Check "settings in editor database: $f" ((Sql $f "UPDATE ItemTable SET value = value WHERE value = 'STAY';") -eq 2)
    }
    Check 'open editor is reported' ($run.Text -match 'pwsh\s+is open, skipped')
    $want = if ($all) { '' } else { [Convert]::ToBase64String($p.Filtered) }
    foreach ($f in $p.Prompts) { Check "prompts, all=${all}: $f" ([Convert]::ToBase64String([IO.File]::ReadAllBytes($f)) -eq $want) }
    Check 'pasted text with a key is removed' (Test-Gone "$($p.Home)\.claude\paste-cache\key.txt")
    Check "ordinary pasted text, all=$all" ((Test-Gone "$($p.Home)\.claude\paste-cache\plain.txt") -eq $all)
    $web = "$($p.Local)\Google\Chrome\User Data\Default\Web Data"
    if ($all) { Check 'autofill is removed' (Test-Gone $web) }
    else { Check 'account token cannot be read any more' (-not [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($web)).Contains('ACCOUNTTOKEN')); Check 'autofill is kept' ((Sql $web 'UPDATE autofill SET n = n;') -eq 1) }
    Check 'npm was cleaned' ($run.Text -match 'npm\s+removed 3 MB')
    Check 'npx: free and left over packages are removed' (-not (Test-Path -LiteralPath "$($p.Local)\npm-cache\_npx\free1") -and -not (Test-Path -LiteralPath "$($p.Local)\npm-cache\_npx\left.del-tmp"))
    Check 'npx: the package in use is kept' (Test-Path -LiteralPath "$($p.Local)\npm-cache\_npx\inuse$PID\node_modules\a\b.js")
    Check 'uv was cleaned' (Test-Gone "$($p.Local)\uv\cache\a.bin")
    Check 'Docker was cleaned' (Test-Path -LiteralPath "$($p.Root)\tools\prune-was-called")

    # The log says what was done, but contains nothing that was removed and nothing that was typed by mistake.
    $log = if (Test-Path -LiteralPath $p.Log) { [IO.File]::ReadAllText($p.Log) } else { '' }
    Check 'the log is complete' ($log -match 'Type 1, 2 or 3: 3' -and $log -match 'uv\s+\.\.\.\r\n.*uv\s+3 MB -> 0 MB' -and $log -match 'Git Bash\s+cleared 6 commands' -and $log -match 'Done\. Freed' -and $run.Text -match 'Log: ')
    Check 'the log contains nothing private' ($log -notmatch 'GONE|ACCOUNTTOKEN|sk-|password: x|plain prompt|ordinary text')
    Check 'the log does not grow for ever' ($log.Length -lt 100KB)
    Test-Logins $p $run $all
    Check 'the check at the end sees the open editor, and nothing else' ($run.Text -match 'Checking again\s+(pwsh\s+still there: .*\s+){2}pwsh\s+still has a command history\s+Never touched' -or -not $all)
}

$user = Start-Process pwsh -ArgumentList '-NoProfile', '-Command', "Start-Sleep 300 # inuse$PID" -PassThru -WindowStyle Hidden     # "uses" the npx package
try {
    # People download only this one file, so it has to work without anything else that was built next to it.
    $App = (Copy-Item -LiteralPath $App -Destination ([IO.Directory]::CreateDirectory("$base\app").FullName) -PassThru).FullName

    # Without test mode the app would also clean the real Linux accounts of this computer.
    if ((Start-App (New-Profile 'empty-first') @() '--list').Text -match '\(Linux\)') { throw 'test mode is not active in this app' }

    # Answers: 1 2 or 3, all or one by one, (browsers), passwords, (tools), what stays signed in, (terminals, prompts), programs the app does not know, chats, caches, Docker, "press Enter when closed"
    Write-Host 'Normal cleaning, passwords kept'
    $p = New-Profile 'normal'; $lock = [IO.File]::Open("$($p.Temp)\locked.tmp", 'Open', 'Read', 'None')
    $run = Start-App $p '3', 'y', '', '', 'n', 'y', 'y', 'y', 'sk-typed-by-mistake'; $lock.Close(); Test-Result $p $run $false; $normal = $run.Text
    Check 'an unexpected answer is hidden in the log' ((Test-Path -LiteralPath $p.Log) -and ($normal = [IO.File]::ReadAllText($p.Log)) -match '\(something else\)')

    Write-Host 'Everything, also passwords and all prompts'
    $p = New-Profile 'everything'; New-File $p.Log ('old log ' * 150KB); $lock = [IO.File]::Open("$($p.Temp)\locked.tmp", 'Open', 'Read', 'None')
    $run = Start-App $p '3', 'n', 'y', 'DELETE', 'y', '', 'y', 'ALL', 'y', 'y', 'y', 'y', ''; $lock.Close(); Test-Result $p $run $true

    Write-Host 'Only caches: nobody is signed out, and an open browser is left alone'
    $p = New-Profile 'caches'; New-File "$($p.Roaming)\Mozilla\Firefox\Profiles\p1\parent.lock" ''; $lock = [IO.File]::Open("$($p.Roaming)\Mozilla\Firefox\Profiles\p1\parent.lock", 'Open', 'ReadWrite', 'None')
    $run = Start-App $p '2', 'y', 'n'; $lock.Close()
    Check "exit code 0 (got $($run.Code))" ($run.Code -eq 0); Check 'the open browser is reported' ($run.Text -match 'Firefox\s+is open, maybe in the background, so its cache stays')
    foreach ($f in $p.Caches) { $open = $f -like '*Firefox*'; Check "cache, browser open=${open}: $f" ((Test-Gone $f) -ne $open) }
    $logins = @($p.Gone | Where-Object { $_ -match '\\(Network\\Cookies|cookies\.sqlite|Local Storage|IndexedDB)' }) + $p.Password; Check 'there are logins to look at' ($logins.Count -ge 10)
    foreach ($f in $logins) { Check "still signed in: $f" (-not (Test-Gone $f)) }

    Write-Host 'Only logins: caches and Docker stay'
    $p = New-Profile 'logins'; $run = Start-App $p '1', 'y', '', 'NoSuchTool, git', 'Git, docker', 'n', 'n', ''
    Check 'a wrong name is asked again' ($run.Text -match 'Not in the list above: NoSuchTool\.'); Check 'Git and Docker stay signed in' ((Test-Path -LiteralPath "$($p.Home)\.git-credentials") -and (Test-Entry 'WinDevCleanerTest/git:x1') -and (Test-Entry 'WinDevCleanerTest/com.docker.x1') -and -not (Test-Entry 'WinDevCleanerTest/gh:x1'))
    Check 'what stays on purpose is not reported as left' ($run.Text -notmatch '(Git|Docker)\s+still there')
    Check "exit code 0 (got $($run.Code))" ($run.Code -eq 0); Check 'caches and Docker stay' ((Test-Path -LiteralPath "$($p.Local)\uv\cache\a.bin") -and -not (Test-Path -LiteralPath "$($p.Root)\tools\prune-was-called"))
    Check 'the chat stays when the answer is no' ([IO.File]::ReadAllText($p.Chat).Contains('ghp_')); Check 'logins are gone' (-not (Test-Path -LiteralPath "$($p.Home)\.aws\credentials"))

    Write-Host 'Answering no, no keyboard, and --list change nothing'
    $p = New-Profile 'untouched'; $before = Get-Snapshot $p
    foreach ($try in @{ a = '3', 'n', 'n', 'n', 'n', 'N', 'n', 'n', 'n', 'n' }, @{ a = '1' }, @{ a = '' }, @{ a = 'y', 'y' }, @{ a = @() }, @{ a = @(); g = '--list' }) {
        $run = Start-App $p $try.a $try.g
        Check "exit code 0 (got $($run.Code))" ($run.Code -eq 0); Check "nothing changed with [$($try.a)] $($try.g)" ((Get-Snapshot $p) -eq $before)
    }
    Check '--list did not ask Docker to delete' (-not (Test-Path -LiteralPath "$($p.Root)\tools\prune-was-called"))

    Write-Host 'Docker that controls another computer is left alone'
    foreach ($server in 'ssh://me@server', 'tcp://10.0.0.5:2376', 'npipe:////server/pipe/docker_engine') {
        $run = Start-App $p @('2', 'n', 'y') -Docker $server
        Check "recognised: $server" ($run.Text -match 'Docker\s+controls another computer'); Check "not cleaned: $server" (-not (Test-Path -LiteralPath "$($p.Root)\tools\prune-was-called"))
    }

    Write-Host 'A PC with none of these programs'
    Remove-TestLogins; $p = New-Profile 'empty'; New-File "$($p.Local)\Win-Dev-Cleaner" 'This file is in the way, so the log cannot be saved. The app must work anyway.'
    $run = Start-App $p '3', 'y', 'y', 'y', 'y', 'y', 'y'; Check 'it does not claim that a log was saved' ($run.Text -match 'Done\. Freed' -and $run.Text -notmatch 'Log: ')
    Check "exit code 0 (got $($run.Code))" ($run.Code -eq 0); Check 'no step reported a problem' ($run.Text -notmatch 'problem')
    foreach ($n in 'uv', 'npm', 'npx', 'NuGet \(\.NET\)', 'pip \(Python\)', 'Docker') { Check "$n is reported as not found" ($run.Text -match "$n\s+not found, will be skipped") }
    foreach ($n in 'Terminals', 'AI prompts', 'Browsers', 'Tools and apps') { Check "$n is reported as nothing found" ($run.Text -match "$n\s+nothing found, will be skipped") }

    if ($script:failed) { Write-Host "`n$($script:failed) checks failed. Output of the first run:`n$normal"; exit 1 }
    Write-Host "`nAll checks passed. This is the log of a run:`n$normal"
} catch {
    Write-Host "The test itself stopped: $_ (line $($_.InvocationInfo.ScriptLineNumber))" -ForegroundColor Red; exit 1
} finally {
    $user | Stop-Process -Force -ErrorAction Ignore; Remove-TestLogins
    if (Test-Path -LiteralPath $base) {
        Get-ChildItem -LiteralPath $base -Recurse -Directory -Force | Where-Object LinkType | ForEach-Object { [IO.Directory]::Delete($_.FullName) }
        [IO.Directory]::Delete("\\?\$base", $true)
    }
}
