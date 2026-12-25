using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WinDevCleaner
{
    /// <summary>
    /// Saved AI sessions contain everything the AI has read, also keys from settings files. Editors keep old copies of the files you changed.
    /// Nothing is deleted here: only the keys are covered with stars. The file keeps its length, so sessions can still be opened and continued.
    /// </summary>
    static class Chats
    {
        static readonly HashSet<string> DatabaseFiles = new HashSet<string>(new[] { ".db", ".sqlite", ".sqlite3", ".vscdb" }, StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> TextFiles = new HashSet<string>(new[] { ".jsonl", ".json", ".txt", ".md", ".log", ".yaml", ".yml" }, StringComparer.OrdinalIgnoreCase);

        /// <summary>Files in which keys were covered, for the check afterwards. Looking through all sessions again would take minutes.</summary>
        static readonly ConcurrentDictionary<string, List<string>> covered = new ConcurrentDictionary<string, List<string>>();

        public static IEnumerable<Item> Items()
        {
            var prompts = new HashSet<string>(Table.With("prompts").SelectMany(l => l.Places).SelectMany(Table.Expand), StringComparer.OrdinalIgnoreCase);       // they have lines of their own, but some lie in the same folder
            var places = new List<KeyValuePair<string, string>>();
            foreach (var line in Table.With("chats", "copies"))
                foreach (string place in line.Places.SelectMany(Table.Expand))
                {
                    string real = Disk.RealPath(place);
                    if (real == null || places.Any(p => Ui.Is(p.Value, real))) continue;
                    string name = line.Action == "copies" ? Table.EditorName(place.Substring(Places.Roaming.Length + 1).Split('\\')[0]) + " file history" : line.Tool + " sessions";
                    places.Add(new KeyValuePair<string, string>(name, real));
                }
            foreach (var tool in places.GroupBy(p => p.Key))
            {
                string name = tool.Key;
                var folders = tool.Select(p => p.Value).ToList();
                bool isCopies = name.EndsWith("history");
                IEnumerable<FileInfo> files() => folders.SelectMany(f => File.Exists(f) ? new[] { new FileInfo(f) } : Disk.FilesBelow(f)).Where(f => !prompts.Contains(Disk.Plain(f.FullName)));
                bool isText(FileInfo f) => f.Length > 20 && (isCopies || TextFiles.Contains(f.Extension) || DatabaseFiles.Contains(f.Extension) || f.FullName.Contains("file-history"));
                if (!files().Any(isText)) continue;
                List<FileInfo> texts() => files().Where(isText).OrderByDescending(f => f.Length).ToList();
                int packed() => files().Count(f => f.Extension == ".zst");       // cannot be searched with what Windows has on board

                var item = new Item { Group = Groups.Sessions, Name = name, Found = "counting", Detail = "still counting", Stays = isCopies ? "every old copy of your files" : "every session, you can still open and continue it" };
                item.Later = stop =>
                {
                    var all = texts();
                    int zipped = packed();
                    string about = Ui.Size(all.Sum(f => f.Length)) + " in " + Ui.Count(all.Count, "file") + (zipped > 0 ? ", " + Ui.Count(zipped, "packed session") + " cannot be searched" : "");
                    item.Detail = about + ", still counting";
                    int keys = Go(all, false, stop, null, out _, out _);
                    if (stop()) return;
                    item.Found = keys == 0 ? "no keys" : Ui.Count(keys, "key"); item.Detail = about + (keys == 0 ? ", no key inside" : ", a key appears " + Ui.Count(keys, "time") + " inside");
                    item.IsEmpty = keys == 0;
                };
                item.Choices = new[] { new Choice { Name = "cover the keys", Text = "Replaces every key inside with ****. Nothing is deleted. This can take a few minutes.", Clean = () => Cover(name, texts(), packed()),
                    Rest = () => covered.TryGetValue(name, out var done) ? done.Where(StillHasKey).Select(Disk.Plain) : new string[0] } };
                yield return item;
            }
        }

        // ---------------------------------------------------------------- logs and other files

        /// <summary>
        /// Keys in the logs, histories and sessions of all other programs, for example of an AI tool that is not in the table. There can be ten
        /// thousands of these files, so they are searched while the list is already on the screen, and every program with a key gets a new line.
        /// </summary>
        public static List<Item> Others(List<KeyValuePair<string, string>> files, Func<bool> stop)
        {
            var items = new List<Item>();
            var infos = files.Select(f => new { Tool = f.Key, File = new FileInfo(f.Value) }).ToList();
            var tools = infos.ToLookup(f => f.File.FullName, f => f.Tool, StringComparer.OrdinalIgnoreCase);
            Go(infos.Select(f => f.File).OrderByDescending(f => Disk.FileSize(f.FullName)).ToList(), false, stop, null, out var with, out _);
            if (stop()) return items;
            foreach (var tool in with.GroupBy(f => tools[f].First(), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                string name = tool.Key + " logs";
                var own = tool.Where(f => !DatabaseFiles.Contains(Path.GetExtension(f))).Select(f => new FileInfo(f)).ToList();
                var databases = tool.Where(f => DatabaseFiles.Contains(Path.GetExtension(f))).ToList();       // nobody knows what such a program needs, so this app does not change them
                string about = Ui.Count(tool.Count(), "file") + " with something that looks like a key" + (databases.Count > 0 ? ", " + databases.Count + " of them a database that only the program itself can change" : "");
                var item = new Item { Group = Groups.Sessions, Name = name, Found = Ui.Count(tool.Count(), "file"), Detail = about, Stays = "the files and everything else in them" };
                var list = new Choice { Name = "only list them", Text = "Shows where they are. Nothing is changed.", Clean = () => new Outcome { Text = "nothing changed, " + about + ":", More = tool.ToList() } };
                var cover = new Choice { Name = "cover the keys", Text = "Replaces every key inside with ****. Nothing is deleted.", Clean = () => Cover(name, own, 0), Rest = () => covered.TryGetValue(name, out var done) ? done.Where(StillHasKey) : new string[0] };
                item.Choices = own.Count > 0 ? new[] { list, cover } : new[] { list };
                item.At = item.Choices.Length - 1;
                items.Add(item);
            }
            return items;
        }

        static Outcome Cover(string name, List<FileInfo> files, int packed)
        {
            long done = 0, all = files.Sum(f => f.Length);
            int keys, failed;
            List<string> changed;
            using (new Timer(_ => Ui.Progress(name, Ui.Size(Interlocked.Read(ref done)) + " of " + Ui.Size(all)), null, 1000, 1000))
                keys = Go(files, true, () => false, n => Interlocked.Add(ref done, n), out changed, out failed);
            covered[name] = changed;
            string text = "covered " + Ui.Count(keys, "key") + " in " + Ui.Count(changed.Count, "file") + (packed > 0 ? ", " + Ui.Count(packed, "packed session") + " could not be searched" : "");
            return failed > 0 ? Outcome.Warning(text + ", " + Ui.Count(failed, "file") + " in use, skipped") : text;
        }

        /// <summary>Counts the keys in many files, or covers them.</summary>
        static int Go(List<FileInfo> files, bool cover, Func<bool> stop, Action<long> progress, out List<string> with, out int failed)
        {
            int keys = 0, inUse = 0;
            var found = new ConcurrentBag<string>();
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2)) }, (file, state) =>
            {
                if (stop()) { state.Stop(); return; }
                try
                {
                    int n = Search(file.FullName, cover, progress);
                    if (n > 0) { Interlocked.Add(ref keys, n); found.Add(file.FullName); }
                }
                catch (Exception e) when (Disk.IsFileProblem(e)) { Interlocked.Increment(ref inUse); }
            });
            with = found.ToList(); failed = inUse;
            return keys;
        }

        /// <summary>For the check afterwards. A file that is gone in the meantime has no key in it. One that cannot be read is reported, because nobody knows.</summary>
        static bool StillHasKey(string path)
        {
            if (!File.Exists(path)) return false;
            try { return Search(path, false) > 0; }
            catch (Exception e) when (Disk.IsFileProblem(e)) { return File.Exists(path); }
        }

        /// <summary>Tables with logins. They have a line of their own, so covering the sessions does not sign anybody out.</summary>
        static readonly HashSet<string> LoginTables = new HashSet<string>(Table.With("rows").SelectMany(l => l.Where.Split('>')[1].Split(',')).Select(t => "\"" + t.Trim() + "\""), StringComparer.OrdinalIgnoreCase);

        /// <summary>The same in a database. It is changed through SQLite, so it stays valid and other programs notice the change.</summary>
        static int SearchDatabase(string path, bool cover, Action<long> progress)
        {
            using (var db = Database.Open(path, readOnly: !cover))
            {
                if (db == null) throw new IOException("the database is in use");
                int found = 0;
                foreach (var column in db.TextColumns().Where(c => !LoginTables.Contains(c.Key)))
                {
                    var changed = new List<KeyValuePair<long, byte[]>>();
                    db.Scan("SELECT rowid, " + column.Value + " FROM " + column.Key, (row, data, length, isBlob) =>
                    {
                        int before = found;
                        foreach (var key in Keys.InChat(data, length))
                        {
                            if (IsSigned(data, key.Key)) continue;
                            found++;
                            for (int i = key.Key + (key.Value > 60 && data[key.Key] == '\\' ? 0 : 4); i < key.Key + key.Value; i++) data[i] = (byte)'*';
                        }
                        if (found > before && cover && !isBlob) changed.Add(new KeyValuePair<long, byte[]>(row, data.Take(length).ToArray()));
                        progress?.Invoke(length);
                    });
                    if (changed.Count > 0 && !(db.Run("PRAGMA secure_delete=ON") && changed.All(c => db.Set(column.Key, column.Value, c.Key, c.Value, false)))) throw new IOException("the database could not be changed");
                }
                // drops older copies from unused parts of the file. That needs as much free space again, so not for huge files.
                if (cover && found > 0) { if (Disk.FileSize(path) < 1 << 30) db.Run("VACUUM"); db.Run("PRAGMA wal_checkpoint(TRUNCATE)"); }
                return found;
            }
        }

        /// <summary>Counts the keys in one file, or covers them with stars. The file keeps its length.</summary>
        public static int Search(string path, bool cover, Action<long> progress = null)
        {
            if (DatabaseFiles.Contains(Path.GetExtension(path))) return SearchDatabase(Disk.Plain(path), cover, progress);
            const int Block = 4 << 20, Overlap = 16 << 10;      // a key can lie on the border between two blocks
            int found = 0;
            using (var file = new FileStream(path, FileMode.Open, cover ? FileAccess.ReadWrite : FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
            {
                var data = new byte[(int)Math.Min(file.Length, Block + Overlap)];
                for (long start = 0; ; start += Block)
                {
                    file.Position = start;
                    int length = 0;
                    for (int n; length < data.Length && (n = file.Read(data, length, data.Length - length)) > 0;) length += n;
                    foreach (var key in Keys.InChat(data, length))
                    {
                        if (key.Key >= Block) break;                                    // the next block finds it again
                        if (IsSigned(data, key.Key)) continue;
                        found++;
                        if (!cover) continue;
                        // The first characters show what it was, for example ghp_*******
                        int keep = key.Value > 60 && data[key.Key] == '\\' ? 0 : 4;
                        var stars = Enumerable.Repeat((byte)'*', key.Value - keep).ToArray();
                        file.Position = start + key.Key + keep;
                        file.Write(stars, 0, stars.Length);
                        Buffer.BlockCopy(stars, 0, data, key.Key + keep, stars.Length);
                    }
                    progress?.Invoke(Math.Min(length, Block));
                    if (length <= Block) return found;
                }
            }
        }

        /// <summary>Claude signs its own thoughts. A changed thought would make the session unusable, so a key in there stays.</summary>
        static bool IsSigned(byte[] data, int position)
        {
            byte[] mark = { (byte)'"', (byte)'t', (byte)'h', (byte)'i', (byte)'n', (byte)'k', (byte)'i', (byte)'n', (byte)'g', (byte)'"', (byte)':', (byte)'"' };
            for (int i = position - mark.Length; i >= 0 && data[i] != '\n'; i--)
            {
                int same = 0;
                while (same < mark.Length && data[i + same] == mark[same]) same++;
                if (same < mark.Length) continue;
                for (int j = i + mark.Length; j < position; j++) { if (data[j] == '\\') j++; else if (data[j] == '"') return false; }
                return true;
            }
            return false;
        }
    }
}
