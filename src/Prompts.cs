using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WinDevCleaner
{
    /// <summary>
    /// AI command-line tools remember every prompt you typed, for the up-arrow. This removes the prompts that look like
    /// they contain a key, or all of them. Saved sessions and chats are other files and are never touched here.
    /// </summary>
    static class Prompts
    {
        sealed class History
        {
            public string Tool, Path;
            public bool IsOnePrompt;        // a folder with one file for each long text that was pasted
            public LinuxFile Linux;

            public string Place => Linux?.Place ?? Path;

            byte[] Read()
            {
                using (var file = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var data = new MemoryStream()) { file.CopyTo(data); return data.ToArray(); }
            }

            public void Count(out int all, out int withKey)
            {
                all = 0; withKey = 0;
                try
                {
                    byte[] data = Linux != null ? Linux.Data : Read();
                    if (IsOnePrompt) { all = 1; withKey = Keys.InPrompt(System.Text.Encoding.UTF8.GetString(data)) ? 1 : 0; }
                    else Entries.Count(Path, data, out all, out withKey);
                }
                catch (Exception e) when (Disk.IsFileProblem(e)) { }
            }

            /// <summary>Returns null when it worked, otherwise the reason why not.</summary>
            public string Clean(bool everything)
            {
                // An empty file is not valid JSON, so such a history is deleted as a whole. The tool starts a new one.
                bool delete = IsOnePrompt || everything && Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
                if (Linux != null) return delete ? WinDevCleaner.Linux.Delete(Linux) : WinDevCleaner.Linux.Change(Linux, data => everything ? new byte[0] : Entries.WithoutKeys(Path, data));
                try
                {
                    if (delete) File.Delete(Path);
                    else if (everything) Terminals.MakeEmpty(Path);
                    else Terminals.Rewrite(Path, data => Entries.WithoutKeys(Path, data));
                    return null;
                }
                catch (Exception e) when (Disk.IsFileProblem(e)) { return "in use, skipped"; }
            }
        }

        public static IEnumerable<Item> Items()
        {
            var all = new List<History>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);       // several profiles can share one file with a link
            foreach (var line in Table.With("prompts"))
                foreach (string place in line.Places.SelectMany(Table.Expand))
                    foreach (string file in Directory.Exists(place) ? Disk.Files(place).Select(f => f.FullName).ToList() : new List<string> { place })
                    {
                        string real = Disk.RealPath(file);
                        if (real != null && Disk.FileSize(real) > 0 && seen.Add(real)) all.Add(new History { Tool = line.Tool, Path = Disk.Plain(real), IsOnePrompt = Directory.Exists(place) });
                    }
            // in Linux the file of a pasted text can only be told apart by its folder
            all.AddRange(Linux.Files.Where(f => f.Kind == "P").Select(f => new History { Tool = f.Tool, Path = f.Path, Linux = f, IsOnePrompt = f.Path.Contains("/paste-cache/") }));

            foreach (var tool in all.GroupBy(f => f.Tool))
            {
                var own = tool.ToList();
                var item = new Item
                {
                    Group = Groups.Prompts, Name = tool.Key + " prompts", Found = "counting", Detail = "still counting", Stays = "sessions and chats",
                    Choices = new[]
                    {
                        new Choice { Name = "only with a key", Text = "Removes only the prompts that contain a password, a token or an API key. All other prompts stay.", Clean = () => Clean(own, false), Rest = () => own.Where(f => Rest(f, false)).Select(f => f.Place) },
                        new Choice { Name = "all prompts", Text = "Clears everything that the up-arrow shows in this tool.", Clean = () => Clean(own, true), Rest = () => own.Where(f => Rest(f, true)).Select(f => f.Place) },
                    },
                };
                item.Later = stop =>
                {
                    int count = 0, withKey = 0, pastes = 0;
                    foreach (var f in own) { f.Count(out int n, out int k); if (f.IsOnePrompt) pastes += n; else count += n; withKey += k; }
                    item.Found = Ui.Count(count, "prompt");
                    item.Detail = Ui.Count(count, "prompt") + (pastes > 0 ? " and " + Ui.Count(pastes, "pasted text") : "") + ", " + withKey + " with a key";
                };
                yield return item;
            }
        }

        static bool Rest(History file, bool everything)
        {
            if (file.Linux == null && Disk.FileSize(file.Path) == 0) return false;
            file.Count(out _, out int withKey);
            return everything || withKey > 0;
        }

        static Outcome Clean(List<History> own, bool everything)
        {
            int removed = 0, all = 0;
            var problems = new List<string>();
            foreach (var f in own)
            {
                f.Count(out int n, out int withKey);
                all += n;
                if (!everything && withKey == 0) continue;
                string problem = f.Clean(everything);
                if (problem != null) problems.Add(problem); else removed += everything ? n : withKey;
            }
            string text = "removed " + removed + " of " + Ui.Count(all, "prompt");
            return problems.Count > 0 ? Outcome.Warning(text + ", " + string.Join(", ", problems.Distinct())) : text;
        }
    }
}
