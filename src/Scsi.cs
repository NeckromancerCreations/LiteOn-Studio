// LiteOn Studio. GPL version 2 or later (see LICENSE.txt).
// Lite-On scan commands are ported from QPxTool, (C) Gennady "ShultZ" Kozlov and contributors.
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace LiteOnStudio
{
    public enum Dir { None, In, Out }

    public class ScsiException : Exception
    {
        public ScsiException(string m) : base(m) { }
    }

    public abstract class Transport : IDisposable
    {
        readonly object gate = new object();
        public abstract string Name { get; }
        protected abstract void Run(byte[] cdb, Dir dir, byte[] data, int timeoutSec);
        public void Exec(byte[] cdb, Dir dir, byte[] data, int timeoutSec)
        {
            lock (gate) { Run(cdb, dir, data, timeoutSec); }
        }
        public virtual void Dispose() { }
    }

    public class WinTransport : Transport
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SPTD
        {
            public ushort Length;
            public byte ScsiStatus, PathId, TargetId, Lun, CdbLength, SenseInfoLength, DataIn;
            public uint DataTransferLength;
            public uint TimeOutValue;
            public IntPtr DataBuffer;
            public uint SenseInfoOffset;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
            public byte[] Cdb;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SPTDWB
        {
            public SPTD Sptd;
            public uint Filler;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public byte[] Sense;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(IntPtr h, uint code, IntPtr inBuf, int inLen, IntPtr outBuf, int outLen, out int ret, IntPtr ov);

        IntPtr handle;
        readonly string letter;

        public WinTransport(string driveLetter)
        {
            letter = driveLetter.Substring(0, 1).ToUpperInvariant();
            handle = CreateFile(@"\\.\" + letter + ":", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle == new IntPtr(-1))
                throw new ScsiException("Cannot open drive " + letter + ": " + new Win32Exception(Marshal.GetLastWin32Error()).Message + " (run as administrator)");
        }

        public override string Name { get { return letter + ":"; } }

        protected override void Run(byte[] cdb, Dir dir, byte[] data, int timeoutSec)
        {
            if (handle == IntPtr.Zero) throw new ScsiException("Drive is closed");
            int len = data == null ? 0 : data.Length;
            IntPtr buf = IntPtr.Zero, mem = IntPtr.Zero;
            try
            {
                if (len > 0)
                {
                    buf = Marshal.AllocHGlobal(len);
                    Marshal.Copy(data, 0, buf, len);
                }
                SPTDWB s = new SPTDWB();
                s.Sense = new byte[32];
                s.Sptd.Cdb = new byte[16];
                Array.Copy(cdb, s.Sptd.Cdb, cdb.Length);
                s.Sptd.Length = (ushort)Marshal.SizeOf(typeof(SPTD));
                s.Sptd.CdbLength = (byte)cdb.Length;
                s.Sptd.SenseInfoLength = 32;
                s.Sptd.DataIn = (byte)(dir == Dir.In ? 1 : dir == Dir.Out ? 0 : 2);
                s.Sptd.DataTransferLength = (uint)len;
                s.Sptd.TimeOutValue = (uint)timeoutSec;
                s.Sptd.DataBuffer = buf;
                s.Sptd.SenseInfoOffset = (uint)Marshal.OffsetOf(typeof(SPTDWB), "Sense").ToInt32();
                int size = Marshal.SizeOf(typeof(SPTDWB));
                mem = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(s, mem, false);
                int ret;
                if (!DeviceIoControl(handle, 0x4D014, mem, size, mem, size, out ret, IntPtr.Zero))
                    throw new ScsiException("Windows rejected command " + cdb[0].ToString("X2") + ": " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
                s = (SPTDWB)Marshal.PtrToStructure(mem, typeof(SPTDWB));
                if (s.Sptd.ScsiStatus != 0)
                    throw new ScsiException(string.Format("Drive error on command {0:X2}: sense {1:X}/{2:X2}/{3:X2}", cdb[0], s.Sense[2] & 15, s.Sense[12], s.Sense[13]));
                if (dir == Dir.In && len > 0) Marshal.Copy(buf, data, 0, len);
            }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                if (mem != IntPtr.Zero) Marshal.FreeHGlobal(mem);
            }
        }

        public override void Dispose()
        {
            if (handle != IntPtr.Zero) { CloseHandle(handle); handle = IntPtr.Zero; }
        }
    }

    // Fake LH 20A1P with a fake DVD+R, so every screen can be tried without hardware.
    public class SimTransport : Transport
    {
        public const uint Sectors = 2295104;
        uint pos, fpos;
        readonly Random rnd = new Random(7);
        public override string Name { get { return "Demo"; } }

        static void Put16(byte[] d, int o, int v) { if (o + 1 < d.Length) { d[o] = (byte)(v >> 8); d[o + 1] = (byte)v; } }
        static void Put32(byte[] d, int o, uint v) { Put16(d, o, (int)(v >> 16)); Put16(d, o + 2, (int)(v & 0xFFFF)); }
        static void PutS(byte[] d, int o, string s) { for (int i = 0; i < s.Length && o + i < d.Length; i++) d[o + i] = (byte)s[i]; }

        protected override void Run(byte[] c, Dir dir, byte[] d, int t)
        {
            if (dir == Dir.In) Array.Clear(d, 0, d.Length);
            switch (c[0])
            {
                case 0x12:
                    if ((c[1] & 1) != 0) { d[1] = 0x80; d[3] = 12; PutS(d, 4, "DEMO00000000"); }
                    else { d[0] = 5; PutS(d, 8, "ATAPI   "); PutS(d, 8, "LITE-ON DVDRW LH-20A1P  KL0P"); PutS(d, 36, "2008/03/20"); }
                    break;
                case 0x46: Put16(d, 6, 0x1B); break;
                case 0x5A:
                    Put16(d, 0, 40); d[8] = 0x2A; d[9] = 0x20; Put16(d, 16, 22160); Put16(d, 20, 2048); Put16(d, 22, 11080); break;
                case 0xA4: d[1] = 6; d[4] = 0x64; d[5] = 0xFE; d[6] = 1; break;
                case 0xAC:
                    int n = 0;
                    foreach (int x in new int[] { 16, 12, 8, 6, 4 }) { int o = 8 + 16 * n++; if (o + 16 <= d.Length) { Put32(d, o + 4, Sectors - 1); Put32(d, o + 8, 22160); Put32(d, o + 12, (uint)(x * 1385)); } }
                    Put32(d, 0, (uint)(4 + 16 * n)); break;
                case 0x25: Put32(d, 0, Sectors - 1); Put32(d, 4, 2048); break;
                case 0x51: Put16(d, 0, 32); d[2] = 0x0E; break;
                case 0xAD:
                    if (c[7] == 0) { d[4] = 0xA1; d[5] = 0x0F; Put32(d, 8, 0x30000); Put32(d, 12, 0x30000 + Sectors - 1); }
                    else if (c[7] == 0x11) { PutS(d, 23, "DEMOMID "); PutS(d, 31, "001"); }
                    else throw new ScsiException("Demo: structure not present");
                    break;
                case 0x2B: pos = Be(c, 2); break;
                case 0xF3:
                    if (c[8] == 0x10 && pos < Sectors)
                    {
                        Put32(d, 0, pos);
                        double f = pos / (double)Sectors;
                        Put16(d, 4, (int)(8 + 60 * f * f * f + rnd.Next(14)));
                        Put16(d, 6, rnd.Next(100) < 4 ? 3 + rnd.Next(3) : rnd.Next(3));
                        pos += 4096;
                    }
                    else Put32(d, 0, pos);
                    break;
                case 0xDF:
                    if (c[1] == 0x08 && c[2] == 1) fpos = 0;
                    else if (c[1] == 0x08 && c[2] == 2) { d[0] = (byte)(18 + rnd.Next(8)); d[1] = (byte)(12 + rnd.Next(6)); }
                    else if (c[1] == 0x02) { fpos = Math.Min(Sectors, fpos + 8192); Put32(d, 0, fpos << 8); }
                    break;
                case 0xA8: System.Threading.Thread.Sleep(0); break;
                case 0x3C: if ((c[1] & 31) == 3) { Put32(d, 0, 0); } else throw new ScsiException("Demo: buffer read not supported"); break;
                case 0x1B: case 0xBB: case 0x00: break;
                default: throw new ScsiException("Demo: unsupported command " + c[0].ToString("X2"));
            }
        }

        static uint Be(byte[] b, int o) { return (uint)((b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]); }
    }
}
