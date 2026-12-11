// CS2 Panel — Valve-in rəsmi Game State Integration (GSI) məlumatlarını qəbul edib
// ikinci monitorda canlı panel göstərir. Oyunun yaddaşına və girişinə toxunmur.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Program
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main(string[] args)
    {
        int port = 3077;
        foreach (string a in args)
            if (a.StartsWith("--port=")) int.TryParse(a.Substring(7), out port);

        bool created;
        using (var mutex = new Mutex(true, "CS2Panel_SingleInstance_" + port, out created))
        {
            if (!created)
            {
                // Artıq işləyir: sadəcə paneli açmasını xahiş et.
                try { using (var c = new WebClient()) c.DownloadString("http://127.0.0.1:" + port + "/open"); } catch { }
                return;
            }
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.Run(new PanelApp(args, port));
        }
    }
}

class PanelApp : ApplicationContext
{
    const string GsiCfg =
@"""CS2 Panel""
{
    ""uri""       ""http://127.0.0.1:3077/gsi""
    ""timeout""   ""5.0""
    ""buffer""    ""0.0""
    ""throttle""  ""0.1""
    ""heartbeat"" ""10.0""
    ""auth""
    {
        ""token"" ""cs2panel""
    }
    ""data""
    {
        ""provider""               ""1""
        ""map""                    ""1""
        ""round""                  ""1""
        ""player_id""              ""1""
        ""player_state""           ""1""
        ""player_weapons""         ""1""
        ""player_match_stats""     ""1""
        ""allplayers_id""          ""1""
        ""allplayers_state""       ""1""
        ""phase_countdowns""       ""1""
    }
}
";

    [DllImport("kernel32.dll")] static extern bool SetHandleInformation(IntPtr h, uint mask, uint flags);
    readonly int port;
    readonly string baseDir = AppDomain.CurrentDomain.BaseDirectory;
    readonly SynchronizationContext ui;
    readonly NotifyIcon tray;
    readonly System.Windows.Forms.Timer watchTimer;
    readonly System.Threading.Timer pingTimer;
    readonly List<Stream> clients = new List<Stream>();
    readonly object clientsLock = new object();
    // Debug: son GSI mesajları və konsol sətirləri (ölümdə debug\ qovluğuna yazılır)
    readonly Queue<string> gsiLog = new Queue<string>();
    readonly Queue<string> conLog = new Queue<string>();

    static void Remember(Queue<string> q, string s, int max)
    {
        lock (q) { q.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s); while (q.Count > max) q.Dequeue(); }
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);

    // CS2 ön plandadırsa, onun olduğu monitorun yuxarı-orta hissəsini PNG kimi saxlayır
    string CaptureRoundShot(string round) { return CaptureRoundShot(round, "round"); }

    // kind = "round": yuxarı-orta (komandalar + zərər nişanları); "killfeed": sağ yuxarı (kim kimi hansı silahla öldürdü)
    string CaptureRoundShot(string round, string kind)
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            int pid;
            GetWindowThreadProcessId(fg, out pid);
            string pname;
            try { using (Process p = Process.GetProcessById(pid)) pname = p.ProcessName; } catch { return null; }
            if (!string.Equals(pname, "cs2", StringComparison.OrdinalIgnoreCase)) return null;

            Rectangle s = Screen.FromHandle(fg).Bounds;
            int w, h, x, y;
            if (kind == "killfeed")
            {
                w = (int)(s.Width * 0.36); h = (int)(s.Height * 0.30);
                x = s.X + s.Width - w; y = s.Y + (int)(s.Height * 0.02);
            }
            else
            {
                w = (int)(s.Width * 0.42); h = (int)(s.Height * 0.165);
                x = s.X + (s.Width - w) / 2; y = s.Y;
            }
            string dir = Path.Combine(baseDir, "roundshots");
            Directory.CreateDirectory(dir);
            string name = (kind == "killfeed" ? "rk" : "r") + (round.Length > 0 ? round.PadLeft(2, '0') : "x") + "_" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png";
            using (var bmp = new Bitmap(w, h))
            {
                using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(x, y, 0, 0, new Size(w, h));
                bmp.Save(Path.Combine(dir, name), System.Drawing.Imaging.ImageFormat.Png);
            }
            string[] files = Directory.GetFiles(dir, "r*.png");
            Array.Sort(files);
            for (int i = 0; i < files.Length - 300; i++) { try { File.Delete(files[i]); } catch { } }
            return name;
        }
        catch { return null; }
    }

    string RunOcr(string file, string scale)
    {
        try
        {
            string script = Path.Combine(baseDir, "ocr.ps1");
            if (!File.Exists(script)) return "[]";
            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" -img \"" + file + "\" -scale " + scale);
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true; psi.StandardOutputEncoding = Encoding.UTF8;
            using (Process p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } return "[]"; }
                o = o.Trim();
                int i = o.IndexOf('[');
                return i >= 0 ? o.Substring(i) : "[]";
            }
        }
        catch { return "[]"; }
    }

    void DumpDebug()
    {
        string dir = Path.Combine(baseDir, "debug");
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        sb.AppendLine("===== CONSOLE (son sətirlər) =====");
        lock (conLog) foreach (string s in conLog) sb.AppendLine(s);
        sb.AppendLine().AppendLine("===== GSI (son mesajlar) =====");
        lock (gsiLog) foreach (string s in gsiLog) sb.AppendLine(s);
        File.WriteAllText(Path.Combine(dir, "death-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt"), sb.ToString(), new UTF8Encoding(false));
        string[] files = Directory.GetFiles(dir, "death-*.txt");
        Array.Sort(files);
        for (int i = 0; i < files.Length - 30; i++) { try { File.Delete(files[i]); } catch { } }
    }
    readonly bool noCfg;
    TcpListener listener;
    Process edge;
    bool cs2Running;
    string lastState;

    public PanelApp(string[] args, int port)
    {
        this.port = port;
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        ui = SynchronizationContext.Current;
        noCfg = Array.IndexOf(args, "--no-cfg") >= 0;

        if (Array.IndexOf(args, "--no-autostart") < 0) RegisterAutostart();
        string cfgStatus = noCfg ? "config yazılmadı (--no-cfg)" : EnsureGsiConfig();

        try { StartServer(); }
        catch (Exception ex)
        {
            MessageBox.Show("Port " + port + " açıla bilmədi: " + ex.Message, "CS2 Panel");
            Environment.Exit(1);
        }

        StartConsoleTail();
        try { Directory.CreateDirectory(Path.Combine(baseDir, "maps")); Directory.CreateDirectory(Path.Combine(baseDir, "sounds")); } catch { }

        tray = new NotifyIcon();
        tray.Icon = MakeIcon();
        tray.Text = "CS2 Panel";
        var menu = new ContextMenuStrip();
        menu.Items.Add("Paneli aç", null, delegate { OpenPanel(); });
        menu.Items.Add("Effektləri yoxla", null, delegate { Broadcast("test", "1"); });
        menu.Items.Add("CS2 config-i yenidən yaz", null, delegate
        {
            tray.ShowBalloonTip(4000, "CS2 Panel", EnsureGsiConfig(), ToolTipIcon.Info);
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Çıxış", null, delegate { ExitApp(); });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += delegate { OpenPanel(); };
        tray.Visible = true;

        // F8 = clutch rejimi (CS2 komanda yoldaşlarının sayını oyunçuya göndərmir, ona görə əl ilə)

        watchTimer = new System.Windows.Forms.Timer();
        watchTimer.Interval = 2000;
        watchTimer.Tick += delegate { CheckCs2(); };
        watchTimer.Start();
        pingTimer = new System.Threading.Timer(delegate { Broadcast(null, null); }, null, 15000, 15000);

        tray.Text = "CS2 Panel — " + (cfgStatus.Length > 45 ? cfgStatus.Substring(0, 45) : cfgStatus);
        if (Array.IndexOf(args, "--show") >= 0) OpenPanel();
        CheckCs2();
    }

    // ---------- CS2 prosesini izləmək ----------
    void CheckCs2()
    {
        Process[] ps = Process.GetProcessesByName("cs2");
        bool running = ps.Length > 0;
        foreach (Process p in ps) p.Dispose();
        if (running && !cs2Running) OpenPanel();
        else if (!running && cs2Running) ClosePanel();
        cs2Running = running;
    }

    // ---------- Panel pəncərəsi (Edge app rejimi) ----------
    void OpenPanel()
    {
        if (edge != null && !edge.HasExited) return;
        string edgePath = FindEdge();
        if (edgePath == null)
        {
            tray.ShowBalloonTip(5000, "CS2 Panel", "Microsoft Edge tapılmadı.", ToolTipIcon.Error);
            return;
        }
        string profile = Path.Combine(baseDir, "edge-profile");
        var a = new StringBuilder();
        a.Append("--app=http://127.0.0.1:" + port + "/ ");
        a.Append("--user-data-dir=\"" + profile + "\" ");
        a.Append("--no-first-run --no-default-browser-check --disable-session-crashed-bubble --hide-crash-restore-bubble ");
        a.Append("--autoplay-policy=no-user-gesture-required --disable-features=Translate ");

        Screen second = null;
        foreach (Screen s in Screen.AllScreens) if (!s.Primary) { second = s; break; }
        if (second != null)
        {
            Rectangle b = second.Bounds;
            a.Append("--window-position=" + (b.X + 40) + "," + (b.Y + 40) + " --window-size=800,600 --start-fullscreen");
        }
        else
        {
            Rectangle w = Screen.PrimaryScreen.WorkingArea;
            int h = Math.Min(820, w.Height - 40);
            a.Append("--window-position=" + (w.Right - 500) + "," + (w.Top + 20) + " --window-size=480," + h);
        }

        var psi = new ProcessStartInfo(edgePath, a.ToString());
        // ShellExecute: Edge bizim server portunu miras almasın (yoxsa proqram bağlananda port məşğul qalır)
        psi.UseShellExecute = true;
        try { edge = Process.Start(psi); }
        catch (Exception ex) { tray.ShowBalloonTip(5000, "CS2 Panel", "Panel açılmadı: " + ex.Message, ToolTipIcon.Error); }
    }

    void ClosePanel()
    {
        if (edge == null) return;
        try { if (!edge.HasExited) edge.Kill(); } catch { }
        edge = null;
    }

    static string FindEdge()
    {
        foreach (RegistryKey root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            using (var k = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe"))
            {
                if (k == null) continue;
                string p = k.GetValue(null) as string;
                if (p != null && File.Exists(p)) return p;
            }
        }
        foreach (string pf in new[] { Environment.GetEnvironmentVariable("ProgramFiles(x86)"), Environment.GetEnvironmentVariable("ProgramFiles") })
        {
            if (pf == null) continue;
            string p = Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    // ---------- Windows ilə avtomatik başlama ----------
    void RegisterAutostart()
    {
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                if (k != null) k.SetValue("CS2Panel", "\"" + Application.ExecutablePath + "\"");
        }
        catch { }
    }

    // ---------- CS2 qovluğu ----------
    const string Cs2Rel = @"steamapps\common\Counter-Strike Global Offensive\game\csgo";

    // CS2-nin quraşdırıldığı Steam kitabxanasını tapır (məs. D:\SteamLibrary)
    static string FindCs2Lib()
    {
        try
        {
            string steam = null;
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                if (k != null) steam = k.GetValue("SteamPath") as string;
            if (steam == null) return null;
            steam = steam.Replace('/', '\\');
            var libs = new List<string>();
            libs.Add(steam);
            string vdf = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    libs.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
            foreach (string lib in libs)
                if (Directory.Exists(Path.Combine(lib, Cs2Rel, "cfg"))) return lib;
        }
        catch { }
        return null;
    }

    // Steam-də CS2 üçün seçilmiş dil (appmanifest_730.acf → "language")
    static string Cs2Language()
    {
        try
        {
            string lib = FindCs2Lib();
            if (lib == null) return "english";
            string acf = Path.Combine(lib, @"steamapps\appmanifest_730.acf");
            if (!File.Exists(acf)) return "english";
            Match m = Regex.Match(File.ReadAllText(acf), "\"language\"\\s+\"([^\"]*)\"");
            return m.Success && m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : "english";
        }
        catch { return "english"; }
    }

    static string JsonStr(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (char ch in s)
        {
            if (ch == '"' || ch == '\\') sb.Append('\\').Append(ch);
            else if (ch < 32) sb.Append(' ');
            else sb.Append(ch);
        }
        return sb.Append('"').ToString();
    }

    // ---------- CS2 GSI config faylı ----------
    string EnsureGsiConfig()
    {
        try
        {
            string lib = FindCs2Lib();
            if (lib == null) return "CS2 qovluğu tapılmadı";
            string cfgDir = Path.Combine(lib, Cs2Rel, "cfg");
            string cfgText = GsiCfg.Replace("3077", port.ToString());
            string file = Path.Combine(cfgDir, "gamestate_integration_cs2panel.cfg");
            if (!File.Exists(file) || File.ReadAllText(file) != cfgText)
                File.WriteAllText(file, cfgText, new UTF8Encoding(false));
            return "Config hazırdır: " + cfgDir;
        }
        catch (Exception ex) { return "Config xətası: " + ex.Message; }
    }

    // ---------- console.log izləmə (-condebug ilə) ----------
    // Öləndə CS2 konsola "Damage Taken from ..." xülasəsi yazır. Fayl yalnız oxunur.
    void StartConsoleTail()
    {
        var t = new Thread(delegate ()
        {
            long pos = -1;
            string rest = "";
            string lib = null;
            while (true)
            {
                try
                {
                    if (lib == null) lib = FindCs2Lib();
                    string file = lib == null ? null : Path.Combine(lib, Cs2Rel, "console.log");
                    if (file != null && File.Exists(file))
                    {
                        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        {
                            if (pos < 0) pos = fs.Length;
                            if (fs.Length < pos) { pos = 0; rest = ""; }
                            if (fs.Length > pos)
                            {
                                fs.Seek(pos, SeekOrigin.Begin);
                                byte[] buf = new byte[Math.Min(fs.Length - pos, 1 << 20)];
                                int n = fs.Read(buf, 0, buf.Length);
                                pos += n;
                                string text = rest + Encoding.UTF8.GetString(buf, 0, n);
                                int last = text.LastIndexOf('\n');
                                rest = last < 0 ? text : text.Substring(last + 1);
                                if (last >= 0)
                                    foreach (string line in text.Substring(0, last).Split('\n'))
                                    {
                                        string l = line.Trim();
                                        if (l.Length == 0) continue;
                                        Remember(conLog, l, 400);
                                        if (l.Contains("Damage Taken from") || l.Contains("Damage Given to"))
                                            Broadcast("con", JsonStr(l));
                                    }
                            }
                        }
                    }
                }
                catch { }
                Thread.Sleep(lastState == null ? 3000 : 250);
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    bool ConsoleLogExists()
    {
        string lib = FindCs2Lib();
        return lib != null && File.Exists(Path.Combine(lib, Cs2Rel, "console.log"));
    }

    // ---------- Kiçik HTTP server (yalnız 127.0.0.1) ----------
    void StartServer()
    {
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        try { SetHandleInformation(listener.Server.Handle, 1 /* HANDLE_FLAG_INHERIT */, 0); } catch { }
        var t = new Thread(delegate ()
        {
            while (true)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); } catch { return; }
                ThreadPool.QueueUserWorkItem(delegate { Handle(c); });
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    static int HeaderEnd(byte[] b, int len)
    {
        for (int i = 0; i + 3 < len; i++)
            if (b[i] == 13 && b[i + 1] == 10 && b[i + 2] == 13 && b[i + 3] == 10) return i;
        return -1;
    }

    void Handle(TcpClient c)
    {
        bool keep = false;
        try
        {
            c.NoDelay = true;
            NetworkStream ns = c.GetStream();
            ns.ReadTimeout = 10000;
            ns.WriteTimeout = 3000;

            var buf = new MemoryStream();
            byte[] chunk = new byte[8192];
            int end = -1;
            while (end < 0)
            {
                int n = ns.Read(chunk, 0, chunk.Length);
                if (n <= 0) return;
                buf.Write(chunk, 0, n);
                end = HeaderEnd(buf.GetBuffer(), (int)buf.Length);
                if (buf.Length > 65536) return;
            }
            byte[] all = buf.ToArray();
            string[] lines = Encoding.ASCII.GetString(all, 0, end).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] rl = lines[0].Split(' ');
            string method = rl[0];
            string path = rl.Length > 1 ? rl[1] : "/";
            int q = path.IndexOf('?');
            if (q >= 0) path = path.Substring(0, q);
            int len = 0;
            foreach (string l in lines)
                if (l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    int.TryParse(l.Substring(15).Trim(), out len);

            var body = new MemoryStream();
            body.Write(all, end + 4, all.Length - end - 4);
            while (body.Length < len)
            {
                int n = ns.Read(chunk, 0, chunk.Length);
                if (n <= 0) break;
                body.Write(chunk, 0, n);
            }
            string text = Encoding.UTF8.GetString(body.ToArray());

            if (method == "POST" && path == "/gsi")
            {
                if (text.Contains("\"cs2panel\""))
                {
                    // JSON sətirlərarası boşluqları SSE üçün bir sətrə yığırıq
                    string flat = text.Replace("\r", " ").Replace("\n", " ");
                    lastState = flat;
                    Remember(gsiLog, flat, 250);
                    Broadcast("gsi", flat);
                }
                Send(ns, 200, "text/plain", "ok");
            }
            else if (method == "GET" && path == "/events")
            {
                byte[] h = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-cache\r\nConnection: keep-alive\r\n\r\nretry: 1000\n\n");
                ns.Write(h, 0, h.Length);
                lock (clientsLock)
                {
                    if (lastState != null)
                    {
                        byte[] s = Encoding.UTF8.GetBytes("event: gsi\ndata: " + lastState + "\n\n");
                        ns.Write(s, 0, s.Length);
                    }
                    clients.Add(ns);
                }
                keep = true;
            }
            else if (method == "GET" && (path == "/" || path == "/index.html"))
            {
                string f = Path.Combine(baseDir, "panel.html");
                Send(ns, 200, "text/html; charset=utf-8", File.Exists(f) ? File.ReadAllText(f, Encoding.UTF8) : "panel.html tapilmadi");
            }
            else if (method == "GET" && path == "/records")
            {
                string f = Path.Combine(baseDir, "records.json");
                Send(ns, 200, "application/json; charset=utf-8", File.Exists(f) ? File.ReadAllText(f, Encoding.UTF8) : "{}");
            }
            else if (method == "POST" && path == "/records")
            {
                string f = Path.Combine(baseDir, "records.json");
                File.WriteAllText(f + ".tmp", text, new UTF8Encoding(false));
                if (File.Exists(f)) File.Delete(f);
                File.Move(f + ".tmp", f);
                Send(ns, 200, "text/plain", "ok");
            }
            else if (method == "GET" && path == "/config")
            {
                Send(ns, 200, "application/json; charset=utf-8",
                    "{\"lang\":" + JsonStr(Cs2Language()) + ",\"conlog\":" + (ConsoleLogExists() ? "true" : "false") + "}");
            }
            else if (method == "GET" && path.StartsWith("/maps/"))
            {
                // İstifadəçinin öz xəritə şəkilləri: <quraşdırma qovluğu>\maps\de_mirage.png
                string name = Path.GetFileName(Uri.UnescapeDataString(path.Substring(6)));
                string f = Path.Combine(Path.Combine(baseDir, "maps"), name);
                string ext = Path.GetExtension(name).ToLowerInvariant();
                string type = ext == ".png" ? "image/png" : ext == ".webp" ? "image/webp" : (ext == ".jpg" || ext == ".jpeg") ? "image/jpeg" : null;
                if (type != null && File.Exists(f)) Send(ns, 200, type, File.ReadAllBytes(f));
                else Send(ns, 404, "text/plain", "not found");
            }
            else if (method == "GET" && path.StartsWith("/icons/"))
            {
                // CS2-nin öz ikonları (oyun fayllarından çıxarılıb): icons\equipment\ak47.svg, icons\hud\armor.svg
                string[] parts = Uri.UnescapeDataString(path.Substring(7)).Split('/');
                string f = null;
                if (parts.Length == 2 && (parts[0] == "equipment" || parts[0] == "hud" || parts[0] == "agents"))
                    f = Path.Combine(Path.Combine(Path.Combine(baseDir, "icons"), parts[0]), Path.GetFileName(parts[1]));
                string ext = f == null ? "" : Path.GetExtension(f).ToLowerInvariant();
                string type = ext == ".svg" ? "image/svg+xml" : ext == ".png" ? "image/png" : null;
                if (type != null && File.Exists(f)) Send(ns, 200, type, File.ReadAllBytes(f));
                else Send(ns, 404, "text/plain", "not found");
            }
            else if (method == "GET" && path == "/ocr")
            {
                // Çəkilmiş şəkildən mətn: Windows-un öz OCR-i (ocr.ps1). Nəticə söz + koordinat JSON-u.
                string oq = rl.Length > 1 ? rl[1] : "";
                Match fm = Regex.Match(oq, "[?&]file=([^&]+)");
                Match sm = Regex.Match(oq, "[?&]scale=(\\d)");
                string f = fm.Success ? Path.Combine(Path.Combine(baseDir, "roundshots"), Path.GetFileName(Uri.UnescapeDataString(fm.Groups[1].Value))) : null;
                // əlavə: kəsik sahə (x,y,w,h) və rəng rejimi (light | gb)
                var extra = new StringBuilder();
                foreach (string pn in new[] { "x", "y", "w", "h", "thr" })
                {
                    Match pm = Regex.Match(oq, "[?&]" + pn + "=(\\d{1,4})");
                    if (pm.Success) extra.Append(" -" + pn + " " + pm.Groups[1].Value);
                }
                if (Regex.IsMatch(oq, "[?&]mode=gb")) extra.Append(" -mode gb");
                if (f == null || !File.Exists(f)) Send(ns, 404, "text/plain", "not found");
                else Send(ns, 200, "application/json; charset=utf-8", RunOcr(f, (sm.Success ? sm.Groups[1].Value : "3") + extra));
            }
            else if (method == "GET" && path == "/equipment-list")
            {
                var sb = new StringBuilder("[");
                string dir = Path.Combine(Path.Combine(baseDir, "icons"), "equipment");
                if (Directory.Exists(dir))
                    foreach (string f in Directory.GetFiles(dir, "*.svg"))
                    { if (sb.Length > 1) sb.Append(','); sb.Append(JsonStr(Path.GetFileNameWithoutExtension(f))); }
                Send(ns, 200, "application/json; charset=utf-8", sb.Append(']').ToString());
            }
            else if (method == "GET" && path == "/agents-list")
            {
                var sb = new StringBuilder("[");
                string dir = Path.Combine(Path.Combine(baseDir, "icons"), "agents");
                if (Directory.Exists(dir))
                {
                    string[] fs = Directory.GetFiles(dir, "*.png");
                    Array.Sort(fs);
                    foreach (string f in fs) { if (sb.Length > 1) sb.Append(','); sb.Append(JsonStr(Path.GetFileNameWithoutExtension(f))); }
                }
                Send(ns, 200, "application/json; charset=utf-8", sb.Append(']').ToString());
            }
            else if (method == "GET" && path == "/sounds-list")
            {
                // İstifadəçinin öz səs faylları: <quraşdırma qovluğu>\sounds\double.mp3 və s.
                var sb = new StringBuilder("[");
                string dir = Path.Combine(baseDir, "sounds");
                if (Directory.Exists(dir))
                    foreach (string f in Directory.GetFiles(dir))
                        if (SoundType(f) != null) { if (sb.Length > 1) sb.Append(','); sb.Append(JsonStr(Path.GetFileName(f))); }
                Send(ns, 200, "application/json; charset=utf-8", sb.Append(']').ToString());
            }
            else if (method == "GET" && path.StartsWith("/sounds/"))
            {
                string name = Path.GetFileName(Uri.UnescapeDataString(path.Substring(8)));
                string f = Path.Combine(Path.Combine(baseDir, "sounds"), name);
                string type = SoundType(f);
                if (type != null && File.Exists(f)) Send(ns, 200, type, File.ReadAllBytes(f));
                else Send(ns, 404, "text/plain", "not found");
            }
            else if (path == "/roundshot")
            {
                // Raund sonunda CS2-nin üst hissəsini (komandalar + zərər nişanları) çəkir.
                // Yalnız ekran şəkli — OBS kimi; oyunun yaddaşına və girişinə toxunmur.
                string r = "";
                Match qm = Regex.Match(rl.Length > 1 ? rl[1] : "", "[?&]r=(\\d+)");
                if (qm.Success) r = qm.Groups[1].Value;
                string name = CaptureRoundShot(r, Regex.IsMatch(rl.Length > 1 ? rl[1] : "", "[?&]kind=killfeed") ? "killfeed" : "round");
                if (name == null) Send(ns, 409, "text/plain", "cs2 not in foreground");
                else Send(ns, 200, "text/plain", name);
            }
            else if (method == "GET" && path.StartsWith("/roundshots/"))
            {
                string f = Path.Combine(Path.Combine(baseDir, "roundshots"), Path.GetFileName(Uri.UnescapeDataString(path.Substring(12))));
                if (f.EndsWith(".png") && File.Exists(f)) Send(ns, 200, "image/png", File.ReadAllBytes(f));
                else Send(ns, 404, "text/plain", "not found");
            }
            else if (path == "/dump")
            {
                DumpDebug();
                Send(ns, 200, "text/plain", "ok");
            }
            else if (path == "/open")
            {
                ui.Post(delegate { OpenPanel(); }, null);
                Send(ns, 200, "text/plain", "ok");
            }
            else Send(ns, 404, "text/plain", "not found");
        }
        catch { }
        finally
        {
            if (!keep) { try { c.Close(); } catch { } }
        }
    }

    static string SoundType(string f)
    {
        switch (Path.GetExtension(f).ToLowerInvariant())
        {
            case ".mp3": return "audio/mpeg";
            case ".ogg": return "audio/ogg";
            case ".wav": return "audio/wav";
            case ".m4a": return "audio/mp4";
            default: return null;
        }
    }

    static void Send(Stream s, int code, string type, string body)
    {
        Send(s, code, type, Encoding.UTF8.GetBytes(body));
    }

    static void Send(Stream s, int code, string type, byte[] b)
    {
        byte[] h = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + (code == 200 ? " OK" : " Not Found") +
            "\r\nContent-Type: " + type + "\r\nContent-Length: " + b.Length +
            "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        s.Write(h, 0, h.Length);
        s.Write(b, 0, b.Length);
    }

    void Broadcast(string evt, string data)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(evt == null ? ": ping\n\n" : "event: " + evt + "\ndata: " + data + "\n\n");
        lock (clientsLock)
        {
            for (int i = clients.Count - 1; i >= 0; i--)
            {
                try { clients[i].Write(bytes, 0, bytes.Length); }
                catch
                {
                    try { clients[i].Close(); } catch { }
                    clients.RemoveAt(i);
                }
            }
        }
    }

    // ---------- Tray ikonu ----------
    static Icon MakeIcon()
    {
        var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using (var br = new SolidBrush(Color.FromArgb(255, 138, 31))) g.FillEllipse(br, 1, 1, 30, 30);
            using (var f = new Font("Segoe UI", 11, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString("CS", f, Brushes.White, new RectangleF(0, 0, 32, 32), sf);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    void ExitApp()
    {
        tray.Visible = false;
        ClosePanel();
        try { listener.Stop(); } catch { }
        ExitThread();
        Environment.Exit(0);
    }
}

class HotkeyWindow : NativeWindow, IDisposable
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    readonly Action onPress;
    public readonly bool Ok;

    public HotkeyWindow(uint vk, Action onPress)
    {
        this.onPress = onPress;
        CreateHandle(new CreateParams());
        Ok = RegisterHotKey(Handle, 1, 0x4000 /* MOD_NOREPEAT */, vk);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312) onPress();
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        try { UnregisterHotKey(Handle, 1); DestroyHandle(); } catch { }
    }
}
