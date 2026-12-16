// Integração com o Explorer além do painel: miniaturas nos ícones e colunas de detalhes.
using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace Bambu3DPreview
{
    // ---------------- miniatura ----------------
    public static class ThumbRender
    {
        public const int ThumbTriangles = 200000;

        public static Color BadgeColor(string ext)
        {
            switch ((ext ?? "").ToLowerInvariant())
            {
                case ".stl": return Color.FromRgb(0x1E, 0x7F, 0xE0);  // azul
                case ".obj": return Color.FromRgb(0xF0, 0x7A, 0x10);  // laranja
                default: return Color.FromRgb(0x00, 0xAE, 0x42);      // 3MF: verde Bambu
            }
        }

        /// <summary>Gera a miniatura (quadrada, fundo transparente). Roda numa thread STA própria.</summary>
        public static BitmapSource Render(string name, byte[] data, int size)
        {
            BitmapSource result = null; Exception error = null;
            var th = new Thread(() =>
            {
                try { result = RenderSta(name, data, size); }
                catch (Exception ex) { error = ex; }
            });
            th.SetApartmentState(ApartmentState.STA);
            th.IsBackground = true;
            th.Start();
            th.Join();
            if (error != null) throw error;
            return result;
        }

        static BitmapSource RenderSta(string name, byte[] data, int size)
        {
            string ext = Path.GetExtension(name ?? "");
            bool slicedOnly = false;
            BitmapSource model = null;
            try
            {
                var sc = ModelLoader.Load(name, data, () => false);
                var plate = sc.Plates[0];
                int tris = 0;
                foreach (var o in plate.Objects) foreach (var p in o.Parts) tris += p.Mesh.TriangleCount;
                slicedOnly = tris == 0 && plate.Gcode != null;
                var g = PreviewView.BuildPlate(plate, ThumbTriangles);
                if (g.Triangles > 0) model = RenderModel(g, size);
                else if (plate.Thumbnail != null) model = Decode(plate.Thumbnail);
            }
            catch { }

            // compõe: modelo + ícone da Bambu Lab na cor do tipo (+ etiqueta "fatiado")
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                if (model != null) dc.DrawImage(model, new Rect(0, 0, size, size));
                var badge = Badge(BadgeColor(ext));
                double bs = model != null ? Math.Round(size * 0.34) : Math.Round(size * 0.7);
                if (badge != null)
                {
                    var r = model != null ? new Rect(size - bs - size * 0.02, size - bs - size * 0.02, bs, bs) : new Rect((size - bs) / 2, (size - bs) / 2, bs, bs);
                    dc.DrawImage(badge, r);
                }
                if (slicedOnly && size >= 48)
                {
                    var ft = new FormattedText("FATIADO", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), Math.Max(7, size * 0.085), Brushes.White, 1.0);
                    double pad = size * 0.025;
                    var box = new Rect(size * 0.02, size * 0.02, ft.Width + pad * 2, ft.Height + pad * 0.6);
                    dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xD8, 0x55, 0x55, 0x55)), null, box, pad, pad);
                    dc.DrawText(ft, new Point(box.X + pad, box.Y + pad * 0.3));
                }
            }
            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        static BitmapSource RenderModel(PlateGeometry g, int size)
        {
            // só a peça (sem a mesa), enquadrada
            var group = new Model3DGroup();
            foreach (var c in g.Model.Children) if (!ReferenceEquals(c, g.Floor)) group.Children.Add(c);
            var b = g.Bounds;
            var cam = new PerspectiveCamera { FieldOfView = 30, UpDirection = new Vector3D(0, 0, 1) };
            var target = new Point3D(b.X + b.SizeX / 2, b.Y + b.SizeY / 2, b.Z + b.SizeZ / 2);
            double r = Math.Max(1, Math.Sqrt(b.SizeX * b.SizeX + b.SizeY * b.SizeY + b.SizeZ * b.SizeZ) / 2);
            double dist = r / Math.Sin(cam.FieldOfView / 2 * Math.PI / 180) * 0.92;
            double az = -55 * Math.PI / 180, el = 28 * Math.PI / 180;
            var dir = new Vector3D(Math.Cos(el) * Math.Cos(az), Math.Cos(el) * Math.Sin(az), Math.Sin(el));
            cam.Position = target + dir * dist;
            cam.LookDirection = -dir * dist;
            cam.NearPlaneDistance = Math.Max(0.01, dist * 0.01);
            cam.FarPlaneDistance = dist * 50;
            var right = Vector3D.CrossProduct(-dir, new Vector3D(0, 0, 1)); right.Normalize();
            var lights = new Model3DGroup();
            lights.Children.Add(new AmbientLight(Color.FromRgb(0x58, 0x58, 0x58)));
            lights.Children.Add(new DirectionalLight(Color.FromRgb(0xB8, 0xB8, 0xB8), -dir - right * 0.35 - new Vector3D(0, 0, 0.3)));
            lights.Children.Add(new DirectionalLight(Color.FromRgb(0x50, 0x50, 0x50), new Vector3D(0.4, 0.6, -1)));

            var vp = new Viewport3D { Camera = cam, Width = size, Height = size };
            vp.Children.Add(new ModelVisual3D { Content = lights });
            vp.Children.Add(new ModelVisual3D { Content = group });
            vp.Measure(new Size(size, size));
            vp.Arrange(new Rect(0, 0, size, size));
            vp.UpdateLayout();
            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(vp);
            rtb.Freeze();
            return rtb;
        }

        static readonly object badgeLock = new object();
        static BitmapSource badgeSource;

        /// <summary>Ícone da Bambu Studio recolorido: o fundo verde vira a cor do tipo, o desenho branco fica.</summary>
        static BitmapSource Badge(Color target)
        {
            lock (badgeLock)
            {
                if (badgeSource == null)
                {
                    string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                    string[] tries = { Path.Combine(dir, "bambu.png"), @"C:\Program Files\Bambu Studio\resources\images\BambuStudio.ico" };
                    foreach (var p in tries)
                    {
                        if (!File.Exists(p)) continue;
                        try
                        {
                            var dec = BitmapDecoder.Create(new Uri(p), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                            BitmapFrame best = null;
                            foreach (var f in dec.Frames) if (best == null || f.PixelWidth > best.PixelWidth) best = f;
                            var conv = new FormatConvertedBitmap(best, PixelFormats.Bgra32, null, 0);
                            conv.Freeze();
                            badgeSource = conv;
                            break;
                        }
                        catch { }
                    }
                    if (badgeSource == null) return null;
                }
            }
            int w = badgeSource.PixelWidth, h = badgeSource.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            badgeSource.CopyPixels(px, stride, 0);
            for (int i = 0; i < px.Length; i += 4)
            {
                byte bb = px[i], gg = px[i + 1], rr = px[i + 2];
                int max = Math.Max(rr, Math.Max(gg, bb)), min = Math.Min(rr, Math.Min(gg, bb));
                if (max - min < 40) continue; // branco/cinza do desenho
                // verde original (0,174,66): mantém a intensidade relativa
                double k = gg / 174.0;
                px[i] = (byte)Math.Min(255, target.B * k);
                px[i + 1] = (byte)Math.Min(255, target.G * k);
                px[i + 2] = (byte)Math.Min(255, target.R * k);
            }
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
            bmp.Freeze();
            return bmp;
        }

        static BitmapSource Decode(byte[] png)
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = new MemoryStream(png); bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        // ---- HBITMAP 32 bits com alfa (premultiplicado) para o Explorer ----
        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);

        public static IntPtr ToHBitmap(BitmapSource src)
        {
            int w = src.PixelWidth, h = src.PixelHeight, stride = w * 4;
            var conv = src.Format == PixelFormats.Pbgra32 ? src : new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
            var px = new byte[stride * h];
            conv.CopyPixels(px, stride, 0);
            var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            IntPtr bits;
            IntPtr hbmp = CreateDIBSection(IntPtr.Zero, ref bi, 0, out bits, IntPtr.Zero, 0);
            if (hbmp == IntPtr.Zero) throw new Win32Exception();
            Marshal.Copy(px, 0, bits, px.Length);
            return hbmp;
        }

        class Win32Exception : Exception { }
    }

    [ComImport, Guid("e357fccd-a995-4576-b01f-234630154e96"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IThumbnailProvider
    {
        void GetThumbnail(uint cx, out IntPtr phbmp, out int pdwAlpha);
    }

    [ComVisible(true)]
    [Guid(ThumbnailProvider.ClsidString)]
    [ClassInterface(ClassInterfaceType.None)]
    [ProgId("Bambu3DPreview.ThumbnailProvider")]
    public class ThumbnailProvider : IThumbnailProvider, IInitializeWithStream
    {
        public const string ClsidString = "3B8E5A2C-6D41-4F7B-A9E2-51C0D7F4B913";
        byte[] data; string name;

        void IInitializeWithStream.Initialize(IStream stream, uint mode)
        {
            try
            {
                System.Runtime.InteropServices.ComTypes.STATSTG st; stream.Stat(out st, 0);
                name = st.pwcsName;
                using (var s = new ComStream(stream)) data = Summary.ReadAll(s);
            }
            finally { Marshal.ReleaseComObject(stream); }
        }

        void IThumbnailProvider.GetThumbnail(uint cx, out IntPtr phbmp, out int alpha)
        {
            int size = (int)Math.Max(16, Math.Min(cx, 1024));
            var bmp = ThumbRender.Render(name, data, size);
            data = null;
            phbmp = ThumbRender.ToHBitmap(bmp);
            alpha = 2; // WTSAT_ARGB
        }
    }

    // ---------------- colunas de detalhes ----------------
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct PROPERTYKEY { public Guid fmtid; public uint pid; public PROPERTYKEY(Guid g, uint p) { fmtid = g; pid = p; } }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, IntPtr pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, IntPtr pv);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("c8e2d566-186e-4d49-bf41-6909ead56acc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStoreCapabilities
    {
        [PreserveSig] int IsPropertyWritable(ref PROPERTYKEY key);
    }

    [ComVisible(true)]
    [Guid(PropertyHandler.ClsidString)]
    [ClassInterface(ClassInterfaceType.None)]
    [ProgId("Bambu3DPreview.PropertyHandler")]
    public class PropertyHandler : IPropertyStore, IPropertyStoreCapabilities, IInitializeWithStream
    {
        public const string ClsidString = "9C4D7E1A-2B58-4E36-8F0D-6A3B1C9E5D27";
        public static readonly Guid Fmt = new Guid("5F2E8C91-3A47-4D6B-B1E8-0C9A7D24F361");
        // 2 tempo (UInt64, 100 ns) · 3 peso (Double, g) · 4 filamento · 5 plates (UInt32) · 6 tamanho · 7 conteúdo
        static readonly uint[] Pids = { 2, 3, 4, 5, 6, 7 };

        FileSummary sum;

        void IInitializeWithStream.Initialize(IStream stream, uint mode)
        {
            try
            {
                System.Runtime.InteropServices.ComTypes.STATSTG st; stream.Stat(out st, 0);
                string name = st.pwcsName;
                var cs = new ComStream(stream);
                sum = Summary.Read(name, () => cs);
            }
            catch { sum = null; }
            finally { Marshal.ReleaseComObject(stream); }
        }

        public int GetCount(out uint count) { count = (uint)Pids.Length; return 0; }

        public int GetAt(uint index, out PROPERTYKEY key)
        {
            key = new PROPERTYKEY(Fmt, index < Pids.Length ? Pids[index] : 0);
            return index < Pids.Length ? 0 : unchecked((int)0x80070057);
        }

        public int GetValue(ref PROPERTYKEY key, IntPtr pv)
        {
            for (int i = 0; i < (IntPtr.Size == 8 ? 24 : 16); i++) Marshal.WriteByte(pv, i, 0); // VT_EMPTY
            if (key.fmtid != Fmt || sum == null) return 0;
            switch (key.pid)
            {
                case 2: if (sum.Seconds > 0) { Marshal.WriteInt16(pv, 21); Marshal.WriteInt64(pv, 8, sum.Seconds * 10000000L); } break; // VT_UI8
                case 3: if (sum.Grams > 0) { Marshal.WriteInt16(pv, 5); Marshal.WriteInt64(pv, 8, BitConverter.DoubleToInt64Bits(Math.Round(sum.Grams, 1))); } break; // VT_R8
                case 4: WriteString(pv, sum.Filaments); break;
                case 5: if (sum.Plates > 0) { Marshal.WriteInt16(pv, 19); Marshal.WriteInt32(pv, 8, sum.Plates); } break; // VT_UI4
                case 6: WriteString(pv, sum.Size); break;
                case 7: WriteString(pv, sum.SlicedOnly ? "Só fatiado" : (sum.HasModel ? "Modelo 3D" : null)); break;
            }
            return 0;
        }

        static void WriteString(IntPtr pv, string s)
        {
            if (string.IsNullOrEmpty(s)) return;
            Marshal.WriteInt16(pv, 31); // VT_LPWSTR
            Marshal.WriteIntPtr(pv, 8, Marshal.StringToCoTaskMemUni(s));
        }

        public int SetValue(ref PROPERTYKEY key, IntPtr pv) { return unchecked((int)0x80030005); } // STG_E_ACCESSDENIED
        public int Commit() { return 0; }
        public int IsPropertyWritable(ref PROPERTYKEY key) { return 1; } // S_FALSE

        // ---- registro do esquema de propriedades (chamado pelo instalador, elevado) ----
        [DllImport("propsys.dll", CharSet = CharSet.Unicode)] static extern int PSRegisterPropertySchema(string path);
        [DllImport("propsys.dll", CharSet = CharSet.Unicode)] static extern int PSUnregisterPropertySchema(string path);
        public static int RegisterSchema(string path) { return PSRegisterPropertySchema(path); }
        public static int UnregisterSchema(string path) { return PSUnregisterPropertySchema(path); }
    }

    /// <summary>IStream do COM como Stream do .NET (leitura com Seek).</summary>
    class ComStream : Stream
    {
        readonly IStream s;
        long length = -1;
        public ComStream(IStream s) { this.s = s; }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return true; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { if (length < 0) { System.Runtime.InteropServices.ComTypes.STATSTG st; s.Stat(out st, 1); length = st.cbSize; } return length; } }
        public override long Position { get { return Seek(0, SeekOrigin.Current); } set { Seek(value, SeekOrigin.Begin); } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0) return 0;
            byte[] tmp = offset == 0 ? buffer : new byte[count];
            IntPtr p = Marshal.AllocCoTaskMem(4);
            try
            {
                s.Read(tmp, count, p);
                int n = Marshal.ReadInt32(p);
                if (offset != 0) Array.Copy(tmp, 0, buffer, offset, n);
                return n;
            }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        public override long Seek(long offset, SeekOrigin origin)
        {
            IntPtr p = Marshal.AllocCoTaskMem(8);
            try { s.Seek(offset, (int)origin, p); return Marshal.ReadInt64(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    }
}
