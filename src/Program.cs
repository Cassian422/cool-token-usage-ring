// Cool Token Usage Ring : anneau d'utilisation de Claude Code dans la zone de notification de Windows 11.
// Projet indépendant, sans lien avec Anthropic. Aucun accès réseau, aucun jeton de connexion lu.
// - survol / clic : popup d'utilisation (lue dans ~/.claude/projects/*.jsonl)
// - double-clic   : ouvre Claude Code dans un terminal
// - 2e icône      : langue du clavier (rangée dans la petite flèche)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using UIA = System.Windows.Automation;

namespace CoolTokenUsageRing
{
    // ───────────────────────────── Win32 ─────────────────────────────
    static class Native
    {
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("shell32.dll")] public static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER id, out RECT r);
        [DllImport("kernel32.dll")] public static extern bool AttachConsole(uint pid);
        [DllImport("kernel32.dll")] public static extern bool FreeConsole();
        [DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32 pe);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32 pe);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PROCESSENTRY32
        {
            public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase; public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        // pid → pid du parent
        public static Dictionary<int, int> Parents()
        {
            var d = new Dictionary<int, int>();
            IntPtr snap = CreateToolhelp32Snapshot(2, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return d;
            try
            {
                var pe = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32)) };
                if (Process32FirstW(snap, ref pe))
                    do { d[(int)pe.th32ProcessID] = (int)pe.th32ParentProcessID; } while (Process32NextW(snap, ref pe));
            }
            finally { CloseHandle(snap); }
            return d;
        }

        // Fenêtre visible qui affiche la console d'un processus (Windows Terminal, conhost, VS Code…)
        public static IntPtr WindowOfConsoleProcess(int pid)
        {
            try
            {
                FreeConsole();
                if (AttachConsole((uint)pid))
                {
                    IntPtr h = GetConsoleWindow();
                    FreeConsole();
                    if (h != IntPtr.Zero)
                    {
                        IntPtr root = GetAncestor(h, 3 /*GA_ROOTOWNER*/);
                        if (root != IntPtr.Zero && IsWindowVisible(root)) return root;
                        if (IsWindowVisible(h)) return h;
                    }
                }
            }
            catch { }
            // Secours : on remonte les parents jusqu'à un processus qui a une fenêtre
            try
            {
                var par = Parents(); int p = pid;
                for (int i = 0; i < 8; i++)
                {
                    try
                    {
                        using (var pr = Process.GetProcessById(p))
                            if (!pr.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) && pr.MainWindowHandle != IntPtr.Zero && IsWindowVisible(pr.MainWindowHandle))
                                return pr.MainWindowHandle;
                    }
                    catch { }
                    int pp; if (!par.TryGetValue(p, out pp) || pp == 0 || pp == p) break; p = pp;
                }
            }
            catch { }
            return IntPtr.Zero;
        }

        public static void BringToFront(IntPtr h)
        {
            if (IsIconic(h)) ShowWindow(h, 9 /*SW_RESTORE*/);
            if (!SetForegroundWindow(h))
            {
                keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero); // Alt : débloque le premier plan
                SetForegroundWindow(h);
            }
        }

        public static string TitleOf(IntPtr h) { var sb = new StringBuilder(256); GetWindowText(h, sb, 256); return sb.ToString(); }

        [StructLayout(LayoutKind.Sequential)]
        public struct NOTIFYICONIDENTIFIER { public uint cbSize; public IntPtr hWnd; public uint uID; public Guid guidItem; }
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int L, T, R, B; }

        public static string ClassOf(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, 256); return sb.ToString(); }

        // Coins arrondis Windows 11 + couleur de bordure
        public static void Round(IntPtr h, Color border)
        {
            try
            {
                int v = 2; DwmSetWindowAttribute(h, 33, ref v, 4);
                int c = border.R | (border.G << 8) | (border.B << 16); DwmSetWindowAttribute(h, 34, ref c, 4);
            }
            catch { }
        }

        static readonly FieldInfo fId = typeof(NotifyIcon).GetField("id", BindingFlags.NonPublic | BindingFlags.Instance);
        static readonly FieldInfo fWin = typeof(NotifyIcon).GetField("window", BindingFlags.NonPublic | BindingFlags.Instance);
        public static int IconId(NotifyIcon ni) { try { return (int)fId.GetValue(ni); } catch { return -1; } }

        public static Rectangle IconRect(NotifyIcon ni)
        {
            try
            {
                var win = (NativeWindow)fWin.GetValue(ni);
                var id = new NOTIFYICONIDENTIFIER { cbSize = (uint)Marshal.SizeOf(typeof(NOTIFYICONIDENTIFIER)), hWnd = win.Handle, uID = (uint)IconId(ni) };
                RECT r;
                if (Shell_NotifyIconGetRect(ref id, out r) == 0 && r.R > r.L) return Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
            }
            catch { }
            return Rectangle.Empty;
        }

        public static void ShowMenu(NotifyIcon ni)
        {
            try { typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(ni, null); } catch { }
        }

        // ── Fenêtre « layered » à transparence par pixel (UpdateLayeredWindow) : coins lisses + fondu
        [DllImport("user32.dll", SetLastError = true)] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int W, H; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLENDFUNCTION { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
        static bool ulwWarned;

        // Affiche une image ARGB (alpha par pixel) dans la fenêtre, avec une opacité globale (fondu)
        public static void PushLayered(IntPtr h, Bitmap bmp, int x, int y, byte alpha)
        {
            IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), hb = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                // DIB 32 bits « top-down » remplie avec les pixels PRÉMULTIPLIÉS (GetHbitmap aplatissait l'alpha sur du noir)
                int w = bmp.Width, bh = bmp.Height;
                var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)), biWidth = w, biHeight = -bh, biPlanes = 1, biBitCount = 32 };
                IntPtr bits;
                hb = CreateDIBSection(screen, ref bi, 0, out bits, IntPtr.Zero, 0);
                if (hb == IntPtr.Zero) return;
                var data = bmp.LockBits(new Rectangle(0, 0, w, bh), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                try
                {
                    var row = new byte[w * 4];
                    for (int y2 = 0; y2 < bh; y2++)
                    {
                        Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y2 * data.Stride), row, 0, row.Length);
                        Marshal.Copy(row, 0, new IntPtr(bits.ToInt64() + (long)y2 * w * 4), row.Length);
                    }
                }
                finally { bmp.UnlockBits(data); }
                old = SelectObject(mem, hb);
                var size = new SIZE { W = bmp.Width, H = bmp.Height }; var src = new POINT(); var dst = new POINT { X = x, Y = y };
                var bf = new BLENDFUNCTION { Op = 0, Flags = 0, Alpha = alpha, Format = 1 /*AC_SRC_ALPHA*/ };
                bool ok = UpdateLayeredWindow(h, screen, ref dst, ref size, mem, ref src, 0, ref bf, 2 /*ULW_ALPHA*/);
                if (!ok && !ulwWarned) { ulwWarned = true; App.Log("UpdateLayeredWindow a échoué : erreur " + Marshal.GetLastWin32Error() + ", exstyle " + GetWindowLong(h, -20).ToString("X")); }
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(mem, old);
                if (hb != IntPtr.Zero) DeleteObject(hb);
                DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen);
            }
        }
    }

    // ───────────────────────────── Thèmes ─────────────────────────────
    class Theme
    {
        public string Id, Name; public Color Bg, Card, CardHi, Text, Sub, Accent, Accent2, Border, OnAccent;
        public Theme(string id, string name, int bg, int card, int cardHi, int text, int sub, int accent, int accent2, int border, int onAccent)
        {
            Id = id; Name = name; Bg = C(bg); Card = C(card); CardHi = C(cardHi); Text = C(text); Sub = C(sub);
            Accent = C(accent); Accent2 = C(accent2); Border = C(border); OnAccent = C(onAccent);
        }
        static Color C(int v) { return Color.FromArgb(255, (v >> 16) & 255, (v >> 8) & 255, v & 255); }

        // Copie « verre » : fond et cartes en partie transparents (le flou passe à travers)
        public Theme Glass(int bgA, int cardA, int hiA)
        {
            var t = (Theme)MemberwiseClone();
            t.Bg = Color.FromArgb(bgA, Bg); t.Card = Color.FromArgb(cardA, Card); t.CardHi = Color.FromArgb(hiA, CardHi);
            return t;
        }
    }

    static class Themes
    {
        public static readonly Theme[] All =
        {
            new Theme("orange", "Orange",  0x1F1E1D, 0x2A2927, 0x383633, 0xF5F4EF, 0xA8A29E, 0xD97757, 0xE8B49A, 0x3A3835, 0x1F1E1D),
            new Theme("clair",  "Clair",   0xFAF9F5, 0xF0EEE6, 0xE5E2D8, 0x1F1E1D, 0x6B6862, 0xC96442, 0xE0A080, 0xDDD9CE, 0xFFFFFF),
            new Theme("noir",   "Noir pur",0x000000, 0x0F0F0F, 0x1C1C1C, 0xFFFFFF, 0x8A8A8A, 0xD97757, 0xF2C2A8, 0x222222, 0x000000),
            new Theme("violet", "Violet",  0x15112A, 0x211B3C, 0x2E2652, 0xF1EDFF, 0xA79FCC, 0xB49CFF, 0x7FD3FF, 0x2E2652, 0x15112A),
            new Theme("ocean",  "Océan",   0x0B1620, 0x12222F, 0x1B3142, 0xE8F4FA, 0x8FA8B8, 0x4FC3F7, 0x7CF0C8, 0x1E3446, 0x0B1620),
            new Theme("neon",   "Néon",    0x08080C, 0x111118, 0x1C1C27, 0xF4F4FF, 0x8C8CA6, 0x39FF88, 0xFF4FD8, 0x22222E, 0x08080C),
        };
        public static Theme Get(string id) { return All.FirstOrDefault(t => t.Id == id) ?? All[0]; }

        // Niveau de transparence du popup : 0 = opaque, 1 = moyenne, 2 = forte
        static readonly Dictionary<string, Theme> glass = new Dictionary<string, Theme>();
        public static Theme Get(string id, int level)
        {
            var t = Get(id);
            if (level <= 0 || level >= 3) return t; // 3 = Hyprland : thème opaque, tout le popup est posé à 85 %
            string k = t.Id + level; Theme g;
            if (!glass.TryGetValue(k, out g))
            {
                g = level == 1 ? t.Glass(175, 110, 140) : t.Glass(120, 90, 120);
                glass[k] = g;
            }
            return g;
        }
    }

    // ───────────────────────────── Réglages ─────────────────────────────
    class Settings
    {
        public string Theme = "orange";
        public bool HoverOpen = true;
        public int HoverDelay = 350;
        public string Terminal = "wt";
        public string Folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public bool LangIcon = false;
        public bool HideSysLang = false;
        public bool PromoteDone = false;
        public int WeekDay = 0;          // jour du reset hebdo (0 = lundi … 6 = dimanche), comme dans /usage
        public int WeekMin = 0;           // heure du reset en minutes
        public int StatsTab = 0;          // onglet de stats : 0 = aujourd'hui, 1 = semaine, 2 = tout
        public bool RingWeek = false;     // anneau de l'icône : false = limite de 5 h, true = semaine
        public int Glass = 1;             // popup : 0 = opaque, 1 = transparence moyenne + flou, 2 = forte, 3 = flou Hyprland (HyprBlur)
        public bool Clock = false;        // horloge de la barre des tâches redessinée avec les millisecondes (TaskbarClock)

        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CoolTokenUsageRing"); } }
        static string FilePath { get { return Path.Combine(Dir, "reglages.ini"); } }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int i = line.IndexOf('='); if (i < 0) continue;
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    switch (k)
                    {
                        case "Theme": s.Theme = v; break;
                        case "HoverOpen": s.HoverOpen = v == "1"; break;
                        case "HoverDelay": int.TryParse(v, out s.HoverDelay); break;
                        case "Terminal": s.Terminal = v; break;
                        case "Folder": if (v.Length > 0) s.Folder = v; break;
                        case "LangIcon": s.LangIcon = v == "1"; break;
                        case "HideSysLang": s.HideSysLang = v == "1"; break;
                        case "PromoteDone": s.PromoteDone = v == "1"; break;
                        case "WeekDay": int.TryParse(v, out s.WeekDay); break;
                        case "WeekMin": int.TryParse(v, out s.WeekMin); break;
                        case "StatsTab": int.TryParse(v, out s.StatsTab); if (s.StatsTab < 0 || s.StatsTab > 2) s.StatsTab = 0; break;
                        case "RingWeek": s.RingWeek = v == "1"; break;
                        case "Glass": int.TryParse(v, out s.Glass); if (s.Glass < 0 || s.Glass > 3) s.Glass = 1; break;
                        case "Clock": s.Clock = v == "1"; break;
                    }
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var sb = new StringBuilder();
                sb.AppendLine("Theme=" + Theme);
                sb.AppendLine("HoverOpen=" + (HoverOpen ? 1 : 0));
                sb.AppendLine("HoverDelay=" + HoverDelay);
                sb.AppendLine("Terminal=" + Terminal);
                sb.AppendLine("Folder=" + Folder);
                sb.AppendLine("LangIcon=" + (LangIcon ? 1 : 0));
                sb.AppendLine("HideSysLang=" + (HideSysLang ? 1 : 0));
                sb.AppendLine("PromoteDone=" + (PromoteDone ? 1 : 0));
                sb.AppendLine("WeekDay=" + WeekDay);
                sb.AppendLine("WeekMin=" + WeekMin);
                sb.AppendLine("StatsTab=" + StatsTab);
                sb.AppendLine("RingWeek=" + (RingWeek ? 1 : 0));
                sb.AppendLine("Glass=" + Glass);
                sb.AppendLine("Clock=" + (Clock ? 1 : 0));
                File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public static bool Startup
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("CoolTokenUsageRing") != null; }
            set
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    if (value) k.SetValue("CoolTokenUsageRing", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("CoolTokenUsageRing", false);
                }
            }
        }
    }

    // ───────────────────────────── Statistiques ─────────────────────────────
    class Entry { public long T; public string Model = "", Session = ""; public long In, Out, CW, CR; public int Tools; }

    class Snap
    {
        public bool Ready;
        public long TodayTok, TodayOut; public int TodayMsgs, TodayPrompts, TodayTools, TodaySessions;
        public long[] DayTok = new long[7]; public int[] DayMsgs = new int[7]; public DateTime[] Days = new DateTime[7];
        public List<KeyValuePair<string, long>> Models = new List<KeyValuePair<string, long>>();
        public bool BlockActive; public DateTime BlockStart, BlockEnd; public long BlockTok; public int BlockMsgs;
        public long AllTok, WeekTok; public int AllMsgs, Streak; public DateTime FirstDay;
        public DateTime CalStart, CalEnd; public long CalTok, PrevTok; public int CalMsgs;
        // Onglets de stats : 0 = aujourd'hui, 1 = semaine Claude (depuis le reset hebdo), 2 = depuis le début
        public long[] RTok = new long[3]; public int[] RPrompts = new int[3], RMsgs = new int[3], RTools = new int[3];
    }

    class Scanner
    {
        readonly string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");
        readonly string cachePath = Path.Combine(Settings.Dir, "cache.tsv");
        readonly Dictionary<string, long> offsets = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();
        readonly Dictionary<string, long> prompts = new Dictionary<string, long>();
        readonly object lk = new object();
        bool loaded;
        public static int WeekDay = 0, WeekMin = 0;
        public static DateTime RealR5 = DateTime.MinValue, RealR7 = DateTime.MinValue; // resets réels (heure locale)

        public Snap Scan()
        {
            lock (lk)
            {
                if (!loaded) { LoadCache(); loaded = true; }
                bool changed = false;
                if (Directory.Exists(root))
                {
                    foreach (var f in Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories))
                    {
                        long len;
                        try { len = new FileInfo(f).Length; } catch { continue; }
                        long off; offsets.TryGetValue(f, out off);
                        if (len < off) off = 0;
                        if (len == off) continue;
                        try { offsets[f] = ReadFrom(f, off); changed = true; } catch { }
                    }
                }
                if (changed) SaveCache();
                return Compute();
            }
        }

        // Tokens affichés : SANS les relectures du cache (≈ 96 % du total brut, presque gratuites sur la limite → chiffres irréalistes)
        static long Counted(Entry e) { return e.In + e.Out + e.CW; }

        long ReadFrom(string path, long off)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                fs.Seek(off, SeekOrigin.Begin);
                var buf = new byte[1 << 22];
                var carry = new MemoryStream();
                long total = 0; int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    total += n;
                    int start = 0;
                    for (int i = 0; i < n; i++)
                    {
                        if (buf[i] != (byte)'\n') continue;
                        string line;
                        if (carry.Length > 0)
                        {
                            carry.Write(buf, start, i - start);
                            line = Encoding.UTF8.GetString(carry.GetBuffer(), 0, (int)carry.Length);
                            carry.SetLength(0);
                        }
                        else line = Encoding.UTF8.GetString(buf, start, i - start);
                        Line(line);
                        start = i + 1;
                    }
                    carry.Write(buf, start, n - start);
                }
                return off + total - carry.Length;
            }
        }

        // Recherche d'une clé JSON non échappée (pas à l'intérieur d'une chaîne de texte)
        static int Find(string l, string k, int from)
        {
            int i = from;
            while ((i = l.IndexOf(k, i, StringComparison.Ordinal)) >= 0)
            {
                if (i == 0 || l[i - 1] != '\\') return i;
                i += k.Length;
            }
            return -1;
        }
        static int FindLast(string l, string k)
        {
            int i = l.Length - 1;
            while (i >= 0)
            {
                int j = l.LastIndexOf(k, i, StringComparison.Ordinal);
                if (j < 0) return -1;
                if (j == 0 || l[j - 1] != '\\') return j;
                i = j - 1;
            }
            return -1;
        }
        static string StrAt(string l, int idx, string k)
        {
            if (idx < 0) return null;
            int a = idx + k.Length, b = l.IndexOf('"', a);
            return b > a ? l.Substring(a, b - a) : null;
        }
        static long Num(string l, string k, int from)
        {
            int i = Find(l, k, from); if (i < 0) return 0;
            i += k.Length; long v = 0;
            while (i < l.Length && l[i] >= '0' && l[i] <= '9') { v = v * 10 + (l[i] - '0'); i++; }
            return v;
        }
        static long Ticks(string ts)
        {
            DateTime d;
            if (ts != null && DateTime.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d)) return d.Ticks;
            return 0;
        }

        void Line(string l)
        {
            if (l.Length < 30) return;
            if (Find(l, "\"role\":\"assistant\"", 0) >= 0)
            {
                int u = FindLast(l, "\"usage\":{"); if (u < 0) return;
                string model = StrAt(l, Find(l, "\"model\":\"", 0), "\"model\":\"");
                if (model == null || model.StartsWith("<")) return;
                string id = null;
                for (int i = Find(l, "\"id\":\"msg_", 0); i >= 0; i = -1) id = StrAt(l, i, "\"id\":\"");
                if (id == null) id = StrAt(l, FindLast(l, "\"uuid\":\""), "\"uuid\":\"");
                if (id == null) return;
                long t = Ticks(StrAt(l, FindLast(l, "\"timestamp\":\""), "\"timestamp\":\""));
                if (t == 0) return;
                int tools = 0;
                for (int i = Find(l, "\"type\":\"tool_use\"", 0); i >= 0; i = Find(l, "\"type\":\"tool_use\"", i + 10)) tools++;
                Entry e;
                if (!entries.TryGetValue(id, out e))
                {
                    e = new Entry { T = t, Model = model, Session = StrAt(l, FindLast(l, "\"sessionId\":\""), "\"sessionId\":\"") ?? "" };
                    entries[id] = e;
                }
                e.In = Math.Max(e.In, Num(l, "\"input_tokens\":", u));
                e.Out = Math.Max(e.Out, Num(l, "\"output_tokens\":", u));
                e.CW = Math.Max(e.CW, Num(l, "\"cache_creation_input_tokens\":", u));
                e.CR = Math.Max(e.CR, Num(l, "\"cache_read_input_tokens\":", u));
                e.Tools += tools;
            }
            else if (Find(l, "\"role\":\"user\"", 0) >= 0)
            {
                if (l.Contains("\"tool_result\"") || Find(l, "\"isMeta\":true", 0) >= 0 || Find(l, "\"isCompactSummary\":true", 0) >= 0) return;
                string uuid = StrAt(l, FindLast(l, "\"uuid\":\""), "\"uuid\":\"");
                long t = Ticks(StrAt(l, FindLast(l, "\"timestamp\":\""), "\"timestamp\":\""));
                if (uuid != null && t != 0) prompts[uuid] = t;
            }
        }

        void LoadCache()
        {
            try
            {
                if (!File.Exists(cachePath)) return;
                foreach (var line in File.ReadLines(cachePath, Encoding.UTF8))
                {
                    var p = line.Split('\t');
                    if (p[0] == "F" && p.Length >= 3) offsets[p[1]] = long.Parse(p[2]);
                    else if (p[0] == "E" && p.Length >= 10)
                        entries[p[1]] = new Entry { T = long.Parse(p[2]), Model = p[3], In = long.Parse(p[4]), Out = long.Parse(p[5]), CW = long.Parse(p[6]), CR = long.Parse(p[7]), Tools = int.Parse(p[8]), Session = p[9] };
                    else if (p[0] == "P" && p.Length >= 3) prompts[p[1]] = long.Parse(p[2]);
                }
            }
            catch { offsets.Clear(); entries.Clear(); prompts.Clear(); }
        }

        void SaveCache()
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                var sb = new StringBuilder();
                foreach (var kv in offsets) sb.Append("F\t").Append(kv.Key).Append('\t').Append(kv.Value).Append('\n');
                foreach (var kv in entries)
                {
                    var e = kv.Value;
                    sb.Append("E\t").Append(kv.Key).Append('\t').Append(e.T).Append('\t').Append(e.Model).Append('\t').Append(e.In).Append('\t').Append(e.Out)
                      .Append('\t').Append(e.CW).Append('\t').Append(e.CR).Append('\t').Append(e.Tools).Append('\t').Append(e.Session).Append('\n');
                }
                foreach (var kv in prompts) sb.Append("P\t").Append(kv.Key).Append('\t').Append(kv.Value).Append('\n');
                File.WriteAllText(cachePath + ".tmp", sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(cachePath)) File.Delete(cachePath);
                File.Move(cachePath + ".tmp", cachePath);
            }
            catch { }
        }

        public static string Pretty(string model)
        {
            var m = Regex.Match(model, @"^claude-([a-z]+)-(\d+)(?:-(\d{1,2}))?(?:-\d{8})?$");
            if (m.Success)
            {
                string n = char.ToUpper(m.Groups[1].Value[0]) + m.Groups[1].Value.Substring(1);
                return n + " " + m.Groups[2].Value + (m.Groups[3].Success ? "." + m.Groups[3].Value : "");
            }
            return model.Replace("claude-", "");
        }

        Snap Compute()
        {
            var s = new Snap { Ready = true };
            var now = DateTime.Now; var today = now.Date;
            for (int i = 0; i < 7; i++) s.Days[i] = today.AddDays(i - 6);
            var sessions = new HashSet<string>();
            var models = new Dictionary<string, long>();
            var active = new HashSet<DateTime>();
            var list = new List<KeyValuePair<DateTime, Entry>>(entries.Count);
            s.FirstDay = today;
            foreach (var e in entries.Values)
            {
                var lt = new DateTime(e.T, DateTimeKind.Utc).ToLocalTime();
                long tot = Counted(e);
                s.AllTok += tot; s.AllMsgs++;
                if (lt.Date < s.FirstDay) s.FirstDay = lt.Date;
                active.Add(lt.Date);
                int d = (today - lt.Date).Days;
                if (d >= 0 && d < 7)
                {
                    s.DayTok[6 - d] += tot; s.DayMsgs[6 - d]++; s.WeekTok += tot;
                    string pm = Pretty(e.Model); long cur; models.TryGetValue(pm, out cur); models[pm] = cur + tot;
                }
                if (d == 0)
                {
                    s.TodayTok += tot; s.TodayOut += e.Out; s.TodayMsgs++; s.TodayTools += e.Tools;
                    if (e.Session.Length > 0) sessions.Add(e.Session);
                }
                list.Add(new KeyValuePair<DateTime, Entry>(lt, e));
            }
            s.TodaySessions = sessions.Count;
            s.Models = models.OrderByDescending(kv => kv.Value).ToList();

            // Semaine de la limite Claude : du jour/heure de reset (réglage) au même moment 7 jours après
            int dow = ((int)now.DayOfWeek + 6) % 7;
            var anchor = RealR7 != DateTime.MinValue ? RealR7.AddDays(-7) : today.AddDays(WeekDay - dow).AddMinutes(WeekMin);
            while (anchor > now) anchor = anchor.AddDays(-7);
            while (anchor.AddDays(7) <= now) anchor = anchor.AddDays(7);
            s.CalStart = anchor;
            s.CalEnd = s.CalStart.AddDays(7);
            var prevStart = s.CalStart.AddDays(-7);
            foreach (var kv in list)
            {
                long tot = Counted(kv.Value);
                if (kv.Key >= s.CalStart) { s.CalTok += tot; s.CalMsgs++; s.RTools[1] += kv.Value.Tools; s.RTools[2] += kv.Value.Tools; }
                else { s.RTools[2] += kv.Value.Tools; if (kv.Key >= prevStart) s.PrevTok += tot; }
            }
            // Messages tapés (prompts) par période
            foreach (var t in prompts.Values)
            {
                var lt = new DateTime(t, DateTimeKind.Utc).ToLocalTime();
                s.RPrompts[2]++;
                if (lt >= s.CalStart) s.RPrompts[1]++;
                if (lt.Date == today) s.TodayPrompts++;
            }
            s.RPrompts[0] = s.TodayPrompts;
            s.RTok[0] = s.TodayTok; s.RMsgs[0] = s.TodayMsgs; s.RTools[0] = s.TodayTools;
            s.RTok[1] = s.CalTok; s.RMsgs[1] = s.CalMsgs;
            s.RTok[2] = s.AllTok; s.RMsgs[2] = s.AllMsgs;

            // Fenêtre de 5 h (même logique que les outils de suivi : début à l'heure ronde du 1er message)
            list.Sort((a, b) => a.Key.CompareTo(b.Key));
            DateTime bStart = DateTime.MinValue, bEnd = DateTime.MinValue; long bTok = 0; int bMsg = 0;
            foreach (var kv in list)
            {
                if (kv.Key >= bEnd)
                {
                    bStart = new DateTime(kv.Key.Year, kv.Key.Month, kv.Key.Day, kv.Key.Hour, 0, 0);
                    bEnd = bStart.AddHours(5); bTok = 0; bMsg = 0;
                }
                bTok += Counted(kv.Value); bMsg++;
            }
            if (now < bEnd && now >= bStart) { s.BlockActive = true; s.BlockStart = bStart; s.BlockEnd = bEnd; s.BlockTok = bTok; s.BlockMsgs = bMsg; }
            // Vraie fenêtre connue (copie du /usage de Claude Code) → on l'utilise à la place de l'estimation
            if (RealR5 != DateTime.MinValue && now < RealR5)
            {
                s.BlockActive = true; s.BlockStart = RealR5.AddHours(-5); s.BlockEnd = RealR5; s.BlockTok = 0; s.BlockMsgs = 0;
                foreach (var kv in list)
                    if (kv.Key >= s.BlockStart) { s.BlockTok += Counted(kv.Value); s.BlockMsgs++; }
            }

            // Série de jours d'affilée
            var day = active.Contains(today) ? today : today.AddDays(-1);
            while (active.Contains(day)) { s.Streak++; day = day.AddDays(-1); }
            return s;
        }
    }

    // ───────────────────────────── Dessin ─────────────────────────────
    static class Draw
    {
        static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        public static readonly string IconFont = FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

        static bool FontExists(string n) { using (var f = new Font(n, 10)) return f.Name == n; }

        public static Font F(float px, bool bold = false)
        {
            string k = px + (bold ? "b" : "");
            Font f;
            if (!fonts.TryGetValue(k, out f)) { f = new Font(bold ? "Segoe UI Semibold" : "Segoe UI", px, GraphicsUnit.Pixel); fonts[k] = f; }
            return f;
        }
        public static Font I(float px)
        {
            string k = "i" + px; Font f;
            if (!fonts.TryGetValue(k, out f)) { f = new Font(IconFont, px, GraphicsUnit.Pixel); fonts[k] = f; }
            return f;
        }

        public static Color A(Color c, int a) { return Color.FromArgb(Math.Max(0, Math.Min(255, a)), c); }
        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static GraphicsPath RR(RectangleF r, float rad)
        {
            var p = new GraphicsPath(); float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
        public static void Fill(Graphics g, RectangleF r, float rad, Color c) { using (var p = RR(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p); }
        public static void Stroke(Graphics g, RectangleF r, float rad, Color c, float w = 1) { using (var p = RR(r, rad)) using (var pen = new Pen(c, w)) g.DrawPath(pen, p); }

        static readonly StringFormat sfL = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces };
        public static SizeF Measure(Graphics g, string s, Font f) { return g.MeasureString(s, f, 10000, sfL); }
        public static float Text(Graphics g, string s, Font f, Color c, float x, float y)
        {
            using (var b = new SolidBrush(c)) g.DrawString(s, f, b, x, y, sfL);
            return x + Measure(g, s, f).Width;
        }
        public static void TextR(Graphics g, string s, Font f, Color c, float right, float y) { Text(g, s, f, c, right - Measure(g, s, f).Width, y); }
        public static void TextC(Graphics g, string s, Font f, Color c, float cx, float y) { Text(g, s, f, c, cx - Measure(g, s, f).Width / 2, y); }
        public static string Ellipsis(Graphics g, string s, Font f, float maxW)
        {
            if (Measure(g, s, f).Width <= maxW) return s;
            while (s.Length > 4 && Measure(g, "…" + s, f).Width > maxW) s = s.Substring(1);
            return "…" + s;
        }

        // Logo : anneau rempli aux trois quarts
        public static void Ring(Graphics g, float cx, float cy, float r, Color c)
        {
            float th = Math.Max(1.5f, r * 0.36f), rr = r - th / 2;
            using (var p = new Pen(A(c, 70), th)) g.DrawEllipse(p, cx - rr, cy - rr, rr * 2, rr * 2);
            using (var p = new Pen(c, th) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(p, cx - rr, cy - rr, rr * 2, rr * 2, -90, 260);
        }

        public static string Tok(long n)
        {
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            if (n >= 1000000000) return (n / 1e9).ToString(n >= 10000000000 ? "0" : "0.0", fr) + " Md";
            if (n >= 1000000) return (n / 1e6).ToString(n >= 100000000 ? "0" : "0.0", fr) + " M";
            if (n >= 10000) return (n / 1e3).ToString("0", fr) + " k";
            if (n >= 1000) return (n / 1e3).ToString("0.0", fr) + " k";
            return n.ToString(fr);
        }
        public static string Dur(TimeSpan t)
        {
            if (t.TotalMinutes < 1) return "moins d'1 min";
            if (t.TotalDays >= 1) return (int)t.TotalDays + " j " + t.Hours + " h";
            if (t.TotalHours >= 1) return (int)t.TotalHours + " h " + t.Minutes.ToString("00");
            return t.Minutes + " min";
        }
        public static float Ease(float t) { t = Math.Max(0, Math.Min(1, t)); return 1 - (1 - t) * (1 - t) * (1 - t); }
    }

    // Menus contextuels aux couleurs du thème
    class MenuRenderer : ToolStripRenderer
    {
        readonly Func<Theme> th;
        public MenuRenderer(Func<Theme> t) { th = t; }
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(th().Card); }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Draw.Fill(e.Graphics, new RectangleF(4, 1, e.Item.Width - 8, e.Item.Height - 2), 4, th().CardHi);
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? th().Text : th().Sub;
            base.OnRenderItemText(e);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var p = new Pen(th().Border)) e.Graphics.DrawLine(p, 10, y, e.Item.Width - 10, y);
        }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle; e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float d = Math.Min(r.Width, r.Height) * 0.45f;
            using (var b = new SolidBrush(th().Accent)) e.Graphics.FillEllipse(b, r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
        }
    }

    // ───────────────────────────── Flou « Hyprland » ─────────────────────────────
    // Reproduction du flou de fenêtre de Hyprland 0.57.2 (https://github.com/hyprwm/Hyprland,
    // licence BSD 3 clauses, voir THIRD_PARTY_NOTICES.md) :
    // contraste « gain » 0.8916 → dual Kawase 3 niveaux (offset 15) avec vibrancy 0.2696 pendant la descente
    // → grain monochrome statique 0.13. Valeurs sRGB brutes (PAS de lumière linéaire), bilinéaire, bords bloqués.
    // La capture d'écran est opaque : alpha toujours 1, donc le prémultiplié ne change rien et n'est pas stocké.
    static class HyprBlur
    {
        public const float Size = 15f, Contrast = 0.8916f, Noise = 0.13f, Vibrancy = 0.2696f, VibrancyDarkness = 0f;
        public const float Opacity = 0.85f;   // decoration.active_opacity : le popup est posé à 85 % sur le flou
        const int Passes = 3;
        const float Pr = 0.299f, Pg = 0.587f, Pb = 0.114f, VA = 0.93f, VB = 0.11f, VC = 0.66f;

        class Img { public readonly int W, H; public readonly float[] P; public Img(int w, int h) { W = w; H = h; P = new float[w * h * 3]; } }

        // cap = capture de l'écran autour du popup (avec marge : le flou porte à ~195 px), capOrigin = son coin à l'écran,
        // mon = écran entier (UV du grain), crop = zone du popup dans cap.
        // Renvoie 0.85·flou + 0.15·net : le popup, posé ensuite à 85 % par-dessus, donne 0.85·C + 0.1275·F + 0.0225·N.
        public static Bitmap Make(Bitmap cap, Point capOrigin, Rectangle mon, Rectangle crop, float radius)
        {
            int w = cap.Width, h = cap.Height;
            byte[] px = new byte[w * h * 4];
            var data = cap.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try { for (int y = 0; y < h; y++) Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), px, y * w * 4, w * 4); }
            finally { cap.UnlockBits(data); }

            // 1. Prepare : contraste (courbe en S « gain »), brightness 1 → rien
            var lut = new float[256];
            for (int i = 0; i < 256; i++) lut[i] = Gain(i / 255f, Contrast);
            var l0 = new Img(w, h);
            for (int i = 0, n = w * h; i < n; i++)
            {
                l0.P[i * 3] = lut[px[i * 4 + 2]]; l0.P[i * 3 + 1] = lut[px[i * 4 + 1]]; l0.P[i * 3 + 2] = lut[px[i * 4]];
            }

            // 2. Descente (blur1) : centre ×4 + 4 diagonales à (±r, ±r) texels source, /8, puis vibrancy
            var lv = new Img[Passes + 1]; lv[0] = l0;
            for (int k = 0; k < Passes; k++)
            {
                var src = lv[k]; var dst = new Img(Math.Max(1, src.W / 2), Math.Max(1, src.H / 2)); float r = radius;
                System.Threading.Tasks.Parallel.For(0, dst.H, j =>
                {
                    float cy = 2 * j + 1;
                    for (int i = 0; i < dst.W; i++)
                    {
                        float cx = 2 * i + 1, sr = 0, sg = 0, sb = 0;
                        Sample(src, cx, cy, 4, ref sr, ref sg, ref sb);
                        Sample(src, cx - r, cy - r, 1, ref sr, ref sg, ref sb);
                        Sample(src, cx + r, cy + r, 1, ref sr, ref sg, ref sb);
                        Sample(src, cx + r, cy - r, 1, ref sr, ref sg, ref sb);
                        Sample(src, cx - r, cy + r, 1, ref sr, ref sg, ref sb);
                        sr /= 8; sg /= 8; sb /= 8;
                        Vibrance(ref sr, ref sg, ref sb);
                        int o = (j * dst.W + i) * 3; dst.P[o] = sr; dst.P[o + 1] = sg; dst.P[o + 2] = sb;
                    }
                });
                lv[k + 1] = dst;
            }

            // 3. Remontée (blur2) : 4 axiaux à ±r/2 (poids 1) + 4 diagonaux à (±r/4, ±r/4) (poids 2), /12
            for (int k = Passes; k > 0; k--)
            {
                var src = lv[k]; var dst = new Img(lv[k - 1].W, lv[k - 1].H); float a = radius / 2, d = radius / 4;
                System.Threading.Tasks.Parallel.For(0, dst.H, j =>
                {
                    float cy = (j + 0.5f) / 2;
                    for (int i = 0; i < dst.W; i++)
                    {
                        float cx = (i + 0.5f) / 2, sr = 0, sg = 0, sb = 0;
                        Sample(src, cx - a, cy, 1, ref sr, ref sg, ref sb);
                        Sample(src, cx - d, cy + d, 2, ref sr, ref sg, ref sb);
                        Sample(src, cx, cy + a, 1, ref sr, ref sg, ref sb);
                        Sample(src, cx + d, cy + d, 2, ref sr, ref sg, ref sb);
                        Sample(src, cx + a, cy, 1, ref sr, ref sg, ref sb);
                        Sample(src, cx + d, cy - d, 2, ref sr, ref sg, ref sb);
                        Sample(src, cx, cy - a, 1, ref sr, ref sg, ref sb);
                        Sample(src, cx - d, cy - d, 2, ref sr, ref sg, ref sb);
                        int o = (j * dst.W + i) * 3; dst.P[o] = sr / 12; dst.P[o + 1] = sg / 12; dst.P[o + 2] = sb / 12;
                    }
                });
                lv[k - 1] = dst;
            }

            // 4. Finish : grain monochrome statique (hash de la position à l'ÉCRAN), puis composition 0.85·F + 0.15·N
            var F = lv[0];
            var outBmp = new Bitmap(crop.Width, crop.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var od = outBmp.LockBits(new Rectangle(0, 0, crop.Width, crop.Height), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[crop.Width * 4];
                for (int y = 0; y < crop.Height; y++)
                {
                    int sy = Math.Max(0, Math.Min(h - 1, crop.Y + y));
                    float v = (capOrigin.Y - mon.Y + sy + 0.5f) / mon.Height;
                    for (int x = 0; x < crop.Width; x++)
                    {
                        int sx = Math.Max(0, Math.Min(w - 1, crop.X + x));
                        float u = (capOrigin.X - mon.X + sx + 0.5f) / mon.Width;
                        float nz = (Hash(u, v) - 0.5f) * Noise;
                        int fi = (sy * w + sx) * 3, pi = (sy * w + sx) * 4;
                        row[x * 4 + 2] = Mix(F.P[fi] + nz, px[pi + 2]);
                        row[x * 4 + 1] = Mix(F.P[fi + 1] + nz, px[pi + 1]);
                        row[x * 4] = Mix(F.P[fi + 2] + nz, px[pi]);
                        row[x * 4 + 3] = 255;
                    }
                    Marshal.Copy(row, 0, new IntPtr(od.Scan0.ToInt64() + (long)y * od.Stride), row.Length);
                }
            }
            finally { outBmp.UnlockBits(od); }
            return outBmp;
        }

        static byte Mix(float blur, byte sharp)
        {
            float f = Math.Max(0f, Math.Min(1f, blur)); // le tampon du flou est 8 bits : bloqué à [0, 1]
            float v = Opacity * f + (1 - Opacity) * (sharp / 255f);
            return (byte)Math.Max(0, Math.Min(255, (int)(v * 255 + 0.5f)));
        }

        // Lecture bilinéaire (GL_LINEAR + bords bloqués), x/y en texels (0 = bord gauche du 1er texel)
        static void Sample(Img t, float x, float y, float wt, ref float r, ref float g, ref float b)
        {
            x -= 0.5f; y -= 0.5f;
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            float fx = x - x0, fy = y - y0;
            int x1 = Math.Max(0, Math.Min(t.W - 1, x0 + 1)), y1 = Math.Max(0, Math.Min(t.H - 1, y0 + 1));
            x0 = Math.Max(0, Math.Min(t.W - 1, x0)); y0 = Math.Max(0, Math.Min(t.H - 1, y0));
            int a = (y0 * t.W + x0) * 3, bb = (y0 * t.W + x1) * 3, c = (y1 * t.W + x0) * 3, d = (y1 * t.W + x1) * 3;
            float w00 = (1 - fx) * (1 - fy) * wt, w10 = fx * (1 - fy) * wt, w01 = (1 - fx) * fy * wt, w11 = fx * fy * wt;
            var p = t.P;
            r += p[a] * w00 + p[bb] * w10 + p[c] * w01 + p[d] * w11;
            g += p[a + 1] * w00 + p[bb + 1] * w10 + p[c + 1] * w01 + p[d + 1] * w11;
            b += p[a + 2] * w00 + p[bb + 2] * w10 + p[c + 2] * w01 + p[d + 2] * w11;
        }

        static float Gain(float x, float k)
        {
            x = Math.Max(0f, Math.Min(1f, x));
            bool t = x >= 0.5f; float y = t ? 1 - x : x;
            float a = 0.5f * (float)Math.Pow(2 * y, k);
            return t ? 1 - a : a;
        }

        static float Fract(float x) { return x - (float)Math.Floor(x); }
        static float Hash(float px, float py)
        {
            float x = Fract(px * 1689.1984f), y = Fract(py * 1689.1984f), z = Fract(px * 1689.1984f);
            float dd = x * (y + 33.33f) + y * (z + 33.33f) + z * (x + 33.33f);
            x += dd; y += dd; z += dd;
            return Fract((x + y) * z);
        }

        static float Smoothstep(float e0, float e1, float x)
        {
            float t = Math.Max(0f, Math.Min(1f, (x - e0) / (e1 - e0)));
            return t * t * (3 - 2 * t);
        }

        static float DoubleCircleSigmoid(float x, float a)
        {
            a = Math.Max(0f, Math.Min(1f, a));
            if (x <= a) return a - (float)Math.Sqrt(Math.Max(0f, a * a - x * x));
            return a + (float)Math.Sqrt(Math.Max(0f, (1 - a) * (1 - a) - (x - 1) * (x - 1)));
        }

        // Boost de saturation HSL (blur1.glsl), seulement sur les couleurs claires et déjà saturées
        static void Vibrance(ref float r, ref float g, ref float b)
        {
            float minc = Math.Min(r, Math.Min(g, b)), maxc = Math.Max(r, Math.Max(g, b)), delta = maxc - minc;
            float lum = (minc + maxc) * 0.5f, sat = 0, hue = 0;
            if (lum > 0 && lum < 1) { float mul = lum < 0.5f ? lum : 1 - lum; sat = delta / (mul * 2); }
            if (delta > 0)
            {
                if (maxc == r && maxc != g) hue += (g - b) / delta;
                if (maxc == g && maxc != b) hue += 2 + (b - r) / delta;
                if (maxc == b && maxc != r) hue += 4 + (r - g) / delta;
                hue /= 6; if (hue < 0) hue += 1;
            }
            float vd1 = 1 - VibrancyDarkness;
            float pb = DoubleCircleSigmoid((float)Math.Sqrt(r * r * Pr + g * g * Pg + b * b * Pb), 0.8f * vd1);
            float b1 = VB * vd1;
            float boost = 0;
            if (sat > 0)
            {
                float u = 1 - sat * (float)Math.Cos(VA), v = 1 - pb * (float)Math.Sin(VA);
                boost = Smoothstep(b1 - VC * 0.5f, b1 + VC * 0.5f, 1 - (u * u + v * v));
            }
            float ns = Math.Max(0f, Math.Min(1f, sat + boost * Vibrancy / Passes));

            // hsl2rgb
            const float third = 1f / 3, twothird = 2f / 3;
            float xr, xg, xb;
            if (hue < third) { xr = 6 * (third - hue); xg = 6 * hue; xb = 0; }
            else if (hue < twothird) { xr = 0; xg = 6 * (twothird - hue); xb = 6 * (hue - third); }
            else { xr = 6 * (hue - twothird); xg = 0; xb = 6 * (1 - hue); }
            xr = Math.Min(xr, 1); xg = Math.Min(xg, 1); xb = Math.Min(xb, 1);
            float sat2 = 2 * ns, satinv = 1 - ns;
            float cr = sat2 * xr + satinv, cg = sat2 * xg + satinv, cb = sat2 * xb + satinv;
            if (lum >= 0.5f) { float li = 1 - lum, l2 = 2 * lum - 1; r = li * cr + l2; g = li * cg + l2; b = li * cb + l2; }
            else { r = lum * cr; g = lum * cg; b = lum * cb; }
        }
    }

    // ───────────────────────────── Popup ─────────────────────────────
    class Popup : Form
    {
        class Hit { public RectangleF R; public string Id; public Action A; }

        public const int W = 380, H = 530;
        readonly App app;
        public string Page = "usage";
        float s = 1f;
        readonly List<Hit> hits = new List<Hit>();
        string hoverId;
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer { Interval = 15 };
        DateTime shownAt; int targetY;
        float fade = 1f; bool renderQueued;
        // Thème du popup, en version « verre » (fond et cartes en partie transparents) si l'effet est activé
        Theme T { get { return Themes.Get(app.S.Theme, app.S.Glass); } }

        public Popup(App a)
        {
            app = a;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            Text = "Cool Token Usage Ring";
            anim.Tick += (o, e) => AnimTick();
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        // WS_EX_LAYERED : l'image est poussée avec UpdateLayeredWindow (alpha par pixel → transparence + coins lisses)
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000 | 0x8 | 0x80000; return cp; }
        }
        const float Radius = 8f;

        // Fond flouté : capture de l'écran DERRIÈRE le popup, prise juste avant de l'afficher.
        // (Le flou de Windows — SetWindowCompositionAttribute — rend une fenêtre layered toute noire : testé le 2026-12-07.)
        // La capture brute est gardée (avec une marge autour du popup : le flou Hyprland porte à ~195 px)
        // pour recalculer le fond tout de suite quand on change de style de flou.
        Bitmap backdrop, capRaw;
        Rectangle capRect, popRect, monRect;
        int backdropMode = -1;
        int BlurMode { get { return app.S.Glass == 3 ? 1 : 0; } } // 0 = flou simple, 1 = Hyprland

        void CaptureBackdrop(Rectangle r)
        {
            try
            {
                var mon = Screen.FromRectangle(r).Bounds;
                int m = (int)Math.Ceiling(210 * s);
                var c = Rectangle.Intersect(Rectangle.Inflate(r, m, m), mon);
                c = c.IsEmpty ? r : Rectangle.Union(c, r);
                var raw = new Bitmap(c.Width, c.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(raw)) g.CopyFromScreen(c.Location, Point.Empty, c.Size);
                SetCapture(raw, c, r, mon);
            }
            catch (Exception ex)
            {
                App.Log("Capture du fond du popup : " + ex.Message);
                if (capRaw != null) capRaw.Dispose(); capRaw = null;
                if (backdrop != null) backdrop.Dispose(); backdrop = null;
            }
        }

        void SetCapture(Bitmap raw, Rectangle cap, Rectangle pop, Rectangle mon)
        {
            if (capRaw != null) capRaw.Dispose();
            capRaw = raw; capRect = cap; popRect = pop; monRect = mon; backdropMode = -1;
            EnsureBackdrop();
        }

        void EnsureBackdrop()
        {
            if (capRaw == null || (backdrop != null && backdropMode == BlurMode)) return;
            var crop = new Rectangle(popRect.X - capRect.X, popRect.Y - capRect.Y, popRect.Width, popRect.Height);
            Bitmap nb;
            if (BlurMode == 1)
            {
                var sw = Stopwatch.StartNew();
                nb = HyprBlur.Make(capRaw, capRect.Location, monRect, crop, HyprBlur.Size * s);
                if (!hyprLogged) { hyprLogged = true; App.Log("Flou Hyprland : " + capRaw.Width + "×" + capRaw.Height + " en " + sw.ElapsedMilliseconds + " ms"); }
            }
            else using (var raw = capRaw.Clone(crop, capRaw.PixelFormat)) nb = SimpleBlur(raw);
            if (backdrop != null) backdrop.Dispose();
            backdrop = nb; backdropMode = BlurMode;
            bdPx = null; layerKey = null; // calque du fond à refaire
        }
        static bool hyprLogged;

        // Flou simple : réduction ×1/24 puis agrandissement bicubique (deux passes → flou doux, sans blocs)
        Bitmap SimpleBlur(Bitmap raw)
        {
            int w = raw.Width, h = raw.Height, k = Math.Max(6, (int)(24 * s / 1.75f));
            Bitmap cur = raw;
            for (int pass = 0; pass < 2; pass++)
            {
                int sw = Math.Max(1, w / k), sh = Math.Max(1, h / k);
                using (var small = new Bitmap(sw, sh))
                {
                    using (var g = Graphics.FromImage(small))
                    using (var ia = new System.Drawing.Imaging.ImageAttributes())
                    {
                        ia.SetWrapMode(WrapMode.TileFlipXY);
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(cur, new Rectangle(0, 0, sw, sh), 0, 0, cur.Width, cur.Height, GraphicsUnit.Pixel, ia);
                    }
                    var big = new Bitmap(w, h);
                    using (var g = Graphics.FromImage(big))
                    using (var ia = new System.Drawing.Imaging.ImageAttributes())
                    {
                        ia.SetWrapMode(WrapMode.TileFlipXY);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(small, new Rectangle(0, 0, w, h), 0, 0, sw, sh, GraphicsUnit.Pixel, ia);
                    }
                    if (cur != raw) cur.Dispose();
                    cur = big;
                }
                k = Math.Max(3, k / 2);
            }
            return cur;
        }

        public void ShowAt(Rectangle icon)
        {
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            int w = (int)(W * s), h = (int)(H * s);
            var anchor = icon.IsEmpty ? new Rectangle(Cursor.Position, new Size(1, 1)) : icon;
            var wa = Screen.FromPoint(new Point(anchor.X + anchor.Width / 2, anchor.Y)).WorkingArea;
            int m = (int)(10 * s);
            int x = anchor.X + anchor.Width / 2 - w / 2;
            x = Math.Max(wa.Left + m, Math.Min(wa.Right - m - w, x));
            targetY = wa.Bottom - m - h;
            if (!Visible) CaptureBackdrop(new Rectangle(x, targetY, w, h)); // toujours (même opaque) : changer le réglage marche tout de suite
            Bounds = new Rectangle(x, targetY + (int)(14 * s), w, h);
            fade = 0;
            shownAt = DateTime.Now;
            RenderLayered();
            if (!Visible) Show();
            anim.Start();
        }

        void AnimTick()
        {
            float t = (float)(DateTime.Now - shownAt).TotalMilliseconds;
            float k = Draw.Ease(t / 170f);
            fade = k;
            Top = targetY + (int)((1 - k) * 14 * s);
            RenderLayered();
            if (t > 600)
            {
                anim.Stop();
                if (FrameLog && frames > 0) App.Log("Animation (verre " + app.S.Glass + ") : " + frames + " images, " + (frameMs / frames).ToString("0.0") + " ms/image dont dessin " + (paintMs / frames).ToString("0.0") + " ms");
                frames = 0; frameMs = 0; paintMs = 0;
            }
        }
        float Grow { get { return Draw.Ease((float)(DateTime.Now - shownAt).TotalMilliseconds / 520f); } }

        // Fenêtre layered : rien n'est dessiné par WM_PAINT, chaque Invalidate() redessine l'image (regroupé)
        protected override void OnPaint(PaintEventArgs e) { }
        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnInvalidated(InvalidateEventArgs e)
        {
            base.OnInvalidated(e);
            if (renderQueued || !IsHandleCreated) return;
            renderQueued = true;
            BeginInvoke((Action)(() => { renderQueued = false; RenderLayered(); }));
        }

        void RenderLayered()
        {
            if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
            var sw = FrameLog ? Stopwatch.StartNew() : null;
            using (var bmp = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(bmp)) PaintAll(g, Width, Height);
                if (sw != null) paintMs += sw.Elapsed.TotalMilliseconds;
                Native.PushLayered(Handle, bmp, Left, Top, (byte)Math.Round(255 * Math.Max(0, Math.Min(1, fade))));
            }
            if (sw != null) { frames++; frameMs += sw.Elapsed.TotalMilliseconds; }
        }
        // Test (--montrer) : temps moyen d'une image pendant l'animation d'ouverture, écrit dans le journal
        public static bool FrameLog; int frames; double frameMs, paintMs;

        // Aperçu hors écran (CoolTokenUsageRing.exe --apercu <dossier>) ; en mode verre, posé sur un fond coloré
        public void RenderTo(string file, float scale, string page)
        {
            s = scale; Page = page; shownAt = DateTime.Now.AddSeconds(-5);
            int w = (int)(W * s), h = (int)(H * s);
            {
                var fond = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(fond))
                {
                    using (var b = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(40, 90, 160), Color.FromArgb(200, 90, 60), 45f)) g.FillRectangle(b, 0, 0, w, h);
                    using (var b = new SolidBrush(Color.FromArgb(240, 220, 80))) g.FillEllipse(b, w * 0.55f, h * 0.15f, w * 0.5f, w * 0.5f);
                    using (var b = new SolidBrush(Color.FromArgb(60, 200, 140))) g.FillRectangle(b, -w * 0.1f, h * 0.6f, w * 0.6f, h * 0.25f);
                }
                var all = new Rectangle(0, 0, w, h);
                SetCapture(fond, all, all, all);
            }
            using (var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(bmp)) PaintAll(g, w, h);
                bmp.Save(file);
            }
        }

        void PaintAll(Graphics g, int pw, int ph)
        {
            EnsureBackdrop();
            if (app.S.Glass == 3) PaintHypr(g, pw, ph);
            else PaintBody(g, pw, ph, Radius * s, true);
        }

        // Style Hyprland : popup « posé à 85 % » sur le fond (0.85·flou + 0.15·net).
        // Calculé à l'envers, même résultat et bien plus rapide : popup OPAQUE puis voile du fond à 15 % par-dessus
        // → 0.85·popup + 0.1275·flou + 0.0225·net. Coins arrondis comme les autres modes.
        void PaintHypr(Graphics g, int pw, int ph)
        {
            PaintBody(g, pw, ph, Radius * s, false);
            var veil = BackdropLayer(pw, ph, Radius * s, 1 - HyprBlur.Opacity);
            if (veil != null) g.DrawImage(veil, new Rectangle(0, 0, pw, ph));
        }

        // Fond flouté découpé aux coins arrondis, prêt à poser (prémultiplié). Fait à la main : un TextureBrush
        // + FillPath anticrénelé coûtait ~35 ms par image et faisait ramer l'animation d'ouverture (2026-12-07).
        byte[] bdPx; int bdW, bdH;
        byte[] mask; string maskKey;
        Bitmap layerBmp; string layerKey;
        Bitmap BackdropLayer(int pw, int ph, float rad, float opacity)
        {
            if (backdrop == null) return null;
            if (bdPx == null)
            {
                bdW = backdrop.Width; bdH = backdrop.Height; bdPx = new byte[bdW * bdH * 4];
                var d = backdrop.LockBits(new Rectangle(0, 0, bdW, bdH), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try { for (int y = 0; y < bdH; y++) Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), bdPx, y * bdW * 4, bdW * 4); }
                finally { backdrop.UnlockBits(d); }
            }
            int dy = IsHandleCreated && Visible ? targetY - Top : 0; // le fond reste calé sur l'écran pendant la glissade
            string mk = pw + "x" + ph + "|" + rad;
            string key = mk + "|" + dy + "|" + opacity;
            if (layerBmp != null && layerKey == key) return layerBmp;
            if (mask == null || maskKey != mk)
            {
                mask = new byte[pw * ph];
                using (var mb = new Bitmap(pw, ph, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(mb))
                    using (var outer = Draw.RR(new RectangleF(0, 0, pw, ph), rad))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.FillPath(Brushes.White, outer);
                    }
                    var d = mb.LockBits(new Rectangle(0, 0, pw, ph), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try
                    {
                        var row = new byte[pw * 4];
                        for (int y = 0; y < ph; y++)
                        {
                            Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), row, 0, row.Length);
                            for (int x = 0; x < pw; x++) mask[y * pw + x] = row[x * 4 + 3];
                        }
                    }
                    finally { mb.UnlockBits(d); }
                }
                maskKey = mk;
            }
            var b = new Bitmap(pw, ph, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            var od = b.LockBits(new Rectangle(0, 0, pw, ph), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                var row = new byte[pw * 4];
                for (int y = 0; y < ph; y++)
                {
                    int sy = y - dy;
                    Array.Clear(row, 0, row.Length);
                    if (sy >= 0 && sy < bdH)
                        for (int x = 0, n = Math.Min(pw, bdW); x < n; x++)
                        {
                            int m = mask[y * pw + x]; if (m == 0) continue;
                            float a = m * opacity, k = a / 255f; int i = (sy * bdW + x) * 4;
                            row[x * 4] = (byte)(bdPx[i] * k + 0.5f);
                            row[x * 4 + 1] = (byte)(bdPx[i + 1] * k + 0.5f);
                            row[x * 4 + 2] = (byte)(bdPx[i + 2] * k + 0.5f);
                            row[x * 4 + 3] = (byte)(a + 0.5f);
                        }
                    Marshal.Copy(row, 0, new IntPtr(od.Scan0.ToInt64() + (long)y * od.Stride), row.Length);
                }
            }
            finally { b.UnlockBits(od); }
            if (layerBmp != null) layerBmp.Dispose();
            layerBmp = b; layerKey = key;
            return b;
        }

        void PaintBody(Graphics g, int pw, int ph, float rad, bool glassBg)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            // ClearType a besoin d'un fond opaque : sans fond flouté (verre sans capture), lissage en niveaux de gris
            g.TextRenderingHint = glassBg && app.S.Glass > 0 && backdrop == null ? TextRenderingHint.AntiAliasGridFit : TextRenderingHint.ClearTypeGridFit;
            g.Clear(Color.Transparent);
            using (var outer = Draw.RR(new RectangleF(0, 0, pw, ph), rad))
            {
                // Verre : fond flouté (calé sur l'écran même pendant la glissade d'ouverture) puis teinte du thème
                if (glassBg && app.S.Glass > 0)
                {
                    var bl = BackdropLayer(pw, ph, rad, 1f);
                    if (bl != null)
                    {
                        g.CompositingMode = CompositingMode.SourceCopy; // image vide : copie directe, plus rapide
                        g.DrawImage(bl, new Rectangle(0, 0, pw, ph));
                        g.CompositingMode = CompositingMode.SourceOver;
                    }
                }
                using (var b = new SolidBrush(T.Bg)) g.FillPath(b, outer);
                g.SetClip(outer);
            }
            var st = g.Save();
            g.ScaleTransform(s, s);
            hits.Clear();
            // halo d'accent en haut
            using (var p = new GraphicsPath())
            {
                p.AddEllipse(-60, -150, 260, 230);
                using (var b = new PathGradientBrush(p) { CenterColor = Draw.A(T.Accent, 46), SurroundColors = new[] { Draw.A(T.Accent, 0) } })
                    g.FillPath(b, p);
            }
            if (Page == "usage") PaintUsage(g); else PaintSettings(g);
            g.Restore(st);
            g.ResetClip();
            // bordure fine (remplace celle de Windows 11)
            Draw.Stroke(g, new RectangleF(0.5f, 0.5f, pw - 1, ph - 1), rad, Draw.A(T.Border, 255), Math.Max(1f, s * 0.8f));
        }

        void AddHit(RectangleF r, string id, Action a) { hits.Add(new Hit { R = r, Id = id, A = a }); }
        bool Hov(string id) { return hoverId == id; }

        void Card(Graphics g, RectangleF r) { Draw.Fill(g, r, 10, T.Card); }

        void IconButton(Graphics g, float x, float y, string glyph, string id, Action a)
        {
            var r = new RectangleF(x, y, 30, 30);
            if (Hov(id)) Draw.Fill(g, r, 8, T.CardHi);
            Draw.TextC(g, glyph, Draw.I(14), Hov(id) ? T.Text : T.Sub, x + 15, y + 8);
            AddHit(r, id, a);
        }

        void Header(Graphics g, string title, string sub, bool settings)
        {
            Draw.Fill(g, new RectangleF(16, 14, 38, 38), 11, Draw.A(T.Accent, 40));
            Draw.Ring(g, 35, 33, 11f, T.Accent);
            Draw.Text(g, title, Draw.F(18, true), T.Text, 64, 12);
            Draw.Text(g, sub, Draw.F(11.5f), T.Sub, 65, 36);
            if (settings)
                IconButton(g, W - 46, 18, "", "back", () => { Page = "usage"; });
            else
            {
                IconButton(g, W - 80, 18, "", "refresh", () => app.Refresh(true));
                IconButton(g, W - 46, 18, "", "gear", () => { Page = "settings"; });
            }
        }

        void PrimaryButton(Graphics g, RectangleF r, string glyph, string label, string hint, string id, Action a)
        {
            var c = Hov(id) ? Draw.Mix(T.Accent, Color.White, 0.12f) : T.Accent;
            using (var p = Draw.RR(r, 10))
            using (var b = new LinearGradientBrush(r, c, Draw.Mix(c, T.Accent2, 0.35f), LinearGradientMode.Horizontal))
                g.FillPath(b, p);
            float x = r.X + 16;
            Draw.Text(g, glyph, Draw.I(14), T.OnAccent, x, r.Y + r.Height / 2 - 7);
            Draw.Text(g, label, Draw.F(13.5f, true), T.OnAccent, x + 24, r.Y + r.Height / 2 - 9.5f);
            if (hint != null) Draw.TextR(g, hint, Draw.F(10.5f), Draw.A(T.OnAccent, 170), r.Right - 14, r.Y + r.Height / 2 - 7);
            AddHit(r, id, a);
        }

        void SecondaryButton(Graphics g, RectangleF r, string glyph, string label, string id, Action a)
        {
            Draw.Fill(g, r, 10, Hov(id) ? T.CardHi : T.Card);
            float tw = Draw.Measure(g, label, Draw.F(12.5f, true)).Width + 22;
            float x = r.X + (r.Width - tw) / 2;
            Draw.Text(g, glyph, Draw.I(12.5f), T.Sub, x, r.Y + r.Height / 2 - 6.5f);
            Draw.Text(g, label, Draw.F(12.5f, true), T.Text, x + 22, r.Y + r.Height / 2 - 9);
            AddHit(r, id, a);
        }

        string SubLine()
        {
            int n = app.SessionsOpen, b = app.SessionsBusy;
            if (n == 0) return "aucune session ouverte";
            return n + (n > 1 ? " sessions ouvertes" : " session ouverte") + (b > 0 ? " · " + b + " au travail" : "");
        }

        void PaintUsage(Graphics g)
        {
            var sn = app.Snap; float x0 = 14, w = W - 28; float grow = Grow;
            Header(g, "Utilisation", SubLine(), false);

            // ── Fenêtre de 5 h
            float y = 64;
            var r = new RectangleF(x0, y, w, 82);
            var now0 = DateTime.Now;
            bool real5 = app.P5 >= 0; // dernier chiffre connu, même si la fenêtre est terminée
            LimitCard(g, r, "SESSION ACTUELLE (5 H)", sn, sn.BlockActive || real5, real5 ? app.P5 : -1,
                real5 ? app.R5.AddHours(-5) : sn.BlockStart, real5 ? app.R5 : sn.BlockEnd, sn.BlockTok, sn.BlockMsgs, "HH:mm",
                "Pas de fenêtre en cours", "Elle démarrera à ton prochain message.");

            // ── Stats : onglets Aujourd'hui / Semaine / Tout
            y += 82 + 12;
            var S = app.S; int tab = Math.Max(0, Math.Min(2, S.StatsTab));
            var frc = CultureInfo.GetCultureInfo("fr-FR");
            Seg(g, x0 + w, y + 9, new[] { "Aujourd'hui", "Semaine", "Tout" }, tab, "tab", k => { S.StatsTab = k; S.Save(); });
            // Onglet du jour : juste la date (la « série de jours » embrouillait : on croyait à des stats sur 5 jours)
            string cap = tab == 0 ? DateTime.Now.ToString("dddd d MMMM", frc)
                       : tab == 1 ? "depuis " + sn.CalStart.AddSeconds(-1).ToString("ddd HH:mm", frc)
                       : "depuis le " + sn.FirstDay.ToString("d MMM yyyy", frc);
            if (sn.Ready && cap.Length > 0) Draw.Text(g, cap, Draw.F(10.5f, true), T.Sub, x0 + 2, y + 2);
            y += 26;
            float tw = (w - 3 * 8) / 4;
            string[] vals = { Count(sn.RPrompts[tab]), Count(sn.RMsgs[tab]), Draw.Tok(sn.RTok[tab]), Count(sn.RTools[tab]) };
            string[] labs = { "messages", "réponses", "tokens", "actions" };
            for (int i = 0; i < 4; i++)
            {
                var t = new RectangleF(x0 + i * (tw + 8), y, tw, 58); Card(g, t);
                Draw.Text(g, sn.Ready ? vals[i] : "–", Draw.F(18, true), i == 2 ? T.Accent : T.Text, t.X + 10, t.Y + 8);
                Draw.Text(g, labs[i], Draw.F(10.5f), T.Sub, t.X + 11, t.Y + 35);
            }

            // ── 7 derniers jours
            y += 58 + 12;
            r = new RectangleF(x0, y, w, 130); Card(g, r);
            Draw.Text(g, "7 DERNIERS JOURS", Draw.F(10.5f, true), T.Sub, r.X + 14, r.Y + 11);
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            int hb = hoverId != null && hoverId.StartsWith("bar") ? int.Parse(hoverId.Substring(3)) : -1;
            if (hb >= 0)
                Draw.TextR(g, sn.Days[hb].ToString("ddd d MMM", fr) + " · " + Draw.Tok(sn.DayTok[hb]) + " · " + sn.DayMsgs[hb] + " rép.", Draw.F(10.5f, true), T.Text, r.Right - 14, r.Y + 11);
            else
                Draw.TextR(g, Draw.Tok(sn.WeekTok) + " tokens", Draw.F(10.5f, true), T.Accent, r.Right - 14, r.Y + 11);
            long max = Math.Max(1, sn.DayTok.Max());
            float ax = r.X + 14, aw = r.Width - 28, top = r.Y + 34, ah = 66, slot = aw / 7;
            for (int i = 0; i < 7; i++)
            {
                float bw = slot * 0.56f, bx = ax + i * slot + (slot - bw) / 2;
                float bh = Math.Max(3, ah * (float)sn.DayTok[i] / max * Draw.Ease(grow * 1.15f - i * 0.025f));
                Color c = hb == i ? Draw.Mix(T.Accent, Color.White, 0.15f) : T.Accent;
                Draw.Fill(g, new RectangleF(bx, top, bw, ah), 4, Draw.A(T.CardHi, 120));
                Draw.Fill(g, new RectangleF(bx, top + ah - bh, bw, bh), 4, c);
                string dn = sn.Days[i].ToString("ddd", fr).TrimEnd('.');
                Draw.TextC(g, dn, Draw.F(10, i == 6), i == 6 ? T.Accent : T.Sub, bx + bw / 2, top + ah + 7);
                AddHit(new RectangleF(ax + i * slot, top, slot, ah + 22), "bar" + i, null);
            }

            // ── Semaine (lundi → lundi), même style que la fenêtre de 5 h
            y += 130 + 10;
            r = new RectangleF(x0, y, w, 82);
            bool real7 = app.P7 >= 0;
            LimitCard(g, r, "SEMAINE (TOUS LES MODÈLES)", sn, true, real7 ? app.P7 : -1,
                real7 ? app.R7.AddDays(-7) : sn.CalStart, real7 ? app.R7 : sn.CalEnd, sn.CalTok, sn.CalMsgs, "ddd d MMM, HH:mm", null, null, 7);

            // ── Bouton
            PrimaryButton(g, new RectangleF(x0, H - 48, w, 36), "", "Ouvrir Claude Code", "ou double-clic sur l'icône", "open", () => app.LaunchClaude());
        }

        // Carte de limite : vrai % (copie locale du /usage de Claude Code) si connu, sinon estimation
        void LimitCard(Graphics g, RectangleF r, string title, Snap sn, bool active, double pct, DateTime start, DateTime end,
                       long tok, int msgs, string fmt, string idleTitle, string idleSub, int days = 0)
        {
            Card(g, r);
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            Draw.Text(g, title, Draw.F(10.5f, true), T.Sub, r.X + 14, r.Y + 11);
            if (!sn.Ready && pct < 0) { Draw.Text(g, "Lecture de tes journaux…", Draw.F(16, true), T.Text, r.X + 14, r.Y + 33); return; }
            if (!active)
            {
                Draw.Text(g, idleTitle, Draw.F(16, true), T.Text, r.X + 14, r.Y + 30);
                Draw.Text(g, idleSub, Draw.F(11.5f), T.Sub, r.X + 14, r.Y + 54);
                return;
            }
            var now = DateTime.Now;
            // Même affichage que /usage (« 15:59 » pour un reset à 16:00:00,4)
            var shown = end.AddSeconds(-1);
            bool ended = pct >= 0 && now >= end;
            if (ended) Draw.TextR(g, "terminée à " + shown.ToString("HH:mm"), Draw.F(11, true), T.Sub, r.Right - 14, r.Y + 11);
            else Draw.TextR(g, "réinitialisée dans " + Draw.Dur(end - now), Draw.F(11, true), T.Accent, r.Right - 14, r.Y + 11);
            float frac; Color c1 = T.Accent, c2 = T.Accent2;
            var bar = new RectangleF(r.X + 14, r.Y + 58, r.Width - 28, 6);
            if (pct >= 0)
            {
                float xe = Draw.Text(g, pct.ToString("0.0", fr) + " %",Draw.F(21, true), T.Text, r.X + 13, r.Y + 26);
                Draw.Text(g, ended ? "utilisés · fenêtre précédente" : "utilisés · " + Draw.Tok(tok) + " tokens", Draw.F(12), T.Sub, xe + 5, r.Y + 35);
                frac = (float)(pct / 100.0);
                if (ended) { c1 = T.Sub; c2 = T.Sub; }
                else if (pct >= 90) { c1 = Color.FromArgb(232, 72, 72); c2 = Color.FromArgb(255, 120, 100); }
                else if (pct >= 75) { c1 = Color.FromArgb(240, 170, 60); c2 = Color.FromArgb(250, 200, 90); }
                string ago = app.Fetched == DateTime.MinValue ? "" : "à jour " + Ago(now - app.Fetched);
                if (ended) ago += " · nouvelle fenêtre au prochain message";
                Draw.Text(g, ago, Draw.F(9.5f), T.Sub, bar.X, bar.Bottom + 2);
            }
            else
            {
                float xe = Draw.Text(g, Draw.Tok(tok), Draw.F(21, true), T.Text, r.X + 13, r.Y + 26);
                Draw.Text(g, "tokens · " + msgs + " réponses", Draw.F(12), T.Sub, xe + 5, r.Y + 35);
                frac = (float)((now - start).TotalMinutes / Math.Max(1, (end - start).TotalMinutes));
                Draw.Text(g, "estimation · tape /usage dans Claude Code", Draw.F(9.5f), T.Sub, bar.X, bar.Bottom + 2);
            }
            Draw.Fill(g, bar, 3, T.CardHi);
            float fw = Math.Max(6, bar.Width * Math.Min(1, frac) * Grow);
            using (var p = Draw.RR(new RectangleF(bar.X, bar.Y, fw, bar.Height), 3))
            using (var b = new LinearGradientBrush(bar, c1, c2, LinearGradientMode.Horizontal)) g.FillPath(b, p);
            // Traits de jour (carte semaine) : 7 parts de 100/7 ≈ 14,3 %, alignées sur le reset hebdo.
            // Le trait de fin d'aujourd'hui est plus visible = ce qu'on peut avoir utilisé ce soir pour tenir la semaine.
            if (days > 0)
            {
                int cur = ended ? -1 : (int)Math.Floor((now - start).TotalMinutes / Math.Max(1, (end - start).TotalMinutes) * days);
                using (var bs = new SolidBrush(Draw.A(T.Sub, 150)))
                using (var bt = new SolidBrush(T.Text))
                    for (int k = 1; k < days; k++)
                    {
                        float tx = bar.X + bar.Width * k / days;
                        bool today = k == cur + 1;
                        g.FillRectangle(today ? bt : bs, tx - (today ? 1f : 0.6f), bar.Y - (today ? 3 : 2), today ? 2f : 1.2f, bar.Height + (today ? 6 : 4));
                    }
            }
            Draw.TextR(g, "reset " + shown.ToString(fmt, fr), Draw.F(9.5f), T.Sub, bar.Right, bar.Bottom + 2);
        }

        // Compteur lisible dans une petite tuile : 1 234 · 45,6 k · 1,2 M
        static string Count(long n)
        {
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            if (n < 10000) return n.ToString("N0", fr);
            if (n < 1000000) return (n / 1000.0).ToString(n < 100000 ? "0.0" : "0", fr) + " k";
            return (n / 1000000.0).ToString("0.0", fr) + " M";
        }

        static string Ago(TimeSpan t)
        {
            if (t.TotalMinutes < 1) return "à l'instant";
            if (t.TotalHours < 1) return "il y a " + (int)t.TotalMinutes + " min";
            if (t.TotalDays < 1) return "il y a " + (int)t.TotalHours + " h";
            return "il y a " + (int)t.TotalDays + " j";
        }

        void Seg(Graphics g, float right, float cy, string[] opts, int sel, string id, Action<int> pick)
        {
            var f = Draw.F(11.5f, true);
            float[] ws = opts.Select(o => Draw.Measure(g, o, f).Width + 18).ToArray();
            float total = ws.Sum() + 4, x = right - total;
            Draw.Fill(g, new RectangleF(x, cy - 13, total, 26), 8, T.CardHi);
            x += 2;
            for (int i = 0; i < opts.Length; i++)
            {
                var r = new RectangleF(x, cy - 11, ws[i], 22);
                string hid = id + i;
                if (i == sel) Draw.Fill(g, r, 6, T.Accent);
                else if (Hov(hid)) Draw.Fill(g, r, 6, Draw.A(T.Text, 18));
                Draw.TextC(g, opts[i], f, i == sel ? T.OnAccent : T.Sub, r.X + r.Width / 2, cy - 8);
                int k = i; AddHit(r, hid, () => pick(k));
                x += ws[i];
            }
        }

        void Toggle(Graphics g, float right, float cy, bool on, string id, Action flip)
        {
            var r = new RectangleF(right - 38, cy - 11, 38, 22);
            Draw.Fill(g, r, 11, on ? T.Accent : T.CardHi);
            if (!on) Draw.Stroke(g, r, 11, Draw.A(T.Sub, 90));
            float kx = on ? r.Right - 19 : r.X + 3;
            using (var b = new SolidBrush(on ? T.OnAccent : T.Sub)) g.FillEllipse(b, kx, r.Y + 3, 16, 16);
            AddHit(new RectangleF(r.X - 8, r.Y - 6, r.Width + 16, r.Height + 12), id, flip);
        }

        void PaintSettings(Graphics g)
        {
            var S = app.S; float x0 = 14, w = W - 28;
            Header(g, "Paramètres", "Thème, ouverture, terminal…", true);

            float y = 64;
            Draw.Text(g, "THÈME", Draw.F(10.5f, true), T.Sub, x0 + 2, y);
            y += 18;
            int n = Themes.All.Length; float sw = (w - (n - 1) * 8) / n;
            for (int i = 0; i < n; i++)
            {
                var th = Themes.All[i];
                var r = new RectangleF(x0 + i * (sw + 8), y, sw, 40);
                Draw.Fill(g, r, 9, th.Bg);
                Draw.Fill(g, new RectangleF(r.X + 6, r.Y + 6, r.Width - 12, 12), 4, th.Card);
                Draw.Fill(g, new RectangleF(r.X + 6, r.Y + 24, (r.Width - 12) * 0.6f, 5), 2.5f, th.Accent);
                Draw.Fill(g, new RectangleF(r.X + 6, r.Y + 32, (r.Width - 12) * 0.35f, 3), 1.5f, th.Sub);
                Draw.Ring(g, r.Right - 12, r.Y + 30, 5, th.Accent);
                bool sel = S.Theme == th.Id;
                if (sel) Draw.Stroke(g, RectangleF.Inflate(r, 1.5f, 1.5f), 10, T.Accent, 2);
                else Draw.Stroke(g, r, 9, Hov("th" + i) ? T.Sub : T.Border);
                Draw.TextC(g, th.Name, Draw.F(10, sel), sel ? T.Text : T.Sub, r.X + r.Width / 2, r.Bottom + 4);
                string id = th.Id;
                AddHit(r, "th" + i, () => { S.Theme = id; S.Save(); app.ThemeChanged(); });
            }

            y += 60;
            const float RH = 30; // 11 lignes : 30 px chacune pour tenir au-dessus des boutons du bas
            const int NR = 11;
            var card = new RectangleF(x0, y, w, RH * NR); Card(g, card);
            float lx = x0 + 14, rx = x0 + w - 12;
            string[] labels = { "Ouvrir le popup", "Délai du survol", "Terminal", "Dossier de départ", "Démarrer avec Windows", "Langue dans la petite flèche", "Cacher « FRA » de la barre", "Reset de la semaine", "Anneau de l'icône", "Verre / flou", "Horloge avec millisecondes" };
            for (int i = 0; i < NR; i++)
            {
                float cy = y + RH * i + RH / 2;
                if (i > 0) using (var p = new Pen(T.Border)) g.DrawLine(p, lx, y + RH * i, rx, y + RH * i);
                Draw.Text(g, labels[i], Draw.F(12.5f), T.Text, lx, cy - 9);
            }
            float c0 = y + RH / 2;
            Seg(g, rx, c0, new[] { "Survol", "Clic" }, S.HoverOpen ? 0 : 1, "open", k => { S.HoverOpen = k == 0; S.Save(); });
            int[] delays = { 150, 350, 700 };
            int dsel = S.HoverDelay <= 200 ? 0 : S.HoverDelay <= 500 ? 1 : 2;
            Seg(g, rx, c0 + RH, new[] { "Rapide", "Normal", "Lent" }, dsel, "delay", k => { S.HoverDelay = delays[k]; S.Save(); });
            Seg(g, rx, c0 + RH * 2, new[] { "Terminal", "PowerShell" }, S.Terminal == "wt" ? 0 : 1, "term", k => { S.Terminal = k == 0 ? "wt" : "ps"; S.Save(); });
            {
                float cy = c0 + RH * 3;
                var f = Draw.F(11.5f);
                string path = Draw.Ellipsis(g, S.Folder, f, 150);
                var r = new RectangleF(rx - 180, cy - 13, 180, 26);
                Draw.Fill(g, r, 8, Hov("folder") ? Draw.Mix(T.CardHi, T.Text, 0.06f) : T.CardHi);
                Draw.Text(g, "", Draw.I(12), T.Accent, r.X + 8, cy - 6);
                Draw.Text(g, path, f, T.Text, r.X + 26, cy - 8);
                AddHit(r, "folder", () => app.PickFolder());
            }
            Toggle(g, rx, c0 + RH * 4, Settings.Startup, "startup", () => { Settings.Startup = !Settings.Startup; });
            Toggle(g, rx, c0 + RH * 5, S.LangIcon, "lang", () => { S.LangIcon = !S.LangIcon; S.Save(); app.ApplyLangIcon(); });
            Toggle(g, rx, c0 + RH * 6, S.HideSysLang, "hide", () => { S.HideSysLang = !S.HideSysLang; S.Save(); App.SetSysLangHidden(S.HideSysLang); });
            {
                float cy = c0 + RH * 7;
                var f = Draw.F(11.5f, true);
                string[] days = { "lundi", "mardi", "mercredi", "jeudi", "vendredi", "samedi", "dimanche" };
                string ds = days[Math.Max(0, Math.Min(6, S.WeekDay))], ts = (S.WeekMin / 60).ToString("00") + ":" + (S.WeekMin % 60).ToString("00");
                float tw2 = Draw.Measure(g, ts, f).Width + 20, dw2 = Draw.Measure(g, ds, f).Width + 20;
                var rt = new RectangleF(rx - tw2, cy - 13, tw2, 26);
                var rd = new RectangleF(rt.X - 6 - dw2, cy - 13, dw2, 26);
                Draw.Fill(g, rd, 8, Hov("wday") ? Draw.Mix(T.CardHi, T.Text, 0.08f) : T.CardHi);
                Draw.Fill(g, rt, 8, Hov("wtime") ? Draw.Mix(T.CardHi, T.Text, 0.08f) : T.CardHi);
                Draw.TextC(g, ds, f, T.Text, rd.X + rd.Width / 2, cy - 8);
                Draw.TextC(g, ts, f, T.Text, rt.X + rt.Width / 2, cy - 8);
                AddHit(rd, "wday", () => app.PickWeekReset(true));
                AddHit(rt, "wtime", () => app.PickWeekReset(false));
            }
            // Anneau de l'icône : limite de 5 h (défaut) ou limite de la semaine
            Seg(g, rx, c0 + RH * 8, new[] { "5 h", "Semaine" }, S.RingWeek ? 1 : 0, "ring", k => { S.RingWeek = k == 1; S.Save(); app.RingChanged(); });
            Seg(g, rx, c0 + RH * 9, new[] { "Non", "Moyen", "Fort", "Hyprland" }, S.Glass, "glass", k => { S.Glass = k; S.Save(); });
            // Horloge de la barre des tâches redessinée avec les millisecondes (TaskbarClock)
            Toggle(g, rx, c0 + RH * 10, S.Clock, "clock", () => { S.Clock = !S.Clock; S.Save(); app.ApplyClock(); });

            float by = H - 48;
            SecondaryButton(g, new RectangleF(x0, by, (w - 8) / 2, 36), "", "Langues Windows", "winlang", () => App.Open("ms-settings:regionlanguage"));
            SecondaryButton(g, new RectangleF(x0 + (w + 8) / 2, by, (w - 8) / 2, 36), "", "Quitter", "quit", () => app.Quit());
        }

        Hit HitAt(Point p)
        {
            var q = new PointF(p.X / s, p.Y / s);
            for (int i = hits.Count - 1; i >= 0; i--) if (hits[i].R.Contains(q)) return hits[i];
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var h = HitAt(e.Location);
            string id = h == null ? null : h.Id;
            Cursor = h != null && h.A != null ? Cursors.Hand : Cursors.Default;
            if (id != hoverId) { hoverId = id; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) { if (hoverId != null) { hoverId = null; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            app.Pin();
            if (e.Button != MouseButtons.Left) return;
            var h = HitAt(e.Location);
            if (h != null && h.A != null) { h.A(); Invalidate(); }
        }

        public void HideNow() { anim.Stop(); Hide(); Page = "usage"; hoverId = null; }
    }

    // ───────────────────────────── Horloge de la barre des tâches (millisecondes) ─────────────────────────────
    // Petite fenêtre posée PILE sur l'horloge de Windows 11 (TextBlocks « TimeInnerTextBlock » / « DateInnerTextBlock »
    // de Shell_TrayWnd, trouvés par UI Automation) qui la redessine avec les millisecondes : « 16:05:09,123 » + la date.
    // - transparente aux clics : survol, info-bulle et clic (calendrier) vont à la vraie horloge dessous ;
    // - fond refait à chaque image depuis le liseré de 1 px AUTOUR de la fenêtre (interpolation de Coons) : suit le
    //   survol de Windows, et la fenêtre reste visible sur les captures d'écran (pas de WDA_EXCLUDEFROMCAPTURE) ;
    // - toujours juste au-dessus de la barre des tâches dans l'ordre Z ; cachée en plein écran et session verrouillée.
    // Police mesurée sur la vraie horloge le 2026-12-08 : Segoe UI 21,25 px à 175 % (= 12,15 px × échelle),
    // lissage gris, TextContrast 0, calée à droite des TextBlocks (−0,25 px) et centrée dans leur hauteur (+0,25 px).
    // PIÈGE : FindFirst (vue « contrôle ») ne trouve PAS ces TextBlocks → parcours brut (RawViewWalker) en largeur.
    sealed class TaskbarClock : NativeWindow
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Native.RECT r);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        [DllImport("gdi32.dll")] static extern bool GdiFlush();
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BMIH bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref Native.POINT pos, ref Native.SIZE size, IntPtr src, ref Native.POINT srcPos, int key, ref Native.BLENDFUNCTION blend, int flags);
        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
        [DllImport("kernel32.dll")] static extern void GetSystemTimePreciseAsFileTime(out long ft);
        [StructLayout(LayoutKind.Sequential)] struct BMIH { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }

        // Image 32 bits (DIB « haut en bas », BGRA) sélectionnée dans un DC mémoire
        sealed class Surface : IDisposable
        {
            public readonly int W, H; public readonly IntPtr Dc, Px; readonly IntPtr bmp, old;
            public Surface(int w, int h)
            {
                W = w; H = h;
                IntPtr scr = GetDC(IntPtr.Zero);
                Dc = CreateCompatibleDC(scr);
                var bi = new BMIH { biSize = Marshal.SizeOf(typeof(BMIH)), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
                bmp = CreateDIBSection(scr, ref bi, 0, out Px, IntPtr.Zero, 0);
                ReleaseDC(IntPtr.Zero, scr);
                old = SelectObject(Dc, bmp);
            }
            public void Dispose() { SelectObject(Dc, old); DeleteObject(bmp); DeleteDC(Dc); }
        }

        // Où Windows dessine son horloge (pixels physiques), relevé en arrière-plan par UI Automation
        sealed class Spot
        {
            public IntPtr Tray; public Rectangle TrayRect, Time, Date, Button; public int LeftLimit;
            public bool Same(Spot o) { return o != null && Tray == o.Tray && TrayRect == o.TrayRect && Time == o.Time && Date == o.Date && Button == o.Button && LeftLimit == o.LeftLimit; }
        }

        static readonly HashSet<string> ShellClasses = new HashSet<string>
        {
            "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "Windows.UI.Core.CoreWindow",
            "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow"
        };

        volatile Spot spot;
        volatile bool running; int gen;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 100 };
        bool on, shown, light, fullscreen, missLogged;
        Spot laid; Rectangle win;                     // relevé utilisé pour la mise en page + rectangle de la fenêtre (écran)
        Surface frame, ring; Bitmap maskBmp; byte[] baseBuf, workBuf, maskBuf, ringBuf, ringPrev;
        // Mélange du texte : sRGB ↔ lumière linéaire, et couverture → opacité (contraste renforcé de DirectWrite)
        static readonly float[] ToLin = MakeToLin();
        static readonly byte[] ToSrgb = MakeToSrgb();
        readonly float[] alphaLut = new float[256];
        bool linearBlend;
        Font fTime, fDate; RectangleF rTime, rDate; string timeFmt, dateStr; DateTime dateDay, nextSlow, nextCap, hotUntil;
        Rectangle monitor;
        Color ink = Color.White;
        static readonly StringFormat SF = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        // statistiques (mode test --horloge et journal)
        public int Frames, Caps; public double FrameMs, PreMs, CapMs, DrawMs, PushMs;

        public TaskbarClock() { timer.Tick += (o, e) => Frame(); }

        public bool Visible { get { return shown; } }
        public Rectangle Bounds { get { return win; } }

        public void Start()
        {
            if (on) return;
            on = true;
            if (Handle == IntPtr.Zero)
            {
                var cp = new CreateParams
                {
                    Caption = "Horloge Cool Token Usage Ring",
                    Style = unchecked((int)0x80000000), // WS_POPUP
                    // LAYERED | TRANSPARENT (clics traversants) | TOOLWINDOW | NOACTIVATE | TOPMOST
                    ExStyle = 0x80000 | 0x20 | 0x80 | 0x08000000 | 0x8,
                };
                CreateHandle(cp);
            }
            running = true;
            int g = ++gen;
            new Thread(() => FinderLoop(g)) { IsBackground = true, Name = "Horloge : UI Automation" }.Start();
            timer.Interval = 100; timer.Start();
        }

        public void Stop()
        {
            if (!on) return;
            on = false; running = false; wake.Set();
            timer.Stop();
            HideOverlay();
            spot = null; laid = null;
        }

        // ── Relevé UI Automation (fil d'arrière-plan : un explorateur occupé ne bloque jamais l'interface)
        UIA.AutomationElement elTime, elDate, elBtn; IntPtr elTray;

        void FinderLoop(int g)
        {
            while (running && g == gen)
            {
                Spot s = null;
                try { s = Locate(); }
                catch (Exception ex) { elTime = null; if (!missLogged) { missLogged = true; App.Log("Horloge : UI Automation a échoué (" + ex.GetType().Name + " : " + ex.Message + ")"); } }
                if (g != gen) break;
                if (s == null && !missLogged) { missLogged = true; App.Log("Horloge : horloge de Windows introuvable (TimeInnerTextBlock)"); }
                spot = s;
                wake.WaitOne(s == null ? 2000 : 500);
            }
        }

        Spot Locate()
        {
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) { elTime = null; return null; }
            Native.RECT tr; GetWindowRect(tray, out tr); // AVANT les rectangles UIA : sert à suivre la barre qui glisse
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (elTime == null || elTray != tray) Find(tray);
                if (elTime == null) return null;
                try
                {
                    var s = new Spot { Tray = tray, TrayRect = Rectangle.FromLTRB(tr.L, tr.T, tr.R, tr.B), Time = Rect(elTime) };
                    s.Date = elDate != null ? Rect(elDate) : Rectangle.Empty;
                    if (s.Time.Width <= 0 || s.Time.Height <= 0) return null; // horloge masquée
                    // Limite à gauche : bord droit du premier bouton voisin (batterie, volume…) à ne pas recouvrir
                    var btn = elBtn != null ? Rect(elBtn) : Rectangle.Empty;
                    s.Button = btn;
                    int left =Math.Min(s.Time.Left, s.Date.IsEmpty ? int.MaxValue : s.Date.Left);
                    s.LeftLimit = btn.IsEmpty ? left - s.Time.Height : btn.Left - s.Time.Height; // à défaut : marge d'une ligne
                    var w = UIA.TreeWalker.RawViewWalker;
                    var p = elBtn != null ? w.GetPreviousSibling(elBtn) : null;
                    for (int i = 0; p != null && i < 8; i++, p = w.GetPreviousSibling(p))
                    {
                        var r = Rect(p);
                        if (r.Width <= 0 || r.Height <= 0 || r.Right > left) continue; // ex. l'élément de 430 px qui chevauche tout
                        s.LeftLimit = r.Right; break;
                    }
                    return s;
                }
                catch (Exception) { elTime = null; } // élément disparu (explorateur relancé…) : on recherche une fois
            }
            return null;
        }

        void Find(IntPtr tray)
        {
            elTray = tray; elTime = elDate = elBtn = null;
            var w = UIA.TreeWalker.RawViewWalker;
            var q = new Queue<KeyValuePair<UIA.AutomationElement, int>>();
            q.Enqueue(new KeyValuePair<UIA.AutomationElement, int>(UIA.AutomationElement.FromHandle(tray), 0));
            int n = 0;
            while (q.Count > 0 && elTime == null && n < 400)
            {
                var it = q.Dequeue();
                for (var c = w.GetFirstChild(it.Key); c != null; c = w.GetNextSibling(c))
                {
                    n++;
                    if (c.Current.AutomationId == "TimeInnerTextBlock") { elTime = c; break; }
                    if (it.Value < 6) q.Enqueue(new KeyValuePair<UIA.AutomationElement, int>(c, it.Value + 1));
                }
            }
            if (elTime == null) return;
            elBtn = w.GetParent(elTime);
            for (var c = elBtn != null ? w.GetFirstChild(elBtn) : null; c != null; c = w.GetNextSibling(c))
                if (c.Current.AutomationId == "DateInnerTextBlock") { elDate = c; break; }
            missLogged = false;
        }

        static Rectangle Rect(UIA.AutomationElement e)
        {
            var r = e.Current.BoundingRectangle;
            if (r.IsEmpty || double.IsInfinity(r.Width) || double.IsInfinity(r.Height) || double.IsNaN(r.X)) return Rectangle.Empty;
            return Rectangle.FromLTRB((int)Math.Round(r.Left), (int)Math.Round(r.Top), (int)Math.Round(r.Right), (int)Math.Round(r.Bottom));
        }

        // ── Mise en page (quand l'horloge de Windows bouge, change de taille ou de thème)
        static string MakeTimeFormat()
        {
            var ci = CultureInfo.CurrentCulture;
            string p = ci.DateTimeFormat.LongTimePattern, ms = "'.'fff"; // toujours un point, pas la virgule de Windows
            int i = p.LastIndexOf("ss", StringComparison.Ordinal);
            if (i < 0)
            {
                int m = p.LastIndexOf("mm", StringComparison.Ordinal);
                if (m < 0) return p + ms;
                p = p.Insert(m + 2, ":ss"); i = m + 3;
            }
            return p.Insert(i + 2, ms);
        }

        static DateTime PreciseNow() { long ft; GetSystemTimePreciseAsFileTime(out ft); return DateTime.FromFileTime(ft); }

        static bool LightTaskbar()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k != null && Convert.ToInt32(k.GetValue("SystemUsesLightTheme", 0)) == 1;
            }
            catch { return false; }
        }

        bool Layout(Spot s)
        {
            float scale;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiY / 96f;
            float size = 12.15f * scale;
            timeFmt = MakeTimeFormat();
            var now = PreciseNow();
            dateDay = now.Date; dateStr = now.ToString(CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern, CultureInfo.CurrentCulture);
            int textR = Math.Max(s.Time.Right, s.Date.IsEmpty ? 0 : s.Date.Right);
            int textL = Math.Min(s.Time.Left, s.Date.IsEmpty ? int.MaxValue : s.Date.Left);
            float right = textR - 0.25f;
            int limit = s.LeftLimit + (int)Math.Ceiling(2 * scale);
            if (fDate == null || Math.Abs(fDate.Size - size) > 0.01f) { if (fDate != null) fDate.Dispose(); fDate = new Font("Segoe UI", size, GraphicsUnit.Pixel); }
            float wT, wD;
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                // Chiffres à chasse fixe dans Segoe UI : la largeur ne bouge pas d'une image à l'autre (AM/PM : remesuré à chaque relevé)
                wT =g.MeasureString(now.ToString(timeFmt, CultureInfo.CurrentCulture), fDate, PointF.Empty, SF).Width;
                wD = s.Date.IsEmpty ? 0 : g.MeasureString(dateStr, fDate, PointF.Empty, SF).Width;
                // Trop large pour la place (heure 12 h, grand texte…) : on réduit la ligne de l'heure seulement
                float avail = right - limit, tsize = wT > avail ? Math.Max(size * 0.6f, size * avail / wT) : size;
                if (fTime == null || Math.Abs(fTime.Size - tsize) > 0.01f) { if (fTime != null) fTime.Dispose(); fTime = new Font("Segoe UI", tsize, GraphicsUnit.Pixel); }
                if (tsize != size) wT = g.MeasureString(now.ToString(timeFmt, CultureInfo.CurrentCulture), fTime, PointF.Empty, SF).Width;
            }
            int L = Math.Max(limit, (int)Math.Floor(Math.Min(textL - 1, right - Math.Max(wT, wD) - 2)));
            int T = s.Time.Top, B = s.Date.IsEmpty ? s.Time.Bottom : Math.Max(s.Time.Bottom, s.Date.Bottom);
            var r = Rectangle.FromLTRB(L, T, textR + 1, B);
            if (r.Width <= 4 || r.Height <= 4 || r.Width > 800 || r.Height > 300) return false;
            win = r;
            rTime = new RectangleF(0, s.Time.Top - T + 0.25f, right - L, s.Time.Height);
            rDate = s.Date.IsEmpty ? RectangleF.Empty : new RectangleF(0, s.Date.Top - T + 0.25f, right - L, s.Date.Height);
            light = LightTaskbar();
            ink = light ? Color.FromArgb(228, 0, 0, 0) : Color.White; // TextFillColorPrimary de WinUI (clair : #E4000000)
            // Texte clair sur fond sombre : mélange en lumière linéaire (comme DirectWrite, il « grossit » le texte).
            // Texte sombre (barre claire, non vérifié) : le mélange linéaire l'amincirait → mélange sRGB classique.
            linearBlend = !light;
            for (int c = 0; c < 256; c++)
            {
                float a = c / 255f;
                alphaLut[c] = a * (EnhancedContrast + 1) / (a * EnhancedContrast + 1) * (ink.A / 255f);
            }
            if (frame == null || frame.W != r.Width || frame.H != r.Height)
            {
                FreeSurfaces();
                frame = new Surface(r.Width, r.Height);
                ring = new Surface(r.Width + 2, r.Height + 2);
                maskBmp = new Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                baseBuf = new byte[r.Width * r.Height * 4];
                workBuf = new byte[baseBuf.Length];
                maskBuf = new byte[baseBuf.Length];
                ringBuf = new byte[ring.W * ring.H * 4];
            }
            ringPrev = null; // fond à refaire
            laid = s;
            return true;
        }

        void FreeSurfaces()
        {
            if (maskBmp != null) { maskBmp.Dispose(); maskBmp = null; }
            if (frame != null) { frame.Dispose(); frame = null; }
            if (ring != null) { ring.Dispose(); ring = null; }
        }

        // ── Texte « à la DirectWrite ». GDI+ seul donnait un texte MAIGRE : 19,8 % d'encre en moins que l'horloge de
        // Windows (mesuré le 2026-12-08). Correction ajustée sur une
        // capture de la vraie horloge : masque de couverture GDI+ (blanc sur noir), contraste renforcé k = 1 (la valeur
        // par défaut de DirectWrite) puis mélange en lumière linéaire → 100,5 % de l'encre de Windows.
        const float EnhancedContrast = 1f;

        static float[] MakeToLin()
        {
            var t = new float[256];
            for (int i = 0; i < 256; i++) { double v = i / 255.0; t[i] = (float)(v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4)); }
            return t;
        }
        static byte[] MakeToSrgb() // lumière linéaire (0..1, 4096 pas) → sRGB 0..255
        {
            var t = new byte[4096];
            for (int i = 0; i < 4096; i++)
            {
                double l = i / 4095.0, v = l <= 0.0031308 ? l * 12.92 : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;
                t[i] = (byte)Math.Max(0, Math.Min(255, Math.Round(v * 255)));
            }
            return t;
        }

        // Dessine le texte dans buf (BGRA, taille de la fenêtre), calé à droite et centré dans r
        void DrawText(byte[] buf, string text, Font f, RectangleF r)
        {
            int W = win.Width, H = win.Height;
            int y0 = Math.Max(0, (int)Math.Floor(r.Top) - 1), y1 = Math.Min(H, (int)Math.Ceiling(r.Bottom) + 1);
            if (y1 <= y0) return;
            using (var g = Graphics.FromImage(maskBmp))
            {
                g.Clear(Color.Black);
                g.TextRenderingHint = TextRenderingHint.AntiAlias; g.TextContrast = 0;
                g.DrawString(text, f, Brushes.White, r, SF);
            }
            var d = maskBmp.LockBits(new Rectangle(0, y0, W, y1 - y0), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try { for (int y = 0; y < y1 - y0; y++) Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), maskBuf, y * W * 4, W * 4); }
            finally { maskBmp.UnlockBits(d); }
            float lb = ToLin[ink.B], lg = ToLin[ink.G], lr = ToLin[ink.R];
            for (int i = 0, n = (y1 - y0) * W; i < n; i++)
            {
                int c = maskBuf[i * 4 + 1];
                if (c == 0) continue;
                float a = alphaLut[c], na = 1 - a;
                int o = (y0 * W + i) * 4;
                if (linearBlend)
                {
                    buf[o] = ToSrgb[(int)((ToLin[buf[o]] * na + lb * a) * 4095 + 0.5f)];
                    buf[o + 1] = ToSrgb[(int)((ToLin[buf[o + 1]] * na + lg * a) * 4095 + 0.5f)];
                    buf[o + 2] = ToSrgb[(int)((ToLin[buf[o + 2]] * na + lr * a) * 4095 + 0.5f)];
                }
                else
                {
                    buf[o] = (byte)(buf[o] * na + ink.B * a + 0.5f);
                    buf[o + 1] = (byte)(buf[o + 1] * na + ink.G * a + 0.5f);
                    buf[o + 2] = (byte)(buf[o + 2] * na + ink.R * a + 0.5f);
                }
            }
        }

        // ── Une image
        void Frame()
        {
            if (!on) return;
            var sw = Stopwatch.StartNew();
            var now = DateTime.Now;
            var s = spot;
            if (s == null || !IsWindow(s.Tray)) { HideOverlay(); return; }

            if (now >= nextSlow) // vérifications lentes : plein écran, verrouillage, thème clair/sombre, écran
            {
                nextSlow = now.AddMilliseconds(250);
                fullscreen = Fullscreen(s);
                monitor = Screen.FromRectangle(s.Time).Bounds;
                if (LightTaskbar() != light) laid = null;
            }
            if (fullscreen || !Native.IsWindowVisible(s.Tray)) { HideOverlay(); return; }
            if (!s.Same(laid) && !Layout(s)) { HideOverlay(); return; }

            // La barre a bougé depuis le relevé (masquage automatique qui glisse…) : on la suit et on redemande un relevé
            Native.RECT tr; GetWindowRect(s.Tray, out tr);
            int dx = tr.L - laid.TrayRect.Left, dy = tr.T - laid.TrayRect.Top;
            if (dx != 0 || dy != 0) wake.Set();
            var pos = new Rectangle(win.X + dx, win.Y + dy, win.Width, win.Height);
            if (!monitor.Contains(pos)) { HideOverlay(); return; }

            // Liseré de 1 px autour de la fenêtre (ce que Windows affiche à côté : fond, survol, appui).
            // La capture coûte ~5,5 ms (DWM recopie l'image, mesuré le 2026-12-08) → seulement quand il peut changer :
            // souris sur l'horloge (survol / appui, + 0,6 s pour le fondu de Windows), sinon 2 fois par seconde.
            double t0 = sw.Elapsed.TotalMilliseconds; PreMs += t0;
            var hot = laid.Button.IsEmpty ? pos : laid.Button; hot.Offset(dx, dy); hot.Inflate(6, 6);
            if (hot.Contains(Cursor.Position)) hotUntil = now.AddMilliseconds(600);
            if (ringPrev == null || now < hotUntil || now >= nextCap)
            {
                nextCap = now.AddMilliseconds(500);
                IntPtr scr = GetDC(IntPtr.Zero);
                BitBlt(ring.Dc, 0, 0, ring.W, ring.H, scr, pos.X - 1, pos.Y - 1, 0x00CC0020 /*SRCCOPY*/);
                ReleaseDC(IntPtr.Zero, scr);
                GdiFlush();
                Marshal.Copy(ring.Px, ringBuf, 0, ringBuf.Length);
                Caps++;
                if (ringPrev == null || !RingSame()) BuildBase();
            }
            double t1 = sw.Elapsed.TotalMilliseconds; CapMs += t1 - t0;
            var t = PreciseNow();
            if (t.Date != dateDay) { dateDay = t.Date; dateStr = t.ToString(CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern, CultureInfo.CurrentCulture); BuildBase(); }

            // Image : fond + date (en cache) puis l'heure avec les millisecondes
            Buffer.BlockCopy(baseBuf, 0, workBuf, 0, baseBuf.Length);
            DrawText(workBuf, t.ToString(timeFmt, CultureInfo.CurrentCulture), fTime, rTime);
            Marshal.Copy(workBuf, 0, frame.Px, workBuf.Length);
            GdiFlush();
            double t2 = sw.Elapsed.TotalMilliseconds; DrawMs += t2 - t1;
            var size = new Native.SIZE { W = win.Width, H = win.Height }; var src = new Native.POINT(); var dst = new Native.POINT { X = pos.X, Y = pos.Y };
            var bf = new Native.BLENDFUNCTION { Op = 0, Flags = 0, Alpha = 255, Format = 1 };
            UpdateLayeredWindow(Handle, IntPtr.Zero, ref dst, ref size, frame.Dc, ref src, 0, ref bf, 2 /*ULW_ALPHA*/);
            PushMs += sw.Elapsed.TotalMilliseconds - t2;
            if (!shown) { Native.ShowWindow(Handle, 4 /*SW_SHOWNOACTIVATE*/); shown = true; timer.Interval = 15; }

            // Ordre Z : juste au-dessus de la barre (un clic sur la barre la remonte tout en haut)
            IntPtr prev = GetWindow(s.Tray, 3 /*GW_HWNDPREV*/);
            if (prev != Handle && !SetWindowPos(Handle, prev == IntPtr.Zero ? new IntPtr(-1) : prev, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x200))
                SetWindowPos(Handle, new IntPtr(-1) /*HWND_TOPMOST*/, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x200);

            Frames++; FrameMs += sw.Elapsed.TotalMilliseconds;
        }

        void HideOverlay()
        {
            if (shown && Handle != IntPtr.Zero) Native.ShowWindow(Handle, 0 /*SW_HIDE*/);
            shown = false;
            if (on) timer.Interval = 250; // en attente : on regarde 4 fois par seconde si elle doit revenir
        }

        // Plein écran (jeu, vidéo, F11…) ou session verrouillée : la barre est cachée, l'horloge aussi
        bool Fullscreen(Spot s)
        {
            int st;
            if (SHQueryUserNotificationState(out st) == 0 && (st == 1 /*verrouillé, écran de veille*/ || st == 3 /*Direct3D exclusif*/)) return true;
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == Handle || ShellClasses.Contains(Native.ClassOf(fg))) return false;
            Native.RECT r;
            if (!GetWindowRect(fg, out r) || IsZoomed(fg)) return false;
            var mon = Screen.FromRectangle(s.Time).Bounds;
            return r.L <= mon.Left && r.T <= mon.Top && r.R >= mon.Right && r.B >= mon.Bottom;
        }

        // Le liseré a-t-il changé ? Seulement le BORD : l'intérieur de la capture, c'est notre propre fenêtre
        bool RingSame()
        {
            int RW = ring.W, RH = ring.H;
            for (int x = 0; x < RW; x++) if (!PxEq(x) || !PxEq((RH - 1) * RW + x)) return false;
            for (int y = 1; y < RH - 1; y++) if (!PxEq(y * RW) || !PxEq(y * RW + RW - 1)) return false;
            return true;
        }
        bool PxEq(int i) { i *= 4; return ringBuf[i] == ringPrev[i] && ringBuf[i + 1] == ringPrev[i + 1] && ringBuf[i + 2] == ringPrev[i + 2]; }

        // Fond SANS le texte de Windows : surface de Coons tendue sur le liseré (exacte pour un fond uni, un dégradé
        // ou le rectangle de survol dont les bords verticaux traversent la fenêtre), puis la date par-dessus
        void BuildBase()
        {
            if (ringPrev == null || ringPrev.Length != ringBuf.Length) ringPrev = new byte[ringBuf.Length];
            Buffer.BlockCopy(ringBuf, 0, ringPrev, 0, ringBuf.Length);
            int W = win.Width, H = win.Height, RW = W + 2;
            byte[] rg = ringBuf, o = baseBuf;
            for (int c = 0; c < 3; c++)
            {
                float c00 = rg[c], c10 = rg[(W + 1) * 4 + c], c01 = rg[((H + 1) * RW) * 4 + c], c11 = rg[((H + 1) * RW + W + 1) * 4 + c];
                for (int y = 0; y < H; y++)
                {
                    float v = (y + 1f) / (H + 1f);
                    float lc = rg[((y + 1) * RW) * 4 + c], rc = rg[((y + 1) * RW + W + 1) * 4 + c];
                    for (int x = 0; x < W; x++)
                    {
                        float u = (x + 1f) / (W + 1f);
                        float top = rg[(x + 1) * 4 + c], bot = rg[((H + 1) * RW + x + 1) * 4 + c];
                        float val = (1 - v) * top + v * bot + (1 - u) * lc + u * rc
                                  - ((1 - u) * (1 - v) * c00 + u * (1 - v) * c10 + (1 - u) * v * c01 + u * v * c11);
                        o[(y * W + x) * 4 + c] = (byte)(val < 0 ? 0 : val > 255 ? 255 : val + 0.5f);
                    }
                }
            }
            for (int i = 3; i < o.Length; i += 4) o[i] = 255;
            if (!rDate.IsEmpty) DrawText(o, dateStr, fDate, rDate);
        }
    }

    // ───────────────────────────── Application ─────────────────────────────
    class App : ApplicationContext
    {
        public Settings S = Settings.Load();
        public Theme Theme { get { return Themes.Get(S.Theme); } }
        public Snap Snap = new Snap();
        public int SessionsOpen, SessionsBusy;

        // Vrais chiffres du /usage, que Claude Code garde en cache dans ~/.claude.json (cachedUsageUtilization)
        public double P5 = -1, P7 = -1;
        public DateTime R5 = DateTime.MinValue, R7 = DateTime.MinValue, Fetched = DateTime.MinValue;
        DateTime claudeJsonMtime = DateTime.MinValue, lastReal = DateTime.MinValue;
        static readonly string ClaudeJson = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json");

        static readonly string LiveJson = Path.Combine(Settings.Dir, "statusline.json");
        DateTime liveMtime = DateTime.MinValue;

        class Reading { public DateTime At = DateTime.MinValue; public double P5 = -1, P7 = -1; public DateTime R5 = DateTime.MinValue, R7 = DateTime.MinValue; }
        Reading fromCache = new Reading(), fromLive = new Reading();

        static string ReadShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8)) return sr.ReadToEnd();
        }

        // Deux sources : la barre d'état (après chaque message, la plus fraîche) et la copie du /usage dans ~/.claude.json
        bool ReadReal()
        {
            lastReal = DateTime.Now;
            bool changed = false;
            try
            {
                var mt = File.GetLastWriteTimeUtc(ClaudeJson);
                if (mt != claudeJsonMtime)
                {
                    claudeJsonMtime = mt;
                    string txt = ReadShared(ClaudeJson);
                    int i = txt.IndexOf("\"cachedUsageUtilization\"", StringComparison.Ordinal);
                    if (i >= 0)
                    {
                        string sec = txt.Substring(i, Math.Min(6000, txt.Length - i));
                        var fm = Regex.Match(sec, "\"fetchedAtMs\"\\s*:\\s*(\\d+)");
                        var rd = new Reading();
                        if (fm.Success) rd.At = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(fm.Groups[1].Value)).LocalDateTime;
                        if (!Window(sec, "five_hour", out rd.P5, out rd.R5)) { rd.P5 = -1; rd.R5 = DateTime.MinValue; }
                        if (!Window(sec, "seven_day", out rd.P7, out rd.R7)) { rd.P7 = -1; rd.R7 = DateTime.MinValue; }
                        fromCache = rd; changed = true;
                    }
                }
            }
            catch { }
            try
            {
                if (File.Exists(LiveJson))
                {
                    var mt = File.GetLastWriteTimeUtc(LiveJson);
                    if (mt != liveMtime)
                    {
                        liveMtime = mt;
                        string txt = ReadShared(LiveJson);
                        var rd = new Reading { At = mt.ToLocalTime() };
                        if (!LiveWindow(txt, "five_hour", out rd.P5, out rd.R5)) { rd.P5 = -1; rd.R5 = DateTime.MinValue; }
                        if (!LiveWindow(txt, "seven_day", out rd.P7, out rd.R7)) { rd.P7 = -1; rd.R7 = DateTime.MinValue; }
                        fromLive = rd; changed = true;
                    }
                }
            }
            catch { }
            if (!changed) return false;
            Merge();
            return true;
        }

        // La lecture la plus récente gagne (barre d'état ou cache du /usage)
        void Merge()
        {
            var all = new[] { fromLive, fromCache }.OrderByDescending(r => r.At).ToList();
            var b5 = all.FirstOrDefault(r => r.P5 >= 0); var b7 = all.FirstOrDefault(r => r.P7 >= 0);
            Fetched = all[0].At;
            if (b5 != null) { P5 = b5.P5; R5 = b5.R5; }
            if (b7 != null) { P7 = b7.P7; R7 = b7.R7; }
            Scanner.RealR5 = R5; Scanner.RealR7 = R7;
        }

        // Format de la barre d'état : "five_hour": { "used_percentage": 41.2, "resets_at": 1796… (secondes) ou "2026-…" }
        public static bool LiveWindow(string json, string key, out double p, out DateTime r)
        {
            p = -1; r = DateTime.MinValue;
            try
            {
                var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\\{([^}]*)\\}");
                if (!m.Success) return false;
                string b = m.Groups[1].Value;
                var mp = Regex.Match(b, "\"used_percentage\"\\s*:\\s*([\\d.]+)");
                var mr = Regex.Match(b, "\"resets_at\"\\s*:\\s*(?:\"([^\"]+)\"|([\\d.]+))");
                if (!mp.Success || !mr.Success) return false;
                p = double.Parse(mp.Groups[1].Value, CultureInfo.InvariantCulture);
                if (mr.Groups[1].Success) r = DateTimeOffset.Parse(mr.Groups[1].Value, CultureInfo.InvariantCulture).LocalDateTime;
                else
                {
                    double v = double.Parse(mr.Groups[2].Value, CultureInfo.InvariantCulture);
                    r = (v > 1e12 ? DateTimeOffset.FromUnixTimeMilliseconds((long)v) : DateTimeOffset.FromUnixTimeSeconds((long)v)).LocalDateTime;
                }
                return true;
            }
            catch { return false; }
        }

        static bool Window(string sec, string key, out double p, out DateTime r)
        {
            p = -1; r = DateTime.MinValue;
            var m = Regex.Match(sec, "\"" + key + "\"\\s*:\\s*\\{([^}]*)\\}");
            if (!m.Success) return false;
            string b = m.Groups[1].Value;
            var mp = Regex.Match(b, "\"utilization_precise\"\\s*:\\s*([\\d.]+)");
            if (!mp.Success) mp = Regex.Match(b, "\"utilization\"\\s*:\\s*([\\d.]+)");
            var mr = Regex.Match(b, "\"resets_at\"\\s*:\\s*\"([^\"]+)\"");
            if (!mp.Success || !mr.Success) return false;
            p = double.Parse(mp.Groups[1].Value, CultureInfo.InvariantCulture);
            r = DateTimeOffset.Parse(mr.Groups[1].Value, CultureInfo.InvariantCulture).LocalDateTime;
            return true;
        }

        readonly NotifyIcon claude = new NotifyIcon();
        readonly NotifyIcon lang = new NotifyIcon();
        readonly Popup popup;
        readonly Scanner scanner = new Scanner();
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 50 };
        readonly System.Windows.Forms.Timer clickTimer = new System.Windows.Forms.Timer();
        readonly ContextMenuStrip claudeMenu = new ContextMenuStrip(), langMenu = new ContextMenuStrip();
        readonly SynchronizationContext ui;

        bool pinned, hoverPending, dialogOpen, scanning, noHover, rescan;
        DateTime hoverStart, lastInside, lastIconMove, lastScan = DateTime.MinValue, lastSessions = DateTime.MinValue, started = DateTime.Now;
        IntPtr lastFg; int langKey = -1, sparkKey = -1, tickN;
        IntPtr claudeHicon = IntPtr.Zero, langHicon = IntPtr.Zero;

        public Popup PreviewPopup { get { return popup; } }

        // Chiffres INVENTÉS, pour les captures d'écran : aucun fichier lu
        void Demo()
        {
            var now = DateTime.Now;
            S = new Settings { Folder = @"C:\Projets" };
            P5 = 42.3; R5 = now.AddHours(2).AddMinutes(13); P7 = 31.8; R7 = now.Date.AddDays(4).AddHours(9); Fetched = now.AddMinutes(-2);
            SessionsOpen = 2; SessionsBusy = 1;
            var s = new Snap { Ready = true, BlockActive = true, BlockStart = R5.AddHours(-5), BlockEnd = R5, BlockTok = 1240000, BlockMsgs = 164 };
            s.DayTok = new long[] { 1900000, 3400000, 800000, 2700000, 4100000, 1500000, 2300000 };
            s.DayMsgs = new[] { 210, 388, 96, 301, 452, 170, 264 };
            for (int i = 0; i < 7; i++) s.Days[i] = now.Date.AddDays(i - 6);
            s.WeekTok = s.DayTok.Sum();
            s.CalStart = R7.AddDays(-7); s.CalEnd = R7; s.CalTok = 7900000; s.CalMsgs = 886; s.FirstDay = now.Date.AddDays(-60);
            s.RTok = new long[] { 2300000, 7900000, 96000000 }; s.RPrompts = new[] { 38, 127, 1604 };
            s.RMsgs = new[] { 264, 886, 11250 }; s.RTools = new[] { 141, 502, 6480 };
            Snap = s;
        }

        public App(bool preview, bool demo = false)
        {
            if (demo) { popup = new Popup(this); Demo(); return; }
            Scanner.WeekDay = S.WeekDay; Scanner.WeekMin = S.WeekMin;
            popup = new Popup(this);
            ReadSessions(); ReadReal();
            Snap = scanner.Scan();
        }

        public App()
        {
            Scanner.WeekDay = S.WeekDay; Scanner.WeekMin = S.WeekMin;
            popup = new Popup(this);
            var h = popup.Handle; // crée le handle (marshalling vers l'UI)
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

            ReadReal();

            // Icône Claude (pas d'info-bulle : le popup la remplace)
            claude.Text = "";
            claude.MouseMove += (o, e) => OnClaudeMove();
            claude.MouseClick += (o, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                clickTimer.Stop();
                // Ouvert par le SURVOL → le clic l'épingle (il reste ouvert) au lieu de le fermer :
                // sinon un clic juste après l'ouverture au survol le refermait aussitôt.
                if (popup.Visible && !pinned) { pinned = true; hoverPending = false; popup.Invalidate(); }
                // Déjà épinglé → on ferme (et pas de réouverture au survol tant que la souris reste dessus)
                else if (popup.Visible) { popup.HideNow(); pinned = false; hoverPending = false; noHover = true; }
                // Fermé → ouverture IMMÉDIATE (avant : attente du délai de double-clic, ~0,5 s).
                // Un double-clic referme le popup puis lance Claude Code (MouseDoubleClick).
                else ShowPopup(true);
            };
            claude.MouseDoubleClick += (o, e) => { if (e.Button == MouseButtons.Left) { clickTimer.Stop(); popup.HideNow(); LaunchClaude(); } };
            claudeMenu.Items.Add("Nouvelle session Claude Code", null, (o, e) => LaunchClaude());
            claudeMenu.Items.Add("Afficher la session ouverte", null, (o, e) => OpenOrFocusClaude());
            claudeMenu.Items.Add("Afficher l'utilisation", null, (o, e) => ShowPopup(true));
            claudeMenu.Items.Add("Paramètres", null, (o, e) => { ShowPopup(true); popup.Page = "settings"; popup.Invalidate(); });
            claudeMenu.Items.Add(new ToolStripSeparator());
            claudeMenu.Items.Add("Quitter Cool Token Usage Ring", null, (o, e) => Quit());
            claudeMenu.Opening += (o, e) => popup.HideNow();
            claude.ContextMenuStrip = claudeMenu;

            clickTimer.Interval = SystemInformation.DoubleClickTime;
            clickTimer.Tick += (o, e) =>
            {
                clickTimer.Stop();
                ShowPopup(true);
            };

            // Icône de langue (rangée dans la flèche)
            lang.MouseClick += (o, e) => { if (e.Button == MouseButtons.Left) Native.ShowMenu(lang); };
            langMenu.Opening += (o, e) => BuildLangMenu();
            lang.ContextMenuStrip = langMenu;

            foreach (var m in new[] { claudeMenu, langMenu })
            {
                var mm = m;
                mm.Renderer = new MenuRenderer(() => Theme);
                mm.Font = new Font("Segoe UI", 9.5f);
                mm.ShowImageMargin = false;
                mm.Opened += (o, e) => Native.Round(mm.Handle, Theme.Border);
            }
            langMenu.ShowCheckMargin = true;

            UpdateClaudeIcon(true);
            claude.Visible = true;
            UpdateLangIcon(true);
            ApplyLangIcon();
            ApplyClock();

            tick.Tick += (o, e) => Tick();
            tick.Start();
            Refresh(true);
        }

        // ── Icônes
        void UpdateClaudeIcon(bool force)
        {
            int rem = RingPct();
            int state = SessionsBusy > 0 ? 2 : SessionsOpen > 0 ? 1 : 0;
            int frame = state == 2 ? (int)((uint)Environment.TickCount / 90 % 40) : 0; // animation quand Claude travaille
            bool light = LightTaskbar();
            int key = Theme.Accent.ToArgb() ^ (state << 1) ^ ((rem + 2) << 3) ^ (frame << 11) ^ (light ? 1 << 20 : 0) ^ (S.RingWeek ? 1 << 21 : 0);
            if (!force && key == sparkKey) return;
            sparkKey = key;
            using (var bmp = MakeClaudeIcon(SystemInformation.SmallIconSize.Width, rem, state, frame * 9f, light))
                SetIcon(claude, bmp, ref claudeHicon);
        }

        // Ce qui est UTILISÉ de la limite de 5 h, en % (−1 = inconnu) — l'anneau se remplit comme la barre du popup
        public int Remaining5h()
        {
            if (P5 < 0) return -1;
            if (DateTime.Now >= R5) return 0; // fenêtre terminée : rien d'utilisé
            return Math.Max(0, Math.Min(100, (int)Math.Round(P5)));
        }

        // Ce qui est UTILISÉ de la limite de la semaine, en % (−1 = inconnu)
        public int UsedWeek()
        {
            if (P7 < 0) return -1;
            if (DateTime.Now >= R7) return 0;
            return Math.Max(0, Math.Min(100, (int)Math.Round(P7)));
        }

        // % affiché par l'anneau de l'icône : 5 h par défaut, semaine si le réglage est activé
        public int RingPct() { return S.RingWeek ? UsedWeek() : Remaining5h(); }

        public void RingChanged() { UpdateClaudeIcon(true); }

        // Icône : anneau extérieur = part utilisée des 5 h (ou de la semaine, réglage RingWeek) ; centre = activité de Claude
        //   state 2 (travaille) : arc orange qui tourne · 1 (attend) : pastille orange fixe · 0 (aucune session) : pastille grise
        public Bitmap MakeClaudeIcon(int sz, int rem, int state, float angle, bool light)
        {
            var bmp = new Bitmap(sz, sz);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float c = sz / 2f;
                Color track = light ? Color.FromArgb(85, 0, 0, 0) : Color.FromArgb(105, 255, 255, 255); // fond de l'anneau bien visible

                float th = Math.Max(2.5f, sz * 0.14f), rr = c - th / 2 - 0.2f;
                var ring = new RectangleF(c - rr, c - rr, rr * 2, rr * 2);
                using (var p = new Pen(track, th)) g.DrawEllipse(p, ring);
                if (rem > 0)
                {
                    // rem = % utilisé : vert < 50, orange < 80, rouge au-delà ; au moins un petit bout visible
                    Color col = rem < 50 ? Color.FromArgb(80, 210, 120) : rem < 80 ? Color.FromArgb(245, 170, 60) : Color.FromArgb(235, 75, 70);
                    using (var p = new Pen(col, th) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawArc(p, ring, -90, Math.Max(14f, 360f * rem / 100f));
                }

                float inner = rr - th * 1.25f; // place disponible au centre
                if (state == 2)
                {
                    float t2 = Math.Max(2.5f, sz * 0.14f), r2 = inner - t2 / 2;
                    var rc = new RectangleF(c - r2, c - r2, r2 * 2, r2 * 2);
                    using (var p = new Pen(Draw.A(Theme.Accent, 70), t2)) g.DrawEllipse(p, rc);
                    using (var p = new Pen(Theme.Accent, t2) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawArc(p, rc, angle, 150);
                }
                else
                {
                    float d = inner * 1.7f;
                    Color fill = state == 1 ? Theme.Accent : (light ? Color.FromArgb(120, 0, 0, 0) : Color.FromArgb(130, 255, 255, 255));
                    using (var b = new SolidBrush(fill)) g.FillEllipse(b, c - d / 2, c - d / 2, d, d);
                }
            }
            return bmp;
        }

        static void SetIcon(NotifyIcon ni, Bitmap bmp, ref IntPtr old)
        {
            IntPtr hi = bmp.GetHicon();
            ni.Icon = Icon.FromHandle(hi);
            if (old != IntPtr.Zero) Native.DestroyIcon(old);
            old = hi;
        }

        static bool LightTaskbar()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k != null && Convert.ToInt32(k.GetValue("SystemUsesLightTheme", 0)) == 1;
            }
            catch { return false; }
        }

        int CurrentLangId()
        {
            IntPtr fg = lastFg != IntPtr.Zero ? lastFg : Native.GetForegroundWindow();
            uint pid; uint th = Native.GetWindowThreadProcessId(fg, out pid);
            return (int)((long)Native.GetKeyboardLayout(th) & 0xFFFF);
        }

        void UpdateLangIcon(bool force)
        {
            int id = CurrentLangId();
            bool light = LightTaskbar();
            int key = id ^ (light ? 0x10000 : 0);
            if (!force && key == langKey) return;
            langKey = key;
            string code = "??", name = "Langue du clavier";
            try { var ci = new CultureInfo(id); code = ci.TwoLetterISOLanguageName.ToUpperInvariant(); name = ci.DisplayName; } catch { }
            int sz = SystemInformation.SmallIconSize.Width;
            using (var bmp = new Bitmap(sz, sz))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    var c = light ? Color.FromArgb(30, 30, 30) : Color.White;
                    using (var f = new Font("Segoe UI Semibold", sz * 0.56f, GraphicsUnit.Pixel))
                    using (var b = new SolidBrush(c))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(code, f, b, new RectangleF(-2, 0, sz + 4, sz + 1), sf);
                }
                SetIcon(lang, bmp, ref langHicon);
            }
            string tip = name + " — clic pour changer";
            lang.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        public void ApplyLangIcon() { lang.Visible = S.LangIcon; }

        // Horloge de la barre des tâches avec les millisecondes (réglage « Horloge avec millisecondes »)
        TaskbarClock clock;
        public void ApplyClock()
        {
            if (S.Clock) { if (clock == null) clock = new TaskbarClock(); clock.Start(); }
            else if (clock != null) clock.Stop();
        }

        void BuildLangMenu()
        {
            langMenu.Items.Clear();
            int cur = CurrentLangId();
            foreach (InputLanguage il in InputLanguage.InstalledInputLanguages)
            {
                var it = new ToolStripMenuItem(il.Culture.DisplayName + "   ·   " + il.LayoutName);
                it.Checked = ((int)((long)il.Handle & 0xFFFF)) == cur;
                var hkl = il.Handle;
                it.Click += (o, e) => SwitchLang(hkl);
                langMenu.Items.Add(it);
            }
            langMenu.Items.Add(new ToolStripSeparator());
            langMenu.Items.Add("Paramètres de langue…", null, (o, e) => Open("ms-settings:regionlanguage"));
            langMenu.Items.Add("Astuce : Windows + Espace", null, null).Enabled = false;
        }

        void SwitchLang(IntPtr hkl)
        {
            var fg = lastFg;
            if (fg == IntPtr.Zero) return;
            Native.SetForegroundWindow(fg);
            Native.PostMessage(fg, 0x0050 /*WM_INPUTLANGCHANGEREQUEST*/, IntPtr.Zero, hkl);
            langKey = -1;
        }

        static readonly HashSet<string> ShellClasses = new HashSet<string>
        {
            "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
            "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "#32768", "Progman", "WorkerW"
        };

        void TrackForeground()
        {
            var fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return;
            uint pid; Native.GetWindowThreadProcessId(fg, out pid);
            if (pid == (uint)Process.GetCurrentProcess().Id) return;
            if (ShellClasses.Contains(Native.ClassOf(fg))) return;
            lastFg = fg;
        }

        // ── Popup : survol / clic
        void OnClaudeMove()
        {
            lastIconMove = DateTime.Now;
            if (popup.Visible || !S.HoverOpen || hoverPending || noHover) return;
            hoverPending = true; hoverStart = DateTime.Now;
        }

        bool CursorOnIcon()
        {
            var r = Native.IconRect(claude);
            if (!r.IsEmpty) { r.Inflate(2, 2); return r.Contains(Cursor.Position); }
            return (DateTime.Now - lastIconMove).TotalMilliseconds < 300;
        }

        void ShowPopup(bool pin)
        {
            hoverPending = false;
            pinned = pin;
            lastInside = DateTime.Now;
            if ((DateTime.Now - lastScan).TotalSeconds > 8) Refresh(false);
            ReadSessions();
            if (popup.Visible) { popup.Invalidate(); return; }
            popup.Page = "usage";
            popup.ShowAt(Native.IconRect(claude));
        }

        public void Pin() { pinned = true; }

        void Tick()
        {
            tickN++;
            var now = DateTime.Now;
            if (tickN % 4 == 0) { TrackForeground(); if (lang.Visible) UpdateLangIcon(false); }
            if ((now - lastSessions).TotalSeconds > 1.5) ReadSessions();
            UpdateClaudeIcon(false); // ne redessine que si quelque chose a changé (ou image suivante de l'animation)
            if ((now - lastReal).TotalSeconds > 3 && ReadReal()) Refresh(true);
            if ((now - lastScan).TotalSeconds > 45) Refresh(false);
            if (!S.PromoteDone && tickN % 40 == 0 && (now - started).TotalSeconds > 2) Promote();

            if (noHover && !popup.Visible && !CursorOnIcon()) noHover = false;
            if (hoverPending)
            {
                if (!CursorOnIcon()) hoverPending = false;
                else if ((now - hoverStart).TotalMilliseconds >= S.HoverDelay) ShowPopup(false);
            }
            if (popup.Visible && !dialogOpen)
            {
                bool inside = popup.Bounds.Contains(Cursor.Position) || CursorOnIcon();
                if (!pinned)
                {
                    if (inside) lastInside = now;
                    else if ((now - lastInside).TotalMilliseconds > 450) popup.HideNow();
                }
                else if (!inside && ((Native.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x02) & 0x8000) != 0))
                {
                    popup.HideNow(); pinned = false;
                }
                if (tickN % 20 == 0) popup.Invalidate(); // compte à rebours
            }
        }

        // ── Données
        public void Refresh(bool force)
        {
            if (scanning) { if (force) rescan = true; return; }
            scanning = true; lastScan = DateTime.Now;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Snap sn = null;
                try { sn = scanner.Scan(); } catch { }
                ui.Post(__ =>
                {
                    scanning = false; lastScan = DateTime.Now;
                    if (sn != null) { Snap = sn; if (popup.Visible) popup.Invalidate(); }
                    if (rescan) { rescan = false; Refresh(true); }
                }, null);
            });
        }

        void ReadSessions()
        {
            lastSessions = DateTime.Now;
            int open = 0, busy = 0;
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "sessions");
                if (Directory.Exists(dir))
                    foreach (var f in Directory.GetFiles(dir, "*.json"))
                    {
                        int pid;
                        if (!int.TryParse(Path.GetFileNameWithoutExtension(f), out pid)) continue;
                        try { using (var p = Process.GetProcessById(pid)) if (p.HasExited) continue; } catch { continue; }
                        open++;
                        try { if (File.ReadAllText(f).Contains("\"status\":\"busy\"")) busy++; } catch { }
                    }
            }
            catch { }
            SessionsOpen = open; SessionsBusy = busy;
        }

        // ── Actions
        // Fenêtre de la session Claude Code (interactive) la plus récemment active, ou IntPtr.Zero
        public static IntPtr FindSessionWindow()
        {
            var found = new List<KeyValuePair<long, int>>();
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "sessions");
                if (Directory.Exists(dir))
                    foreach (var f in Directory.GetFiles(dir, "*.json"))
                    {
                        int pid;
                        if (!int.TryParse(Path.GetFileNameWithoutExtension(f), out pid)) continue;
                        try { using (var p = Process.GetProcessById(pid)) if (p.HasExited) continue; } catch { continue; }
                        string js; try { js = File.ReadAllText(f); } catch { continue; }
                        if (js.Contains("\"kind\":") && !js.Contains("\"kind\":\"interactive\"")) continue;
                        var m = Regex.Match(js, "\"updatedAt\"\\s*:\\s*(\\d+)");
                        found.Add(new KeyValuePair<long, int>(m.Success ? long.Parse(m.Groups[1].Value) : 0, pid));
                    }
            }
            catch { }
            foreach (var kv in found.OrderByDescending(k => k.Key))
            {
                var h = Native.WindowOfConsoleProcess(kv.Value);
                if (h != IntPtr.Zero) return h;
            }
            return IntPtr.Zero;
        }

        // Double-clic : premier plan si Claude Code tourne déjà, sinon nouvelle session
        public void OpenOrFocusClaude()
        {
            popup.HideNow(); pinned = false;
            var h = FindSessionWindow();
            if (h != IntPtr.Zero) Native.BringToFront(h);
            else LaunchClaude();
        }

        public void LaunchClaude()
        {
            popup.HideNow(); pinned = false;
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
            if (!File.Exists(exe)) exe = "claude";
            string dir = Directory.Exists(S.Folder) ? S.Folder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string qdir = dir.EndsWith("\\") ? dir + "." : dir;
            CleanEnv();
            string psArgs = "-NoExit -NoLogo -Command \"& '" + exe.Replace("'", "''") + "'\"";
            try
            {
                if (S.Terminal == "wt")
                {
                    string wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
                    if (!File.Exists(wt)) wt = "wt.exe";
                    Process.Start(new ProcessStartInfo(wt, "-w new new-tab --title \"Claude Code\" -d \"" + qdir + "\" \"" + exe + "\"") { UseShellExecute = true, WorkingDirectory = dir });
                }
                else
                    Process.Start(new ProcessStartInfo("powershell.exe", psArgs) { UseShellExecute = true, WorkingDirectory = dir });
                Log("Claude Code lancé (" + S.Terminal + ", " + dir + ")");
            }
            catch (Exception ex)
            {
                Log("Échec du lancement : " + ex.Message + " → PowerShell");
                try { Process.Start(new ProcessStartInfo("powershell.exe", psArgs) { UseShellExecute = true, WorkingDirectory = dir }); }
                catch (Exception ex2) { Log("Échec PowerShell : " + ex2.Message); }
            }
        }

        // Retire les variables qu'une session Claude Code donne à ses enfants (sinon le nouveau Claude Code
        // se croit lancé DANS une autre session), sauf si l'utilisateur les a définies lui-même.
        [DllImport("userenv.dll", SetLastError = true)] static extern bool CreateEnvironmentBlock(out IntPtr env, IntPtr token, bool inherit);
        [DllImport("userenv.dll")] static extern bool DestroyEnvironmentBlock(IntPtr env);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr proc, uint access, out IntPtr token);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        // Environnement « neuf » de l'utilisateur (celui qu'aurait un programme lancé depuis le bureau)
        static Dictionary<string, string> FreshEnv()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            IntPtr tok, blk;
            if (!OpenProcessToken(GetCurrentProcess(), 0x0008 | 0x0002, out tok)) return d;
            try
            {
                if (!CreateEnvironmentBlock(out blk, tok, false)) return d;
                try
                {
                    IntPtr p = blk;
                    while (true)
                    {
                        string s = Marshal.PtrToStringUni(p);
                        if (string.IsNullOrEmpty(s)) break;
                        int i = s.IndexOf('=', 1);
                        if (i > 0) d[s.Substring(0, i)] = s.Substring(i + 1);
                        p = new IntPtr(p.ToInt64() + (s.Length + 1) * 2);
                    }
                }
                finally { DestroyEnvironmentBlock(blk); }
            }
            finally { CloseHandle(tok); }
            return d;
        }

        public static void CleanEnv()
        {
            // 1) Repartir de l'environnement neuf (retire NO_COLOR=1, GIT_EDITOR=true… du terminal d'outils de Claude)
            try
            {
                var fresh = FreshEnv();
                if (fresh.Count > 10 && fresh.ContainsKey("PATH"))
                {
                    foreach (System.Collections.DictionaryEntry kv in Environment.GetEnvironmentVariables())
                        if (!fresh.ContainsKey((string)kv.Key)) Environment.SetEnvironmentVariable((string)kv.Key, null);
                    foreach (var kv in fresh) Environment.SetEnvironmentVariable(kv.Key, kv.Value);
                }
            }
            catch { }
            // 2) Par sécurité, retirer les variables de session Claude Code restantes
            try
            {
                var user = Environment.GetEnvironmentVariables(EnvironmentVariableTarget.User);
                var machine = Environment.GetEnvironmentVariables(EnvironmentVariableTarget.Machine);
                foreach (System.Collections.DictionaryEntry kv in Environment.GetEnvironmentVariables())
                {
                    string n = (string)kv.Key;
                    bool claudeVar = n == "CLAUDECODE" || n == "CLAUDE_PID" || n == "AI_AGENT" || n.StartsWith("CLAUDE_CODE_", StringComparison.OrdinalIgnoreCase);
                    if (claudeVar && !user.Contains(n) && !machine.Contains(n)) Environment.SetEnvironmentVariable(n, null);
                }
            }
            catch { }
        }

        public static void Log(string msg)
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                File.AppendAllText(Path.Combine(Settings.Dir, "journal.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + "\r\n", new UTF8Encoding(false));
            }
            catch { }
        }

        // Menu pour choisir le jour ou l'heure du reset hebdomadaire (voir /usage dans Claude Code)
        public void PickWeekReset(bool day)
        {
            var m = new ContextMenuStrip { Renderer = new MenuRenderer(() => Theme), Font = new Font("Segoe UI", 9.5f), ShowImageMargin = false, ShowCheckMargin = true };
            if (day)
            {
                string[] days = { "lundi", "mardi", "mercredi", "jeudi", "vendredi", "samedi", "dimanche" };
                for (int i = 0; i < 7; i++)
                {
                    int k = i;
                    var it = new ToolStripMenuItem(days[i]) { Checked = S.WeekDay == i };
                    it.Click += (o, e) => { S.WeekDay = k; WeekChanged(); };
                    m.Items.Add(it);
                }
            }
            else
            {
                int min = S.WeekMin % 60;
                for (int h = 0; h < 24; h++)
                {
                    int v = h * 60 + min;
                    var it = new ToolStripMenuItem(h.ToString("00") + ":" + min.ToString("00")) { Checked = S.WeekMin == v };
                    it.Click += (o, e) => { S.WeekMin = v; WeekChanged(); };
                    m.Items.Add(it);
                }
                m.Items.Add(new ToolStripSeparator());
                var mm = new ToolStripMenuItem(min == 0 ? "Minutes : passer à :59" : "Minutes : passer à :00");
                mm.Click += (o, e) => { S.WeekMin = (S.WeekMin / 60) * 60 + (min == 0 ? 59 : 0); WeekChanged(); };
                m.Items.Add(mm);
            }
            dialogOpen = true;
            m.Opened += (o, e) => Native.Round(m.Handle, Theme.Border);
            m.Closed += (o, e) => { dialogOpen = false; pinned = true; lastInside = DateTime.Now; };
            m.Show(Cursor.Position);
        }

        void WeekChanged()
        {
            S.Save();
            Scanner.WeekDay = S.WeekDay; Scanner.WeekMin = S.WeekMin;
            Refresh(true);
            popup.Invalidate();
        }

        public void PickFolder()
        {
            dialogOpen = true;
            try
            {
                using (var d = new FolderBrowserDialog { Description = "Dossier dans lequel Claude Code s'ouvre", SelectedPath = S.Folder, ShowNewFolderButton = true })
                    if (d.ShowDialog(popup) == DialogResult.OK) { S.Folder = d.SelectedPath; S.Save(); }
            }
            finally { dialogOpen = false; pinned = true; popup.Invalidate(); }
        }

        public void ThemeChanged()
        {
            UpdateClaudeIcon(true);
            popup.Invalidate();
        }

        public static void Open(string what) { try { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true }); } catch { } }

        // Cache/affiche l'indicateur de langue d'origine de Windows (« FRA FR »)
        public static void SetSysLangHidden(bool hide)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\CTF\LangBar")) k.SetValue("ShowStatus", 3, RegistryValueKind.DWord);
                var cmd = "Set-WinLanguageBarOption -UseLegacyLanguageBar:$" + (hide ? "true" : "false");
                Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -WindowStyle Hidden -Command \"" + cmd + "\"") { CreateNoWindow = true, UseShellExecute = false });
            }
            catch { }
        }

        // Épingle l'icône Claude dans la barre et laisse celle de langue dans la flèche
        void Promote()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings", true))
                {
                    if (k == null) return;
                    int cid = Native.IconId(claude), lid = Native.IconId(lang);
                    bool found = false;
                    string me = Path.GetFileName(Application.ExecutablePath);
                    foreach (var n in k.GetSubKeyNames())
                        using (var sk = k.OpenSubKey(n, true))
                        {
                            var p = sk == null ? null : sk.GetValue("ExecutablePath") as string;
                            if (p == null || !p.EndsWith("\\" + me, StringComparison.OrdinalIgnoreCase)) continue;
                            object uidO = sk.GetValue("UID");
                            int uid = uidO is int ? (int)uidO : -1;
                            if (uid == cid) { sk.SetValue("IsPromoted", 1, RegistryValueKind.DWord); found = true; }
                            else if (uid == lid) sk.SetValue("IsPromoted", 0, RegistryValueKind.DWord);
                        }
                    if (found) { S.PromoteDone = true; S.Save(); }
                }
            }
            catch { }
        }

        public void Quit()
        {
            tick.Stop();
            if (clock != null) { clock.Stop(); clock.DestroyHandle(); }
            claude.Visible = false; lang.Visible = false;
            claude.Dispose(); lang.Dispose();
            ExitThread();
        }
    }

    static class Program
    {
        // Barre d'état de Claude Code : reçoit en JSON (stdin) les vraies limites (rate_limits) après chaque message.
        // On garde ce JSON pour le bouton et on affiche une ligne courte dans Claude Code.
        static void StatusLine()
        {
            string json = "";
            try { using (var r = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false))) json = r.ReadToEnd(); } catch { }
            string line = "";
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                if (json.Contains("\"rate_limits\""))
                {
                    Directory.CreateDirectory(Settings.Dir);
                    string f = Path.Combine(Settings.Dir, "statusline.json");
                    File.WriteAllText(f + ".tmp", json, new UTF8Encoding(false));
                    if (File.Exists(f)) File.Delete(f);
                    File.Move(f + ".tmp", f);
                }
                double p5, p7; DateTime r5, r7;
                bool ok5 = App.LiveWindow(json, "five_hour", out p5, out r5), ok7 = App.LiveWindow(json, "seven_day", out p7, out r7);
                if (ok5) line += "5 h : " + Math.Round(p5) + " % (reset " + r5.AddSeconds(-1).ToString("HH:mm") + ")";
                if (ok7) line += (line.Length > 0 ? "  ·  " : "") + "semaine : " + Math.Round(p7) + " %";
                var m = Regex.Match(json, "\"display_name\"\\s*:\\s*\"([^\"]+)\"");
                if (m.Success) line = m.Groups[1].Value + (line.Length > 0 ? "  ·  " + line : "");
            }
            catch { }
            // Calée à droite de sa ligne (impossible de la mettre sur la ligne « auto mode on » : Claude Code lui réserve sa propre ligne).
            // Le code ANSI de tête empêche Claude Code de supprimer les espaces ; 4 colonnes de marge pour éviter le « … ».
            int cols;
            if (line.Length > 0 && int.TryParse(Environment.GetEnvironmentVariable("COLUMNS"), out cols) && cols - 4 - line.Length > 0)
                line = "\u001b[0m" + new string(' ', cols - 4 - line.Length) + line;
            try
            {
                var b = Encoding.UTF8.GetBytes(line);
                using (var o = Console.OpenStandardOutput()) o.Write(b, 0, b.Length);
            }
            catch { }
        }

        // Test : capture d'une zone de l'écran en PNG, taille réelle et zoom ×4 (pixels nets)
        static void SaveShot(Rectangle r, string basePath)
        {
            using (var bmp = new Bitmap(r.Width, r.Height))
            {
                using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                bmp.Save(basePath + ".png");
                using (var big = new Bitmap(r.Width * 4, r.Height * 4))
                {
                    using (var g = Graphics.FromImage(big))
                    {
                        g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(bmp, 0, 0, big.Width, big.Height);
                    }
                    big.Save(basePath + "_x4.png");
                }
            }
        }

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length >= 1 && args[0] == "--statusline") { StatusLine(); return; }
            App.CleanEnv();
            if (args.Length >= 2 && args[0] == "--env") // test : environnement transmis à Claude Code
            {
                var sb = new StringBuilder();
                foreach (System.Collections.DictionaryEntry kv in Environment.GetEnvironmentVariables()) sb.AppendLine((string)kv.Key);
                File.WriteAllText(args[1], sb.ToString());
                return;
            }
            if (args.Length >= 1 && args[0] == "--lancer") { new App(true).LaunchClaude(); return; } // test du double-clic
            if (args.Length >= 2 && args[0] == "--trouver") // test : quelle fenêtre serait mise au premier plan
            {
                try { Native.SetProcessDPIAware(); } catch { }
                var h = App.FindSessionWindow();
                File.WriteAllText(args[1], h == IntPtr.Zero ? "aucune" : h + " | " + Native.ClassOf(h) + " | " + Native.TitleOf(h));
                return;
            }
            if (args.Length >= 2 && args[0] == "--montrer") // test : vrai popup à l'écran (verre + flou), capture PNG puis sortie
            {
                try { if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-2))) Native.SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.ThreadException += (o, e) => { File.WriteAllText(args[1] + ".erreur.txt", e.Exception.ToString()); Application.ExitThread(); };
                var app = new App(true);
                Popup.FrameLog = true;
                if (args.Length >= 3) { int gl; if (int.TryParse(args[2], out gl)) app.S.Glass = gl; }                var p = app.PreviewPopup;
                var wa = Screen.PrimaryScreen.WorkingArea;
                // Fond coloré derrière le popup, pour voir la transparence et le flou
                var fond = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = true, StartPosition = FormStartPosition.Manual };
                fond.Bounds = new Rectangle(wa.Right - 900, wa.Bottom - 1100, 900, 1100);
                fond.Paint += (o, e) =>
                {
                    var r0 = fond.ClientRectangle;
                    using (var b = new LinearGradientBrush(r0, Color.FromArgb(40, 90, 200), Color.FromArgb(230, 80, 60), 45f)) e.Graphics.FillRectangle(b, r0);
                    using (var b = new SolidBrush(Color.FromArgb(250, 220, 60))) e.Graphics.FillEllipse(b, 380, 120, 420, 420);
                    using (var b = new SolidBrush(Color.FromArgb(40, 200, 120))) e.Graphics.FillRectangle(b, 0, 650, 900, 160);
                    using (var f = new Font("Segoe UI", 60, FontStyle.Bold)) e.Graphics.DrawString("FOND TEST", f, Brushes.White, 60, 860);
                };
                fond.Show(); Application.DoEvents();
                p.ShowAt(new Rectangle(wa.Right - 320, wa.Bottom, 24, 24));
                if (args.Length >= 4) { p.Page = args[3]; p.Invalidate(); }
                var t = new System.Windows.Forms.Timer { Interval = 1500 };
                t.Tick += (o, e) =>
                {
                    t.Stop();
                    try
                    {
                        var r = Rectangle.Inflate(p.Bounds, 30, 30);
                        using (var bmp = new Bitmap(r.Width, r.Height))
                        {
                            using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                            bmp.Save(args[1]);
                        }
                    }
                    catch (Exception ex) { File.WriteAllText(args[1] + ".erreur.txt", ex.ToString()); }
                    Application.ExitThread();
                };
                t.Start();
                Application.Run();
                return;
            }
            if (args.Length >= 2 && args[0] == "--horloge") // test : horloge posée sur la vraie, captures avant/après (×1 et ×4) puis sortie
            {
                try { if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-2))) Native.SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                string dir = args[1]; Directory.CreateDirectory(dir);
                bool hover = args.Length >= 3 && args[2] == "survol"; // déplace la souris sur l'horloge (puis la remet)
                var scr = Screen.PrimaryScreen;
                var zone = new Rectangle(scr.Bounds.Right - 420, scr.WorkingArea.Bottom, 420, scr.Bounds.Bottom - scr.WorkingArea.Bottom);
                SaveShot(zone, Path.Combine(dir, "avant"));
                var c = new TaskbarClock(); c.Start();
                var keep = Cursor.Position; bool moved = false; var since = Stopwatch.StartNew();
                var t = new System.Windows.Forms.Timer { Interval = 2500 };
                t.Tick += (o, e) =>
                {
                    if (hover && !moved && c.Visible)
                    {
                        moved = true; var b = c.Bounds;
                        Cursor.Position = new Point(b.Right - 20, b.Top + b.Height / 2);
                        t.Interval = 900; return;
                    }
                    t.Stop();
                    SaveShot(zone, Path.Combine(dir, hover ? "survol" : "apres"));
                    double sec = since.Elapsed.TotalSeconds;
                    File.WriteAllText(Path.Combine(dir, "horloge.txt"), "visible=" + c.Visible + " rect=" + c.Bounds + " images=" + c.Frames +
                        " images/s=" + (c.Frames / sec).ToString("0.0") + " ms/image=" + (c.Frames > 0 ? (c.FrameMs / c.Frames).ToString("0.000") : "-") +
                        " | captures " + c.Caps + " | avant " + (c.PreMs / Math.Max(1, c.Frames)).ToString("0.000") + " capture " +(c.CapMs / Math.Max(1, c.Frames)).ToString("0.000") +
                        " dessin " + (c.DrawMs / Math.Max(1, c.Frames)).ToString("0.000") + " envoi " + (c.PushMs / Math.Max(1, c.Frames)).ToString("0.000"));
                    if (moved) Cursor.Position = keep;
                    c.Stop(); Application.ExitThread();
                };
                t.Start();
                Application.Run();
                return;
            }
            if (args.Length >= 2 && args[0] == "--apercu")
            {
                try { Native.SetProcessDPIAware(); } catch { }
                var app = new App(true, args.Length >= 3 && args[2] == "demo");
                foreach (var th in Themes.All)
                {
                    app.S.Theme = th.Id;
                    app.PreviewPopup.RenderTo(Path.Combine(args[1], "usage_" + th.Id + ".png"), 1.75f, "usage");
                }
                app.S.Theme = "orange";
                int keepTab = app.S.StatsTab;
                for (int t = 0; t < 3; t++)
                {
                    app.S.StatsTab = t;
                    app.PreviewPopup.RenderTo(Path.Combine(args[1], "onglet_" + t + ".png"), 1.75f, "usage");
                }
                app.S.StatsTab = keepTab;
                int[] rems = { app.Remaining5h(), 10, 60, 90 };
                using (var strip = new Bitmap(4 * 80, 80))
                {
                    using (var g = Graphics.FromImage(strip))
                    {
                        g.Clear(Color.FromArgb(32, 32, 32)); g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        int[] states = { 2, 1, 0, 2 };
                        for (int i = 0; i < 4; i++) using (var ic = app.MakeClaudeIcon(28, rems[i], states[i], 30, false)) g.DrawImage(ic, i * 80 + 12, 12, 56, 56);
                    }
                    strip.Save(Path.Combine(args[1], "icone.png"));
                }
                app.PreviewPopup.RenderTo(Path.Combine(args[1], "settings.png"), 1.75f, "settings");
                int keepGlass = app.S.Glass; app.S.Glass = 3;
                app.PreviewPopup.RenderTo(Path.Combine(args[1], "hyprland.png"), 1.75f, "usage");
                app.S.Glass = keepGlass;
                return;
            }
            bool created;
            using (var mutex = new Mutex(true, "CoolTokenUsageRing_unique", out created))
            {
                if (!created) return;
                try { if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-2))) Native.SetProcessDPIAware(); } catch { try { Native.SetProcessDPIAware(); } catch { } }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var s = Settings.Load();
                if (!File.Exists(Path.Combine(Settings.Dir, "reglages.ini")))
                    s.Save(); // premier lancement : rien d'autre n'est modifié dans Windows
                Application.Run(new App());
            }
        }
    }
}
