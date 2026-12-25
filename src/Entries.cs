using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WinDevCleaner
{
    /// <summary>
    /// Histories of commands and prompts: finds the entries that look like they contain a key, and removes only those.
    /// Every other byte stays as it is.
    /// </summary>
    static class Entries
    {
        /// <summary>How many entries a history has, and how many of them contain a key.</summary>
        public static void Count(string path, byte[] data, out int all, out int withKey) => WithoutKeys(path, data, out all, out withKey);

        /// <summary>The same history without the entries that contain a key.</summary>
        public static byte[] WithoutKeys(string path, byte[] data) => WithoutKeys(path, data, out _, out _);

        public static byte[] WithoutKeys(string path, byte[] data, out int all, out int withKey)
        {
            if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return WithoutKeysInJson(data, out all, out withKey);
            all = 0; withKey = 0;
            var keep = new MemoryStream(data.Length);
            int start = 0;
            foreach (int end in Ends(data))
            {
                all++;
                if (Keys.InPrompt(Encoding.UTF8.GetString(data, start, end - start))) withKey++;
                else keep.Write(data, start, end - start);
                start = end;
            }
            return withKey == 0 ? data : keep.ToArray();
        }

        /// <summary>
        /// Where every entry ends. Most files have one line for each entry. A long command can go on in the next line (PowerShell marks that
        /// with ` and bash with \), fish writes several lines for each command, and bash can write the time in a line above it.
        /// </summary>
        static IEnumerable<int> Ends(byte[] data)
        {
            bool starts(int at, string text) => at + text.Length <= data.Length && !text.Where((c, i) => data[at + i] != c).Any();
            bool isTime(int at) => at + 9 < data.Length && data[at] == '#' && Enumerable.Range(at + 1, 8).All(i => data[i] >= '0' && data[i] <= '9');
            bool isFish = starts(0, "- cmd: "), hasTimes = isTime(0);
            for (int start = 0, end; start < data.Length; start = end)
            {
                int newLine = Array.IndexOf(data, (byte)'\n', start);
                end = newLine < 0 ? data.Length : newLine + 1;
                if (end < data.Length)
                {
                    if (isFish && !starts(end, "- cmd: ") || hasTimes && !isTime(end)) continue;
                    int last = end - 2 >= start && data[end - 2] == '\r' ? end - 3 : end - 2;
                    if (!isFish && !hasTimes && last >= start && (data[last] == '`' || data[last] == '\\')) continue;
                }
                yield return end;
            }
        }

        /// <summary>In a JSON file every text that contains a key becomes an empty text, so the file stays valid whatever its structure is.</summary>
        static byte[] WithoutKeysInJson(byte[] data, out int all, out int withKey)
        {
            all = 0; withKey = 0;
            var keep = new MemoryStream(data.Length);
            var counts = new Stack<int>();      // how many elements the lists have that are open right now
            int copied = 0;
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] == '[') counts.Push(0);
                else if (data[i] == ',' && counts.Count > 0) counts.Push(counts.Pop() + 1);
                else if (data[i] == '{' && counts.Count > 0) counts.Push(int.MinValue / 2);                 // commas in here separate names, not elements
                else if (data[i] == '}' && counts.Count > 0 && counts.Peek() < 0) counts.Pop();
                else if (data[i] == ']' && counts.Count > 0) all = Math.Max(all, counts.Pop() + 1);
                if (data[i] != '"') continue;

                int start = i + 1, end = start;
                while (end < data.Length && data[end] != '"') end += data[end] == '\\' ? 2 : 1;
                if (end >= data.Length) break;
                i = end;
                int next = end + 1;
                while (next < data.Length && (data[next] == ' ' || data[next] == '\t' || data[next] == '\r' || data[next] == '\n')) next++;
                if (next < data.Length && data[next] == ':') continue;      // a name, not a value
                if (!Keys.InPrompt(Encoding.UTF8.GetString(data, start, end - start).Replace("\\n", "\n").Replace("\\\"", "\""))) continue;
                withKey++;
                keep.Write(data, copied, start - copied);
                copied = end;
            }
            keep.Write(data, copied, data.Length - copied);
            all = Math.Max(all, withKey);
            return withKey == 0 ? data : keep.ToArray();
        }

        // ---------------------------------------------------------------- histories in databases

        /// <summary>Counts the rows of these tables and those with a key. When asked, removes the rows with a key, or all.</summary>
        public static int InDatabase(string path, string[] tables, bool remove, bool everything, out int all)
        {
            all = 0;
            using (var db = Database.Open(path, readOnly: !remove, wait: 1000))
            {
                if (db == null) throw new IOException("the database is in use");
                int found = 0;
                foreach (var table in db.TextColumns().GroupBy(c => c.Key).Where(t => tables.Contains(t.Key.Trim('"'))))
                {
                    int count = db.Number("SELECT count(*) FROM " + table.Key);
                    all += count;
                    var rows = table.SelectMany(c => db.Texts("SELECT rowid, " + c.Value + " FROM " + table.Key).Where(r => Keys.InPrompt(r.Value)).Select(r => r.Key)).Distinct().ToList();
                    found += rows.Count;
                    if (!remove || (everything ? count : rows.Count) == 0) continue;
                    bool good = db.Run("PRAGMA secure_delete=ON") && (everything ? db.Run("DELETE FROM " + table.Key) : rows.All(r => db.Run("DELETE FROM " + table.Key + " WHERE rowid = " + r)));
                    if (!good) throw new IOException("the database is in use");
                }
                if (remove && all > 0) { db.Run("VACUUM"); db.Run("PRAGMA wal_checkpoint(TRUNCATE)"); }
                return found;
            }
        }

        // ---------------------------------------------------------------- terminals of editors

        static readonly Regex command = new Regex("\\{\"key\":\"(?:[^\"\\\\]|\\\\.)*\",\"value\":(?:\\{[^{}]*\\}|\"[^\"]*\"|null|true|false|[0-9]+)\\}", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>VS Code keeps the commands of its terminal as {"entries":[{"key":"git status","value":{...}},...]}. Null when nothing useful would be left.</summary>
        public static string InEditor(string value, out int all, out int withKey)
        {
            var entries = command.Matches(value).Cast<Match>().Select(m => m.Value).ToList();
            var keep = entries.Where(e => !Keys.InPrompt(e.Replace("\\\"", "\""))).ToList();
            string list = string.Join(",", entries);
            bool isKnown = entries.Count > 0 && value.Contains("[" + list + "]");
            all = Math.Max(1, entries.Count); withKey = isKnown ? entries.Count - keep.Count : Keys.InPrompt(value) ? 1 : 0;
            if (withKey == 0) return value;
            return isKnown && keep.Count > 0 ? value.Replace("[" + list + "]", "[" + string.Join(",", keep) + "]") : null;
        }
    }
}
