using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace WinDevCleaner
{
    /// <summary>
    /// Files in the projects of the person, on all drives of this PC and inside Linux: .env files with a key in them, and the prompts of Aider,
    /// which keeps them in every project folder.
    /// </summary>
    static class EnvFiles
    {
        static readonly object searching = new object();
        static List<string> envs, aiders;

        // Folders with other people's code, and folders of Windows
        static readonly HashSet<string> Skip = new HashSet<string>(new[] { "node_modules", ".git", "site-packages", "__pycache__", "AppData", "Windows", "Windows.old", "Program Files", "Program Files (x86)", "ProgramData", "WindowsApps",
            "$Recycle.Bin", "$WinREAgent", "System Volume Information", "Recovery", "miniconda3", "anaconda3", "miniforge3", "WpSystem", "XboxGames", "SteamLibrary" }, StringComparer.OrdinalIgnoreCase);

        static readonly Regex isEnv = new Regex(@"^\.env(\..+)?$|\.env$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex isExample = new Regex("example|sample|template|dist$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool IsEnv(string name) => isEnv.IsMatch(name) && !isExample.IsMatch(name);

        /// <summary>Goes through all drives once, whoever asks first. The others wait for the result.</summary>
        static void Search(Func<bool> stop)
        {
            lock (searching)
            {
                if (envs != null || stop()) return;
                var found = Walk(stop);
                if (stop()) return;
                aiders = found.Where(IsAider).ToList();
                envs = found.Where(f => !IsAider(f)).ToList();
            }
        }

        static bool IsAider(string path) => Path.GetFileName(path).StartsWith(".aider.", StringComparison.OrdinalIgnoreCase);

        static List<string> Walk(Func<bool> stop)
        {
            var starts = new List<string>(Folders(Places.Home).Where(f => !Path.GetFileName(f).StartsWith(".")));       // the hidden folders belong to programs
            var found = new ConcurrentBag<string>();
            if (!Places.Testing)
                foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                    starts.AddRange(Folders(drive.Name).Where(f => !Path.GetFileName(f).Equals("Users", StringComparison.OrdinalIgnoreCase)));

            // two levels first, so that one big folder does not keep a single worker busy while the others wait
            var second = new ConcurrentBag<string>();
            foreach (string folder in starts) { Look(folder, found); foreach (string sub in Folders(folder)) second.Add(sub); }
            Parallel.ForEach(second, new ParallelOptions { MaxDegreeOfParallelism = 8 }, (start, state) =>
            {
                var todo = new Stack<KeyValuePair<string, int>>();
                todo.Push(new KeyValuePair<string, int>(start, 0));
                while (todo.Count > 0)
                {
                    if (stop()) { state.Stop(); return; }
                    var next = todo.Pop();
                    Look(next.Key, found);
                    if (next.Value < 12) foreach (string sub in Folders(next.Key)) todo.Push(new KeyValuePair<string, int>(sub, next.Value + 1));
                }
            });
            return found.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static IEnumerable<string> Folders(string folder) => Disk.Folders(folder).Where(f => !Skip.Contains(f.Name)).Select(f => Disk.Plain(f.FullName));

        static void Look(string folder, ConcurrentBag<string> found)
        {
            const FileAttributes OnlyInTheCloud = (FileAttributes)0x400000;     // reading it would download it
            foreach (var file in Disk.Files(folder).Where(f => f.Name.Length > 3 && f.Length > 5 && (f.Attributes & OnlyInTheCloud) == 0))
            {
                if (file.Name.StartsWith(".aider.") && Regex.IsMatch(file.Name, @"^\.aider\.(input|chat|llm)\.history(\.md)?$")) found.Add(Disk.Plain(file.FullName));
                if (file.Length >= 1 << 20 || !IsEnv(file.Name)) continue;
                string text = Logins.Read(file.FullName, 1 << 20);
                if (text != null && Keys.EmptyEnv(text) != text) found.Add(Disk.Plain(file.FullName));
            }
        }

        public static IEnumerable<Item> Items()
        {
            var linux = Linux.Files.Where(f => f.Kind == "V" && f.Below.Contains("/") && IsEnv(f.Path.Split('/').Last()) && Changed(f.Data)).ToList();
            lock (searching) { envs = null; aiders = null; }
            List<string> get() { Search(() => false); return envs; }
            var item = new Item { Group = Groups.Files, Name = ".env files", Found = "searching", Detail = "still searching on your drives", Stays = "the files, the names and all other lines" };
            item.Later = stop =>
            {
                Search(stop);
                if (stop()) return;
                int count = envs.Count + linux.Count;
                item.Found = Ui.Count(count, "file"); item.Detail = Ui.Count(count, "file") + " with a key in your projects"; item.IsEmpty = count == 0;
            };
            item.Choices = new[]
            {
                new Choice { Name = "only list them", Text = "Shows where the files are. Nothing is changed.", Clean = () => new Outcome { Text = "nothing changed, " + Ui.Count(get().Count + linux.Count, "file") + " with a key:", More = get().Select(Logins.Short).Concat(linux.Select(f => f.Place)) } },
                new Choice { Name = "empty the keys", Text = "Empties the values that look like a key.", Lost = "The values cannot be restored. These projects stop working until you fill them in again.",
                    Clean = () => Clean(get(), linux), Rest = () => get().Where(f => { string text = Logins.Read(f, 1 << 20); return text != null && Keys.EmptyEnv(text) != text; }).Concat(linux.Select(f => f.Place)) },
            };
            yield return item;
            if (Directory.Exists(Path.Combine(Places.Home, ".aider")) || File.Exists(Path.Combine(Places.Home, ".aider.conf.yml"))) yield return ForAider();
        }

        static Item ForAider()
        {
            List<string> get(string kind) { Search(() => false); return aiders.Where(f => f.Contains(".aider." + kind)).ToList(); }
            bool hasKey(string f) { Entries.Count(f, Encoding.GetEncoding(28591).GetBytes(Logins.Read(f, 100 << 20) ?? ""), out _, out int withKey); return withKey > 0; }
            Outcome clean(bool everything)
            {
                int removed = 0, covered = 0, failed = 0;
                foreach (string f in get("input"))
                    try { if (everything) { Terminals.MakeEmpty(f); removed++; } else if (hasKey(f)) { Terminals.Rewrite(f, data => Entries.WithoutKeys(f, data)); removed++; } }
                    catch (Exception e) when (Disk.IsFileProblem(e)) { failed++; }
                foreach (string f in get("chat").Concat(get("llm")))
                    try { covered += Chats.Search(f, true); }
                    catch (Exception e) when (Disk.IsFileProblem(e)) { failed++; }
                string text = "cleaned the prompts of " + Ui.Count(removed, "project") + ", covered " + Ui.Count(covered, "key") + " in chats";
                return failed > 0 ? Outcome.Warning(text + ", " + Ui.Count(failed, "file") + " in use, skipped") : text;
            }
            var item = new Item { Group = Groups.Prompts, Name = "Aider prompts", Found = "searching", Detail = "Aider keeps them in every project folder", Stays = "the chat history. Only keys inside it are covered with ****" };
            item.Later = stop =>
            {
                Search(stop);
                if (stop()) return;
                item.Found = Ui.Count(get("input").Count, "project"); item.IsEmpty = aiders.Count == 0;
            };
            item.Choices = new[]
            {
                new Choice { Name = "only with a key", Text = "Removes only the prompts that contain a password, a token or an API key. All other prompts stay.", Clean = () => clean(false), Rest = () => get("input").Where(hasKey) },
                new Choice { Name = "all prompts", Text = "Clears everything that the up-arrow shows in Aider, in all projects.", Clean = () => clean(true), Rest = () => get("input").Where(f => Disk.FileSize(f) > 0) },
            };
            return item;
        }

        static readonly Encoding Bytes = Encoding.GetEncoding(28591);
        static bool Changed(byte[] data) { string text = Bytes.GetString(data); return Keys.EmptyEnv(text) != text; }

        static Outcome Clean(List<string> files, List<LinuxFile> linux)
        {
            var problems = files.Select(f => Logins.Change(f, Keys.EmptyEnv)).Concat(linux.Select(f => Linux.Change(f, data => Bytes.GetBytes(Keys.EmptyEnv(Bytes.GetString(data)))))).Where(p => p != null).ToList();
            string text = "emptied the keys in " + Ui.Count(files.Count + linux.Count - problems.Count, "file");
            return problems.Count > 0 ? Outcome.Warning(text + ", " + Ui.Count(problems.Count, "file") + " in use, skipped") : text;
        }
    }

    /// <summary>Private SSH keys. The public halves (.pub) stay: they are no secret, and they show which key to remove from a server.</summary>
    static class SshKeys
    {
        sealed class Key { public string Place; public bool NeedsNoPassword; public Func<string> Remove; public Func<bool> IsThere; }

        public static IEnumerable<Item> Items()
        {
            var keys = new List<Key>();
            foreach (var file in Disk.Files(Path.Combine(Places.Home, ".ssh")).Where(f => f.Length < 100000))
            {
                string path = Disk.Plain(file.FullName), text = Logins.Read(path, 100000);
                if (text == null || !IsPrivate(text)) continue;
                keys.Add(new Key { Place = "~" + path.Substring(Places.Home.Length), NeedsNoPassword = NeedsNoPassword(text), IsThere = () => File.Exists(path), Remove = () => { var tally = new Tally(); Disk.Delete(path, tally); return tally.Skipped == 0 ? null : "in use, skipped"; } });
            }
            foreach (var file in Linux.Files.Where(f => f.Kind == "E"))
                keys.Add(new Key { Place = file.Place, NeedsNoPassword = NeedsNoPassword(Encoding.UTF8.GetString(file.Data)), IsThere = () => true, Remove = () => Linux.Delete(file) });
            if (keys.Count == 0) yield break;

            const string lost = "A deleted key cannot be restored. You lose access to servers that know only this key.";
            var open = keys.Where(k => k.NeedsNoPassword).ToList();
            var all = new Choice { Name = "all keys", Text = "Deletes every private SSH key in your home folder, also inside Linux.", Lost = lost, Clean = () => Clean(keys), Rest = () => keys.Where(k => k.IsThere()).Select(k => k.Place) };
            var some = new Choice { Name = "without a password", Text = "Deletes only the keys that anybody who copies the file can use.", Lost = lost, Clean = () => Clean(open), Rest = () => open.Where(k => k.IsThere()).Select(k => k.Place) };
            yield return new Item { Group = Groups.Files, Name = "SSH keys", Found = Ui.Count(keys.Count, "key"), Detail = Ui.Count(keys.Count, "key") + ", " + open.Count + " of them without a password", Stays = "the public halves (.pub) and your SSH settings",
                Choices = open.Count > 0 ? new[] { some, all } : new[] { all } };
        }

        static Outcome Clean(List<Key> keys)
        {
            var problems = keys.Select(k => k.Remove()).Where(p => p != null).ToList();
            string text = "deleted " + Ui.Count(keys.Count - problems.Count, "key");
            return problems.Count > 0 ? Outcome.Warning(text + ", " + string.Join(", ", problems.Distinct())) : text;
        }

        static bool IsPrivate(string text) => Regex.IsMatch(text, "^-----BEGIN [A-Z ]*PRIVATE KEY-----|^PuTTY-User-Key-File", RegexOptions.Multiline);

        /// <summary>True when the file is all that somebody needs. The file itself says whether it is protected.</summary>
        public static bool NeedsNoPassword(string text)
        {
            if (text.Contains("ENCRYPTED")) return false;           // the older formats say it in words
            if (text.StartsWith("PuTTY-User-Key-File")) return Regex.IsMatch(text, "^Encryption: none", RegexOptions.Multiline);
            var body = Regex.Match(text, "-----BEGIN OPENSSH PRIVATE KEY-----([A-Za-z0-9+/=\\s]+)-----END");
            if (!body.Success) return true;
            byte[] data;
            try { data = Convert.FromBase64String(Regex.Replace(body.Groups[1].Value, "\\s", "")); }
            catch (FormatException) { return true; }
            string content = Bytes.GetString(data);
            // "openssh-key-v1", a zero, and then the name of the encryption with its length in front
            bool isPlain = content.StartsWith("openssh-key-v1\0\0\0\0\u0004none", StringComparison.Ordinal);
            bool needsDevice = content.Contains("sk-ssh-") || content.Contains("sk-ecdsa-");      // only works together with a security key such as a YubiKey
            return isPlain && !needsDevice;
        }

        static readonly Encoding Bytes = Encoding.GetEncoding(28591);
    }
}
