using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WinDevCleaner
{
    /// <summary>Shows what usually fills the drive, biggest first. It only measures; it never deletes anything.</summary>
    static class SpaceReport
    {
        sealed class Item
        {
            public string Name, Path, Tip;
            public long Bytes;

            public Item(string name, string path, string tip) { Name = name; Path = path; Tip = tip; }
        }

        public static void Show()
        {
            Ui.Title("Where the space on " + Places.Drive.TrimEnd('\\') + " is (nothing is deleted here)");
            Ui.Line("    Measuring, this can take a minute...", ConsoleColor.DarkGray);

            string home = Places.Home, local = Places.Local, drive = Places.Drive;
            var files = new List<Item>
            {
                new Item("Docker data disk", Path.Combine(local, @"Docker\wsl\disk\docker_data.vhdx"), "its size stays, but Docker reuses cleaned space"),
                new Item("Hibernation file", Path.Combine(drive, "hiberfil.sys"), "if you never hibernate: powercfg /h off (as administrator)"),
                new Item("Page file", Path.Combine(drive, "pagefile.sys"), "managed by Windows, leave it"),
            };
            files.AddRange(LinuxDisks());
            var folders = new List<Item>
            {
                new Item("Previous Windows", Path.Combine(drive, "Windows.old"), "Settings > System > Storage > Temporary files"),
                new Item("uv cache", Path.Combine(local, @"uv\cache"), "cleaned by this app"),
                new Item("npm and npx cache", Path.Combine(local, "npm-cache"), "cleaned by this app"),
                new Item("NuGet packages", Path.Combine(home, @".nuget\packages"), "dotnet nuget locals all --clear"),
                new Item("Hugging Face models", Path.Combine(home, @".cache\huggingface"), "delete models you no longer use"),
                new Item("LM Studio models", Path.Combine(home, ".lmstudio"), "delete models you no longer use"),
                new Item("Ollama models", Environment.GetEnvironmentVariable("OLLAMA_MODELS") ?? Path.Combine(home, @".ollama\models"), "ollama rm <model>"),
                new Item("VS Code data", Path.Combine(Places.Roaming, "Code"), "mostly caches of old projects"),
                new Item("Temp files", Path.GetTempPath(), "this app removes files older than 7 days"),
                new Item("Downloads", Path.Combine(home, "Downloads"), "look for old installers"),
            };

            foreach (var file in files.Where(IsOnDrive)) file.Bytes = Disk.FileSize(file.Path);
            Parallel.ForEach(folders.Where(IsOnDrive), new ParallelOptions { MaxDegreeOfParallelism = 4 }, folder => folder.Bytes = Disk.Size(folder.Path));
            var bin = new RecycleBinInfo { Size = Marshal.SizeOf(typeof(RecycleBinInfo)) };
            if (!Places.Testing && SHQueryRecycleBinW(drive, ref bin) == 0) files.Add(new Item("Recycle Bin", drive, "empty it") { Bytes = bin.Bytes });

            const long TooSmallToMatter = 100L << 20;
            foreach (var item in files.Concat(folders).Where(i => i.Bytes >= TooSmallToMatter).OrderByDescending(i => i.Bytes))
            {
                var color = item.Bytes >= 50L << 30 ? ConsoleColor.Red : item.Bytes >= 10L << 30 ? ConsoleColor.Yellow : ConsoleColor.Gray;
                Ui.Line("    " + Ui.Size(item.Bytes).PadLeft(9) + "  " + item.Name.PadRight(22) + " " + item.Tip, color);
            }
        }

        static bool IsOnDrive(Item item) => item.Path.StartsWith(Places.Drive, StringComparison.OrdinalIgnoreCase);

        static IEnumerable<Item> LinuxDisks()
        {
            if (Places.Testing) yield break;
            using (var all = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
            {
                foreach (string id in all?.GetSubKeyNames() ?? new string[0])
                    using (var one = all.OpenSubKey(id))
                        if (one?.GetValue("DistributionName") is string name && one.GetValue("BasePath") is string folder && name != "docker-desktop")
                            yield return new Item("Linux: " + name, Path.Combine(Disk.Plain(folder), "ext4.vhdx"), "clean up inside this Linux");
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RecycleBinInfo { public int Size; public long Bytes; public long Files; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBinW(string drive, ref RecycleBinInfo info);
    }
}
