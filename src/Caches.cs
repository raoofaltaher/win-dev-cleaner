using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace WinDevCleaner
{
    /// <summary>One thing that takes space. Each step looks for its own tool and is not in the list when that tool is not there.</summary>
    abstract class Step
    {
        public abstract string Name { get; }

        /// <summary>Why there is nothing to do on this PC, for example "not found". Null when the step can run.</summary>
        public string Missing;

        /// <summary>The tool is on this PC, but cannot be cleaned right now. The list says why.</summary>
        public bool IsHere;

        public abstract void Look();
        protected abstract Choice[] Choices();
        protected virtual string Stays => null;

        /// <summary>Measures how much there is, while the list is already on the screen.</summary>
        protected abstract void Measure(Item item, Func<bool> stop);

        public Item Item()
        {
            if (Missing != null) return new Item { Group = Groups.Space, Name = Name, Found = Missing, Detail = Name + " is installed, but it is " + Missing + ". Start it and look again if you want to clean it.", IsEmpty = true };
            var item = new Item { Group = Groups.Space, Name = Name, Found = "measuring", Stays = Stays, Choices = Choices() };
            item.Later = stop => { Measure(item, stop); if (item.Found == "measuring") item.Found = ""; };
            return item;
        }

        /// <summary>Everything that can be cleaned to free space, in this order.</summary>
        public static List<Step> All()
        {
            var all = new List<Step> { new Uv(), new Npm(), new Npx() };
            all.AddRange(Table.With("cache").Select(l => new CacheFolders(l)));
            all.AddRange(Table.With("command").Select(l => new CacheCommand(l)));
            all.AddRange(new Step[] { new OldTemp(), new Docker(), new RecycleBin() });
            return all;
        }

        protected static string Change(long before, long after) => Ui.Size(before) + " -> " + Ui.Size(after);
    }

    /// <summary>uv (Python).</summary>
    sealed class Uv : Step
    {
        const string Waiting = "in-use";        // uv prints this while another uv program holds the cache
        string uv, cache;

        public override string Name => "uv cache";
        protected override string Stays => "your projects and installed tools";

        public override void Look()
        {
            uv = Cmd.Find("uv", Path.Combine(Places.Home, @".local\bin"));
            if (uv == null) { Missing = "not found"; return; }
            cache = Cmd.Run(uv, "cache dir", 30).LastLine;
            if (!Directory.Exists(cache)) Missing = "empty";
        }

        protected override Choice[] Choices() => new[]
        {
            new Choice { Name = "unused files", Text = "Removes downloads that nothing uses any more.", Clean = () => Clean("cache prune") },
            new Choice { Name = "everything", Text = "Removes the whole cache. The next installation takes longer.", Clean = () => Clean("cache clean") },
        };

        protected override void Measure(Item item, Func<bool> stop) { long size = Disk.Size(cache, stop); item.Found = Ui.Size(size); item.Choices[1].Bytes = size; }

        Outcome Clean(string command)
        {
            long before = Disk.Size(cache);
            if (Cmd.Run(uv, command, 3600, busyWord: Waiting).GaveUp) return Outcome.Warning("in use by another program, skipped");
            return Change(before, Disk.Size(cache));
        }
    }

    /// <summary>npm (Node.js).</summary>
    sealed class Npm : Step
    {
        string npm;

        public override string Name => "npm cache";
        protected override string Stays => "your projects and installed tools";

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

        protected override Choice[] Choices() => new[]
        {
            new Choice { Name = "unused files", Text = "Removes downloads that are no longer needed.", Clean = Verify },
            new Choice { Name = "everything", Text = "Removes the whole cache. The next installation takes longer.", Clean = CleanAll },
        };

        protected override void Measure(Item item, Func<bool> stop) { long size = Disk.Size(Path.Combine(Cache(npm), "_cacache"), stop); item.Found = Ui.Size(size); item.Choices[1].Bytes = size; }

        Outcome Verify()
        {
            var result = Cmd.Run(npm, "cache verify", 1800);
            if (result.Code != 0) return Outcome.Warning("npm could not do it, skipped");
            var removed = Regex.Match(result.Text, @"garbage-collected:\s*\d+\s*\((\d+) bytes\)");
            return "removed " + Ui.Size(removed.Success ? long.Parse(removed.Groups[1].Value) : 0);
        }

        Outcome CleanAll()
        {
            string folder = Path.Combine(Cache(npm), "_cacache");
            long before = Disk.Size(folder);
            return Cmd.Run(npm, "cache clean --force", 1800).Code == 0 ? (Outcome)Change(before, Disk.Size(folder)) : Outcome.Warning("npm could not do it, skipped");
        }
    }

    /// <summary>npx: packages it downloaded to run once. Those a running program uses are kept.</summary>
    sealed class Npx : Step
    {
        string folder;

        public override string Name => "npx packages";
        protected override string Stays => "packages that are running now";

        public override void Look()
        {
            string npm = Npm.Find();
            if (npm == null) { Missing = "not found"; return; }
            folder = Path.Combine(Npm.Cache(npm), "_npx");
            if (!Disk.Folders(folder).Any()) Missing = "empty";
        }

        protected override Choice[] Choices() => new[] { new Choice { Name = "not in use", Text = "Removes packages that no running program uses.", Clean = Clean } };

        protected override void Measure(Item item, Func<bool> stop)
        {
            long size = Disk.Size(folder, stop);
            item.Found = Ui.Size(size); item.Detail = Ui.Size(size) + " in " + Ui.Count(Disk.Folders(folder).Count(), "package"); item.Choices[0].Bytes = size;
        }

        Outcome Clean()
        {
            var programs = Cmd.Running();
            if (programs == null) return Outcome.Warning("could not check which packages are in use, skipped");
            var tally = new Tally();
            int removed = 0, kept = 0;
            foreach (var package in Disk.Folders(folder))
            {
                bool leftover = package.Name.EndsWith(Disk.Leftover);
                if (!leftover && programs.Any(p => p.Value.Contains(package.Name))) { kept++; continue; }
                int before = tally.Skipped;
                if (leftover) Disk.Delete(package.FullName, tally); else Disk.DeleteWhole(Disk.Plain(package.FullName), tally);
                if (tally.Skipped == before) removed++; else kept++;
            }
            return "removed " + Ui.Count(removed, "package") + " (" + Ui.Size(tally.Bytes) + ")" + (kept > 0 ? ", kept " + kept + " in use" : "");
        }
    }

    /// <summary>Folders from the table that can be deleted as a whole, because the tool downloads or builds the files again when it needs them.</summary>
    sealed class CacheFolders : Step
    {
        readonly Table.Line line;
        List<string> found;

        public CacheFolders(Table.Line line) { this.line = line; }

        public override string Name => line.Tool;
        protected override string Stays => Table.Text(line.Tool, "stays") ?? "your projects, settings and logins";

        public override void Look()
        {
            // Only the standard folders. Somebody can set a tool to use another folder that also holds other things.
            found = line.Places.SelectMany(p => Table.Expand(p).Concat(Table.Expand(p + Disk.Leftover).Select(f => f.Substring(0, f.Length - Disk.Leftover.Length)))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (found.Count == 0) Missing = "not found";
        }

        protected override Choice[] Choices() => new[] { new Choice { Name = "everything", Text = Table.Text(line.Tool, "about") ?? "Removes the saved downloads. The next installation takes longer.", Clean = Clean } };

        protected override void Measure(Item item, Func<bool> stop) { long size = found.Sum(f => Disk.Size(f, stop)); item.Found = Ui.Size(size); item.Choices[0].Bytes = size; }

        Outcome Clean()
        {
            var tally = new Tally();
            foreach (string folder in found) Disk.DeleteWhole(folder, tally);
            return tally.Skipped > 0 ? Outcome.Warning("removed " + Ui.Size(tally.Bytes) + ". A part is in use and stays. Close the program and run this again") : tally.ToString();
        }
    }

    /// <summary>Tools that have a command of their own for this.</summary>
    sealed class CacheCommand : Step
    {
        readonly Table.Line line;
        string program;

        public CacheCommand(Table.Line line) { this.line = line; }

        public override string Name => line.Tool;
        protected override string Stays => Table.Text(line.Tool, "stays") ?? "your projects";

        public override void Look()
        {
            string name = line.Where.Split(' ')[0];
            program = Cmd.Find(name, new[] { "miniconda3", "anaconda3", "miniforge3" }.Select(f => Path.Combine(Places.Home, f, "Scripts")).Concat(new[] { Path.Combine(Places.Local, "pnpm") }).ToArray());
            if (program == null) Missing = "not found";
        }

        protected override Choice[] Choices() => new[] { new Choice { Name = "unused files", Text = Table.Text(line.Tool, "about") ?? "Removes downloads that nothing uses any more.", Clean = Clean } };
        protected override void Measure(Item item, Func<bool> stop) => item.Detail = "the command \"" + line.Where + "\"";

        Outcome Clean()
        {
            long before = Disk.Free;
            return Cmd.Run(program, line.Where.Substring(line.Where.IndexOf(' ') + 1), 1800).Code == 0 ? (Outcome)("removed " + Ui.Size(Math.Max(0, Disk.Free - before))) : Outcome.Warning("the program could not do it, skipped");
        }
    }

    /// <summary>Old files in the Temp folder. Files in use are skipped.</summary>
    sealed class OldTemp : Step
    {
        string folder;

        public override string Name => "Temp files";
        protected override string Stays => "newer files and files in use";

        // An installer can unpack files that carry an old date, so the day they appeared here must be old as well.
        static bool IsOld(FileSystemInfo item, int days) => item.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-days) && item.CreationTimeUtc < DateTime.UtcNow.AddDays(-days);

        /// <summary>Claude Code keeps the working files of its sessions here, and a session can stay open for days.</summary>
        static bool IsClaude(string path) => path.IndexOf(@"\Temp\claude\", StringComparison.OrdinalIgnoreCase) >= 0 || path.EndsWith(@"\Temp\claude", StringComparison.OrdinalIgnoreCase);

        public override void Look()
        {
            folder = Path.GetTempPath().TrimEnd('\\');
            if (!Regex.IsMatch(folder, @"\\AppData\\Local\\Temp(\\\d+)?$", RegexOptions.IgnoreCase)) Missing = "in an unusual folder";
        }

        protected override Choice[] Choices() => new[] { 7, 1 }.Select(days => new Choice
        {
            Name = "older than " + Ui.Count(days, "day"), Text = "Removes temporary files that are older than " + (days == 7 ? "a week." : "a day."),
            Clean = () => { var tally = new Tally(); CleanFolder(folder, tally, days); return "removed " + Ui.Size(tally.Bytes) + (tally.Skipped > 0 ? ", kept " + Ui.Count(tally.Skipped, "file") + " in use" : ""); },
        }).ToArray();

        protected override void Measure(Item item, Func<bool> stop)
        {
            long all = 0, week = 0, day = 0;
            foreach (var file in Disk.FilesBelow(folder))
            {
                if (stop()) break;
                all += file.Length;
                if (IsOld(file, 7)) week += file.Length;
                if (IsOld(file, IsClaude(file.FullName) ? 7 : 1)) day += file.Length;
            }
            item.Found = Ui.Size(all); item.Choices[0].Bytes = week; item.Choices[1].Bytes = day;
            item.Detail = Ui.Size(all) + ", " + Ui.Size(week) + " of it older than a week and " + Ui.Size(day) + " older than a day";
        }

        static void CleanFolder(string path, Tally tally, int days)
        {
            int limit = IsClaude(path) ? 7 : days;
            foreach (var file in Disk.Files(path).Where(f => IsOld(f, limit))) Disk.Delete(file, tally);
            foreach (var sub in Disk.Folders(path))
            {
                bool wasOld = IsOld(sub, limit);       // checked first, because deleting files gives the folder a new date
                CleanFolder(sub.FullName, tally, days);
                if (wasOld) Disk.RemoveIfEmpty(sub.FullName);
            }
        }
    }

    /// <summary>Docker: the build cache, unused images and stopped containers. Never volumes.</summary>
    sealed class Docker : Step
    {
        string docker;

        public override string Name => "Docker";
        protected override string Stays => "running containers and all volumes";

        public override void Look()
        {
            docker = Cmd.Find("docker", Path.Combine(Places.ProgramFiles, @"Docker\Docker\resources\bin"));
            if (docker == null) { Missing = "not found"; return; }

            // Docker can be set to control another computer. This app only ever cleans the PC it runs on.
            string host = Environment.GetEnvironmentVariable("DOCKER_HOST");
            if (string.IsNullOrEmpty(host)) host = Cmd.Run(docker, "context inspect --format {{.Endpoints.docker.Host}}", 30).LastLine;
            if (host != "" && !Regex.IsMatch(host, @"^(npipe:/+\./|unix://|tcp://(localhost|127\.|\[::1\]))", RegexOptions.IgnoreCase)) { Missing = "controls another computer"; return; }

            if (Cmd.Run(docker, "info --format {{.ServerVersion}}", 60).Code != 0) { Missing = "not running"; IsHere = true; }
        }

        protected override Choice[] Choices() => new[]
        {
            new Choice { Name = "build cache", Text = "Removes the saved steps of old builds.", Clean = () => Prune("builder prune --all --force") },
            new Choice { Name = "+ unused images", Text = "Also removes images that no container uses.", Clean = () => Prune("builder prune --all --force", "image prune --all --force") },
            new Choice { Name = "+ stopped containers", Text = "Also removes stopped containers and unused networks.", Lost = "Data inside stopped containers is lost. Volumes always stay.", Clean = () => Prune("system prune --all --force") },
        };

        protected override void Measure(Item item, Func<bool> stop)
        {
            long images = 0, containers = 0, builds = 0;
            foreach (string line in Cmd.Run(docker, "system df --format \"{{.Type}} {{.Reclaimable}}\"", 120).Text.Split('\n'))
            {
                if (line.StartsWith("Images")) images = Bytes(line);
                else if (line.StartsWith("Containers")) containers = Bytes(line);
                else if (line.StartsWith("Build Cache")) builds = Bytes(line);
            }
            item.Choices[0].Bytes = builds; item.Choices[1].Bytes = builds + images; item.Choices[2].Bytes = builds + images + containers;
            item.Found = Ui.Size(builds + images + containers);
            item.Detail = Ui.Size(builds) + " of build cache, " + Ui.Size(images) + " of unused images, " + Ui.Size(containers) + " in stopped containers";
        }

        /// <summary>Docker writes sizes such as 1.5GB or 512kB, in steps of 1000.</summary>
        static long Bytes(string text)
        {
            var size = Regex.Match(text, @"([\d.]+)\s*([kKMGT]?)B");
            return size.Success ? (long)(double.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture) * Math.Pow(1000, "KMGT".IndexOf(size.Groups[2].Value.ToUpperInvariant(), StringComparison.Ordinal) + (size.Groups[2].Value == "" ? 0 : 1))) : 0;
        }

        Outcome Prune(params string[] commands)
        {
            long bytes = 0;
            foreach (string command in commands)
            {
                var result = Cmd.Run(docker, command, 3600);
                if (result.Code != 0) return Outcome.Warning("Docker could not do it, skipped");
                bytes += Bytes(Regex.Match(result.Text, @"Total( reclaimed space)?:\s*[\d.]+\s*[kKMGT]?B").Value);
            }
            // Docker Desktop keeps everything in one file that never shrinks.
            bool oneFile = File.Exists(Path.Combine(Places.Local, @"Docker\wsl\disk\docker_data.vhdx"));
            return "removed " + Ui.Size(bytes) + (oneFile ? ". Its disk file keeps its size, but reuses the space" : "");
        }
    }
}
