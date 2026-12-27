using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

/// <summary>Windows' own Explorer view, with its preview pane switched on, inside a test window.</summary>
static partial class Tests
{
    [ComImport, Guid("71f96385-ddd6-48d3-a0c1-ae06e8b055fb")] class ExplorerBrowser { }

    [ComImport, Guid("dfd3b6b5-c10c-4be9-85f6-a66969f402f6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IExplorerBrowser
    {
        void Initialize(IntPtr parent, ref Peek3D.NativeRect area, ref FolderSettings settings);
        void Destroy();
        void SetRect(IntPtr defer, Peek3D.NativeRect area);
        void SetPropertyBag([MarshalAs(UnmanagedType.LPWStr)] string name);
        void SetEmptyText([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetFolderSettings(ref FolderSettings settings);
        void Advise(IntPtr events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void BrowseToIDList(IntPtr list, uint flags);
        void BrowseToObject([MarshalAs(UnmanagedType.IUnknown)] object o, uint flags);
        void FillFromObject(IntPtr o, uint flags);
        void RemoveAll();
        void GetCurrentView(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object view);
    }

    struct FolderSettings { public uint Mode, Flags; }

    [ComImport, Guid("cde725b0-ccc9-4519-917e-325d72fab4ce"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFolderView
    {
        void GetCurrentViewMode(out uint mode);
        void SetCurrentViewMode(uint mode);
        void GetFolder(ref Guid iid, out IntPtr folder);
        void Item(int index, out IntPtr list);
        void ItemCount(uint flags, out int count);
        void Items(uint flags, ref Guid iid, out IntPtr items);
        void GetSelectionMarkedItem(out int index);
        void GetFocusedItem(out int index);
        void GetItemPosition(IntPtr list, out Point p);
        void GetSpacing(out Point p);
        void GetDefaultSpacing(out Point p);
        [PreserveSig] int GetAutoArrange();
        void SelectItem(int index, uint flags);
    }

    [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceSource { [PreserveSig] int QueryService(ref Guid service, ref Guid iid, out IntPtr result); }

    [ComImport, Guid("e07010ec-bc17-44c0-97b0-46c7c95b9edc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IExplorerPaneVisibility { [PreserveSig] int GetPaneState(ref Guid pane, out uint state); }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    sealed class PaneSite : IServiceSource, IExplorerPaneVisibility
    {
        public int QueryService(ref Guid service, ref Guid iid, out IntPtr result)
        {
            result = IntPtr.Zero;
            if (service != typeof(IExplorerPaneVisibility).GUID) return unchecked((int)0x80004002);
            IntPtr me = Marshal.GetIUnknownForObject(this);
            try { return Marshal.QueryInterface(me, ref iid, out result); }
            finally { Marshal.Release(me); }
        }

        public int GetPaneState(ref Guid pane, out uint state)
        {
            state = pane == new Guid("893c63d1-45c8-4d17-be19-223be71be365") ? 0x10001u : 0x10002u; // preview pane on, the rest off
            return 0;
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr ILCreateFromPathW(string path);

    static void Pane(string folder, string output)
    {
        using (Form host = new Form { Text = "3DPeek Explorer pane test", ClientSize = new Size(1300, 620), ShowInTaskbar = false })
        {
            host.Show();
            IExplorerBrowser browser = (IExplorerBrowser)new ExplorerBrowser();
            ((Peek3D.IObjectWithSite)browser).SetSite(new PaneSite());
            Peek3D.NativeRect area = new Peek3D.NativeRect { Right = 1300, Bottom = 620 };
            FolderSettings settings = new FolderSettings { Mode = 3 }; // list
            browser.SetOptions(2); // with frames, which is where the pane lives
            browser.Initialize(host.Handle, ref area, ref settings);
            browser.BrowseToIDList(ILCreateFromPathW(folder), 0);
            Pump(1500);
            Guid iid = typeof(IFolderView).GUID;
            object view;
            browser.GetCurrentView(ref iid, out view);
            IFolderView files = (IFolderView)view;
            int count;
            files.ItemCount(2, out count);
            List<Bitmap> shots = new List<Bitmap>();
            for (int i = 0; i < Math.Min(count, 6); i++)
            {
                files.SelectItem(i, 1 | 4 | 8 | 16);
                Pump(i == 0 ? 2500 : 900);
                shots.Add(Capture(host));
            }
            using (Bitmap sheet = new Bitmap(host.Width * 2, host.Height * ((shots.Count + 1) / 2)))
            using (Graphics g = Graphics.FromImage(sheet))
            {
                for (int i = 0; i < shots.Count; i++) g.DrawImageUnscaled(shots[i], i % 2 * host.Width, i / 2 * host.Height);
                sheet.Save(output, ImageFormat.Png);
            }
            Console.WriteLine(count + " files, wrote " + output);
            browser.Destroy();
        }
    }
}
