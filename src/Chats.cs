using System;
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
        static readonly HashSet<string> TextFiles = new HashSet<string>(new[] { ".jsonl", ".json", ".txt", ".md", ".log" }, StringComparer.OrdinalIgnoreCase);

        /// <summary>All saved chats and file copies, the biggest first.</summary>
        static List<FileInfo> Files()
        {
            var home = Disk.Folders(Places.Home).ToList();
            var folders = new List<string>();
            foreach (var f in home.Where(f => f.Name.StartsWith(".claude", StringComparison.OrdinalIgnoreCase)))
                foreach (string name in new[] { "projects", "file-history", "shell-snapshots" }) folders.Add(Path.Combine(f.FullName, name));
            foreach (string name in new[] { @".codex\sessions", @".codex\archived_sessions", @".gemini\tmp", @".qwen\tmp", @".continue\sessions", @".cursor\projects" }) folders.Add(Path.Combine(Places.Home, name));
            var chats = folders.Select(Disk.RealPath).Where(f => f != null).Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(f => Disk.FilesBelow(f)).Where(f => TextFiles.Contains(f.Extension) || f.FullName.Contains("file-history"));
            var copies = Disk.Folders(Places.Roaming).SelectMany(f => Disk.FilesBelow(Path.Combine(f.FullName, @"User\History")));
            return chats.Concat(copies).Where(f => f.Length > 20).OrderByDescending(f => f.Length).ToList();
        }

        /// <summary>Sessions that are packed (.zst) cannot be searched with what Windows has on board.</summary>
        static int Packed => Disk.FilesBelow(Path.Combine(Places.Home, @".codex\sessions")).Count(f => f.Extension == ".zst");

        public static bool Exist => Files().Count > 0;

        /// <summary>Counts the keys, or covers them. Shows how far it is, because this can be many gigabytes.</summary>
        public static string Go(bool cover)
        {
            var files = Files();
            long all = files.Sum(f => f.Length), done = 0;
            int keys = 0, inFiles = 0, failed = 0;
            using (new Timer(_ => Ui.Progress("AI sessions", Ui.Size(Interlocked.Read(ref done)) + " of " + Ui.Size(all)), null, 1000, 1000))
                Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2)) }, file =>
                {
                    try
                    {
                        int n = Search(file.FullName, cover, read => Interlocked.Add(ref done, read));
                        if (n > 0) { Interlocked.Add(ref keys, n); Interlocked.Increment(ref inFiles); }
                    }
                    catch (Exception e) when (Disk.IsFileProblem(e)) { Interlocked.Increment(ref failed); }
                });
            string result = (cover ? "covered " : "") + Ui.Count(keys, "key") + " in " + Ui.Count(inFiles, "file") + " of " + Ui.Count(files.Count, "file") + " (" + Ui.Size(all) + ")";
            if (failed > 0) result += ", " + failed + " in use, skipped";
            if (Packed > 0) result += ", " + Packed + " packed sessions could not be searched";
            return result;
        }

        static int Search(string path, bool cover, Action<long> progress)
        {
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
                    progress(Math.Min(length, Block));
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
