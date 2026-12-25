# Used by test.ps1. Plants a fake login for every line of src/logins.txt and in places the app has never heard of.
# Afterwards Find-Secret searches every file of the fake PC for them, like a thief would.

Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Runtime.InteropServices; using System.Text; using System.Threading.Tasks;
public static class TestLogins {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct C { public int Flags, Type; public string Target, Comment; public long Written; public int Size; public IntPtr Blob; public int Persist, Count; public IntPtr Attributes; public string Alias, User; }
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredWriteW(ref C c, int flags);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredReadW(string target, int type, int flags, out IntPtr p);
    [DllImport("advapi32", CharSet = CharSet.Unicode)] static extern bool CredDeleteW(string target, int type, int flags);
    [DllImport("advapi32")] static extern void CredFree(IntPtr p);
    public static void Add(string target) { var c = new C { Type = 1, Target = target, User = "me", Persist = 1, Size = 4, Blob = Marshal.AllocHGlobal(4) }; Marshal.WriteInt32(c.Blob, 7); if (!CredWriteW(ref c, 0)) throw new Exception("cannot write " + target + ": " + Marshal.GetLastWin32Error()); Marshal.FreeHGlobal(c.Blob); }
    public static bool Exists(string target) { IntPtr p; if (!CredReadW(target, 1, 0, out p)) return false; CredFree(p); return true; }
    public static void Delete(string target) { CredDeleteW(target, 1, 0); }
    public static string[] Search(string folder, string[] secrets) {
        var found = new List<string>(); var latin = Encoding.Latin1;
        Parallel.ForEach(Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }), file => {
            if (new FileInfo(file).Length > 2000000) return;
            string text; try { text = latin.GetString(File.ReadAllBytes(file)); } catch (IOException) { return; }
            string wide = text.IndexOf('\0') >= 0 ? text.Replace("\0", "") : null;
            foreach (string s in secrets) if (text.Contains(s) || wide != null && wide.Contains(s)) lock (found) found.Add(file + "  <-  " + s.Substring(0, Math.Min(7, s.Length)) + "...");
        });
        return found.OrderBy(f => f).ToArray();
    }
}
'@

$testRoot = 'HKCU:\Software\WinDevCleanerTest'; $testStart = 'WinDevCleanerTest/'
$dice = [Random]::new($(if ($env:SEED) { [int]$env:SEED } else { 7 })); $abc = 'abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789'
$secrets = [Collections.Generic.List[string]]::new()
function New-Secret([string]$start = '', [int]$length = 40, [string]$from = $abc) { $s = $start + (-join (1..$length | ForEach-Object { $from[$dice.Next($from.Length)] })); $secrets.Add($s); $s }

# One example of every key format, put together at run time, so that this file itself contains no key.
$hex = '0123456789abcdef'; $big = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'
function New-KeyOfEveryKind {
    foreach ($k in 'ghp_ 36', 'gho_ 36', 'ghu_ 36', 'ghs_ 36', 'ghr_ 36', 'github_pat_ 82', 'glpat- 20', 'sk-ant-api03- 95', 'sk-proj- 120', 'sk-or-v1- 64', 'sk-lf- 36', 'sk- 48', 'sk_live_ 24', 'rk_live_ 24', 'AIza 35', 'ya29. 60', '1//0 40',
        'GOCSPX- 28', 'xoxb- 40', 'xapp-1- 40', 'hf_ 34', 'npm_ 36', 'pypi- 80', 'dckr_pat_ 27', 'tvly- 32', 'ctx7sk- 36', 'gsk_ 52', 'xai- 80', 'pplx- 48', 'r8_ 37', 'nvapi- 64', 'lin_api_ 40', 'ntn_ 46', 'figd_ 40', 'PMAK- 59', 'glsa_ 41',
        'dp.pt. 43', 'hvs. 95', 'nfp_ 36', 'vcp_ 56', 'tskey- 40', 'ops_eyJ 120') { New-Secret $k.Split(' ')[0] $k.Split(' ')[1] }
    foreach ($k in 'dop_v1_ 64', 'dapi 32', 'sbp_ 40', 'fc- 32') { New-Secret $k.Split(' ')[0] $k.Split(' ')[1] $hex }
    New-Secret 'AKIA' 16 $big; New-Secret 'ASIA' 16 $big; New-Secret "SG.$(New-Secret '' 22)." 43; New-Secret "eyJ$(New-Secret '' 30).eyJ$(New-Secret '' 60)." 43
}

# A settings file with keys written in every usual way. STAY = has to survive.
function New-Settings([string]$file) {
    $a, $b, $c, $d, $e = 1..5 | ForEach-Object { New-Secret }
    switch -Regex ($file) {
        '\.jsonc?$' { '{ "setting": "STAY-1", "max_tokens": 4096, "tokenizer": "STAY-2",', "  `"access_token`": `"$a`",", "  `"nested`": { `"refreshToken`": `"$b`", `"apiKey`":`"$c`", `"user`": `"STAY-3`", `"Authorization`": `"Bearer $d`" },",
                      "  `"text`": `"{\`"session\`":{\`"accessToken\`":\`"$e\`",\`"name\`":\`"STAY-4\`"}}`",", '  "reference": { "token": "${STAY_5}" } }' -join "`n"; break }
        '\.ya?ml$'  { "setting: STAY-1`ntoken: $a`nhosts:`n  github.com:`n    oauth_token: $b`n    user: STAY-2`n    password: `"$c`"`n    secret: `${STAY_3}`nurl: https://me:$d@STAY-4/`nchannel: https://STAY-5/t/$e/get`n"; break }
        '\.(xml|config)$' { "<configuration><packageSources><add key=`"STAY-1`" value=`"https://STAY-2/index.json`" /></packageSources><my><add key=`"Username`" value=`"STAY-3`" /><add key=`"ClearTextPassword`" value=`"$a`" /></my>",
                      "<apikeys><add key=`"https://STAY-4/`" value=`"$b`" /></apikeys><server><id>STAY-5</id><password>$c</password><Pass encoding=`"base64`">$d</Pass></server><url>https://me:$e@STAY-6/</url></configuration>" -join "`r`n"; break }
        default     { "[section]`r`nsetting = STAY-1`r`ntoken = `"$a`"`r`npassword = $b and more words $c`r`n//registry.STAY-2.org/:_authToken=$d`r`nindex-url = https://me:$e@STAY-3/simple`r`nsecret = `${STAY_4}`r`nalways-auth=true`r`n" }
    }
}

# The start-up file of a shell is a program. Only the keys may go.
function New-Script {
    "# STAY-1`nexport PATH=`"`$PATH:/STAY-2/bin`"`nexport OPENAI_API_KEY=`"$(New-Secret)`"`nGITHUB_TOKEN=$(New-Secret)`nexport SSH_KEY=/home/me/STAY-3/id_ed25519_work`nalias gettoken='STAY-4 print the token of the day'`n" +
    "HISTIGNORE='*[Tt][Oo][Kk][Ee][Nn]*:*STAY-5*'`n`$env:MY_SECRET = `"$(New-Secret)`"`nset -gx MY_TOKEN $(New-Secret)`ncurl -H `"x: $(New-Secret 'ghp_' 36)`" https://STAY-6/`n"
}

function New-Cookies([string]$folder) {
    [void][IO.Directory]::CreateDirectory("$folder\Network"); [void](Sql "$folder\Network\Cookies" "CREATE TABLE cookies(host TEXT, value TEXT); INSERT INTO cookies VALUES('site','$(New-Secret)');")
    New-File "$folder\Preferences" '{"STAY":1}'
}

function Add-Logins($p) {
    $h = $p.Home; $r = $p.Roaming; $l = $p.Local; $p.Settings = @(); $p.Kept = @(); $p.Entries = @(); $p.KeptEntries = @(); $p.Maybe = @(); $p.Tools = @(); $secrets.Clear()
    Remove-Item $testRoot -Recurse -Force -ErrorAction Ignore
    $isFolder = '[\\/](cache|legacy_credentials|auth|fallback|mcp-oauth-config|\.mcp-auth|dpapi_store|keyring)$|(uv|lmstudio|data)[\\/]credentials$'
    foreach ($line in [IO.File]::ReadAllLines("$PSScriptRoot\..\src\logins.txt") | Where-Object { $_.Trim() -and $_ -notmatch '^#' }) {
        $tool, $action, $where = $line.Split('|', 3).Trim(); $p.Tools += $tool
        $places = $where.Split(',').Trim() | ForEach-Object { $_.Replace('*', 'x1') }
        $paths = $places | ForEach-Object { $_.Replace('~/', "$h/").Replace('%APPDATA%/', "$r/").Replace('%LOCALAPPDATA%/', "$l/").Replace('%ProgramFiles(x86)%/', "$($p.Root)/Program Files (x86)/").Replace('/', '\') }
        switch ($action) {
            'delete'   { foreach ($f in $paths) { New-File $(if ($f -match $isFolder) { "$f\sub\x" } else { $f }) (New-Secret) } }
            'keys'     { foreach ($f in $paths) { $text = New-Settings $f; New-File $f $text; $p.Settings += @{ Path = $f; Stay = [regex]::Matches($text, 'STAY|always-auth=true').Count } } }
            'script'   { foreach ($f in $paths) { $text = $(if (Test-Path -LiteralPath $f) { [IO.File]::ReadAllText($f) }) + (New-Script); New-File $f $text; $p.Settings += @{ Path = $f; Stay = [regex]::Matches($text, 'STAY|always-auth=true').Count } } }
            'session'  { foreach ($f in $paths) { New-Cookies $f; New-File "$f\Local Storage\leveldb\1.log" (New-Secret); if ($f -like '*Default') { $up = [IO.Path]::GetDirectoryName($f); New-File "$up\Local State" '{}'; New-File "$up\Snapshots\1.2\Default\Login Data" (New-Secret) } }
                         New-File "$r\Snapshots\of another program" 'STAY'; $p.Kept += "$r\Snapshots\of another program" }
            'rows'     { $file, $tables = $where.Split('>').Trim(); $file = $file.Replace('~/', "$h\").Replace('/', '\'); [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
                         [void](Sql $file (($tables.Split(',').Trim() | ForEach-Object { "CREATE TABLE $_(id TEXT, value TEXT); INSERT INTO $_ VALUES('a','$(New-Secret)');" }) -join '')); [void](Sql $file "CREATE TABLE message(t TEXT); INSERT INTO message VALUES('STAY');"); $p.Rows = $file }
            'registry' { $key, $values = $where.Split('>').Trim(); $key = "$testRoot\" + $key.Replace('*', 'x1').Replace('/', '\'); [void](New-Item $key -Force); Set-ItemProperty $key 'HostName' 'STAY'
                         foreach ($v in $values.Split(',').Trim()) { Set-ItemProperty $key $v (New-Secret); $p.Entries += "$key > $v" } }
            'windows'  { foreach ($t in $places) { [TestLogins]::Add($testStart + $t); $p.Entries += $testStart + $t } }
            'keep-windows' { foreach ($t in $places) { [TestLogins]::Add($testStart + $t); $p.KeptEntries += $testStart + $t } }
            'keep'     { foreach ($f in $paths) { $f = if ([IO.Path]::GetExtension($f) -and $f -notmatch '\.ssh$|\.d$') { $f } else { "$f\my_own_name" }; New-File $f "-----BEGIN PRIV$('ATE') KEY-----`nSTAY$('Ab1' * 40)`n-----END PRIV$('ATE') KEY-----`ntoken = STAY`n"; $p.Kept += $f } }
            default    { throw "unknown action in logins.txt: $line" }
        }
    }
    # places that are in no table
    New-File "$h\.brandnew\auth.json" (New-Settings 'x.json'); $p.Settings += @{ Path = "$h\.brandnew\auth.json"; Stay = 5 }                  # the name of the file says it is a login
    New-File "$r\NewTool\Config\config.json" "{`"server`":`"STAY-1`",`"session`":{`"access_token`":`"$(New-Secret)`"},`"other`":`"$(New-Secret 'ghp_' 36)`"}"; $p.Maybe += "$r\NewTool\Config\config.json"
    [TestLogins]::Add($testStart + 'NeverHeardOfIt'); $p.MaybeEntry = $testStart + 'NeverHeardOfIt'
    New-Cookies "$l\Packages\Some.App_1234567890abc\LocalState\EBWebView\Default"; New-File "$l\Packages\Some.App_1234567890abc\LocalState\EBWebView\Default\Local Storage\leveldb\1.log" 'STAY, can be notes'
    $p.Kept += "$l\Packages\Some.App_1234567890abc\LocalState\EBWebView\Default\Local Storage\leveldb\1.log"
    [void](New-Item "$testRoot\Environment" -Force)
    foreach ($v in 'MY_API_KEY', 'GITHUB_TOKEN', 'DB_PASSWORD') { Set-ItemProperty "$testRoot\Environment" $v (New-Secret); $p.Entries += "$testRoot\Environment > $v" }
    foreach ($v in @{ EDITOR = 'code'; KEY_FOLDER = 'C:\keys'; SSH_KEY = 'C:\keys\id' }.GetEnumerator()) { Set-ItemProperty "$testRoot\Environment" $v.Key $v.Value; $p.KeptEntries += "$testRoot\Environment > $($v.Key)" }

    # browsers: old copies of the profile, the newer password file, and addresses with a token in the history
    $chrome = "$l\Google\Chrome\User Data"; New-File "$chrome\Snapshots\1.2\Default\Login Data" (New-Secret); New-File "$chrome\Guest Profile\Network\Cookies" (New-Secret); New-File "$chrome\Default\Account Web Data" (New-Secret); $p.Password += "$chrome\Default\Account Web Data"
    $jwt = "eyJ$(New-Secret '' 30).eyJ$(New-Secret '' 60).$(New-Secret '' 43)"
    [void](Sql "$chrome\Profile 1\History" "CREATE TABLE urls(id INTEGER PRIMARY KEY, url TEXT, title TEXT); INSERT INTO urls VALUES(1,'https://site.com/login?page=STAY&access_token=$(New-Secret)&lang=STAY','STAY'),(2,'https://site.com/$jwt/STAY','STAY'),(3,'https://STAY.com/?q=token','STAY');"); $p.History = "$chrome\Profile 1\History"

    # a saved chat
    $every = @(New-KeyOfEveryKind); $first = New-Secret 'ghp_' 36; $second = New-Secret 'sk-proj-' 80; $p.Thought = 'ghp_' + ('Th0ught' * 6).Substring(0, 36); $pem = (1..6 | ForEach-Object { New-Secret '' 64 }) -join '\n'
    $p.Picture = 'iVBORw0KGgo' + ('Ab9+' * 30) + 'AKI' + 'AABCDEFGHIJKLMNOP' + ('xY7/' * 30)
    $p.Chat = "$h\.claude\projects\p\keys.jsonl"; New-File $p.Chat (@("{`"type`":`"user`",`"text`":`"STAY TOKEN=$first\n$second\tSTAY`"}", "{`"text`":`"STAY $($every -join ' STAY ')`"}", "{`"type`":`"thinking`",`"thinking`":`"STAY \`"it\`" is $($p.Thought)`",`"signature`":`"STAY`"}",
        "{`"image`":`"$($p.Picture)`"}", "{`"text`":`"{\`"key\`":\`"-----BEGIN PRIV$('ATE') KEY-----\n$pem\`",\`"name\`":\`"STAY\`"}`"}", ('{"text":"STAY -----BEGIN PRIV' + 'ATE KEY----- is how a key starts"}')) -join "`n"); $p.ChatLength = [IO.FileInfo]::new($p.Chat).Length; $p.ChatWords = [regex]::Matches([IO.File]::ReadAllText($p.Chat), 'STAY').Count
    New-File "$r\Code\User\History\1a2b\x.env" "STAY=1`nOPENAI_API_KEY=$(New-Secret 'sk-proj-' 80)`n"
}

function Test-Entry([string]$name) { if ($name -like 'HKCU:*') { $k, $v = $name -split ' > '; $null -ne (Get-ItemProperty $k -ErrorAction Ignore).$v } else { [TestLogins]::Exists($name) } }

function Test-Logins($p, $run, [bool]$maybe) {
    foreach ($s in $p.Settings) {
        $text = [IO.File]::ReadAllText($s.Path); $n = [regex]::Matches($text, 'STAY|always-auth=true').Count
        Check "settings stay ($n of $($s.Stay)): $($s.Path)" ($n -eq $s.Stay)
        if ($s.Path -like '*.json') { Check "still valid: $($s.Path)" ([bool](Test-Json $text -ErrorAction Ignore)) }
    }
    foreach ($f in $p.Kept) { Check "never touched: $f" ([IO.File]::Exists($f) -and [IO.File]::ReadAllText($f) -match 'STAY.*') }
    foreach ($e in $p.Entries) { Check "removed: $e" (-not (Test-Entry $e)) }
    foreach ($e in $p.KeptEntries) { Check "never touched: $e" (Test-Entry $e) }
    Check "a program the app does not know, maybe=$maybe" ((Test-Entry $p.MaybeEntry) -ne $maybe -and [IO.File]::ReadAllText($p.Maybe[0]).Contains('ghp_') -ne $maybe -and [IO.File]::ReadAllText($p.Maybe[0]).Contains('STAY-1'))
    Check 'other rows of the database stay' ((Sql $p.Rows "UPDATE message SET t = t WHERE t = 'STAY';") -eq 1)
    Check 'the history stays, without the tokens' ((Sql $p.History "UPDATE urls SET title = title WHERE url LIKE '%STAY%';") -eq 3)
    $chat = [IO.File]::ReadAllText($p.Chat); Check 'the chat has the same length' ([IO.FileInfo]::new($p.Chat).Length -eq $p.ChatLength)
    foreach ($line in $chat.Split("`n")) { Check "the chat can still be read: $($line.Substring(0, 30))" ([bool](Test-Json $line -ErrorAction Ignore)) }
    Check 'a signed thought and a picture stay as they are' ($chat.Contains($p.Thought) -and $chat.Contains($p.Picture)); Check 'the rest of the chat stays' ([regex]::Matches($chat, 'STAY').Count -eq $p.ChatWords)

    # The view of a thief: is any planted login still in any file?
    $left = @([TestLogins]::Search($p.Root, $secrets) | Where-Object { $maybe -or $_ -notlike '*\NewTool\*' }); if (-not $maybe) { $left = @($left | Where-Object { $_ -notmatch 'Account Web Data' }) }
    Check "a thief still finds $($left.Count) of $($secrets.Count) logins:`n    $(($left | Select-Object -First 12) -join "`n    ")" ($left.Count -eq 0)
    foreach ($t in 'SSH keys', 'Telegram', 'Password managers') { Check "mentioned at the end: $t" ($run.Text -match "Never touched[\s\S]*$t") }
}

function Remove-TestLogins {
    Remove-Item $testRoot -Recurse -Force -ErrorAction Ignore
    foreach ($line in [IO.File]::ReadAllLines("$PSScriptRoot\..\src\logins.txt") | Where-Object { $_ -match '^[^#|]+\|\s*(keep-)?windows\s*\|' }) { foreach ($t in $line.Split('|', 3)[2].Split(',').Trim()) { [TestLogins]::Delete($testStart + $t.Replace('*', 'x1')) } }
    [TestLogins]::Delete($testStart + 'NeverHeardOfIt')
}
