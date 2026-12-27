using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Peek3D
{
    sealed partial class ViewerForm
    {
        const string Preferences = @"HKEY_CURRENT_USER\Software\3DPeek";
        readonly MenuStrip menu = new MenuStrip();
        readonly Button openButton = new Button();
        readonly Panel welcome = new Panel();
        readonly TableLayoutPanel options = new TableLayoutPanel();
        readonly TrackBar keyLight = Slider("Key light", 0, 200, 100);
        readonly TrackBar ambient = Slider("Ambient light", 0, 200, 100);
        readonly TrackBar direction = Slider("Light direction", -100, 100, -45);
        readonly ToolTip tips = new ToolTip();
        readonly ToolStripMenuItem night = new ToolStripMenuItem("&Dark mode");
        readonly ToolStripMenuItem wire = new ToolStripMenuItem("&Wireframe");
        readonly Button original = new Button(), custom = new Button(), reset = new Button();
        readonly FlowLayoutPanel palette = new FlowLayoutPanel();
        bool dark = true;
        Color? tint;

        static TrackBar Slider(string label, int min, int max, int value)
        {
            return new TrackBar { AccessibleName = label, Minimum = min, Maximum = max, Value = value,
                Dock = DockStyle.Fill, AutoSize = false, TickStyle = TickStyle.None, SmallChange = 5, LargeChange = 10,
                Margin = new Padding(0, 4, 0, 0) };
        }

        bool SliderFocused() { return keyLight.Focused || ambient.Focused || direction.Focused; }
        bool MenuOpen()
        {
            foreach (ToolStripMenuItem item in menu.Items) if (item.DropDown.Visible) return true;
            return false;
        }

        void SetupTools()
        {
            try { dark = !object.Equals(Registry.GetValue(Preferences, "Dark", 1), 0); }
            catch (System.Security.SecurityException) { }
            var file = new ToolStripMenuItem("&File");
            file.DropDownItems.Add(new ToolStripMenuItem("&Open model...", null, delegate { PickModel(); }, Keys.Control | Keys.O));
            file.DropDownItems.Add(new ToolStripMenuItem("Open &folder...", null, delegate { PickFolder(); }, Keys.Control | Keys.Shift | Keys.O));
            file.DropDownItems.Add(new ToolStripMenuItem("&Refresh", null, delegate { Open(list.SelectedIndex < 0 ? folder : files[list.SelectedIndex]); }, Keys.F5));
            file.DropDownItems.Add(new ToolStripSeparator());
            file.DropDownItems.Add("E&xit", null, delegate { Close(); });
            var view = new ToolStripMenuItem("&View");
            view.DropDownItems.Add(new ToolStripMenuItem("&Reset camera", null, delegate { preview.View.ResetView(); }, Keys.Control | Keys.R));
            wire.ShortcutKeys = Keys.Control | Keys.W;
            wire.CheckOnClick = night.CheckOnClick = true;
            wire.Click += delegate { preview.View.Wireframe = wire.Checked; };
            night.Checked = dark;
            night.Click += delegate {
                dark = night.Checked;
                ApplyTheme();
                try { Registry.SetValue(Preferences, "Dark", dark ? 1 : 0); }
                catch (UnauthorizedAccessException) { }
                catch (System.Security.SecurityException) { }
            };
            view.DropDownItems.Add(wire);
            view.DropDownItems.Add(night);
            var help = new ToolStripMenuItem("&Help");
            help.DropDownItems.Add("&About 3DPeek", null, delegate { About(); });
            menu.Items.AddRange(new ToolStripItem[] { file, view, help });
            MainMenuStrip = menu;
            Controls.Add(menu);

            SetupWelcome();
            openButton.Text = "Open model...";
            openButton.Dock = DockStyle.Top;
            openButton.Height = 38;
            openButton.Click += delegate { PickModel(); };
            split.Panel1.Controls.Add(openButton);

            options.Dock = DockStyle.Bottom;
            options.Padding = new Padding(12, 8, 12, 10);
            options.Height = 238;
            options.ColumnCount = 2;
            options.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));
            options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            options.RowCount = 7;
            for (int i = 0; i < 7; i++) options.RowStyles.Add(new RowStyle(SizeType.Percent, i == 5 ? 20 : 14));
            AddSlider("Key light", keyLight, 0);
            AddSlider("Ambient", ambient, 1);
            AddSlider("Direction", direction, 2);
            original.Text = "File colors";
            original.Click += delegate { SetTint(null); };
            custom.Text = "Custom...";
            custom.Click += delegate {
                using (var dialog = new ColorDialog { FullOpen = true, Color = tint ?? Color.LightSteelBlue })
                    if (dialog.ShowDialog(this) == DialogResult.OK) SetTint(dialog.Color);
            };
            options.Controls.Add(new Label { Text = "Model color", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 3);
            options.SetColumnSpan(options.GetControlFromPosition(0, 3), 2);
            original.Dock = custom.Dock = reset.Dock = palette.Dock = DockStyle.Fill;
            original.Margin = custom.Margin = reset.Margin = new Padding(2, 1, 2, 1);
            options.Controls.Add(original, 0, 4);
            options.Controls.Add(custom, 1, 4);
            palette.WrapContents = false;
            foreach (Color c in new[] { Color.FromArgb(228,233,241), Color.FromArgb(93,182,255), Color.FromArgb(63,219,184),
                Color.FromArgb(255,177,73), Color.FromArgb(248,97,106), Color.FromArgb(178,137,255) })
            {
                var swatch = new Button { BackColor = c, AccessibleName = "Model color " + ColorTranslator.ToHtml(c),
                    FlatStyle = FlatStyle.Flat, Size = new Size(26, 26), Margin = new Padding(2, 3, 2, 0) };
                swatch.FlatAppearance.BorderSize = 0;
                swatch.Click += delegate { SetTint(c); };
                palette.Controls.Add(swatch);
            }
            options.Controls.Add(palette, 0, 5);
            options.SetColumnSpan(palette, 2);
            reset.Text = "Reset lighting and color";
            reset.Click += delegate { keyLight.Value = ambient.Value = 100; direction.Value = -45; SetTint(null); };
            options.Controls.Add(reset, 0, 6);
            options.SetColumnSpan(reset, 2);
            split.Panel1.Controls.Add(options);
            FormClosed += delegate { tips.Dispose(); };
        }

        void SetupWelcome()
        {
            welcome.Dock = DockStyle.Fill;
            split.Panel2.Controls.Add(welcome);
            welcome.BringToFront();
            var mark = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(80,80) };
            using (var stream = typeof(ViewerForm).Assembly.GetManifestResourceStream("mark.png"))
            using (var large = Image.FromStream(stream)) mark.Image = new Bitmap(large);
            var heading = new Label { Text = "3DPeek", Font = new Font("Segoe UI Semibold", 20), AutoSize = true };
            var caption = new Label { Text = "Drop an STL, 3MF or folder here", AutoSize = true };
            var choose = new Button { Text = "Open model...", Size = new Size(152,36), FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(26,99,174), ForeColor = Color.White };
            choose.FlatAppearance.BorderSize = 0;
            choose.Click += delegate { PickModel(); };
            welcome.Controls.AddRange(new Control[] { mark, heading, caption, choose });
            EventHandler center = delegate {
                int gap = Font.Height, top = (welcome.Height - mark.Height - heading.Height - caption.Height - choose.Height - gap * 3) / 2;
                foreach (Control child in welcome.Controls) {
                    child.Location = new Point((welcome.Width - child.Width) / 2, top);
                    top += child.Height + gap;
                }
            };
            welcome.Resize += center;
            Shown += center;
            welcome.Disposed += delegate { mark.Image.Dispose(); heading.Font.Dispose(); };
        }

        void AddSlider(string label, TrackBar slider, int row)
        {
            var caption = new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
            options.Controls.Add(caption, 0, row);
            options.Controls.Add(slider, 1, row);
            slider.ValueChanged += delegate { UpdateAppearance(); };
            slider.MouseUp += delegate { list.Focus(); };
        }

        void SetTint(Color? value)
        {
            tint = value;
            UpdateAppearance();
            list.Focus();
        }

        void UpdateAppearance()
        {
            preview.View.SetAppearance(dark, tint, keyLight.Value, ambient.Value, direction.Value);
            tips.SetToolTip(keyLight, keyLight.Value + "%");
            tips.SetToolTip(ambient, ambient.Value + "%");
            tips.SetToolTip(direction, direction.Value.ToString());
            original.FlatAppearance.BorderColor = tint.HasValue ? BackColor : Color.DodgerBlue;
            custom.FlatAppearance.BorderColor = tint ?? BackColor;
            foreach (Button b in palette.Controls)
            {
                b.FlatAppearance.BorderSize = b.BackColor == tint ? 2 : 0;
                b.FlatAppearance.BorderColor = ForeColor;
            }
        }

        void ApplyTheme()
        {
            Color surface = dark ? Color.FromArgb(27,32,42) : Color.FromArgb(241,244,248);
            Color ink = dark ? Color.FromArgb(226,233,244) : Color.FromArgb(28,39,54);
            Color raised = dark ? Color.FromArgb(44,53,68) : Color.White;
            welcome.BackColor = list.BackColor = dark ? Color.FromArgb(20,24,32) : Color.White;
            BackColor = split.BackColor = menu.BackColor = surface;
            ForeColor = menu.ForeColor = list.ForeColor = ink;
            preview.SetStripColors(surface, ink);
            menu.Renderer = new MenuRenderer(ink);
            foreach (ToolStripMenuItem root in menu.Items) {
                root.ForeColor = ink;
                root.DropDown.Renderer = menu.Renderer;
                root.DropDown.BackColor = raised;
                foreach (ToolStripItem child in root.DropDownItems) child.ForeColor = ink;
            }
            foreach (Button b in new[] { openButton, original, custom, reset }) {
                b.FlatStyle = FlatStyle.Flat;
                b.BackColor = raised;
                b.FlatAppearance.BorderColor = surface;
            }
            openButton.BackColor = Color.FromArgb(26,99,174);
            openButton.ForeColor = Color.White;
            int mode = dark ? 1 : 0;
            DwmSetWindowAttribute(Handle, 20, ref mode, 4);
            SetWindowTheme(list.Handle, dark ? "DarkMode_Explorer" : "Explorer", null);
            UpdateAppearance();
            Invalidate(true);
        }

        void PickModel()
        {
            using (var d = new OpenFileDialog { Title = "Open model", Filter = "3D models (*.stl, *.3mf)|*.stl;*.3mf|STL files|*.stl|3MF files|*.3mf", InitialDirectory = folder ?? "", RestoreDirectory = true })
                if (d.ShowDialog(this) == DialogResult.OK) Open(d.FileName);
            list.Focus();
        }

        void PickFolder()
        {
            using (var d = new FolderBrowserDialog { Description = "Choose a folder of STL or 3MF models", SelectedPath = folder ?? "", ShowNewFolderButton = false })
                if (d.ShowDialog(this) == DialogResult.OK) Open(d.SelectedPath);
            list.Focus();
        }

        void About()
        {
            string version = typeof(ViewerForm).Assembly.GetName().Version.ToString(3);
            using (var logo = Icon.ToBitmap())
            using (var about = new Form { Text = "About 3DPeek", Icon = Icon, Font = Font, BackColor = BackColor,
                ForeColor = ForeColor, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, ClientSize = new Size(390, 172),
                AutoScaleDimensions = new SizeF(96,96), AutoScaleMode = AutoScaleMode.Dpi })
            {
                about.Controls.Add(new PictureBox { Image = logo, Bounds = new Rectangle(24,24,40,40), SizeMode = PictureBoxSizeMode.Zoom });
                about.Controls.Add(new Label { Text = "3DPeek    v" + version, Font = new Font(Font.FontFamily, 14, FontStyle.Bold), Bounds = new Rectangle(80,27,300,35) });
                about.Controls.Add(new Label { Text = "STL and 3MF viewer for Windows\n\nDrag to rotate, right-drag to pan, scroll to zoom.\nDouble-click to reset the view.", Bounds = new Rectangle(24,76,352,90) });
                int mode = dark ? 1 : 0;
                DwmSetWindowAttribute(about.Handle, 20, ref mode, 4);
                about.ShowDialog(this);
            }
        }

        sealed class MenuRenderer : ToolStripSystemRenderer
        {
            readonly Color ink;
            public MenuRenderer(Color ink) { this.ink = ink; }
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(e.ToolStrip.BackColor); }
            protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (e.Item.Selected || e.Item.Pressed)
                    using (var brush = new SolidBrush(Color.FromArgb(26,99,174))) e.Graphics.FillRectangle(brush, new Rectangle(Point.Empty, e.Item.Size));
            }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Selected || e.Item.Pressed ? Color.White : ink;
                base.OnRenderItemText(e);
            }
            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                TextRenderer.DrawText(e.Graphics, "\u2713", e.Item.Font, e.ImageRectangle, e.Item.Selected ? Color.White : ink);
            }
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
        }
    }
}
