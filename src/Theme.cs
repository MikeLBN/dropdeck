using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace DropDeck
{
    static class Glyphs
    {
        static readonly Dictionary<string, string> Map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            {"copy","copy"},{"move","folder-input"},{"folder","folder"},{"zip","package"},{"archive","archive"},
            {"image","image"},{"photo","image"},{"picture","image"},{"video","video"},{"movie","clapperboard"},{"audio","audio-lines"},{"music","music"},
            {"link","link"},{"save","save"},{"doc","file-text"},{"document","file-text"},{"file","file"},{"cloud","cloud"},
            {"upload","upload"},{"download","download"},{"convert","arrow-right-left"},{"globe","globe"},{"paste","clipboard"},
            {"clipboard","clipboard"},{"terminal","terminal"},{"network","server"},{"server","server"},{"backup","history"},
            {"history","history"},{"text","type"},{"resize","scaling"},{"check","check"},{"error","circle-alert"},
            {"close","x"},{"sync","refresh-cw"},{"share","share-2"},{"mail","mail"},{"print","printer"},
            {"edit","pencil"},{"delete","trash-2"},{"trash","trash-2"},{"drive","hard-drive"},{"camera","camera"},{"star","star"},
            {"chevron","chevron-down"},{"drop","arrow-down-to-line"},{"open","package-open"},{"external","external-link"},
            {"settings","settings"},{"monitor","monitor"},{"zap","zap"},{"wrench","wrench"},{"volume","volume-2"},{"mute","volume-x"}
        };

        /// <summary>Icon name (Lucide) for a tile/icon key; unknown keys fall back.</summary>
        public static string Get(string key, string fallback)
        {
            if (string.IsNullOrEmpty(key)) return fallback ?? "star";
            string v;
            if (Map.TryGetValue(key.Trim(), out v)) return v;
            if (VectorIcons.Has(key.Trim())) return key.Trim();
            return fallback ?? "star";
        }
    }

    /// <summary>Fonts in logical pixels; the renderer applies the DPI scale as a transform.</summary>
    sealed class Theme : IDisposable
    {
        public TFont Clock, Big, Title, Body, BodyBold, Small, Tiny, Medium, Secs;
        public Font Icon, IconSmall, IconBig, Tiny10;

        public static readonly Color Bg = Color.FromArgb(255, 8, 8, 10);
        public static readonly Color Fg = Color.FromArgb(255, 244, 244, 247);
        public static readonly Color Sub = Color.FromArgb(255, 158, 158, 168);
        public static readonly Color Faint = Color.FromArgb(255, 105, 105, 115);
        public static readonly Color Good = Color.FromArgb(255, 48, 209, 88);
        public static readonly Color Bad = Color.FromArgb(255, 255, 69, 58);
        public static readonly Color Warn = Color.FromArgb(255, 255, 159, 10);

        /// <param name="weight">the body-text weight (400 = regular); every style shifts by the same amount</param>
        /// <param name="width">"" or a width the family has ("Condensed", "Expanded"…)</param>
        public Theme(string family, int weight = 400, string width = "")
        {
            string f = string.IsNullOrWhiteSpace(family) ? "SF Pro" : family;
            int d = weight - 400;
            Func<float, int, TFont> F = (px, w) => new TFont(f, px, Math.Max(100, Math.Min(900, w + d)), width);
            Clock = F(15f, 600);
            Big = F(40f, 600);
            Secs = F(24f, 600);
            Title = F(14f, 600);
            Body = F(13f, 400);
            BodyBold = F(12.5f, 600);
            Medium = F(12.5f, 500);
            Small = F(11.5f, 400);
            Tiny = F(10f, 600);
            string icons = First("Segoe Fluent Icons", "Segoe MDL2 Assets", "Segoe UI Symbol");
            Icon = new Font(icons, 16f, FontStyle.Regular, GraphicsUnit.Pixel);
            IconSmall = new Font(icons, 13f, FontStyle.Regular, GraphicsUnit.Pixel);
            IconBig = new Font(icons, 18f, FontStyle.Regular, GraphicsUnit.Pixel);
            Tiny10 = new Font(icons, 10f, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        static string First(params string[] names)
        {
            foreach (var n in names)
            {
                try { using (var f = new FontFamily(n)) return n; } catch { }
            }
            return names[names.Length - 1];
        }

        public void Dispose()
        {
            foreach (var f in new[] { Icon, IconSmall, IconBig, Tiny10 }) f.Dispose();
        }

        // ---- drawing helpers -------------------------------------------------

        // One side of the Firefox Australis tab (Firefox 29 to 56: the tab-curve-clip-path-start curve), normalised so u runs
        // from the foot at the screen edge (0) to the tab's body (1) and v from the screen edge (0) to the free edge (1).
        // Two cubics joined at the inflection: P0 C1 C2 P1, then P1 C3 C4 P2.
        static readonly float[] AusU = { 0f, 0.28508f, 0.40559f, 0.45789f, 0.49284f, 0.51053f, 1f };
        static readonly float[] AusV = { 0f, 0.01823f, 0.17065f, 0.45330f, 0.64231f, 0.99901f, 1f };
        const float AusAspect = 28.5f / 28.21f;   // the curve's width over its height in Firefox's 30 x 31 asset
        const float AusMaxH = 40f;                // the curve's height is capped here; taller shapes get a straight run
        const float AusAnchor = 0.5f;             // the point of the curve (in u) that sits on the island's side: about its
                                                  // steepest part, so half the curve flares out past the side and half rounds
                                                  // the free corner, keeping the notch about as compact as the plain island

        /// <summary>
        /// Notch in the shape of a Firefox Australis tab, hanging from the screen edge (top, or bottom when
        /// <paramref name="bottom"/>). Each side is Firefox's own Australis curve: a long S that leaves the screen edge almost
        /// flat, sweeps down steeply and rolls into the free edge with no corner. The curve's steep middle sits on the sides of
        /// <paramref name="r"/>: half of it flares out past the side and half rounds the free corner, gentler than the
        /// island's own rounded corner, so the content isn't touched and the notch stays compact. A closed island is one continuous S per side; on taller shapes the curve's
        /// two halves stay at the top and bottom with a straight run between them. Open = sides and free edge only (for the
        /// outline). <paramref name="rad"/> is unused: the curve itself rounds the free corners.
        /// </summary>
        public static GraphicsPath Notch(RectangleF r, float rad, bool bottom, bool closed)
        {
            float x = r.X, t = r.Y, R = r.Right, B = r.Bottom;
            float hc = Math.Max(1f, Math.Min(Math.Min(r.Height, AusMaxH), r.Width / AusAspect));
            float w = hc * AusAspect;                       // the curve's width; AusAnchor of it reaches out past the side
            float run = Math.Max(0f, r.Height - hc);        // straight run between the curve's halves
            float k = Math.Min(1f, run / 8f);               // as the run appears, the controls beside the inflection turn
                                                            // vertical so the run joins the curves smoothly
            var L = new PointF[8];   // P0 C1 C2 P1 | P1' C3 C4 P2 (left side, from the screen edge to the free edge)
            for (int i = 0; i < 8; i++)
            {
                int j = i < 4 ? i : i - 1;
                float u = AusU[j];
                if (j == 2 || j == 4) u += (AusU[3] - u) * k;
                L[i] = new PointF(x + w * (u - AusAnchor), t + AusV[j] * hc + (i < 4 ? 0 : run));
            }
            L[7] = new PointF(x + w * (1 - AusAnchor), B);
            var M = new PointF[8];   // the right side, mirrored
            for (int i = 0; i < 8; i++) M[i] = new PointF(x + R - L[i].X, L[i].Y);

            var p = new GraphicsPath();
            p.AddBezier(L[0], L[1], L[2], L[3]);
            if (run > 0) p.AddLine(L[3], L[4]);
            p.AddBezier(L[4], L[5], L[6], L[7]);
            p.AddLine(L[7], M[7]);
            p.AddBezier(M[7], M[6], M[5], M[4]);
            if (run > 0) p.AddLine(M[4], M[3]);
            p.AddBezier(M[3], M[2], M[1], M[0]);
            if (closed) p.CloseFigure();
            if (bottom)
                using (var m = new Matrix(1, 0, 0, -1, 0, t + B)) p.Transform(m);
            return p;
        }

        public static GraphicsPath RR(RectangleF r, float rad)
        {
            rad = Math.Max(0, Math.Min(rad, Math.Min(r.Width, r.Height) / 2f));
            var p = new GraphicsPath();
            if (rad < 0.5f) { p.AddRectangle(r); return p; }
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Color A(Color c, float a)
        {
            a = Math.Max(0, Math.Min(1, a));
            return Color.FromArgb((int)(c.A * a), c.R, c.G, c.B);
        }

        public static Color Mix(Color a, Color b, float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static void Fill(Graphics g, RectangleF r, float rad, Color c)
        {
            if (c.A == 0) return;
            using (var p = RR(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void Circle(Graphics g, float cx, float cy, float rad, Color c)
        {
            if (c.A == 0) return;
            using (var b = new SolidBrush(c)) g.FillEllipse(b, cx - rad, cy - rad, rad * 2, rad * 2);
        }

        static readonly StringFormat Typo = MakeTypo();
        static StringFormat MakeTypo()
        {
            var sf = new StringFormat(StringFormat.GenericTypographic);
            sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
            return sf;
        }

        public static void Text(Graphics g, string s, Font f, Color c, RectangleF r, StringAlignment h, bool wrap)
        {
            if (string.IsNullOrEmpty(s) || c.A == 0) return;
            using (var sf = new StringFormat(StringFormat.GenericTypographic))
            using (var b = new SolidBrush(c))
            {
                sf.Alignment = h;
                sf.LineAlignment = StringAlignment.Center;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags &= ~StringFormatFlags.NoClip;
                if (!wrap) sf.FormatFlags |= StringFormatFlags.NoWrap;
                else sf.FormatFlags |= StringFormatFlags.LineLimit;
                g.DrawString(s, f, b, r, sf);
            }
        }

        public static void Text(Graphics g, string s, TFont f, Color c, RectangleF r, StringAlignment h, bool wrap)
        {
            GdiText.Draw(g, s, f, c, r, h, wrap);
        }

        public static void Text(Graphics g, string s, TFont f, Color c, RectangleF r)
        {
            GdiText.Draw(g, s, f, c, r, StringAlignment.Near, false);
        }

        public static float Measure(string s, TFont f) { return GdiText.Measure(s, f); }

        /// <summary>Vector icon centred on (cx, cy); the font only carries the size.</summary>
        public static void GlyphAt(Graphics g, string icon, Font f, Color c, float cx, float cy)
        {
            VectorIcons.Draw(g, icon, cx, cy, f.Size * 1.2f, c);
        }

        public static float Measure(Graphics g, string s, Font f)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            return g.MeasureString(s, f, new PointF(0, 0), Typo).Width;
        }
    }

    /// <summary>Cheap system stats for the expanded island (one syscall each).</summary>
    sealed class Stats
    {
        ulong lastIdle, lastTotal;
        public float Cpu = -1, Ram = -1, DiskUsed = -1, DiskFreeGB = -1, DiskTotalGB = -1, RamUsedGB = -1, RamTotalGB = -1;
        public int BatteryLeftMin = -1;
        public string DiskName = "C:";
        public int Battery = -1;
        public bool Charging;
        public ulong UptimeMs;

        long lastRx = -1, lastTx;
        DateTime lastNet;
        public double NetDown = -1, NetUp = -1;
        public string NetIp = "", NetAdapter = "";
        public int NetKind;          // 0 unknown/none, 1 wired, 2 wireless

        // ---- all drives (the opened disk chip) -------------------------------------------------
        public sealed class DiskInfo { public string Root, Label; public int Kind; public float FreeGB, TotalGB, Used; }   // Kind 0 fixed, 1 removable, 2 network, 3 optical
        public volatile List<DiskInfo> Disks = new List<DiskInfo>();
        public Action DisksChanged;
        int diskBusy;

        /// <summary>On a worker thread: a disconnected network drive can take seconds to answer.</summary>
        public void SampleDisksAsync()
        {
            if (System.Threading.Interlocked.Exchange(ref diskBusy, 1) == 1) return;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                var l = new List<DiskInfo>();
                try
                {
                    foreach (var d in DriveInfo.GetDrives())
                    {
                        try
                        {
                            int kind = d.DriveType == DriveType.Removable ? 1 : d.DriveType == DriveType.Network ? 2 : d.DriveType == DriveType.CDRom ? 3 : d.DriveType == DriveType.Fixed ? 0 : -1;
                            if (kind < 0 || !d.IsReady) continue;
                            float tot = d.TotalSize / 1e9f, free = d.AvailableFreeSpace / 1e9f;
                            string label = "";
                            try { label = d.VolumeLabel; } catch { }
                            l.Add(new DiskInfo { Root = d.Name, Label = label, Kind = kind, FreeGB = free, TotalGB = tot, Used = tot > 0 ? 100f - 100f * free / tot : 0 });
                        }
                        catch { }
                    }
                }
                catch { }
                Disks = l;
                diskBusy = 0;
                var cb = DisksChanged;
                if (cb != null) cb();
            });
        }

        // ---- CPU clock: "% Processor Performance" × base clock, like Task Manager ----------------
        System.Diagnostics.PerformanceCounter perf;
        float baseMhz = -1;
        int freqInit;
        public float CpuGHz = -1;

        // ---- GPU: what Task Manager shows — the busiest engine's load (each engine summed over all processes) ----
        public volatile float Gpu = -1, GpuMemGB = -1;
        volatile bool gpuBusy;
        Dictionary<string, System.Diagnostics.CounterSample> gpuLast = new Dictionary<string, System.Diagnostics.CounterSample>();

        void SampleGpuAsync()
        {
            if (gpuBusy) return;
            gpuBusy = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    var cat = new System.Diagnostics.PerformanceCounterCategory("GPU Engine");
                    var all = cat.ReadCategory();
                    var util = all["Utilization Percentage"];
                    var now = new Dictionary<string, System.Diagnostics.CounterSample>();
                    var perEngine = new Dictionary<string, float>();
                    foreach (System.Diagnostics.InstanceData d in util.Values)
                    {
                        now[d.InstanceName] = d.Sample;
                        System.Diagnostics.CounterSample prev;
                        if (!gpuLast.TryGetValue(d.InstanceName, out prev)) continue;
                        float v = System.Diagnostics.CounterSample.Calculate(prev, d.Sample);
                        // "pid_123_luid_0x…_0x…_phys_0_eng_3_engtype_3D": the engine is everything after the process
                        int at = d.InstanceName.IndexOf("_luid_", StringComparison.Ordinal);
                        string eng = at >= 0 ? d.InstanceName.Substring(at + 1) : d.InstanceName;
                        float s; perEngine.TryGetValue(eng, out s);
                        perEngine[eng] = s + v;
                    }
                    bool first = gpuLast.Count == 0;
                    gpuLast = now;
                    if (!first)
                    {
                        string busiest = null; float max = 0;
                        foreach (var kv in perEngine) if (busiest == null || kv.Value > max) { busiest = kv.Key; max = kv.Value; }
                        Gpu = Math.Max(0, Math.Min(100, max));
                        // dedicated memory in use on that adapter
                        if (busiest != null)
                        {
                            int ph = busiest.IndexOf("_phys_", StringComparison.Ordinal);
                            string luid = ph > 0 ? busiest.Substring(0, ph) : busiest;
                            try
                            {
                                var mem = new System.Diagnostics.PerformanceCounterCategory("GPU Adapter Memory").ReadCategory()["Dedicated Usage"];
                                long used = 0;
                                foreach (System.Diagnostics.InstanceData d in mem.Values)
                                    if (d.InstanceName.StartsWith(luid, StringComparison.OrdinalIgnoreCase)) used += d.RawValue;
                                GpuMemGB = used / 1073741824f;
                            }
                            catch { GpuMemGB = -1; }
                        }
                    }
                }
                catch (Exception ex) { Gpu = -1; Program.Log(new Exception("GPU: " + ex.Message, ex)); }
                finally { gpuBusy = false; }
            });
        }
        public bool WantFreq;

        void InitFreqAsync()
        {
            if (System.Threading.Interlocked.Exchange(ref freqInit, 1) == 1) return;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                    {
                        object v = k == null ? null : k.GetValue("~MHz");
                        if (v is int) baseMhz = (int)v;
                    }
                }
                catch { }
                try
                {
                    var pc = new System.Diagnostics.PerformanceCounter("Processor Information", "% Processor Performance", "_Total");
                    pc.NextValue();   // the first value is always 0
                    perf = pc;
                }
                catch { }
            });
        }

        void SampleFreq()
        {
            InitFreqAsync();
            if (baseMhz <= 0) return;
            float pct = 100f;
            if (perf != null) { try { pct = perf.NextValue(); } catch { } }
            CpuGHz = baseMhz * pct / 100f / 1000f;
        }

        /// <summary>Bytes/s over adapters that have a gateway (the real internet link), so VPN/virtual adapters don't double-count.</summary>
        void SampleNet()
        {
            long rx = 0, tx = 0;
            string ip = "", name = ""; int kind = 0, best = -1;
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                    var props = ni.GetIPProperties();
                    if (props.GatewayAddresses.Count == 0) continue;
                    var s = ni.GetIPStatistics();
                    rx += s.BytesReceived;
                    tx += s.BytesSent;
                    // the adapter to describe: a real Wi-Fi/Ethernet one beats VPNs and virtual switches
                    bool wifi = ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211;
                    bool eth = ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Ethernet || ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.GigabitEthernet;
                    string desc = (ni.Description ?? "").ToLowerInvariant();
                    bool virt = desc.Contains("virtual") || desc.Contains("hyper-v") || desc.Contains("vpn") || desc.Contains("tap") || desc.Contains("wireguard") || desc.Contains("vmware");
                    int score = (wifi || eth ? 2 : 0) + (virt ? 0 : 1);
                    if (score <= best) continue;
                    string v4 = "";
                    foreach (var ua in props.UnicastAddresses)
                        if (ua.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) { v4 = ua.Address.ToString(); break; }
                    if (v4.Length == 0) continue;
                    best = score; ip = v4; name = ni.Name; kind = wifi ? 2 : eth ? 1 : 0;
                }
                catch { }
            }
            NetIp = ip; NetAdapter = name; NetKind = kind;
            var now = DateTime.UtcNow;
            double dt = (now - lastNet).TotalSeconds;
            if (lastRx >= 0 && dt > 0.2 && rx >= lastRx && tx >= lastTx)
            {
                NetDown = (rx - lastRx) / dt;
                NetUp = (tx - lastTx) / dt;
            }
            lastRx = rx; lastTx = tx; lastNet = now;
        }

        /// <summary>Which tiles are switched on ("cpu", "ram", "disk", "battery", "net", "uptime"…): nothing else is read.</summary>
        public HashSet<string> Want = new HashSet<string>();

        public void Sample(bool disk, bool net)
        {
            bool cpu = Want.Contains("cpu");
            if (net && Want.Contains("net")) { try { SampleNet(); } catch { } }
            if (WantFreq && cpu) { try { SampleFreq(); } catch { } }
            if (Want.Contains("gpu")) SampleGpuAsync();
            try
            {
                Native.FILETIME i, k, u;
                if (cpu && Native.GetSystemTimes(out i, out k, out u))
                {
                    ulong idle = i.Value, total = k.Value + u.Value;
                    if (lastTotal > 0 && total > lastTotal)
                    {
                        ulong dt = total - lastTotal, di = idle - lastIdle;
                        Cpu = 100f * (dt - Math.Min(di, dt)) / dt;
                    }
                    lastIdle = idle; lastTotal = total;
                }
                var m = new Native.MEMORYSTATUSEX();
                m.dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
                if (Want.Contains("ram") && Native.GlobalMemoryStatusEx(ref m))
                {
                    Ram = m.dwMemoryLoad;
                    RamTotalGB = m.ullTotalPhys / 1073741824f;
                    RamUsedGB = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824f;
                }
                if (Want.Contains("uptime")) UptimeMs = Native.GetTickCount64();
            }
            catch { }
            if (Want.Contains("disk") && (disk || DiskUsed < 0))
            {
                try
                {
                    string root = Path.GetPathRoot(Environment.SystemDirectory);
                    var d = new DriveInfo(root);
                    DiskName = root.TrimEnd('\\');
                    DiskFreeGB = d.AvailableFreeSpace / 1e9f;
                    DiskTotalGB = d.TotalSize / 1e9f;
                    DiskUsed = 100f - 100f * d.AvailableFreeSpace / d.TotalSize;
                }
                catch { }
            }
            if (Want.Contains("battery"))
            try
            {
                var ps = SystemInformation.PowerStatus;
                if ((ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) != 0 || ps.BatteryLifePercent > 1f) Battery = -1;
                else
                {
                    Battery = (int)Math.Round(ps.BatteryLifePercent * 100);
                    Charging = ps.PowerLineStatus == PowerLineStatus.Online;
                    BatteryLeftMin = ps.BatteryLifeRemaining > 0 ? ps.BatteryLifeRemaining / 60 : -1;
                }
            }
            catch { Battery = -1; }
        }
    }
}
