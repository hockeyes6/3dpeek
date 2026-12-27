using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

/// <summary>
/// Installs for the current user only, so it needs no administrator rights.
///   3DPeek-Setup.exe [/quiet] [/dir:"folder"]      install or update
///   3DPeek-Setup.exe /uninstall [/quiet]           remove (Windows' "Installed apps" runs the copy left in the folder)
/// </summary>
static class Setup
{
    public const string Name = "3DPeek";
    const string Clsid = "{4DDBC2A7-5F0B-4B2E-9C36-8A1E6B7D2F51}";
    const string AppId = "{B6F0E0B4-3C0E-4E0F-9A53-6C1D2E7A9B40}"; // its own prevhost.exe, so other previews are unaffected
    const string PreviewSlot = @"shellex\{8895b1c6-b41f-4c1c-a562-0d564250836f}";
    const string Classes = @"Software\Classes\";
    const string HandlerList = @"Software\Microsoft\Windows\CurrentVersion\PreviewHandlers";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Name;
    const string OwnKey = @"Software\" + Name;
    const string Copy = "3DPeek-Setup.exe";
    static readonly string[] Types = { ".stl", ".3mf" };
    static readonly string[] Payload = { "3DPeek.Core.dll", "3DPeek.exe", "LICENSE" };

    static string ProgId(string type) { return "Peek3D" + type; } // a ProgID may not start with a digit

    static string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\" + Name);

    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool quiet = args.Contains("/quiet", StringComparer.OrdinalIgnoreCase), remove = args.Contains("/uninstall", StringComparer.OrdinalIgnoreCase);
        string dir = args.FirstOrDefault(a => a.StartsWith("/dir:", StringComparison.OrdinalIgnoreCase));
        string installed = InstalledFolder();
        if (dir != null) folder = Path.GetFullPath(dir.Substring(5));
        else if (installed != null) folder = installed;

        try
        {
            string problem = Problem();
            if (problem != null && !remove) throw new InvalidOperationException(problem);
            if (remove)
            {
                if (!quiet && MessageBox.Show("Remove 3DPeek from this PC?", Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;
                Uninstall();
                if (!quiet) MessageBox.Show("3DPeek was removed.", Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else if (quiet) Install();
            else Application.Run(new SetupForm(installed != null));
            return 0;
        }
        catch (Exception e)
        {
            if (!quiet) MessageBox.Show(e.Message, Name + " Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }
    }

    static string Problem()
    {
        if (!Environment.Is64BitOperatingSystem) return "3DPeek needs 64-bit Windows.";
        object release = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full", "Release", 0);
        if (!(release is int) || (int)release < 394802 || Environment.OSVersion.Version.Major == 6 && Environment.OSVersion.Version.Minor < 2)
            return "3DPeek needs Windows 10 or 11 with its updates installed.";
        return null;
    }

    static string InstalledFolder()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UninstallKey)) return k == null ? null : k.GetValue("InstallLocation") as string;
    }

    public static string Viewer { get; private set; }

    public static void Install()
    {
        // Each build has its own folder, because Windows keeps the DLL open while a preview is showing.
        Assembly me = Assembly.GetExecutingAssembly();
        Dictionary<string, byte[]> files = Payload.ToDictionary(n => n, n => Resource(me, n));
        string build;
        using (SHA256 sha = SHA256.Create())
            build = BitConverter.ToString(sha.ComputeHash(files.Values.SelectMany(b => b).ToArray())).Replace("-", "").Substring(0, 12);
        string dir = Path.Combine(folder, build);
        Directory.CreateDirectory(dir);
        foreach (KeyValuePair<string, byte[]> f in files)
        {
            string path = Path.Combine(dir, f.Key);
            if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(f.Value)) File.WriteAllBytes(path, f.Value);
        }
        string copy = Path.Combine(folder, Copy), dll = Path.Combine(dir, Payload[0]);
        Viewer = Path.Combine(dir, Payload[1]);
        if (!Same(copy, Application.ExecutablePath)) File.WriteAllBytes(copy, File.ReadAllBytes(Application.ExecutablePath)); // plain bytes: leaves the "from the internet" mark behind

        // The preview handler
        Set(Classes + @"CLSID\" + Clsid, "", "3DPeek Preview", "DisplayName", "3DPeek Preview", "AppID", AppId);
        Set(Classes + @"CLSID\" + Clsid + @"\InprocServer32", "", "mscoree.dll", "ThreadingModel", "Apartment", "Class", "Peek3D.PreviewHandler",
            "Assembly", AssemblyName.GetAssemblyName(dll).FullName, "RuntimeVersion", "v4.0.30319", "CodeBase", "file:///" + dll.Replace('\\', '/'));
        Set(Classes + @"AppID\" + AppId, "", "3DPeek Preview Host", "DllSurrogate", Path.Combine(Environment.SystemDirectory, "prevhost.exe"));
        Set(HandlerList, Clsid, "3DPeek Preview");
        foreach (string type in Types)
        {
            string slot = Classes + type + @"\" + PreviewSlot, before = Get(slot, "");
            if (before != null && before != Clsid) Set(OwnKey, "Previous" + type, before); // put back by Uninstall
            Set(slot, "", Clsid);

            // "Open with" only; the default app stays what it was
            Set(Classes + ProgId(type), "", type == ".stl" ? "STL model" : "3MF model");
            Set(Classes + ProgId(type) + @"\Application", "ApplicationName", Name);
            Set(Classes + ProgId(type) + @"\shell\open\command", "", "\"" + Viewer + "\" \"%1\"");
            Set(Classes + type + @"\OpenWithProgids", ProgId(type), "");
        }

        Shortcut(ShortcutPath, Viewer);
        Set(UninstallKey, "DisplayName", Name, "DisplayVersion", me.GetName().Version.ToString(3), "DisplayIcon", Viewer, "InstallLocation", folder,
            "UninstallString", "\"" + copy + "\" /uninstall", "QuietUninstallString", "\"" + copy + "\" /uninstall /quiet");
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("NoModify", 1);
            k.SetValue("NoRepair", 1);
            k.SetValue("EstimatedSize", (int)((files.Values.Sum(b => (long)b.Length) + new FileInfo(copy).Length) / 1024));
        }

        StopPreviewHosts();
        foreach (string old in Directory.GetDirectories(folder)) if (!Same(old, dir) && Directory.GetFiles(old, Payload[0]).Length > 0) Delete(old, 1);
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    static void Uninstall()
    {
        foreach (string type in Types)
        {
            string slot = Classes + type + @"\" + PreviewSlot, before = Get(OwnKey, "Previous" + type);
            if (Get(slot, "") == Clsid)
            {
                if (before != null) Set(slot, "", before); else Registry.CurrentUser.DeleteSubKeyTree(slot, false);
            }
            Registry.CurrentUser.DeleteSubKeyTree(Classes + ProgId(type), false);
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Classes + type + @"\OpenWithProgids", true)) if (k != null) k.DeleteValue(ProgId(type), false);
            foreach (string empty in new[] { @"\OpenWithProgids", @"\shellex", "" }) RemoveIfEmpty(Classes + type + empty);
        }
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(HandlerList, true)) if (k != null) k.DeleteValue(Clsid, false);
        foreach (string key in new[] { Classes + @"CLSID\" + Clsid, Classes + @"AppID\" + AppId, OwnKey, UninstallKey }) Registry.CurrentUser.DeleteSubKeyTree(key, false);
        File.Delete(ShortcutPath);
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

        foreach (Process p in Process.GetProcessesByName(Name))
            try { if (p.MainModule.FileName.StartsWith(folder + @"\", StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(3000); } }
            catch (Exception e) { if (!(e is InvalidOperationException || e is System.ComponentModel.Win32Exception)) throw; }

        // Only what Install put there: with /dir the folder may hold other things.
        if (!Directory.Exists(folder)) return;
        foreach (string dir in Directory.GetDirectories(folder)) if (Directory.GetFiles(dir, Payload[0]).Length > 0) { StopPreviewHosts(); Delete(dir, 10); }
        string copy = Path.Combine(folder, Copy);
        try
        {
            // A running program cannot be deleted, but it can be moved out of the way.
            if (Same(copy, Application.ExecutablePath)) File.Move(copy, Path.Combine(Path.GetTempPath(), "3DPeek-removed-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp"));
            else File.Delete(copy);
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void Delete(string dir, int tries)
    {
        for (int i = 0; i < tries; i++)
        {
            try { foreach (string n in Payload) File.Delete(Path.Combine(dir, n)); Directory.Delete(dir); return; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Thread.Sleep(200);
        }
    }

    /// <summary>End the background process that shows previews, or the old version would stay in use for minutes.</summary>
    static void StopPreviewHosts()
    {
        try
        {
            using (ManagementObjectSearcher search = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'prevhost.exe'"))
                foreach (ManagementObject o in search.Get())
                {
                    string line = o["CommandLine"] as string;
                    if (line == null || line.IndexOf(Clsid, StringComparison.OrdinalIgnoreCase) < 0 && line.IndexOf(AppId, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    using (Process p = Process.GetProcessById((int)(uint)o["ProcessId"])) { p.Kill(); p.WaitForExit(3000); }
                }
        }
        catch (ManagementException) { }
        catch (COMException) { }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    // ---- small helpers -------------------------------------------------------------

    static byte[] Resource(Assembly from, string name)
    {
        using (Stream s = from.GetManifestResourceStream(name))
        using (MemoryStream m = new MemoryStream()) { s.CopyTo(m); return m.ToArray(); }
    }

    static bool Same(string a, string b) { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }

    static void Set(string key, params string[] namesAndValues)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(key))
            for (int i = 0; i < namesAndValues.Length; i += 2) k.SetValue(namesAndValues[i], namesAndValues[i + 1]);
    }

    static string Get(string key, string name)
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key)) return k == null ? null : k.GetValue(name) as string;
    }

    static void RemoveIfEmpty(string key)
    {
        bool empty;
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key)) empty = k != null && k.SubKeyCount == 0 && k.ValueCount == 0;
        if (empty) Registry.CurrentUser.DeleteSubKey(key, false);
    }

    static string ShortcutPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name + ".lnk"); } }

    static void Shortcut(string path, string target)
    {
        IShellLinkW link = (IShellLinkW)new ShellLink();
        link.SetPath(target);
        link.SetWorkingDirectory("");
        link.SetDescription("Look through STL and 3MF files");
        ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(path, true);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath(StringBuilder path, int size, IntPtr data, uint flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription(StringBuilder text, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory(StringBuilder dir, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments(StringBuilder args, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation(StringBuilder path, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    [DllImport("shell32.dll")] static extern void SHChangeNotify(int what, uint flags, IntPtr a, IntPtr b);
}
