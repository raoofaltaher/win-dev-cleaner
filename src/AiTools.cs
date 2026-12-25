using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WinDevCleaner
{
    /// <summary>
    /// AI command-line tools remember every prompt you typed, for the up-arrow. This removes the prompts that look like
    /// they contain a key, or all of them. Saved sessions and chats are other files and are never touched.
    /// </summary>
    static class AiTools
    {
        sealed class PromptFile { public string Tool, Path; }

        static readonly List<PromptFile> files = new List<PromptFile>();
        static readonly List<string> pastes = new List<string>();       // long pasted texts that belong to Claude Code prompts
        static readonly HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static List<string> Names => files.Select(f => f.Tool).Distinct().ToList();

        public static void Look()
        {
            files.Clear(); pastes.Clear(); seen.Clear();
            var claude = Disk.Folders(Places.Home).Where(f => f.Name.StartsWith(".claude", StringComparison.OrdinalIgnoreCase)).Select(f => f.FullName).ToList();
            string moved = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (!string.IsNullOrEmpty(moved)) claude.Add(moved);
            foreach (string folder in claude)
            {
                Add("Claude Code", Path.Combine(folder, "history.jsonl"));
                string real = Disk.RealPath(Path.Combine(folder, "paste-cache"));
                if (real != null && seen.Add(real)) pastes.AddRange(Disk.Files(real).Select(f => f.FullName));
            }
            string codex = Environment.GetEnvironmentVariable("CODEX_HOME");
            Add("Codex", Path.Combine(string.IsNullOrEmpty(codex) ? Path.Combine(Places.Home, ".codex") : codex, "history.jsonl"));
            Add("OpenCode", Path.Combine(Places.Home, @".local\state\opencode\prompt-history.jsonl"));
            Add("Ollama", Path.Combine(Places.Home, @".ollama\history"));
            Add("Docker AI", Path.Combine(Places.Home, @".docker\gordon\history"));
            Add("Docker AI", Path.Combine(Places.Home, @".docker\model\history"));
        }

        static void Add(string tool, string path)
        {
            string real = Disk.RealPath(path);
            if (real != null && Disk.FileSize(real) > 0 && seen.Add(real)) files.Add(new PromptFile { Tool = tool, Path = real });
        }

        public static void List()
        {
            foreach (var tool in files.GroupBy(f => f.Tool))
            {
                int all = 0, secret = 0;
                foreach (var f in tool) { secret += Filter(f.Path, false, out int total); all += total; }
                Ui.Row(tool.Key, Ui.Count(all, "prompt") + ", " + secret + " look like they contain a key");
            }
        }

        public static void Clean(bool everything)
        {
            foreach (var tool in files.GroupBy(f => f.Tool))
            {
                int all = 0, removed = 0;
                bool failed = false;
                foreach (var f in tool)
                {
                    try
                    {
                        if (everything) { int lines = Terminals.Lines(f.Path); Terminals.MakeEmpty(f.Path); removed += lines; all += lines; }
                        else { removed += Filter(f.Path, true, out int total); all += total; }
                    }
                    catch (Exception e) when (Disk.IsFileProblem(e)) { failed = true; }
                }
                Ui.Row(tool.Key, failed ? "in use, skipped" : "removed " + removed + " of " + Ui.Count(all, "prompt"));
            }

            var tally = new Tally();
            int count = 0;
            foreach (string paste in pastes)
            {
                try
                {
                    if ((everything || Keys.InPrompt(File.ReadAllText(paste))) && Disk.Delete(new FileInfo(paste), tally)) count++;
                }
                catch (Exception e) when (Disk.IsFileProblem(e)) { }
            }
            if (count > 0) Ui.Row("Claude Code", "removed " + Ui.Count(count, "pasted text"));
        }

        /// <summary>Looks again after the cleaning and returns the tools that still have a prompt with a key.</summary>
        public static List<string> Left()
        {
            Look();
            return files.Where(f => Filter(f.Path, false, out _) > 0).Select(f => f.Tool).Distinct().ToList();
        }

        /// <summary>Finds lines that look like they contain a key. When asked, removes them; every other byte stays the same.</summary>
        static int Filter(string path, bool remove, out int total)
        {
            total = 0;
            using (var file = new FileStream(path, FileMode.Open, remove ? FileAccess.ReadWrite : FileAccess.Read, remove ? FileShare.Read : FileShare.ReadWrite))
            {
                var data = new byte[file.Length];
                int read = 0;
                while (read < data.Length)
                {
                    int n = file.Read(data, read, data.Length - read);
                    if (n == 0) throw new EndOfStreamException();
                    read += n;
                }

                var keep = new MemoryStream(data.Length);
                int found = 0;
                for (int start = 0, end; start < data.Length; start = end)
                {
                    int newLine = Array.IndexOf(data, (byte)'\n', start);
                    end = newLine < 0 ? data.Length : newLine + 1;
                    total++;
                    if (Keys.InPrompt(Encoding.UTF8.GetString(data, start, end - start))) found++;
                    else keep.Write(data, start, end - start);
                }
                if (remove && found > 0)
                {
                    file.Position = 0;
                    keep.WriteTo(file);
                    file.SetLength(keep.Length);
                    file.Flush(true);
                }
                return found;
            }
        }
    }
}
