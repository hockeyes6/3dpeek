using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Peek3D;

/// <summary>
/// Tests.exe parse | 3mf | compare expected.txt | render folder out.png [ext] | explorer folder [ext] | prevhost folder [ext] | mouse file out.png | pane folder out.png
/// (prevhost, mouse and pane need 3DPeek installed; set PEEK_SOFTWARE to try in-process tests without the graphics card; ext is stl or 3mf, default both)
/// </summary>
static partial class Tests
{
    static int failures;

    static void Expect(bool ok, string what)
    {
        Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what);
        if (!ok) failures++;
    }

    [STAThread]
    static int Main(string[] a)
    {
        string ext = a.Length > 1 && (a[a.Length - 1] == "stl" || a[a.Length - 1] == "3mf") ? a[a.Length - 1] : null;
        if (Environment.GetEnvironmentVariable("PEEK_SOFTWARE") != null) Gpu.ForceSoftware = true;
        if (a[0] == "parse") Parse();
        else if (a[0] == "pane") Pane(a[1], a[2]);
        else if (a[0] == "3mf") ThreeMfTests();
        else if (a[0] == "compare") Compare(a[1]);
        else if (a[0] == "render") Render(a[1], a[2], ext);
        else if (a[0] == "explorer") Explorer(a[1], false, ext);
        else if (a[0] == "mouse") Mouse(a[1], a[2]);
        else if (a[0] == "prevhost") Explorer(a[1], true, ext);
        return failures == 0 ? 0 : 1;
    }

    static List<string> Files(string folder, string ext)
    {
        return Directory.GetFiles(folder, "*.*", SearchOption.AllDirectories)
            .Where(f => Folder.IsModel(f) && (ext == null || f.EndsWith("." + ext, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    // ---- parser -------------------------------------------------------------------

    static byte[] Binary(string header, float[] coords, uint? declared)
    {
        MemoryStream m = new MemoryStream();
        BinaryWriter w = new BinaryWriter(m);
        w.Write(Encoding.ASCII.GetBytes(header.PadRight(80)));
        w.Write(declared ?? (uint)(coords.Length / 9));
        for (int i = 0; i < coords.Length; i += 9)
        {
            w.Write(0f); w.Write(0f); w.Write(0f);
            for (int k = 0; k < 9; k++) w.Write(coords[i + k]);
            w.Write((ushort)0);
        }
        return m.ToArray();
    }

    /// <summary>Parse with junk after the data, as in a reused buffer.</summary>
    static Mesh Load(byte[] data, CancellationToken cancel)
    {
        byte[] padded = Enumerable.Repeat((byte)0x35, data.Length + 4096).ToArray();
        data.CopyTo(padded, 0);
        return Loader.Parse(padded, data.Length, cancel);
    }

    static bool Rejects(byte[] data)
    {
        try { Load(data, CancellationToken.None); return false; }
        catch (InvalidDataException) { return true; }
    }

    static bool Box(Mesh m, int tris, params double[] b)
    {
        double[] got = { m.MinX, m.MinY, m.MinZ, m.MaxX, m.MaxY, m.MaxZ };
        return m.Triangles == tris && got.Zip(b, (x, y) => Math.Abs(x - y) < 1e-4).All(x => x);
    }

    static void Parse()
    {
        CancellationToken none = CancellationToken.None;
        float[] two = { 0, 0, 0, 10, 0, 0, 0, 20, 0, 0, 0, 0, 10, 0, 0, 0, 0, -30 };
        Expect(Box(Load(Binary("", two, null), none), 2, 0, 0, -30, 10, 20, 0), "binary");
        Expect(Box(Load(Binary("solid facet normal", two, null), none), 2, 0, 0, -30, 10, 20, 0), "binary whose header says 'solid facet'");
        byte[] good = Binary("", two, null);
        Expect(Box(Load(good.Take(good.Length - 20).ToArray(), none), 1, 0, 0, 0, 10, 20, 0), "truncated binary shows what is there");
        Expect(Box(Load(Binary("", two, 4000000000), none), 2, 0, 0, -30, 10, 20, 0), "binary with a wrong count");
        Expect(Box(Load(good.Concat(new byte[7]).ToArray(), none), 2, 0, 0, -30, 10, 20, 0), "binary with trailing bytes");
        float[] nan = (float[])two.Clone(); nan[10] = float.NaN;
        Expect(Box(Load(Binary("", nan, null), none), 2, 0, 0, 0, 10, 20, 0), "NaN triangle ignored");

        string text = "solid vertex part\r\n facet normal 0 0 1\r\n  outer loop\r\n   vertex 0 0 0\r\n   vertex 1.0e+01 0 0\r\n   vertex 0 +2.5E1 -.5\r\n  endloop\r\n endfacet\r\nendsolid\r\n";
        Expect(Box(Load(Encoding.ASCII.GetBytes(text), none), 1, 0, 0, -.5, 10, 25, 0), "text, exponents, 'vertex' in the name");
        Expect(Box(Load(Encoding.ASCII.GetBytes(text.ToUpperInvariant().Replace("\r\n", "\n")), none), 1, 0, 0, -.5, 10, 25, 0), "uppercase text, unix newlines");

        float[] many = new float[300000 * 9];
        for (int i = 0; i < many.Length; i++) many[i] = (i * 7919L % 100003) / 1000f;
        many[many.Length - 1] = 500;
        Expect(Math.Abs(Load(Binary("", many, null), none).MaxZ - 500) < 1e-3, "300k triangles, last one counted (parallel path)");

        // A flat plate with a spike at its +X, front corner: seen from the front the spike must be on the right.
        string temp = Path.GetTempFileName();
        File.WriteAllBytes(temp, Binary("", new float[] { 0, 0, 0, 10, 0, 0, 0, 10, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0, 9, 0, 0, 10, 0, 0, 9.5f, 0, 10 }, null));
        using (Bitmap b = Snapshot.Render(temp, 200, 200))
        {
            int spike = -1;
            for (int y = 0; y < 200 && spike < 0; y++)
                for (int x = 0; x < 200 && spike < 0; x++)
                    if (b.GetPixel(x, y).B - b.GetPixel(x, y).R > 25) spike = x;
            Expect(spike > 110, "picture is not mirrored (spike at x=" + spike + " of 200)");
        }
        File.Delete(temp);

        Expect(Rejects(new byte[0]), "empty file rejected");
        Expect(Rejects(new byte[40]), "tiny file rejected");
        Expect(Rejects(new byte[84]), "zero triangles rejected");
        Expect(Rejects(Encoding.ASCII.GetBytes("solid x\nfacet\nendsolid x\n")), "text without triangles rejected");
    }

    // ---- pictures -----------------------------------------------------------------

    static void Render(string folder, string output, string ext)
    {
        List<string> files = Files(folder, ext).OrderByDescending(f => new FileInfo(f).Length).ToList();
        int step = Math.Max(1, files.Count / 12);
        files = files.Where((f, i) => i % step == 0).Take(12).ToList();
        const int w = 420, h = 340;
        using (Bitmap sheet = new Bitmap(w * 4, h * 3))
        using (Graphics g = Graphics.FromImage(sheet))
        {
            for (int i = 0; i < files.Count; i++)
                using (Bitmap b = Snapshot.Render(files[i], w, h))
                {
                    g.DrawImageUnscaled(b, i % 4 * w, i / 4 * h);
                    g.DrawString(Path.GetFileName(files[i]), SystemFonts.DefaultFont, Brushes.White, i % 4 * w + 6, i / 4 * h + 6);
                }
            sheet.Save(output, ImageFormat.Png);
        }
        Console.WriteLine("wrote " + output);
    }

    // ---- the exact call sequence Explorer makes, timed ------------------------------

    static void Explorer(string folder, bool realHost, string ext)
    {
        List<string> files = Files(folder, ext);
        files.Sort(StringComparer.OrdinalIgnoreCase);
        using (Form host = new Form { Text = "3DPeek test host", ClientSize = new Size(900, 800), ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) })
        {
            host.Show();
            NativeRect rect = new NativeRect { Right = 900, Bottom = 800 };
            List<double> times = new List<double>();
            Process self = Process.GetCurrentProcess();
            int hostId = 0;
            for (int pass = 1; pass <= 3; pass++)
            {
                times.Clear();
                double first = 0;
                foreach (string f in files)
                {
                    Stopwatch s = Stopwatch.StartNew();
                    IPreviewHandler h = realHost ? CreateInPrevhost() : new PreviewHandler();
                    ((IInitializeWithFile)h).Initialize(f, 0);
                    h.SetWindow(host.Handle, ref rect);
                    h.DoPreview();
                    if (hostId == 0)
                    {
                        IntPtr window;
                        ((IOleWindow)h).GetWindow(out window);
                        GetWindowThreadProcessId(window, out hostId);
                        Thread.Sleep(300);
                        IntPtr reply;
                        Expect(SendMessageTimeout(window, 0, IntPtr.Zero, IntPtr.Zero, 2, 1000, out reply) != IntPtr.Zero, "preview window responds to input");
                    }
                    double ms = s.Elapsed.TotalMilliseconds;
                    if (times.Count == 0) first = ms;
                    times.Add(ms);
                    Application.DoEvents();
                    if (pass == 1) Thread.Sleep(15);
                    h.Unload();
                    if (realHost) Marshal.FinalReleaseComObject(h);
                }
                times.Sort();
                self.Refresh();
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "pass {0}: {1} files  first {2:0.0} ms  median {3:0.0}  p95 {4:0.0}  max {5:0.0}   private {6} MB  handles {7}  gdi/user {8}/{9}  models {10} MB  managed {11} MB",
                    pass, times.Count, first, times[times.Count / 2], times[(int)(times.Count * .95)], times[times.Count - 1],
                    self.PrivateMemorySize64 >> 20, self.HandleCount, GetGuiResources(self.Handle, 0), GetGuiResources(self.Handle, 1), Mesh.LiveBytes >> 20, GC.GetTotalMemory(false) >> 20));
            }
            if (realHost)
            {
                Thread.Sleep(1500); // handler threads are ended half a second after their last use
                Process p = Process.GetProcesses().FirstOrDefault(x => x.Id == hostId && x.ProcessName == "prevhost");
                Expect(p != null, "prevhost stays warm");
                if (p != null)
                    Expect(p.Threads.Count < 40 + Environment.ProcessorCount, // the thread pool keeps one per core
                         "prevhost releases finished threads: " + p.Threads.Count + " threads, " + p.HandleCount + " handles, " + (p.PrivateMemorySize64 >> 20) + " MB");
            }
        }
    }

    // ---- rotate and zoom in the real host, with before/after pictures ------------------

    static Bitmap Capture(Form host)
    {
        Bitmap b = new Bitmap(host.Width, host.Height);
        using (Graphics g = Graphics.FromImage(b))
        {
            IntPtr dc = g.GetHdc();
            PrintWindow(host.Handle, dc, 2);
            g.ReleaseHdc(dc);
        }
        return b;
    }

    static void Pump(int ms) { for (int i = 0; i < ms / 10; i++) { Application.DoEvents(); Thread.Sleep(10); } }

    static int Difference(Bitmap a, Bitmap b)
    {
        int n = 0;
        for (int y = 40; y < a.Height; y += 4) for (int x = 0; x < a.Width; x += 4) if (a.GetPixel(x, y) != b.GetPixel(x, y)) n++;
        return n;
    }

    static void Mouse(string file, string output)
    {
        using (Form host = new Form { Text = "3DPeek test host", ClientSize = new Size(640, 560), ShowInTaskbar = false })
        {
            host.Show();
            NativeRect rect = new NativeRect { Right = 640, Bottom = 560 };
            IPreviewHandler h = CreateInPrevhost();
            ((IInitializeWithFile)h).Initialize(file, 0);
            h.SetWindow(host.Handle, ref rect);
            h.DoPreview();
            Pump(400);
            IntPtr panel, view;
            ((IOleWindow)h).GetWindow(out panel);
            view = GetWindow(panel, 5); // first child: the 3D area
            Bitmap start = Capture(host);
            PostMessage(view, 0x201, (IntPtr)1, (IntPtr)(200 << 16 | 200));
            int dy = file.EndsWith(".3mf", StringComparison.OrdinalIgnoreCase) ? -8 : 3; // coloured parts are often printed face down, so look from below
            for (int i = 1; i <= 20; i++) PostMessage(view, 0x200, (IntPtr)1, (IntPtr)((200 + i * dy) << 16 & 0x7FFF0000 | (200 + i * 8)));
            PostMessage(view, 0x202, IntPtr.Zero, (IntPtr)((200 + 20 * dy) << 16 | 360));
            Pump(400);
            Bitmap rotated = Capture(host);
            PostMessage(view, 0x20A, (IntPtr)(360 << 16), IntPtr.Zero);
            Pump(300);
            Bitmap zoomed = Capture(host);
            rect.Right = 420;
            h.SetRect(ref rect);
            Pump(300);
            Bitmap narrow = Capture(host);
            Expect(Difference(start, rotated) > 500, "dragging rotates");
            Expect(Difference(rotated, zoomed) > 500, "wheel zooms");
            using (Bitmap sheet = new Bitmap(start.Width * 4, start.Height))
            using (Graphics g = Graphics.FromImage(sheet))
            {
                int x = 0;
                foreach (Bitmap b in new[] { start, rotated, zoomed, narrow }) { g.DrawImageUnscaled(b, x, 0); x += b.Width; }
                sheet.Save(output, ImageFormat.Png);
            }
            h.Unload();
            Marshal.FinalReleaseComObject(h);
        }
    }

    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint which);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);

    /// <summary>Same activation Explorer uses: out of process, through the registration.</summary>
    static IPreviewHandler CreateInPrevhost()
    {
        Guid clsid = typeof(PreviewHandler).GUID, iid = typeof(IPreviewHandler).GUID;
        object o;
        CoCreateInstance(ref clsid, IntPtr.Zero, 4, ref iid, out o);
        return (IPreviewHandler)o;
    }

    [DllImport("ole32.dll", PreserveSig = false)]
    static extern void CoCreateInstance(ref Guid clsid, IntPtr outer, int context, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr process, int kind);
}
