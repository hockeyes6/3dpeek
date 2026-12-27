using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Peek3D
{
    public static class Folder
    {
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int StrCmpLogicalW(string a, string b);

        public static bool IsModel(string path)
        {
            string ext = Path.GetExtension(path);
            return string.Equals(ext, ".stl", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".3mf", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Models in a folder, in the same order Explorer sorts names.</summary>
        public static List<string> Models(string folder)
        {
            List<string> files = new List<string>();
            foreach (string f in Directory.EnumerateFiles(folder)) if (IsModel(f)) files.Add(f);
            files.Sort(StrCmpLogicalW);
            return files;
        }

        static CancellationTokenSource running = new CancellationTokenSource();

        /// <summary>Quietly load the files around this one so the next keypress is instant.</summary>
        public static void Prefetch(string path, IList<string> files, int ahead, int behind)
        {
            CancellationTokenSource mine = new CancellationTokenSource();
            Interlocked.Exchange(ref running, mine).Cancel();
            CancellationToken token = mine.Token;
            Task.Factory.StartNew(delegate
            {
                try
                {
                    if (!IsLocal(path)) return;
                    IList<string> list = files ?? Models(Path.GetDirectoryName(path));
                    int at = list.IndexOf(path);
                    if (at < 0) return;
                    for (int step = 1; step <= Math.Max(ahead, behind); step++)
                    {
                        if (step <= ahead) Warm(list, at + step, token);
                        if (step <= behind) Warm(list, at - step, token);
                    }
                }
                catch (Exception) { } // only ever an optimisation
            }, token);
        }

        static void Warm(IList<string> list, int index, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (index < 0 || index >= list.Count) return;
            try
            {
                if (new FileInfo(list[index]).Length > 64 << 20) return;
                MeshCache.Get(list[index], token).Release();
            }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>Cloud and network drives would have to download files nobody asked for.</summary>
        static bool IsLocal(string path)
        {
            string root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return false;
            DriveInfo d = new DriveInfo(root);
            const FileAttributes recall = (FileAttributes)0x00441000; // offline | recall on open | recall on data access
            return d.DriveType == DriveType.Fixed && (d.DriveFormat == "NTFS" || d.DriveFormat == "ReFS")
                && (File.GetAttributes(path) & recall) == 0;
        }
    }
}
