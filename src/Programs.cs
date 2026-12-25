using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace WinDevCleaner
{
    /// <summary>
    /// Finds out which program has a file open, and closes it. Windows itself answers this question (Restart Manager), so it also works
    /// for browsers and apps this app has never heard of.
    /// </summary>
    static class Programs
    {
        /// <summary>Programs that hold one of these files. Without programs of Windows, services, terminals, and everything this app itself runs in.</summary>
        public static List<Process> Using(IEnumerable<string> files)
        {
            var found = new List<Process>();
            var names = files.Take(500).Select(Disk.Plain).ToArray();
            if (Places.Testing || names.Length == 0 || RmStartSession(out uint session, 0, new StringBuilder(64)) != 0) return found;
            try
            {
                if (RmRegisterResources(session, (uint)names.Length, names, 0, IntPtr.Zero, 0, null) != 0) return found;
                uint count = 0, reasons = 0;
                RmGetList(session, out uint needed, ref count, null, ref reasons);
                if (needed == 0) return found;
                var all = new Info[needed + 5];
                count = (uint)all.Length;
                if (RmGetList(session, out needed, ref count, all, ref reasons) != 0) return found;
                foreach (var info in all.Take((int)count).Where(i => i.Type <= OtherWindow && !Mine.Contains(i.Id)))
                    try { found.Add(Process.GetProcessById(info.Id)); }
                    catch (ArgumentException) { }           // it ended in the meantime
            }
            finally { RmEndSession(session); }
            return found;
        }

        /// <summary>This app and every program it was started from, for example the terminal. Closing one of them would stop the cleaning halfway.</summary>
        static readonly HashSet<int> Mine = FindMine();

        static HashSet<int> FindMine()
        {
            var mine = new HashSet<int> { Process.GetCurrentProcess().Id };
            try
            {
                var parents = new Dictionary<int, int>();
                using (var search = new ManagementObjectSearcher("SELECT ProcessId, ParentProcessId FROM Win32_Process"))
                using (var all = search.Get())
                    foreach (ManagementObject p in all) parents[Convert.ToInt32(p["ProcessId"])] = Convert.ToInt32(p["ParentProcessId"]);
                for (int id = mine.First(); parents.TryGetValue(id, out int parent) && mine.Add(parent);) id = parent;
            }
            catch (Exception e) when (e is ManagementException || e is COMException || e is UnauthorizedAccessException) { }
            return mine;
        }

        public static string NameOf(Process program)
        {
            try
            {
                string name = program.MainModule.FileVersionInfo.FileDescription;
                return string.IsNullOrWhiteSpace(name) ? program.ProcessName : name.Trim();
            }
            catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception || e is System.IO.IOException) { return "a program"; }
        }

        /// <summary>Asks the programs to close, and ends those that only hide in the corner of the screen instead.</summary>
        public static void Close(List<Process> programs)
        {
            if (Places.Testing || programs.Count == 0) return;
            foreach (var p in programs) Ignore(() => p.CloseMainWindow());
            for (int i = 0; i < 24 && programs.Any(IsRunning); i++) Thread.Sleep(250);
            foreach (var p in programs.Where(IsRunning)) Ignore(p.Kill);
            Thread.Sleep(1000);
        }

        static bool IsRunning(Process program)
        {
            try { return !program.HasExited; }
            catch (System.ComponentModel.Win32Exception) { return false; }      // it belongs to another user
        }

        static void Ignore(Action action)
        {
            try { action(); }
            catch (InvalidOperationException) { }                       // it closed by itself in the meantime
            catch (System.ComponentModel.Win32Exception) { }            // it belongs to another user
        }

        const int OtherWindow = 2;      // 0 = unknown, 1 and 2 = with a window. Higher numbers are services, Explorer, consoles and parts of Windows

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Info
        {
            public int Id;
            public System.Runtime.InteropServices.ComTypes.FILETIME Started;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string App;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
            public int Type;
            public uint Status, Session;
            [MarshalAs(UnmanagedType.Bool)] public bool CanRestart;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint session, int flags, StringBuilder key);
        [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint session);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint session, uint files, string[] names, uint programs, IntPtr list, uint services, string[] services2);
        [DllImport("rstrtmgr.dll")] static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] Info[] programs, ref uint reasons);
    }
}
