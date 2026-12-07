using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace LiteOnStudio
{
    public class Sample
    {
        public uint Lba;
        public double A, B;   // PIE/PIF, BLER/E22, FE/TE, or speed/errors
        public Sample(uint l, double a, double b) { Lba = l; A = a; B = b; }
    }

    public class Drive
    {
        public readonly Transport T;
        public string Vendor = "", Product = "", Firmware = "", Extra = "", Serial = "";
        public Drive(Transport t) { T = t; Identify(); }

        public static ushort Be16(byte[] b, int o) { return (ushort)((b[o] << 8) | b[o + 1]); }
        public static uint Be32(byte[] b, int o) { return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3]; }
        public static string Text(byte[] b, int o, int n)
        {
            StringBuilder s = new StringBuilder();
            for (int i = o; i < o + n && i < b.Length; i++) if (b[i] >= 32 && b[i] < 127) s.Append((char)b[i]);
            return s.ToString().Trim();
        }
        static byte[] Cdb(int len, params int[] head)
        {
            byte[] c = new byte[len];
            for (int i = 0; i < head.Length; i++) c[i] = (byte)head[i];
            return c;
        }
        byte[] Read(byte[] cdb, int n) { return Read(cdb, n, 20); }
        byte[] Read(byte[] cdb, int n, int timeout) { byte[] d = new byte[n]; T.Exec(cdb, Dir.In, d, timeout); return d; }
        void Cmd(byte[] cdb) { T.Exec(cdb, Dir.None, null, 30); }

        public void Identify()
        {
            byte[] d = Read(Cdb(6, 0x12, 0, 0, 0, 96), 96);
            Vendor = Text(d, 8, 8); Product = Text(d, 16, 16); Firmware = Text(d, 32, 4); Extra = Text(d, 36, 20);
            try { byte[] s = Read(Cdb(6, 0x12, 1, 0x80, 0, 64), 64); Serial = Text(s, 4, Math.Min((int)s[3], 60)); }
            catch (ScsiException) { Serial = ""; }
        }

        public bool IsTarget { get { return Product.Replace("-", "").Replace(" ", "").ToUpperInvariant().Contains("LH20A1P"); } }

        public static string ProfileName(int p)
        {
            switch (p)
            {
                case 0: return "No disc";
                case 8: return "CD ROM"; case 9: return "CD R"; case 10: return "CD RW";
                case 0x10: return "DVD ROM"; case 0x11: return "DVD minus R"; case 0x12: return "DVD RAM";
                case 0x13: case 0x14: return "DVD minus RW"; case 0x15: case 0x16: return "DVD minus R dual layer";
                case 0x1A: return "DVD+RW"; case 0x1B: return "DVD+R"; case 0x2B: return "DVD+R DL";
                default: return "Profile 0x" + p.ToString("X2");
            }
        }
        public int Profile() { return Be16(Read(Cdb(10, 0x46, 2, 0, 0, 0, 0, 0, 0, 8), 8), 6); }
        public static bool IsCd(int p) { return p >= 8 && p <= 10; }
        public static bool IsDvd(int p) { return p >= 0x10 && p <= 0x2B; }

        public uint Sectors()
        {
            byte[] d = Read(Cdb(10, 0x25), 8);
            return Be32(d, 0) + 1;
        }

        static void Try(StringBuilder s, string label, Func<string> f)
        {
            try { s.AppendLine(label.PadRight(22) + f()); }
            catch (Exception e) { s.AppendLine(label.PadRight(22) + "not available (" + e.Message + ")"); }
        }

        public string DriveReport()
        {
            Identify();
            StringBuilder s = new StringBuilder();
            s.AppendLine("Vendor".PadRight(22) + Vendor);
            s.AppendLine("Model".PadRight(22) + Product);
            s.AppendLine("Firmware".PadRight(22) + Firmware);
            s.AppendLine("Vendor data".PadRight(22) + Extra);
            s.AppendLine("Serial".PadRight(22) + (Serial.Length == 0 ? "not reported" : Serial));
            Try(s, "Loaded media", delegate { return ProfileName(Profile()); });
            try
            {
                byte[] d = Read(Cdb(10, 0x5A, 8, 0x2A, 0, 0, 0, 0, 1, 0), 256);
                int p = 8 + Be16(d, 6);
                if ((d[p] & 0x3F) == 0x2A)
                {
                    s.AppendLine("Buffer".PadRight(22) + Be16(d, p + 12) + " KB");
                    s.AppendLine("Max read (legacy)".PadRight(22) + Be16(d, p + 8) + " kB/s");
                    s.AppendLine("Current read".PadRight(22) + Be16(d, p + 14) + " kB/s");
                }
            }
            catch (Exception e) { s.AppendLine("Capabilities page     not available (" + e.Message + ")"); }
            Try(s, "Region control", delegate
            {
                byte[] d = Read(Cdb(12, 0xA4, 0, 0, 0, 0, 0, 0, 0, 0, 8, 8), 8);
                if (d[6] == 0) return "none reported (region free / RPC1)";
                int region = 0;
                if (d[5] != 0xFF) for (int i = 0; i < 8; i++) if ((d[5] & (1 << i)) == 0) { region = i + 1; break; }
                return "RPC2, region " + (region == 0 ? "not set" : region.ToString()) + ", user changes left " + (d[4] & 7) + ", vendor resets left " + ((d[4] >> 3) & 7);
            });
            return s.ToString();
        }

        public string DiscReport()
        {
            StringBuilder s = new StringBuilder();
            int pr = Profile();
            s.AppendLine("Media".PadRight(22) + ProfileName(pr));
            Try(s, "Capacity", delegate { uint n = Sectors(); return n + " sectors (" + (n * 2048.0 / 1e9).ToString("0.00") + " GB)"; });
            Try(s, "Disc status", delegate
            {
                byte[] d = Read(Cdb(10, 0x51, 0, 0, 0, 0, 0, 0, 0, 34), 34);
                string[] st = { "blank", "appendable", "finalized", "other" };
                return st[d[2] & 3] + ((d[2] & 16) != 0 ? ", erasable" : "");
            });
            if (IsDvd(pr))
            {
                Try(s, "Media ID", delegate { return MediaId(pr); });
                try
                {
                    byte[] d = Structure(0, 2052);
                    string[] books = { "DVD ROM", "DVD RAM", "DVD minus R", "DVD minus RW", "HD DVD ROM", "HD DVD RAM", "HD DVD R", "?", "?", "DVD+RW", "DVD+R", "?", "?", "DVD+RW DL", "DVD+R DL", "?" };
                    int layers = ((d[6] >> 5) & 3) + 1;
                    uint start = Be32(d, 8) & 0xFFFFFF, end = Be32(d, 12) & 0xFFFFFF, l0 = Be32(d, 16) & 0xFFFFFF;
                    s.AppendLine("Book type".PadRight(22) + books[d[4] >> 4]);
                    s.AppendLine("Layers".PadRight(22) + layers);
                    s.AppendLine("Data start / end".PadRight(22) + "0x" + start.ToString("X") + " / 0x" + end.ToString("X"));
                    if (layers > 1 && l0 > 0) s.AppendLine("Layer break (LBA)".PadRight(22) + (l0 >= start ? (l0 - start + 1).ToString() : "unknown"));
                }
                catch (Exception e) { s.AppendLine("Physical format       not available (" + e.Message + ")"); }
            }
            return s.ToString();
        }

        byte[] Structure(int format, int n) { return Read(Cdb(12, 0xAD, 0, 0, 0, 0, 0, 0, format, n >> 8, n & 255), n); }

        public string MediaId(int pr)
        {
            if (pr == 0x1A || pr == 0x1B || pr == 0x2B)
            {
                byte[] d = Structure(0x11, 260);
                return Text(d, 23, 8) + " / " + Text(d, 31, 3);
            }
            if (pr == 0x11 || pr == 0x13 || pr == 0x14 || pr == 0x15 || pr == 0x16)
            {
                byte[] d = Structure(0x0E, 260);
                if (d[20] == 3 && d[28] == 4) return Text(d, 21, 6) + Text(d, 29, 6);
                return "not readable";
            }
            return "pressed or unsupported disc";
        }

        public List<int> WriteSpeeds()
        {
            byte[] d = Read(Cdb(12, 0xAC, 0, 0, 0, 0, 0, 0, 0, 0, 32, 3), 8 + 32 * 16);
            List<int> r = new List<int>();
            int len = (int)Math.Min(Be32(d, 0) + 4, (uint)d.Length);
            for (int o = 8; o + 16 <= len; o += 16) { int w = (int)Be32(d, o + 12); if (w > 0 && !r.Contains(w)) r.Add(w); }
            return r;
        }

        // x = 0 means maximum
        public void SetReadSpeed(int x, int profile)
        {
            int kb = x == 0 ? 0xFFFF : (int)Math.Ceiling(x * (IsCd(profile) ? 176.4 : 1385.0));
            if (kb > 0xFFFF) kb = 0xFFFF;
            Cmd(Cdb(12, 0xBB, 0, kb >> 8, kb & 255, 0xFF, 0xFF));
        }

        public void Tray(bool eject) { Cmd(Cdb(6, 0x1B, 0, 0, 0, eject ? 2 : 3)); }
        void SpinUp() { Cmd(Cdb(6, 0x1B, 0, 0, 0, 1)); }
        void Seek(uint lba) { Cmd(Cdb(10, 0x2B, 0, (int)(lba >> 24), (int)(lba >> 16) & 255, (int)(lba >> 8) & 255, (int)lba & 255)); }

        public byte[] RawIn(byte[] cdb, int n) { return Read(cdb, n); }

        // ---------------- Lite-On error correction scan (QPxTool liteon plugin) ----------------
        public void ErrorScan(int speed, Action<Sample, uint> sink, Func<bool> stop)
        {
            int pr = Profile();
            bool cd = IsCd(pr);
            if (!cd && !IsDvd(pr)) throw new ScsiException("Insert a recorded CD or DVD first");
            if (pr == 0x12) throw new ScsiException("QPxTool does not support this scan on DVD RAM");
            uint total = Sectors();
            SpinUp();
            try { SetReadSpeed(speed, pr); } catch (ScsiException) { }
            Seek(0);
            byte[] probe = Cdb(12, 0xF3, 0x0E);
            if (!cd) probe[8] = 0x10;
            Read(probe, 16);
            uint last = uint.MaxValue;
            Stopwatch idle = Stopwatch.StartNew();
            while (!stop())
            {
                byte[] d = Read(probe, 16);
                uint lba = cd ? (uint)(d[1] * 4500 + d[2] * 75 + d[3]) : Be32(d, 0);
                if (lba == last)
                {
                    if (idle.Elapsed.TotalSeconds > 20) { if (last >= total * 0.99) break; throw new ScsiException("Drive stopped advancing at LBA " + lba); }
                    Thread.Sleep(5);
                    continue;
                }
                if (last != uint.MaxValue && lba < last) break;
                last = lba; idle.Reset(); idle.Start();
                sink(cd ? new Sample(lba, Be16(d, 4), Be16(d, 6)) : new Sample(lba, Be16(d, 4), Be16(d, 6)), total);
                if (lba + 1 >= total) break;
            }
        }

        // ---------------- Focus / tracking error (QPxTool liteon plugin) ----------------
        public void FeTeScan(int speed, Action<Sample, uint> sink, Func<bool> stop)
        {
            int pr = Profile();
            bool cd = IsCd(pr);
            if (pr == 8 || pr == 0x10) throw new ScsiException("QPxTool offers FE/TE only on recordable media, not pressed discs");
            if (!cd && !IsDvd(pr)) throw new ScsiException("Insert a recordable CD or DVD first");
            uint total = Sectors();
            SpinUp(); Seek(0);
            byte[] init = Cdb(12, 0xDF, 0x08, 0x01);
            if (cd) init[4] = 2; else init[3] = 3;
            init[7] = (byte)(speed == 0 ? 4 : speed);
            T.Exec(init, Dir.Out, new byte[16], 30);
            uint last = 0;
            Stopwatch idle = Stopwatch.StartNew();
            while (!stop())
            {
                byte[] v = Read(Cdb(12, 0xDF, 0x08, 0x02), 65536);
                byte[] p = Read(Cdb(12, 0xDF, 0x02, 0x09), 65536);
                uint lba = cd ? (uint)(Bcd(p[0]) * 4500 + Bcd(p[1]) * 75 + Bcd(p[2])) : Be32(p, 0) >> 8;
                if (lba <= last)
                {
                    if (idle.Elapsed.TotalSeconds > 20) { if (last >= total * 0.99) break; throw new ScsiException("Drive stopped advancing at LBA " + last); }
                    Thread.Sleep(10);
                    continue;
                }
                last = lba; idle.Reset(); idle.Start();
                sink(new Sample(lba, v[1], v[0]), total);
                if (lba + 1 >= total) break;
            }
        }
        static int Bcd(byte b) { return (b >> 4) * 10 + (b & 15); }

        // ---------------- Read speed + surface scan (standard READ 12) ----------------
        public void ReadScan(int speed, Action<Sample, uint> sink, Action<string> log, Func<bool> stop)
        {
            int pr = Profile();
            uint total = Sectors();
            SpinUp();
            try { SetReadSpeed(speed, pr); } catch (ScsiException e) { log("Speed not accepted: " + e.Message); }
            const int chunk = 16;
            const uint step = 4096;
            byte[] buf = new byte[chunk * 2048];
            double x1 = IsCd(pr) ? 150 * 1024.0 : 1385000.0;
            uint lba = 0; int bad = 0;
            while (lba < total && !stop())
            {
                uint begin = lba, end = Math.Min(total, lba + step);
                long bytes = 0;
                Stopwatch w = Stopwatch.StartNew();
                while (lba < end && !stop())
                {
                    int n = (int)Math.Min((uint)chunk, end - lba);
                    byte[] b = n == chunk ? buf : new byte[n * 2048];
                    try { T.Exec(Cdb(12, 0xA8, 0, (int)(lba >> 24), (int)(lba >> 16) & 255, (int)(lba >> 8) & 255, (int)lba & 255, 0, 0, 0, n), Dir.In, b, 60); bytes += b.Length; }
                    catch (ScsiException e) { bad++; log("Read error at LBA " + lba + " to " + (lba + n - 1) + ": " + e.Message); if (bad >= 200) throw new ScsiException("Stopped after 200 bad blocks"); }
                    lba += (uint)n;
                }
                double sec = Math.Max(w.Elapsed.TotalSeconds, 0.000001);
                if (lba > begin) sink(new Sample(lba, T is SimTransport ? 4 + 8 * Math.Sqrt(lba / (double)total) : bytes / sec / x1, bad), total);
            }
        }

        // ---------------- Experimental, read only: SCSI READ BUFFER ----------------
        public byte[] ReadBuffer(int bytes, Action<int> progress, Func<bool> stop)
        {
            byte[] all = new byte[bytes];
            const int n = 0x4000;
            for (int o = 0; o < bytes; o += n)
            {
                if (stop()) throw new ScsiException("Cancelled");
                int len = Math.Min(n, bytes - o);
                byte[] d = Read(Cdb(10, 0x3C, 2, 0, o >> 16, (o >> 8) & 255, o & 255, len >> 16, (len >> 8) & 255, len & 255), len);
                Array.Copy(d, 0, all, o, len);
                progress((int)((o + len) * 100L / bytes));
            }
            return all;
        }
    }
}
