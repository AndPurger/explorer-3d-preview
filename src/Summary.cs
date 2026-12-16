// Resumo rápido de um arquivo 3D para as colunas do Explorer: lê só o necessário (sem montar o modelo).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Media3D;
using System.Xml;

namespace Bambu3DPreview
{
    public class FileSummary
    {
        public int Plates;            // 0 = desconhecido
        public bool SlicedOnly;       // 3MF sem modelo, só com o fatiamento
        public bool HasModel;
        public long Seconds;          // tempo estimado de impressão (soma das plates fatiadas)
        public double Grams;
        public string Filaments;      // "PLA/PETG"
        public string Size;           // "84,9 × 84,9 × 6,8 mm"
    }

    public static class Summary
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");
        const long FullLoadLimit = 40L << 20; // acima disso não monta a malha só para medir

        /// <summary>Lê o resumo. <paramref name="open"/> abre o arquivo (precisa permitir Seek).</summary>
        public static FileSummary Read(string name, Func<Stream> open)
        {
            var s = new FileSummary();
            string ext = (Path.GetExtension(name ?? "") ?? "").ToLowerInvariant();
            using (var st = open())
            {
                var head = new byte[4];
                int n = st.Read(head, 0, 4);
                st.Seek(0, SeekOrigin.Begin);
                if (n >= 2 && head[0] == 'P' && head[1] == 'K') Read3mf(st, s);
                else
                {
                    s.HasModel = true; s.Plates = 1;
                    if (st.Length <= FullLoadLimit * 3)
                    {
                        var data = ReadAll(st);
                        var sc = ModelLoader.Load(name, data, () => false);
                        s.Size = FormatSize(Bounds(sc.Plates[0]));
                    }
                }
            }
            return s;
        }

        static void Read3mf(Stream st, FileSummary s)
        {
            using (var zip = new ZipArchive(st, ZipArchiveMode.Read, true))
            {
                var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in zip.Entries) entries[e.FullName.TrimStart('/')] = e;

                // tem modelo? (malhas em 3D/Objects ou triângulos no modelo principal)
                bool model = false;
                foreach (var kv in entries)
                {
                    if (!kv.Key.StartsWith("3D/", StringComparison.OrdinalIgnoreCase) || !kv.Key.EndsWith(".model", StringComparison.OrdinalIgnoreCase)) continue;
                    if (kv.Key.StartsWith("3D/Objects/", StringComparison.OrdinalIgnoreCase) && kv.Value.Length > 0) { model = true; break; }
                    if (ContainsText(kv.Value, "<triangle ")) { model = true; break; }
                }
                bool sliced = false;
                foreach (var k in entries.Keys) if (k.StartsWith("Metadata/plate_", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".gcode", StringComparison.OrdinalIgnoreCase)) { sliced = true; break; }
                s.HasModel = model;
                s.SlicedOnly = !model && sliced;

                // número de plates
                ZipArchiveEntry ms;
                if (entries.TryGetValue("Metadata/model_settings.config", out ms))
                    s.Plates = Regex.Matches(ReadText(ms), "<plate>").Count;
                if (s.Plates == 0) { int pngs = 0; foreach (var k in entries.Keys) if (Regex.IsMatch(k, @"^Metadata/plate_\d+\.png$", RegexOptions.IgnoreCase)) pngs++; s.Plates = Math.Max(1, pngs); }

                // tempo, peso e filamento do fatiamento
                ZipArchiveEntry si;
                if (entries.TryGetValue("Metadata/slice_info.config", out si))
                {
                    try
                    {
                        var doc = new XmlDocument(); doc.LoadXml(ReadText(si));
                        var types = new List<string>();
                        foreach (XmlElement pl in doc.SelectNodes("/config/plate"))
                        {
                            foreach (XmlElement md in pl.SelectNodes("metadata"))
                            {
                                string k = md.GetAttribute("key"), v = md.GetAttribute("value");
                                long secs; double w;
                                if (k == "prediction" && long.TryParse(v, out secs)) s.Seconds += secs;
                                else if (k == "weight" && double.TryParse(v, NumberStyles.Float, Inv, out w)) s.Grams += w;
                            }
                            foreach (XmlElement f in pl.SelectNodes("filament"))
                            {
                                string ty = f.GetAttribute("type");
                                if (!string.IsNullOrEmpty(ty) && !types.Contains(ty)) types.Add(ty);
                            }
                        }
                        if (types.Count > 0) s.Filaments = string.Join("/", types);
                    }
                    catch { }
                }

                // tamanho: do fatiamento (rápido) ou da malha (arquivos menores)
                Rect3D b = Rect3D.Empty;
                ZipArchiveEntry pj;
                if (!model && entries.TryGetValue("Metadata/plate_1.json", out pj))
                {
                    var m = Regex.Match(ReadText(pj), "\"bbox_all\"\\s*:\\s*\\[([^\\]]+)\\]");
                    if (m.Success)
                    {
                        var p = m.Groups[1].Value.Split(',');
                        double x0, y0, x1, y1;
                        if (p.Length == 4 && double.TryParse(p[0], NumberStyles.Float, Inv, out x0) && double.TryParse(p[1], NumberStyles.Float, Inv, out y0)
                            && double.TryParse(p[2], NumberStyles.Float, Inv, out x1) && double.TryParse(p[3], NumberStyles.Float, Inv, out y1))
                        {
                            double z = 0;
                            ZipArchiveEntry g;
                            if (entries.TryGetValue("Metadata/plate_1.gcode", out g))
                            {
                                var mz = Regex.Match(ReadHead(g, 16384), @"max_z_height:\s*([0-9.]+)");
                                if (mz.Success) double.TryParse(mz.Groups[1].Value, NumberStyles.Float, Inv, out z);
                            }
                            b = new Rect3D(x0, y0, 0, x1 - x0, y1 - y0, z);
                        }
                    }
                }
                if (b.IsEmpty && model && st.Length <= FullLoadLimit)
                {
                    st.Seek(0, SeekOrigin.Begin);
                    var sc = ModelLoader.Load("x.3mf", ReadAll(st), () => false);
                    if (sc.Plates.Count > 0) b = Bounds(sc.Plates[0]);
                }
                s.Size = FormatSize(b);
            }
        }

        public static Rect3D Bounds(PlateData plate)
        {
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            foreach (var o in plate.Objects)
                foreach (var p in o.Parts)
                {
                    var v = p.Mesh.V;
                    for (int i = 0; i + 2 < v.Count; i += 3)
                    {
                        var q = p.Matrix.Transform(new Point3D(v[i], v[i + 1], v[i + 2]));
                        if (q.X < minX) minX = q.X; if (q.X > maxX) maxX = q.X;
                        if (q.Y < minY) minY = q.Y; if (q.Y > maxY) maxY = q.Y;
                        if (q.Z < minZ) minZ = q.Z; if (q.Z > maxZ) maxZ = q.Z;
                    }
                }
            return minX > maxX ? Rect3D.Empty : new Rect3D(minX, minY, minZ, maxX - minX, maxY - minY, maxZ - minZ);
        }

        static string FormatSize(Rect3D b)
        {
            if (b.IsEmpty) return null;
            if (b.SizeZ <= 0) return string.Format(Br, "{0:0.#} × {1:0.#} mm", b.SizeX, b.SizeY);
            return string.Format(Br, "{0:0.#} × {1:0.#} × {2:0.#} mm", b.SizeX, b.SizeY, b.SizeZ);
        }

        static string ReadText(ZipArchiveEntry e)
        {
            using (var r = new StreamReader(e.Open(), Encoding.UTF8)) return r.ReadToEnd();
        }

        static string ReadHead(ZipArchiveEntry e, int max)
        {
            using (var s = e.Open())
            {
                var buf = new byte[max]; int n = 0, k;
                while (n < max && (k = s.Read(buf, n, max - n)) > 0) n += k;
                return Encoding.UTF8.GetString(buf, 0, n);
            }
        }

        static bool ContainsText(ZipArchiveEntry e, string text)
        {
            using (var r = new StreamReader(e.Open(), Encoding.UTF8))
            {
                var buf = new char[1 << 20]; string tail = ""; int n;
                while ((n = r.Read(buf, 0, buf.Length)) > 0)
                {
                    var s = tail + new string(buf, 0, n);
                    if (s.IndexOf(text, StringComparison.Ordinal) >= 0) return true;
                    tail = s.Substring(Math.Max(0, s.Length - text.Length));
                }
            }
            return false;
        }

        public static byte[] ReadAll(Stream s)
        {
            s.Seek(0, SeekOrigin.Begin);
            using (var ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
        }

        public static string FormatTime(long secs)
        {
            var t = TimeSpan.FromSeconds(secs);
            return t.TotalHours >= 1 ? string.Format("{0}h {1:00}m", (int)t.TotalHours, t.Minutes) : string.Format("{0}m {1:00}s", t.Minutes, t.Seconds);
        }
    }
}
