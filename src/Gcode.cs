// Leitura de G-code (Bambu Studio, OrcaSlicer, PrusaSlicer): caminho de extrusão, miniatura embutida e resumo.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Bambu3DPreview
{
    public struct Segment
    {
        public float X0, Y0, X1, Y1, Z, H, W;
        public int Layer;
        public byte Tool;
    }

    public class Toolpath
    {
        public List<Segment> Segments = new List<Segment>();
        public int Layers;
        public List<Color> ToolColors = new List<Color>();
    }

    public static class Gcode
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // Bambu/Orca ("; FEATURE:") e PrusaSlicer (";TYPE:"): o que fica escondido dentro da peça
        static readonly HashSet<string> HiddenFeatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Inner wall", "Sparse infill", "Internal solid infill", "Internal Bridge",
            "Perimeter", "Internal infill", "Solid infill"
        };

        /// <summary>Lê o caminho de extrusão. Ignora deslocamentos, retrações e a linha de purga antes da 1ª camada.</summary>
        public static Toolpath Parse(Stream s, Func<bool> cancelled)
        {
            var tp = new Toolpath();
            bool absXY = true, absE = false, started = false, hidden = false;
            double x = 0, y = 0, z = 0, e = 0;
            float layerH = 0.2f, width = 0.42f;
            int layer = -1;
            byte tool = 0;
            double lastLayerZ = 0;
            int count = 0;

            // segmento em construção (junta trechos quase colineares)
            bool open = false;
            Segment cur = new Segment();
            double cdx = 0, cdy = 0;

            using (var r = new StreamReader(s, Encoding.UTF8, false, 1 << 16))
            {
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    if ((++count & 0x3FFFF) == 0 && cancelled != null && cancelled()) throw new OperationCanceledException();
                    if (line.Length == 0) continue;
                    char c0 = line[0];
                    if (c0 == ';')
                    {
                        if (line.StartsWith("; CHANGE_LAYER") || line.StartsWith(";LAYER_CHANGE"))
                        {
                            started = true; layer++;
                            if (open) { tp.Segments.Add(cur); open = false; }
                        }
                        else if (line.StartsWith("; LAYER_HEIGHT:") || line.StartsWith(";HEIGHT:")) layerH = ParseAfter(line, ':', layerH);
                        else if (line.StartsWith("; LINE_WIDTH:") || line.StartsWith(";WIDTH:")) width = ParseAfter(line, ':', width);
                        else if (line.StartsWith("; FEATURE:") || line.StartsWith(";TYPE:"))
                        {
                            // partes internas não aparecem por fora: pular deixa a prévia leve e fiel
                            string f = line.Substring(line.IndexOf(':') + 1).Trim();
                            hidden = HiddenFeatures.Contains(f);
                            if (open) { tp.Segments.Add(cur); open = false; }
                        }
                        else if (line.StartsWith("; filament_colour =")) ReadColors(line, tp.ToolColors);
                        else if (line.StartsWith("; EXECUTABLE_BLOCK_END") || line.StartsWith("; MACHINE_END_GCODE_START")) { started = false; }
                        continue;
                    }
                    if (c0 == 'T' && line.Length > 1 && char.IsDigit(line[1]))
                    {
                        int t; if (int.TryParse(CodeWord(line, 1), out t) && t < 255) tool = (byte)t;
                        if (open) { tp.Segments.Add(cur); open = false; }
                        continue;
                    }
                    if (c0 == 'M')
                    {
                        if (line.StartsWith("M620 S"))
                        {
                            // Bambu: "M620 S2A" troca para o filamento 2 (S255 = descarregar)
                            int t; if (int.TryParse(CodeWord(line, 6), out t) && t < 255) tool = (byte)t;
                            if (open) { tp.Segments.Add(cur); open = false; }
                        }
                        else if (line.StartsWith("M82")) absE = true;
                        else if (line.StartsWith("M83")) absE = false;
                        continue;
                    }
                    if (c0 != 'G') continue;
                    int g;
                    if (!int.TryParse(CodeWord(line, 1), NumberStyles.Integer, Inv, out g)) continue;
                    if (g == 90) { absXY = true; continue; }
                    if (g == 91) { absXY = false; continue; }
                    if (g == 92) { double ne; if (TryParam(line, 'E', out ne)) e = ne; continue; }
                    if (g > 3) continue;

                    double px, py, pz, pe, pi = 0, pj = 0;
                    bool hx = TryParam(line, 'X', out px), hy = TryParam(line, 'Y', out py), hz = TryParam(line, 'Z', out pz), he = TryParam(line, 'E', out pe);
                    double nx = hx ? (absXY ? px : x + px) : x;
                    double ny = hy ? (absXY ? py : y + py) : y;
                    double nz = hz ? (absXY ? pz : z + pz) : z;
                    double de = 0;
                    if (he) { de = absE ? pe - e : pe; e = absE ? pe : e + pe; }

                    bool extruding = started && !hidden && de > 1e-6 && (hx || hy);
                    if (extruding)
                    {
                        if (nz != lastLayerZ && nz > 0) lastLayerZ = nz;
                        float h = layerH > 0 ? layerH : 0.2f;
                        if (g == 2 || g == 3)
                        {
                            TryParam(line, 'I', out pi); TryParam(line, 'J', out pj);
                            AddArc(tp, ref open, ref cur, ref cdx, ref cdy, x, y, nx, ny, pi, pj, g == 2, (float)nz, h, width, Math.Max(layer, 0), tool);
                        }
                        else AddLine(tp, ref open, ref cur, ref cdx, ref cdy, x, y, nx, ny, (float)nz, h, width, Math.Max(layer, 0), tool);
                    }
                    else if (open && (hx || hy || hz)) { tp.Segments.Add(cur); open = false; }
                    x = nx; y = ny; z = nz;
                }
            }
            if (open) tp.Segments.Add(cur);
            tp.Layers = layer + 1;
            return tp;
        }

        static void AddArc(Toolpath tp, ref bool open, ref Segment cur, ref double cdx, ref double cdy,
            double x0, double y0, double x1, double y1, double i, double j, bool cw, float z, float h, float w, int layer, byte tool)
        {
            double cx = x0 + i, cy = y0 + j;
            double a0 = Math.Atan2(y0 - cy, x0 - cx), a1 = Math.Atan2(y1 - cy, x1 - cx);
            double rad = Math.Sqrt(i * i + j * j);
            double sweep = a1 - a0;
            if (cw) { if (sweep >= 0) sweep -= 2 * Math.PI; }
            else { if (sweep <= 0) sweep += 2 * Math.PI; }
            int n = Math.Max(1, Math.Min(64, (int)Math.Ceiling(Math.Abs(sweep) * rad / 1.0)));
            double px = x0, py = y0;
            for (int k = 1; k <= n; k++)
            {
                double a = a0 + sweep * k / n;
                double qx = k == n ? x1 : cx + rad * Math.Cos(a), qy = k == n ? y1 : cy + rad * Math.Sin(a);
                AddLine(tp, ref open, ref cur, ref cdx, ref cdy, px, py, qx, qy, z, h, w, layer, tool);
                px = qx; py = qy;
            }
        }

        static void AddLine(Toolpath tp, ref bool open, ref Segment cur, ref double cdx, ref double cdy,
            double x0, double y0, double x1, double y1, float z, float h, float w, int layer, byte tool)
        {
            double dx = x1 - x0, dy = y1 - y0;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-4) return;
            dx /= len; dy /= len;
            if (open && cur.Z == z && cur.Tool == tool && cur.W == w &&
                Math.Abs(cur.X1 - x0) < 1e-3 && Math.Abs(cur.Y1 - y0) < 1e-3 && dx * cdx + dy * cdy > 0.9986) // ~3°
            {
                cur.X1 = (float)x1; cur.Y1 = (float)y1;
                return;
            }
            if (open) tp.Segments.Add(cur);
            cur = new Segment { X0 = (float)x0, Y0 = (float)y0, X1 = (float)x1, Y1 = (float)y1, Z = z, H = h, W = w, Layer = layer, Tool = tool };
            cdx = dx; cdy = dy; open = true;
        }

        static string CodeWord(string line, int start)
        {
            int i = start;
            while (i < line.Length && (char.IsDigit(line[i]) || line[i] == '.')) i++;
            return line.Substring(start, i - start);
        }

        static bool TryParam(string line, char p, out double v)
        {
            v = 0;
            int semi = line.IndexOf(';');
            int end = semi >= 0 ? semi : line.Length;
            for (int i = 1; i < end; i++)
            {
                if (line[i] == p && line[i - 1] == ' ')
                {
                    int j = i + 1;
                    while (j < end && line[j] != ' ') j++;
                    return double.TryParse(line.Substring(i + 1, j - i - 1), NumberStyles.Float, Inv, out v);
                }
            }
            return false;
        }

        static float ParseAfter(string line, char sep, float def)
        {
            int i = line.IndexOf(sep);
            if (i < 0) return def;
            float v;
            return float.TryParse(line.Substring(i + 1).Trim(), NumberStyles.Float, Inv, out v) && v > 0 ? v : def;
        }

        static void ReadColors(string line, List<Color> list)
        {
            if (list.Count > 0) return;
            foreach (Match h in Regex.Matches(line, "#([0-9A-Fa-f]{6})"))
            {
                int rgb = int.Parse(h.Groups[1].Value, NumberStyles.HexNumber);
                list.Add(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            }
        }

        /// <summary>Maior miniatura PNG/JPG embutida no cabeçalho do G-code.</summary>
        public static byte[] ReadThumbnail(Stream s)
        {
            byte[] best = null; int bestSize = 0;
            using (var r = new StreamReader(s, Encoding.UTF8, false, 1 << 16))
            {
                string line; StringBuilder b64 = null; int size = 0; int lines = 0;
                while ((line = r.ReadLine()) != null && lines++ < 200000)
                {
                    if (b64 == null)
                    {
                        var m = Regex.Match(line, @"^;\s*thumbnail(?:_PNG|_JPG)? begin (\d+)x(\d+)");
                        if (m.Success) { b64 = new StringBuilder(); size = int.Parse(m.Groups[1].Value) * int.Parse(m.Groups[2].Value); }
                        else if (line.StartsWith("; CHANGE_LAYER") || line.StartsWith(";LAYER_CHANGE")) break;
                    }
                    else if (Regex.IsMatch(line, @"^;\s*thumbnail(?:_PNG|_JPG)? end"))
                    {
                        if (size > bestSize)
                        {
                            try { best = Convert.FromBase64String(b64.ToString()); bestSize = size; } catch { }
                        }
                        b64 = null;
                    }
                    else b64.Append(line.TrimStart(';', ' ').Trim());
                }
            }
            return best;
        }

        /// <summary>Resumo do cabeçalho: tempo estimado e peso.</summary>
        public static string ReadSummary(Stream s)
        {
            string time = null, weight = null;
            using (var r = new StreamReader(s, Encoding.UTF8, false, 1 << 16))
            {
                string line; int n = 0;
                while ((line = r.ReadLine()) != null && n++ < 400)
                {
                    var m = Regex.Match(line, @"total estimated time:\s*([^;]+)");
                    if (m.Success) time = m.Groups[1].Value.Trim();
                    m = Regex.Match(line, @"^; estimated printing time \(normal mode\) = (.+)$");
                    if (m.Success) time = m.Groups[1].Value.Trim();
                    m = Regex.Match(line, @"total filament weight \[g\]\s*:\s*([0-9.,]+)");
                    if (m.Success) weight = m.Groups[1].Value.Split(',')[0];
                    m = Regex.Match(line, @"^; total filament used \[g\] = ([0-9.]+)");
                    if (m.Success) weight = m.Groups[1].Value;
                }
            }
            var parts = new List<string>();
            if (time != null) parts.Add(time);
            if (weight != null) { double w; if (double.TryParse(weight, NumberStyles.Float, Inv, out w)) parts.Add(w.ToString("0.#", CultureInfo.GetCultureInfo("pt-BR")) + " g"); }
            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }

        // ---------------- geometria ----------------
        /// <summary>Monta caixas (topo + laterais) para cada segmento; agrupa camadas se passar do limite.</summary>
        public static PlateGeometry Build(Toolpath tp, int maxTriangles, Rect3D bed, Color fallback)
        {
            var result = new PlateGeometry { Model = new Model3DGroup(), Bounds = Rect3D.Empty };
            int segs = tp.Segments.Count;
            int stride = Math.Max(1, (int)Math.Ceiling(segs * 6.0 / maxTriangles));
            result.Decimated = stride > 1;

            var byTool = new Dictionary<int, Point3DCollection>();
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            foreach (var sg in tp.Segments)
            {
                // com stride>1, mantém só a camada de cima de cada grupo e a engrossa
                if (stride > 1 && (sg.Layer % stride) != stride - 1 && sg.Layer != tp.Layers - 1) continue;
                float h = stride > 1 ? sg.H * stride : sg.H;
                Point3DCollection pts;
                if (!byTool.TryGetValue(sg.Tool, out pts)) { pts = new Point3DCollection(); byTool[sg.Tool] = pts; }
                double dx = sg.X1 - sg.X0, dy = sg.Y1 - sg.Y0, len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-6) continue;
                double nx = -dy / len * sg.W / 2, ny = dx / len * sg.W / 2;
                double zt = sg.Z, zb = Math.Max(0, sg.Z - h);
                var a1 = new Point3D(sg.X0 + nx, sg.Y0 + ny, zt); var a2 = new Point3D(sg.X0 - nx, sg.Y0 - ny, zt);
                var b1 = new Point3D(sg.X1 + nx, sg.Y1 + ny, zt); var b2 = new Point3D(sg.X1 - nx, sg.Y1 - ny, zt);
                var a1b = new Point3D(a1.X, a1.Y, zb); var a2b = new Point3D(a2.X, a2.Y, zb);
                var b1b = new Point3D(b1.X, b1.Y, zb); var b2b = new Point3D(b2.X, b2.Y, zb);
                // topo
                pts.Add(a2); pts.Add(b2); pts.Add(b1); pts.Add(a2); pts.Add(b1); pts.Add(a1);
                // lado esquerdo (+n) e direito (-n)
                pts.Add(a1); pts.Add(b1); pts.Add(b1b); pts.Add(a1); pts.Add(b1b); pts.Add(a1b);
                pts.Add(a2); pts.Add(a2b); pts.Add(b2b); pts.Add(a2); pts.Add(b2b); pts.Add(b2);
                minX = Math.Min(minX, Math.Min(sg.X0, sg.X1) - sg.W); maxX = Math.Max(maxX, Math.Max(sg.X0, sg.X1) + sg.W);
                minY = Math.Min(minY, Math.Min(sg.Y0, sg.Y1) - sg.W); maxY = Math.Max(maxY, Math.Max(sg.Y0, sg.Y1) + sg.W);
                minZ = Math.Min(minZ, zb); maxZ = Math.Max(maxZ, zt);
            }

            foreach (var kv in byTool)
            {
                if (kv.Value.Count == 0) continue;
                Color color = kv.Key < tp.ToolColors.Count ? tp.ToolColors[kv.Key] : (tp.ToolColors.Count > 0 ? tp.ToolColors[0] : fallback);
                result.Triangles += kv.Value.Count / 3;
                kv.Value.Freeze();
                var mesh = new MeshGeometry3D { Positions = kv.Value };
                mesh.Freeze();
                result.Model.Children.Add(PreviewView.MakeModel(mesh, color));
            }
            if (result.Triangles > 0)
            {
                result.Bounds = new Rect3D(minX, minY, minZ, maxX - minX, maxY - minY, maxZ - minZ);
                var plate = new PlateData { Bed = bed };
                result.Model.Children.Add(PreviewView.MakeFloor(plate, result.Bounds));
            }
            result.Model.Freeze();
            return result;
        }
    }
}
