using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WinDevCleaner
{
    /// <summary>
    /// The only place that says what a password, API key or login token looks like.
    /// The rules use simple syntax that grep and sed understand as well, because the same rules run inside Linux.
    /// </summary>
    static class Keys
    {
        // Formats that nothing else has, for example ghp_... for GitHub. "~" stands for a letter, digit, "_" or "-".
        static readonly string Formats = string.Join("|",
            "sk-ant-[a-z]+[0-9]{2}-~{40,}", "sk-(proj|svcacct|admin|or-v1|lf)-~{20,}", "sk-[A-Za-z0-9]{32,}", "sk_(live|test)_[A-Za-z0-9]{20,}", "rk_live_[A-Za-z0-9]{20,}",
            "gh[pousr]_[A-Za-z0-9]{36,}", "github_pat_~{60,}", "gl(pat|oat|oas|rt|dt|ptt|cbt)-~{20,}",
            "(AKIA|ASIA)[A-Z2-7]{16}", "AIza~{35}", "ya29[.]~{30,}", "1//0~{30,}", "GOCSPX-~{20,}", "~{3}8Q[~]~{34}",
            "xox[abeoprs]-~{20,}", "xapp-[0-9]-~{20,}", "hf_[A-Za-z0-9]{30,}", "npm_[A-Za-z0-9]{36}", "pypi-~{50,}", "do[opr]_v1_[a-f0-9]{64}",
            "SG[.]~{20,}[.]~{40,}", "dapi[a-f0-9]{32}", "dckr_(pat|oat)_~{20,}", "sbp_[a-f0-9]{40}", "fc-[a-f0-9]{32}", "tvly-~{20,}", "ctx7sk-~{30,}",
            "gsk_[A-Za-z0-9]{40,}", "xai-[A-Za-z0-9]{40,}", "pplx-[A-Za-z0-9]{40,}", "r8_[A-Za-z0-9]{37}", "nvapi-~{60,}", "lin_api_[A-Za-z0-9]{40}", "ntn_[A-Za-z0-9]{40,}",
            "figd_~{40}", "PMAK-~{50,}", "glsa_~{32,}", "dp[.](pt|st|ct)[.]~{40,}", "hv[sbr][.]~{90,}", "nfp_[A-Za-z0-9]{36}", "vc[pkiar]_~{24,}", "tskey-~{20,}", "ops_eyJ~{100,}",
            "eyJ~{15,}[.]eyJ~{15,}[.]~{16,}").Replace("[~]", "\u0001").Replace("~", "[A-Za-z0-9_-]").Replace("\u0001", "[~]");

        // The end of a name such as "access_token", "apiKey", "GITHUB_PAT" or "_password"
        const string Name = "(token|secret|password|passwd|passphrase|(api|access|auth|secret|session)[_-]?key|access[_-]?key[_-]?id|[\"_]auth|authident|authorization|_pat|connection[_-]?string)";
        const string Is = "[ \t]*[:=][ \t]*";

        /// <summary>
        /// How to empty the keys in a settings file: what to find, and what stays (\1 = the part before the key). One line at a time.
        /// The third part says "I" when capitals do not matter.
        /// Values that start with $, %, { or &lt; are references such as ${TOKEN}, not keys.
        /// </summary>
        public static readonly string[][] Rules =
        {
            new[] { "(" + Name + "\"?" + Is + ")\"[^\"$%{<\\][^\"]*\"", "\\1\"\"", "I" },                                        // "token": "abc"   token = "abc"
            new[] { "(" + Name + "'?" + Is + ")'[^'$%{<][^']*'", "\\1''", "I" },                                                  // token = 'abc'
            new[] { "(" + Name + "[\\]\"" + Is + "[\\]\")[^\"\\]+", "\\1", "I" },                                                 // \"token\":\"abc\" inside another text
            new[] { "^([ \t]*(export[ \t]+|- )?[A-Za-z0-9_.:/@-]*" + Name + Is + ")[^ \t\"'$%{<[].*$", "\\1", "I" },              // token: abc   //registry/:_authToken=abc
            new[] { "(://[^/ \t:@\"']+:)[^/ \t@\"']+@", "\\1@", "" },                                                             // https://user:password@server
            new[] { "(/t/)[A-Za-z0-9-]{20,}(/)", "\\1\\2", "" },                                                                  // conda: https://server/t/token/
            new[] { "(<(password|passphrase|pass|token)( [^>]*)?>)[^<]+", "\\1", "I" },                                           // <password>abc</password>
            new[] { "(key=\"[^\"]*(password|token)\"[ \t]+value=\")[^\"]+", "\\1", "I" },                                         // NuGet: <add key="ClearTextPassword" value="abc" />
            new[] { "(key=\"https?://[^\"]*\"[ \t]+value=\")[^\":]+\"", "\\1\"", "I" },                                          // NuGet: <add key="https://server/" value="abc" />, but not value="https://..."
            new[] { "(" + Formats + ")", "", "" },
        };

        /// <summary>The same for the start-up files of shells. These are programs, so only a long value that looks like a key is emptied.</summary>
        public static readonly string[][] ScriptRules =
        {
            new[] { "^([ \t]*(export[ \t]+|set -gx[ \t]+|[$]env:)?[A-Za-z0-9_]*(KEY|TOKEN|SECRET|PASSWORD|PASSWD|_PAT)[ \t]*[= ][ \t]*[\"']?)[A-Za-z0-9_+][A-Za-z0-9_.+/-]{15,}=*", "\\1", "" },
            new[] { "(" + Formats + ")", "", "" },
        };

        static readonly Regex[] compiledScript = ScriptRules.Select(r => new Regex(r[0], RegexOptions.CultureInvariant)).ToArray();
        static readonly Regex[] compiled = Rules.Select(r => new Regex(r[0].Replace("\\]", "\\\\]"), RegexOptions.CultureInvariant | (r[2] == "I" ? RegexOptions.IgnoreCase : 0))).ToArray();

        // Prompts are normal language. "password: x", "TOKEN=x", "my API key is 1a2b3c", or one of the formats above.
        const string Word = @"((api|access|private|secret|client|license|encryption)[ _-]?key|client[ _-]?secret|token|secret|passw(or)?d|pwd|passphrase|passcode|mot de passe|bearer|authorization)";
        static readonly Regex inPrompt = new Regex(
            Word + @"\\?[""'`]?\s*[:=]" +
            @"|_(KEY|TOKEN|SECRET|PASSWORD|PASS|PAT)\s*=|\$env:\w*(KEY|TOKEN|SECRET|PASS|AUTH)\w*\s*=|(setx|export)\s+\w*(KEY|TOKEN|SECRET|PASSWORD)" +
            "|" + Word + @"\s+(is|est)\s+\S*\d\S*|bearer\s+[A-Za-z0-9._~+/-]{16,}" +
            "|" + Word + @"s?\b.{0,40}?\b(?=[A-Za-z_-]*\d)(?=[\d_-]*[A-Za-z])[A-Za-z0-9_-]{24,}\b" +
            "|(?-i:" + Formats + @"|sk-[A-Za-z0-9_-]{16,})|-----BEGIN [A-Z ]*PRIVATE KEY|://[^/\s:@""\\]+:[^/\s@""\\]+@",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        // Every rule above needs one of these. Looking for them first is much faster than the rules themselves.
        static readonly string[] Hints = { "key", "secret", "token", "passw", "pwd", "pass", "bearer", "authoriz", "_pat", "auth", "BEGIN", "sk-", "8Q~" };

        /// <summary>For text that people typed. Rather one prompt too many than a key that stays.</summary>
        public static bool InPrompt(string text)
        {
            bool mayBe = Hints.Any(h => text.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0) || text.IndexOf("://", StringComparison.Ordinal) >= 0 && text.IndexOf('@') >= 0;
            for (int i = 2; i < text.Length && !mayBe; i++) mayBe = text[i] < 128 && text[i - 1] < 128 && text[i - 2] < 128 && beginning[text[i - 2] << 16 | text[i - 1] << 8 | text[i]];
            return mayBe && inPrompt.IsMatch(text);
        }

        /// <summary>Empties a named block such as "ConnectCache" { ... }, the way Steam writes its settings.</summary>
        public static string EmptyBlock(string text, string name) => Regex.Replace(text, "(\"" + Regex.Escape(name) + "\"\\s*\\{)[^{}\"]*\"[^{}]*(\\})", "$1$2");

        // ---------------------------------------------------------------- .env files of projects

        static readonly Regex envLine = new Regex(@"^([ \t]*(?:export[ \t]+|set[ \t]+)?([A-Za-z0-9_.-]+)[ \t]*=[ \t]*)(""[^""\r\n]*""|'[^'\r\n]*'|[^\s#][^\r\n#]*?)([ \t]*(?:#[^\r\n]*)?\r?)$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
        static readonly Regex isPassword = new Regex("(SECRET|PASSWORD|PASSWD|PASS|PWD|PASSPHRASE|CREDENTIALS?|SECRET_KEY_BASE)(_?[0-9]+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // The word can be at the end (STRIPE_API_KEY), at the beginning (API_KEY_DEEPL) or before "ID" (AWS_ACCESS_KEY_ID).
        static readonly Regex isKey = new Regex("(KEY|TOKEN|PAT|SALT|AUTH|DSN)(_?(ID|[0-9]+))?$|^(API_?KEY|ACCESS_?KEY|SECRET_?KEY|AUTH_?TOKEN|ACCESS_?TOKEN|TOKEN)_|_(API_?KEY|ACCESS_?KEY|SECRET_?KEY|TOKEN|SECRET|PASSWORD)_", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex isPublic = new Regex("PUBLIC|PUBLISHABLE|CLIENT_?ID|TENANT|(^|_)(USER|USERNAME|NAME|EMAIL|REGION|ENDPOINT|URL|HOST|PATH|FILE|DIR|TTL|EXPIR\\w*|ALGORITHM|HEADER|PREFIX|TYPE|MODE|LENGTH)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex isReference = new Regex(@"^([$%{<]|https?://|[A-Za-z]:[\\/]|[./~]|(true|false|null|none|[0-9.]+)$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex inUrl = new Regex(@"(://[^/\s:@""']*:)[^/\s@""'$%{<][^/\s@""']*@", RegexOptions.CultureInvariant);

        /// <summary>Returns the text of an .env file with every key emptied. Names, comments and all other values stay.</summary>
        public static string EmptyEnv(string text)
        {
            text = envLine.Replace(text, m =>
            {
                string name = m.Groups[2].Value, whole = m.Groups[3].Value, value = whole.Trim('"', '\'');
                if (value.Length < 4 || isPublic.IsMatch(name) || isReference.IsMatch(value)) return m.Value;
                bool isSecret = isPassword.IsMatch(name) || isKey.IsMatch(name) && (value.Length >= 16 || value.Any(char.IsDigit) && value.Any(char.IsLetter) && value.Length >= 8);
                return isSecret ? m.Groups[1].Value + (whole[0] == '"' ? "\"\"" : whole[0] == '\'' ? "''" : "") + m.Groups[4].Value : m.Value;
            });
            return EmptyCertain(inUrl.Replace(text, "$1@"));
        }

        static readonly Regex notAKey = new Regex(@"[:=]\s*(null|true|false|none|~|\d+)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Returns the text of a settings file with every key emptied. The same text when there is none.</summary>
        public static string Empty(string text) => Apply(text, Rules, compiled);

        public static string EmptyScript(string text) => Apply(text, ScriptRules, compiledScript);

        static string Apply(string text, string[][] rules, Regex[] regexes)
        {
            var lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string end = lines[i].EndsWith("\r") ? "\r" : "", line = lines[i].Substring(0, lines[i].Length - end.Length);
                if (line.Length < 8 || line.Length < 200 && notAKey.IsMatch(line)) continue;
                if (line.Length > 1000000) line = EmptyCertain(line);
                else for (int r = 0; r < rules.Length; r++) line = regexes[r].Replace(line, rules[r][1].Replace("\\1", "${1}").Replace("\\2", "${2}"));
                lines[i] = line + end;
            }
            return string.Join("\n", lines);
        }

        // ---------------------------------------------------------------- files of programs the app does not know

        /// <summary>Only what is a key without much doubt, because nobody knows what these files are for. Position and length.</summary>
        static List<KeyValuePair<int, int>> Certain(string text)
        {
            var found = new List<KeyValuePair<int, int>>();
            foreach (var key in InChat(Latin1.GetBytes(text), text.Length).Where(k => text[k.Key] != '\n' && text[k.Key] != '\r' && text[k.Key] != '\\').Concat(Named(text)).OrderBy(k => k.Key).ThenByDescending(k => k.Value))
                if (found.Count == 0 || key.Key >= found.Last().Key + found.Last().Value) found.Add(key);        // the same key can be found in both ways
            return found;
        }

        static readonly string[] SureNames = { "token", "secret", "password", "apikey", "api_key", "api-key", "accesskey", "access_key", "access-key" };

        /// <summary>A long random value after a name such as "refresh_token": or API_KEY=</summary>
        static IEnumerable<KeyValuePair<int, int>> Named(string text)
        {
            char[] marks = { ':', '=' };
            bool isInside(char c) => c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_' || c == '.' || c == '+' || c == '/' || c == '=' || c == '-';
            for (int i = text.IndexOfAny(marks); i >= 0; i = text.IndexOfAny(marks, i + 1))
            {
                int end = i, start = i + 1;
                while (end > 0)         // back over spaces and quotes, to the end of the name
                {
                    char c = text[end - 1];
                    if (c == ' ' || c == '\t' || c == '"' || c == '\'' || c == '\\') end--;
                    else if (IsQuote(text, end - 6)) end -= 6;
                    else break;
                }
                if (!SureNames.Any(n => end >= n.Length && string.Compare(text, end - n.Length, n, 0, n.Length, StringComparison.OrdinalIgnoreCase) == 0)) continue;
                while (start < text.Length)     // forward over spaces and quotes, to the start of the value
                {
                    char c = text[start];
                    if (c == ' ' || c == '\t' || c == '"' || c == '\'') start++;
                    else if (IsQuote(text, start)) start += 6;
                    else if (c == '\\')
                    {
                        // A quote inside a text inside a text has several backslashes in front. Any other backslash belongs to the value.
                        int quote = start;
                        while (quote < text.Length && text[quote] == '\\') quote++;
                        if (quote < text.Length && (text[quote] == '"' || text[quote] == '\'')) start = quote + 1; else break;
                    }
                    else break;
                }
                int stop = start;
                while (stop < text.Length)
                {
                    if (isInside(text[stop])) stop++;
                    else if (IsEscape(text, stop) && !IsQuote(text, stop)) stop += 6;
                    else if (text[stop] == '\\' && stop + 1 < text.Length && text[stop + 1] == '/') stop += 2;
                    else break;
                }
                if (stop - start >= 20 && LooksRandom(text.Substring(start, stop - start))) yield return new KeyValuePair<int, int>(start, stop - start);
            }
        }

        /// <summary>Programs can write any character as \u and four digits, for example "+" as \u002B and "/" as \u002F.</summary>
        static bool IsEscape(string text, int at) => at >= 0 && at + 5 < text.Length && text[at] == '\\' && text[at + 1] == 'u'
            && Uri.IsHexDigit(text[at + 2]) && Uri.IsHexDigit(text[at + 3]) && Uri.IsHexDigit(text[at + 4]) && Uri.IsHexDigit(text[at + 5]);

        /// <summary>A quote that is written as \u0022 or \u0027.</summary>
        static bool IsQuote(string text, int at) => IsEscape(text, at) && text[at + 2] == '0' && text[at + 3] == '0' && text[at + 4] == '2' && (text[at + 5] == '2' || text[at + 5] == '7');

        /// <summary>A key mixes letters and digits and uses many different characters. Words, versions and paths do not.</summary>
        static bool LooksRandom(string value) => value.Any(char.IsDigit) && value.Any(char.IsLetter) && value.Distinct().Count() >= 12 && value.Count(c => c == '/') < 3;

        public static bool HasCertain(string text) => Certain(text).Count > 0;

        public static string EmptyCertain(string text)
        {
            // Taking one key away can leave the next part standing right after the name, so this looks again until nothing is found.
            for (int round = 0; round < 20; round++)
            {
                var found = Certain(text);
                if (found.Count == 0) break;
                foreach (var key in Enumerable.Reverse(found)) text = text.Remove(key.Key, key.Value);
            }
            return text;
        }

        // ---------------------------------------------------------------- web addresses

        // A key stands on its own: after a space, a quote, "=", or a line break that is written as \n. Images and signatures are long random text too.
        const string End = "(?![A-Za-z0-9+/=])";
        static readonly Regex certain = new Regex(@"(?<![A-Za-z0-9_+-])(" + Formats + ")(?![A-Za-z0-9+=])", RegexOptions.CultureInvariant | RegexOptions.Compiled);        static readonly Regex inAddress = new Regex(@"([?&#;][A-Za-z0-9_.\[\]-]*(token|secret|password|passwd|jwt|session|session_?id|sid|api_?-?key|ticket|assertion|signature|credential)=)[^&#\s]{8,}",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>A web address without the login tokens in it.</summary>
        public static string EmptyAddress(string address) => certain.Replace(inAddress.Replace(address, "$1"), "");

        // ---------------------------------------------------------------- saved chats, often many gigabytes

        // How the formats above begin. Looking for this first makes the search a hundred times faster.
        static readonly string[] Beginnings = ("sk- sk_live_ sk_test_ rk_live_ ghp_ gho_ ghu_ ghs_ ghr_ github_pat_ glpat- gloat- gloas- glrt- gldt- glptt- glcbt- AKIA ASIA AIza ya29. 1//0 GOCSPX- xoxa- xoxb- xoxe- xoxo- xoxp- xoxr- xoxs- " +
            "xapp- hf_ npm_ pypi- dop_v1_ doo_v1_ dor_v1_ SG. dapi dckr_ sbp_ fc- tvly- ctx7sk- gsk_ xai- pplx- r8_ nvapi- lin_api_ ntn_ figd_ PMAK- glsa_ dp. hvs. hvb. hvr. nfp_ vcp_ vck_ vci_ vca_ vcr_ tskey- ops_eyJ eyJ -----BEGIN").Split(' ');
        static readonly ILookup<int, string> byStart = Beginnings.ToLookup(b => b[0] << 16 | b[1] << 8 | b[2]);
        static readonly bool[] beginning = MarkBeginnings();

        static bool Begins(byte[] data, int length, int at, string with)
        {
            if (at + with.Length > length) return false;
            for (int i = 3; i < with.Length; i++) if (data[at + i] != with[i]) return false;
            return true;
        }
        static readonly Regex here = new Regex(@"\G(" + Formats + ")" + End + @"|\G-----BEGIN [A-Z ]*PRIVATE KEY-----[A-Za-z0-9+/=\\ \r\n]{64,}", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        static bool[] MarkBeginnings()
        {
            var marks = new bool[1 << 24];
            foreach (var b in byStart) marks[b.Key] = true;
            return marks;
        }

        /// <summary>Position and length of every key in a part of a file.</summary>
        public static IEnumerable<KeyValuePair<int, int>> InChat(byte[] data, int length)
        {
            var marks = beginning;
            int last = 0;
            for (int i = 0, three = 0; i < length; i++)
            {
                three = (three << 8 | data[i]) & 0xFFFFFF;
                if (!marks[three] || i < 2) continue;
                int start = i - 2;
                if (start < last || !byStart[three].Any(b => Begins(data, length, start, b))) continue;
                byte before = start == 0 ? (byte)' ' : data[start - 1];
                bool alone = !(before >= 'A' && before <= 'Z' || before >= 'a' && before <= 'z' || before >= '0' && before <= '9' || before == '_' || before == '+' || before == '/' || before == '-')
                    || start > 1 && data[start - 2] == '\\' && (before == 'n' || before == 'r' || before == 't')
                    || start > 5 && data[start - 6] == '\\' && data[start - 5] == 'u';       // after a character that is written as \u0022
                if (!alone) continue;
                bool isLong = data[start] == 'e' || data[start] == '-' || data[start] == 'o';
                var match = here.Match(Latin1.GetString(data, start, Math.Min(isLong ? 16 << 10 : 400, length - start)));
                if (!match.Success) continue;
                int skip = data[start] == '-' ? match.Value.IndexOf("KEY-----", StringComparison.Ordinal) + 8 : 0;      // the headline of a private key can stay
                last = start + match.Length;
                while (data[last - 1] == '\\') last--;          // it belongs to the character after the key, for example \"
                yield return new KeyValuePair<int, int>(start + skip, last - start - skip);
            }
        }

        static readonly System.Text.Encoding Latin1 = System.Text.Encoding.GetEncoding(28591);
    }
}
