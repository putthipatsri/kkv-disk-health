// KKV Disk Health - portable single-file disk health checker
// Read-only: SMART info, SMART self-tests, surface READ scan. Never writes to any disk.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace KKVDiskHealth
{
    // ---------------------------------------------------------------- theme
    static class T
    {
        public static float S = 1f;
        public static int P(float v) { return (int)Math.Round(v * S); }
        public static Color C(string h) { return ColorTranslator.FromHtml(h); }
        public static Color BG = C("#0F1116"), Side = C("#151820"), Card = C("#1C2029"), Card2 = C("#252A35"),
            Line = C("#2C323E"), Txt = C("#ECEFF4"), Sub = C("#8B93A3"), Acc = C("#5B8CFF"), Acc2 = C("#8B5CF6"),
            Cyan = C("#22D3EE"), Good = C("#34D399"), Warn = C("#FBBF24"), Bad = C("#F87171");
        public static string FN = "Leelawadee UI";
        public static Font F(float sz, FontStyle st) { return new Font(FN, sz, st); }
        public static Font F(float sz) { return F(sz, FontStyle.Regular); }
        public static Color Lv(string lv)
        {
            if (lv == "good") return Good; if (lv == "warn") return Warn; if (lv == "bad") return Bad; return Sub;
        }
        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }
        public static GraphicsPath RR(RectangleF r, float rad)
        {
            var p = new GraphicsPath(); float d = rad * 2;
            if (d > r.Height) d = r.Height; if (d > r.Width) d = r.Width; if (d < 1) d = 1;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
        public static void Hq(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }
        public static void Text(Graphics g, string s, Font f, Color c, Rectangle r, TextFormatFlags fl)
        {
            TextRenderer.DrawText(g, s, f, r, c, fl | TextFormatFlags.NoPrefix);
        }
        public static readonly TextFormatFlags L = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        public static readonly TextFormatFlags R = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        public static readonly TextFormatFlags Ctr = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
    }

    // ---------------------------------------------------------------- model
    class Row { public string Name, Val, Lv, Note; public Row(string n, string v, string l, string note) { Name = n; Val = v; Lv = l; Note = note; } }

    class DiskInfo
    {
        public int Num; public string Model, Bus, Dev, Type; public long Size; public bool Boot; public Health H; public bool Loading; public string Note;
        public string SizeText { get { return Size >= 1000L * 1000 * 1000 * 1000 ? (Size / 1e12).ToString("0.##") + " TB" : (Size / 1e9).ToString("0") + " GB"; } }
    }

    class Health
    {
        public string Raw, Model = "-", Serial = "-", FW = "-", WWN = "-", Cap = "-", Kind = "HDD", KindShort = "HDD", Hours = "-", Temp = "-",
            Life = "-", Written = "-", SelfTest = "-", LongMin = "-", Verdict = "good", VerdictText = "", Backup = "", Iface = "-";
        public int Score; public long HoursN;
        public List<Row> Rows = new List<Row>(), Ident = new List<Row>();

        static string M(string raw, string pat)
        {
            var m = Regex.Match(raw, pat, RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value.Trim() : "-";
        }
        static long N(string s)
        {
            var d = Regex.Replace(s ?? "", "[^\\d]", ""); long v; return long.TryParse(d, out v) ? v : 0;
        }
        static string Bytes(double b)
        {
            if (b >= 1e12) return (b / 1e12).ToString("0.0") + " TB";
            if (b >= 1e9) return (b / 1e9).ToString("0") + " GB";
            return (b / 1e6).ToString("0") + " MB";
        }

        public static Health Parse(string raw)
        {
            var h = new Health(); h.Raw = raw;
            h.Model = M(raw, @"^(?:Device Model|Model Number):\s+(.+)$");
            h.Serial = M(raw, @"^Serial Number:\s+(.+)$");
            h.FW = M(raw, @"^Firmware Version:\s+(.+)$");
            h.WWN = M(raw, @"^(?:LU WWN Device Id|IEEE OUI Identifier):\s+(.+)$");
            h.Cap = M(raw, @"^(?:User Capacity|Total NVM Capacity|Namespace 1 Size/Capacity):\s+(.+)$");
            h.LongMin = M(raw, @"Extended self-test routine\s+recommended polling time:\s+\(\s*(\d+)\)");
            int score = 100; double life = -1; long hours = 0; string temp = "-";

            if (Regex.IsMatch(raw, "NVMe Version"))
            {
                h.Kind = "NVMe SSD"; h.KindShort = "NVMe"; h.Iface = "NVMe " + M(raw, @"^NVMe Version:\s+(.+)$");
                string cw = M(raw, @"Critical Warning:\s+0x(\w+)");
                long spare = N(M(raw, @"Available Spare:\s+(\d+)%")), used = N(M(raw, @"Percentage Used:\s+(\d+)%"));
                long media = N(M(raw, @"Media and Data Integrity Errors:\s+([\d,]+)")), unsafeS = N(M(raw, @"Unsafe Shutdowns:\s+([\d,]+)"));
                long errlog = N(M(raw, @"Error Information Log Entries:\s+([\d,]+)"));
                hours = N(M(raw, @"Power On Hours:\s+([\d,]+)")); temp = M(raw, @"^Temperature:\s+(\d+)");
                h.Written = M(raw, @"Data Units Written:\s+[\d,]+\s+\[(.+?)\]");
                score = 100 - (int)used; life = 100 - used;
                if (cw != "00") score -= 50; if (media > 0) score -= 40; if (spare < 50) score -= 30;
                h.Rows.Add(new Row("คำเตือนวิกฤต", "0x" + cw, cw == "00" ? "good" : "bad", "Critical Warning — ต้องเป็น 0x00"));
                h.Rows.Add(new Row("อายุที่ใช้ไป", used + " %", used < 50 ? "good" : used < 90 ? "warn" : "bad", "Percentage Used — ยิ่งน้อยยิ่งดี"));
                h.Rows.Add(new Row("พื้นที่สำรอง", spare + " %", spare >= 50 ? "good" : "bad", "Available Spare"));
                h.Rows.Add(new Row("ข้อมูลเสีย", media.ToString(), media == 0 ? "good" : "bad", "Media and Data Integrity Errors — ต้องเป็น 0"));
                h.Rows.Add(new Row("ปิดเครื่องไม่ปกติ", unsafeS.ToString("N0"), unsafeS < 50 ? "good" : "warn", "Unsafe Shutdowns — มาก = ค้างหรือตัดไฟบ่อย"));
                h.Rows.Add(new Row("ข้อมูลที่เคยเขียน", h.Written, "info", "Data Units Written"));
                h.Rows.Add(new Row("Error log entries", errlog.ToString("N0"), "info", "ส่วนใหญ่เป็นคำสั่งที่ไม่รองรับ ไม่ใช่ความเสียหาย"));
            }
            else
            {
                bool ssd = Regex.IsMatch(raw, "Solid State Device");
                h.Kind = ssd ? "SATA SSD" : "HDD " + M(raw, @"^Rotation Rate:\s+(.+)$"); h.KindShort = ssd ? "SSD" : "HDD";
                h.Iface = M(raw, @"^SATA Version is:\s+(.+)$");
                var a = new Dictionary<int, long[]>();
                foreach (Match m in Regex.Matches(raw, @"^\s*(\d{1,3})\s+(\S+)\s+\S+\s+(\d{3})\s+(\d{3})\s+(\d{3})\s+\S+\s+(\d+)", RegexOptions.Multiline))
                    a[int.Parse(m.Groups[1].Value)] = new long[] { long.Parse(m.Groups[3].Value), long.Parse(m.Groups[6].Value) };
                Func<int, long> R = i => a.ContainsKey(i) ? a[i][1] : 0;
                long realloc = R(5), pend = R(197), unc = R(198) + R(187), crc = R(199), gs = R(191), lc = R(193), cyc = R(12);
                hours = R(9); temp = a.ContainsKey(194) ? R(194).ToString() : (a.ContainsKey(190) ? R(190).ToString() : "-");
                long errlog = N(M(raw, @"Device Error Count:\s+(\d+)"));
                var pu = Regex.Match(raw, @"(\d+)\s+\S+\s+Percentage Used Endurance Indicator");
                if (pu.Success) life = 100 - int.Parse(pu.Groups[1].Value);
                else if (ssd) foreach (int i in new[] { 231, 233, 177, 169, 202 }) if (a.ContainsKey(i)) { life = a[i][0]; break; }
                var ls = Regex.Match(raw, @"0x0\d\s+0x\w+\s+\d+\s+(\d+)\s+\S+\s+Logical Sectors Written");
                if (ls.Success) h.Written = Bytes(double.Parse(ls.Groups[1].Value) * 512);
                else if (a.ContainsKey(241)) { long w = R(241); h.Written = w > 100000000 ? Bytes(w * 512.0) : "~" + Bytes(w * 1073741824.0); }
                if (life >= 0) score = (int)Math.Min(100, life);
                score -= (int)Math.Min(40, realloc); score -= (int)Math.Min(50, pend * 10); score -= (int)Math.Min(50, unc * 10);
                score -= (int)Math.Min(10, errlog); if (gs > 100) score -= 5;
                if (hours > 20000) score -= 5; if (hours > 40000) score -= 10;
                h.Rows.Add(new Row("เซกเตอร์เสีย", realloc.ToString("N0"), realloc == 0 ? "good" : realloc <= 10 ? "warn" : "bad", "Reallocated Sectors — ต้องเป็น 0"));
                h.Rows.Add(new Row("เซกเตอร์รอตรวจ", pend.ToString("N0"), pend == 0 ? "good" : "bad", "Current Pending — ต้องเป็น 0"));
                h.Rows.Add(new Row("อ่านไม่ได้", unc.ToString("N0"), unc == 0 ? "good" : "bad", "Uncorrectable — ต้องเป็น 0"));
                h.Rows.Add(new Row("CRC error", crc.ToString("N0"), crc == 0 ? "good" : "warn", "มาก = สายหรือตัวแปลงมีปัญหา ไม่ใช่ตัวดิสก์"));
                h.Rows.Add(new Row("ประวัติ error", errlog.ToString("N0"), errlog == 0 ? "good" : "warn", "Error log — เคยอ่าน/เขียนผิดพลาด"));
                if (ssd)
                    h.Rows.Add(new Row("อายุคงเหลือ", life >= 0 ? life + " %" : "-", life < 0 ? "info" : life >= 90 ? "good" : life >= 50 ? "warn" : "bad", "SSD wear"));
                else
                {
                    h.Rows.Add(new Row("โดนกระแทก", gs.ToString("N0"), gs <= 100 ? "good" : "warn", "G-Sense — เคยตกหรือกระแทก"));
                    h.Rows.Add(new Row("หัวอ่านจอด", lc.ToString("N0"), lc < 300000 ? "good" : "warn", "Load Cycle — สเปกส่วนใหญ่ 300k–600k"));
                }
                h.Rows.Add(new Row("ข้อมูลที่เคยเขียน", h.Written, "info", "Total written"));
                h.Rows.Add(new Row("เปิดเครื่อง", cyc.ToString("N0") + " ครั้ง", "info", "Power Cycle Count"));
            }
            h.HoursN = hours;
            h.Hours = hours.ToString("N0") + " ชม.";
            h.Temp = temp == "-" ? "-" : temp + " °C";
            h.Life = life >= 0 ? life.ToString("0") + " %" : "-";

            var st = Regex.Match(raw, @"^#\s*1\s+(\S+\s+\S+)\s+(.+?)\s{2,}", RegexOptions.Multiline);
            if (!st.Success) st = Regex.Match(raw, @"^\s*0\s+(Short|Extended)\s+(.+?)\s{2,}", RegexOptions.Multiline);
            if (st.Success) h.SelfTest = st.Groups[1].Value.Replace(" offline", "") + " · " + st.Groups[2].Value.Trim();
            if (st.Success && !Regex.IsMatch(h.SelfTest, "without error|Abort|Interrupt")) score -= 30;

            h.Score = Math.Max(0, Math.Min(100, score));
            bool bad = h.Rows.Any(r => r.Lv == "bad");
            h.Verdict = bad || h.Score < 60 ? "bad" : h.Score < 90 ? "warn" : "good";
            h.VerdictText = h.Verdict == "good" ? "ดี ใช้งานได้" : h.Verdict == "warn" ? "ใช้ได้แต่ต้องระวัง" : "ไม่ควรใช้เก็บข้อมูล";
            h.Backup = h.Verdict == "good" ? "เหมาะเป็นดิสก์ backup" : h.Verdict == "warn" ? "ใช้เป็นสำเนาเสริมได้ ห้ามเป็นที่เดียว" : "ไม่ควรใช้ backup";

            // identity / fake check
            bool fwBad = h.FW == "-" || h.FW.Trim().Length <= 2;
            bool wwnBad = Regex.IsMatch(h.WWN, @"0?20202|^0+$") || (h.WWN == "-" && h.KindShort != "NVMe");
            bool notDb = Regex.IsMatch(raw, "Not in smartctl database");
            h.Ident.Add(new Row("รุ่น (Model)", h.Model, "info", "ต้องตรงกับฉลากบนดิสก์"));
            h.Ident.Add(new Row("ซีเรียล", h.Serial, "info", "ต้องตรงกับฉลาก (WD จะมี WD- นำหน้า, HGST ไม่มีรหัสวันที่)"));
            h.Ident.Add(new Row("เฟิร์มแวร์", h.FW, fwBad ? "bad" : "good", fwBad ? "ผิดปกติ — พบบ่อยในดิสก์ปลอม" : "รูปแบบปกติ"));
            h.Ident.Add(new Row("WWN / OUI", h.WWN, wwnBad ? "bad" : "good", wwnBad ? "ค่าหลอกหรือไม่มี — พบบ่อยในดิสก์ปลอม" : "ต้องตรงกับฉลาก"));
            h.Ident.Add(new Row("ความจุ", h.Cap, "info", "ความจุที่ดิสก์แจ้ง (ยังไม่ได้พิสูจน์ว่ามีจริง)"));
            h.Ident.Add(new Row("การเชื่อมต่อ", h.Iface, "info", ""));
            h.Ident.Add(new Row("ฐานข้อมูล smartctl", notDb ? "ไม่พบ" : "พบ", notDb ? "warn" : "good", notDb ? "ไม่อยู่ในฐานข้อมูล — ไม่ได้แปลว่าปลอม แต่ควรเช็กเพิ่ม" : "รุ่นนี้รู้จักในฐานข้อมูล"));
            return h;
        }
    }

    // ---------------------------------------------------------------- smartctl
    static class Smart
    {
        public static string Exe;
        public static void Extract()
        {
            string dir = Path.Combine(Path.GetTempPath(), "KKVDiskHealth"); Directory.CreateDirectory(dir);
            Exe = Path.Combine(dir, "smartctl-7.5.exe");
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("smartctl.exe"))
            {
                if (File.Exists(Exe) && new FileInfo(Exe).Length == s.Length) return;
                using (var f = File.Create(Exe)) s.CopyTo(f);
            }
        }
        public static string Run(string args) { return Run(args, 45000); }
        // never blocks forever: a hung USB bridge can freeze smartctl inside the kernel
        public static string Run(string args, int timeoutMs)
        {
            try
            {
                var psi = new ProcessStartInfo(Exe, args)
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                    CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8
                };
                var p = Process.Start(psi);
                var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    return "TIMEOUT ดิสก์ไม่ตอบสนอง (ค้าง) หลัง " + timeoutMs / 1000 + " วินาที";
                }
                p.WaitForExit(); string r = o.Result + e.Result; p.Dispose(); return r;
            }
            catch (Exception ex) { return "ERROR " + ex.Message; }
        }
        static string SdName(int n) { string s = ""; n++; while (n > 0) { n--; s = (char)('a' + n % 26) + s; n /= 26; } return "/dev/sd" + s; }
        public static List<DiskInfo> ListDisks()
        {
            // no "smartctl --scan": it opens every disk in turn, so one hung disk would block the whole list
            var list = new List<DiskInfo>();
            var bus = new Dictionary<int, string> { { 1, "SCSI" }, { 3, "ATA" }, { 7, "USB" }, { 8, "RAID" }, { 10, "SAS" }, { 11, "SATA" }, { 12, "SD" }, { 17, "NVMe" } };
            using (var q = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT Number,FriendlyName,BusType,Size,IsBoot,IsSystem FROM MSFT_Disk"))
                foreach (ManagementObject o in q.Get())
                {
                    var d = new DiskInfo();
                    d.Num = Convert.ToInt32(o["Number"]); d.Model = ("" + o["FriendlyName"]).Trim();
                    int b = Convert.ToInt32(o["BusType"]); d.Bus = bus.ContainsKey(b) ? bus[b] : "อื่น ๆ";
                    d.Size = Convert.ToInt64(o["Size"]); d.Boot = Convert.ToBoolean(o["IsBoot"]) || Convert.ToBoolean(o["IsSystem"]);
                    if (d.Bus != "SD") { d.Dev = SdName(d.Num); d.Type = d.Bus == "NVMe" ? "nvme" : d.Bus == "USB" ? "sat" : d.Bus == "SATA" || d.Bus == "ATA" ? "ata" : "auto"; }
                    list.Add(d);
                }
            return list.OrderBy(x => x.Num).ToList();
        }
        public static Health Read(DiskInfo d)
        {
            string r = Run("-d " + d.Type + " -x " + d.Dev);
            if (r.StartsWith("TIMEOUT")) { d.Note = "ดิสก์ไม่ตอบสนอง (ค้าง) — ถอดสายแล้วเสียบใหม่"; return null; }
            if (r.IndexOf("START OF INFORMATION SECTION", StringComparison.Ordinal) < 0 || !Regex.IsMatch(r, @"(?m)^Serial Number:")) { d.Note = null; return null; }
            d.Note = null; return Health.Parse(r);
        }
    }

    // ---------------------------------------------------------------- surface read scan
    class Scanner
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string n, uint a, uint s, IntPtr sa, uint c, uint f, IntPtr t);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetFilePointerEx(SafeFileHandle h, long d, out long n, uint m);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, IntPtr b, uint n, out uint r, IntPtr o);
        [DllImport("kernel32.dll")] static extern IntPtr VirtualAlloc(IntPtr a, UIntPtr s, uint t, uint p);
        [DllImport("kernel32.dll")] static extern bool VirtualFree(IntPtr a, UIntPtr s, uint t);

        public volatile bool Done, Cancel, Cancelled; public string Error;
        public long Pos, Size; public double Avg, Min = 1e9, Elapsed;
        public List<double> Samples = new List<double>(); public List<long> Errs = new List<long>(), Slow = new List<long>();
        public int Disk;

        public void Start(int disk, long size)
        {
            Disk = disk; Size = size;
            var th = new Thread(Run); th.IsBackground = true; th.Start();
        }
        void Run()
        {
            const int BS = 4 << 20;
            // GENERIC_READ + FILE_FLAG_NO_BUFFERING: read-only access, nothing is ever written
            var h = CreateFile(@"\\.\PhysicalDrive" + Disk, 0x80000000, 3, IntPtr.Zero, 3, 0x20000000, IntPtr.Zero);
            if (h.IsInvalid) { Error = "เปิดดิสก์ไม่ได้ (" + Marshal.GetLastWin32Error() + ")"; Done = true; return; }
            IntPtr buf = VirtualAlloc(IntPtr.Zero, (UIntPtr)BS, 0x3000, 4);
            var all = Stopwatch.StartNew(); var bucket = Stopwatch.StartNew(); long bb = 0; long bucketSize = Math.Max(BS, Size / 300);
            while (Pos < Size)
            {
                if (Cancel) { Cancelled = true; break; }
                uint len = (uint)Math.Min(BS, Size - Pos); len = len / 4096 * 4096; if (len == 0) break;
                long n; SetFilePointerEx(h, Pos, out n, 0);
                var t = Stopwatch.StartNew(); uint r;
                bool ok = ReadFile(h, buf, len, out r, IntPtr.Zero) && r == len;
                double ms = t.Elapsed.TotalMilliseconds;
                if (!ok) lock (Errs) Errs.Add(Pos); else if (ms > 1500) lock (Slow) Slow.Add(Pos);
                Pos += len; bb += len;
                if (bb >= bucketSize)
                {
                    double sp = bb / 1048576.0 / Math.Max(0.001, bucket.Elapsed.TotalSeconds);
                    lock (Samples) Samples.Add(sp); if (sp < Min) Min = sp; bb = 0; bucket.Restart();
                }
                Elapsed = all.Elapsed.TotalSeconds; Avg = Pos / 1048576.0 / Math.Max(0.001, Elapsed);
            }
            VirtualFree(buf, UIntPtr.Zero, 0x8000); h.Close(); Done = true;
        }
    }

    // ---------------------------------------------------------------- file-level tests on a volume (benchmark + fake-capacity check)
    // Writes ONLY new files into free space; existing files are never touched. Test files are deleted at the end.
    class FlashTest
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string n, uint a, uint s, IntPtr sa, uint c, uint f, IntPtr t);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetFilePointerEx(SafeFileHandle h, long d, out long n, uint m);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, IntPtr b, uint n, out uint r, IntPtr o);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(SafeFileHandle h, IntPtr b, uint n, out uint w, IntPtr o);
        [DllImport("kernel32.dll")] static extern IntPtr VirtualAlloc(IntPtr a, UIntPtr s, uint t, uint p);
        [DllImport("kernel32.dll")] static extern bool VirtualFree(IntPtr a, UIntPtr s, uint t);
        const uint GR = 0x80000000, GW = 0x40000000, NOBUF = 0x20000000, WT = 0x80000000;
        const int MB = 1 << 20;

        public bool Bench; public string Root, Dir;
        public volatile bool Done, Cancel, Cancelled; public string Error, Phase = "";
        public double Pct; public long Total, WrittenMB, VerifiedMB, BadMB, FirstBad = -1;
        public double WSpeed, RSpeed, SeqW, SeqR, RndW, RndR, IopsR, IopsW;
        public List<string> Log = new List<string>();
        IntPtr buf; long[] pat = new long[MB / 8], got = new long[MB / 8];

        public void Start(string root, bool bench)
        {
            Root = root; Bench = bench; Dir = Path.Combine(root, "KKV_TEST");
            var th = new Thread(Run); th.IsBackground = true; th.Start();
        }
        void L(string s) { lock (Log) Log.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + s); }
        void Run()
        {
            buf = VirtualAlloc(IntPtr.Zero, (UIntPtr)MB, 0x3000, 4);
            try { Directory.CreateDirectory(Dir); if (Bench) RunBench(); else RunFake(); }
            catch (Exception ex) { Error = ex.Message; L("ERROR " + ex.Message); }
            finally
            {
                try { foreach (var f in Directory.GetFiles(Dir, "*.kkv")) File.Delete(f); Directory.Delete(Dir); L("ลบไฟล์ทดสอบแล้ว"); } catch { }
                VirtualFree(buf, UIntPtr.Zero, 0x8000); Done = true;
            }
        }
        void Fill(long fileNo, long off)
        {
            ulong x = (ulong)(fileNo * 1000003 + off / MB + 1) * 0x9E3779B97F4A7C15UL;
            for (int i = 0; i < pat.Length; i++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; pat[i] = (long)x; }
            pat[0] = fileNo; pat[1] = off;   // self-describing header: catches wrap-around/aliasing fakes
            Marshal.Copy(pat, 0, buf, pat.Length);
        }
        SafeFileHandle Open(string f, bool write)
        {
            var h = write ? CreateFile(f, GR | GW, 0, IntPtr.Zero, 2, NOBUF | WT, IntPtr.Zero) : CreateFile(f, GR, 1, IntPtr.Zero, 3, NOBUF, IntPtr.Zero);
            if (h.IsInvalid) throw new IOException("เปิดไฟล์ไม่ได้ (" + Marshal.GetLastWin32Error() + ") " + f);
            return h;
        }

        void RunFake()
        {
            const long FILE = 1024L * MB;
            var di = new DriveInfo(Root);
            long free = di.AvailableFreeSpace - 64L * MB; if (free < 64L * MB) throw new IOException("พื้นที่ว่างน้อยเกินไป");
            Total = free / MB; L(string.Format("พื้นที่ว่าง {0:0.00} GB จากความจุ {1:0.00} GB — เขียนเต็มพื้นที่ว่างแล้วอ่านกลับ", free / 1e9, di.TotalSize / 1e9));
            var files = new List<KeyValuePair<string, long>>();
            Phase = "write"; var sw = Stopwatch.StartNew(); long done = 0; int no = 0;
            while (done < free && !Cancel)
            {
                long len = Math.Min(FILE, (free - done) / MB * MB); if (len <= 0) break;
                string f = Path.Combine(Dir, (no + 1).ToString("0000") + ".kkv");
                using (var h = Open(f, true))
                    for (long off = 0; off < len && !Cancel; off += MB)
                    {
                        Fill(no, off); uint w;
                        if (!WriteFile(h, buf, MB, out w, IntPtr.Zero) || w != MB) { L("เขียนไม่ได้ที่ " + (done / 1e9).ToString("0.00") + " GB (err " + Marshal.GetLastWin32Error() + ")"); len = off; break; }
                        done += MB; WrittenMB = done / MB; Pct = 50.0 * done / free; WSpeed = done / (double)MB / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                    }
                files.Add(new KeyValuePair<string, long>(f, len)); no++;
                if (len < FILE && done < free) break;
            }
            L(string.Format("เขียนแล้ว {0:0.00} GB  เฉลี่ย {1:0.0} MB/s", done / 1e9, WSpeed));
            if (Cancel) { Cancelled = true; return; }
            Phase = "verify"; sw.Restart(); long rd = 0;
            for (int i = 0; i < files.Count && !Cancel; i++)
            {
                using (var h = Open(files[i].Key, false))
                    for (long off = 0; off < files[i].Value && !Cancel; off += MB)
                    {
                        uint r; bool ok = ReadFile(h, buf, MB, out r, IntPtr.Zero) && r == MB;
                        if (ok) { Marshal.Copy(buf, got, 0, got.Length); Fill(i, off); for (int k = 0; k < got.Length; k++) if (got[k] != pat[k]) { ok = false; break; } }
                        if (ok) VerifiedMB++; else { BadMB++; if (FirstBad < 0) { FirstBad = rd; L("ข้อมูลเสีย/ไม่ตรง เริ่มที่ " + (rd / 1e9).ToString("0.00") + " GB"); } }
                        rd += MB; Pct = 50 + 50.0 * rd / Math.Max(1, done); RSpeed = rd / (double)MB / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                    }
            }
            if (Cancel) { Cancelled = true; return; }
            L(string.Format("อ่านกลับ {0:0.00} GB  เฉลี่ย {1:0.0} MB/s  ถูกต้อง {2} MB  เสีย {3} MB", rd / 1e9, RSpeed, VerifiedMB, BadMB));
        }

        void RunBench()
        {
            var di = new DriveInfo(Root);
            long size = Math.Min(1024L * MB, (di.AvailableFreeSpace / 4) / MB * MB); if (size < 64L * MB) throw new IOException("พื้นที่ว่างน้อยเกินไป");
            string f = Path.Combine(Dir, "bench.kkv"); Fill(0, 0);
            L("ไฟล์ทดสอบ " + size / MB + " MB");
            Phase = "seqw"; var sw = Stopwatch.StartNew();
            using (var h = Open(f, true)) for (long off = 0; off < size && !Cancel; off += MB) { uint w; if (!WriteFile(h, buf, MB, out w, IntPtr.Zero)) throw new IOException("เขียนไม่ได้"); Pct = 25.0 * off / size; }
            SeqW = size / (double)MB / sw.Elapsed.TotalSeconds; L("Seq write 1MB: " + SeqW.ToString("0.0") + " MB/s"); if (Cancel) { Cancelled = true; return; }
            Phase = "seqr"; sw.Restart();
            using (var h = Open(f, false)) for (long off = 0; off < size && !Cancel; off += MB) { uint r; ReadFile(h, buf, MB, out r, IntPtr.Zero); Pct = 25 + 25.0 * off / size; }
            SeqR = size / (double)MB / sw.Elapsed.TotalSeconds; L("Seq read 1MB: " + SeqR.ToString("0.0") + " MB/s"); if (Cancel) { Cancelled = true; return; }
            var rnd = new Random(7); long blocks = size / 4096;
            Phase = "rndr"; sw.Restart(); long n = 0;
            using (var h = Open(f, false)) while (sw.Elapsed.TotalSeconds < 8 && !Cancel) { long p; SetFilePointerEx(h, (long)(rnd.NextDouble() * blocks) * 4096, out p, 0); uint r; ReadFile(h, buf, 4096, out r, IntPtr.Zero); n++; Pct = 50 + 25 * sw.Elapsed.TotalSeconds / 8; }
            IopsR = n / sw.Elapsed.TotalSeconds; RndR = IopsR * 4096 / MB; L("4K random read: " + RndR.ToString("0.00") + " MB/s (" + IopsR.ToString("0") + " IOPS)"); if (Cancel) { Cancelled = true; return; }
            Phase = "rndw"; sw.Restart(); n = 0;
            using (var h = CreateFile(f, GR | GW, 0, IntPtr.Zero, 3, NOBUF | WT, IntPtr.Zero))
                while (sw.Elapsed.TotalSeconds < 8 && !Cancel) { long p; SetFilePointerEx(h, (long)(rnd.NextDouble() * blocks) * 4096, out p, 0); uint w; WriteFile(h, buf, 4096, out w, IntPtr.Zero); n++; Pct = 75 + 25 * sw.Elapsed.TotalSeconds / 8; }
            IopsW = n / sw.Elapsed.TotalSeconds; RndW = IopsW * 4096 / MB; L("4K random write: " + RndW.ToString("0.00") + " MB/s (" + IopsW.ToString("0") + " IOPS)");
            if (Cancel) Cancelled = true;
        }

        // drive letter of the largest lettered partition on a physical disk, or null
        public static string RootOf(int disk)
        {
            string best = null; long bs = -1;
            try
            {
                using (var q = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DriveLetter,Size FROM MSFT_Partition WHERE DiskNumber=" + disk))
                    foreach (ManagementObject o in q.Get())
                    {
                        char c = Convert.ToChar(o["DriveLetter"]); long s = Convert.ToInt64(o["Size"]);
                        if (c != '\0' && s > bs) { bs = s; best = c + @":\"; }
                    }
            }
            catch { }
            return best;
        }
    }

    // ---------------------------------------------------------------- controls
    class DB : Control
    {
        public DB()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        }
        protected Color PB { get { return Parent != null ? Parent.BackColor : T.BG; } }
    }

    class CardPanel : Panel
    {
        public Color Fill = T.Card; public int Radius = 16;
        public CardPanel() { DoubleBuffered = true; SetStyle(ControlStyles.ResizeRedraw, true); BackColor = T.Card; }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics; T.Hq(g); g.Clear(Parent != null ? Parent.BackColor : T.BG);
            using (var p = T.RR(new RectangleF(0, 0, Width - 1, Height - 1), T.P(Radius))) using (var b = new SolidBrush(Fill)) g.FillPath(b, p);
        }
    }

    class RBtn : DB
    {
        public Color Base = T.Card2, Fore = T.Txt; public bool Primary, IsTab, Toggled; bool hover, down;
        public RBtn(string text) { Text = text; Font = T.F(10f, FontStyle.Bold); Cursor = Cursors.Hand; Height = T.P(42); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Hq(g); g.Clear(PB);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color c = IsTab ? (Toggled ? T.Card2 : PB) : Base;
            if (!Enabled) c = T.Mix(c, T.BG, 0.55f); else if (down) c = T.Mix(c, Color.Black, 0.15f); else if (hover) c = T.Mix(c, Color.White, 0.07f);
            float rad = Math.Min(T.P(12), Height / 2f);
            using (var p = T.RR(r, rad))
            {
                if (Primary && Enabled && Width > 4)
                {
                    Color a1 = hover ? T.Mix(T.Acc, Color.White, 0.12f) : T.Acc, a2 = hover ? T.Mix(T.Acc2, Color.White, 0.12f) : T.Acc2;
                    using (var lg = new LinearGradientBrush(r, a1, a2, LinearGradientMode.Horizontal)) g.FillPath(lg, p);
                }
                else using (var b = new SolidBrush(c)) g.FillPath(b, p);
                if (IsTab && Toggled) using (var pen = new Pen(T.Line, 1)) g.DrawPath(pen, p);
            }
            Color fc = !Enabled ? T.Mix(Fore, T.BG, 0.55f) : (IsTab && !Toggled ? T.Sub : Fore);
            T.Text(g, Text, Font, fc, Rectangle.Round(r), T.Ctr);
            if (IsTab && Toggled) using (var b = new SolidBrush(T.Acc)) g.FillRectangle(b, Width / 2f - T.P(14), Height - T.P(4), T.P(28), T.P(3));
        }
    }

    class Gauge : DB
    {
        public int Score = -1; public string Verdict = "เลือกดิสก์"; public Color Col = T.Acc; float anim; System.Windows.Forms.Timer tm;
        public Gauge()
        {
            tm = new System.Windows.Forms.Timer(); tm.Interval = 15;
            tm.Tick += (s, e) =>
            {
                float target = Score < 0 ? 0 : Score; anim += (target - anim) * 0.14f;
                if (Math.Abs(target - anim) < 0.3f) { anim = target; tm.Stop(); }
                Invalidate();
            };
        }
        public void Set(int score, string verdict, Color col) { Score = score; Verdict = verdict; Col = col; if (score < 0) anim = 0; tm.Start(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Hq(g); g.Clear(PB);
            float th = T.P(14), sz = Math.Min(Width - T.P(30), Height - T.P(44));
            var r = new RectangleF((Width - sz) / 2, T.P(14), sz, sz);
            using (var p = new Pen(T.Line, th) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(p, r, 135, 270);
            if (Score >= 0)
            {
                float sweep = Math.Max(0.5f, 270 * anim / 100f);
                using (var glow = new Pen(Color.FromArgb(40, Col), th + T.P(10)) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(glow, r, 135, sweep);
                using (var p = new Pen(Col, th) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(p, r, 135, sweep);
                var rc = Rectangle.Round(new RectangleF(r.X, r.Y + sz * 0.30f, sz, sz * 0.28f));
                T.Text(g, ((int)Math.Round(anim)) + "%", T.F(30f, FontStyle.Bold), T.Txt, rc, T.Ctr);
                T.Text(g, "คะแนนสุขภาพ", T.F(9f), T.Sub, new Rectangle((int)r.X, rc.Bottom, (int)sz, T.P(22)), T.Ctr);
            }
            else T.Text(g, "—", T.F(30f, FontStyle.Bold), T.Line, Rectangle.Round(r), T.Ctr);
            var pr = new Rectangle(0, (int)(r.Bottom - T.P(10)), Width, T.P(30));
            T.Text(g, Verdict, T.F(11.5f, FontStyle.Bold), Score >= 0 ? Col : T.Sub, pr, T.Ctr);
        }
    }

    class Tile : DB
    {
        public string Title = "", Value = "-", Sub = ""; public Color Acc = T.Acc;
        public void Set(string v, string sub, Color acc) { Value = v; Sub = sub; Acc = acc; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Hq(g); g.Clear(PB);
            var r = new RectangleF(0, 0, Width - 1, Height - 1);
            using (var p = T.RR(r, T.P(14))) using (var b = new SolidBrush(T.Card)) g.FillPath(b, p);
            using (var b = new SolidBrush(Acc)) g.FillEllipse(b, T.P(16), T.P(18), T.P(8), T.P(8));
            T.Text(g, Title, T.F(9f), T.Sub, new Rectangle(T.P(30), T.P(10), Width - T.P(40), T.P(24)), T.L);
            T.Text(g, Value, T.F(15f, FontStyle.Bold), T.Txt, new Rectangle(T.P(14), T.P(34), Width - T.P(24), T.P(36)), T.L);
            T.Text(g, Sub, T.F(8.5f), T.Sub, new Rectangle(T.P(15), Height - T.P(30), Width - T.P(24), T.P(22)), T.L);
        }
    }

    class Chips : DB
    {
        public List<KeyValuePair<string, Color>> Items = new List<KeyValuePair<string, Color>>();
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Hq(g); g.Clear(PB); int x = 0; var f = T.F(9f, FontStyle.Bold);
            foreach (var it in Items)
            {
                int w = TextRenderer.MeasureText(it.Key, f).Width + T.P(22);
                var r = new RectangleF(x, 1, w, Height - 2);
                using (var p = T.RR(r, (Height - 2) / 2f)) using (var b = new SolidBrush(T.Mix(it.Value, T.BG, 0.82f))) g.FillPath(b, p);
                T.Text(g, it.Key, f, it.Value, Rectangle.Round(r), T.Ctr); x += w + T.P(8);
            }
        }
    }

    class DiskCard : DB
    {
        public DiskInfo D; public bool Sel; bool hover;
        public DiskCard(DiskInfo d) { D = d; Height = T.P(80); Cursor = Cursors.Hand; Margin = new Padding(0, 0, 0, T.P(10)); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Hq(g); g.Clear(PB);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color fill = Sel ? T.Card2 : hover ? T.Mix(T.Card, Color.White, 0.04f) : T.Card;
            using (var p = T.RR(r, T.P(14)))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, p);
                if (Sel) using (var pen = new Pen(T.Mix(T.Acc, T.BG, 0.35f), 1.5f)) g.DrawPath(pen, p);
            }
            string kind = D.H != null ? D.H.KindShort : (D.Bus == "NVMe" ? "NVMe" : "?");
            Color kc = kind == "NVMe" ? T.Acc2 : kind == "SSD" ? T.Acc : kind == "HDD" ? T.Cyan : T.Sub;
            var br = new RectangleF(T.P(14), (Height - T.P(46)) / 2f, T.P(46), T.P(46));
            using (var p = T.RR(br, T.P(12))) using (var b = new SolidBrush(T.Mix(kc, T.BG, 0.8f))) g.FillPath(b, p);
            T.Text(g, kind, T.F(kind.Length > 3 ? 8f : 9.5f, FontStyle.Bold), kc, Rectangle.Round(br), T.Ctr);
            int x = T.P(72), pillW = T.P(62);
            string title = D.H != null && D.H.Model != "-" ? D.H.Model : D.Model;
            T.Text(g, title, T.F(10.5f, FontStyle.Bold), T.Txt, new Rectangle(x, T.P(14), Width - x - pillW - T.P(18), T.P(26)), T.L);
            string sub = "#" + D.Num + "  •  " + D.Bus + "  •  " + D.SizeText + (D.Boot ? "  •  ระบบ" : "");
            T.Text(g, sub, T.F(8.8f), D.Bus == "USB" ? T.Mix(T.Acc, T.Txt, 0.3f) : T.Sub, new Rectangle(x, T.P(40), Width - x - pillW - T.P(18), T.P(24)), T.L);
            var pr = new RectangleF(Width - pillW - T.P(14), (Height - T.P(30)) / 2f, pillW, T.P(30));
            Color pc = D.H != null ? T.Lv(D.H.Verdict) : T.Sub;
            string pt = D.H != null ? D.H.Score + "%" : D.Dev == null ? "N/A" : "···";
            using (var p = T.RR(pr, T.P(15))) using (var b = new SolidBrush(T.Mix(pc, T.BG, 0.8f))) g.FillPath(b, p);
            T.Text(g, pt, T.F(10f, FontStyle.Bold), pc, Rectangle.Round(pr), T.Ctr);
        }
    }

    class RowView : DB
    {
        public List<Row> Rows = new List<Row>(); public string Empty = "เลือกดิสก์ทางซ้ายเพื่อดูข้อมูล";
        public void SetRows(List<Row> rows) { Rows = rows ?? new List<Row>(); Height = Math.Max(T.P(80), Rows.Count * T.P(58) + T.P(6)); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Hq(g); g.Clear(PB);
            if (Rows.Count == 0) { T.Text(g, Empty, T.F(10.5f), T.Sub, new Rectangle(0, 0, Width, Height), T.Ctr); return; }
            int rh = T.P(58);
            for (int i = 0; i < Rows.Count; i++)
            {
                var row = Rows[i]; int y = i * rh; Color lc = T.Lv(row.Lv);
                if (i > 0) using (var pen = new Pen(T.Line)) g.DrawLine(pen, T.P(12), y, Width - T.P(12), y);
                using (var b = new SolidBrush(T.Mix(lc, T.BG, row.Lv == "info" ? 0.7f : 0.15f))) g.FillEllipse(b, T.P(18), y + rh / 2 - T.P(5), T.P(10), T.P(10));
                int vw = Math.Min(T.P(300), Width / 2);
                T.Text(g, row.Name, T.F(10.5f, FontStyle.Bold), T.Txt, new Rectangle(T.P(42), y + T.P(6), Width - vw - T.P(60), T.P(26)), T.L);
                T.Text(g, row.Note, T.F(8.5f), T.Sub, new Rectangle(T.P(42), y + T.P(30), Width - vw - T.P(60), T.P(22)), T.L);
                Color vc = row.Lv == "warn" || row.Lv == "bad" ? lc : T.Txt;
                T.Text(g, row.Val, T.F(12f, FontStyle.Bold), vc, new Rectangle(Width - vw - T.P(20), y, vw, rh), T.R);
            }
        }
    }

    class SpeedGraph : DB
    {
        public Scanner Sc;
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Hq(g); g.Clear(PB);
            int L = T.P(64), Tp = T.P(64), Rt = T.P(22), Bt = T.P(36); int pw = Width - L - Rt, ph = Height - Tp - Bt;
            if (pw < 10 || ph < 10) return;
            if (Sc == null)
            {
                T.Text(g, "ยังไม่ได้สแกน", T.F(13f, FontStyle.Bold), T.Txt, new Rectangle(0, Height / 2 - T.P(40), Width, T.P(34)), T.Ctr);
                T.Text(g, "กด \"สแกนผิวดิสก์\" หรือ \"ทดสอบละเอียด\" เพื่ออ่านทุกเซกเตอร์ — อ่านอย่างเดียว ไม่ลบข้อมูล", T.F(9.5f), T.Sub, new Rectangle(0, Height / 2, Width, T.P(26)), T.Ctr);
                return;
            }
            double[] s; lock (Sc.Samples) s = Sc.Samples.ToArray();
            long[] errs, slow; lock (Sc.Errs) errs = Sc.Errs.ToArray(); lock (Sc.Slow) slow = Sc.Slow.ToArray();
            double max = 50; foreach (var v in s) if (v > max) max = v; max = Math.Ceiling(max / 50) * 50;
            using (var pen = new Pen(T.Line))
                for (int i = 0; i <= 4; i++)
                {
                    float y = Tp + ph - ph * i / 4f; g.DrawLine(pen, L, y, L + pw, y);
                    T.Text(g, (max * i / 4).ToString("0"), T.F(8f), T.Sub, new Rectangle(0, (int)y - T.P(10), L - T.P(10), T.P(20)), T.R);
                }
            T.Text(g, "MB/s", T.F(8f), T.Sub, new Rectangle(0, Tp - T.P(30), L - T.P(10), T.P(20)), T.R);
            T.Text(g, "เริ่มดิสก์", T.F(8f), T.Sub, new Rectangle(L, Tp + ph + T.P(6), T.P(120), T.P(22)), T.L);
            T.Text(g, "ท้ายดิสก์", T.F(8f), T.Sub, new Rectangle(L + pw - T.P(120), Tp + ph + T.P(6), T.P(120), T.P(22)), T.R);
            if (s.Length > 1)
            {
                int n = Math.Max(300, s.Length); var pts = new List<PointF>();
                for (int i = 0; i < s.Length; i++) pts.Add(new PointF(L + pw * i / (float)n, (float)(Tp + ph - ph * Math.Min(s[i], max) / max)));
                var area = new List<PointF>(pts); area.Add(new PointF(pts[pts.Count - 1].X, Tp + ph)); area.Add(new PointF(L, Tp + ph));
                using (var lg = new LinearGradientBrush(new RectangleF(L, Tp, pw, ph), Color.FromArgb(90, T.Acc), Color.FromArgb(0, T.Acc), LinearGradientMode.Vertical))
                    g.FillPolygon(lg, area.ToArray());
                using (var pen = new Pen(T.Acc, T.P(2)) { LineJoin = LineJoin.Round }) g.DrawLines(pen, pts.ToArray());
            }
            using (var pen = new Pen(Color.FromArgb(160, T.Warn), 1)) foreach (var p in slow) { float x = L + pw * (float)(p / (double)Sc.Size); g.DrawLine(pen, x, Tp, x, Tp + ph); }
            using (var pen = new Pen(T.Bad, 2)) foreach (var p in errs) { float x = L + pw * (float)(p / (double)Sc.Size); g.DrawLine(pen, x, Tp, x, Tp + ph); }
            // stat chips
            var items = new[] {
                new KeyValuePair<string,Color>(string.Format("อ่านแล้ว {0:0.0}%", 100.0 * Sc.Pos / Sc.Size), T.Acc),
                new KeyValuePair<string,Color>(string.Format("เฉลี่ย {0:0} MB/s", Sc.Avg), T.Cyan),
                new KeyValuePair<string,Color>(string.Format("ต่ำสุด {0:0} MB/s", Sc.Min > 1e8 ? 0 : Sc.Min), T.Sub),
                new KeyValuePair<string,Color>("จุดช้า " + slow.Length, slow.Length > 0 ? T.Warn : T.Good),
                new KeyValuePair<string,Color>("อ่านไม่ได้ " + errs.Length, errs.Length > 0 ? T.Bad : T.Good) };
            int x0 = L; var f = T.F(9f, FontStyle.Bold);
            foreach (var it in items)
            {
                int w = TextRenderer.MeasureText(it.Key, f).Width + T.P(22); var r = new RectangleF(x0, T.P(14), w, T.P(28));
                using (var p = T.RR(r, T.P(14))) using (var b = new SolidBrush(T.Mix(it.Value, T.BG, 0.82f))) g.FillPath(b, p);
                T.Text(g, it.Key, f, it.Value, Rectangle.Round(r), T.Ctr); x0 += w + T.P(8);
            }
        }
    }

    class ProgLine : DB
    {
        public float Value;
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Hq(g); g.Clear(PB);
            var r = new RectangleF(0, 0, Width - 1, Height - 1);
            using (var p = T.RR(r, Height / 2f)) using (var b = new SolidBrush(T.Line)) g.FillPath(b, p);
            float w = (Width - 1) * Math.Max(0, Math.Min(100, Value)) / 100f;
            if (w > Height)
                using (var p = T.RR(new RectangleF(0, 0, w, Height - 1), Height / 2f))
                using (var lg = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), T.Acc, T.Acc2, LinearGradientMode.Horizontal)) g.FillPath(lg, p);
        }
    }

    // ---------------------------------------------------------------- themed dialog (replaces MessageBox)
    class Dlg : Form
    {
        string cap, msg; MessageBoxIcon ico; Color ac; string glyph;
        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; } } // drop shadow

        public static DialogResult Show(string text, string caption) { return Show(text, caption, MessageBoxButtons.OK, MessageBoxIcon.Information); }
        public static DialogResult Show(string text, string caption, MessageBoxButtons b, MessageBoxIcon i)
        {
            using (var d = new Dlg(text, caption, b, i))
            {
                var o = Form.ActiveForm;
                if (o != null && !(o is Dlg)) return d.ShowDialog(o);
                d.StartPosition = FormStartPosition.CenterScreen; return d.ShowDialog();
            }
        }

        Dlg(string text, string caption, MessageBoxButtons b, MessageBoxIcon i)
        {
            cap = caption; msg = (text ?? "").Replace("\r\n", "\n"); ico = i;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.CenterParent;
            BackColor = T.Card; ForeColor = T.Txt; Font = T.F(10f); DoubleBuffered = true; KeyPreview = true; Text = caption;
            if (i == MessageBoxIcon.Warning) { ac = T.Warn; glyph = "!"; }
            else if (i == MessageBoxIcon.Error) { ac = T.Bad; glyph = "✕"; }
            else if (i == MessageBoxIcon.Question) { ac = T.Acc; glyph = "?"; }
            else { ac = T.Good; glyph = "✓"; }

            int W = T.P(520), pad = T.P(28), tx = pad + T.P(58);
            var mf = T.F(10.5f);
            var sz = TextRenderer.MeasureText(msg, mf, new Size(W - tx - pad, 10000), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            int msgH = Math.Min(sz.Height, T.P(460));
            int H = pad + T.P(34) + T.P(10) + msgH + T.P(28) + T.P(46) + pad;
            ClientSize = new Size(W, H);

            var btns = new List<RBtn>();
            if (b == MessageBoxButtons.YesNo)
            {
                btns.Add(Btn("ยกเลิก", DialogResult.No, false)); btns.Add(Btn("ตกลง เริ่มเลย", DialogResult.Yes, true));
                if (i != MessageBoxIcon.Question) btns[1].Text = "ตกลง";
                CancelButtonResult = DialogResult.No; OkResult = DialogResult.Yes;
            }
            else { btns.Add(Btn("ตกลง", DialogResult.OK, true)); CancelButtonResult = DialogResult.OK; OkResult = DialogResult.OK; }
            int bx = W - pad;
            for (int k = btns.Count - 1; k >= 0; k--)
            {
                var bt = btns[k]; int bw = Math.Max(T.P(110), TextRenderer.MeasureText(bt.Text, bt.Font).Width + T.P(44));
                bx -= bw; bt.SetBounds(bx, H - pad - T.P(46), bw, T.P(46)); bx -= T.P(10); Controls.Add(bt);
            }
            if (msgH < sz.Height)  // very long text: scrollable box
            {
                var tb = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = T.Card, ForeColor = T.Txt, Font = mf, Text = msg.Replace("\n", "\r\n") };
                tb.SetBounds(tx, pad + T.P(44), W - tx - pad, msgH); Controls.Add(tb); msg = "";
            }
            MouseDown += Drag;
            Load += (s, e) => { Opacity = 0; var t = new System.Windows.Forms.Timer { Interval = 15 }; t.Tick += (a, c) => { Opacity = Math.Min(1, Opacity + 0.12); if (Opacity >= 1) t.Dispose(); }; t.Start(); };
        }
        DialogResult CancelButtonResult, OkResult;
        RBtn Btn(string t, DialogResult r, bool primary)
        {
            var b = new RBtn(t) { Primary = primary, Base = T.Card2, Font = T.F(10f, FontStyle.Bold) };
            b.BackColor = T.Card; b.Click += (s, e) => { DialogResult = r; Close(); }; return b;
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { DialogResult = CancelButtonResult; Close(); }
            else if (e.KeyCode == Keys.Enter) { DialogResult = OkResult; Close(); }
            base.OnKeyDown(e);
        }
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        void Drag(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) { ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); } }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            using (var p = T.RR(new RectangleF(0, 0, Width, Height), T.P(18))) Region = new Region(p);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; T.Hq(g); int pad = T.P(28), tx = pad + T.P(58);
            using (var p = T.RR(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), T.P(18))) using (var pen = new Pen(T.Line, 1.5f)) g.DrawPath(pen, p);
            using (var lg = new LinearGradientBrush(new Rectangle(0, 0, Width, T.P(4)), ac, T.Mix(ac, T.Acc2, 0.6f), LinearGradientMode.Horizontal))
                g.FillRectangle(lg, T.P(18), 0, Width - T.P(36), T.P(3));
            var ir = new Rectangle(pad, pad, T.P(44), T.P(44));
            using (var b = new SolidBrush(Color.FromArgb(40, ac))) g.FillEllipse(b, ir);
            using (var pen = new Pen(ac, T.P(2))) g.DrawEllipse(pen, Rectangle.Inflate(ir, -T.P(1), -T.P(1)));
            T.Text(g, glyph, T.F(15f, FontStyle.Bold), ac, ir, T.Ctr);
            T.Text(g, cap, T.F(13f, FontStyle.Bold), T.Txt, new Rectangle(tx, pad, Width - tx - pad, T.P(34)), T.L);
            if (msg != "")
                TextRenderer.DrawText(g, msg, T.F(10.5f), new Rectangle(tx, pad + T.P(44), Width - tx - pad, Height - pad - T.P(44) - T.P(46) - pad), T.Mix(T.Txt, T.Sub, 0.25f), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }

    // ---------------------------------------------------------------- dark context menu
    class DarkColors : ProfessionalColorTable
    {
        public override Color MenuItemSelected { get { return T.Mix(T.Card2, T.Acc, 0.25f); } }
        public override Color MenuItemBorder { get { return T.Mix(T.Card2, T.Acc, 0.45f); } }
        public override Color MenuBorder { get { return T.Line; } }
        public override Color ToolStripDropDownBackground { get { return T.Card; } }
        public override Color ImageMarginGradientBegin { get { return T.Card; } }
        public override Color ImageMarginGradientMiddle { get { return T.Card; } }
        public override Color ImageMarginGradientEnd { get { return T.Card; } }
        public override Color SeparatorDark { get { return T.Line; } }
        public override Color SeparatorLight { get { return T.Card; } }
    }
    class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = true; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? T.Mix(T.Sub, T.Card, 0.4f) : e.Item.Tag as string == "danger" ? T.Bad : e.Item.Tag as string == "ok" ? T.Good : T.Txt;
            base.OnRenderItemText(e);
        }
    }

    // ---------------------------------------------------------------- main form
    class MainForm : Form
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);

        Panel side, main; FlowLayoutPanel list; Label lTitle, lSub, lDisks, lFoot, lModel, lStatus; RBtn bRefresh, bSave, bOpen, bUpd;
        Chips chips; CardPanel gaugeCard, content, actions; Gauge gauge; Tile tHours, tTemp, tLife, tWritten, tTest, tSerial;
        RBtn tabSum, tabScan, tabId, tabRaw, bFull, bScan, bShort, bLong, bStop, bEject, bBench, bFake; ProgLine prog; FlashTest ft;
        Panel hostSum, hostId; RowView vSum, vId; SpeedGraph graph; TextBox raw;
        System.Windows.Forms.Timer timer;
        List<DiskInfo> disks = new List<DiskInfo>(); DiskInfo sel; Health cur;
        // test state
        string testKind; DiskInfo testDisk; Scanner scan; bool full; Health fullBefore; int fullStep;
        string reportDir;

        public MainForm()
        {
            using (var g = CreateGraphics()) T.S = g.DpiX / 96f;
            Text = "KKV Disk Health"; BackColor = T.BG; ForeColor = T.Txt; Font = T.F(10f);
            Size = new Size(T.P(1440), T.P(900)); MinimumSize = new Size(T.P(1240), T.P(780)); StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            reportDir = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "KKV-Reports");
            try { Directory.CreateDirectory(reportDir); File.WriteAllText(Path.Combine(reportDir, ".w"), ""); File.Delete(Path.Combine(reportDir, ".w")); }
            catch { reportDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KKV-Reports"); Directory.CreateDirectory(reportDir); }
            Build();
            timer = new System.Windows.Forms.Timer(); timer.Interval = 1000; timer.Tick += Tick;
            Shown += (s, e) => { LoadDisks(); CheckUpdate(false); };
            Resize += (s, e) => DoLayout();
            FormClosing += (s, e) =>
            {
                if (Busy && Dlg.Show("กำลังทดสอบอยู่ ปิดโปรแกรมเลยไหม?\n(Self-test ในตัวดิสก์จะทำต่อเอง แต่การสแกนจะหยุด)", "KKV Disk Health", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) e.Cancel = true;
            };
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int v = 1; DwmSetWindowAttribute(Handle, 20, ref v, 4); int c = 0x00161110; DwmSetWindowAttribute(Handle, 35, ref c, 4); } catch { }
        }
        bool Busy { get { return testKind != null || (scan != null && !scan.Done) || (ft != null && !ft.Done); } }

        Label Lbl(string t, float sz, Color c, FontStyle st, Color bg)
        {
            var l = new Label { Text = t, Font = T.F(sz, st), ForeColor = c, BackColor = bg, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            return l;
        }

        void Build()
        {
            side = new Panel { BackColor = T.Side }; main = new Panel { BackColor = T.BG };
            Controls.Add(main); Controls.Add(side);
            lTitle = Lbl("KKV Disk Health", 17f, T.Txt, FontStyle.Bold, T.Side);
            lTitle.Cursor = Cursors.Hand; lTitle.Click += (s, e) => { if (!Busy) CheckUpdate(true); };
            new ToolTip().SetToolTip(lTitle, "v" + Updater.Version + " — คลิกเพื่อเช็คอัปเดต");
            lSub = Lbl("HDD · SSD · NVMe · USB แฟลช · SD card", 9f, T.Sub, FontStyle.Regular, T.Side);
            lDisks = Lbl("ดิสก์ทั้งหมด", 10.5f, T.Txt, FontStyle.Bold, T.Side);
            bRefresh = new RBtn("⟳  รีเฟรช") { Font = T.F(9f, FontStyle.Bold) }; bRefresh.Click += (s, e) => { if (!Busy) LoadDisks(); };
            list = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = T.Side };
            list.Resize += (s, e) => { foreach (Control c in list.Controls) c.Width = list.ClientSize.Width - T.P(2); };
            lFoot = Lbl("🔒 ไม่ลบข้อมูลเดิม — เทสเขียนใช้แค่พื้นที่ว่าง\nKKV Disk Health v" + Updater.Version + "  •  smartctl 7.5 (GPL)", 8f, T.Sub, FontStyle.Regular, T.Side);
            side.Controls.AddRange(new Control[] { lTitle, lSub, lDisks, bRefresh, list, lFoot });

            lModel = Lbl("เลือกดิสก์ทางซ้าย", 19f, T.Txt, FontStyle.Bold, T.BG);
            chips = new Chips();
            bSave = new RBtn("บันทึกรายงาน") { Font = T.F(9f, FontStyle.Bold) }; bSave.Click += (s, e) => SaveReport(false);
            bOpen = new RBtn("โฟลเดอร์รายงาน") { Font = T.F(9f, FontStyle.Bold) }; bOpen.Click += (s, e) => Process.Start("explorer.exe", reportDir);
            bUpd = new RBtn("⟳  เช็คอัปเดต") { Font = T.F(9f, FontStyle.Bold) }; bUpd.Click += (s, e) => { if (!Busy) CheckUpdate(true); };
            gaugeCard = new CardPanel(); gauge = new Gauge(); gaugeCard.Controls.Add(gauge);
            tHours = new Tile { Title = "ชั่วโมงใช้งาน" }; tTemp = new Tile { Title = "อุณหภูมิ" }; tLife = new Tile { Title = "อายุคงเหลือ / สภาพ" };
            tWritten = new Tile { Title = "ข้อมูลที่เคยเขียน" }; tTest = new Tile { Title = "Self-test ล่าสุด" }; tSerial = new Tile { Title = "ซีเรียล / เฟิร์มแวร์" };
            tabSum = new RBtn("ค่าสำคัญ") { IsTab = true, Toggled = true }; tabScan = new RBtn("สแกนผิวดิสก์") { IsTab = true };
            tabId = new RBtn("ตรวจของแท้") { IsTab = true }; tabRaw = new RBtn("ข้อมูลดิบ") { IsTab = true };
            tabSum.Click += (s, e) => ShowTab(0); tabScan.Click += (s, e) => ShowTab(1); tabId.Click += (s, e) => ShowTab(2); tabRaw.Click += (s, e) => ShowTab(3);
            content = new CardPanel { Padding = new Padding(T.P(10)) };
            hostSum = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = T.Card }; vSum = new RowView(); hostSum.Controls.Add(vSum);
            hostId = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = T.Card, Visible = false }; vId = new RowView(); hostId.Controls.Add(vId);
            hostSum.Resize += (s, e) => vSum.Width = hostSum.ClientSize.Width; hostId.Resize += (s, e) => vId.Width = hostId.ClientSize.Width;
            graph = new SpeedGraph { Dock = DockStyle.Fill, Visible = false };
            raw = new TextBox { Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, ReadOnly = true, Dock = DockStyle.Fill, BackColor = T.Card, ForeColor = C("#C9D1D9"), BorderStyle = BorderStyle.None, Font = new Font("Consolas", 9.5f), Visible = false };
            content.Controls.AddRange(new Control[] { hostSum, graph, hostId, raw });
            actions = new CardPanel();
            bFull = new RBtn("★  ทดสอบละเอียด") { Primary = true, Font = T.F(10.5f, FontStyle.Bold) };
            bScan = new RBtn("สแกนผิวดิสก์"); bShort = new RBtn("Short test"); bLong = new RBtn("Extended test"); bStop = new RBtn("หยุด") { Base = C("#4A2329"), Fore = C("#FFB4B4") };
            bEject = new RBtn("⏏  ถอดอุปกรณ์") { Base = C("#1E3A2F"), Fore = C("#9BF0C4"), Font = T.F(9.5f, FontStyle.Bold) };
            bEject.Click += (s, e) => DoEject();
            bBench = new RBtn("⚡  วัดความเร็ว"); bFake = new RBtn("🔍  ทดสอบความจุจริง (ของปลอม)");
            bBench.Base = T.Card2; bFake.Base = T.Card2; bBench.Click += (s, e) => StartFlash(true); bFake.Click += (s, e) => StartFlash(false);
            foreach (var b in new[] { bScan, bShort, bLong, bStop }) b.Base = b == bStop ? b.Base : T.Card2;
            bFull.Click += (s, e) => StartFull(); bScan.Click += (s, e) => StartScanAsk(); bShort.Click += (s, e) => StartTest("short");
            bLong.Click += (s, e) => StartTest("long"); bStop.Click += (s, e) => StopAll();
            prog = new ProgLine { Visible = false };
            lStatus = Lbl("พร้อม", 9.5f, T.Sub, FontStyle.Regular, T.Card);
            var tip = new ToolTip();
            tip.SetToolTip(bFull, "1) Short self-test  2) สแกนอ่านทุกเซกเตอร์  3) เทียบ SMART ก่อน-หลัง — ไม่ลบข้อมูล");
            tip.SetToolTip(bScan, "อ่านทุกเซกเตอร์ แสดงกราฟความเร็ว จุดช้า และจุดที่อ่านไม่ได้ — ไม่ลบข้อมูล");
            tip.SetToolTip(bEject, "ถอดดิสก์ USB อย่างปลอดภัย (Safely Remove) แล้วค่อยดึงสายออก");
            tip.SetToolTip(bLong, "ให้ตัวดิสก์ตรวจผิวจานเองทั้งลูก — ไม่ลบข้อมูล");
            actions.Controls.AddRange(new Control[] { bFull, bScan, bShort, bLong, bStop, bEject, bBench, bFake, prog, lStatus });
            main.Controls.AddRange(new Control[] { lModel, chips, bSave, bOpen, bUpd, gaugeCard, tHours, tTemp, tLife, tWritten, tTest, tSerial, tabSum, tabScan, tabId, tabRaw, content, actions });
            foreach (Control c in main.Controls) if (c is Tile || c is Chips || c is RBtn) c.BackColor = T.BG;
            SetActions(false);
            DoLayout();
        }
        static Color C(string h) { return T.C(h); }

        void DoLayout()
        {
            if (side == null) return;
            int W = ClientSize.Width, H = ClientSize.Height, sw = T.P(350), pad = T.P(22);
            side.SetBounds(0, 0, sw, H); main.SetBounds(sw, 0, W - sw, H);
            lTitle.SetBounds(T.P(22), T.P(18), sw - T.P(30), T.P(40)); lSub.SetBounds(T.P(24), T.P(56), sw - T.P(30), T.P(22));
            lDisks.SetBounds(T.P(22), T.P(100), T.P(150), T.P(34)); bRefresh.SetBounds(sw - T.P(22) - T.P(100), T.P(98), T.P(100), T.P(36));
            list.SetBounds(T.P(16), T.P(146), sw - T.P(30), H - T.P(146) - T.P(66));
            lFoot.SetBounds(T.P(22), H - T.P(58), sw - T.P(30), T.P(48));
            int mw = W - sw - pad * 2, x0 = pad, y = pad;
            lModel.SetBounds(x0, y - T.P(4), mw - T.P(470), T.P(44)); chips.SetBounds(x0 + T.P(2), y + T.P(42), mw - T.P(470), T.P(28));
            bUpd.SetBounds(x0 + mw - T.P(150) - T.P(10) - T.P(140) - T.P(10) - T.P(130), y + T.P(6), T.P(130), T.P(38));
            bOpen.SetBounds(x0 + mw - T.P(150), y + T.P(6), T.P(150), T.P(38)); bSave.SetBounds(x0 + mw - T.P(150) - T.P(10) - T.P(140), y + T.P(6), T.P(140), T.P(38));
            y += T.P(84); int oh = T.P(236), gw = T.P(260), gap = T.P(14);
            gaugeCard.SetBounds(x0, y, gw, oh); gauge.SetBounds(0, 0, gw, oh);
            int tx = x0 + gw + gap, tw = (mw - gw - gap - gap * 2) / 3, th = (oh - gap) / 2;
            var tiles = new[] { tHours, tTemp, tLife, tWritten, tTest, tSerial };
            for (int i = 0; i < 6; i++) tiles[i].SetBounds(tx + (i % 3) * (tw + gap), y + (i / 3) * (th + gap), tw, th);
            y += oh + T.P(16);
            var tabs = new[] { tabSum, tabScan, tabId, tabRaw }; int tbx = x0;
            foreach (var t in tabs) { int w = TextRenderer.MeasureText(t.Text, t.Font).Width + T.P(40); t.SetBounds(tbx, y, w, T.P(40)); tbx += w + T.P(6); }
            y += T.P(50);
            int ah = T.P(182); actions.SetBounds(x0, H - pad - ah, mw, ah);
            content.SetBounds(x0, y, mw, H - pad - ah - T.P(16) - y);
            int bx = T.P(16), by = T.P(16), bh = T.P(48);
            bFull.SetBounds(bx, by, T.P(220), bh); bx += T.P(232);
            foreach (var b in new[] { bScan, bShort, bLong, bStop })
            {
                int w = TextRenderer.MeasureText(b.Text, b.Font).Width + T.P(44); b.SetBounds(bx, by, w, bh); bx += w + T.P(10);
            }
            int by2 = by + bh + T.P(10); bx = T.P(16);
            foreach (var b in new[] { bBench, bFake })
            {
                int w = TextRenderer.MeasureText(b.Text, b.Font).Width + T.P(44); b.SetBounds(bx, by2, w, bh); bx += w + T.P(10);
            }
            { int ew = TextRenderer.MeasureText(bEject.Text, bEject.Font).Width + T.P(44); bEject.SetBounds(mw - T.P(16) - ew, by2, ew, bh); }
            prog.SetBounds(T.P(18), T.P(136), mw - T.P(36), T.P(6));
            lStatus.SetBounds(T.P(16), T.P(146), mw - T.P(32), T.P(28));
            vSum.Width = hostSum.ClientSize.Width; vId.Width = hostId.ClientSize.Width;
        }

        void ShowTab(int i)
        {
            hostSum.Visible = i == 0; graph.Visible = i == 1; hostId.Visible = i == 2; raw.Visible = i == 3;
            var tabs = new[] { tabSum, tabScan, tabId, tabRaw }; for (int k = 0; k < 4; k++) { tabs[k].Toggled = k == i; tabs[k].Invalidate(); }
        }
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint dn, string id, int flags);
        [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out uint p, uint dn, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Request_Device_EjectW(uint dn, out int veto, StringBuilder name, int len, int flags);
        void ShowMenu(DiskCard card, Point at)
        {
            var d = card.D;
            if (sel != d) { if (Busy) { Status("กำลังทดสอบอยู่ — รอให้เสร็จหรือกด \"หยุด\" ก่อน", T.Warn); return; } SelectDisk(d); }
            var m = new ContextMenuStrip { Renderer = new DarkRenderer(), Font = T.F(10f), ShowImageMargin = false, BackColor = T.Card, Padding = new Padding(T.P(4)) };
            Func<string, bool, Action, string, ToolStripMenuItem> add = (t, en, a, tag) =>
            {
                var it = new ToolStripMenuItem(t) { Enabled = en, Tag = tag, Padding = new Padding(T.P(6), T.P(5), T.P(6), T.P(5)) };
                it.Click += (s, e) => a(); m.Items.Add(it); return it;
            };
            var hdr = new ToolStripLabel("ดิสก์ #" + d.Num + " · " + d.Model) { Font = T.F(9f, FontStyle.Bold), ForeColor = T.Sub, Padding = new Padding(T.P(6), T.P(4), T.P(6), T.P(4)) };
            m.Items.Add(hdr); m.Items.Add(new ToolStripSeparator());
            bool idle = !Busy;
            add("⟳   อ่าน SMART ใหม่", idle && d.Dev != null, () => ReadSelected(), null);
            add("★   ทดสอบละเอียด", bFull.Enabled, () => StartFull(), null);
            add("     สแกนผิวดิสก์", bScan.Enabled, () => StartScanAsk(), null);
            add("     Short test", bShort.Enabled, () => StartTest("short"), null);
            add("     Extended test", bLong.Enabled, () => StartTest("long"), null);
            add("⚡   วัดความเร็ว", bBench.Enabled, () => StartFlash(true), null);
            add("🔍   ทดสอบความจุจริง", bFake.Enabled, () => StartFlash(false), null);
            m.Items.Add(new ToolStripSeparator());
            string root = FlashTest.RootOf(d.Num);
            add("📂   เปิดไดรฟ์ " + (root ?? "(ไม่มี)"), root != null, () => Process.Start("explorer.exe", root), null);
            add("📋   คัดลอก รุ่น + ซีเรียล", true, () =>
            {
                string s = d.Model + (d.H != null ? "  S/N " + d.H.Serial + "  FW " + d.H.FW + "  สุขภาพ " + d.H.Score + "%" : "");
                Clipboard.SetText(s); Status("คัดลอกแล้ว: " + s, T.Good);
            }, null);
            add("💾   บันทึกรายงาน", bSave.Enabled, () => SaveReport(false), null);
            add("🖴   เปิด Disk Management", true, () => Process.Start("diskmgmt.msc"), null);
            m.Items.Add(new ToolStripSeparator());
            add("⏏   ถอดอุปกรณ์", bEject.Enabled, () => DoEject(), "ok");
            if (Busy) add("■   หยุดการทดสอบ", true, () => StopAll(), "danger");
            m.Closed += (s, e) => BeginInvoke((Action)(() => m.Dispose()));
            m.Show(card, at);
        }
        void CheckUpdate(bool manual)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool has = false; string err = null;
                try { has = Updater.Check(); } catch (Exception ex) { err = ex.Message; }
                BeginInvoke((Action)(() =>
                {
                    if (!has) { if (manual) Dlg.Show(err != null ? "เช็คอัปเดตไม่ได้ (ไม่มีเน็ต?)\n" + err : "เป็นเวอร์ชันล่าสุดแล้ว (v" + Updater.Version + ")", "อัปเดต"); return; }
                    if (Busy) { Status("มีเวอร์ชันใหม่ v" + Updater.NewVer + " — คลิกชื่อแอปมุมซ้ายบนเพื่ออัปเดตเมื่อทดสอบเสร็จ", T.Acc2); return; }
                    if (Dlg.Show("มีเวอร์ชันใหม่ v" + Updater.NewVer + " (ตอนนี้ v" + Updater.Version + ")\n\n" + Updater.Notes + "\n\nอัปเดตเลยไหม? แอปจะเปิดใหม่เอง", "อัปเดต KKV Disk Health", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
                    Status("กำลังดาวน์โหลดเวอร์ชันใหม่...", T.Acc); Cursor = Cursors.WaitCursor;
                    ThreadPool.QueueUserWorkItem(__ =>
                    {
                        try { Updater.Apply(); }
                        catch (Exception ex) { BeginInvoke((Action)(() => { Cursor = Cursors.Default; Status("อัปเดตไม่สำเร็จ: " + ex.Message, T.Bad); })); }
                    });
                }));
            });
        }
        void DoEject()
        {
            if (sel == null || Busy) return;
            var d = sel;
            if ((d.Bus != "USB" && d.Bus != "SD") || d.Boot) { Status("ถอดได้เฉพาะดิสก์ USB / SD เท่านั้น", T.Warn); return; }
            if (Dlg.Show("ถอดดิสก์ #" + d.Num + "  " + d.Model + " (" + d.SizeText + ") อย่างปลอดภัย?\nปิดไฟล์/โปรแกรมที่เปิดจากดิสก์นี้ก่อน", "ถอดอุปกรณ์", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            string pnp = null;
            try { using (var q = new ManagementObjectSearcher("SELECT PNPDeviceID FROM Win32_DiskDrive WHERE Index=" + d.Num)) foreach (ManagementObject o in q.Get()) pnp = "" + o["PNPDeviceID"]; } catch { }
            uint dn;
            if (string.IsNullOrEmpty(pnp) || CM_Locate_DevNodeW(out dn, pnp, 0) != 0) { Status("หาอุปกรณ์ไม่เจอ", T.Bad); return; }
            Cursor = Cursors.WaitCursor; Status("กำลังถอด... ปิดการเข้าถึงไดรฟ์", T.Acc); Application.DoEvents();
            // 1) wait for our own background smartctl reads to finish (they hold the disk open)
            for (int i = 0; i < 40 && Process.GetProcessesByName("smartctl-7.5").Length > 0; i++) Thread.Sleep(250);
            // 2) lock + dismount every volume on this disk (same as Windows "Safely remove")
            var held = new List<SafeFileHandle>(); string busyVol = null;
            foreach (var root in Vols(d.Num))
            {
                var h = CreateFileW(@"\\.\" + root.TrimEnd('\\'), 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid) continue;
                FlushFileBuffers(h); uint br; bool locked = false;
                for (int t = 0; t < 10 && !(locked = DeviceIoControl(h, 0x90018, IntPtr.Zero, 0, IntPtr.Zero, 0, out br, IntPtr.Zero)); t++) Thread.Sleep(300);
                if (!locked) { busyVol = root; h.Close(); break; }
                DeviceIoControl(h, 0x90020, IntPtr.Zero, 0, IntPtr.Zero, 0, out br, IntPtr.Zero);
                held.Add(h);
            }
            if (busyVol != null)
            {
                foreach (var h in held) h.Close(); Cursor = Cursors.Default;
                Status("✖ ถอดไม่ได้ — ไดรฟ์ " + busyVol + " มีไฟล์/โปรแกรมเปิดอยู่ (เช่น Explorer, OneDrive, แอนตี้ไวรัส) ปิดแล้วลองใหม่", T.Bad); return;
            }
            // 3) eject the disk node, else its direct parent (USB storage device) — never the hub
            string why = null; bool ok = false;
            for (int lvl = 0; lvl < 2 && !ok; lvl++)
            {
                for (int t = 0; t < 3 && !ok; t++)
                {
                    int vt; var sb = new StringBuilder(260);
                    int r = CM_Request_Device_EjectW(dn, out vt, sb, sb.Capacity, 0);
                    ok = r == 0 && vt == 0;
                    if (!ok) { why = VetoText(vt); Thread.Sleep(500); }
                }
                uint p; if (!ok) { if (CM_Get_Parent(out p, dn, 0) != 0) break; dn = p; }
            }
            foreach (var h in held) h.Close(); Cursor = Cursors.Default;
            if (ok) { Status("✔ ถอดเรียบร้อย — ดึงสายออกได้เลย", T.Good); Dlg.Show("ถอดเรียบร้อย ดึงสายออกได้เลยครับ", "ถอดอุปกรณ์", MessageBoxButtons.OK, MessageBoxIcon.Information); LoadDisks(); return; }
            Status("✖ ถอดไม่ได้ — " + (why ?? "Windows ไม่อนุญาต") + " ลองปิดโปรแกรมที่ใช้ไดรฟ์นี้แล้วกดใหม่", T.Bad);
        }
        static string VetoText(int v)
        {
            switch (v)
            {
                case 0: return "Windows ปฏิเสธ";
                case 5: case 6: return "มีโปรแกรมเปิดไฟล์บนไดรฟ์อยู่";
                case 3: case 4: return "ไดรเวอร์ไม่ยอมให้ถอด";
                case 8: return "อุปกรณ์ไม่รองรับการถอด";
                case 11: return "ระบบกำลังใช้ (เช่น pagefile)";
                default: return "Windows ปฏิเสธ (veto " + v + ")";
            }
        }
        List<string> Vols(int disk)
        {
            var l = new List<string>();
            try
            {
                using (var q = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DriveLetter FROM MSFT_Partition WHERE DiskNumber=" + disk))
                    foreach (ManagementObject o in q.Get()) { char c = Convert.ToChar(o["DriveLetter"]); if (c != '\0') l.Add(c + ":"); }
            }
            catch { }
            return l;
        }
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFileW(string n, uint a, uint s, IntPtr sa, uint c, uint f, IntPtr t);
        [DllImport("kernel32.dll")] static extern bool FlushFileBuffers(SafeFileHandle h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr ib, uint isz, IntPtr ob, uint osz, out uint br, IntPtr ov);
        void Status(string t, Color c) { lStatus.Text = t; lStatus.ForeColor = c; }
        void SetActions(bool on)
        {
            bool has = on && sel != null && sel.Dev != null && cur != null;
            bFull.Enabled = has; bScan.Enabled = on && sel != null; bShort.Enabled = has; bLong.Enabled = has; bSave.Enabled = has;
            bRefresh.Enabled = on; bStop.Enabled = !on && Busy;
            bEject.Enabled = on && sel != null && (sel.Bus == "USB" || sel.Bus == "SD") && !sel.Boot;
            bBench.Enabled = on && sel != null; bFake.Enabled = on && sel != null && !sel.Boot;
        }

        // ------------------------------------------------ disks
        void LoadDisks()
        {
            Status("กำลังค้นหาดิสก์...", T.Sub); Cursor = Cursors.WaitCursor;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<DiskInfo> ds; try { ds = Smart.ListDisks(); } catch (Exception ex) { ds = new List<DiskInfo>(); BeginInvoke((Action)(() => Status("ค้นหาดิสก์ไม่ได้: " + ex.Message, T.Bad))); }
                BeginInvoke((Action)(() =>
                {
                    disks = ds; list.SuspendLayout(); list.Controls.Clear();
                    foreach (var d in disks)
                    {
                        var c = new DiskCard(d) { Width = list.ClientSize.Width - T.P(2) };
                        c.Click += (s, e) => SelectDisk(((DiskCard)s).D);
                        c.MouseUp += (s, e) => { if (e.Button == MouseButtons.Right) ShowMenu((DiskCard)s, e.Location); };
                        list.Controls.Add(c);
                    }
                    list.ResumeLayout(); Cursor = Cursors.Default;
                    Status("พบดิสก์ " + disks.Count + " ตัว — กำลังอ่านสุขภาพทุกตัว...", T.Sub);
                    if (sel != null) { var again = disks.FirstOrDefault(x => x.Num == sel.Num); sel = null; if (again != null) SelectDisk(again); }
                }));
                // read every disk in parallel — a hung disk only delays itself
                int left = ds.Count(x => x.Dev != null);
                if (left == 0) BeginInvoke((Action)(() => { if (!Busy) Status("พร้อม — คลิกดิสก์ทางซ้ายเพื่อดูรายละเอียด", T.Sub); }));
                foreach (var d0 in ds)
                {
                    if (d0.Dev == null) continue;
                    var dd = d0; dd.Loading = true;
                    ThreadPool.QueueUserWorkItem(__ =>
                    {
                        var h = Smart.Read(dd);
                        BeginInvoke((Action)(() =>
                        {
                            dd.Loading = false; Gotten(dd, h);
                            if (--left == 0 && !Busy) Status("พร้อม — คลิกดิสก์ทางซ้ายเพื่อดูรายละเอียด", T.Sub);
                        }));
                    });
                }
            });
        }
        void RefreshCards() { foreach (DiskCard c in list.Controls) { c.Sel = c.D == sel; c.Invalidate(); } }

        void SelectDisk(DiskInfo d)
        {
            if (Busy) { Status("กำลังทดสอบอยู่ — รอให้เสร็จหรือกด \"หยุด\" ก่อน", T.Warn); return; }
            sel = d; RefreshCards(); cur = null;
            lModel.Text = d.Model; chips.Items.Clear(); chips.Invalidate();
            if (scan != null && scan.Disk != d.Num) { scan = null; graph.Sc = null; graph.Invalidate(); }
            if (d.Dev == null)
            {
                gauge.Set(-1, "อ่าน SMART ไม่ได้", T.Sub); vSum.SetRows(null); vId.SetRows(null); raw.Text = "";
                bool flash = d.Bus == "SD" || (d.Bus == "USB" && d.Size < 600L * 1000 * 1000 * 1000);
                if (flash)
                {
                    gauge.Set(-1, "แฟลชไดรฟ์ / SD", T.Cyan);
                    chips.Items.Add(new KeyValuePair<string, Color>("แฟลช / SD card", T.Cyan)); chips.Items.Add(new KeyValuePair<string, Color>("ดิสก์ #" + d.Num + " · " + d.Bus, T.Acc)); chips.Items.Add(new KeyValuePair<string, Color>(d.SizeText, T.Sub)); chips.Invalidate();
                    Status("แฟลชไดรฟ์/SD ไม่มี SMART — ใช้ \"ทดสอบความจุจริง\" จับของปลอม, \"วัดความเร็ว\" หรือ \"สแกนผิวดิสก์\"", T.Cyan);
                }
                else Status("smartctl อ่านดิสก์นี้ไม่ได้ (ตัวแปลง USB อาจไม่รองรับ) — ยังสแกน/วัดความเร็ว/ทดสอบความจุได้", T.Warn);
                if (d.Note != null) { gauge.Set(-1, "ไม่ตอบสนอง", T.Bad); Status("⚠ " + d.Note, T.Bad); }
                SetActions(true); return;
            }
            if (d.H != null) ShowHealth(d.H); else { gauge.Set(-1, "กำลังอ่าน...", T.Sub); SetActions(false); }
            ReadSelected();
        }
        void ReadSelected()
        {
            var d = sel; if (d == null || d.Dev == null || d.Loading) return;
            Status("กำลังอ่าน SMART ของดิสก์ #" + d.Num + "...", T.Acc); d.Loading = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var h = Smart.Read(d);
                BeginInvoke((Action)(() => { d.Loading = false; Gotten(d, h); if (sel == d && h != null) Status("อ่านค่าเสร็จ — " + h.VerdictText, T.Lv(h.Verdict)); }));
            });
        }
        // SMART result arrived (h == null: no SMART / hung) — UI thread
        void Gotten(DiskInfo d, Health h)
        {
            if (h == null) { d.Dev = null; d.H = null; RefreshCards(); if (sel == d && !Busy) SelectDisk(d); return; }
            d.H = h; RefreshCards(); if (sel == d && !Busy) ShowHealth(h);
        }

        void ShowHealth(Health h)
        {
            cur = h; var d = sel;
            lModel.Text = h.Model != "-" ? h.Model : d.Model;
            chips.Items.Clear();
            Color kc = h.KindShort == "NVMe" ? T.Acc2 : h.KindShort == "SSD" ? T.Acc : T.Cyan;
            chips.Items.Add(new KeyValuePair<string, Color>(h.Kind, kc));
            chips.Items.Add(new KeyValuePair<string, Color>("ดิสก์ #" + d.Num + " · " + d.Bus, d.Bus == "USB" ? T.Acc : T.Sub));
            chips.Items.Add(new KeyValuePair<string, Color>(d.SizeText, T.Sub));
            if (d.Boot) chips.Items.Add(new KeyValuePair<string, Color>("★ ไดรฟ์ระบบ", T.Warn));
            if (h.Ident.Any(r => r.Lv == "bad")) chips.Items.Add(new KeyValuePair<string, Color>("⚠ สงสัยของปลอม", T.Bad));
            chips.Invalidate();
            gauge.Set(h.Score, h.VerdictText, T.Lv(h.Verdict));
            tHours.Set(h.Hours, "≈ " + (h.HoursN / 8760.0).ToString("0.0") + " ปีที่เปิดใช้งาน", T.Acc);
            int tv; int.TryParse(h.Temp.Replace(" °C", ""), out tv);
            tTemp.Set(h.Temp, tv == 0 ? "" : tv <= 45 ? "ปกติ" : tv <= 55 ? "ค่อนข้างร้อน" : "ร้อนเกินไป", tv == 0 ? T.Sub : tv <= 45 ? T.Good : tv <= 55 ? T.Warn : T.Bad);
            tLife.Set(h.Life != "-" ? h.Life : h.VerdictText, h.Backup, T.Lv(h.Verdict));
            tWritten.Set(h.Written, h.KindShort == "HDD" ? "รวมตลอดอายุ" : "เทียบกับ TBW ของรุ่น", T.Acc2);
            bool stOk = h.SelfTest == "-" || Regex.IsMatch(h.SelfTest, "without error");
            tTest.Set(h.SelfTest == "-" ? "ยังไม่เคยเทส" : (stOk ? "ผ่าน" : "ไม่ผ่าน"), h.SelfTest, h.SelfTest == "-" ? T.Sub : stOk ? T.Good : T.Bad);
            tSerial.Set(h.Serial, "FW " + h.FW, h.Ident.Any(r => r.Lv == "bad") ? T.Bad : T.Cyan);
            vSum.SetRows(h.Rows); vId.SetRows(h.Ident);
            raw.Text = h.Raw.Replace("\r\n", "\n").Replace("\n", "\r\n");
            bLong.Text = h.LongMin != "-" ? "Extended (~" + h.LongMin + " นาที)" : "Extended test";
            DoLayout(); SetActions(!Busy);
        }

        // ------------------------------------------------ tests
        void StartTest(string kind)
        {
            if (sel == null || sel.Dev == null || cur == null) return;
            if (kind == "long" && !full)
            {
                if (Dlg.Show("เริ่ม Extended test ดิสก์ #" + sel.Num + " (" + cur.Model + ")?\n\nใช้เวลาประมาณ " + cur.LongMin + " นาที — ไม่ลบข้อมูล\nระหว่างทดสอบห้ามถอดสายหรือปิดเครื่อง", "Extended test", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            }
            string r = Smart.Run("-d " + sel.Type + " -t " + kind + " " + sel.Dev);
            if (!Regex.IsMatch(r, "has begun|Testing has begun|test started", RegexOptions.IgnoreCase))
            {
                if (full) { Status("ดิสก์นี้ทำ self-test ไม่ได้ — ข้ามไปสแกนผิวดิสก์", T.Warn); BeginScan(); return; }
                Status("เริ่มเทสไม่ได้ — ดิสก์หรือตัวแปลงอาจไม่รองรับ", T.Warn); raw.Text = r; return;
            }
            testKind = kind; testDisk = sel; prog.Value = 0; prog.Visible = true; SetActions(false); timer.Interval = 3000; timer.Start();
            Status((full ? "ขั้นที่ 1/3 · " : "") + (kind == "short" ? "Short test" : "Extended test") + " กำลังเริ่ม... (ห้ามถอดสาย)", T.Acc);
        }

        void StartScanAsk()
        {
            if (sel == null) return;
            long min = sel.Size / 1048576 / 120 / 60;
            if (Dlg.Show("สแกนอ่านทุกเซกเตอร์ของดิสก์ #" + sel.Num + "?\n\nใช้เวลาประมาณ " + min + " นาทีขึ้นไป (ขึ้นกับความเร็วดิสก์)\nอ่านอย่างเดียว — ไม่ลบข้อมูล", "สแกนผิวดิสก์", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            full = false; BeginScan();
        }
        void BeginScan()
        {
            scan = new Scanner(); scan.Start(sel.Num, sel.Size); graph.Sc = scan; ShowTab(1);
            prog.Value = 0; prog.Visible = true; SetActions(false); timer.Interval = 700; timer.Start();
            Status((full ? "ขั้นที่ 2/3 · " : "") + "กำลังสแกนผิวดิสก์ #" + sel.Num + " (อ่านอย่างเดียว)", T.Acc);
        }

        void StartFull()
        {
            if (sel == null || cur == null) return;
            long min = sel.Size / 1048576 / 120 / 60;
            var msg = "ทดสอบละเอียดดิสก์ #" + sel.Num + "  (" + cur.Model + ")\n\n" +
                "1) Short self-test  (~2 นาที)\n2) สแกนอ่านทุกเซกเตอร์  (~" + min + " นาทีขึ้นไป)\n3) อ่าน SMART ซ้ำ แล้วเทียบก่อน-หลัง\n\n" +
                "อ่านอย่างเดียว ไม่ลบข้อมูล  •  ระหว่างทดสอบห้ามถอดสาย\n\nเริ่มเลยไหม?";
            if (Dlg.Show(msg, "ทดสอบละเอียด", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            full = true; fullBefore = cur; scan = null; graph.Sc = null; StartTest("short");
        }

        void StopAll()
        {
            if (ft != null && !ft.Done) { ft.Cancel = true; Status("กำลังหยุด และลบไฟล์ทดสอบ...", T.Warn); return; }
            if (scan != null && !scan.Done) { scan.Cancel = true; full = false; Status("กำลังหยุดสแกน...", T.Warn); return; }
            if (testKind != null)
            {
                Smart.Run("-d " + testDisk.Type + " -X " + testDisk.Dev);
                timer.Stop(); testKind = null; full = false; prog.Visible = false; SetActions(true); Status("หยุดเทสแล้ว", T.Warn);
            }
        }

        void Tick(object s, EventArgs e)
        {
            if (testKind != null)
            {
                string c = Smart.Run("-d " + testDisk.Type + " -c " + testDisk.Dev, 10000);
                int pct = -1; var m = Regex.Match(c, @"(\d+)% of test remaining"); if (m.Success) pct = 100 - int.Parse(m.Groups[1].Value);
                var m2 = Regex.Match(c, @"\((\d+)% completed\)"); if (m2.Success) pct = int.Parse(m2.Groups[1].Value);
                if (pct >= 0 || Regex.IsMatch(c, "in progress"))
                {
                    if (pct >= 0) prog.Value = pct; prog.Invalidate();
                    Status((full ? "ขั้นที่ 1/3 · " : "") + (testKind == "short" ? "Short test" : "Extended test") + " ดิสก์ #" + testDisk.Num + " ... " + (pct >= 0 ? pct + "%" : "") + "  (ห้ามถอดสาย)", T.Acc);
                    return;
                }
                if (Regex.IsMatch(c, "Open failed|No such device"))
                {
                    timer.Stop(); testKind = null; full = false; prog.Visible = false; SetActions(true);
                    Status("ดิสก์หลุดระหว่างทดสอบ! ตรวจสาย ตัวแปลง หรือไฟเลี้ยง", T.Bad); return;
                }
                timer.Stop(); testKind = null; prog.Visible = false;
                if (full) { BeginScan(); return; }
                var h = Smart.Read(testDisk); if (h == null) { SetActions(true); Status("อ่าน SMART หลังทดสอบไม่ได้ — " + (testDisk.Note ?? "ดิสก์อาจหลุด"), T.Bad); return; }
                testDisk.H = h; RefreshCards(); ShowHealth(h); SetActions(true);
                bool ok = Regex.IsMatch(h.SelfTest, "without error");
                Status("ทดสอบเสร็จ — " + h.SelfTest, ok ? T.Good : T.Bad); System.Media.SystemSounds.Asterisk.Play();
                return;
            }
            if (ft != null) { FlashTick(); return; }
            if (scan != null)
            {
                prog.Value = (float)(100.0 * scan.Pos / scan.Size); prog.Invalidate(); graph.Invalidate();
                if (!scan.Done)
                {
                    double eta = scan.Avg > 0 ? (scan.Size - scan.Pos) / 1048576.0 / scan.Avg : 0;
                    Status(string.Format("{0}สแกนผิวดิสก์ #{1} ... {2:0.0}%  •  {3:0} MB/s  •  เหลือประมาณ {4}  (ห้ามถอดสาย)", full ? "ขั้นที่ 2/3 · " : "", scan.Disk, prog.Value, scan.Avg, Fmt(eta)), T.Acc);
                    return;
                }
                timer.Stop(); prog.Visible = false; graph.Invalidate();
                if (scan.Error != null) { full = false; SetActions(true); Status("สแกนไม่ได้: " + scan.Error, T.Bad); return; }
                if (scan.Cancelled) { full = false; SetActions(true); Status("หยุดสแกนแล้ว", T.Warn); return; }
                if (full) { FinishFull(); return; }
                SetActions(true);
                Status(string.Format("สแกนเสร็จ  •  อ่านไม่ได้ {0} จุด  •  อ่านช้า {1} จุด  •  เฉลี่ย {2:0} MB/s", scan.Errs.Count, scan.Slow.Count, scan.Avg),
                    scan.Errs.Count > 0 ? T.Bad : scan.Slow.Count > 0 ? T.Warn : T.Good);
                System.Media.SystemSounds.Asterisk.Play();
            }
        }
        static string Fmt(double sec) { var t = TimeSpan.FromSeconds(Math.Max(0, sec)); return string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds); }

        void StartFlash(bool bench)
        {
            if (sel == null || Busy) return;
            string root = FlashTest.RootOf(sel.Num);
            if (root == null) { Dlg.Show("ดิสก์ #" + sel.Num + " ยังไม่มีไดรฟ์ (ตัวอักษร) — ต้องฟอร์แมตก่อนจึงจะทดสอบได้\n(โปรแกรมนี้ไม่ฟอร์แมตให้ เพื่อความปลอดภัย)", "KKV Disk Health", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (!bench && sel.Boot) { Status("ไม่ทดสอบความจุบนไดรฟ์ระบบ", T.Warn); return; }
            DriveInfo di; try { di = new DriveInfo(root); var x = di.AvailableFreeSpace; } catch (Exception ex) { Status("อ่านไดรฟ์ " + root + " ไม่ได้: " + ex.Message, T.Bad); return; }
            string head = "ดิสก์ #" + sel.Num + "  " + sel.Model + "  (" + sel.SizeText + ")\nไดรฟ์ " + root + "   ว่าง " + (di.AvailableFreeSpace / 1e9).ToString("0.0") + " GB จาก " + (di.TotalSize / 1e9).ToString("0.0") + " GB\n\n";
            string msg = bench
                ? head + "วัดความเร็ว: เขียนไฟล์ทดสอบ ~1 GB ในโฟลเดอร์ KKV_TEST แล้ววัด\nSeq read/write และ 4K random read/write (~1–3 นาที)\n\nไฟล์เดิมไม่ถูกแตะ • ไฟล์ทดสอบจะถูกลบเมื่อจบ\n\nเริ่มเลยไหม?"
                : head + "ทดสอบความจุจริง (จับของปลอม แบบ H2testw):\nเขียนข้อมูลตรวจสอบเต็มพื้นที่ว่างทั้งหมด แล้วอ่านกลับมาเทียบทุก MB\n\n• ไฟล์เดิมไม่ถูกลบ ใช้เฉพาะพื้นที่ว่าง\n• ใช้เวลานาน (การ์ดช้า 64GB อาจหลายชั่วโมง)\n• ระหว่างทดสอบห้ามถอด ห้ามใช้ไดรฟ์นี้\n• ไฟล์ทดสอบจะถูกลบเมื่อจบหรือกดหยุด\n\nยืนยันว่าเป็นดิสก์ที่ถูกตัว แล้วเริ่มเลยไหม?";
            if (Dlg.Show(msg, bench ? "วัดความเร็ว" : "ทดสอบความจุจริง", MessageBoxButtons.YesNo, bench ? MessageBoxIcon.Question : MessageBoxIcon.Warning) != DialogResult.Yes) return;
            ft = new FlashTest(); ft.Start(root, bench); ftDisk = sel;
            prog.Value = 0; prog.Visible = true; SetActions(false); ShowTab(3); timer.Interval = 700; timer.Start();
        }
        DiskInfo ftDisk;
        void FlashTick()
        {
            prog.Value = (float)ft.Pct; prog.Invalidate();
            lock (ft.Log) raw.Text = string.Join("\r\n", ft.Log);
            if (!ft.Done)
            {
                string ph = ft.Bench ? (ft.Phase == "seqw" ? "Seq write" : ft.Phase == "seqr" ? "Seq read" : ft.Phase == "rndr" ? "4K random read" : "4K random write")
                    : ft.Phase == "write" ? string.Format("เขียน {0:0.00} / {1:0.00} GB  •  {2:0.0} MB/s", ft.WrittenMB / 1024.0, ft.Total / 1024.0, ft.WSpeed)
                    : string.Format("ตรวจอ่านกลับ  •  {0:0.0} MB/s  •  เสีย {1} MB", ft.RSpeed, ft.BadMB);
                double rem = ft.Bench ? 0 : ft.Phase == "write" ? (ft.Total - ft.WrittenMB) / Math.Max(0.1, ft.WSpeed) + ft.Total / 20.0 : (ft.WrittenMB - ft.VerifiedMB - ft.BadMB) / Math.Max(0.1, ft.RSpeed);
                Status((ft.Bench ? "วัดความเร็ว · " : "ทดสอบความจุจริง · ") + ph + "  •  " + ft.Pct.ToString("0.0") + "%" + (ft.Bench ? "" : "  •  เหลือ ~" + Fmt(rem)) + "  (ห้ามถอด)", T.Acc);
                return;
            }
            timer.Stop(); prog.Visible = false; var t = ft; ft = null; SetActions(true);
            if (t.Error != null) { Status("ทดสอบไม่สำเร็จ: " + t.Error, T.Bad); return; }
            if (t.Cancelled) { Status("หยุดแล้ว — ลบไฟล์ทดสอบเรียบร้อย", T.Warn); return; }
            var rows = new List<Row>(); var sb = new StringBuilder(); var d = ftDisk;
            sb.AppendLine("KKV Disk Health — " + (t.Bench ? "วัดความเร็ว" : "ทดสอบความจุจริง") + "  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            sb.AppendLine("ดิสก์ #" + d.Num + "  " + d.Model + "  " + d.SizeText + "  ไดรฟ์ " + t.Root + "  (" + d.Bus + ")"); sb.AppendLine();
            string verdict; Color vc; int score;
            if (t.Bench)
            {
                rows.Add(new Row("Seq Read (1MB)", t.SeqR.ToString("0.0") + " MB/s", "info", "อ่านไฟล์ใหญ่ต่อเนื่อง"));
                rows.Add(new Row("Seq Write (1MB)", t.SeqW.ToString("0.0") + " MB/s", t.SeqW < 10 ? "warn" : "info", t.SeqW < 10 ? "ช้า — เหมาะแค่เก็บไฟล์ ไม่เหมาะกล้อง 4K" : "เขียนไฟล์ใหญ่ต่อเนื่อง"));
                rows.Add(new Row("4K Random Read", t.RndR.ToString("0.00") + " MB/s", "info", t.IopsR.ToString("0") + " IOPS (QD1)"));
                rows.Add(new Row("4K Random Write", t.RndW.ToString("0.00") + " MB/s", t.IopsW < 100 ? "warn" : "info", t.IopsW.ToString("0") + " IOPS (QD1)" + (t.IopsW < 100 ? " — ช้า ไม่เหมาะลงแอป/OS" : "")));
                string cls = t.SeqW >= 90 ? "V90 / U3 ระดับ" : t.SeqW >= 30 ? "V30 / U3 ระดับ" : t.SeqW >= 10 ? "Class 10 / U1 ระดับ" : "ต่ำกว่า Class 10";
                rows.Add(new Row("เทียบเกรด SD (เขียน)", cls, t.SeqW >= 10 ? "good" : "warn", "ประมาณจากความเร็วเขียนต่อเนื่อง"));
                verdict = "วัดความเร็วเสร็จ"; vc = T.Acc; score = -1;
            }
            else
            {
                double wr = t.WrittenMB / 1024.0, ok = t.VerifiedMB / 1024.0;
                bool pass = t.BadMB == 0 && t.WrittenMB > 0;
                rows.Add(new Row("ผลรวม", pass ? "✔ ของแท้ — ความจุจริงครบ" : "✖ ของปลอม / เสีย", pass ? "good" : "bad", pass ? "ข้อมูลที่เขียนอ่านกลับได้ถูกต้องทุก MB" : "อย่าใช้เก็บข้อมูลสำคัญ"));
                rows.Add(new Row("ทดสอบไปแล้ว", wr.ToString("0.00") + " GiB", "info", "เท่ากับพื้นที่ว่างของไดรฟ์"));
                rows.Add(new Row("อ่านกลับถูกต้อง", ok.ToString("0.00") + " GiB", pass ? "good" : "warn", ""));
                rows.Add(new Row("ข้อมูลเสีย / หาย", (t.BadMB / 1024.0).ToString("0.00") + " GiB", t.BadMB > 0 ? "bad" : "good", t.FirstBad >= 0 ? "เริ่มเสียที่ประมาณ " + (t.FirstBad / 1e9).ToString("0.00") + " GB ⇒ ความจุจริงราว ๆ นี้" : "ไม่มี"));
                rows.Add(new Row("ความเร็วเขียนเฉลี่ย", t.WSpeed.ToString("0.0") + " MB/s", "info", ""));
                rows.Add(new Row("ความเร็วอ่านเฉลี่ย", t.RSpeed.ToString("0.0") + " MB/s", "info", ""));
                score = t.WrittenMB > 0 ? (int)(100.0 * t.VerifiedMB / t.WrittenMB) : 0;
                verdict = pass ? "ของแท้ ✔" : "ของปลอม/เสีย ✖"; vc = pass ? T.Good : T.Bad;
            }
            foreach (var r in rows) sb.AppendLine(r.Name.PadRight(22) + r.Val + (r.Note != "" ? "   (" + r.Note + ")" : ""));
            sb.AppendLine(); lock (t.Log) foreach (var l in t.Log) sb.AppendLine(l);
            vSum.SetRows(rows); ShowTab(0); if (score >= 0) gauge.Set(score, verdict, vc);
            string file = Path.Combine(reportDir, (t.Bench ? "SPEED_" : "CAPACITY_") + Regex.Replace(d.Model, @"[^\w-]", "") + "_" + DateTime.Now.ToString("yyyy-MM-dd_HHmm") + ".txt");
            try { File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true)); } catch { file = "(บันทึกไม่ได้)"; }
            Status(verdict + " — บันทึกรายงาน: " + file, vc); System.Media.SystemSounds.Asterisk.Play();
            Dlg.Show(sb.ToString().Split(new[] { "\r\n\r\n" }, StringSplitOptions.None).Take(2).Aggregate((a, b) => a + "\r\n\r\n" + b), verdict, MessageBoxButtons.OK, t.Bench || score == 100 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        void FinishFull()
        {
            full = false;
            var h = Smart.Read(sel); if (h == null) { SetActions(true); Status("อ่าน SMART หลังทดสอบไม่ได้ — " + (sel.Note ?? "ดิสก์อาจหลุด"), T.Bad); return; }
            sel.H = h; RefreshCards(); ShowHealth(h); SetActions(true);
            var diff = new List<string>();
            foreach (var r in h.Rows)
            {
                var o = fullBefore.Rows.FirstOrDefault(x => x.Name == r.Name);
                if (o != null && r.Lv != "info" && r.Name != "หัวอ่านจอด" && o.Val != r.Val) diff.Add(r.Name + ": " + o.Val + " → " + r.Val);
            }
            bool stOk = Regex.IsMatch(h.SelfTest, "without error");
            bool pass = stOk && scan.Errs.Count == 0 && diff.Count == 0 && h.Verdict != "bad";
            var sb = new StringBuilder();
            sb.AppendLine("ผลทดสอบละเอียด  ดิสก์ #" + sel.Num + "  " + h.Model); sb.AppendLine();
            sb.AppendLine("1) Short self-test:  " + h.SelfTest);
            sb.AppendLine(string.Format("2) สแกนผิวดิสก์:  อ่านไม่ได้ {0} จุด, อ่านช้า {1} จุด, เฉลี่ย {2:0} MB/s, ต่ำสุด {3:0} MB/s", scan.Errs.Count, scan.Slow.Count, scan.Avg, scan.Min > 1e8 ? 0 : scan.Min));
            sb.AppendLine("3) SMART ก่อน-หลัง:  " + (diff.Count > 0 ? "เปลี่ยน → " + string.Join(", ", diff) : "ไม่มีค่าเสียเพิ่ม"));
            sb.AppendLine(); sb.AppendLine("คะแนนสุขภาพ " + h.Score + "%  →  " + (pass ? "✅ ผ่าน — " + h.Backup : "⚠ " + h.VerdictText + " — ดูรายละเอียดก่อนใช้งาน"));
            string file = SaveReport(true, sb.ToString());
            Status("ทดสอบละเอียดเสร็จ — บันทึกรายงานแล้ว: " + file, pass ? T.Good : T.Warn);
            System.Media.SystemSounds.Asterisk.Play();
            Dlg.Show(sb.ToString(), "ผลทดสอบละเอียด", MessageBoxButtons.OK, pass ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        string SaveReport(bool isFull, string summary = null)
        {
            if (cur == null) return null;
            var h = cur; string stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmm");
            string file = Path.Combine(reportDir, (isFull ? "FULL_" : "") + Regex.Replace(h.Serial, @"[^\w-]", "") + "_" + stamp + ".txt");
            var sb = new StringBuilder();
            sb.AppendLine("KKV Disk Health report  " + stamp);
            if (summary != null) { sb.AppendLine(summary); }
            sb.AppendLine("Model: " + h.Model); sb.AppendLine("Serial: " + h.Serial); sb.AppendLine("Firmware: " + h.FW); sb.AppendLine("WWN: " + h.WWN);
            sb.AppendLine("Capacity: " + h.Cap); sb.AppendLine("Type: " + h.Kind); sb.AppendLine("Power on: " + h.Hours); sb.AppendLine("Temp: " + h.Temp);
            sb.AppendLine("Self-test: " + h.SelfTest); sb.AppendLine("Score: " + h.Score + "% (" + h.VerdictText + ")"); sb.AppendLine();
            foreach (var r in h.Rows) sb.AppendLine(r.Name.PadRight(24) + r.Val);
            if (isFull && scan != null)
            {
                sb.AppendLine(); sb.AppendLine("Unreadable 4MB blocks (byte offset): " + string.Join(", ", scan.Errs));
                sb.AppendLine("Slow 4MB blocks (byte offset): " + string.Join(", ", scan.Slow));
                sb.AppendLine(); sb.AppendLine("==== SMART BEFORE ===="); sb.AppendLine(fullBefore.Raw);
            }
            sb.AppendLine("==== smartctl -x ===="); sb.AppendLine(h.Raw);
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
            string csv = Path.Combine(reportDir, "history.csv"); bool newf = !File.Exists(csv);
            File.AppendAllText(csv, (newf ? "Date,Model,Serial,Type,Hours,SelfTest,Score,Verdict\r\n" : "") +
                string.Join(",", new[] { stamp, h.Model, h.Serial, h.Kind, h.HoursN.ToString(), h.SelfTest, h.Score.ToString(), h.VerdictText }.Select(v => "\"" + (v ?? "").Replace("\"", "'") + "\"")) + "\r\n", new UTF8Encoding(true));
            if (!isFull) Status("บันทึกแล้ว: " + file, T.Good);
            return file;
        }
    }

    // ---------------------------------------------------------------- online update (GitHub Releases)
    static class Updater
    {
        public const string Version = "1.2.3";
        public const string Repo = "putthipatsri/kkv-disk-health";
        public static string NewVer, Url, Notes;

        // returns true if a newer release with a KKVDiskHealth.exe asset exists
        public static bool Check()
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            using (var wc = new WebClient())
            {
                wc.Headers.Add("User-Agent", "KKVDiskHealth-updater"); wc.Encoding = Encoding.UTF8;
                string js = wc.DownloadString("https://api.github.com/repos/" + Repo + "/releases/latest");
                var tag = Regex.Match(js, "\"tag_name\"\\s*:\\s*\"v?([^\"]+)\"").Groups[1].Value;
                var url = Regex.Match(js, "\"browser_download_url\"\\s*:\\s*\"([^\"]+KKVDiskHealth\\.exe)\"").Groups[1].Value;
                var body = Regex.Match(js, "\"body\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"").Groups[1].Value;
                Version a, b;
                if (url == "" || !System.Version.TryParse(tag, out a) || !System.Version.TryParse(Version, out b) || a <= b) return false;
                NewVer = tag; Url = url; Notes = Regex.Unescape(body); return true;
            }
        }
        // download next to the exe, swap files (a running exe may be renamed), restart
        public static void Apply()
        {
            string exe = Application.ExecutablePath, nw = exe + ".new", old = exe + ".old";
            using (var wc = new WebClient()) { wc.Headers.Add("User-Agent", "KKVDiskHealth-updater"); wc.DownloadFile(Url, nw); }
            var fi = new FileInfo(nw);
            if (fi.Length < 500000) { File.Delete(nw); throw new IOException("ไฟล์ที่โหลดมาไม่สมบูรณ์"); }
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old); File.Move(nw, exe);
            Process.Start(exe); Environment.Exit(0);
        }
        public static void Cleanup() { try { var o = Application.ExecutablePath + ".old"; if (File.Exists(o)) File.Delete(o); } catch { } }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            Updater.Cleanup();
            try { Smart.Extract(); }
            catch (Exception ex) { Dlg.Show("แตกไฟล์ smartctl ไม่ได้: " + ex.Message, "KKV Disk Health"); return; }
            Application.Run(new MainForm());
        }
    }
}
