using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LiteOnStudio
{
    class Graph : Control
    {
        public Scan First, Second;
        public Graph() { DoubleBuffered = true; ResizeRedraw = true; BackColor = Color.FromArgb(18, 22, 30); }

        protected override void OnPaint(PaintEventArgs e) { Render(e.Graphics, Width, Height); }

        public void Render(Graphics g, int w, int h)
        {
            g.Clear(BackColor);
            if (First == null) { g.DrawString("No scan yet", Font, Brushes.Gray, 12, 12); return; }
            int half = h / 2;
            Panel(g, new Rectangle(0, 0, w, half), true);
            Panel(g, new Rectangle(0, half, w, h - half), false);
        }

        void Panel(Graphics g, Rectangle r, bool a)
        {
            Rectangle p = new Rectangle(r.X + 56, r.Y + 22, Math.Max(10, r.Width - 70), Math.Max(10, r.Height - 40));
            double max = 1; uint total = 1;
            foreach (Scan s in new Scan[] { First, Second })
            {
                if (s == null) continue;
                total = Math.Max(total, s.Total);
                foreach (Sample x in s.Data) max = Math.Max(max, a ? x.A : x.B);
            }
            max *= 1.1;
            using (Pen grid = new Pen(Color.FromArgb(50, 58, 74)))
                for (int i = 0; i <= 4; i++)
                {
                    int y = p.Bottom - p.Height * i / 4;
                    g.DrawLine(grid, p.Left, y, p.Right, y);
                    g.DrawString((max * i / 4).ToString("0.#"), Font, Brushes.Gray, 4, y - 7);
                }
            Draw(g, p, First, a, max, total, a ? Color.DeepSkyBlue : Color.Orange);
            if (Second != null) Draw(g, p, Second, a, max, total, Color.FromArgb(190, 120, 255, 120));
            string title = a ? First.NameA : First.NameB;
            if (Second != null) title += "    A: " + First.Label + " " + First.Firmware + "    B (green): " + Second.Label + " " + Second.Firmware;
            g.DrawString(title, Font, Brushes.White, p.Left, r.Y + 4);
            g.DrawString("0", Font, Brushes.Gray, p.Left, p.Bottom + 2);
            string end = (total * 2048.0 / 1e9).ToString("0.00") + " GB";
            g.DrawString(end, Font, Brushes.Gray, p.Right - g.MeasureString(end, Font).Width, p.Bottom + 2);
        }

        // One vertical min/max line per pixel column so peaks are never hidden.
        static void Draw(Graphics g, Rectangle p, Scan s, bool a, double max, uint total, Color c)
        {
            if (s.Data.Count == 0) return;
            double[] top = new double[p.Width + 1]; bool[] has = new bool[p.Width + 1];
            foreach (Sample x in s.Data)
            {
                int i = (int)Math.Min(p.Width, (long)x.Lba * p.Width / total);
                double v = a ? x.A : x.B;
                if (!has[i] || v > top[i]) top[i] = v;
                has[i] = true;
            }
            using (Pen pen = new Pen(c))
            {
                bool line = s.Kind != ScanKind.Errors;
                Point prev = Point.Empty; bool first = true;
                for (int i = 0; i <= p.Width; i++)
                {
                    if (!has[i]) continue;
                    Point q = new Point(p.Left + i, p.Bottom - (int)(top[i] / max * p.Height));
                    if (line) { if (!first) g.DrawLine(pen, prev, q); }
                    else g.DrawLine(pen, q.X, p.Bottom, q.X, q.Y);
                    prev = q; first = false;
                }
            }
        }
    }

    public class MainForm : Form
    {
        Drive drive;
        Thread worker;
        volatile bool stopReq;
        Scan scan, cmpA, cmpB;
        Firmware fw;
        string flasher;

        readonly ComboBox drives = new ComboBox(), speed = new ComboBox(), kind = new ComboBox();
        readonly TabControl tabs = new TabControl();
        readonly TextBox driveBox, discBox, rawOut, fwOut, updOut, logBox;
        readonly TextBox label = new TextBox(), rawCdb = new TextBox(), rawLen = new TextBox(), fwFilter = new TextBox(), fwOff = new TextBox(), fwBytes = new TextBox(), fwText = new TextBox();
        readonly Graph graph = new Graph(), cmpGraph = new Graph();
        readonly Label summary = new Label(), cmpSummary = new Label(), status = new Label();
        readonly ProgressBar bar = new ProgressBar();
        readonly CheckBox agree = new CheckBox();
        readonly List<Control> busyOff = new List<Control>();
        Button stopBtn;

        public static string Home
        {
            get
            {
                string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "LiteOnStudio");
                Directory.CreateDirectory(Path.Combine(p, "scans"));
                return p;
            }
        }

        public MainForm()
        {
            Text = "LiteOn Studio 1.0";
            Size = new Size(1040, 740); MinimumSize = new Size(900, 600);
            Font = new Font("Segoe UI", 9f);
            driveBox = Mono(); discBox = Mono(); rawOut = Mono(); fwOut = Mono(); updOut = Mono(); logBox = Mono();

            FlowLayoutPanel top = Row();
            top.Controls.Add(Caption("Drive"));
            drives.DropDownStyle = ComboBoxStyle.DropDownList; drives.Width = 90;
            top.Controls.Add(drives);
            top.Controls.Add(Btn("Refresh list", delegate { ListDrives(); }, true));
            top.Controls.Add(Btn("Connect", delegate { Connect(); }, true));
            top.Controls.Add(Btn("Eject", delegate { Need().Tray(true); }, true));
            top.Controls.Add(Btn("Load", delegate { Need().Tray(false); }, true));
            status.AutoSize = true; status.Padding = new Padding(10, 7, 0, 0); status.Text = "Not connected";
            top.Controls.Add(status);

            tabs.Dock = DockStyle.Fill;
            // Drive
            Page("Drive", driveBox, Row(Btn("Read drive info", delegate { driveBox.Text = Need().DriveReport(); }, true),
                Btn("Write speeds for this disc", delegate
                {
                    StringBuilder s = new StringBuilder("\r\nWrite speeds offered:\r\n");
                    foreach (int k in Need().WriteSpeeds()) s.AppendLine("  " + k + " kB/s  (about " + (k / 1385.0).ToString("0.#") + "x DVD)");
                    driveBox.AppendText(s.ToString());
                }, true),
                Btn("Save full report", delegate { SaveText("drive_report.txt", Need().DriveReport() + "\r\n" + Need().DiscReport()); }, true)));
            Page("Disc", discBox, Row(Btn("Read disc info", delegate { discBox.Text = Need().DiscReport(); }, true)));

            // Scan
            kind.DropDownStyle = ComboBoxStyle.DropDownList; kind.Width = 190;
            kind.Items.AddRange(new object[] { "Error scan (PIE/PIF, BLER)", "Focus / tracking (FE/TE)", "Read speed + surface" }); kind.SelectedIndex = 0;
            speed.DropDownStyle = ComboBoxStyle.DropDownList; speed.Width = 70;
            speed.Items.AddRange(new object[] { "Max", "1", "2", "4", "6", "8", "12", "16" }); speed.SelectedItem = "4";
            label.Width = 110; label.Text = "stock";
            stopBtn = Btn("Stop", delegate { stopReq = true; }, false); stopBtn.Enabled = false;
            bar.Width = 150;
            FlowLayoutPanel sr = Row(kind, Caption("Speed x"), speed, Caption("Label"), label, Btn("Start", delegate { StartScan(); }, true), stopBtn, bar,
                Btn("Save PNG", delegate { SavePng(graph, scan); }, true), Btn("Open scans folder", delegate { Process.Start(Path.Combine(Home, "scans")); }, false));
            summary.Dock = DockStyle.Bottom; summary.Height = 40; summary.TextAlign = ContentAlignment.MiddleLeft;
            graph.Dock = DockStyle.Fill;
            TabPage sp = new TabPage("Scan"); sp.Controls.Add(graph); sp.Controls.Add(summary); sp.Controls.Add(sr); tabs.TabPages.Add(sp);

            // Compare
            FlowLayoutPanel cr = Row(Btn("Open scan A", delegate { Scan s = OpenScan(); if (s != null) { cmpA = s; ShowCompare(); } }, false),
                Btn("Open scan B", delegate { Scan s = OpenScan(); if (s != null) { cmpB = s; ShowCompare(); } }, false),
                Btn("Save PNG", delegate { SavePng(cmpGraph, cmpA); }, false));
            cmpSummary.Dock = DockStyle.Bottom; cmpSummary.Height = 90;
            cmpGraph.Dock = DockStyle.Fill;
            TabPage cp = new TabPage("Compare"); cp.Controls.Add(cmpGraph); cp.Controls.Add(cmpSummary); cp.Controls.Add(cr); tabs.TabPages.Add(cp);

            // Firmware BIN
            fwFilter.Width = 110; fwOff.Width = 70; fwBytes.Width = 150; fwText.Width = 120;
            FlowLayoutPanel f1 = Row(Btn("Open BIN", delegate { OpenBin(); }, false), Btn("Info", delegate { fwOut.Text = Fw().Report(); }, false),
                Caption("Text filter"), fwFilter, Btn("List strings", delegate
                {
                    StringBuilder s = new StringBuilder();
                    foreach (FoundString x in Fw().Strings(4, fwFilter.Text, 3000)) s.AppendLine("0x" + x.Offset.ToString("X6") + "  " + x.Value);
                    fwOut.Text = s.Length == 0 ? "Nothing found" : s.ToString();
                }, false),
                Btn("Compare with...", delegate { string p = Pick("Second file"); if (p != null) fwOut.Text = Firmware.Compare(Fw().Data, Firmware.Load(p).Data); }, false));
            FlowLayoutPanel f2 = Row(Caption("Offset (hex)"), fwOff, Btn("View", delegate { fwOut.Text = Fw().Hex(Offset(), 256); }, false),
                Caption("Hex bytes"), fwBytes, Btn("Find hex", delegate { Find(Firmware.ParseHex(fwBytes.Text)); }, false),
                Btn("Write hex", delegate { Fw().Patch(Offset(), Firmware.ParseHex(fwBytes.Text)); ShowChange(); }, false));
            FlowLayoutPanel f3 = Row(Caption("Text"), fwText, Btn("Find text", delegate { Find(Ascii(fwText.Text)); }, false),
                Btn("Write text", delegate { Fw().Patch(Offset(), Ascii(fwText.Text)); ShowChange(); }, false),
                Btn("Undo all changes", delegate { Fw().Revert(); fwOut.Text = "All changes undone"; }, false),
                Btn("Save as new BIN", delegate { SaveBin(); }, false),
                Btn("Probe drive buffer (experimental)", delegate { Probe(); }, true));
            TabPage fp = new TabPage("Firmware BIN"); fp.Controls.Add(fwOut); fp.Controls.Add(f3); fp.Controls.Add(f2); fp.Controls.Add(f1); tabs.TabPages.Add(fp);

            // Update
            agree.Text = "I know a bad flash can kill this drive"; agree.AutoSize = true; agree.Padding = new Padding(4, 4, 0, 0);
            Page("Update", updOut, Row(Btn("Choose flasher EXE", delegate { ChooseFlasher(); }, false), agree,
                Btn("Run flasher", delegate { RunFlasher(); }, true), Btn("Reread drive version", delegate { Need().Identify(); Log("Drive now reports firmware " + Need().Firmware); updOut.AppendText("\r\nDrive now reports firmware " + Need().Firmware + "\r\n"); ShowStatus(); }, true)));
            updOut.Text = "Flashing is done by the firmware's own Windows flasher (official KL0P or a patched EXE).\r\n"
                + "This tool checks the model, records the file fingerprint and old version, then starts it.\r\n"
                + "It does not write a raw BIN to the drive: no verified write protocol for this chipset is built in.\r\n"
                + "Use a native IDE port if you can. Do not cut power during a flash.\r\n";

            // Advanced
            rawCdb.Width = 330; rawCdb.Text = "12 00 00 00 60 00"; rawLen.Width = 60; rawLen.Text = "96";
            Page("Advanced", rawOut, Row(Caption("Command bytes"), rawCdb, Caption("Reply length"), rawLen, Btn("Send (read)", delegate { Raw(); }, true)));
            Page("Log", logBox, Row(Btn("Save log", delegate { SaveText("log.txt", logBox.Text); }, false)));

            Controls.Add(tabs); Controls.Add(top);
            FormClosing += delegate(object o, FormClosingEventArgs e)
            {
                if (worker != null && worker.IsAlive) { stopReq = true; e.Cancel = true; Log("Stopping scan. Close again in a moment."); }
                else if (fw != null && fw.Changes.Count > 0 && !Confirm("Unsaved firmware changes will be lost. Close?")) e.Cancel = true;
                else if (drive != null) drive.T.Dispose();
            };
            ListDrives();
        }

        static TextBox Mono()
        {
            TextBox t = new TextBox(); t.Multiline = true; t.ReadOnly = true; t.ScrollBars = ScrollBars.Both; t.WordWrap = false;
            t.Dock = DockStyle.Fill; t.Font = new Font("Consolas", 9.5f); t.BackColor = Color.White; t.MaxLength = 0; return t;
        }
        static FlowLayoutPanel Row(params Control[] c)
        {
            FlowLayoutPanel p = new FlowLayoutPanel(); p.Dock = DockStyle.Top; p.AutoSize = true; p.Padding = new Padding(4); p.Controls.AddRange(c); return p;
        }
        static Label Caption(string t) { Label l = new Label(); l.Text = t; l.AutoSize = true; l.Padding = new Padding(6, 7, 0, 0); return l; }
        Button Btn(string t, Action a, bool lockWhenBusy)
        {
            Button b = new Button(); b.Text = t; b.AutoSize = true; b.Height = 27;
            b.Click += delegate { try { a(); } catch (Exception e) { Fail(e.Message); } };
            if (lockWhenBusy) busyOff.Add(b);
            return b;
        }
        void Page(string name, Control body, Control bar_) { TabPage p = new TabPage(name); p.Controls.Add(body); p.Controls.Add(bar_); tabs.TabPages.Add(p); }
        void Log(string m) { logBox.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + m + "\r\n"); }
        void Fail(string m) { Log("ERROR: " + m); MessageBox.Show(this, m, "LiteOn Studio", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        bool Confirm(string m) { return MessageBox.Show(this, m, "LiteOn Studio", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes; }
        Drive Need() { if (drive == null) throw new InvalidOperationException("Connect to a drive first"); return drive; }
        Firmware Fw() { if (fw == null) throw new InvalidOperationException("Open a BIN file first"); return fw; }

        void ListDrives()
        {
            drives.Items.Clear();
            try { foreach (DriveInfo d in DriveInfo.GetDrives()) if (d.DriveType == DriveType.CDRom && d.Name.Length <= 3 && d.Name.Contains(":")) drives.Items.Add(d.Name.Substring(0, 2)); }
            catch (Exception e) { Log(e.Message); }
            drives.Items.Add("Demo");
            drives.SelectedIndex = 0;
        }

        public void Connect()
        {
            if (drive != null) { drive.T.Dispose(); drive = null; status.Text = "Not connected"; }
            string n = (string)drives.SelectedItem;
            Transport t = n == "Demo" ? (Transport)new SimTransport() : new WinTransport(n);
            try { drive = new Drive(t); } catch { t.Dispose(); throw; }
            ShowStatus();
            Log("Connected " + status.Text);
            driveBox.Text = drive.DriveReport();
            try { discBox.Text = drive.DiscReport(); } catch (Exception e) { discBox.Text = e.Message; }
        }
        void ShowStatus()
        {
            status.Text = (drive.T is SimTransport ? "DEMO (fake data)  " : "") + drive.Vendor + " " + drive.Product + "  fw " + drive.Firmware
                + (drive.IsTarget ? "" : "   (not an LH 20A1P: vendor scans may fail)");
        }

        void SetBusy(bool b) { foreach (Control c in busyOff) c.Enabled = !b; drives.Enabled = !b; stopBtn.Enabled = b; }

        void Background(Action work, Action done)
        {
            stopReq = false; SetBusy(true); bar.Value = 0;
            worker = new Thread(delegate()
            {
                Exception err = null;
                try { work(); } catch (Exception e) { err = e; }
                BeginInvoke((Action)delegate
                {
                    SetBusy(false);
                    try { done(); } catch (Exception e) { Fail(e.Message); }
                    if (err != null) Fail(err.Message);
                });
            });
            worker.IsBackground = true; worker.Start();
        }

        public void StartScan()
        {
            Drive d = Need();
            int pr = d.Profile();
            Scan s = new Scan();
            s.Kind = (ScanKind)kind.SelectedIndex;
            s.Cd = Drive.IsCd(pr);
            s.Label = (d.T is SimTransport ? "DEMO " : "") + label.Text.Trim();
            s.Model = d.Product; s.Firmware = d.Firmware; s.Media = Drive.ProfileName(pr);
            try { s.Mid = Drive.IsDvd(pr) ? d.MediaId(pr) : ""; } catch (ScsiException) { }
            s.When = DateTime.Now.ToString("yyyy.MM.dd HH:mm:ss"); s.Speed = (string)speed.SelectedItem;
            s.Total = d.Sectors();
            int x = s.Speed == "Max" ? 0 : int.Parse(s.Speed);
            scan = s; graph.First = s; graph.Invalidate(); summary.Text = "Scanning...";
            Queue<Sample> q = new Queue<Sample>();
            System.Windows.Forms.Timer tm = new System.Windows.Forms.Timer(); tm.Interval = 300;
            Action drain = delegate
            {
                lock (q) while (q.Count > 0) s.Data.Add(q.Dequeue());
                if (s.Data.Count > 0) bar.Value = (int)Math.Min(100, s.Data[s.Data.Count - 1].Lba * 100L / Math.Max(1u, s.Total));
                summary.Text = s.Summary(); graph.Invalidate();
            };
            tm.Tick += delegate { drain(); }; tm.Start();
            bool finished = false;
            Action<Sample, uint> sink = delegate(Sample p, uint total) { lock (q) q.Enqueue(p); };
            Background(delegate
            {
                if (s.Kind == ScanKind.Errors) d.ErrorScan(x, sink, delegate { return stopReq; });
                else if (s.Kind == ScanKind.FeTe) d.FeTeScan(x, sink, delegate { return stopReq; });
                else d.ReadScan(x, sink, delegate(string m) { BeginInvoke((Action)delegate { Log(m); }); }, delegate { return stopReq; });
                finished = !stopReq;
            }, delegate
            {
                tm.Stop(); tm.Dispose();
                s.Complete = finished;
                drain();
                if (s.Data.Count == 0) { summary.Text = "No samples"; return; }
                string file = Path.Combine(Home, "scans", Safe(DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + s.Kind + "_" + s.Label + "_" + s.Firmware) + ".csv");
                s.Save(file); Log("Saved " + file); Log(s.Summary());
            });
        }

        static string Safe(string n)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
            return n.Replace(' ', '_').Replace('-', '_');
        }

        Scan OpenScan()
        {
            OpenFileDialog d = new OpenFileDialog(); d.Filter = "Scan files|*.csv"; d.InitialDirectory = Path.Combine(Home, "scans");
            return d.ShowDialog(this) == DialogResult.OK ? Scan.Load(d.FileName) : null;
        }
        public void SetCompare(Scan a, Scan b) { cmpA = a; cmpB = b; ShowCompare(); }
        void ShowCompare()
        {
            if (cmpA != null && cmpB != null && cmpA.Kind != cmpB.Kind) { cmpB = null; Fail("Both scans must be the same type"); }
            cmpGraph.First = cmpA ?? cmpB; cmpGraph.Second = cmpA == null ? null : cmpB; cmpGraph.Invalidate();
            StringBuilder s = new StringBuilder();
            foreach (Scan x in new Scan[] { cmpA, cmpB })
                if (x != null) s.AppendLine((x == cmpA ? "A: " : "B: ") + x.Label + " fw " + x.Firmware + ", " + x.Media + " " + x.Mid + ", " + x.Speed + "x, " + x.When + "\r\n     " + x.Summary());
            if (cmpA != null && cmpB != null && (cmpA.Mid != cmpB.Mid || cmpA.Speed != cmpB.Speed || !cmpA.Complete || !cmpB.Complete))
                s.AppendLine("Caution: media ID, speed or completeness differ, so this is not a fair comparison.");
            cmpSummary.Text = s.ToString();
        }

        void SavePng(Graph g, Scan s)
        {
            if (s == null) throw new InvalidOperationException("Nothing to save yet");
            SaveFileDialog d = new SaveFileDialog(); d.Filter = "PNG|*.png"; d.FileName = Safe(s.Kind + "_" + s.Label) + ".png";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            using (Bitmap b = new Bitmap(1400, 700))
            using (Graphics gr = Graphics.FromImage(b)) { g.Render(gr, 1400, 700); b.Save(d.FileName, ImageFormat.Png); }
        }
        void SaveText(string name, string text)
        {
            SaveFileDialog d = new SaveFileDialog(); d.FileName = name; d.Filter = "Text|*.txt";
            if (d.ShowDialog(this) == DialogResult.OK) File.WriteAllText(d.FileName, text);
        }
        string Pick(string title)
        {
            OpenFileDialog d = new OpenFileDialog(); d.Title = title; d.Filter = "Firmware|*.bin;*.exe|All files|*.*";
            return d.ShowDialog(this) == DialogResult.OK ? d.FileName : null;
        }

        void OpenBin()
        {
            if (fw != null && fw.Changes.Count > 0 && !Confirm("Discard unsaved changes?")) return;
            string p = Pick("Firmware file"); if (p == null) return;
            fw = Firmware.Load(p); fwOut.Text = fw.Report(); Log("Opened " + p);
        }
        public void ShowBin(string p) { fw = Firmware.Load(p); fwOut.Text = fw.Report(); }
        int Offset()
        {
            string t = fwOff.Text.Trim(); if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t.Substring(2);
            return t.Length == 0 ? 0 : int.Parse(t, NumberStyles.HexNumber);
        }
        static byte[] Ascii(string t)
        {
            if (t.Length == 0) throw new FormatException("Type some text first");
            foreach (char c in t) if (c < 32 || c > 126) throw new FormatException("Plain ASCII text only");
            return Encoding.ASCII.GetBytes(t);
        }
        void Find(byte[] n)
        {
            int from = 0;
            try { from = Offset() + 1; } catch (FormatException) { }
            int i = Fw().Find(n, from); if (i < 0) i = fw.Find(n, 0);
            if (i < 0) { fwOut.Text = "Not found"; return; }
            fwOff.Text = i.ToString("X"); fwOut.Text = "Found at 0x" + i.ToString("X6") + " (press Find again for the next one)\r\n\r\n" + fw.Hex(i, 128);
        }
        void ShowChange() { fwOut.Text = "Changes not yet saved:\r\n" + string.Join("\r\n", fw.Changes.ToArray()) + "\r\n\r\n" + fw.Hex(Offset(), 64); Log("Patched " + fw.Changes[fw.Changes.Count - 1]); }
        void SaveBin()
        {
            Fw();
            if (!Confirm("Internal firmware checksums are NOT recalculated. A changed image may be rejected or may brick a drive. Save a new copy?")) return;
            SaveFileDialog d = new SaveFileDialog(); d.Filter = "Binary|*.bin|All files|*.*"; d.FileName = Path.GetFileNameWithoutExtension(fw.Path) + "_modified" + Path.GetExtension(fw.Path);
            if (d.ShowDialog(this) != DialogResult.OK) return;
            fw.SaveAs(d.FileName); Log("Saved " + d.FileName); fwOut.Text = "Saved with a change log:\r\n" + d.FileName; fw = Firmware.Load(d.FileName);
        }

        void Probe()
        {
            Drive d = Need();
            if (!Confirm("This sends standard READ BUFFER commands (read only) to see what the drive will hand back. The result is NOT a verified firmware backup. Continue?")) return;
            byte[] got = null;
            fwOut.Text = "Probing drive buffer...";
            Background(delegate { got = d.ReadBuffer(2 * 1024 * 1024, delegate(int p) { }, delegate { return stopReq; }); }, delegate
            {
                if (got == null) { fwOut.Text = "The drive did not return data. See the Log tab."; return; }
                bool same = true; foreach (byte b in got) if (b != got[0]) { same = false; break; }
                if (same) { fwOut.Text = "The drive returned only blank filler. Nothing useful to save."; return; }
                string f = Path.Combine(Home, "buffer_probe_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".bin");
                File.WriteAllBytes(f, got); fw = Firmware.Load(f);
                fwOut.Text = "Saved raw probe (not a verified backup, never flash it):\r\n" + f + "\r\n\r\n" + fw.Report();
            });
        }

        void ChooseFlasher()
        {
            OpenFileDialog d = new OpenFileDialog(); d.Filter = "Flasher|*.exe";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            Firmware f = Firmware.Load(d.FileName); flasher = d.FileName; agree.Checked = false;
            updOut.Text = f.Report() + "\r\n" + (NameOk(flasher) ? "File name mentions 20A1P." : "WARNING: file name does not mention 20A1P. Check it is for your exact model.") + "\r\n";
        }
        static bool NameOk(string p) { return Path.GetFileName(p).Replace("-", "").ToUpperInvariant().Contains("20A1P"); }

        void RunFlasher()
        {
            Drive d = Need();
            if (d.T is SimTransport) throw new InvalidOperationException("Demo mode never starts a flasher");
            if (flasher == null) throw new InvalidOperationException("Choose a flasher first");
            if (!agree.Checked) throw new InvalidOperationException("Tick the risk box first");
            d.Identify(); ShowStatus();
            if (!d.IsTarget) throw new InvalidOperationException("Connected drive is " + d.Product + ", not an LH 20A1P. Blocked.");
            if (!NameOk(flasher) && !Confirm("The file name does not mention 20A1P. A wrong model file can kill the drive. Run anyway?")) return;
            int n = 0; foreach (DriveInfo i in DriveInfo.GetDrives()) if (i.DriveType == DriveType.CDRom) n++;
            if (!Confirm("Drive " + d.T.Name + " " + d.Product + " fw " + d.Firmware + "\r\nFile " + Path.GetFileName(flasher)
                + (n > 1 ? "\r\n\r\n" + n + " optical drives are present. Pick the correct one inside the flasher." : "") + "\r\n\r\nStart the flasher?")) return;
            string rec = DateTime.Now.ToString("yyyy.MM.dd HH:mm") + " drive " + d.Serial + " old fw " + d.Firmware + " file " + Path.GetFileName(flasher) + " sha256 " + Firmware.Sha256(File.ReadAllBytes(flasher));
            File.AppendAllText(Path.Combine(Home, "flash_history.txt"), rec + Environment.NewLine);
            string letter = d.T.Name.Substring(0, 1);
            d.T.Dispose(); drive = null; status.Text = "Disconnected for flashing";
            ProcessStartInfo si = new ProcessStartInfo(flasher); si.WorkingDirectory = Path.GetDirectoryName(flasher); si.UseShellExecute = true;
            try { Process.Start(si); }
            finally { updOut.AppendText("\r\n" + rec + "\r\nWhen the flasher finishes, power cycle if it asks, press Connect, then Reread drive version.\r\n"); Log(rec + " on " + letter + ":"); }
        }

        void Raw()
        {
            byte[] c = Firmware.ParseHex(rawCdb.Text);
            int n = int.Parse(rawLen.Text);
            if (c.Length < 6 || c.Length > 16 || n < 1 || n > 65536) throw new FormatException("Use 6 to 16 command bytes and a reply length of 1 to 65536");
            if (c[0] != 0x12 && c[0] != 0x46 && c[0] != 0x5A && c[0] != 0x25 && c[0] != 0x51 && c[0] != 0xAD && c[0] != 0xAC
                && !Confirm("Command " + c[0].ToString("X2") + " is not on the known safe list. Vendor commands can change the drive even when only reading. Send it?")) return;
            byte[] d = Need().RawIn(c, n);
            StringBuilder s = new StringBuilder();
            for (int o = 0; o < d.Length && o < 8192; o += 16) s.AppendLine(Firmware.HexLine(d, o, o));
            rawOut.Text = s.ToString();
        }

        // Used by the build check to render every tab in demo mode.
        public void Shots(string dir)
        {
            drives.SelectedItem = "Demo"; Connect();
            StartScan();
            Stopwatch w = Stopwatch.StartNew();
            while (!stopBtn.Enabled && w.ElapsedMilliseconds < 500) Application.DoEvents();
            while (stopBtn.Enabled && w.ElapsedMilliseconds < 30000) { Application.DoEvents(); Thread.Sleep(20); }
            Scan b = new Scan(); b.Kind = scan.Kind; b.Total = scan.Total; b.Label = "DEMO eoht"; b.Firmware = "KL0P"; b.Complete = true;
            foreach (Sample x in scan.Data) b.Data.Add(new Sample(x.Lba, Math.Floor(x.A * 0.7), x.B));
            SetCompare(scan, b);
            string bin = Path.Combine(dir, "demo.bin"); File.WriteAllBytes(bin, Encoding.ASCII.GetBytes("xxxx LH-20A1P KL0P 2008/03/20 MCC 004 yyyy")); ShowBin(bin);
            for (int i = 0; i < tabs.TabCount; i++)
            {
                tabs.SelectedIndex = i; for (int k = 0; k < 20; k++) { Application.DoEvents(); Thread.Sleep(20); }
                using (Bitmap m = new Bitmap(Width, Height)) { using (Graphics sg = Graphics.FromImage(m)) sg.CopyFromScreen(Location, Point.Empty, Size); m.Save(Path.Combine(dir, "tab" + i + ".png"), ImageFormat.Png); }
            }
            Console.WriteLine("samples " + scan.Data.Count + " complete " + scan.Complete + " | " + scan.Summary());
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length == 2 && args[0] == "capture")
            {
                MainForm m = new MainForm(); m.StartPosition = FormStartPosition.Manual; m.Location = new Point(0, 0); m.Show(); m.Shots(args[1]); return 0;
            }
            bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            if (windows && !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            {
                try { ProcessStartInfo s = new ProcessStartInfo(Application.ExecutablePath); s.Verb = "runas"; s.UseShellExecute = true; Process.Start(s); return 0; }
                catch (Exception) { MessageBox.Show("Without administrator rights only Demo mode will work.", "LiteOn Studio"); }
            }
            Application.ThreadException += delegate(object o, ThreadExceptionEventArgs e) { MessageBox.Show(e.Exception.Message, "LiteOn Studio"); };
            Application.Run(new MainForm());
            return 0;
        }
    }
}
