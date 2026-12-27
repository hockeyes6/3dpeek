using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Peek3D
{
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public Rectangle ToRectangle() { return Rectangle.FromLTRB(Left, Top, Right, Bottom); }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeMessage { public IntPtr Window; public uint Id; public IntPtr W, L; public uint Time; public int X, Y; }

    [ComImport, Guid("8895b1c6-b41f-4c1c-a562-0d564250836f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPreviewHandler
    {
        void SetWindow(IntPtr parent, ref NativeRect area);
        void SetRect(ref NativeRect area);
        void DoPreview();
        void Unload();
        void SetFocus();
        void QueryFocus(out IntPtr window);
        [PreserveSig] int TranslateAccelerator(ref NativeMessage message);
    }

    [ComImport, Guid("b7d14566-0509-4cce-a71f-0a554233bd9b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IInitializeWithFile
    {
        void Initialize([MarshalAs(UnmanagedType.LPWStr)] string path, uint mode);
    }

    [ComImport, Guid("fc4801a3-2ba9-11cf-a229-00aa003d7352"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IObjectWithSite
    {
        void SetSite([MarshalAs(UnmanagedType.IUnknown)] object site);
        void GetSite(ref Guid iid, out IntPtr site);
    }

    [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IOleWindow
    {
        void GetWindow(out IntPtr window);
        void ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enter);
    }

    [ComImport, Guid("fec87aaf-35f9-447a-adb7-20234491401a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPreviewHandlerFrame
    {
        void GetWindowContext(IntPtr info);
        [PreserveSig] int TranslateAccelerator(ref NativeMessage message);
    }

    /// <summary>COM tells the object when programs outside this process connect to it and let go.</summary>
    [ComImport, Guid("00000019-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IExternalConnection
    {
        [PreserveSig] uint AddConnection(uint kind, uint reserved);
        [PreserveSig] uint ReleaseConnection(uint kind, uint reserved, [MarshalAs(UnmanagedType.Bool)] bool lastReleaseCloses);
    }

    /// <summary>What Explorer creates (inside prevhost.exe) each time an STL or 3MF file is selected.</summary>
    /// <remarks>StandardOleMarshalObject keeps every call on the window's own thread. Without it .NET objects are
    /// callable from any thread, the window ends up on one that never handles messages, and the pane hangs.</remarks>
    [ComVisible(true), Guid("4DDBC2A7-5F0B-4B2E-9C36-8A1E6B7D2F51"), ProgId("Peek3D.PreviewHandler"), ClassInterface(ClassInterfaceType.None)]
    public sealed class PreviewHandler : StandardOleMarshalObject, IPreviewHandler, IInitializeWithFile, IObjectWithSite, IOleWindow, IExternalConnection
    {
        IntPtr parent;
        Rectangle area;
        string path;
        Task<Mesh> load;
        CancellationTokenSource cancel;
        HostedPanel panel;
        object site;
        bool warm;
        uint thread;
        int connections;

        public void Initialize(string file, uint mode)
        {
            // Start reading straight away; the window is not needed until DoPreview.
            Abandon();
            if (!warm) { warm = true; thread = KeepWarm.Opened(); }
            path = file;
            cancel = new CancellationTokenSource();
            CancellationToken token = cancel.Token;
            load = Task.Factory.StartNew(delegate { return MeshCache.Get(file, token); }, token);
        }

        public void SetWindow(IntPtr window, ref NativeRect rect)
        {
            parent = window;
            area = rect.ToRectangle();
            if (panel != null) { SetParent(panel.Handle, parent); panel.Bounds = area; }
        }

        public void SetRect(ref NativeRect rect)
        {
            area = rect.ToRectangle();
            if (panel != null) panel.Bounds = area;
        }

        public void DoPreview()
        {
            if (panel != null || parent == IntPtr.Zero || load == null) return;
            panel = new HostedPanel(parent) { Bounds = area };
            panel.CreateControl(); // makes the inner windows too, which a late (background) load relies on
            Task<Mesh> started = load;
            load = null; // the panel owns the result now
            try { panel.ShowFile(path, started); }
            catch (Exception e) { panel.ShowMessage("Can't preview this file: " + e.Message); }
            panel.Update();
            Folder.Prefetch(path, null, 3, 2);
        }

        public void Unload()
        {
            Abandon();
            if (panel != null) { panel.Dispose(); panel = null; }
            path = null;
            if (warm) { warm = false; KeepWarm.Closed(); }
        }

        const uint Strong = 1;

        public uint AddConnection(uint kind, uint reserved)
        {
            return (uint)((kind & Strong) != 0 ? Interlocked.Increment(ref connections) : connections);
        }

        public uint ReleaseConnection(uint kind, uint reserved, bool lastReleaseCloses)
        {
            if ((kind & Strong) == 0) return (uint)connections;
            int left = Interlocked.Decrement(ref connections);
            if (left == 0 && thread != 0)
            {
                if (warm) Unload(); // the file manager went away without saying so
                KeepWarm.EndThread(thread);
                thread = 0;
            }
            return (uint)Math.Max(0, left);
        }

        void Abandon()
        {
            if (cancel != null) cancel.Cancel();
            if (load != null) load.ContinueWith(new Action<Task<Mesh>>(PreviewPanel.Drop));
            load = null;
        }

        public void SetFocus() { if (panel != null) SetFocus(panel.Handle); }

        public void QueryFocus(out IntPtr window) { window = GetFocus(); }

        public int TranslateAccelerator(ref NativeMessage message)
        {
            IPreviewHandlerFrame frame = site as IPreviewHandlerFrame;
            return frame != null ? frame.TranslateAccelerator(ref message) : 1; // S_FALSE
        }

        public void SetSite(object value)
        {
            if (site != null && Marshal.IsComObject(site)) Marshal.ReleaseComObject(site);
            site = value;
        }

        public void GetSite(ref Guid iid, out IntPtr result)
        {
            result = IntPtr.Zero;
            if (site == null) Marshal.ThrowExceptionForHR(unchecked((int)0x80004005));
            IntPtr unknown = Marshal.GetIUnknownForObject(site);
            try { Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, ref iid, out result)); }
            finally { Marshal.Release(unknown); }
        }

        public void GetWindow(out IntPtr window)
        {
            window = panel != null ? panel.Handle : parent;
        }

        public void ContextSensitiveHelp(bool enter) { throw new NotImplementedException(); }

        [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [DllImport("user32.dll")] static extern IntPtr SetFocus(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr GetFocus();

        /// <summary>A panel created directly inside Explorer's window.</summary>
        sealed class HostedPanel : PreviewPanel
        {
            readonly IntPtr host;
            public HostedPanel(IntPtr host) { this.host = host; }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams p = base.CreateParams;
                    p.Parent = host;
                    p.Style |= 0x40000000; // WS_CHILD
                    return p;
                }
            }
        }
    }
}
