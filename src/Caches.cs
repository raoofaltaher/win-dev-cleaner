using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace WinDevCleaner
{
    /// <summary>One thing that can be cleaned. Each step looks for its own tool and is skipped when that tool is not there.</summary>
    abstract class Step
    {
        public abstract string Name { get; }

        /// <summary>Why there is nothing to do on this PC, for example "not found". Null when the step can run.</summary>
        public string Missing;

        public abstract void Look();

        /// <summary>A short description for --list, for example the size. Changes nothing.</summary>
        public abstract string Describe();

        /// <summary>Cleans and returns what happened in a few words.</summary>
        public abstract string Clean();

        protected static string Change(long before, long after) => Ui.Size(before) + " -> " + Ui.Size(after);
    }

    /// <summary>uv (Python): unused downloads, and the whole cache when it is still over 20 GB.</summary>
    sealed class Uv : Step
    {
        const long Limit = 20L << 30;
        const string Waiting = "in-use";        // uv prints this while another uv program holds the cache
        string uv, cache;

        public override string Name => "uv";

        public override void Look()
        {
            uv = Cmd.Find("uv", Path.Combine(Places.Home, @".local\bin"));
            if (uv == null) { Missing = "not found"; return; }
            cache = Cmd.Run(uv, "cache dir", 30).LastLine;
            if (!Directory.Exists(cache)) Missing = "found, but its cache is empty";
        }

        public override string Describe() => Ui.Size(Disk.Size(cache));

        public override string Clean()
        {
            long before = Disk.Size(cache);
            if (Cmd.Run(uv, "cache prune", 3600, busyWord: Waiting).GaveUp) return "in use by another program, skipped";
            if (Disk.Size(cache) > Limit) Cmd.Run(uv, "cache clean", 3600, busyWord: Waiting);
            return Change(before, Disk.Size(cache));
        }
    }

    /// <summary>npm (Node.js): downloads that nothing refers to any more.</summary>
    sealed class Npm : Step
    {
        string npm;

        public override string Name => "npm";

        /// <summary>The npm program, or null.</summary>
        public static string Find() => Cmd.Find("npm", Path.Combine(Places.ProgramFiles, "nodejs"));

        /// <summary>The folder npm keeps its cache in.</summary>
        public static string Cache(string npm)
        {
            string folder = Cmd.Run(npm, "config get cache", 60).LastLine;
            return Directory.Exists(folder) ? folder : Path.Combine(Places.Local, "npm-cache");
        }

        public override void Look()
        {
            npm = Find();
            if (npm == null) Missing = "not found";
        }

        public override string Describe() => Ui.Size(Disk.Size(Path.Combine(Cache(npm), "_cacache")));

        public override string Clean()
        {
            var result = Cmd.Run(npm, "cache verify", 1800);
            if (result.Code != 0) return "npm reported a problem, skipped";
            var removed = Regex.Match(result.Text, @"garbage-collected:\s*\d+\s*\((\d+) bytes\)");
            return "removed " + Ui.Size(removed.Success ? long.Parse(removed.Groups[1].Value) : 0);
        }
    }

    /// <summary>npx: packages it downloaded to run once. Those a running program uses are kept.</summary>
    sealed class Npx : Step
    {
        const string Leftover = ".del-tmp";
        string folder;

        public override string Name => "npx";

        public override void Look()
        {
            string npm = Npm.Find();
            if (npm == null) { Missing = "not found"; return; }
            folder = Path.Combine(Npm.Cache(npm), "_npx");
            if (!Disk.Folders(folder).Any()) Missing = "found, but its cache is empty";
        }

        public override string Describe() => Ui.Size(Disk.Size(folder)) + " in " + Ui.Count(Disk.Folders(folder).Count(), "package");

        public override string Clean()
        {
            var programs = Cmd.Running();
            if (programs == null) return "could not check which packages are in use, skipped";
            var tally = new Tally();
            int removed = 0, kept = 0;
            foreach (var package in Disk.Folders(folder))
            {
                bool leftover = package.Name.EndsWith(Leftover);
                if (!leftover && programs.Any(p => p.Value.Contains(package.Name))) { kept++; continue; }
                try
                {
                    // Rename first. Windows refuses when a file inside is open, so a package in use is never half deleted.
                    string old = leftover ? package.FullName : package.FullName + Leftover;
                    if (!leftover) Directory.Move(package.FullName, old);
                    Disk.Delete(old, tally);
                    removed++;
                }
                catch (Exception e) when (Disk.IsFileProblem(e)) { kept++; }
            }
            return "removed " + Ui.Count(removed, "package") + " (" + Ui.Size(tally.Bytes) + ")" + (kept > 0 ? ", kept " + kept + " in use" : "");
        }
    }

    /// <summary>A cache that is safe to delete as a whole, because the tool downloads the files again when it needs them.</summary>
    sealed class CacheFolders : Step
    {
        readonly string name;
        readonly string[] all;
        string[] found;

        public CacheFolders(string name, params string[] folders) { this.name = name; all = folders; }

        // Only the standard folders. Somebody can set pip or NuGet to use another folder that also holds other things.
        public static CacheFolders NuGet() => new CacheFolders("NuGet (.NET)", Path.Combine(Places.Local, @"NuGet\v3-cache"));

        public static CacheFolders Pip()
        {
            string root = Path.Combine(Places.Local, @"pip\cache");
            return new CacheFolders("pip (Python)", new[] { "http", "http-v2", "wheels", "selfcheck" }.Select(n => Path.Combine(root, n)).ToArray());
        }

        public override string Name => name;

        public override void Look()
        {
            found = all.Where(Directory.Exists).ToArray();
            if (found.Length == 0) Missing = "not found";
        }

        public override string Describe() => Ui.Size(found.Sum(folder => Disk.Size(folder)));

        public override string Clean()
        {
            var tally = new Tally();
            foreach (string folder in found) Disk.Delete(folder, tally);
            return tally.ToString();
        }
    }

    /// <summary>Files in the Temp folder that are older than 7 days. Files in use are skipped.</summary>
    sealed class OldTemp : Step
    {
        readonly DateTime limit = DateTime.UtcNow.AddDays(-7);
        string folder;

        public override string Name => "Old temp files";

        // An installer can unpack files that carry an old date, so the day they appeared here must be old as well.
        bool IsOld(FileSystemInfo item) => item.LastWriteTimeUtc < limit && item.CreationTimeUtc < limit;

        public override void Look()
        {
            folder = Path.GetTempPath().TrimEnd('\\');
            if (!Regex.IsMatch(folder, @"\\AppData\\Local\\Temp(\\\d+)?$", RegexOptions.IgnoreCase)) Missing = "in an unusual folder";
        }

        public override string Describe() => Ui.Size(Disk.FilesBelow(folder).Where(IsOld).Sum(f => f.Length));

        public override string Clean()
        {
            var tally = new Tally();
            CleanFolder(folder, tally);
            return tally.ToString();
        }

        void CleanFolder(string path, Tally tally)
        {
            foreach (var file in Disk.Files(path).Where(IsOld)) Disk.Delete(file, tally);
            foreach (var sub in Disk.Folders(path))
            {
                bool wasOld = IsOld(sub);       // checked first, because deleting files gives the folder a new date
                CleanFolder(sub.FullName, tally);
                if (wasOld) Disk.RemoveIfEmpty(sub.FullName);
            }
        }
    }

    /// <summary>Docker: stopped containers, unused images and networks, and the build cache. Never volumes.</summary>
    sealed class Docker : Step
    {
        string docker;

        public override string Name => "Docker";

        public override void Look()
        {
            docker = Cmd.Find("docker", Path.Combine(Places.ProgramFiles, @"Docker\Docker\resources\bin"));
            if (docker == null) { Missing = "not found"; return; }

            // Docker can be set to control another computer. This app only ever cleans the PC it runs on.
            string host = Environment.GetEnvironmentVariable("DOCKER_HOST");
            if (string.IsNullOrEmpty(host)) host = Cmd.Run(docker, "context inspect --format {{.Endpoints.docker.Host}}", 30).LastLine;
            if (host != "" && !Regex.IsMatch(host, @"^(npipe:/+\./|unix://|tcp://(localhost|127\.|\[::1\]))", RegexOptions.IgnoreCase)) { Missing = "controls another computer"; return; }

            if (Cmd.Run(docker, "info --format {{.ServerVersion}}", 60).Code != 0) Missing = "found, but not running";
        }

        public override string Describe()
        {
            var parts = Cmd.Run(docker, "system df --format \"{{.Type}} {{.Reclaimable}}\"", 120).Text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            return "can be freed: " + string.Join(", ", parts.Where(p => !p.StartsWith("Local Volumes")));
        }

        public override string Clean()
        {
            var result = Cmd.Run(docker, "system prune --all --force", 3600);
            if (result.Code != 0) return "Docker reported a problem, skipped";
            var total = Regex.Match(result.Text, @"Total reclaimed space:\s*(.+)");
            // Docker Desktop keeps everything in one file that never shrinks.
            bool oneFile = File.Exists(Path.Combine(Places.Local, @"Docker\wsl\disk\docker_data.vhdx"));
            return "removed " + (total.Success ? total.Groups[1].Value.Trim() : "0B") + (oneFile ? ". Its disk file keeps its size, but reuses the space" : "");
        }
    }
}
