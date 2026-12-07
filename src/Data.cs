using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LiteOnStudio
{
    public enum ScanKind { Errors, FeTe, ReadSpeed }

    public class Scan
    {
        public ScanKind Kind;
        public bool Cd;
        public string Label = "", Model = "", Firmware = "", Media = "", Mid = "", When = "", Speed = "";
        public bool Complete;
        public uint Total;
        public List<Sample> Data = new List<Sample>();

        public string NameA { get { return Kind == ScanKind.Errors ? (Cd ? "BLER" : "PIE") : Kind == ScanKind.FeTe ? "FE" : "Speed (x)"; } }
        public string NameB { get { return Kind == ScanKind.Errors ? (Cd ? "E22" : "PIF") : Kind == ScanKind.FeTe ? "TE" : "Bad blocks"; } }

        public static void Stats(List<Sample> d, bool a, out double max, out double avg, out double sum)
        {
            max = 0; sum = 0;
            foreach (Sample s in d) { double v = a ? s.A : s.B; if (v > max) max = v; sum += v; }
            avg = d.Count == 0 ? 0 : sum / d.Count;
        }

        public string Summary()
        {
            if (Data.Count == 0) return "No samples";
            double am, aa, at, bm, ba, bt;
            Stats(Data, true, out am, out aa, out at);
            Stats(Data, false, out bm, out ba, out bt);
            CultureInfo c = CultureInfo.InvariantCulture;
            string r;
            if (Kind == ScanKind.ReadSpeed)
                r = string.Format(c, "Speed average {0:0.00}x, peak {1:0.00}x, bad blocks {2}", aa, am, Data[Data.Count - 1].B);
            else
                r = string.Format(c, "{0} max {1}, average {2:0.00}, total {3}   |   {4} max {5}, average {6:0.00}, total {7}", NameA, am, aa, at, NameB, bm, ba, bt);
            if (Kind == ScanKind.Errors && !Cd) r += am > 280 ? "   |   PIE peak is ABOVE 280" : "   |   PIE peak is within 280";
            return r + (Complete ? "" : "   (partial scan)");
        }

        static string Clean(string s) { return (s ?? "").Replace("\r", " ").Replace("\n", " "); }

        public void Save(string path)
        {
            StringBuilder s = new StringBuilder();
            s.AppendLine("#kind=" + Kind);
            s.AppendLine("#cd=" + Cd);
            s.AppendLine("#complete=" + Complete);
            s.AppendLine("#total=" + Total);
            s.AppendLine("#label=" + Clean(Label));
            s.AppendLine("#model=" + Clean(Model));
            s.AppendLine("#firmware=" + Clean(Firmware));
            s.AppendLine("#media=" + Clean(Media));
            s.AppendLine("#mid=" + Clean(Mid));
            s.AppendLine("#when=" + Clean(When));
            s.AppendLine("#speed=" + Clean(Speed));
            s.AppendLine("lba,a,b");
            foreach (Sample p in Data) s.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2}", p.Lba, p.A, p.B));
            File.WriteAllText(path, s.ToString());
        }

        public static Scan Load(string path)
        {
            Scan r = new Scan();
            foreach (string line in File.ReadAllLines(path))
            {
                if (line.StartsWith("#"))
                {
                    int i = line.IndexOf('=');
                    if (i < 0) continue;
                    string k = line.Substring(1, i - 1), v = line.Substring(i + 1);
                    if (k == "kind") r.Kind = (ScanKind)Enum.Parse(typeof(ScanKind), v);
                    else if (k == "cd") r.Cd = bool.Parse(v);
                    else if (k == "complete") r.Complete = bool.Parse(v);
                    else if (k == "total") r.Total = uint.Parse(v);
                    else if (k == "label") r.Label = v;
                    else if (k == "model") r.Model = v;
                    else if (k == "firmware") r.Firmware = v;
                    else if (k == "media") r.Media = v;
                    else if (k == "mid") r.Mid = v;
                    else if (k == "when") r.When = v;
                    else if (k == "speed") r.Speed = v;
                }
                else if (line.Length > 0 && char.IsDigit(line[0]))
                {
                    string[] f = line.Split(',');
                    r.Data.Add(new Sample(uint.Parse(f[0]), double.Parse(f[1], CultureInfo.InvariantCulture), double.Parse(f[2], CultureInfo.InvariantCulture)));
                }
            }
            if (r.Data.Count == 0) throw new InvalidDataException("No scan data in this file");
            return r;
        }
    }

    public class FoundString
    {
        public int Offset; public string Value;
    }

    public class Firmware
    {
        public string Path;
        public byte[] Original, Data;
        public readonly List<string> Changes = new List<string>();
        public const int MaxSize = 32 * 1024 * 1024;

        public static Firmware Load(string path)
        {
            FileInfo i = new FileInfo(path);
            if (i.Length == 0) throw new InvalidDataException("File is empty");
            if (i.Length > MaxSize) throw new InvalidDataException("File is larger than 32 MB, not a drive firmware");
            Firmware f = new Firmware();
            f.Path = path; f.Original = File.ReadAllBytes(path); f.Data = (byte[])f.Original.Clone();
            return f;
        }

        public static string Sha256(byte[] b)
        {
            using (SHA256 h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(b)).Replace("-", "");
        }
        public static int Sum16(byte[] b) { int s = 0; foreach (byte x in b) s = (s + x) & 0xFFFF; return s; }
        public static uint Crc32(byte[] b)
        {
            uint[] t = new uint[256];
            for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; t[i] = c; }
            uint r = 0xFFFFFFFF;
            foreach (byte x in b) r = t[(r ^ x) & 255] ^ (r >> 8);
            return r ^ 0xFFFFFFFF;
        }

        public List<FoundString> Strings(int min, string filter, int limit)
        {
            List<FoundString> r = new List<FoundString>();
            int start = -1;
            for (int i = 0; i <= Data.Length && r.Count < limit; i++)
            {
                bool p = i < Data.Length && Data[i] >= 32 && Data[i] < 127;
                if (p && start < 0) start = i;
                if (!p && start >= 0)
                {
                    if (i - start >= min)
                    {
                        string v = Encoding.ASCII.GetString(Data, start, i - start);
                        if (string.IsNullOrEmpty(filter) || v.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                        { FoundString f = new FoundString(); f.Offset = start; f.Value = v; r.Add(f); }
                    }
                    start = -1;
                }
            }
            return r;
        }

        public string Report()
        {
            StringBuilder s = new StringBuilder();
            s.AppendLine("File".PadRight(18) + System.IO.Path.GetFileName(Path));
            s.AppendLine("Size".PadRight(18) + Data.Length + " bytes");
            s.AppendLine("SHA256".PadRight(18) + Sha256(Data));
            s.AppendLine("CRC32".PadRight(18) + Crc32(Data).ToString("X8"));
            s.AppendLine("Byte sum 16".PadRight(18) + Sum16(Data).ToString("X4"));
            bool exe = Data.Length > 2 && Data[0] == 'M' && Data[1] == 'Z';
            s.AppendLine("Type".PadRight(18) + (exe ? "Windows program (flasher). Firmware inside may be packed." : "Raw binary"));
            string all = Encoding.GetEncoding(28591).GetString(Data);
            Hits(s, "Model strings", all, @"(?:LH|DH|SH|iHA[PS])[ \-]?\d{2}[A-Z]\d[A-Z]?");
            Hits(s, "Version strings", all, @"\b[KGE]L0[0-9A-Z]\b");
            Hits(s, "Dates", all, @"\b20\d\d[/\.]\d\d[/\.]\d\d\b");
            Hits(s, "Media makers", all, @"(?:MCC |MKM |TYG0|YUDEN|RITEK|CMC MAG|RICOHJPN|PRODISC|MXL RG|SONY|TTH0|MBIPG|INFOME|DAXON|OPTODISC)[A-Z0-9 ]{0,5}");
            return s.ToString();
        }

        static void Hits(StringBuilder s, string label, string all, string rx)
        {
            Dictionary<string, int> seen = new Dictionary<string, int>();
            foreach (Match m in Regex.Matches(all, rx)) { if (!seen.ContainsKey(m.Value)) seen[m.Value] = m.Index; if (seen.Count >= 40) break; }
            s.AppendLine();
            s.AppendLine(label + ":");
            if (seen.Count == 0) s.AppendLine("  none found");
            foreach (KeyValuePair<string, int> k in seen) s.AppendLine("  0x" + k.Value.ToString("X6") + "  " + k.Key);
        }

        public string Hex(int offset, int rows)
        {
            StringBuilder s = new StringBuilder();
            offset = Math.Max(0, Math.Min(offset, Data.Length - 1)) & ~15;
            for (int r = 0; r < rows && offset + r * 16 < Data.Length; r++) s.AppendLine(HexLine(Data, offset + r * 16, offset + r * 16));
            return s.ToString();
        }
        public static string HexLine(byte[] d, int o, int shown)
        {
            StringBuilder h = new StringBuilder(), a = new StringBuilder();
            for (int i = 0; i < 16; i++)
            {
                if (o + i < d.Length) { byte b = d[o + i]; h.Append(b.ToString("X2")).Append(' '); a.Append(b >= 32 && b < 127 ? (char)b : '.'); }
                else h.Append("   ");
            }
            return shown.ToString("X6") + "  " + h + " " + a;
        }

        public static byte[] ParseHex(string t)
        {
            string c = Regex.Replace(t ?? "", @"[\s,]", "");
            if (c.Length == 0 || c.Length % 2 != 0 || !Regex.IsMatch(c, "^[0-9a-fA-F]+$")) throw new FormatException("Enter hex bytes in pairs, for example 4B 4C 30 50");
            byte[] r = new byte[c.Length / 2];
            for (int i = 0; i < r.Length; i++) r[i] = Convert.ToByte(c.Substring(i * 2, 2), 16);
            return r;
        }

        public int Find(byte[] needle, int from)
        {
            for (int i = Math.Max(0, from); i + needle.Length <= Data.Length; i++)
            {
                int j = 0;
                while (j < needle.Length && Data[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }

        public void Patch(int offset, byte[] bytes)
        {
            if (offset < 0 || (long)offset + bytes.Length > Data.Length) throw new ArgumentException("Change would fall outside the file");
            string old = BitConverter.ToString(Data, offset, bytes.Length).Replace("-", " ");
            Array.Copy(bytes, 0, Data, offset, bytes.Length);
            Changes.Add("0x" + offset.ToString("X6") + ": " + old + "  =>  " + BitConverter.ToString(bytes).Replace("-", " "));
        }

        public void Revert() { Data = (byte[])Original.Clone(); Changes.Clear(); }

        public void SaveAs(string path)
        {
            if (string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(Path), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Save under a new name. The original is never overwritten.");
            File.WriteAllBytes(path, Data);
            File.WriteAllText(path + ".changes.txt", "Source: " + System.IO.Path.GetFileName(Path) + Environment.NewLine + "Source SHA256: " + Sha256(Original) + Environment.NewLine + "New SHA256: " + Sha256(Data) + Environment.NewLine
                + "Checksums inside the firmware were NOT recalculated." + Environment.NewLine + string.Join(Environment.NewLine, Changes.ToArray()) + Environment.NewLine);
        }

        public static string Compare(byte[] a, byte[] b)
        {
            StringBuilder s = new StringBuilder();
            if (a.Length != b.Length) s.AppendLine("Sizes differ: " + a.Length + " and " + b.Length + " bytes");
            int n = Math.Min(a.Length, b.Length), ranges = 0; long diff = 0;
            StringBuilder list = new StringBuilder();
            for (int i = 0; i < n; i++)
            {
                if (a[i] == b[i]) continue;
                int j = i; while (j < n && a[j] != b[j]) j++;
                ranges++; diff += j - i;
                if (ranges <= 300)
                {
                    list.AppendLine("0x" + i.ToString("X6") + " to 0x" + (j - 1).ToString("X6") + " (" + (j - i) + " bytes)");
                    list.AppendLine("  A " + HexLine(a, i & ~15, i & ~15));
                    list.AppendLine("  B " + HexLine(b, i & ~15, i & ~15));
                }
                i = j - 1;
            }
            s.AppendLine(diff + " differing bytes in " + ranges + " ranges" + (ranges > 300 ? " (first 300 shown)" : ""));
            if (diff == 0 && a.Length == b.Length) s.AppendLine("Files are identical");
            s.Append(list);
            return s.ToString();
        }
    }
}
