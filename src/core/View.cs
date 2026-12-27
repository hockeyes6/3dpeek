using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Peek3D
{
    public static class Theme
    {
        public static readonly bool Dark = ReadDark();
        public static readonly Color Strip = Dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(243, 243, 243);
        public static readonly Color Text = Dark ? Color.FromArgb(205, 205, 205) : Color.FromArgb(70, 70, 70);

        internal static Float4 SkyTop(bool dark) { return dark ? new Float4(0.235, 0.250, 0.275, 1) : new Float4(0.970, 0.975, 0.985, 1); }
        internal static Float4 SkyBottom(bool dark) { return dark ? new Float4(0.110, 0.115, 0.125, 1) : new Float4(0.815, 0.835, 0.865, 1); }
        internal static Float4 Model { get { return new Float4(0.36, 0.52, 0.72, 1); } }

        static bool ReadDark()
        {
            object v = null;
            try { v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1); }
            catch (Exception) { }
            return v is int && (int)v == 0;
        }
    }

    /// <summary>Turntable camera, Z up. Angles in radians.</summary>
    internal sealed class Camera
    {
        const double DefaultYaw = -1.0, DefaultPitch = 0.47;
        static readonly double TanHalfFov = Math.Tan(16 * Math.PI / 180);

        double yaw, pitch, distance, tx, ty, tz, radius = 1;
        double rx, ry, bx, by, bz, ux, uy, uz; // right (z is always 0), back, up

        public void Frame(Mesh m, int width, int height)
        {
            yaw = DefaultYaw; pitch = DefaultPitch;
            tx = (m.MinX + m.MaxX) / 2; ty = (m.MinY + m.MaxY) / 2; tz = (m.MinZ + m.MaxZ) / 2;
            double hx = m.SizeX / 2, hy = m.SizeY / 2, hz = m.SizeZ / 2;
            radius = Math.Max(Math.Sqrt(hx * hx + hy * hy + hz * hz), 1e-6);
            Axes();

            // Closest distance at which every corner of the bounding box is inside the picture.
            double tanV = TanHalfFov * 0.92, tanH = tanV * width / Math.Max(1, height);
            distance = 0;
            for (int i = 0; i < 8; i++)
            {
                double x = (i & 1) == 0 ? hx : -hx, y = (i & 2) == 0 ? hy : -hy, z = (i & 4) == 0 ? hz : -hz;
                double sx = Math.Abs(x * rx + y * ry), sy = Math.Abs(x * ux + y * uy + z * uz), toward = x * bx + y * by + z * bz;
                distance = Math.Max(distance, toward + Math.Max(sx / tanH, sy / tanV));
            }
            distance = Math.Max(distance, radius * 0.5);
        }

        public void Orbit(double dx, double dy)
        {
            yaw -= dx * 0.009;
            pitch = Math.Max(-Math.PI / 2, Math.Min(Math.PI / 2, pitch + dy * 0.009));
            Axes();
        }

        public void Pan(double dx, double dy, int height)
        {
            double s = 2 * distance * TanHalfFov / Math.Max(1, height);
            tx += (-rx * dx + ux * dy) * s; ty += (-ry * dx + uy * dy) * s; tz += uz * dy * s;
        }

        public void Zoom(double notches)
        {
            distance = Math.Max(radius * 0.02, Math.Min(radius * 60, distance * Math.Pow(0.86, notches)));
        }

        void Axes()
        {
            double cp = Math.Cos(pitch), sp = Math.Sin(pitch), cy = Math.Cos(yaw), sy = Math.Sin(yaw);
            bx = cp * cy; by = cp * sy; bz = sp;
            rx = -sy; ry = cy;
            ux = -bz * ry; uy = bz * rx; uz = bx * ry - by * rx; // back × right
        }

        public SceneConstants Constants(Mesh m, int width, int height)
        {
            double aspect = (double)width / Math.Max(1, height), fy = 1 / TanHalfFov, fx = fy / aspect;
            double rw = -(rx * tx + ry * ty), uw = -(ux * tx + uy * ty + uz * tz), bw = -(bx * tx + by * ty + bz * tz) - distance;

            double near = radius * 0.01, far = distance + radius;
            if (m != null)
            {
                // Clip planes hug the model, which keeps depth precision high at any zoom.
                double cx = (m.MinX + m.MaxX) / 2, cy = (m.MinY + m.MaxY) / 2, cz = (m.MinZ + m.MaxZ) / 2;
                double depth = -(bx * cx + by * cy + bz * cz + bw);
                far = Math.Max(depth + radius * 1.02, radius * 0.02);
                near = Math.Max(depth - radius * 1.02, far * 0.0005);
            }
            double q = far / (far - near);

            SceneConstants s = new SceneConstants();
            s.ClipX = new Float4(rx * fx, ry * fx, 0, rw * fx);
            s.ClipY = new Float4(ux * fy, uy * fy, uz * fy, uw * fy);
            s.ClipZ = new Float4(-bx * q, -by * q, -bz * q, (-bw - near) * q);
            s.ClipW = new Float4(-bx, -by, -bz, -bw);
            s.Right = new Float4(rx, ry, 0, rw);
            s.Up = new Float4(ux, uy, uz, uw);
            s.Back = new Float4(bx, by, bz, bw);
            s.Lighting = new Float4(1, 1, -0.45, 0);
            s.Color = Theme.Model;
            s.SkyTop = Theme.SkyTop(Theme.Dark);
            s.SkyBottom = Theme.SkyBottom(Theme.Dark);
            return s;
        }
    }

    /// <summary>The 3D area. Renders only when something changed, so an idle preview uses no GPU.</summary>
    public sealed class ModelView : Control
    {
        readonly Camera camera = new Camera();
        Gpu gpu;
        IntPtr chain;
        Target target;
        Mesh mesh;
        bool wireframe, touched;
        bool dark = Theme.Dark;
        Color? tint;
        Float4 lighting = new Float4(1, 1, -0.45, 0);

        public void SetAppearance(bool darkBackground, Color? modelColor, int key, int ambient, int direction)
        {
            dark = darkBackground;
            tint = modelColor;
            lighting = new Float4(key / 100.0, ambient / 100.0, direction / 100.0, 0);
            Invalidate();
        }

        static double Linear(byte value) { return Math.Pow(value / 255.0, 2.2); }
        Point last;
        MouseButtons drag;

        /// <summary>The graphics device was lost; the owner should load the file again.</summary>
        public event EventHandler DeviceLost;

        public ModelView()
        {
            SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            // Never take the keyboard: after rotating, the arrow keys still move through the file list.
            SetStyle(ControlStyles.Selectable, false);
        }

        public bool Wireframe
        {
            get { return wireframe; }
            set { wireframe = value; Invalidate(); }
        }

        /// <summary>Show a mesh, taking over the caller's reference. Null clears the view.</summary>
        public void SetMesh(Mesh value)
        {
            if (mesh != null) mesh.Release();
            mesh = value;
            ResetView();
        }

        public void ResetView()
        {
            touched = false;
            if (mesh != null) camera.Frame(mesh, ClientSize.Width, ClientSize.Height);
            if (IsHandleCreated) { Invalidate(); Update(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            int w = ClientSize.Width, h = ClientSize.Height;
            if (w < 1 || h < 1) return;
            try { Render(w, h); }
            catch (GpuLostException) { Recover(); }
        }

        void Render(int w, int h)
        {
            if (gpu == null) gpu = Gpu.Instance;
            if (chain == IntPtr.Zero) chain = gpu.CreateSwapChain(Handle, w, h);
            else if (target != null && (target.Width != w || target.Height != h)) gpu.ResizeSwapChain(chain, w, h);

            if (target == null || target.Width != w || target.Height != h)
            {
                if (target != null) target.Dispose();
                target = null;
                target = gpu.CreateTarget(w, h);
                if (mesh != null && !touched) camera.Frame(mesh, w, h);
            }

            bool usable = mesh != null && mesh.Owner == gpu;
            SceneConstants scene = camera.Constants(mesh, w, h);
            scene.Lighting = lighting;
            if (dark != Theme.Dark)
            {
                scene.SkyTop = Theme.SkyTop(dark);
                scene.SkyBottom = Theme.SkyBottom(dark);
            }
            if (tint.HasValue)
            {
                Color c = tint.Value;
                scene.Color = new Float4(Linear(c.R), Linear(c.G), Linear(c.B), 1);
            }
            gpu.Draw(target, ref scene, usable ? mesh : null, wireframe, tint.HasValue);
            gpu.Present(chain, target);
        }

        void Recover()
        {
            Gpu lost = gpu;
            FreeGraphics(false);
            if (mesh != null) mesh.Release();
            mesh = null;
            if (lost != null) Gpu.Discard(lost);
            if (DeviceLost != null) BeginInvoke(DeviceLost, this, EventArgs.Empty);
        }

        void FreeGraphics(bool trim)
        {
            if (target != null) target.Dispose();
            target = null;
            if (chain != IntPtr.Zero) Marshal.Release(chain);
            chain = IntPtr.Zero;
            if (trim && gpu != null) gpu.Trim();
            gpu = null;
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            FreeGraphics(true);
            base.OnHandleDestroyed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && mesh != null) { mesh.Release(); mesh = null; }
            base.Dispose(disposing);
        }

        // ---- mouse -------------------------------------------------------------------

        protected override void OnMouseDown(MouseEventArgs e) { last = e.Location; drag = e.Button; Capture = true; }
        protected override void OnMouseUp(MouseEventArgs e) { drag = MouseButtons.None; Capture = false; }
        protected override void OnMouseCaptureChanged(EventArgs e) { if (!Capture) drag = MouseButtons.None; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (mesh == null || drag == MouseButtons.None || e.Location == last) return;
            int dx = e.X - last.X, dy = e.Y - last.Y;
            last = e.Location;
            touched = true;
            if (drag == MouseButtons.Left && (ModifierKeys & Keys.Shift) == 0) camera.Orbit(dx, dy);
            else camera.Pan(dx, dy, ClientSize.Height);
            Invalidate();
            Update();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            HandledMouseEventArgs handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
            if (mesh == null) return;
            touched = true;
            camera.Zoom(e.Delta / 120.0);
            Invalidate();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e) { ResetView(); }

        protected override void WndProc(ref Message m)
        {
            const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
            if (m.Msg == WM_MOUSEACTIVATE && FindForm() == null) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
            base.WndProc(ref m);
        }
    }

    /// <summary>3D view plus one line of facts. Used by both Explorer and the viewer window.</summary>
    public class PreviewPanel : Control
    {
        readonly ModelView view = new ModelView();
        readonly Label info = new Label();
        CancellationTokenSource cancel = new CancellationTokenSource();
        string current;

        public PreviewPanel() { Setup(); }

        void Setup()
        {
            BackColor = Theme.Strip;
            info.AutoSize = false;
            info.AutoEllipsis = true;
            info.UseMnemonic = false;
            info.TextAlign = ContentAlignment.MiddleCenter;
            info.BackColor = Theme.Strip;
            info.ForeColor = Theme.Text;
            info.Font = new Font("Segoe UI", 9f);
            view.DeviceLost += delegate { string path = current; if (path != null) ShowFile(path, null); };
            Controls.Add(view);
            Controls.Add(info);
        }

        public ModelView View { get { return view; } }
        public void SetStripColors(Color surface, Color text)
        {
            BackColor = info.BackColor = surface;
            info.ForeColor = text;
        }

        public string InfoText { get { return info.Text; } }

        protected override void OnLayout(LayoutEventArgs e)
        {
            int strip = Math.Min(info.Font.Height + 10, ClientSize.Height);
            view.SetBounds(0, 0, ClientSize.Width, ClientSize.Height - strip);
            info.SetBounds(0, ClientSize.Height - strip, ClientSize.Width, strip);
        }

        /// <summary>
        /// Show a file. Quick loads finish before this returns, so there is no blank frame;
        /// slow ones (huge files, cloud drives) carry on in the background and never block the caller.
        /// </summary>
        /// <param name="started">A load already under way for this file, or null.</param>
        public void ShowFile(string path, Task<Mesh> started)
        {
            cancel.Cancel();
            cancel = new CancellationTokenSource();
            CancellationToken token = cancel.Token;
            current = path;

            Task<Mesh> load = started;
            if (load == null)
            {
                Mesh ready = MeshCache.TryGet(path);
                if (ready != null) { Apply(ready); return; }
                load = Task.Factory.StartNew(delegate { return MeshCache.Get(path, token); }, token);
            }

            bool finished;
            try { finished = load.Wait(60); }
            catch (AggregateException) { finished = true; }
            if (finished) { Finish(load); return; }

            info.Text = "Loading " + Path.GetFileName(path) + "…";
            IntPtr handle = Handle; // must exist before another thread can post to it
            load.ContinueWith(delegate(Task<Mesh> t)
            {
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        if (token.IsCancellationRequested || IsDisposed) Drop(t); else Finish(t);
                    }));
                }
                catch (InvalidOperationException) { Drop(t); } // window already gone
            });
        }

        public static void Drop(Task<Mesh> t)
        {
            if (t.Status == TaskStatus.RanToCompletion) t.Result.Release();
            else if (t.Exception != null) t.Exception.Handle(delegate { return true; });
        }

        void Finish(Task<Mesh> t)
        {
            if (t.Status == TaskStatus.RanToCompletion) { Apply(t.Result); return; }
            if (t.IsCanceled) return;
            Exception error = t.Exception.GetBaseException();
            if (error is OperationCanceledException) return;
            ShowMessage(error is InvalidDataException || error is IOException || error is UnauthorizedAccessException
                ? error.Message : "Can't preview this file: " + error.Message);
        }

        public void ShowMessage(string text)
        {
            cancel.Cancel();
            current = null;
            view.SetMesh(null);
            info.Text = text;
        }

        void Apply(Mesh m)
        {
            info.Text = Describe(m);
            view.SetMesh(m);
        }

        static string Describe(Mesh m)
        {
            CultureInfo c = CultureInfo.CurrentCulture;
            string size = m.FileSize >= 1 << 20 ? (m.FileSize / 1048576.0).ToString("0.0", c) + " MB" : Math.Max(1, m.FileSize / 1024).ToString("N0", c) + " KB";
            return string.Format(c, "{0:0.##} × {1:0.##} × {2:0.##} mm   ·   {3:N0} triangles   ·   {4}", m.SizeX, m.SizeY, m.SizeZ, m.Triangles, size);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { cancel.Cancel(); info.Font.Dispose(); }
            base.Dispose(disposing);
        }
    }

    public static class Snapshot
    {
        /// <summary>Render a file off screen, exactly as the preview draws it.</summary>
        public static Bitmap Render(string path, int width, int height)
        {
            Mesh mesh = MeshCache.Get(path, CancellationToken.None);
            try
            {
                Gpu gpu = Gpu.Instance;
                Camera camera = new Camera();
                camera.Frame(mesh, width, height);
                SceneConstants scene = camera.Constants(mesh, width, height);
                byte[] pixels;
                using (Target target = gpu.CreateTarget(width, height))
                {
                    gpu.Draw(target, ref scene, mesh, false);
                    pixels = gpu.ReadPixels(target);
                }
                Bitmap bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
                BitmapData bits = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
                Marshal.Copy(pixels, 0, bits.Scan0, pixels.Length);
                bitmap.UnlockBits(bits);
                return bitmap;
            }
            finally { mesh.Release(); }
        }
    }
}
