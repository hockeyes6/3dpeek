using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Peek3D
{
    /// <summary>The GPU was reset or removed; everything on it has to be rebuilt.</summary>
    public sealed class GpuLostException : Exception
    {
        public GpuLostException(int hr) : base("Graphics device lost (0x" + hr.ToString("X8") + ")") { }
    }

    /// <summary>
    /// One Direct3D 11 device per process, called straight through the COM vtables so there
    /// is nothing to install. The device is shared by every preview, which is what keeps
    /// the second and later files fast. Creation calls are free-threaded; anything that
    /// touches the context must hold <see cref="Sync"/>.
    /// </summary>
    internal sealed unsafe class Gpu
    {
        public const uint FormatColor = 87;      // B8G8R8A8_UNORM
        const uint FormatDepth = 40;             // D32_FLOAT
        const uint FormatFloat3 = 6;             // R32G32B32_FLOAT
        const uint FormatNormal = 24;            // R10G10B10A2_UNORM
        public const uint Samples = 4;

        static readonly object InstanceLock = new object();
        static Gpu instance;

        public static Gpu Instance
        {
            get { lock (InstanceLock) { return instance ?? (instance = new Gpu()); } }
        }

        /// <summary>Forget a lost device. The next use of Instance creates a new one.</summary>
        public static void Discard(Gpu lost)
        {
            lock (InstanceLock) { if (instance == lost) instance = null; }
            lost.EmptyPool();
            MeshCache.Clear();
        }

        public readonly object Sync = new object();
        IntPtr device, context, factory;
        IntPtr vsModel, psModel, vsBack, psBack, layout, constants, rasterSolid, rasterWire;

        /// <summary>For tests: behave like a PC without a usable graphics card.</summary>
        internal static bool ForceSoftware;

        Gpu()
        {
            int level;
            const uint bgra = 0x20;
            int hr = ForceSoftware ? -1 : D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, bgra, null, 0, 7, out device, out level, out context);
            if (hr < 0) // no usable hardware driver: fall back to the software rasteriser
                hr = D3D11CreateDevice(IntPtr.Zero, 5, IntPtr.Zero, bgra, null, 0, 7, out device, out level, out context);
            Check(hr);

            BindContext();

            Guid iidDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Guid iidFactory = new Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369");
            IntPtr dxgi, adapter;
            Check(Marshal.QueryInterface(device, ref iidDevice, out dxgi));
            Check(Fn<OutPtr>(dxgi, 7)(dxgi, out adapter));
            Check(Fn<GetParentFn>(adapter, 6)(adapter, ref iidFactory, out factory));
            Marshal.Release(adapter);
            Marshal.Release(dxgi);

            byte[] vs = Resource("model.vs"), ps = Resource("model.ps"), bvs = Resource("back.vs"), bps = Resource("back.ps");
            vsModel = Shader(12, vs);
            psModel = Shader(15, ps);
            vsBack = Shader(12, bvs);
            psBack = Shader(15, bps);

            IntPtr position = Marshal.StringToHGlobalAnsi("POSITION"), normal = Marshal.StringToHGlobalAnsi("NORMAL");
            InputElement* elements = stackalloc InputElement[2];
            elements[0] = new InputElement { Name = position, Format = FormatFloat3, Offset = 0 };
            elements[1] = new InputElement { Name = normal, Format = FormatNormal, Offset = 12 };
            fixed (byte* code = vs)
                Check(Fn<CreateLayoutFn>(device, 11)(device, elements, 2, code, (IntPtr)vs.Length, out layout));
            Marshal.FreeHGlobal(position);
            Marshal.FreeHGlobal(normal);

            BufferDesc cb = new BufferDesc { ByteWidth = (uint)sizeof(SceneConstants), Bind = 4 };
            Check(Fn<CreateBufferFn>(device, 3)(device, &cb, null, out constants));

            RasterDesc raster = new RasterDesc { Fill = 3, Cull = 1, DepthClip = 1, Multisample = 1 };
            Check(Fn<CreateRasterFn>(device, 22)(device, &raster, out rasterSolid));
            raster.Fill = 2;
            Check(Fn<CreateRasterFn>(device, 22)(device, &raster, out rasterWire));
        }

        // ---- resources ---------------------------------------------------------------

        // Vertex buffers are recycled. Creating one per model makes some drivers (AMD at least) grow
        // by hundreds of megabytes while flipping through files, and never give it back.
        const long SpareLimit = 48L << 20;
        readonly List<Upload> spare = new List<Upload>();
        long spareBytes;
        bool retired;

        /// <summary>Get a buffer with its memory mapped, ready to be filled front to back.</summary>
        public Upload BeginUpload(int vertexCount)
        {
            long bytes = Math.Max(1, (long)vertexCount) * sizeof(Vertex);
            if (bytes > int.MaxValue) throw new InvalidDataException("Model is too large to preview");
            Upload u = new Upload();
            lock (spare)
            {
                int best = -1;
                for (int i = 0; i < spare.Count; i++)
                    if (spare[i].Capacity >= bytes && spare[i].Capacity <= bytes * 4 + (1 << 20) && (best < 0 || spare[i].Capacity < spare[best].Capacity)) best = i;
                if (best >= 0)
                {
                    u = spare[best];
                    spare.RemoveAt(best);
                    spareBytes -= u.Capacity;
                }
            }
            if (u.Buffer == IntPtr.Zero)
            {
                // Rounded up by at most a quarter so that buffers fit many models.
                long size = 1 << 16;
                while (size < bytes) size += Math.Max(1 << 16, size / 4 & ~0xFFFFL);
                u.Capacity = Math.Min(size, int.MaxValue & ~0xF);
                BufferDesc desc = new BufferDesc { ByteWidth = (uint)u.Capacity, Usage = 2, Bind = 1, Cpu = 0x10000 };
                int hr = Fn<CreateBufferFn>(device, 3)(device, &desc, null, out u.Buffer);
                if (hr == unchecked((int)0x80070057) || hr == unchecked((int)0x8007000E))
                    throw new InvalidDataException("Model is too large for the graphics card");
                Check(hr);
            }
            Mapped map;
            int mapped;
            lock (Sync) mapped = Fn<MapFn>(context, 14)(context, u.Buffer, 0, 5, 0, out map); // WRITE_NO_OVERWRITE
            if (mapped < 0) { Marshal.Release(u.Buffer); Check(mapped); }
            u.Data = (Vertex*)map.Data;
            return u;
        }

        public void EndUpload(Upload u)
        {
            lock (Sync) Fn<UnmapFn>(context, 15)(context, u.Buffer, 0);
        }

        public void Recycle(IntPtr buffer, long capacity)
        {
            lock (spare)
            {
                if (!retired && spareBytes + capacity <= SpareLimit)
                {
                    spare.Add(new Upload { Buffer = buffer, Capacity = capacity });
                    spareBytes += capacity;
                    return;
                }
            }
            Marshal.Release(buffer);
        }

        void EmptyPool()
        {
            lock (spare)
            {
                retired = true;
                foreach (Upload u in spare) Marshal.Release(u.Buffer);
                spare.Clear();
                spareBytes = 0;
            }
        }

        public IntPtr CreateTexture(int width, int height, uint format, uint samples, uint usage, uint bind, uint cpu)
        {
            TextureDesc desc = new TextureDesc
            {
                Width = (uint)width, Height = (uint)height, Mips = 1, Array = 1,
                Format = format, Samples = samples, Usage = usage, Bind = bind, Cpu = cpu
            };
            IntPtr texture;
            Check(Fn<CreateTextureFn>(device, 5)(device, &desc, null, out texture));
            return texture;
        }

        public Target CreateTarget(int width, int height)
        {
            Target t = new Target { Width = width, Height = height };
            t.Color = CreateTexture(width, height, FormatColor, Samples, 0, 0x20, 0);
            t.Depth = CreateTexture(width, height, FormatDepth, Samples, 0, 0x40, 0);
            Check(Fn<CreateViewFn>(device, 9)(device, t.Color, IntPtr.Zero, out t.ColorView));
            Check(Fn<CreateViewFn>(device, 10)(device, t.Depth, IntPtr.Zero, out t.DepthView));
            return t;
        }

        public IntPtr CreateSwapChain(IntPtr window, int width, int height)
        {
            SwapDesc desc = new SwapDesc
            {
                Width = (uint)width, Height = (uint)height, Format = FormatColor, Samples = 1,
                Usage = 0x20, Buffers = 2, Window = window, Windowed = 1, Effect = 4 // FLIP_DISCARD
            };
            IntPtr chain;
            lock (Sync)
            {
                Check(Fn<CreateSwapFn>(factory, 10)(factory, device, &desc, out chain));
                Fn<WindowAssociationFn>(factory, 8)(factory, window, 3); // no Alt+Enter handling
            }
            return chain;
        }

        public void ResizeSwapChain(IntPtr chain, int width, int height)
        {
            lock (Sync)
            {
                clearState(context);
                Check(Fn<ResizeFn>(chain, 13)(chain, 0, (uint)width, (uint)height, 0, 0));
            }
        }

        // ---- drawing -----------------------------------------------------------------

        /// <summary>Draw the scene into the multisampled target. The mesh may be null.</summary>
        public void Draw(Target target, ref SceneConstants scene, Mesh mesh, bool wireframe, bool singleColor = false)
        {
            lock (Sync)
            {
                fixed (SceneConstants* p = &scene) updateSubresource(context, constants, 0, null, p, 0, 0);
                IntPtr cb = constants, view = target.ColorView;
                Viewport port = new Viewport { Width = target.Width, Height = target.Height, MaxDepth = 1 };
                setViewports(context, 1, &port);
                setTopology(context, 4);
                vsConstants(context, 0, 1, &cb);
                psConstants(context, 0, 1, &cb);

                setTargets(context, 1, &view, IntPtr.Zero);
                setLayout(context, IntPtr.Zero);
                setRaster(context, rasterSolid);
                vsShader(context, vsBack, null, 0);
                psShader(context, psBack, null, 0);
                draw(context, 3, 0);

                if (mesh != null)
                {
                    IntPtr vertices = mesh.Buffer;
                    uint stride = (uint)sizeof(Vertex), offset = 0;
                    clearDepth(context, target.DepthView, 1, 1f, 0);
                    setTargets(context, 1, &view, target.DepthView);
                    setLayout(context, layout);
                    setVertices(context, 0, 1, &vertices, &stride, &offset);
                    setRaster(context, wireframe ? rasterWire : rasterSolid);
                    vsShader(context, vsModel, null, 0);
                    psShader(context, psModel, null, 0);
                    if (mesh.Ranges == null || singleColor) draw(context, (uint)mesh.Triangles * 3, 0);
                    else foreach (ColorRange range in mesh.Ranges)
                    {
                        scene.Color = range.Color;
                        fixed (SceneConstants* p = &scene) updateSubresource(context, constants, 0, null, p, 0, 0);
                        draw(context, (uint)range.Count, (uint)range.Start);
                    }
                }
            }
        }

        public void Present(IntPtr chain, Target target)
        {
            lock (Sync)
            {
                Guid iidTexture = IidTexture;
                IntPtr back;
                Check(Fn<GetBufferFn>(chain, 9)(chain, 0, ref iidTexture, out back));
                resolve(context, back, 0, target.Color, 0, FormatColor);
                Marshal.Release(back);
                Check(Fn<PresentFn>(chain, 8)(chain, 0, 0));
            }
        }

        /// <summary>Copy the target back to system memory as tightly packed BGRA rows.</summary>
        public byte[] ReadPixels(Target target)
        {
            int w = target.Width, h = target.Height;
            byte[] result = new byte[w * h * 4];
            IntPtr flat = CreateTexture(w, h, FormatColor, 1, 0, 0, 0);
            IntPtr staging = CreateTexture(w, h, FormatColor, 1, 3, 0, 0x20000);
            try
            {
                lock (Sync)
                {
                    resolve(context, flat, 0, target.Color, 0, FormatColor);
                    Fn<CopyFn>(context, 47)(context, staging, flat);
                    Mapped map;
                    Check(Fn<MapFn>(context, 14)(context, staging, 0, 1, 0, out map));
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(map.Data + (int)(y * map.RowPitch), result, y * w * 4, w * 4);
                    Fn<UnmapFn>(context, 15)(context, staging, 0);
                }
            }
            finally { Marshal.Release(flat); Marshal.Release(staging); }
            return result;
        }

        /// <summary>Drop every binding and let the driver really free released objects.</summary>
        public void Trim()
        {
            lock (Sync) { clearState(context); Fn<VoidFn>(context, 111)(context); }
        }

        // ---- plumbing ----------------------------------------------------------------

        static readonly Guid IidTexture = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

        static void Check(int hr)
        {
            if (hr >= 0) return;
            if (hr == unchecked((int)0x887A0005) || hr == unchecked((int)0x887A0006) ||
                hr == unchecked((int)0x887A0007) || hr == unchecked((int)0x887A0020))
                throw new GpuLostException(hr);
            throw new COMException("Direct3D call failed (0x" + hr.ToString("X8") + ")", hr);
        }

        static T Fn<T>(IntPtr obj, int slot) where T : class
        {
            IntPtr* table = *(IntPtr**)obj;
            return (T)(object)Marshal.GetDelegateForFunctionPointer(table[slot], typeof(T));
        }

        IntPtr Shader(int slot, byte[] code)
        {
            IntPtr shader;
            fixed (byte* p = code)
                Check(Fn<CreateShaderFn>(device, slot)(device, p, (IntPtr)code.Length, IntPtr.Zero, out shader));
            return shader;
        }

        static byte[] Resource(string name)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                byte[] data = new byte[s.Length];
                int read = 0;
                while (read < data.Length) read += s.Read(data, read, data.Length - read);
                return data;
            }
        }

        // Context calls made every frame are bound once.
        SetBuffersFn vsConstants, psConstants;
        SetShaderFn vsShader, psShader;
        DrawFn draw;
        SetPtrFn setLayout, setRaster;
        SetVerticesFn setVertices;
        SetUintFn setTopology;
        SetTargetsFn setTargets;
        SetViewportsFn setViewports;
        UpdateFn updateSubresource;
        ClearDepthFn clearDepth;
        ResolveFn resolve;
        VoidFn clearState;

        void BindContext()
        {
            vsConstants = Fn<SetBuffersFn>(context, 7);
            psShader = Fn<SetShaderFn>(context, 9);
            vsShader = Fn<SetShaderFn>(context, 11);
            draw = Fn<DrawFn>(context, 13);
            psConstants = Fn<SetBuffersFn>(context, 16);
            setLayout = Fn<SetPtrFn>(context, 17);
            setVertices = Fn<SetVerticesFn>(context, 18);
            setTopology = Fn<SetUintFn>(context, 24);
            setTargets = Fn<SetTargetsFn>(context, 33);
            setRaster = Fn<SetPtrFn>(context, 43);
            setViewports = Fn<SetViewportsFn>(context, 44);
            updateSubresource = Fn<UpdateFn>(context, 48);
            clearDepth = Fn<ClearDepthFn>(context, 53);
            resolve = Fn<ResolveFn>(context, 57);
            clearState = Fn<VoidFn>(context, 110);
        }

        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, int* levels, uint levelCount,
            uint sdk, out IntPtr device, out int level, out IntPtr context);

        delegate int OutPtr(IntPtr self, out IntPtr result);
        delegate int GetParentFn(IntPtr self, ref Guid iid, out IntPtr result);
        delegate int CreateBufferFn(IntPtr self, BufferDesc* desc, SubresourceData* init, out IntPtr result);
        delegate int CreateTextureFn(IntPtr self, TextureDesc* desc, SubresourceData* init, out IntPtr result);
        delegate int CreateViewFn(IntPtr self, IntPtr resource, IntPtr desc, out IntPtr result);
        delegate int CreateLayoutFn(IntPtr self, InputElement* elements, uint count, byte* code, IntPtr size, out IntPtr result);
        delegate int CreateShaderFn(IntPtr self, byte* code, IntPtr size, IntPtr linkage, out IntPtr result);
        delegate int CreateRasterFn(IntPtr self, RasterDesc* desc, out IntPtr result);
        delegate int CreateSwapFn(IntPtr self, IntPtr device, SwapDesc* desc, out IntPtr result);
        delegate int WindowAssociationFn(IntPtr self, IntPtr window, uint flags);
        delegate int GetBufferFn(IntPtr self, uint index, ref Guid iid, out IntPtr result);
        delegate int PresentFn(IntPtr self, uint sync, uint flags);
        delegate int ResizeFn(IntPtr self, uint count, uint width, uint height, uint format, uint flags);
        delegate int MapFn(IntPtr self, IntPtr resource, uint sub, uint type, uint flags, out Mapped mapped);
        delegate void UnmapFn(IntPtr self, IntPtr resource, uint sub);
        delegate void CopyFn(IntPtr self, IntPtr target, IntPtr source);
        delegate void SetBuffersFn(IntPtr self, uint slot, uint count, IntPtr* buffers);
        delegate void SetShaderFn(IntPtr self, IntPtr shader, IntPtr* instances, uint count);
        delegate void DrawFn(IntPtr self, uint count, uint start);
        delegate void SetPtrFn(IntPtr self, IntPtr value);
        delegate void SetVerticesFn(IntPtr self, uint slot, uint count, IntPtr* buffers, uint* strides, uint* offsets);
        delegate void SetUintFn(IntPtr self, uint value);
        delegate void SetTargetsFn(IntPtr self, uint count, IntPtr* views, IntPtr depth);
        delegate void SetViewportsFn(IntPtr self, uint count, Viewport* ports);
        delegate void UpdateFn(IntPtr self, IntPtr resource, uint sub, void* box, void* data, uint row, uint depth);
        delegate void ClearDepthFn(IntPtr self, IntPtr view, uint flags, float depth, byte stencil);
        delegate void ResolveFn(IntPtr self, IntPtr target, uint targetSub, IntPtr source, uint sourceSub, uint format);
        delegate void VoidFn(IntPtr self);

        struct BufferDesc { public uint ByteWidth, Usage, Bind, Cpu, Misc, Stride; }
        struct SubresourceData { public IntPtr Data; public uint Pitch, Slice; }
        struct TextureDesc { public uint Width, Height, Mips, Array, Format, Samples, Quality, Usage, Bind, Cpu, Misc; }
        struct InputElement { public IntPtr Name; public uint Index, Format, Slot, Offset, Class, Step; }
        struct RasterDesc { public uint Fill, Cull, FrontCcw; public int Bias; public float BiasClamp, Slope; public uint DepthClip, Scissor, Multisample, LineAa; }
        struct Viewport { public float X, Y, Width, Height, MinDepth, MaxDepth; }
        struct Mapped { public IntPtr Data; public uint RowPitch, DepthPitch; }
        struct SwapDesc
        {
            public uint Width, Height, RefreshNum, RefreshDen, Format, Scan, Scaling, Samples, Quality, Usage, Buffers;
            public IntPtr Window;
            public uint Windowed, Effect, Flags;
        }
    }

    internal unsafe struct Upload { public IntPtr Buffer; public long Capacity; public Vertex* Data; }

    internal struct Vertex { public float X, Y, Z; public uint Normal; }

    internal struct Float4
    {
        public float X, Y, Z, W;
        public Float4(double x, double y, double z, double w) { X = (float)x; Y = (float)y; Z = (float)z; W = (float)w; }
    }

    /// <summary>Must match the cbuffer in scene.hlsl.</summary>
    internal struct SceneConstants
    {
        public Float4 ClipX, ClipY, ClipZ, ClipW;   // clip-space rows
        public Float4 Right, Up, Back;              // camera axes, w = offset so xyz·p + w is view space
        public Float4 Color, SkyTop, SkyBottom, Lighting;
    }

    internal sealed class Target : IDisposable
    {
        public int Width, Height;
        public IntPtr Color, ColorView, Depth, DepthView;

        public void Dispose()
        {
            Free(ref ColorView); Free(ref DepthView); Free(ref Color); Free(ref Depth);
        }

        static void Free(ref IntPtr p)
        {
            if (p != IntPtr.Zero) Marshal.Release(p);
            p = IntPtr.Zero;
        }
    }
}
