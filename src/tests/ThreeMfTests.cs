using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using Peek3D;

static partial class Tests
{
    const string Rels = "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Target='/3D/3dmodel.model' Id='r0' Type='http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel'/></Relationships>";

    // A corner of a 10 x 20 x 30 box: two triangles.
    const string Vertices = "<vertices><vertex x=\"0\" y=\"0\" z=\"0\"/><vertex x=\"10\" y=\"0\" z=\"0\"/><vertex x=\"0\" y=\"20\" z=\"0\"/><vertex x=\"0\" y=\"0\" z=\"30\"/></vertices>";
    const string Triangles = "<triangles><triangle v1=\"0\" v2=\"1\" v3=\"2\"/><triangle v1=\"0\" v2=\"1\" v3=\"3\"/></triangles>";
    const string Solid = "<mesh>" + Vertices + Triangles + "</mesh>";

    static byte[] Zip(CompressionLevel level, params string[] namesAndTexts)
    {
        MemoryStream m = new MemoryStream();
        using (ZipArchive z = new ZipArchive(m, ZipArchiveMode.Create, true))
            for (int i = 0; i < namesAndTexts.Length; i += 2)
                using (Stream s = z.CreateEntry(namesAndTexts[i], level).Open())
                {
                    byte[] b = Encoding.UTF8.GetBytes(namesAndTexts[i + 1]);
                    s.Write(b, 0, b.Length);
                }
        return m.ToArray();
    }

    static string Model(string resources, string build, string attributes)
    {
        return "<?xml version=\"1.0\"?><model unit=\"millimeter\" xmlns=\"x\" " + attributes + "><metadata name=\"a\">1 &gt; 0</metadata><resources>" + resources + "</resources><build>" + build + "</build></model>";
    }

    static Mesh Load3(byte[] data)
    {
        byte[] padded = Enumerable.Repeat((byte)0x3C, data.Length + 4096).ToArray(); // '<' after the end, as in a reused buffer
        data.CopyTo(padded, 0);
        return Loader.ParseThreeMf(padded, data.Length, CancellationToken.None);
    }

    static Mesh Load3(string model, params string[] more)
    {
        return Load3(Zip(CompressionLevel.Optimal, new[] { "_rels/.rels", Rels, "3D/3dmodel.model", model }.Concat(more).ToArray()));
    }

    static bool Rejects3(byte[] data, string word)
    {
        try { Load3(data); return false; }
        catch (InvalidDataException e) { return word == null || e.Message.Contains(word); }
    }

    /// <summary>Triangles per colour, brightest channel first letter: r, g, b, w(hite), k (black) or - (no colour).</summary>
    static string Colors(Mesh m)
    {
        return string.Join(" ", m.Ranges.Select(r =>
        {
            Float4 c = r.Color;
            string n = c.X == Theme.Model.X && c.Y == Theme.Model.Y ? "-" : c.X > .5 && c.Y > .5 ? "w" : c.X > .5 ? "r" : c.Y > .5 ? "g" : c.Z > .5 ? "b" : "k";
            return n + r.Count / 3;
        }).OrderBy(x => x, StringComparer.Ordinal));
    }

    static void ThreeMfTests()
    {
        string plain = Model("<object id=\"1\" type=\"model\">" + Solid + "</object>", "<item objectid=\"1\"/>", "");
        Expect(Box(Load3(plain), 2, 0, 0, 0, 10, 20, 30), "simple file");
        Expect(Box(Load3(Zip(CompressionLevel.NoCompression, "3D/3dmodel.model", plain)), 2, 0, 0, 0, 10, 20, 30), "uncompressed zip without relationships");
        Expect(Box(Load3(plain.Replace("millimeter", "inch")), 2, 0, 0, 0, 254, 508, 762), "inches");
        Expect(Box(Load3(plain.Replace("<item objectid=\"1\"/>", "")), 2, 0, 0, 0, 10, 20, 30), "nothing on the plate: shows the objects");
        Expect(Box(Load3(plain.Replace("<vertex x=\"0\" y=\"0\" z=\"0\"/>", "<vertex x=\"0\" y=\"0\" z=\"0\"/><!-- <vertex x=\"900\" y=\"1\" z=\"1\"/> -->")), 2, 0, 0, 0, 10, 20, 30), "comment inside a list");
        Expect(Box(Load3(plain.Replace("<", "<c:").Replace("<c:/", "</c:").Replace("<c:?", "<?").Replace("\"", "'").Replace("x='10' y='0' z='0'", "\r\n z = '0'\ty='0' x='1.0e+1' ")), 2, 0, 0, 0, 10, 20, 30), "prefixes, single quotes, other order, exponents");
        byte[] wide = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(plain)).ToArray();
        MemoryStream w = new MemoryStream();
        using (ZipArchive z = new ZipArchive(w, ZipArchiveMode.Create, true)) using (Stream s = z.CreateEntry("3D/3dmodel.model").Open()) s.Write(wide, 0, wide.Length);
        Expect(Box(Load3(w.ToArray()), 2, 0, 0, 0, 10, 20, 30), "UTF-16");

        // Turned a quarter about Z, then moved by the assembly, then doubled by the plate: order matters.
        string nested = Model("<object id=\"1\">" + Solid + "</object><object id=\"2\"><components><component objectid=\"1\" transform=\"0 1 0 -1 0 0 0 0 1 100 0 0\"/><component objectid=\"1\"/></components></object>",
            "<item objectid=\"2\" transform=\"2 0 0 0 2 0 0 0 2 0 0 5\"/>", "");
        Expect(Box(Load3(nested), 4, 0, 0, 5, 200, 40, 65), "assembly: nested transforms in the right order");
        string other = Model("<object id=\"7\">" + Solid + "</object>", "", "");
        string split = Model("<object id=\"1\"><components><component p:path=\"/3D/Objects/a%20b.model\" objectid=\"7\" transform=\"1 0 0 0 1 0 0 0 1 0 0 1\"/></components></object>", "<item objectid=\"1\"/>", "");
        Expect(Box(Load3(split, "3D/Objects/a b.model", other), 2, 0, 0, 1, 10, 20, 31), "object kept in its own file");

        string bad = plain.Replace("v3=\"3\"", "v3=\"99\"");
        Expect(Box(Load3(bad), 2, 0, 0, 0, 10, 20, 0), "triangle pointing nowhere ignored");
        Expect(Box(Load3(plain.Replace("z=\"30\"", "")), 2, 0, 0, 0, 10, 20, 0), "vertex without a coordinate ignored");

        // ---- colours
        const string paints = "<basematerials id=\"9\"><base name=\"a\" displaycolor=\"#FF0000\"/><base name=\"b\" displaycolor=\"#0000FFFF\"/></basematerials>";
        string colored = Model(paints + "<object id=\"1\" pid=\"9\" pindex=\"1\">" + Solid + "</object><object id=\"2\">" + Solid + "</object>", "<item objectid=\"1\"/><item objectid=\"2\"/>", "");
        Expect(Colors(Load3(plain)) == "-2", "no colour in the file: standard colour");
        Expect(Colors(Load3(colored)) == "-2 b2", "colour per object: " + Colors(Load3(colored)));
        string per = colored.Replace("<triangle v1=\"0\" v2=\"1\" v3=\"3\"/>", "<triangle v1=\"0\" v2=\"1\" v3=\"3\" pid=\"9\" p1=\"0\"/>");
        Expect(Colors(Load3(per)) == "-1 b1 r2", "colour per triangle: " + Colors(Load3(per)));

        const string project = "{ \"filament_colour\": [ \"#00FF00\", \"#FFFFFF\", \"#000000\" ] }";
        string parts = Model(paints + "<object id=\"1\" pid=\"9\" pindex=\"0\">" + Solid + "</object><object id=\"2\">" + Solid + "</object><object id=\"3\">" + Solid.Replace("x=\"10\"", "x=\"500\"")
            + "</object><object id=\"8\"><components><component objectid=\"1\"/><component objectid=\"2\"/><component objectid=\"3\"/></components></object>", "<item objectid=\"8\"/>", "");
        const string settings = "<config><object id=\"8\"><metadata key=\"extruder\" value=\"3\"/><part id=\"1\" subtype=\"normal_part\"><metadata key=\"extruder\" value=\"1\"/></part><part id=\"2\" subtype=\"normal_part\"></part><part id=\"3\" subtype=\"modifier_part\"></part></object></config>";
        Mesh bambu = Load3(parts, "Metadata/project_settings.config", project, "Metadata/model_settings.config", settings);
        Expect(Colors(bambu) == "g2 k2" && Box(bambu, 4, 0, 0, 0, 10, 20, 30), "Bambu project: filament colours win, modifier hidden: " + Colors(bambu));
        string strokes = plain.Replace("v3=\"2\"/>", "v3=\"2\" paint_color=\"8\"/>").Replace("v3=\"3\"/>", "v3=\"3\" paint_color=\"40C0C0C3\"/>");
        Mesh brushed = Load3(strokes, "Metadata/project_settings.config", project);
        Expect(Colors(brushed) == "k1 w1", "painted triangles: " + Colors(brushed));

        // ---- large lists are cut into pieces and read in parallel
        StringBuilder v = new StringBuilder("<vertices>"), t = new StringBuilder("<triangles>");
        const int n = 200000;
        for (int i = 0; i < n; i++) v.Append("<vertex x=\"").Append(i % 1000).Append("\" y=\"").Append(i / 1000).Append(".125\" z=\"").Append(i).Append("\"/>");
        for (int i = 0; i + 2 < n; i++) t.Append("<triangle v1=\"").Append(i).Append("\" v2=\"").Append(i + 1).Append("\" v3=\"").Append(i + 2).Append("\"/>");
        string big = Model("<object id=\"1\"><mesh>" + v + "</vertices>" + t + "</triangles></mesh></object>", "<item objectid=\"1\"/>", "");
        Expect(Box(Load3(big), n - 2, 0, .125, 0, 999, 199.125, n - 1), "200k triangles in pieces");

        // ---- things that must be refused, not crash
        byte[] good = Zip(CompressionLevel.Optimal, "_rels/.rels", Rels, "3D/3dmodel.model", plain);
        Expect(Rejects3(new byte[0], "empty"), "empty file");
        Expect(Rejects3(Encoding.ASCII.GetBytes("solid not a zip at all, just text"), "Not a valid"), "not a zip");
        Expect(Enumerable.Range(1, good.Length - 1).All(k => Rejects3(good.Take(k).ToArray(), null)), "cut off anywhere");
        Expect(Rejects3(Zip(CompressionLevel.Optimal, "3D/3dmodel.model", Model("", "", ""), "Metadata/plate_1.gcode", "G1"), "G-code"), "sliced file explains itself");
        Expect(Rejects3(Zip(CompressionLevel.Optimal, "readme.txt", "hi"), "no models"), "zip without a model");
        string loop = Model("<object id=\"1\"><components><component objectid=\"1\"/></components></object>", "<item objectid=\"1\"/>", "");
        Expect(Rejects3(Zip(CompressionLevel.Optimal, "3D/3dmodel.model", loop), null), "object containing itself");
        StringBuilder bomb = new StringBuilder("<object id=\"0\">" + Solid + "</object>");
        for (int i = 1; i < 30; i++) bomb.Append("<object id=\"" + i + "\"><components>" + string.Concat(Enumerable.Repeat("<component objectid=\"" + (i - 1) + "\"/>", 8)) + "</components></object>");
        Stopwatch clock = Stopwatch.StartNew();
        Expect(Rejects3(Zip(CompressionLevel.Optimal, "3D/3dmodel.model", Model(bomb.ToString(), "<item objectid=\"29\"/>", "")), "too large") && clock.ElapsedMilliseconds < 3000, "8^29 copies refused in " + clock.ElapsedMilliseconds + " ms");

        // Random damage, uncompressed so that it reaches the XML reader.
        byte[] clean = Zip(CompressionLevel.NoCompression, "_rels/.rels", Rels, "3D/3dmodel.model", per, "Metadata/project_settings.config", project, "Metadata/model_settings.config", settings);
        Random random = new Random(12345);
        const string nasty = "<>/\"'=!-?: \0\t9vtp#&%[]";
        int shown = 0, refused = 0;
        string surprise = null;
        for (int i = 0; i < 20000 && surprise == null; i++)
        {
            byte[] d = (byte[])clean.Clone();
            for (int k = random.Next(1, 12); k > 0; k--) d[random.Next(d.Length)] = random.Next(2) == 0 ? (byte)nasty[random.Next(nasty.Length)] : (byte)random.Next(256);
            try { Load3(d).Release(); shown++; }
            catch (InvalidDataException) { refused++; }
            catch (Exception e) { surprise = i + ": " + e; }
        }
        Expect(surprise == null, "20,000 randomly damaged files: " + shown + " shown, " + refused + " refused " + surprise);
    }

    /// <summary>Check real files against numbers from an independent XML parser: path|unit|triangles|min xyz|max xyz.</summary>
    static void Compare(string expected)
    {
        int same = 0;
        List<double> times = new List<double>();
        List<string> slow = new List<string>();
        foreach (string line in File.ReadAllLines(expected))
        {
            string[] f = line.Split('|');
            Mesh m = Loader.Load(f[0], CancellationToken.None);
            double[] want = f.Skip(3).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray(), got = { m.MinX, m.MinY, m.MinZ, m.MaxX, m.MaxY, m.MaxZ };
            bool ok = m.Triangles == int.Parse(f[2]) && want.Zip(got, (a, b) => Math.Abs(a - b) < 1e-3).All(x => x) && m.Ranges.Sum(r => r.Count) == m.Triangles * 3;
            if (ok) same++; else Expect(false, f[0] + "\n      got " + m.Triangles + " | " + string.Join(" ", got) + "\n      want " + string.Join(" ", f.Skip(2)));
            times.Add(m.LoadMs);
            if (m.LoadMs > 40) slow.Add(string.Format(CultureInfo.InvariantCulture, "{0:0} ms  {1:N0} triangles  {2}", m.LoadMs, m.Triangles, Path.GetFileName(f[0])));
            m.Release();
        }
        times.Sort();
        Expect(same == times.Count, same + " of " + times.Count + " files match the reference");
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "load: median {0:0.0} ms  p95 {1:0.0}  max {2:0.0}", times[times.Count / 2], times[(int)(times.Count * .95)], times.Last()));
        foreach (string s in slow) Console.WriteLine("  " + s);
    }
}
