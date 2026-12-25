# Used by the tests. Builds a fake PC: a Windows profile with made-up logins, keys, prompts, sessions and caches for every line of
# src/programs.txt, and in places the app has never heard of. Nothing of the real user is touched.

$ErrorActionPreference = 'Stop'
$script:failed = 0
function Check([string]$what, [bool]$ok) { if (-not $ok) { $script:failed++; if ($script:failed -le 40) { Write-Host "  FAILED: $what" -ForegroundColor Red } } }

Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Runtime.InteropServices; using System.Text; using System.Threading.Tasks;
public static class Sqlite {
    [DllImport("winsqlite3")] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3")] static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr a, IntPtr b, IntPtr c);
    [DllImport("winsqlite3")] static extern int sqlite3_changes(IntPtr db);
    [DllImport("winsqlite3")] static extern int sqlite3_close(IntPtr db);
    public static int Run(string file, string sql) {     // returns the number of changed rows
        IntPtr db; sqlite3_open_v2(Encoding.UTF8.GetBytes(file + "\0"), out db, 6, IntPtr.Zero);
        int code = sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + "\0"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero), n = sqlite3_changes(db); sqlite3_close(db);
        if (code != 0) throw new Exception("SQL error " + code + " in " + file); return n;
    }
}
public static class Windows {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct C { public int Flags, Type; public string Target, Comment; public long Written; public int Size; public IntPtr Blob; public int Persist, Count; public IntPtr Attributes; public string Alias, User; }
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredWriteW(ref C c, int flags);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredReadW(string target, int type, int flags, out IntPtr p);
    [DllImport("advapi32", CharSet = CharSet.Unicode)] static extern bool CredDeleteW(string target, int type, int flags);
    [DllImport("advapi32")] static extern void CredFree(IntPtr p);
    public static void Add(string target) { var c = new C { Type = 1, Target = target, User = "me", Persist = 1, Size = 4, Blob = Marshal.AllocHGlobal(4) }; Marshal.WriteInt32(c.Blob, 7); if (!CredWriteW(ref c, 0)) throw new Exception("cannot write " + target + ": " + Marshal.GetLastWin32Error()); Marshal.FreeHGlobal(c.Blob); }
    public static bool Exists(string target) { IntPtr p; if (!CredReadW(target, 1, 0, out p)) return false; CredFree(p); return true; }
    public static void Delete(string target) { CredDeleteW(target, 1, 0); }
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredEnumerateW(string filter, int flags, out int count, out IntPtr list);
    /// Removes every entry whose name starts like this, also after a test that stopped halfway.
    public static int DeleteAll(string start) {
        int count; IntPtr list; if (!CredEnumerateW(start + "*", 0, out count, out list)) return 0;
        var names = new List<string>(); for (int i = 0; i < count; i++) names.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(Marshal.ReadIntPtr(list, i * IntPtr.Size), 8)));
        CredFree(list); foreach (string n in names) CredDeleteW(n, 1, 0); return names.Count;
    }
}
public static class Files {
    static IEnumerable<string> All(string folder) { return Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }); }
    static string Read(string file) { string t = Encoding.Latin1.GetString(File.ReadAllBytes(file)); return t.IndexOf('\0') >= 0 ? t + t.Replace("\0", "") : t; }
    /// The view of a thief: which of these keys are still in any file?
    public static string[] Search(string folder, string[] secrets) {
        var found = new List<string>();
        Parallel.ForEach(All(folder), file => {
            if (new FileInfo(file).Length > 3000000) return;
            string text; try { text = Read(file); } catch (IOException) { return; }
            foreach (string s in secrets) if (text.Contains(s)) lock (found) found.Add(file + "  <-  " + s.Substring(0, Math.Min(7, s.Length)) + "...");
        });
        return found.OrderBy(f => f).ToArray();
    }
    public static int Count(string file, string[] secrets) { if (!File.Exists(file)) return 0; string t = Read(file); return secrets.Count(t.Contains); }
    /// A fingerprint of every file.
    public static Dictionary<string, string> Snapshot(string folder) {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Parallel.ForEach(All(folder), file => { string h; try { using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) h = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(f)); } catch (IOException) { h = "in use"; } lock (all) all[file] = h; });
        return all;
    }
}
'@
function Sql([string]$file, [string]$sql) { [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file)); [Sqlite]::Run($file, $sql) }
function New-File([string]$path, [string]$text) { [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)); [IO.File]::WriteAllText($path, $text) }

# ---------------------------------------------------------------- made-up keys

$number = "$PID"; $testRoot = "HKCU:\Software\WinDevCleanerTest$number"; $testStart = "WinDevCleanerTest$number/"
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

# Prompts or commands, one on each line. KEEP = has no key, so it only goes with "all".
function New-Prompts([string]$file) {
    if ($file -like '*.json') { return "[`n  { `"text`": `"KEEP a plain prompt about tokens and keys`", `"at`": 1 },`n  { `"text`": `"use $(New-Secret 'sk-' 40) now, she said \`"yes\`"`", `"at`": 2 },`n  { `"text`": `"KEEP two`", `"at`": 3 }`n]" }
    "KEEP a plain prompt about tokens and keys`r`nuse $(New-Secret 'sk-' 40) now`nKEEP two`nexport MY_API_KEY=$(New-Secret)`nKEEP the last line has no line break"
}
function New-Chat { "{`"type`":`"user`",`"text`":`"STAY my key is $(New-Secret 'ghp_' 36) and STAY`"}`n{`"text`":`"STAY $(New-Secret 'sk-proj-' 60)`"}`n" }
function New-Env { "# STAY a comment about the API_KEY`nSTAY_NAME=my-project`nOPENAI_API_KEY=$(New-Secret 'sk-proj-' 60)`nDB_PASSWORD=`"$(New-Secret '' 12)`"`nDATABASE_URL=postgres://me:$(New-Secret '' 16)@STAY.example.com/db`nNEXT_PUBLIC_KEY=STAY-is-public-anyway-1234`nPORT=3000 # STAY`nEMPTY_TOKEN=`nCALLBACK_AUTH=https://STAY.example.com/callback`nAPI_KEY_DEEPL=$(New-Secret '' 36 '0123456789abcdef-')`nS3_AWS_ACCESS_KEY_ID=$(New-Secret '' 19)`nSTRIPE_PUBLISHABLE_KEY=pk_STAY_$('a1' * 20)`nOAUTH_CLIENT_ID=STAY-$('0a1b2c3d-' * 4)end`nTOKEN_EXPIRY=STAY$(60 * 60)seconds`n" }

# A private key as ssh-keygen writes it: the beginning says whether it is protected with a password.
function New-SshKey([bool]$hasPassword) {
    $name = if ($hasPassword) { 'aes256-ctr' } else { 'none' }; $bytes = [Text.Encoding]::ASCII.GetBytes("openssh-key-v1`0") + [byte[]](0, 0, 0, $name.Length) + [Text.Encoding]::ASCII.GetBytes($name + (New-Secret '' 60))
    $text = [Convert]::ToBase64String($bytes); $secrets.RemoveAt($secrets.Count - 1); $secrets.Add($text.Substring(40, 40)); "-----BEGIN OPENSSH PRIV$('ATE') KEY-----`n$text`n-----END OPENSSH PRIV$('ATE') KEY-----`n"
}

# ---------------------------------------------------------------- the fake PC

# Everything that is planted is remembered: which line of the list it belongs to, what kind it is, and which keys are in it.
# $also = another line of the list that removes this file as well, for example the line of the cache it lies in.
function Add-Thing($p, [string]$tool, [string]$kind, [string]$file, [scriptblock]$make, [string]$also = '') {
    $from = $secrets.Count; $text = & $make
    if ($text -is [string]) { New-File $file $text }
    $p.Things.Add([pscustomobject]@{ Tool = $tool; Kind = $kind; File = $file; Also = $also; Secrets = @($secrets | Select-Object -Skip $from); Stay = if ($text -is [string]) { [regex]::Matches($text, 'STAY|KEEP|always-auth=true').Count } else { 0 } })
}

function New-Cookies([string]$folder) {
    [void](Sql "$folder\Network\Cookies" "CREATE TABLE cookies(host TEXT, value TEXT); INSERT INTO cookies VALUES('site','$(New-Secret)');")
    New-File "$folder\Preferences" '{"STAY":1}'
}

$tools = @{     # fake tools write down what they were asked to do
    npm    = '@echo off & if "%1"=="config" (echo {L}\npm-cache) else (echo npm %* >> "%~dp0asked.txt" & if "%2"=="verify" (echo Content garbage-collected: 3 (3145728 bytes^)) else (del "{L}\npm-cache\_cacache\used"))'
    uv     = '@echo off & if "%2"=="dir" (echo {L}\uv\cache) else (echo uv %* >> "%~dp0asked.txt" & del "{L}\uv\cache\unused.bin" & if "%2"=="clean" del "{L}\uv\cache\used.bin")'
    pnpm   = '@echo off & echo pnpm %* >> "%~dp0asked.txt"'
    conda  = '@echo off & echo conda %* >> "%~dp0asked.txt"'
    docker = '@echo off & if "%1"=="context" echo %FAKE_DOCKER%
if "%1"=="info" echo 27.0
if "%2"=="df" (echo Images 1.5GB (90%%^) & echo Containers 2MB & echo Local Volumes 9GB & echo Build Cache 512MB)
if "%2"=="prune" (echo docker %* >> "%~dp0asked.txt" & echo Total reclaimed space: 1.5GB)
exit /b 0'
}

function New-PC([string]$name, [switch]$NoWindows, [switch]$NoLinux) {
    $root = "$base\$name"; $h = "$root\Users\Me"; $r = "$h\AppData\Roaming"; $l = "$h\AppData\Local"; $t = "$l\Temp"
    foreach ($f in $t, $r, "$root\tools") { [void][IO.Directory]::CreateDirectory($f) }
    $p = @{ Root = $root; Home = $h; Roaming = $r; Local = $l; Temp = $t; Log = "$l\Win-Dev-Cleaner\log.txt"; Asked = "$root\tools\asked.txt"; Things = [Collections.Generic.List[object]]::new(); Stay = @(); Linux = '' }
    if ($name -like 'empty*') { return $p }
    $secrets.Clear(); Remove-Item $testRoot -Recurse -Force -ErrorAction Ignore

    # ---- every line of the table
    $isFolder = '[\\/](cache|legacy_credentials|auth|oauth|fallback|mcp-oauth-config|mcp-secrets|\.mcp-auth|dpapi_store|keyring|tdata|Signal|\.kimi(-code)?[\\/]credentials|\.openclaw[\\/]credentials)$|(uv|lmstudio|data)[\\/]credentials$'
    foreach ($line in [IO.File]::ReadAllLines("$PSScriptRoot\..\src\programs.txt") | Where-Object { $_.Trim() -and $_ -notmatch '^[#\[]' }) {
        $tool, $action, $where = $line.Split('|', 3).Trim()
        $places = @($where.Split(',').Trim() | ForEach-Object { $_.Replace('*', 'x1') })
        $paths = @($places | ForEach-Object { $_.Replace('~/', "$h/").Replace('%APPDATA%/', "$r/").Replace('%LOCALAPPDATA%/', "$l/").Replace('%ProgramFiles(x86)%/', "$root/Program Files (x86)/").Replace('%STEAM%/', "$root/Program Files (x86)/Steam/").Replace('/', '\') })
        # the lines for "all editors" stand for the fake editor called x1
        $own = if ($where -like '%APPDATA%/`*/User*') { if ($action -in 'chats', 'apikeys' -and $tool -ne 'VS Code and similar') { $tool } else { 'x1' } } else { $tool }
        switch ($action) {
            'delete'   { foreach ($f in $paths) { Add-Thing $p $tool login $(if ($f -match $isFolder) { "$f\sub\x" } else { $f }) { New-Secret } } }
            'keys'     { foreach ($f in $paths) { Add-Thing $p $tool login $f { New-Settings $f } } }
            'apikeys'  { foreach ($f in $paths) { Add-Thing $p $own api $f { New-Settings $f } } }
            'script'   { foreach ($f in $paths) { Add-Thing $p $tool login $f { New-Script } } }
            'block'    { Add-Thing $p $tool login $paths[0].Split('>')[0].Trim() { "`"InstallConfigStore`"`n{`n`t`"Software`"`n`t{`n`t`t`"ConnectCache`"`n`t`t{`n`t`t`t`"1a2b`"`t`t`"$(New-Secret)`"`n`t`t}`n`t`t`"STAY`"`t`t`"STAY`"`n`t}`n}`n" } }
            'session'  { foreach ($f in $paths) { Add-Thing $p $tool login "$f\Network\Cookies" { New-Cookies $f }; Add-Thing $p $tool login "$f\Local Storage\leveldb\1.log" { New-Secret }
                         if ($f -like '*Default') { $up = [IO.Path]::GetDirectoryName($f); New-File "$up\Local State" '{}'; Add-Thing $p $tool login "$up\Snapshots\1.2\Default\Login Data" { New-Secret } } } }
            { $_ -in 'rows', 'commands' } {
                $file, $names = $paths[0].Split('>').Trim()[0], $where.Split('>')[1].Split(',').Trim()
                Add-Thing $p $tool $(if ($action -eq 'rows') { 'login' } else { 'command' }) $file { [void](Sql $file (($names | ForEach-Object { "CREATE TABLE IF NOT EXISTS $_(id TEXT, value TEXT); INSERT INTO $_ VALUES('a','export MY_API_KEY=$(New-Secret)');" + $(if ($action -eq 'commands') { "INSERT INTO $_ VALUES('b','KEEP');" }) }) -join '')); [void](Sql $file "CREATE TABLE settings(t TEXT); INSERT INTO settings VALUES('STAY');") } }
            'typed'    { foreach ($f in $paths) { if ($tool -ne 'fish') { Add-Thing $p $tool command $f { New-Prompts $f } } } }
            'prompts'  { foreach ($f in $paths) {
                             if ($f -like '*paste-cache') { Add-Thing $p $tool prompt "$f\key.txt" { "API_KEY=$(New-Secret)" }; Add-Thing $p $tool prompt "$f\plain.txt" { 'KEEP an ordinary text' } }
                             else { Add-Thing $p $tool prompt $f { New-Prompts $f } } } }
            'chats'    { foreach ($f in $paths) {
                             if ($f -like '*.db') { Add-Thing $p $own chat $f { [void](Sql $f "CREATE TABLE message(id TEXT PRIMARY KEY, data TEXT); INSERT INTO message VALUES('a','$(New-Chat)'),('b','STAY');") } }
                             else { Add-Thing $p $own chat $(if ($f -like '*.md') { $f } else { "$f\x1\x2\session.jsonl" }) { New-Chat } } } }
            'copies'   { foreach ($f in $paths) { Add-Thing $p $own copy "$f\1a2b\x.env" { "STAY=1`nOPENAI_API_KEY=$(New-Secret 'sk-proj-' 80)`n" } } }
            'cache'    { foreach ($f in $paths) { Add-Thing $p $tool cache "$f\a\b.bin" { 'a download' } } }
            'registry' { $key, $values = $where.Split('>').Trim(); $key = "$testRoot\" + $key.Replace('*', 'x1').Replace('/', '\'); [void](New-Item $key -Force); Set-ItemProperty $key 'HostName' 'STAY'
                         foreach ($v in $values.Split(',').Trim()) { Add-Thing $p $tool entry "$key > $v" { Set-ItemProperty $key $v (New-Secret) } } }
            'windows'  { if (-not $NoWindows) { foreach ($n in $places) { Add-Thing $p $tool entry "$testStart$n" { [Windows]::Add("$testStart$n") } } } }
            'keep-windows' { if (-not $NoWindows) { foreach ($n in $places) { Add-Thing $p $tool keep "$testStart$n" { [Windows]::Add("$testStart$n") } } } }
            'keep'     { foreach ($f in $paths) { $f = if ([IO.Path]::GetExtension($f) -and $f -notmatch '\.d$') { $f } else { "$f\my_own_name" }; Add-Thing $p $tool keep $f { "-----BEGIN PRIV$('ATE') KEY-----`nSTAY$('Ab1' * 40)`n-----END PRIV$('ATE') KEY-----`ntoken = STAY`n" } } }
            { $_ -in 'own', 'command', 'folder', 'process', 'name', 'about', 'lost', 'stays', 'why' } { }
            default    { throw "unknown action in programs.txt: $line" }
        }
    }

    # Windows does not care about capitals in names, and programs do not always write them like the table does.
    foreach ($f in "$h\.vault-token", "$h\.pypirc") { [IO.File]::Move($f, (Join-Path ([IO.Path]::GetDirectoryName($f)) ([IO.Path]::GetFileName($f).ToUpper()))) }

    # ---- places that are in no table
    Add-Thing $p brandnew login "$h\.brandnew\auth.json" { New-Settings 'x.json' }                                              # the name of the file says that it is a login
    Add-Thing $p dotfile unknown "$h\.dotfile.json" { "{`"name`":`"STAY`",`"key`":`"$(New-Secret 'ghp_' 36)`"}" }                  # directly in the home folder
    Add-Thing $p FreshTool unknown "$r\FreshTool\Config\config.json" { "{`"server`":`"STAY-1`",`"session`":{`"access_token`":`"$(New-Secret)`"},`"other`":`"$(New-Secret 'ghp_' 36)`"}" }
    Add-Thing $p sharedtool unknown "$h\.local\share\sharedtool\settings.toml" { "name = `"STAY`"`nkey = `"$(New-Secret 'glpat-' 20)`"`n" }
    Add-Thing $p new-agent log "$h\.new-agent\sessions\2027\one.jsonl" { New-Chat }                                              # an AI tool that nobody knows yet
    Add-Thing $p new-agent log "$h\.new-agent\prompt-history.jsonl" { New-Chat }
    Add-Thing $p Codex log "$h\.codex\log\codex-tui.log" { New-Chat }
    Add-Thing $p Deno log "$l\deno\gen\x.jsonl" { New-Chat } 'Deno cache'                                                      # the line of the cache deletes this file after its keys were covered
    # values as other programs write them: "+" and "/" as \u002B and \u002F, and a text inside a text with \u0022 for every quote
    Add-Thing $p EscapedApp unknown "$r\EscapedApp\settings.json" { "{`"Name`":`"STAY`",`"ProtectedToken`":`"$(New-Secret '' 24)\u002F$(New-Secret '' 30)\u002B$(New-Secret '' 40)`",`"Port`":9931}" }
    Add-Thing $p DeepApp unknown "$r\DeepApp\settings.json" { "{`"last`":`"{\`"body\`":\`"{\\\`"api_key\\\`":\\\`"$(New-Secret '' 40)\\\`",\\\`"name\\\`":\\\`"STAY\\\`"}\`"}`",`"path`":`"\/STAY\/folder`",`"access_token`":`"\/$(New-Secret '' 30)`"}" }      # a text inside a text inside a text, and a value that starts with \/
    Add-Thing $p NestedApp unknown "$r\NestedApp\state.json" { "{`"auth`":`"{\u0022access_token\u0022:\u0022$(New-Secret 'ghp_' 36)\u0022,\u0022refresh_token\u0022:\u0022$(New-Secret '' 44)\u0022,\u0022user\u0022:\u0022STAY\u0022}`"}" }
    Add-Thing $p new-agent keep "$h\.new-agent\state.db" { [void](Sql "$h\.new-agent\state.db" "CREATE TABLE a(t TEXT); INSERT INTO a VALUES('STAY ghp_$('Zz9' * 12)');") }     # only listed, because nobody knows what it needs
    Add-Thing $p SomeApp cookies "$l\Packages\9A8B7C6D.SomeApp_1234567890abc\LocalState\EBWebView\Default\Network\Cookies" { New-Cookies "$l\Packages\9A8B7C6D.SomeApp_1234567890abc\LocalState\EBWebView\Default" }
    Add-Thing $p SomeApp keep "$l\Packages\9A8B7C6D.SomeApp_1234567890abc\LocalState\EBWebView\Default\Local Storage\leveldb\1.log" { 'STAY, can be notes' }
    Add-Thing $p electronic cookies "$r\electronic\Network\Cookies" { New-Cookies "$r\electronic" }
    Add-Thing $p electronic unknown "$r\electronic\config.json" { "{`"theme`":`"STAY`",`"apiToken`":`"$(New-Secret 'npm_' 36)`"}" }
    if (-not $NoWindows) { Add-Thing $p 'Other Windows logins' unknownentry "${testStart}NeverHeardOfIt" { [Windows]::Add("${testStart}NeverHeardOfIt") } }
    [void](New-Item "$testRoot\Environment" -Force)
    foreach ($v in 'MY_API_KEY', 'GITHUB_TOKEN', 'DB_PASSWORD') { Add-Thing $p $v variable "$testRoot\Environment > $v" { Set-ItemProperty "$testRoot\Environment" $v (New-Secret) } }
    foreach ($v in @{ EDITOR = 'code'; KEY_FOLDER = 'C:\keys'; SSH_KEY = 'C:\keys\id' }.GetEnumerator()) { Add-Thing $p $v.Key keep "$testRoot\Environment > $($v.Key)" { Set-ItemProperty "$testRoot\Environment" $v.Key $v.Value } }

    # Windows keeps its own keys in these folders. The key in this file would be emptied if the app looked in there.
    foreach ($f in "$r\Microsoft\Protect\S-1-5-21-1\auth.json", "$l\Microsoft\Windows\WebCache\settings.json", "$l\Microsoft\Credentials\token.json") { Add-Thing $p Windows keep $f { "{`"access_token`":`"ghp_STAY$('Zz9' * 11)`"}" } }

    # ---- own files
    Add-Thing $p '.env files' env "$h\projects\web\.env" { New-Env }; Add-Thing $p '.env files' env "$h\projects\web\packages\api\.env.local" { New-Env }
    Add-Thing $p '.env files' keep "$h\projects\web\.env.example" { 'OPENAI_API_KEY=STAY-put-your-key-here-1234567890' }; Add-Thing $p '.env files' keep "$h\projects\web\node_modules\x\.env" { "API_KEY=STAY$('a1' * 12)" }
    New-File "$h\.aider\installs.json" '{}'
    Add-Thing $p Aider prompt "$h\projects\web\.aider.input.history" { "`n# 2027-01-01 10:00:00`n+KEEP one`n`n# 2027-01-01 10:01:00`n+use $(New-Secret 'sk-' 40)`n" }
    Add-Thing $p Aider aiderchat "$h\projects\web\.aider.chat.history.md" { "#### STAY $(New-Secret 'ghp_' 36)`n" }
    Add-Thing $p 'SSH keys' sshopen "$h\.ssh\id_ed25519" { New-SshKey $false }; Add-Thing $p 'SSH keys' ssh "$h\.ssh\work_key" { New-SshKey $true }
    foreach ($f in 'id_ed25519.pub', 'config', 'known_hosts') { Add-Thing $p 'SSH keys' keep "$h\.ssh\$f" { "STAY token = $('Ab1' * 14)" } }

    # ---- browsers: a well-known one, one with the profile in Roaming, one from the Microsoft Store and one that does not exist yet
    $chrome = "$l\Google\Chrome\User Data"; $new = "$l\NeverHeardOf\Super Browser\User Data"; $opera = "$r\Opera Software\Opera Stable"; $fire = "$r\Mozilla\Firefox"; $store = "$l\Packages\Mozilla.Firefox_n80bbvh6b1yt2\LocalCache"
    foreach ($b in @('Chrome', $chrome, "$chrome\Default"), @('Chrome', $chrome, "$chrome\Profile 1"), @('Super Browser', $new, "$new\Default"), @('Opera', $opera, $opera)) {
        $n, $up, $f = $b; New-File "$up\Local State" '{}'
        foreach ($c in 'Cache\Cache_Data\a', 'Code Cache\js\a', 'Shared Dictionary\cache\a') { Add-Thing $p $n browsercache "$f\$c" { 'a picture' } }
        foreach ($c in 'Network\Cookies', 'Local Storage\leveldb\1.ldb', 'IndexedDB\https_site_0.indexeddb.leveldb\a', 'Service Worker\CacheStorage\a', 'Network\Device Bound Sessions', 'Vpn Tokens') { Add-Thing $p $n browserlogin "$f\$c" { New-Secret } }
        foreach ($c in 'Login Data', 'Account Web Data') { Add-Thing $p $n password "$f\$c" { New-Secret } }
        foreach ($c in 'Bookmarks', 'Sessions\Tabs_1', 'Local Extension Settings\abc\a', 'IndexedDB\chrome-extension_abc_0.indexeddb.leveldb\a', 'Service Worker\Database\a', 'Service Worker\ScriptCache\a', 'Preferences') { Add-Thing $p $n keep "$f\$c" { 'STAY password: x' } }
    }
    foreach ($c in 'GrShaderCache\a', 'component_crx_cache\a') { Add-Thing $p Chrome browsercache "$chrome\$c" { 'x' } }
    Add-Thing $p Chrome browserlogin "$chrome\Snapshots\1.2\Default\Login Data" { New-Secret }; Add-Thing $p Chrome browserlogin "$chrome\Guest Profile\Network\Cookies" { New-Secret }
    Add-Thing $p Opera browsercache "$l\Opera Software\Opera Stable\Cache\Cache_Data\a" { 'x' }; Add-Thing $p Opera keep "$l\Opera Software\Opera Stable\other\a" { 'STAY' }
    foreach ($b in @('Firefox', $fire, "$l\Mozilla\Firefox"), @('Firefox 2', "$store\Roaming\Mozilla\Firefox", "$store\Local\Mozilla\Firefox")) {
        $n, $up, $localPart = $b; New-File "$up\profiles.ini" "[Profile0]`nIsRelative=1`nPath=Profiles/p1`n"
        foreach ($c in 'cookies.sqlite', 'storage\default\https+++site\a') { Add-Thing $p $n browserlogin "$up\Profiles\p1\$c" { New-Secret } }
        foreach ($c in 'logins.json', 'key4.db') { Add-Thing $p $n password "$up\Profiles\p1\$c" { New-Secret } }
        foreach ($c in 'cache2\a', 'startupCache\a') { Add-Thing $p $n browsercache "$localPart\Profiles\p1\$c" { 'x' } }
        Add-Thing $p $n keep "$up\Profiles\p1\storage\default\moz-extension+++abc\a" { 'STAY' }
    }
    Add-Thing $p Chrome browseraccount "$chrome\Default\Web Data" { [void](Sql "$chrome\Default\Web Data" "PRAGMA encoding='UTF-8'; CREATE TABLE token_service(s TEXT, t TEXT); INSERT INTO token_service VALUES('a','$(New-Secret)'); CREATE TABLE autofill(n TEXT); INSERT INTO autofill VALUES('STAY');") }
    Add-Thing $p Chrome browserhistory "$chrome\Profile 1\History" { $jwt = "eyJ$(New-Secret '' 30).eyJ$(New-Secret '' 60).$(New-Secret '' 43)"
        [void](Sql "$chrome\Profile 1\History" "CREATE TABLE urls(id INTEGER PRIMARY KEY, url TEXT, title TEXT); INSERT INTO urls VALUES(1,'https://site.com/login?page=STAY&access_token=$(New-Secret)&lang=STAY','STAY'),(2,'https://site.com/$jwt/STAY','STAY'),(3,'https://STAY.com/?q=token','STAY');") }
    foreach ($m in 'OtherMail') { New-File "$r\$m\profiles.ini" "[Profile0]`nIsRelative=1`nPath=Profiles/m`n"; Add-Thing $p $m keep "$r\$m\Profiles\m\cookies.sqlite" { 'STAY' }; Add-Thing $p $m keep "$r\$m\Profiles\m\ImapMail\a" { 'STAY' } }

    # ---- terminals
    foreach ($x in @('Git Bash', "$h\.bash_history"), @('Git Bash', "$h\custom\hist.txt"), @('Python', "$h\.python_history"), @('newtool', "$h\.newtool_history")) { Add-Thing $p $x[0] command $x[1] { New-Prompts $x[1] } }
    Add-Thing $p fish command "$h\.local\share\fish\fish_history" { "- cmd: KEEP one`n  when: 1700000001`n- cmd: export MY_TOKEN=$(New-Secret)`n  when: 1700000002`n  paths:`n    - x`n- cmd: KEEP two`n  when: 1700000003`n" }
    $wt = "$l\Packages\Microsoft.WindowsTerminal_x\LocalState"; foreach ($f in 'buffer_1.txt', 'elevated_2.txt') { Add-Thing $p 'Windows Terminal' screen "$wt\$f" { "the text of an old window $(New-Secret)" } }
    [IO.File]::AppendAllText("$h\.zshrc", "HISTFILE=~/../outside.txt`n"); [IO.File]::AppendAllText("$h\.bashrc", "export HISTFILE=~/custom/hist.txt`n")
    foreach ($f in "$h\.viminfo", "$h\history.txt", "$h\.sometool\history", "$h\miniconda3\conda-meta\history", "$l\Python\Lib\idlelib\HISTORY.txt", "$r\App\usage-history.json", "$wt\settings.json", "$l\pip\cache\something-else\a", "$root\outside\file.txt", "$root\Users\outside.txt", "$l\pypoetry\Cache\virtualenvs\x\a", "$l\deno\location_data\x\a", "$h\.cargo\bin\tool.exe", "$r\Snapshots\of another program") { Add-Thing $p nobody keep $f { "STAY`n" } }

    # Editors. One is called pwsh, which is running right now, so it must be skipped as open.
    foreach ($e in 'Code', 'Cursor', 'pwsh') {
        $n = if ($e -eq 'Code') { 'VS Code' } else { $e }
        foreach ($d in "$r\$e\User\globalStorage", "$r\$e\User\workspaceStorage\abc") {
            Add-Thing $p $n editor "$d\state.vscdb" { [void](Sql "$d\state.vscdb" "PRAGMA encoding='UTF-8'; CREATE TABLE ItemTable(key TEXT UNIQUE ON CONFLICT REPLACE, value BLOB); INSERT INTO ItemTable VALUES('terminal.history.entries.commands','{`"entries`":[{`"key`":`"KEEP one`",`"value`":{`"shellType`":`"pwsh`"}},{`"key`":`"export MY_TOKEN=$(New-Secret)`",`"value`":{`"shellType`":`"pwsh`"}}]}'),('terminal.integrated.bufferState','$("old screen with a password: $(New-Secret) " * 500)'),('terminal.integrated.layoutInfo','STAY'),('workbench.x','STAY');") }
            Copy-Item -LiteralPath "$d\state.vscdb" "$d\state.vscdb.backup" }
        Add-Thing $p $n editorlogin "$r\$e\User\globalStorage\state.vscdb" { $f = "$r\$e\User\globalStorage\state.vscdb"; [void](Sql $f "INSERT INTO ItemTable VALUES('secret://{x}','$(New-Secret)'),('cursorAuth/accessToken','$(New-Secret)');"); Copy-Item -LiteralPath $f "$f.backup" -Force }
    }

    # ---- a saved chat with every kind of key, a picture, and a thought that Claude has signed
    $p.Chat = "$h\.claude\projects\p\keys.jsonl"; $p.Thought = 'ghp_' + ('Th0ught' * 6).Substring(0, 36); $p.Picture = 'iVBORw0KGgo' + ('Ab9+' * 30) + 'AKI' + 'AABCDEFGHIJKLMNOP' + ('xY7/' * 30)
    Add-Thing $p 'Claude Code' chat $p.Chat { $every = @(New-KeyOfEveryKind); $pem = (1..6 | ForEach-Object { New-Secret '' 64 }) -join '\n'
        @("{`"type`":`"user`",`"text`":`"STAY TOKEN=$(New-Secret 'ghp_' 36)\n$(New-Secret 'sk-proj-' 80)\tSTAY`"}", "{`"text`":`"STAY $($every -join ' STAY ')`"}", "{`"type`":`"thinking`",`"thinking`":`"STAY \`"it\`" is $($p.Thought)`",`"signature`":`"STAY`"}",
          "{`"image`":`"$($p.Picture)`"}", "{`"text`":`"{\`"key\`":\`"-----BEGIN PRIV$('ATE') KEY-----\n$pem\`",\`"name\`":\`"STAY\`"}`"}", ('{"text":"STAY -----BEGIN PRIV' + 'ATE KEY----- is how a key starts"}')) -join "`n" }
    $p.ChatLength = [IO.FileInfo]::new($p.Chat).Length

    # ---- space: old temp files, a long path, links, and fake tools
    $old = [DateTime]::Now.AddDays(-10); $yesterday = [DateTime]::Now.AddDays(-2)
    foreach ($x in @('week', 'old.tmp', $old, $old), @('week', 'sub\old.tmp', $old, $old), @('day', 'two-days.tmp', $yesterday, $yesterday), @('keep', 'claude\two-days.tmp', $yesterday, $yesterday), @('keep', 'unpacked.tmp', $old, $null), @('locked', 'locked.tmp', $old, $old), @('keep', 'new.tmp', $null, $null)) {
        $kind, $f, $written, $created = $x; Add-Thing $p 'Temp files' $kind "$t\$f" { 'STAY' }
        if ($written) { [IO.File]::SetLastWriteTime("$t\$f", $written) }; if ($created) { [IO.File]::SetCreationTime("$t\$f", $created) }
    }
    $long = "\\?\$l\pip\cache\wheels\" + ((1..8 | ForEach-Object { 'folder-with-a-long-name-' + $_ + ('x' * 20) }) -join '\'); Add-Thing $p 'pip cache' cache "$long\deep.txt" { 'x' }
    [void](New-Item -ItemType Junction -Path "$l\pip\cache\http-v2\link" -Target "$root\outside")
    Remove-Item -LiteralPath "$l\pip\cache\selfcheck" -Recurse; Add-Thing $p 'pip cache' cache "$root\moved\a" { 'x' }; [void](New-Item -ItemType Junction -Path "$l\pip\cache\selfcheck" -Target "$root\moved")      # moved with a link: the content goes, the link stays
    Add-Thing $p 'uv cache' toolunused "$l\uv\cache\unused.bin" { 'x' * 3MB }; Add-Thing $p 'uv cache' toolall "$l\uv\cache\used.bin" { 'x' }; Add-Thing $p 'npm cache' toolall "$l\npm-cache\_cacache\used" { 'x' }
    foreach ($f in 'free1', 'left.del-tmp') { Add-Thing $p 'npx packages' cache "$l\npm-cache\_npx\$f\node_modules\a\b.js" { 'x' } }; Add-Thing $p 'npx packages' keep "$l\npm-cache\_npx\inuse$PID\node_modules\a\b.js" { 'STAY' }
    foreach ($x in $tools.GetEnumerator()) { New-File "$root\tools\$($x.Key).cmd" ($x.Value.Replace('{L}', $l) -replace "`r?`n", "`r`n") }

    # ---- a Linux system, played by the shell of Git
    $sh = "$env:ProgramFiles\Git\usr\bin\sh.exe"
    if (-not $NoLinux -and (Test-Path -LiteralPath $sh)) {
        $x = "$root\linux\home\me"; $unix = { param($s) '/' + $s.Substring(0, 1).ToLower() + $s.Substring(2).Replace('\', '/') }
        Add-Thing $p npm linuxlogin "$x\.npmrc" { New-Settings 'x' }; Add-Thing $p AWS linuxlogin "$x\.aws\credentials" { New-Secret }; Add-Thing $p Codex linuxapi "$x\.codex\config.toml" { New-Settings 'x' }; Add-Thing $p Codex linuxlogin "$x\.codex\auth.json" { New-Secret }
        Add-Thing $p Codex linuxprompt "$x\.codex\history.jsonl" { New-Prompts 'x' }; Add-Thing $p 'Test (Linux)' linuxcommand "$x\.bash_history" { New-Prompts 'x' }; Add-Thing $p 'Shell start-up files' linuxlogin "$x\.bashrc" { New-Script }
        Add-Thing $p linuxtool linuxlogin "$x\.linuxtool\auth.json" { New-Settings 'x.json' }; Add-Thing $p othertool linuxunknown "$x\.config\othertool\settings.yaml" { "name: STAY`nkey: $(New-Secret 'ghp_' 36)`n" }
        Add-Thing $p '.env files' linuxenv "$x\work\api\.env" { New-Env }; Add-Thing $p 'SSH keys' linuxsshopen "$x\.ssh\id_rsa" { New-SshKey $false }; Add-Thing $p 'GPG keys' keep "$x\.gnupg\private-keys-v1.d\a.key" { 'STAY' }
        New-File "$root\linux\passwd" "me:x:1000:1000::$(& $unix $x):/bin/sh`n"
        New-File "$root\tools\linux.cmd" "@echo off`r`nset PATH=$env:ProgramFiles\Git\usr\bin`r`nset PASSWD=$(& $unix "$root\linux\passwd")`r`nsh.exe %*`r`n"
        $p.Linux = "$root\tools\linux.cmd"
    }
    return $p
}

# ---------------------------------------------------------------- running and checking

function Get-Variables($p, [string]$Docker = 'npipe:////./pipe/docker_engine') {
    $v = [Collections.Generic.Dictionary[string, string]]::new()
    foreach ($e in @{ USERPROFILE = $p.Home; APPDATA = $p.Roaming; LOCALAPPDATA = $p.Local; TEMP = $p.Temp; TMP = $p.Temp; ProgramFiles = "$($p.Root)\Program Files"; PATH = "$($p.Root)\tools"
            SystemRoot = $env:SystemRoot; SystemDrive = $env:SystemDrive; ComSpec = $env:ComSpec; PATHEXT = '.COM;.EXE;.BAT;.CMD'; WINDEVCLEANER_TEST = $number; WINDEVCLEANER_LINUX = $p.Linux; FAKE_DOCKER = $Docker }.GetEnumerator()) { $v[$e.Key] = $e.Value }
    $v
}
function Start-App($p, [string[]]$Answers, [string]$Arguments = '', [string]$Docker = 'npipe:////./pipe/docker_engine') {
    $s = [Diagnostics.ProcessStartInfo]::new($App, $Arguments); $s.UseShellExecute = $false; $s.RedirectStandardInput = $true; $s.RedirectStandardOutput = $true; $s.RedirectStandardError = $true
    $s.Environment.Clear(); foreach ($e in (Get-Variables $p $Docker).GetEnumerator()) { $s.Environment[$e.Key] = $e.Value }
    $x = [Diagnostics.Process]::Start($s); $out = $x.StandardOutput.ReadToEndAsync(); $err = $x.StandardError.ReadToEndAsync()
    try { foreach ($a in $Answers) { $x.StandardInput.WriteLine($a) }; $x.StandardInput.Close() } catch [IO.IOException] { }       # it ended before it read everything
    if (-not $x.WaitForExit(900000)) { $x.Kill($true); throw 'the app did not finish within 15 minutes' }      # the shell that plays Linux can be very slow
    @{ Code = $x.ExitCode; Text = $out.Result + $err.Result }
}

function Test-Entry([string]$name) { if ($name -like 'HKCU:*') { $k, $v = $name -split ' > '; $null -ne (Get-ItemProperty $k -ErrorAction Ignore).$v } else { [Windows]::Exists($name) } }

# Is this thing as it should be? $gone = the keys must be gone, otherwise it must be untouched. The rest of a file always has to stay.
function Test-Thing($thing, [bool]$gone, [bool]$all = $false) {
    $f = $thing.File; $k = $thing.Kind
    if ($k -in 'entry', 'variable', 'unknownentry' -or $f -like 'HKCU:*' -or $f.StartsWith($testStart)) { Check "$(if ($gone) { 'removed' } else { 'kept' }): $f" ((Test-Entry $f) -ne $gone); return }
    if (-not $thing.Secrets) {
        $there = [IO.File]::Exists($f) -and [IO.FileInfo]::new($f).Length -gt 0
        $want = if ($k -eq 'prompt' -and $thing.Stay) { -not $all } else { -not $gone }; Check "$(if ($want) { 'kept' } else { 'removed' }) ($($thing.Tool), $k): $f" ($there -eq $want)
        if ($want -and $k -eq 'keep') { Check "unchanged ($($thing.Tool)): $f" (-not $thing.Stay -or [regex]::Matches([IO.File]::ReadAllText($f), 'STAY').Count -eq $thing.Stay) }
        return
    }
    $left = [Files]::Count($f, $thing.Secrets); Check "$left of $($thing.Secrets.Count) keys left, should be gone=${gone} ($($thing.Tool), $k): $f" ($left -eq $(if ($gone) { 0 } else { $thing.Secrets.Count }))
    if ($k -match 'command|prompt|screen' -and $all) { if ($f -notlike '*.sqlite*' -and $f -notlike '*.db') { Check "empty ($($thing.Tool), $k): $f" (-not [IO.File]::Exists($f) -or [IO.FileInfo]::new($f).Length -eq 0) }; return }
    if ($thing.Stay -and [IO.File]::Exists($f)) {
        $text = [IO.File]::ReadAllText($f); $n = [regex]::Matches($text, 'STAY|KEEP|always-auth=true').Count; Check "the rest stays, $n of $($thing.Stay) ($($thing.Tool), $k): $f" ($n -eq $thing.Stay)
        if ($f -like '*.json') { Check "still valid ($($thing.Tool), $k): $f" ([bool](Test-Json $text -ErrorAction Ignore)) }
    }
}

function Test-Chat($p) {
    $chat = [IO.File]::ReadAllText($p.Chat); Check 'the chat has the same length' ([IO.FileInfo]::new($p.Chat).Length -eq $p.ChatLength)
    foreach ($line in $chat.Split("`n")) { Check "the chat can still be read: $($line.Substring(0, 30))" ([bool](Test-Json $line -ErrorAction Ignore)) }
    Check 'a signed thought and a picture stay as they are' ($chat.Contains($p.Thought) -and $chat.Contains($p.Picture))
}

# Removes the made-up entries of one test run from the registry and the Credential Manager, also when that run stopped halfway.
function Remove-Entries([string]$run = $number) {
    Remove-Item "HKCU:\Software\WinDevCleanerTest$run" -Recurse -Force -ErrorAction Ignore
    [void][Windows]::DeleteAll("WinDevCleanerTest$run/")
}
