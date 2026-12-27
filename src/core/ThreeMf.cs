using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Peek3D
{
    /// <summary>
    /// Reads 3MF: a zip holding XML. The mesh lists are nearly the whole file, so a small scanner finds
    /// where they start and end, and then they are read in parallel straight from the bytes.
    /// Everything runs on untrusted files, so every pointer is checked against its end.
    /// </summary>
    internal sealed unsafe class ThreeMf : IDisposable
    {
        const int MaxTriangles = 44000000; // what fits in one vertex buffer
        const int MaxPlacements = 200000, MaxDepth = 32;

        struct Face { public int A, B, C; public uint Paint; } // 0 = as the part, 1..255 = filament, 0xFFrrggbb = colour

        sealed class Solid
        {
            public byte* Vertices, VerticesEnd, Triangles, TrianglesEnd;
            public bool Comments, Painted;
            public float* Points;
            public Face* Faces;
            public int PointCount, FaceCount;
        }

        struct Link { public string Path, Id; public double[] Move; }

        sealed class Item
        {
            public Part Part;
            public string Id, Type, Material;
            public int MaterialIndex;
            public Solid Solid;
            public readonly List<Link> Links = new List<Link>();
        }

        sealed class Part
        {
            public byte[] Data;
            public GCHandle Pin;
            public double Scale = 1;
            public readonly Dictionary<string, Item> Items = new Dictionary<string, Item>();
            public readonly Dictionary<string, List<uint>> Materials = new Dictionary<string, List<uint>>();
            public readonly List<Link> Build = new List<Link>();
        }

        struct Placement { public Item Item; public double[] Move; public uint Color; }

        static ThreeMf()
        {
            // Without this, .NET unzips with its older managed code inside prevhost, which takes over twice as long.
            AppContext.SetSwitch("Switch.System.IO.Compression.DoNotUseNativeZipLibraryForDecompression", false);
        }

        readonly byte[] file;
        readonly int size;
        readonly CancellationToken cancel;
        readonly Dictionary<string, Part> parts = new Dictionary<string, Part>(StringComparer.OrdinalIgnoreCase);
        readonly List<IntPtr> memory = new List<IntPtr>();
        readonly List<Placement> placements = new List<Placement>();

        ThreeMf(byte[] file, int size, CancellationToken cancel) { this.file = file; this.size = size; this.cancel = cancel; }

        public static Mesh Parse(byte[] data, int size, CancellationToken cancel)
        {
            using (ThreeMf reader = new ThreeMf(data, size, cancel)) return reader.Read();
        }

        public void Dispose()
        {
            foreach (Part p in parts.Values)
            {
                if (p.Pin.IsAllocated) p.Pin.Free();
                Loader.Return(p.Data);
            }
            foreach (IntPtr m in memory) Marshal.FreeHGlobal(m);
        }

        Mesh Read()
        {
            ReadDirectory();
            Part root = Open(RootName());
            if (root == null) throw NoModel();

            // Slicer projects keep each object in its own file.
            List<string> others = new List<string>();
            foreach (Item item in root.Items.Values)
                foreach (Link link in item.Links)
                    if (link.Path != null && !others.Contains(link.Path)) others.Add(link.Path);
            Each(others.Count, delegate(int i) { Open(others[i]); });

            ReadSlicerSettings();
            Arrange(root, false);
            if (placements.Count == 0) Arrange(root, true); // only supports or helpers: better than nothing
            if (placements.Count == 0) throw NoModel();
            Decode();
            return Build(root.Scale);
        }

        Exception NoModel()
        {
            foreach (string name in entries.Keys)
                if (name.EndsWith(".gcode", StringComparison.OrdinalIgnoreCase)) return new InvalidDataException("This 3MF holds sliced G-code only, no model");
            return new InvalidDataException("3MF contains no models");
        }

        /// <summary>Parallel.For that passes on the real exception.</summary>
        static void Each(int count, Action<int> work)
        {
            if (count == 1) { work(0); return; }
            try { Parallel.For(0, count, work); }
            catch (AggregateException e) { ExceptionDispatchInfo.Capture(e.Flatten().InnerExceptions[0]).Throw(); }
        }

        // ---- zip ---------------------------------------------------------------------

        struct Entry { public long Offset, Packed, Size; public int Method; }

        readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        static Exception Damaged() { return new InvalidDataException("3MF file is damaged or incomplete"); }

        int U16(long at) { if (at < 0 || at + 2 > size) throw Damaged(); return BitConverter.ToUInt16(file, (int)at); }
        long U32(long at) { if (at < 0 || at + 4 > size) throw Damaged(); return BitConverter.ToUInt32(file, (int)at); }
        long U64(long at)
        {
            if (at < 0 || at + 8 > size) throw Damaged();
            long v = BitConverter.ToInt64(file, (int)at);
            if (v < 0) throw Damaged();
            return v;
        }

        void ReadDirectory()
        {
            if (size < 4 || file[0] != 'P' || file[1] != 'K') throw new InvalidDataException("Not a valid 3MF file");
            long end = size - 22;
            while (end >= 0 && end > size - 65600L && !(file[end] == 'P' && file[end + 1] == 'K' && file[end + 2] == 5 && file[end + 3] == 6)) end--;
            if (end < 0 || end <= size - 65600L) throw Damaged();

            long count = U16(end + 10), at = U32(end + 16);
            if (end >= 20 && U32(end - 20) == 0x07064b50) // zip64
            {
                long record = U64(end - 20 + 8);
                if (U32(record) == 0x06064b50) { count = U64(record + 32); at = U64(record + 48); }
            }
            for (long i = 0; i < count; i++)
            {
                if (U32(at) != 0x02014b50) throw Damaged();
                Entry e = new Entry { Method = U16(at + 10), Packed = U32(at + 20), Size = U32(at + 24), Offset = U32(at + 42) };
                int name = U16(at + 28), extra = U16(at + 30), comment = U16(at + 32);
                long x = at + 46 + name, xEnd = x + extra;
                if (xEnd > size) throw Damaged();
                while (x + 4 <= xEnd)
                {
                    int id = U16(x), length = U16(x + 2);
                    x += 4;
                    if (id == 1)
                    {
                        long v = x;
                        if (e.Size == 0xFFFFFFFF) { e.Size = U64(v); v += 8; }
                        if (e.Packed == 0xFFFFFFFF) { e.Packed = U64(v); v += 8; }
                        if (e.Offset == 0xFFFFFFFF) e.Offset = U64(v);
                    }
                    x += length;
                }
                entries[Normal(Encoding.UTF8.GetString(file, (int)at + 46, name))] = e;
                at = xEnd + comment;
            }
        }

        static string Normal(string name)
        {
            name = name.Replace('\\', '/').TrimStart('/');
            return name.IndexOf('%') >= 0 ? Uri.UnescapeDataString(name) : name;
        }

        /// <summary>Unpack one file into a reused buffer, or null if there is no such file.</summary>
        byte[] Unpack(string name, out int length)
        {
            Entry e;
            length = 0;
            if (!entries.TryGetValue(Normal(name), out e)) return null;
            long start = e.Offset + 30 + U16(e.Offset + 26) + U16(e.Offset + 28);
            if (e.Packed > size || start + e.Packed > size) throw Damaged();
            if (e.Method != 0 && e.Method != 8) throw new InvalidDataException("3MF uses a compression method that can't be previewed");
            // Deflate cannot do better than 1032:1, so a larger claim is a lie.
            if (e.Size > e.Packed * 1032 + 1024 || (e.Method == 0 && e.Size != e.Packed)) throw Damaged();
            if (e.Size > 1 << 30) throw new InvalidDataException("Model is too large to preview");

            length = (int)e.Size;
            byte[] result = Loader.Rent(length);
            bool done = false;
            try
            {
                if (e.Method == 0) Buffer.BlockCopy(file, (int)start, result, 0, length);
                else
                {
                    using (MemoryStream packed = new MemoryStream(file, (int)start, (int)e.Packed, false))
                    using (DeflateStream inflate = new DeflateStream(packed, CompressionMode.Decompress))
                    {
                        int read = 0;
                        while (read < length)
                        {
                            cancel.ThrowIfCancellationRequested();
                            int n = inflate.Read(result, read, Math.Min(1 << 20, length - read));
                            if (n == 0) throw Damaged();
                            read += n;
                        }
                    }
                }
                done = true;
            }
            finally { if (!done) Loader.Return(result); }
            return result;
        }

        string UnpackText(string name)
        {
            int length;
            byte[] data = Unpack(name, out length);
            if (data == null) return null;
            try { return Encoding.UTF8.GetString(data, 0, length); }
            finally { Loader.Return(data); }
        }

        string RootName()
        {
            string rels = UnpackText("_rels/.rels");
            if (rels != null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(rels);
                fixed (byte* start = bytes)
                {
                    byte* p = start, end = start + bytes.Length;
                    Tag tag = new Tag();
                    while (tag.Next(ref p, end))
                        if (tag.Name == "Relationship" && !tag.Closing && (tag["Type"] ?? "").EndsWith("/3dmodel", StringComparison.OrdinalIgnoreCase)
                            && tag["Target"] != null && entries.ContainsKey(Normal(tag["Target"]))) return tag["Target"];
                }
            }
            return "3D/3dmodel.model";
        }

        // ---- XML ---------------------------------------------------------------------

        /// <summary>One element, with namespace prefixes dropped.</summary>
        sealed class Tag
        {
            public string Name;
            public bool Closing, Empty;
            readonly Dictionary<string, string> attributes = new Dictionary<string, string>();

            public string this[string name] { get { string v; return attributes.TryGetValue(name, out v) ? v : null; } }

            public bool Next(ref byte* p, byte* end)
            {
                attributes.Clear();
                Closing = Empty = false;
                while (true)
                {
                    while (p < end && *p != '<') p++;
                    if (end - p < 3) { p = end; return false; }
                    p++;
                    if (*p == '!') SkipMarkup(ref p, end);
                    else if (*p != '?') break;
                }
                if (*p == '/') { Closing = true; p++; }
                Name = Word(ref p, end);
                while (true)
                {
                    while (p < end && *p <= ' ') p++;
                    if (p >= end) return false;
                    if (*p == '>') { p++; return true; }
                    if (*p == '/') { Empty = true; p++; continue; }
                    string name = Word(ref p, end);
                    byte* value;
                    int length;
                    if (!Value(ref p, end, out value, out length)) { if (p < end) p++; continue; }
                    string text = length == 0 ? "" : new string((sbyte*)value, 0, length, Encoding.UTF8);
                    if (text.IndexOf('&') >= 0)
                        text = text.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&apos;", "'").Replace("&amp;", "&");
                    attributes[name] = text;
                }
            }

            static string Word(ref byte* p, byte* end)
            {
                byte* start = p;
                while (p < end && *p > ' ' && *p != '=' && *p != '>' && *p != '/')
                {
                    if (*p == ':') start = p + 1;
                    p++;
                }
                return p == start ? "" : new string((sbyte*)start, 0, (int)(p - start), Encoding.UTF8);
            }
        }

        /// <summary>After an attribute's name: find its quoted value and step past it.</summary>
        static bool Value(ref byte* p, byte* end, out byte* value, out int length)
        {
            value = null; length = 0;
            while (p < end && *p <= ' ') p++;
            if (p >= end || *p != '=') return false;
            p++;
            while (p < end && *p <= ' ') p++;
            if (p >= end || (*p != '"' && *p != '\'')) return false;
            byte quote = *p++;
            value = p;
            while (p < end && *p != quote) p++;
            if (p >= end) return false;
            length = (int)(p - value);
            p++;
            return true;
        }

        /// <summary>At the '!' of a comment, CDATA block or declaration: step past it.</summary>
        static void SkipMarkup(ref byte* p, byte* end)
        {
            byte a = 0, b = 0;
            if (end - p > 3 && p[1] == '-' && p[2] == '-') { a = b = (byte)'-'; p += 3; }
            else if (end - p > 8 && p[1] == '[') { a = b = (byte)']'; p += 8; }
            while (p < end && !(*p == '>' && (a == 0 || (p[-1] == a && p[-2] == b)))) p++;
        }

        Part Open(string name)
        {
            name = Normal(name);
            int length;
            byte[] data = Unpack(name, out length);
            if (data == null) return null;
            if (length > 2 && (data[0] == 0xFF && data[1] == 0xFE || data[0] == 0xFE && data[1] == 0xFF)) // UTF-16
            {
                Encoding wide = data[0] == 0xFF ? Encoding.Unicode : Encoding.BigEndianUnicode;
                byte[] narrow = Encoding.Convert(wide, Encoding.UTF8, data, 0, length);
                Loader.Return(data);
                data = narrow;
                length = narrow.Length;
            }
            Part part = new Part { Data = data, Pin = GCHandle.Alloc(data, GCHandleType.Pinned) };
            lock (parts)
            {
                if (parts.ContainsKey(name)) { part.Pin.Free(); Loader.Return(data); return parts[name]; }
                parts.Add(name, part);
            }
            byte* start = (byte*)part.Pin.AddrOfPinnedObject();
            Outline(part, start, start + length);
            return part;
        }

        /// <summary>Read everything except the mesh lists, noting where those are.</summary>
        void Outline(Part part, byte* p, byte* end)
        {
            Tag tag = new Tag();
            Item item = null;
            List<uint> colors = null;
            while (tag.Next(ref p, end))
            {
                if (tag.Closing) { if (tag.Name == "object") item = null; continue; }
                switch (tag.Name)
                {
                    case "model":
                        part.Scale = UnitInMillimetres(tag["unit"]);
                        break;
                    case "basematerials":
                    case "colorgroup":
                        colors = new List<uint>();
                        if (tag["id"] != null) part.Materials[tag["id"]] = colors;
                        break;
                    case "base":
                        if (colors != null) colors.Add(ParseColor(tag["displaycolor"]));
                        break;
                    case "color":
                        if (colors != null) colors.Add(ParseColor(tag["color"]));
                        break;
                    case "object":
                        cancel.ThrowIfCancellationRequested();
                        item = new Item { Part = part, Id = tag["id"], Type = tag["type"], Material = tag["pid"], MaterialIndex = Whole(tag["pindex"]) };
                        if (item.Id != null) part.Items[item.Id] = item;
                        break;
                    case "vertices":
                        if (item == null || tag.Empty) break;
                        if (item.Solid == null) item.Solid = new Solid();
                        item.Solid.Vertices = p;
                        item.Solid.VerticesEnd = p = EndOfList(p, end, (byte)'v', "vertices", item.Solid);
                        break;
                    case "triangles":
                        if (item == null || tag.Empty) break;
                        if (item.Solid == null) item.Solid = new Solid();
                        item.Solid.Triangles = p;
                        item.Solid.TrianglesEnd = p = EndOfList(p, end, (byte)'t', "triangles", item.Solid);
                        break;
                    case "component":
                        if (item != null) item.Links.Add(new Link { Path = tag["path"], Id = tag["objectid"], Move = Transform(tag["transform"]) });
                        break;
                    case "item":
                        part.Build.Add(new Link { Path = tag["path"], Id = tag["objectid"], Move = Transform(tag["transform"]) });
                        break;
                }
            }
        }

        static byte* EndOfList(byte* p, byte* end, byte first, string name, Solid solid)
        {
            while (true)
            {
                while (p < end && *p != '<') p++;
                if (end - p < name.Length + 3) throw Damaged();
                byte next = p[1];
                if (next == first) p += Math.Min(20, end - p); // no vertex or triangle is shorter than this
                else if (next == '/')
                {
                    byte* q = p + 2;
                    int i = 0;
                    while (q < end && *q != '>' && *q > ' ')
                    {
                        if (*q == ':') i = 0;
                        else i = i >= 0 && i < name.Length && *q == name[i] ? i + 1 : -1;
                        q++;
                    }
                    if (i == name.Length) return p;
                    p = q;
                }
                else if (next == '!') { solid.Comments = true; p++; SkipMarkup(ref p, end); }
                else p++;
            }
        }

        static double UnitInMillimetres(string unit)
        {
            switch (unit)
            {
                case "micron": return 0.001;
                case "centimeter": return 10;
                case "inch": return 25.4;
                case "foot": return 304.8;
                case "meter": return 1000;
                default: return 1;
            }
        }

        static int Whole(string text)
        {
            int v;
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        /// <summary>"#RRGGBB" or "#RRGGBBAA" as 0xFFrrggbb; 0 if it is neither.</summary>
        static uint ParseColor(string text)
        {
            uint v;
            if (text == null || text.Length < 7 || text[0] != '#' ||
                !uint.TryParse(text.Substring(1, 6), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out v)) return 0;
            return v | 0xFF000000;
        }

        static readonly double[] Identity = { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 };

        static double[] Transform(string text)
        {
            if (string.IsNullOrEmpty(text)) return Identity;
            string[] words = text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length != 12) return Identity;
            double[] m = new double[12];
            for (int i = 0; i < 12; i++)
                if (!double.TryParse(words[i], NumberStyles.Float, CultureInfo.InvariantCulture, out m[i])) return Identity;
            return m;
        }

        /// <summary>First a, then b. Row vectors, as in the 3MF specification.</summary>
        static double[] Multiply(double[] a, double[] b)
        {
            if (a == Identity) return b;
            if (b == Identity) return a;
            double[] r = new double[12];
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < 3; j++)
                    r[i * 3 + j] = a[i * 3] * b[j] + a[i * 3 + 1] * b[3 + j] + a[i * 3 + 2] * b[6 + j] + (i == 3 ? b[9 + j] : 0);
            return r;
        }

        // ---- colours chosen in Bambu Studio or OrcaSlicer ----------------------------------

        readonly List<uint> filaments = new List<uint>();
        readonly Dictionary<string, int> extruders = new Dictionary<string, int>(); // "object" or "object/part"
        readonly HashSet<string> helpers = new HashSet<string>();                   // modifiers, blockers, cut-outs

        void ReadSlicerSettings()
        {
            string project = UnpackText("Metadata/project_settings.config");
            int at = project == null ? -1 : project.IndexOf("\"filament_colour\"", StringComparison.Ordinal);
            if (at >= 0)
            {
                int open = project.IndexOf('[', at), close = open < 0 ? -1 : project.IndexOf(']', open);
                if (close > 0)
                    foreach (string word in project.Substring(open + 1, close - open - 1).Split(','))
                        filaments.Add(ParseColor(word.Trim().Trim('"')));
            }

            string settings = UnpackText("Metadata/model_settings.config");
            if (settings == null) return;
            byte[] bytes = Encoding.UTF8.GetBytes(settings);
            fixed (byte* start = bytes)
            {
                byte* p = start, end = start + bytes.Length;
                Tag tag = new Tag();
                string obj = null, part = null;
                while (tag.Next(ref p, end))
                {
                    if (tag.Name == "object") { obj = tag.Closing ? null : tag["id"]; part = null; }
                    else if (tag.Name == "part")
                    {
                        part = tag.Closing ? null : tag["id"];
                        string kind = tag["subtype"];
                        if (part != null && kind != null && kind != "normal_part") helpers.Add(obj + "/" + part);
                    }
                    else if (tag.Name == "metadata" && obj != null && tag["key"] == "extruder")
                    {
                        int extruder = Whole(tag["value"]);
                        if (extruder > 0) extruders[part == null ? obj : obj + "/" + part] = extruder;
                    }
                }
            }
        }

        uint Filament(int extruder) { return extruder > 0 && extruder <= filaments.Count ? filaments[extruder - 1] : 0; }

        // ---- layout --------------------------------------------------------------------

        long triangleGuess;
        int visits;

        void Arrange(Part root, bool everything)
        {
            List<Link> build = root.Build;
            if (build.Count == 0)
            {
                HashSet<string> inside = new HashSet<string>();
                foreach (Item item in root.Items.Values) foreach (Link l in item.Links) if (l.Path == null) inside.Add(l.Id);
                build = new List<Link>();
                foreach (string id in root.Items.Keys) if (!inside.Contains(id)) build.Add(new Link { Id = id, Move = Identity });
            }
            foreach (Link link in build) Place(root, link, Identity, null, 0, everything);
        }

        void Place(Part from, Link link, double[] move, string owner, int depth, bool everything)
        {
            Part part = from;
            Item item;
            if (link.Path != null && !parts.TryGetValue(Normal(link.Path), out part)) part = Open(link.Path);
            if (part == null || link.Id == null || !part.Items.TryGetValue(link.Id, out item)) return;
            if (!everything && (item.Type == "support" || item.Type == "solidsupport" || item.Type == "other")) return;
            if (!everything && owner != null && helpers.Contains(owner + "/" + link.Id)) return;
            if (depth > MaxDepth) throw new InvalidDataException("3MF parts are nested too deeply");

            move = Multiply(link.Move, move);
            if (item.Solid != null && item.Solid.Triangles != null && item.Solid.Vertices != null)
            {
                int extruder;
                uint color = 0;
                if (filaments.Count > 0)
                {
                    string top = owner ?? link.Id;
                    if (!extruders.TryGetValue(top + "/" + link.Id, out extruder) && !extruders.TryGetValue(top, out extruder)) extruder = 1;
                    color = Filament(extruder);
                }
                List<uint> group;
                if (color == 0 && item.Material != null && part.Materials.TryGetValue(item.Material, out group)
                    && item.MaterialIndex >= 0 && item.MaterialIndex < group.Count) color = group[item.MaterialIndex];
                placements.Add(new Placement { Item = item, Move = move, Color = color });

                // A tiny file can repeat a part millions of times, so stop before doing the work.
                triangleGuess += (item.Solid.TrianglesEnd - item.Solid.Triangles) / 200;
                if (placements.Count > MaxPlacements || triangleGuess > MaxTriangles) throw new InvalidDataException("Model is too large to preview");
            }
            foreach (Link child in item.Links)
            {
                if (++visits > MaxPlacements * 5) throw new InvalidDataException("Model is too large to preview");
                Place(part, child, move, owner ?? link.Id, depth + 1, everything);
            }
        }

        // ---- mesh lists ------------------------------------------------------------------

        sealed class Piece { public Item Item; public bool IsFaces; public byte* From, To; public long At; public int Room, Count; }

        const int PieceBytes = 256 << 10;

        void* Allocate(long bytes)
        {
            IntPtr m = Marshal.AllocHGlobal((IntPtr)Math.Max(16, bytes));
            memory.Add(m);
            return (void*)m;
        }

        void Decode()
        {
            List<Piece> pieces = new List<Piece>();
            HashSet<Solid> seen = new HashSet<Solid>();
            foreach (Placement place in placements)
            {
                Solid s = place.Item.Solid;
                if (!seen.Add(s)) continue;
                long points = Cut(pieces, place.Item, false, s.Vertices, s.VerticesEnd, 24);
                long faces = Cut(pieces, place.Item, true, s.Triangles, s.TrianglesEnd, 30);
                s.Points = (float*)Allocate(points * 3 * sizeof(float));
                s.Faces = (Face*)Allocate(faces * sizeof(Face));
            }
            Each(pieces.Count, delegate(int i)
            {
                if (cancel.IsCancellationRequested) return;
                if (pieces[i].IsFaces) ReadFaces(pieces[i]); else ReadPoints(pieces[i]);
            });
            cancel.ThrowIfCancellationRequested();

            // Each piece was given more room than it needed; close the gaps.
            foreach (Piece piece in pieces)
            {
                Solid s = piece.Item.Solid;
                if (piece.IsFaces)
                {
                    if (piece.At != s.FaceCount) Buffer.MemoryCopy(s.Faces + piece.At, s.Faces + s.FaceCount, piece.Count * (long)sizeof(Face), piece.Count * (long)sizeof(Face));
                    s.FaceCount += piece.Count;
                }
                else
                {
                    if (piece.At != s.PointCount) Buffer.MemoryCopy(s.Points + piece.At * 3, s.Points + s.PointCount * 3L, piece.Count * 12L, piece.Count * 12L);
                    s.PointCount += piece.Count;
                }
            }
        }

        static long Cut(List<Piece> pieces, Item item, bool faces, byte* from, byte* to, int shortest)
        {
            long total = 0, length = to - from;
            int count = item.Solid.Comments ? 1 : (int)Math.Max(1, length / PieceBytes);
            byte* start = from;
            for (int i = 1; i <= count; i++)
            {
                byte* stop = i == count ? to : from + length * i / count;
                if (stop < start) stop = start;
                while (stop < to && *stop != '<') stop++;
                int room = (int)((stop - start) / shortest) + 2;
                pieces.Add(new Piece { Item = item, IsFaces = faces, From = start, To = stop, At = total, Room = room });
                total += room;
                start = stop;
            }
            return total;
        }

        /// <summary>Step to just after the next element name, skipping anything that is not one.</summary>
        static bool NextElement(ref byte* p, byte* end, byte first, int length)
        {
            while (true)
            {
                while (p < end && *p != '<') p++;
                if (end - p < 3) return false;
                p++;
                if (*p == '!') { SkipMarkup(ref p, end); continue; }
                byte* name = p;
                while (p < end && *p > ' ' && *p != '>' && *p != '/') { if (*p == ':') name = p + 1; p++; }
                if (p - name == length && *name == first) return true;
            }
        }

        static void ReadPoints(Piece piece)
        {
            byte* p = piece.From, end = piece.To;
            float* to = piece.Item.Solid.Points + piece.At * 3;
            int n = 0;
            while (NextElement(ref p, end, (byte)'v', 6)) // vertex
            {
                if (n == piece.Room) throw Damaged();
                to[0] = to[1] = to[2] = float.NaN; // a vertex without numbers hides its triangles
                while (true)
                {
                    while (p < end && *p <= ' ') p++;
                    if (p >= end || *p == '>' || *p == '/') break;
                    byte name = *p++;
                    bool axis = p < end && (*p == '=' || *p <= ' ') && name >= 'x' && name <= 'z';
                    while (p < end && *p != '=' && *p != '>') p++;
                    byte* value;
                    int length;
                    if (!Value(ref p, end, out value, out length)) break;
                    if (axis && !Loader.Number(ref value, value + length, out to[name - 'x'])) to[name - 'x'] = float.NaN;
                }
                to += 3;
                n++;
            }
            piece.Count = n;
        }

        static void ReadFaces(Piece piece)
        {
            byte* p = piece.From, end = piece.To;
            Solid solid = piece.Item.Solid;
            Face* to = solid.Faces + piece.At;
            string lastGroup = null;
            List<uint> group = null;
            int n = 0;
            while (NextElement(ref p, end, (byte)'t', 8)) // triangle
            {
                if (n == piece.Room) throw Damaged();
                Face face = new Face { A = -1, B = -1, C = -1 };
                int color = -1;
                uint paint = 0;
                string pid = null;
                while (true)
                {
                    while (p < end && *p <= ' ') p++;
                    if (p >= end || *p == '>' || *p == '/') break;
                    byte* name = p;
                    while (p < end && *p != '=' && *p > ' ' && *p != '>') { if (*p == ':') name = p + 1; p++; }
                    int nameLength = (int)(p - name);
                    byte* value;
                    int length;
                    if (!Value(ref p, end, out value, out length)) break;
                    if (nameLength == 2 && name[0] == 'v')
                    {
                        int v = Index(value, length);
                        if (name[1] == '1') face.A = v; else if (name[1] == '2') face.B = v; else if (name[1] == '3') face.C = v;
                    }
                    else if (nameLength == 2 && name[0] == 'p' && name[1] == '1') color = Index(value, length);
                    else if (nameLength == 3 && name[0] == 'p' && name[1] == 'i' && name[2] == 'd')
                        pid = SameText(lastGroup, value, length) ? lastGroup : new string((sbyte*)value, 0, length, Encoding.UTF8);
                    else if (nameLength == 11 && name[0] == 'p' && name[6] == 'c' || nameLength == 16 && name[0] == 'm' && name[4] == 's') // paint_color, mmu_segmentation
                        paint = Painted(value, length);
                }
                if (color >= 0 || pid != null)
                {
                    if (pid == null) pid = piece.Item.Material;
                    if (!string.Equals(pid, lastGroup))
                    {
                        lastGroup = pid;
                        if (pid == null || !piece.Item.Part.Materials.TryGetValue(pid, out group)) group = null;
                    }
                    if (color < 0) color = piece.Item.MaterialIndex;
                    if (group != null && color >= 0 && color < group.Count) face.Paint = group[color];
                }
                if (paint != 0) face.Paint = paint;
                if (face.Paint != 0) solid.Painted = true;
                to[n++] = face;
            }
            piece.Count = n;
        }

        static int Index(byte* p, int length)
        {
            long v = 0;
            int i = 0;
            while (i < length && p[i] <= ' ') i++;
            int first = i;
            for (; i < length && p[i] >= '0' && p[i] <= '9'; i++) if ((v = v * 10 + (p[i] - '0')) > int.MaxValue) return -1;
            return i == first ? -1 : (int)v;
        }

        static bool SameText(string text, byte* p, int length)
        {
            if (text == null || text.Length != length) return false;
            for (int i = 0; i < length; i++) if (text[i] != p[i]) return false;
            return true;
        }

        /// <summary>
        /// Brush strokes are stored as a tree that splits the triangle, in hex digits read from the end.
        /// The filament covering most of the triangle stands for all of it.
        /// </summary>
        static uint Painted(byte* text, int length)
        {
            double* share = stackalloc double[17];
            for (int i = 0; i < 17; i++) share[i] = 0;
            int at = length;
            Strokes(text, ref at, 1, share, 0);
            int best = 0;
            for (int i = 1; i < 17; i++) if (share[i] > share[best]) best = i;
            return (uint)best;
        }

        static void Strokes(byte* text, ref int at, double weight, double* share, int depth)
        {
            int code = Hex(text, ref at);
            if (code < 0) return;
            int splits = code & 3;
            if (splits == 0)
            {
                int filament = code >> 2;
                if (filament == 3)
                {
                    int more;
                    do { more = Hex(text, ref at); if (more > 0) filament += more; } while (more == 15);
                }
                if (filament <= 16) share[filament] += weight;
                return;
            }
            if (depth > 24) return;
            for (int i = 0; i <= splits; i++) Strokes(text, ref at, weight / (splits + 1), share, depth + 1);
        }

        static int Hex(byte* text, ref int at)
        {
            if (at <= 0) return -1;
            int c = text[--at];
            return c >= '0' && c <= '9' ? c - '0' : (c | 32) >= 'a' && (c | 32) <= 'f' ? (c | 32) - 'a' + 10 : -1;
        }

        // ---- to the graphics card -----------------------------------------------------------

        sealed class Bucket { public int Count, Next; }

        /// <summary>Triangles are grouped by colour, so each colour is one draw.</summary>
        Dictionary<uint, Bucket> Sort(uint mask, out long total)
        {
            Dictionary<uint, Bucket> buckets = new Dictionary<uint, Bucket>();
            total = 0;
            foreach (Placement place in placements)
            {
                Solid s = place.Item.Solid;
                total += s.FaceCount;
                if (total > MaxTriangles) throw new InvalidDataException("Model is too large to preview");
                if (!s.Painted) { Find(buckets, place.Color & mask).Count += s.FaceCount; continue; }
                uint last = 0;
                Bucket bucket = null;
                for (int i = 0; i < s.FaceCount; i++)
                {
                    uint color = ColorOf(s.Faces[i].Paint, place.Color) & mask;
                    if (bucket == null || color != last) { bucket = Find(buckets, color); last = color; }
                    bucket.Count++;
                }
            }
            return buckets;
        }

        static Bucket Find(Dictionary<uint, Bucket> buckets, uint color)
        {
            Bucket b;
            if (!buckets.TryGetValue(color, out b)) buckets.Add(color, b = new Bucket());
            return b;
        }

        uint ColorOf(uint paint, uint normal)
        {
            if (paint == 0) return normal;
            if (paint >= 256) return filaments.Count > 0 ? normal : paint;
            uint c = Filament((int)paint);
            return c != 0 ? c : normal;
        }

        struct Job { public Placement Place; public int From, To, At; }

        Mesh Build(double scale)
        {
            long total;
            uint mask = 0xFFFFFFFF;
            Dictionary<uint, Bucket> buckets = Sort(mask, out total);
            if (buckets.Count > 256) buckets = Sort(mask = 0xFFE0E0E0, out total); // photo-like colouring: near enough
            if (total == 0) throw new InvalidDataException("3MF contains no triangles");

            List<ColorRange> ranges = new List<ColorRange>();
            int next = 0;
            foreach (KeyValuePair<uint, Bucket> b in buckets)
            {
                if (b.Value.Count == 0) continue;
                ranges.Add(new ColorRange { Start = next * 3, Count = b.Value.Count * 3, Color = b.Key == 0 ? Theme.Model : Linear(b.Key) });
                b.Value.Next = next;
                next += b.Value.Count;
            }

            List<Job> jobs = new List<Job>();
            List<Placement> painted = new List<Placement>();
            foreach (Placement place in placements)
            {
                Solid s = place.Item.Solid;
                if (s.Painted) { painted.Add(place); continue; }
                Bucket bucket = buckets[place.Color & mask];
                const int block = 32768;
                for (int from = 0; from < s.FaceCount; from += block)
                    jobs.Add(new Job { Place = place, From = from, To = Math.Min(s.FaceCount, from + block), At = bucket.Next + from });
                bucket.Next += s.FaceCount;
            }

            Gpu gpu = Gpu.Instance;
            Upload upload = gpu.BeginUpload(checked((int)total * 3));
            bool done = false;
            try
            {
                Bounds bounds = Bounds.Empty;
                try
                {
                    Vertex* vertices = upload.Data;
                    object sync = new object();
                    if (jobs.Count > 0) Each(jobs.Count, delegate(int i)
                    {
                        if (cancel.IsCancellationRequested) return;
                        Bounds local = Bounds.Empty;
                        Job job = jobs[i];
                        double* m = stackalloc double[12];
                        for (int k = 0; k < 12; k++) m[k] = job.Place.Move[k] * scale;
                        Solid s = job.Place.Item.Solid;
                        Vertex* v = vertices + job.At * 3L;
                        for (int f = job.From; f < job.To; f++, v += 3) Emit(s, s.Faces + f, m, v, ref local);
                        lock (sync) bounds.Merge(local);
                    });
                    foreach (Placement place in painted)
                    {
                        cancel.ThrowIfCancellationRequested();
                        PlacePainted(place, buckets, mask, scale, vertices, ref bounds);
                    }
                }
                finally { gpu.EndUpload(upload); }
                cancel.ThrowIfCancellationRequested();
                Mesh mesh = Loader.Finish(gpu, upload, (int)total, bounds, size);
                mesh.Ranges = ranges.ToArray();
                done = true;
                return mesh;
            }
            finally { if (!done) gpu.Recycle(upload.Buffer, upload.Capacity); }
        }

        void PlacePainted(Placement place, Dictionary<uint, Bucket> buckets, uint mask, double scale, Vertex* vertices, ref Bounds bounds)
        {
            double* m = stackalloc double[12];
            for (int k = 0; k < 12; k++) m[k] = place.Move[k] * scale;
            Solid s = place.Item.Solid;
            uint last = 0;
            Bucket bucket = null;
            for (int f = 0; f < s.FaceCount; f++)
            {
                uint color = ColorOf(s.Faces[f].Paint, place.Color) & mask;
                if (bucket == null || color != last) { bucket = buckets[color]; last = color; }
                Emit(s, s.Faces + f, m, vertices + bucket.Next++ * 3L, ref bounds);
            }
        }

        static void Emit(Solid s, Face* face, double* m, Vertex* v, ref Bounds bounds)
        {
            uint n = (uint)s.PointCount;
            if ((uint)face->A >= n || (uint)face->B >= n || (uint)face->C >= n) { v[0] = v[1] = v[2] = new Vertex(); return; }
            float* t = stackalloc float[9];
            Move(s.Points + face->A * 3L, m, t);
            Move(s.Points + face->B * 3L, m, t + 3);
            Move(s.Points + face->C * 3L, m, t + 6);
            Loader.Emit(t, v, ref bounds);
        }

        static void Move(float* p, double* m, float* to)
        {
            double x = p[0], y = p[1], z = p[2];
            to[0] = (float)(x * m[0] + y * m[3] + z * m[6] + m[9]);
            to[1] = (float)(x * m[1] + y * m[4] + z * m[7] + m[10]);
            to[2] = (float)(x * m[2] + y * m[5] + z * m[8] + m[11]);
        }

        /// <summary>Screen colour to light. Black is lifted a little, or black filament would hide its own shape.</summary>
        static Float4 Linear(uint c) { return new Float4(Channel(c >> 16 & 255), Channel(c >> 8 & 255), Channel(c & 255), 1); }
        static double Channel(uint c) { return 0.035 + 0.925 * Math.Pow(c / 255.0, 2.2); }
    }
}
