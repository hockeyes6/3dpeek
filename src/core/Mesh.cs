using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Tests")]

namespace Peek3D
{
    /// <summary>A run of vertices drawn in one colour.</summary>
    internal struct ColorRange { public int Start, Count; public Float4 Color; }

    /// <summary>A model that is already on the graphics card.</summary>
    public sealed class Mesh
    {
        internal IntPtr Buffer;
        internal Gpu Owner;
        internal ColorRange[] Ranges;
        public int Triangles;
        public long FileSize;
        public double MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
        public double LoadMs;

        public double SizeX { get { return MaxX - MinX; } }
        public double SizeY { get { return MaxY - MinY; } }
        public double SizeZ { get { return MaxZ - MinZ; } }

        // Shared between the cache and any views; the buffer is recycled after the last Release.
        int references = 1;
        internal long Capacity;

        internal void AddRef() { Interlocked.Increment(ref references); }

        internal void Release()
        {
            if (Interlocked.Decrement(ref references) != 0) return;
            Interlocked.Add(ref liveBytes, -Capacity);
            Owner.Recycle(Buffer, Capacity);
        }

        static long liveBytes;

        /// <summary>Graphics memory held by models right now. Used by the tests to catch leaks.</summary>
        public static long LiveBytes { get { return Interlocked.Read(ref liveBytes); } }

        internal void Created() { Interlocked.Add(ref liveBytes, Capacity); }
    }

    /// <summary>Recently viewed and prefetched models, so stepping back and forth costs nothing.</summary>
    public static class MeshCache
    {
        const long Limit = 160L << 20;

        sealed class Entry { public string Key; public Mesh Mesh; }

        static readonly object Sync = new object();
        static readonly Dictionary<string, LinkedListNode<Entry>> Map = new Dictionary<string, LinkedListNode<Entry>>();
        static readonly LinkedList<Entry> Order = new LinkedList<Entry>(); // most recent first
        static long total;

        static string KeyFor(string path)
        {
            FileInfo f = new FileInfo(path);
            return path.ToLowerInvariant() + "|" + f.Length + "|" + f.LastWriteTimeUtc.Ticks;
        }

        /// <summary>Returns a mesh the caller must Release, loading it if needed.</summary>
        public static Mesh Get(string path, CancellationToken cancel)
        {
            string key = KeyFor(path);
            Mesh hit = Find(key);
            if (hit != null) return hit;

            Mesh mesh = Loader.Load(path, cancel);
            lock (Sync)
            {
                if (!Map.ContainsKey(key) && mesh.Capacity <= Limit / 2)
                {
                    mesh.AddRef();
                    Map[key] = Order.AddFirst(new Entry { Key = key, Mesh = mesh });
                    total += mesh.Capacity;
                    while (total > Limit) Drop(Order.Last);
                }
            }
            return mesh;
        }

        /// <summary>The mesh if it is ready right now, else null. The caller must Release it.</summary>
        public static Mesh TryGet(string path)
        {
            try { return Find(KeyFor(path)); }
            catch (IOException) { return null; }
        }

        static Mesh Find(string key)
        {
            lock (Sync)
            {
                LinkedListNode<Entry> node;
                if (!Map.TryGetValue(key, out node)) return null;
                Order.Remove(node);
                Order.AddFirst(node);
                node.Value.Mesh.AddRef();
                return node.Value.Mesh;
            }
        }

        static void Drop(LinkedListNode<Entry> node)
        {
            Order.Remove(node);
            Map.Remove(node.Value.Key);
            total -= node.Value.Mesh.Capacity;
            node.Value.Mesh.Release();
        }

        public static void Clear()
        {
            lock (Sync) { while (Order.Last != null) Drop(Order.Last); }
        }
    }

    internal struct Bounds
    {
        public float MinX, MinY, MinZ, MaxX, MaxY, MaxZ;

        public static Bounds Empty
        {
            get
            {
                return new Bounds
                {
                    MinX = float.MaxValue, MinY = float.MaxValue, MinZ = float.MaxValue,
                    MaxX = float.MinValue, MaxY = float.MinValue, MaxZ = float.MinValue
                };
            }
        }

        public void Merge(Bounds o)
        {
            MinX = Math.Min(MinX, o.MinX); MinY = Math.Min(MinY, o.MinY); MinZ = Math.Min(MinZ, o.MinZ);
            MaxX = Math.Max(MaxX, o.MaxX); MaxY = Math.Max(MaxY, o.MaxY); MaxZ = Math.Max(MaxZ, o.MaxZ);
        }
    }

    /// <summary>Reads files, and holds the STL reader. 3MF is in ThreeMf.cs.</summary>
    public static unsafe class Loader
    {
        public static Mesh Load(string path, CancellationToken cancel)
        {
            Stopwatch clock = Stopwatch.StartNew();
            byte[] data = null;
            try
            {
                int length = ReadAll(path, ref data, cancel);
                bool zipped = path.EndsWith(".3mf", StringComparison.OrdinalIgnoreCase);
                Mesh mesh = zipped ? ParseThreeMf(data, length, cancel) : Parse(data, length, cancel);
                mesh.LoadMs = clock.Elapsed.TotalMilliseconds;
                return mesh;
            }
            finally { Return(data); }
        }

        public static Mesh ParseThreeMf(byte[] data, int size, CancellationToken cancel)
        {
            if (size == 0) throw new InvalidDataException("File is empty");
            return ThreeMf.Parse(data, size, cancel);
        }

        // File buffers are reused. A fresh multi-megabyte array per file would pile up faster than it is collected.
        static readonly byte[][] Spare = new byte[5][];

        internal static byte[] Rent(int length)
        {
            lock (Spare)
                for (int i = 0; i < Spare.Length; i++)
                    if (Spare[i] != null && Spare[i].Length >= length) { byte[] b = Spare[i]; Spare[i] = null; return b; }
            return new byte[Math.Max(length, 1 << 20)];
        }

        internal static void Return(byte[] buffer)
        {
            if (buffer == null || buffer.Length > 64 << 20) return;
            lock (Spare)
            {
                int smallest = 0;
                for (int i = 0; i < Spare.Length; i++)
                {
                    if (Spare[i] == null) { Spare[i] = buffer; return; }
                    if (Spare[i].Length < Spare[smallest].Length) smallest = i;
                }
                if (Spare[smallest].Length < buffer.Length) Spare[smallest] = buffer;
            }
        }

        static int ReadAll(string path, ref byte[] data, CancellationToken cancel)
        {
            // Share everything: a preview must never stop a slicer or CAD tool from saving or deleting the file.
            using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
            {
                long length = f.Length;
                if (length > int.MaxValue - 64) throw new InvalidDataException("File is over 2 GB, too large to preview");
                data = Rent((int)length);
                int read = 0;
                while (read < length)
                {
                    cancel.ThrowIfCancellationRequested();
                    int n = f.Read(data, read, (int)Math.Min(4 << 20, length - read));
                    if (n == 0) break;
                    read += n;
                }
                return read;
            }
        }

        public static Mesh Parse(byte[] data, int size, CancellationToken cancel)
        {
            if (size == 0) throw new InvalidDataException("File is empty");

            // Plenty of binary files start with "solid", so the size decides first and the text second.
            long declared = size >= 84 ? BitConverter.ToUInt32(data, 80) : 0;
            bool exact = size >= 84 && 84 + declared * 50 == size;
            if (!exact && LooksLikeText(data, size)) return ParseText(data, size, cancel);
            if (size < 84) throw new InvalidDataException("Not a valid STL file");

            int triangles = (int)Math.Min(declared, (size - 84) / 50);
            if (triangles == 0) throw new InvalidDataException("STL contains no triangles");

            Gpu gpu = Gpu.Instance;
            Upload upload = gpu.BeginUpload(checked(triangles * 3));
            bool done = false;
            try
            {
                Bounds bounds = Bounds.Empty;
                try
                {
                    Vertex* vertices = upload.Data;
                    fixed (byte* pinned = data)
                    {
                        byte* source = pinned + 84;
                        const int block = 65536;
                        if (triangles <= block)
                        {
                            Convert(source, vertices, 0, triangles, ref bounds);
                        }
                        else
                        {
                            object sync = new object();
                            Parallel.For(0, (triangles + block - 1) / block, delegate(int i)
                            {
                                if (cancel.IsCancellationRequested) return;
                                Bounds local = Bounds.Empty;
                                Convert(source, vertices, i * block, Math.Min(triangles, (i + 1) * block), ref local);
                                lock (sync) bounds.Merge(local);
                            });
                        }
                    }
                }
                finally { gpu.EndUpload(upload); }
                cancel.ThrowIfCancellationRequested();
                Mesh mesh = Finish(gpu, upload, triangles, bounds, size);
                done = true;
                return mesh;
            }
            finally { if (!done) gpu.Recycle(upload.Buffer, upload.Capacity); }
        }

        static void Convert(byte* source, Vertex* vertices, int from, int to, ref Bounds bounds)
        {
            Bounds b = bounds;
            for (int i = from; i < to; i++)
            {
                float* p = (float*)(source + i * 50L + 12);
                Emit(p, vertices + i * 3L, ref b);
            }
            bounds = b;
        }

        /// <summary>Write one triangle with a normal taken from its winding; stored normals are often wrong.</summary>
        internal static void Emit(float* p, Vertex* v, ref Bounds b)
        {
            float ax = p[0], ay = p[1], az = p[2], bx = p[3], by = p[4], bz = p[5], cx = p[6], cy = p[7], cz = p[8];

            float finite = (ax + ay + az + bx + by + bz + cx + cy + cz) * 0f;
            if (finite != 0f) // NaN or infinity somewhere: collapse it
            {
                v[0] = v[1] = v[2] = new Vertex();
                return;
            }

            float ux = bx - ax, uy = by - ay, uz = bz - az, wx = cx - ax, wy = cy - ay, wz = cz - az;
            double nx = (double)uy * wz - (double)uz * wy, ny = (double)uz * wx - (double)ux * wz, nz = (double)ux * wy - (double)uy * wx;
            double length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            uint normal;
            if (length > 0)
            {
                double s = 511.5 / length;
                normal = (uint)(nx * s + 512) | (uint)(ny * s + 512) << 10 | (uint)(nz * s + 512) << 20;
            }
            else normal = 512 | 512 << 10 | 1023u << 20;

            v[0].X = ax; v[0].Y = ay; v[0].Z = az; v[0].Normal = normal;
            v[1].X = bx; v[1].Y = by; v[1].Z = bz; v[1].Normal = normal;
            v[2].X = cx; v[2].Y = cy; v[2].Z = cz; v[2].Normal = normal;

            for (int k = 0; k < 9; k += 3)
            {
                float x = p[k], y = p[k + 1], z = p[k + 2];
                if (x < b.MinX) b.MinX = x; if (x > b.MaxX) b.MaxX = x;
                if (y < b.MinY) b.MinY = y; if (y > b.MaxY) b.MaxY = y;
                if (z < b.MinZ) b.MinZ = z; if (z > b.MaxZ) b.MaxZ = z;
            }
        }

        internal static Mesh Finish(Gpu gpu, Upload upload, int triangles, Bounds b, long fileSize)
        {
            if (b.MinX > b.MaxX) throw new InvalidDataException("Model contains no valid triangles");
            Mesh mesh = new Mesh
            {
                Owner = gpu, Buffer = upload.Buffer, Capacity = upload.Capacity,
                Triangles = triangles, FileSize = fileSize,
                MinX = b.MinX, MinY = b.MinY, MinZ = b.MinZ, MaxX = b.MaxX, MaxY = b.MaxY, MaxZ = b.MaxZ
            };
            mesh.Created();
            return mesh;
        }

        // ---- text STL ----------------------------------------------------------------

        static bool LooksLikeText(byte[] data, int size)
        {
            string head = Encoding.ASCII.GetString(data, 0, Math.Min(size, 4096)).TrimStart('\uFEFF', '?', ' ', '\t', '\r', '\n');
            return head.StartsWith("solid", StringComparison.OrdinalIgnoreCase)
                && (head.IndexOf("facet", StringComparison.OrdinalIgnoreCase) >= 0 || head.IndexOf("endsolid", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        static Mesh ParseText(byte[] data, int size, CancellationToken cancel)
        {
            // Count first so the output can be one allocation. "vertex" is the only keyword that matters.
            int capacity = size / 60 + 1, triangles = 0, corner = 0;
            IntPtr memory = Marshal.AllocHGlobal((IntPtr)((long)capacity * 3 * sizeof(Vertex)));
            try
            {
                Bounds bounds = Bounds.Empty;
                float* tri = stackalloc float[9];
                fixed (byte* start = data)
                {
                    byte* p = start, end = start + size;
                    while (p < end - 6)
                    {
                        if ((p[0] | 32) != 'v' || (p[1] | 32) != 'e' || (p[2] | 32) != 'r' || (p[3] | 32) != 't' || (p[4] | 32) != 'e' || (p[5] | 32) != 'x')
                        {
                            p++;
                            continue;
                        }
                        p += 6;
                        bool ok = Number(ref p, end, out tri[corner * 3]);
                        ok = ok && Number(ref p, end, out tri[corner * 3 + 1]);
                        ok = ok && Number(ref p, end, out tri[corner * 3 + 2]);
                        if (!ok) continue; // the word "vertex" inside a name
                        if (++corner < 3) continue;
                        corner = 0;
                        if (triangles == capacity)
                        {
                            capacity *= 2;
                            memory = Marshal.ReAllocHGlobal(memory, (IntPtr)((long)capacity * 3 * sizeof(Vertex)));
                        }
                        Emit(tri, (Vertex*)memory + triangles * 3L, ref bounds);
                        if ((++triangles & 0xFFFF) == 0) cancel.ThrowIfCancellationRequested();
                    }
                }
                if (triangles == 0) throw new InvalidDataException("STL contains no triangles");
                if (bounds.MinX > bounds.MaxX) throw new InvalidDataException("STL contains no valid triangles");
                Gpu gpu = Gpu.Instance;
                Upload upload = gpu.BeginUpload(checked(triangles * 3));
                Vertex* from = (Vertex*)memory;
                for (long i = 0; i < triangles * 3L; i++) upload.Data[i] = from[i];
                gpu.EndUpload(upload);
                return Finish(gpu, upload, triangles, bounds, size);
            }
            finally { Marshal.FreeHGlobal(memory); }
        }

        const long Full = 100000000000000000; // more digits than this cannot change the result

        static readonly double[] Tens = MakeTens();

        static double[] MakeTens()
        {
            double[] t = new double[23]; // the powers of ten a double holds exactly
            for (int i = 0; i < t.Length; i++) t[i] = double.Parse("1e" + i, System.Globalization.CultureInfo.InvariantCulture);
            return t;
        }

        internal static bool Number(ref byte* p, byte* end, out float value)
        {
            value = 0;
            while (p < end && (*p == ' ' || *p == '\t' || *p == '\r' || *p == '\n')) p++;
            bool negative = false;
            if (p < end && (*p == '-' || *p == '+')) { negative = *p == '-'; p++; }
            long mantissa = 0;
            int digits = 0, exponent = 0;
            while (p < end && *p >= '0' && *p <= '9') { if (mantissa < Full) mantissa = mantissa * 10 + (*p - '0'); else exponent++; p++; digits++; }
            if (p < end && *p == '.')
            {
                p++;
                while (p < end && *p >= '0' && *p <= '9') { if (mantissa < Full) { mantissa = mantissa * 10 + (*p - '0'); exponent--; } p++; digits++; }
            }
            if (digits == 0) return false;
            if (p < end && (*p | 32) == 'e')
            {
                byte* q = p + 1;
                bool minus = false;
                if (q < end && (*q == '-' || *q == '+')) { minus = *q == '-'; q++; }
                int e = 0, seen = 0;
                while (q < end && *q >= '0' && *q <= '9') { if (e < 10000) e = e * 10 + (*q - '0'); q++; seen++; }
                if (seen > 0) { exponent += minus ? -e : e; p = q; }
            }
            double v = mantissa;
            if (exponent < 0) v = exponent >= -22 ? v / Tens[-exponent] : v * Math.Pow(10, exponent);
            else if (exponent > 0) v *= exponent <= 22 ? Tens[exponent] : Math.Pow(10, exponent);
            value = (float)(negative ? -v : v);
            return true;
        }
    }
}
