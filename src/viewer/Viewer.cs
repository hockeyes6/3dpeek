using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Peek3D
{
    /// <summary>File list on the left, model on the right. Hold the down arrow to flip through a folder.</summary>
    sealed partial class ViewerForm : Form
    {
        readonly ListBox list = new ListBox();
        readonly PreviewPanel preview = new PreviewPanel();
        readonly SplitContainer split = new SplitContainer();
        List<string> files = new List<string>();
        string folder;

        public ViewerForm(string start)
        {
            Text = "3DPeek";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = new Font("Segoe UI", 9f);
            AutoScaleDimensions = new SizeF(96,96);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Theme.Strip;
            ForeColor = Theme.Text;
            KeyPreview = true;
            AllowDrop = true;
            StartPosition = FormStartPosition.CenterScreen;
            Rectangle screen = Screen.FromPoint(Cursor.Position).WorkingArea;
            Size = new Size(screen.Width * 2 / 3, screen.Height * 3 / 4);

            list.Dock = DockStyle.Fill;
            list.BorderStyle = BorderStyle.None;
            list.IntegralHeight = false;
            list.BackColor = Theme.Strip;
            list.ForeColor = Theme.Text;
            list.DrawMode = DrawMode.OwnerDrawFixed;
            list.ItemHeight = Font.Height + 8;
            list.DrawItem += DrawRow;
            list.SelectedIndexChanged += delegate { ShowSelected(); };
            preview.Dock = DockStyle.Fill;

            split.Dock = DockStyle.Fill;
            split.FixedPanel = FixedPanel.Panel1;
            split.BackColor = Theme.Strip;
            split.TabStop = false;
            split.Panel1.Controls.Add(list);
            split.Panel2.Controls.Add(preview);
            Controls.Add(split);
            SetupTools();
            ActiveControl = list;

            Load += delegate {
                int side = Math.Max(248, Font.Height * 16);
                MinimumSize = new Size(side + 370, options.Height + openButton.Height + menu.Height + 190);
                split.SplitterDistance = Math.Max(side, ClientSize.Width / 5);
                split.Panel1MinSize = side;
                ApplyTheme();
            };
            Shown += delegate { split.Panel1Collapsed = string.IsNullOrEmpty(start); Open(start); };
        }

        void Open(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return;
                path = Path.GetFullPath(path);
                bool isFile = File.Exists(path);
                if (isFile && !Folder.IsModel(path)) { MessageBox.Show(this, "Choose an STL or 3MF model.", "3DPeek"); return; }
                split.Panel1Collapsed = false;
                welcome.Visible = false;
                folder = isFile ? Path.GetDirectoryName(path) : path;
                if (folder == null || !Directory.Exists(folder))
                {
                    preview.ShowMessage("Drop an STL or 3MF file or a folder here, or press Ctrl+O");
                    return;
                }
                files = Folder.Models(folder);
                list.BeginUpdate();
                list.Items.Clear();
                foreach (string f in files) list.Items.Add(Path.GetFileName(f));
                list.EndUpdate();
                int at = isFile ? files.FindIndex(delegate(string f) { return string.Equals(f, path, StringComparison.OrdinalIgnoreCase); }) : 0;
                if (files.Count > 0) list.SelectedIndex = Math.Max(0, at);
                else { Text = "3DPeek"; preview.ShowMessage("No STL or 3MF files in " + folder); }
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is ArgumentException)) throw;
                preview.ShowMessage(e.Message);
            }
        }

        void ShowSelected()
        {
            int i = list.SelectedIndex;
            if (i < 0) return;
            Text = Path.GetFileName(files[i]) + "  (" + (i + 1) + " of " + files.Count + ")  -  3DPeek";
            list.Update(); // keep the highlight in step with the model while a key is held down
            preview.ShowFile(files[i], null);
            Folder.Prefetch(files[i], files, 6, 3);
        }

        void DrawRow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (SolidBrush b = new SolidBrush(selected ? Color.FromArgb(27, 91, 147) : list.BackColor)) e.Graphics.FillRectangle(b, e.Bounds);
            Rectangle r = e.Bounds;
            r.X += 8; r.Width -= 12;
            TextRenderer.DrawText(e.Graphics, (string)list.Items[e.Index], Font, r, selected ? Color.White : list.ForeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override bool ProcessCmdKey(ref Message m, Keys key)
        {
            if (menu.ContainsFocus || MenuOpen()) return base.ProcessCmdKey(ref m, key);
            switch (key)
            {
                case Keys.Escape: Close(); return true;
                case Keys.Left: if (SliderFocused()) break; Step(-1); return true;
                case Keys.Right: if (SliderFocused()) break; Step(1); return true;
                case Keys.Space: if (list.Focused) { Step(1); return true; } break;
            }
            return base.ProcessCmdKey(ref m, key);
        }

        void Step(int by)
        {
            if (list.Items.Count > 0) list.SelectedIndex = Math.Max(0, Math.Min(list.Items.Count - 1, list.SelectedIndex + by));
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            string[] dropped = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (dropped != null && dropped.Length > 0) { Open(dropped[0]); Activate(); }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (menu.Parent != null) ApplyTheme();
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr window, string app, string ids);

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new ViewerForm(args.Length > 0 ? args[0] : null));
        }
    }
}
