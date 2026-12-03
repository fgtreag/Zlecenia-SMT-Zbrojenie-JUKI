﻿// Zlecenia SMT – launcher (.exe)
// Z tego samego pliku powstają dwa programy (patrz ZBUDUJ_EXE.bat):
//   ZleceniaSMT.exe        – zlecenia
//   ZleceniaSMT-Admin.exe  – panel administratora (kompilacja z /define:ADMIN)
//   Zbrojenie JUKI          – zakładka w ZleceniaSMT.exe (strona zbrojenie.html wbudowana w program, /zbrojenie.html);
//                            kompilacja z /define:ZBROJENIE (osobny ZbrojenieSMT.exe) nie jest już używana
//                            DRUKUJ w Zbrojeniu JUKI zapisuje zlecenia do folderu „skrzynka” – Zlecenia SMT dodaje je same
// Program uruchamia lokalny serwer (tylko na tym komputerze), otwiera aplikację we własnym oknie
// (Microsoft Edge w trybie aplikacji – bez paska adresu) i zapisuje dane obok pliku .exe:
//   zlecenia-dane.json, zlecenia-konta.json, zlecenia-ustawienia.json, zlecenia-logi.jsonl
// Pliki mogą leżeć na dysku sieciowym – zapisy są chronione blokadą i kontrolą wersji pliku.

using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Management;
#if WEBVIEW2
using Microsoft.Web.WebView2.Core;
#endif

#if ADMIN
[assembly: AssemblyTitle("Zlecenia SMT – Administrator")]
#elif ZBROJENIE
[assembly: AssemblyTitle("Zbrojenie JUKI")]
#else
[assembly: AssemblyTitle("Zlecenia SMT")]
#endif
[assembly: AssemblyProduct("Zlecenia SMT")]
[assembly: AssemblyDescription("Ewidencja zleceń SMT")]
[assembly: AssemblyVersion("1.15.10.0")]
[assembly: AssemblyFileVersion("1.15.10.0")]

static class Program
{
    const string VERSION = "1.15.10";
    const string BK_PREFIX = "ZleceniaSMT_kopia_";
    const int BK_KEEP = 10;
#if ADMIN
    const string MODE = "admin";
    const string TITLE = "Zlecenia SMT – Administrator";
    const string MUTEX = "ZleceniaSMT_Admin_JednaInstancja";
    const string PROFILE = "okno-admin";
    const string LOCALDIR = "ZleceniaSMT";
    const string APPID = "ZleceniaSMT.Aplikacja";
    const string HTMLRES = "index.html";
#elif ZBROJENIE
    const string MODE = "setup";
    const string TITLE = "Zbrojenie JUKI";
    const string MUTEX = "ZbrojenieSMT_JednaInstancja";
    const string PROFILE = "okno";
    const string LOCALDIR = "ZbrojenieSMT";          // osobny folder w %LOCALAPPDATA% – okna obu programów sobie nie przeszkadzają
    const string APPID = "ZbrojenieSMT.Aplikacja";
    const string HTMLRES = "zbrojenie.html";
#else
    const string MODE = "orders";
    const string TITLE = "Zlecenia SMT";
    const string MUTEX = "ZleceniaSMT_JednaInstancja";
    const string PROFILE = "okno";
    const string LOCALDIR = "ZleceniaSMT";
    const string APPID = "ZleceniaSMT.Aplikacja";
    const string HTMLRES = "index.html";
#endif

    static string baseDir, logFile, lockFile, bkLockFile, inboxDir, inboxDirPa, edgeProfile;
    static DateTime lastBkErrDay = DateTime.MinValue;
    static readonly Dictionary<string, string> files = new Dictionary<string, string>();
    static HttpListener listener;
    static byte[] html, htmlZb, htmlPa, htmlSi;
    static Process win;
    static volatile int activations = 0;         // ile razy ktoś próbował uruchomić program drugi raz
    static string winMode = "edge";
#if WEBVIEW2
    static AppForm mainForm;
#endif
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("shell32.dll", SetLastError = true)] static extern int SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string id);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    // ---------- okna Windows (Otwórz / Zapisz / Folder) zawsze na środku okna programu ----------
    delegate bool EnumWinProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint tid, EnumWinProc cb, IntPtr l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out WinRect r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)] struct WinRect { public int L, T, R, B; }
    // obszar, na którego środku ma się pokazać okno: okno programu (to, w którym kliknięto), a gdy go nie ma – ekran główny
    static Rectangle DialogArea(IntPtr app)
    {
        WinRect r;
        if (app != IntPtr.Zero && GetWindowRect(app, out r) && r.L > -30000 && r.R - r.L > 300 && r.B - r.T > 200) return Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
        return Screen.PrimaryScreen.WorkingArea;
    }
    // niewidoczne okno-właściciel na środku okna programu + zegar, który przesuwa okno dialogowe dokładnie na środek
    static Form DialogOwner(Rectangle area)
    {
        Form owner = new Form();
        owner.TopMost = true; owner.ShowInTaskbar = false; owner.FormBorderStyle = FormBorderStyle.None;
        owner.StartPosition = FormStartPosition.Manual; owner.Width = 1; owner.Height = 1; owner.Opacity = 0;
        owner.Location = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
        owner.Show(); owner.Activate();
        return owner;
    }
    static System.Windows.Forms.Timer CenterDialogSoon(Rectangle area)
    {
        uint tid = GetCurrentThreadId(); int tries = 0;
        System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
        t.Interval = 15;
        t.Tick += delegate
        {
            if (++tries > 300) { t.Stop(); return; }
            IntPtr found = IntPtr.Zero;
            EnumThreadWindows(tid, delegate (IntPtr h, IntPtr l)
            {
                StringBuilder sb = new StringBuilder(64); GetClassName(h, sb, 64);
                if (sb.ToString() == "#32770" && IsWindowVisible(h)) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            if (found == IntPtr.Zero) return;
            t.Stop();
            WinRect d; if (!GetWindowRect(found, out d)) return;
            int w = d.R - d.L, hh = d.B - d.T;
            Rectangle wa = Screen.FromRectangle(area).WorkingArea;
            int x = area.Left + (area.Width - w) / 2, y = area.Top + (area.Height - hh) / 2;
            x = Math.Max(wa.Left, Math.Min(x, wa.Right - w)); y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - hh));
            SetWindowPos(found, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);   // bez zmiany rozmiaru, kolejności i aktywacji
        };
        t.Start();
        return t;
    }
    // ikona programu – z zasobu wbudowanego w .exe (ExtractAssociatedIcon nie działa dla ścieżek sieciowych \\serwer\...)
    static Icon appIcon;
    public static Icon AppIcon()
    {
        if (appIcon != null) return appIcon;
        try
        {
            using (Stream s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("ZleceniaSMT.app.ico"))
                if (s != null) { appIcon = new Icon(s, 256, 256); return appIcon; }
        }
        catch { }
        try { string exe = Application.ExecutablePath; if (!exe.StartsWith(@"\\")) appIcon = Icon.ExtractAssociatedIcon(exe); } catch { }
        return appIcon;
    }
    // lokalna kopia ikony (Windows 10 nie wczytuje ikon z ścieżek sieciowych \\serwer\... dla paska zadań)
    static string localIcon;
    public static string LocalIconPath()
    {
        if (localIcon != null && File.Exists(localIcon)) return localIcon;
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LOCALDIR);
            Directory.CreateDirectory(dir);
            string fp = Path.Combine(dir, "app.ico");
            using (Stream s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("ZleceniaSMT.app.ico"))
            {
                if (s == null) return null;
                byte[] b; using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); b = ms.ToArray(); }
                bool write = true;
                try { if (File.Exists(fp) && new FileInfo(fp).Length == b.Length) write = false; } catch { }
                if (write) File.WriteAllBytes(fp, b);
            }
            localIcon = fp; return fp;
        }
        catch { return null; }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageW(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore ps);
    static Icon bigIco, smallIco;
    // ikona okna na pasku zadań – działa tak samo na Windows 10 i 11 (także dla okna Edge w trybie awaryjnym)
    public static void ApplyWindowIdentity(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            string ico = LocalIconPath();
            if (bigIco == null || smallIco == null)
            {
                int bw = Math.Max(32, GetSystemMetrics(11)), sw = Math.Max(16, GetSystemMetrics(49));   // SM_CXICON, SM_CXSMICON
                if (ico != null) { bigIco = new Icon(ico, bw, bw); smallIco = new Icon(ico, sw, sw); }
                else { Icon a = AppIcon(); if (a != null) { bigIco = new Icon(a, bw, bw); smallIco = new Icon(a, sw, sw); } }
            }
            if (bigIco != null) SendMessageW(hwnd, 0x80, (IntPtr)1, bigIco.Handle);     // WM_SETICON, ICON_BIG
            if (smallIco != null) SendMessageW(hwnd, 0x80, (IntPtr)0, smallIco.Handle); // ICON_SMALL
            Guid iid = new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
            IPropertyStore ps;
            if (SHGetPropertyStoreForWindow(hwnd, ref iid, out ps) == 0 && ps != null)
            {
                Guid fmt = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
                if (ico != null) SetProp(ps, fmt, 3, ico + ",0");                     // RelaunchIconResource
                SetProp(ps, fmt, 4, TITLE);                                             // RelaunchDisplayNameResource
                SetProp(ps, fmt, 2, RelaunchCommand());                                 // RelaunchCommand (na NAS – przez lokalny explorer.exe)
                SetProp(ps, fmt, 5, APPID);                         // ID (na końcu)
                ps.Commit();
                Marshal.ReleaseComObject(ps);
            }
        }
        catch { }
    }
    // program na dysku sieciowym (NAS, \\serwer\... albo litera zmapowanego dysku)
    public static bool OnNetwork()
    {
        try
        {
            string exe = Application.ExecutablePath;
            if (exe.StartsWith(@"\\")) return true;
            return new DriveInfo(Path.GetPathRoot(exe)).DriveType == DriveType.Network;
        }
        catch { return false; }
    }
    // Windows 10/11 nie pozwala przypiąć do paska zadań programu z dysku sieciowego – dlatego przy uruchomieniu z NAS
    // program kopiuje się jako mały lokalny starter do %LOCALAPPDATA%\...\Start (plik start.txt = ścieżka na NAS);
    // przypięta ikona i skrót w menu Start uruchamiają starter, a ten od razu uruchamia program z NAS i się zamyka
    // ustawienia każdego komputera (motyw, sortowanie, okno…) – w folderze programu: ustawienia-komputerow\<KOMPUTER>*.*
    internal static string PcFile(string suffix)
    {
        string n = Environment.MachineName;
        foreach (char ch in Path.GetInvalidFileNameChars()) n = n.Replace(ch, '_');
        return Path.Combine(baseDir ?? AppDomain.CurrentDomain.BaseDirectory, "ustawienia-komputerow", n + suffix);
    }
    static string LauncherDir() { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LOCALDIR, "Start"); }
    static string LauncherExe() { return Path.Combine(LauncherDir(), Path.GetFileName(Application.ExecutablePath)); }
    static string LauncherTarget()
    {
        try
        {
            string me = Path.GetFullPath(Application.ExecutablePath), dir = Path.GetFullPath(LauncherDir());
            if (!string.Equals(Path.GetDirectoryName(me).TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return null;
            string f = Path.Combine(dir, "start.txt");
            if (!File.Exists(f)) return null;
            string t = File.ReadAllText(f, Encoding.UTF8).Trim();
            if (t.Length == 0 || string.Equals(Path.GetFullPath(t), me, StringComparison.OrdinalIgnoreCase)) return null;
            return t;
        }
        catch { return null; }
    }
    static readonly object launcherLock = new object();
    static bool launcherOk = false;
    // przygotuj lokalny starter (tylko gdy program działa z NAS); true = starter gotowy
    static bool EnsureLauncher()
    {
        lock (launcherLock)
        {
            if (launcherOk) return true;
            if (!OnNetwork()) return false;
            try
            {
                string exe = Application.ExecutablePath, dst = LauncherExe(), txt = Path.Combine(LauncherDir(), "start.txt");
                Directory.CreateDirectory(LauncherDir());
                FileInfo a = new FileInfo(exe), b = new FileInfo(dst);
                if (!b.Exists || b.Length != a.Length || b.LastWriteTimeUtc != a.LastWriteTimeUtc)
                {
                    try { File.Copy(exe, dst, true); File.SetLastWriteTimeUtc(dst, a.LastWriteTimeUtc); }
                    catch { if (!b.Exists) return false; }   // starter akurat uruchomiony – zostaje poprzednia kopia (też działa)
                }
                // biblioteki WebView2 obok startera (program w nim tylko przekazuje uruchomienie, ale bez nich .NET mógłby nie wystartować)
                foreach (string dll in Directory.GetFiles(Path.GetDirectoryName(exe), "*.dll"))
                {
                    try { string d2 = Path.Combine(LauncherDir(), Path.GetFileName(dll)); if (!File.Exists(d2) || new FileInfo(d2).Length != new FileInfo(dll).Length) File.Copy(dll, d2, true); } catch { }
                }
                string cur = File.Exists(txt) ? File.ReadAllText(txt, Encoding.UTF8).Trim() : "";
                if (cur != exe) File.WriteAllText(txt, exe, new UTF8Encoding(false));
                launcherOk = true;
                return true;
            }
            catch { return false; }
        }
    }
    // co uruchamia przypięta ikona: na NAS – lokalny starter, lokalnie – sam program
    static string StartExe() { return EnsureLauncher() ? LauncherExe() : Application.ExecutablePath; }
    static string RelaunchCommand() { return "\"" + StartExe() + "\""; }
    // skrót w menu Start z tym samym AppUserModelID co okno – dzięki niemu „Przypnij do paska zadań” działa także na NAS
    public static string EnsureStartShortcut(string dir)
    {
        string exe = Application.ExecutablePath, lnk = Path.Combine(dir, TITLE + ".lnk");
        string target = StartExe(), args = "";
        Directory.CreateDirectory(dir);
        IShellLinkW sl = (IShellLinkW)new ShellLinkCo();
        try
        {
            if (File.Exists(lnk))
            {
                try
                {
                    ((IPersistFile)sl).Load(lnk, 0);
                    StringBuilder tp = new StringBuilder(1024), ar = new StringBuilder(2048);
                    sl.GetPath(tp, tp.Capacity, IntPtr.Zero, 0); sl.GetArguments(ar, ar.Capacity);
                    string id = GetLinkId(sl);
                    if (string.Equals(tp.ToString(), target, StringComparison.OrdinalIgnoreCase) && ar.ToString() == args && id == APPID) return lnk;   // aktualny – nic nie zmieniamy
                }
                catch { }
                Marshal.ReleaseComObject(sl); sl = (IShellLinkW)new ShellLinkCo();
            }
            sl.SetPath(target);
            sl.SetArguments(args);
            sl.SetWorkingDirectory(Path.GetDirectoryName(target));
            string ico = LocalIconPath();
            sl.SetIconLocation(ico ?? exe, 0);
            sl.SetDescription("Zlecenia SMT – zlecenia produkcyjne SMT");
            IPropertyStore ps = (IPropertyStore)sl;
            SetProp(ps, new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5, APPID);   // System.AppUserModel.ID
            ps.Commit();
            ((IPersistFile)sl).Save(lnk, true);
            return lnk;
        }
        finally { try { Marshal.ReleaseComObject(sl); } catch { } }
    }
    static string GetLinkId(IShellLinkW sl)
    {
        try
        {
            PropertyKey k = new PropertyKey(); k.fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"); k.pid = 5;
            PropVariant v = new PropVariant();
            if (((IPropertyStore)sl).GetValue(ref k, v) != 0 || v.vt != 31 || v.p == IntPtr.Zero) return "";
            string r = Marshal.PtrToStringUni(v.p);
            Marshal.FreeCoTaskMem(v.p);
            return r;
        }
        catch { return ""; }
    }
    static string StartMenuDir() { return Environment.GetFolderPath(Environment.SpecialFolder.Programs); }
    static void SetProp(IPropertyStore ps, Guid fmt, uint pid, string val)
    {
        PropertyKey k = new PropertyKey(); k.fmtid = fmt; k.pid = pid;
        PropVariant v = new PropVariant(); v.vt = 31; v.p = Marshal.StringToCoTaskMemUni(val);
        try { ps.SetValue(ref k, v); } finally { Marshal.FreeCoTaskMem(v.p); }
    }
    // okno Edge (tryb awaryjny) – po pojawieniu się dostaje ikonę programu
    // EnumWindows, IsWindowVisible, GetWindowText – zadeklarowane niżej (kolor paska tytułu)
    static void FixEdgeWindowIcon()
    {
        Thread t = new Thread(delegate ()
        {
            for (int i = 0; i < 40; i++)
            {
                Thread.Sleep(i < 10 ? 500 : 1500);
                EnumWindows(delegate (IntPtr h, IntPtr l)
                {
                    if (!IsWindowVisible(h)) return true;
                    StringBuilder sb = new StringBuilder(256); GetWindowText(h, sb, 256);
                    if (sb.ToString().StartsWith(TITLE)) ApplyWindowIdentity(h);
                    return true;
                }, IntPtr.Zero);
            }
        });
        t.IsBackground = true; t.Start();
    }

    static string PortFile() { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LOCALDIR, "port.txt"); }
    static readonly object fileLock = new object();
    static readonly object bkSync = new object();
    static readonly ManualResetEvent quit = new ManualResetEvent(false);
    static readonly Encoding Utf8 = new UTF8Encoding(false);

    static DateTime lastPing = DateTime.MinValue;
    static DateTime closeRequested = DateTime.MinValue;
    static readonly DateTime started = DateTime.Now;
    static volatile bool everPinged = false;

    [STAThread]
    static int Main()
    {
        // lokalny starter (kopia w %LOCALAPPDATA%) – uruchamia program z dysku NAS i od razu się zamyka
        string fwd = LauncherTarget();
        if (fwd != null)
        {
            if (File.Exists(fwd))
            {
                try { Process.Start(new ProcessStartInfo(fwd) { WorkingDirectory = Path.GetDirectoryName(fwd), UseShellExecute = true }); return 0; }
                catch (Exception ex) { StyledBox.Show(TITLE, "Nie udało się uruchomić programu z dysku sieciowego.", fwd + "\n" + ex.Message); return 1; }
            }
            StyledBox.Show(TITLE, "Brak dostępu do programu na dysku sieciowym (NAS).", "Sprawdź, czy dysk sieciowy jest podłączony:\n" + fwd);
            return 1;
        }
        bool created;
        Mutex mutex = new Mutex(true, MUTEX, out created);
        if (!created)
        {
            // program już działa – przełącz do jego okna (komunikat pokaże sama aplikacja)
            try
            {
                AllowSetForegroundWindow(-1);
                string pt = File.ReadAllText(PortFile()).Trim();
                HttpWebRequest rq = (HttpWebRequest)WebRequest.Create("http://localhost:" + pt + "/api/activate");
                rq.Timeout = 3000; rq.Proxy = null;
                using (WebResponse rs = rq.GetResponse()) { }
                return 0;
            }
            catch { }
            StyledBox.Show(TITLE, TITLE + " jest już uruchomione na tym komputerze.", "Przełącz się do otwartego okna na pasku zadań.");
            return 0;
        }
        try { SetCurrentProcessExplicitAppUserModelID(APPID); } catch { }
        try
        {
            baseDir = AppDomain.CurrentDomain.BaseDirectory;
            files["dane"] = Path.Combine(baseDir, "zlecenia-dane.json");
            files["konta"] = Path.Combine(baseDir, "zlecenia-konta.json");
            files["ustawienia"] = Path.Combine(baseDir, "zlecenia-ustawienia.json");
            files["notatki"] = Path.Combine(baseDir, "zlecenia-notatki.json");
            // Zbrojenie JUKI: wspólne dane (uwagi i szablony programów, historia wysłanych zleceń, stany magazynu)
            files["zbrojenie"] = Path.Combine(baseDir, "zbrojenie-dane.json");
            files["instrukcja"] = Path.Combine(baseDir, "zbrojenie-instrukcja.json");   // instrukcja obsługi (tekst + zdjęcia)
            files["zuzycie"] = Path.Combine(baseDir, "zbrojenie-zuzycie.json");
            files["zbrojenie-historia"] = Path.Combine(baseDir, "zbrojenie-historia.json");   // ostatnie joby ze wszystkich komputerów          // zużycie materiałów z wydrukowanych jobów (osobno – wspólny plik zostaje mały)
            // stan bieżącego joba Zbrojenia – osobno dla każdego komputera (dwie linie nie nadpisują sobie arkuszy)
            {
                string pcName = Environment.MachineName;
                foreach (char ch in Path.GetInvalidFileNameChars()) pcName = pcName.Replace(ch, '_');
                string stDir = Path.Combine(baseDir, "zbrojenie-stan");
                try { Directory.CreateDirectory(stDir); } catch { }
                files["zbrojenie-stan"] = Path.Combine(stDir, pcName + ".json");
                files["panasonic-stan"] = Path.Combine(stDir, pcName + "-panasonic.json");   // Zbrojenie Panasonic: wczytany CSV i wpisane zlecenia tego komputera
            }
            // linia PANASONIC: własne zlecenia (Zlecenia SMT Panasonic) i dane Zbrojenia Panasonic – osobne pliki, te same konta i ustawienia
            files["pana-dane"] = Path.Combine(baseDir, "zlecenia-panasonic-dane.json");
            files["pana-zuzycie"] = Path.Combine(baseDir, "zlecenia-panasonic-zuzycie.json");
            files["pana-zbrojenie"] = Path.Combine(baseDir, "zlecenia-panasonic-pomocnicze.json");
            files["pana-notatki"] = Path.Combine(baseDir, "zlecenia-panasonic-notatki.json");   // Notatki w Zlecenia SMT Panasonic
            files["panasonic"] = Path.Combine(baseDir, "panasonic-dane.json");          // Uwagi_Product, historia wysłanych zleceń
            files["panasonic-stany"] = Path.Combine(baseDir, "panasonic-stany.json");   // stany magazynowe dla Panasonic (osobny import)
            files["pana-instrukcja"] = Path.Combine(baseDir, "panasonic-instrukcja.json");
            files["sita"] = Path.Combine(baseDir, "sita-dane.json");   // grupa Sita: lista sit z kolorami (osobne kopie w kopie\SITA)   // Instrukcja Panasonic (edytor: tekst, tabele, zdjęcia)
            logFile = Path.Combine(baseDir, "zlecenia-logi.jsonl");
            lockFile = Path.Combine(baseDir, "zlecenia.lock");
            bkLockFile = Path.Combine(baseDir, "zlecenia-kopia.lock");
            inboxDir = Path.Combine(baseDir, "skrzynka");
            try { Directory.CreateDirectory(inboxDir); } catch { }
            inboxDirPa = Path.Combine(baseDir, "skrzynka-panasonic");
            edgeProfile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LOCALDIR, PROFILE);
            Directory.CreateDirectory(edgeProfile);
            // okno aplikacji nie proponuje zapisywania haseł
            try
            {
                string prefDir = Path.Combine(edgeProfile, "Default"), pref = Path.Combine(prefDir, "Preferences");
                if (!File.Exists(pref))
                {
                    Directory.CreateDirectory(prefDir);
                    File.WriteAllText(pref, "{\"credentials_enable_service\":false,\"credentials_enable_autosignin\":false,\"profile\":{\"password_manager_enabled\":false},\"autofill\":{\"profile_enabled\":false,\"credit_card_enabled\":false}}", Utf8);
                }
            }
            catch { }

            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(HTMLRES))
            using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); html = ms.ToArray(); }
            // Zbrojenie JUKI jako zakładka w Zlecenia SMT (2 w 1) – strona zbrojenie.html wbudowana w ten sam program
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("zbrojenie.html"))
                    if (s != null) using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); htmlZb = ms.ToArray(); }
            }
            catch { }
            // Zbrojenie Panasonic (i Narzędzia Panasonic) – strona panasonic.html wbudowana w ten sam program
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("panasonic.html"))
                    if (s != null) using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); htmlPa = ms.ToArray(); }
            }
            catch { }

            // Sita – strona sita.html wbudowana w ten sam program
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("sita.html"))
                    if (s != null) using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); htmlSi = ms.ToArray(); }
            }
            catch { }

            // stały port dla tego komputera i użytkownika Windows – ustawienia okna (tryb ciemny/jasny, sortowanie, ostatnia zakładka…)
            // są zapisane w przeglądarce dla adresu http://localhost:PORT, więc przy losowym porcie ginęły po każdym uruchomieniu
            int port = StartListener();
            try { listener.TimeoutManager.EntityBody = TimeSpan.FromHours(2); } catch { }
            try { Directory.CreateDirectory(Path.GetDirectoryName(PortFile())); File.WriteAllText(PortFile(), port.ToString()); } catch { }
            Thread srv = new Thread(Serve); srv.IsBackground = true; srv.Start();

            WriteLog("system", "ok", "✓ Uruchomiono " + (MODE == "admin" ? "panel administratora" : MODE == "setup" ? "Zbrojenie JUKI" : "aplikację") + " v" + VERSION + " · dane: " + baseDir);

            string url = "http://localhost:" + port + "/";
#if !ZBROJENIE
            // kopie zapasowe robi Zlecenia SMT – Zbrojenie JUKI tylko korzysta z tego samego folderu
            Thread bk = new Thread(BackupScheduler); bk.IsBackground = true; bk.Start();
#endif
            // licznik komputerów (Zbrojenie JUKI ma osobną listę: folder „obecnosc-zbrojenie”)
            Thread pr = new Thread(PresenceLoop); pr.IsBackground = true; pr.Start();
            // skrót w menu Start z AppUserModelID – przypinanie do paska zadań działa także z dysku NAS
            Thread lnkT = new Thread(delegate () { try { EnsureStartShortcut(StartMenuDir()); } catch { } }); lnkT.IsBackground = true; lnkT.SetApartmentState(ApartmentState.STA); lnkT.Start();

            // 1) własne okno aplikacji (WebView2, bez paska przeglądarki); 2) awaryjnie okno Edge
            if (!TryRunAppWindow(url))
            {
                win = OpenWindow(url);
                FixEdgeWindowIcon();
                if (win != null)
                {
                    Thread w = new Thread(delegate ()
                    {
                        DateTime t0 = DateTime.Now;
                        try { win.WaitForExit(); } catch { }
                        if ((DateTime.Now - t0).TotalSeconds > 6) { Thread.Sleep(800); quit.Set(); }
                    });
                    w.IsBackground = true; w.Start();
                }
                Thread mon = new Thread(WatchWindow); mon.IsBackground = true; mon.Start();
                quit.WaitOne();
            }
            PresenceRemove();
            WriteLog("system", "info", "Program zakończył działanie" + (MODE == "admin" ? " (panel administratora)" : MODE == "setup" ? " (Zbrojenie JUKI)" : ""));
            try { listener.Stop(); } catch { }
        }
        catch (Exception ex)
        {
            try { WriteLog("bledy", "error", "Błąd krytyczny launchera: " + ex.Message); } catch { }
            StyledBox.Show(TITLE, "Nie udało się uruchomić aplikacji", ex.Message);
            return 1;
        }
        finally { try { mutex.ReleaseMutex(); } catch { } }
        return 0;
    }

    // ---------- własne okno aplikacji (WebView2) ----------
    static string winWhy = "";
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool TryRunAppWindow(string url)
    {
#if WEBVIEW2
        if (!File.Exists(Path.Combine(baseDir, "Microsoft.Web.WebView2.Core.dll")) || !File.Exists(Path.Combine(baseDir, "Microsoft.Web.WebView2.WinForms.dll")) || !File.Exists(Path.Combine(baseDir, "WebView2Loader.dll")))
        {
            winWhy = "Brak plików Microsoft.Web.WebView2*.dll / WebView2Loader.dll obok " + (MODE == "setup" ? "ZbrojenieSMT.exe" : "ZleceniaSMT.exe") + " – uruchom ZBUDUJ_EXE.bat na komputerze z internetem";
            WriteLog("system", "info", winWhy + " – używam okna Edge");
            return false;
        }
        // Microsoft WebView2 Runtime – jeśli go brak, instalujemy (jednorazowo, w tle)
        string ver = null, verErr = "";
        try { ver = WebView2Version(); } catch (Exception ex) { verErr = ex.GetType().Name + ": " + ex.Message; }
        if (ver == null)
        {
            WriteLog("system", "info", "Brak Microsoft WebView2 Runtime na tym komputerze (" + verErr + ") – instaluję");
            string err = InstallWebView2();
            try { ver = WebView2Version(); } catch (Exception ex) { verErr = ex.GetType().Name + ": " + ex.Message; }
            if (ver == null)
            {
                winWhy = "Brak Microsoft WebView2 Runtime – automatyczna instalacja nie udała się (" + (err.Length > 0 ? err : verErr) + "). Zainstaluj ręcznie: go.microsoft.com/fwlink/p/?LinkId=2124703";
                WriteLog("bledy", "error", winWhy + " – używam okna Edge");
                return false;
            }
            WriteLog("system", "ok", "✓ Zainstalowano Microsoft WebView2 Runtime " + ver);
        }
        try { return RunAppForm(url); }
        catch (Exception ex)
        {
            winWhy = "Własne okno aplikacji niedostępne (" + ex.GetType().Name + ": " + ex.Message + ")";
            WriteLog("bledy", "error", winWhy + " – używam okna Edge");
            return false;
        }
#else
        winWhy = "Program zbudowano bez WebView2 (ZBUDUJ_EXE.bat nie pobrał plików WebView2) – uruchom ZBUDUJ_EXE.bat ponownie na komputerze z internetem";
        return false;
#endif
    }

#if WEBVIEW2
    [MethodImpl(MethodImplOptions.NoInlining)]
    static string WebView2Version() { return CoreWebView2Environment.GetAvailableBrowserVersionString(); }
#endif

    // pobiera i instaluje Microsoft WebView2 Runtime (Evergreen) – zwraca "" gdy się udało
    static string InstallWebView2()
    {
        string err = "";
        StyledWait.Run("Przygotowuję okno programu…", "Jednorazowo instaluję składnik Microsoft WebView2 (ok. 1–2 min). Nie zamykaj tego okna.", delegate
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
                string exe = Path.Combine(Path.GetTempPath(), "MicrosoftEdgeWebview2Setup.exe");
                using (WebClient wc = new WebClient()) wc.DownloadFile("https://go.microsoft.com/fwlink/p/?LinkId=2124703", exe);
                ProcessStartInfo psi = new ProcessStartInfo(exe, "/silent /install"); psi.UseShellExecute = false; psi.CreateNoWindow = true;
                using (Process pr = Process.Start(psi)) { if (!pr.WaitForExit(6 * 60 * 1000)) err = "przekroczono czas instalacji"; else if (pr.ExitCode != 0) err = "kod instalatora " + pr.ExitCode; }
            }
            catch (Exception ex) { err = ex.Message; }
        });
        return err;
    }

#if WEBVIEW2
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool RunAppForm(string url)
    {
        Application.EnableVisualStyles();
        AppForm f = new AppForm(url, TITLE + " v" + VERSION, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LOCALDIR, "webview"));
        mainForm = f; winMode = "webview2";
        try { f.Icon = Program.AppIcon(); } catch { }
        Application.Run(f);
        if (f.Failed)
        {
            winWhy = "Własne okno aplikacji nie uruchomiło się (" + f.FailReason + ")";
            WriteLog("bledy", "error", winWhy + " – używam okna Edge");
            return false;
        }
        WriteLog("system", "info", "Zamknięto okno aplikacji");
        return true;
    }
#endif

    // ---------- obecność: na ilu komputerach program jest otwarty ----------
    static readonly DateTime presenceSince = DateTime.Now;
    static string PresenceDir() { return PresenceDirFor(MODE == "setup" ? "zbrojenie" : "zlecenia"); }
    static string PresenceDirFor(string app) { return Path.Combine(baseDir, app == "zbrojenie" ? "obecnosc-zbrojenie" : app == "panasonic" ? "obecnosc-panasonic" : "obecnosc"); }
    static string PresenceFile()
    {
        string nm = Environment.MachineName + "_" + Process.GetCurrentProcess().Id + ".json";
        foreach (char ch in Path.GetInvalidFileNameChars()) nm = nm.Replace(ch, '_');
        return Path.Combine(PresenceDir(), nm);
    }
    static void PresenceLoop()
    {
        string fp = PresenceFile();
        Func<string> mk = () => "{\"pc\":" + Js(Environment.MachineName) + ",\"user\":" + Js(Environment.UserName) + ",\"pid\":" + Process.GetCurrentProcess().Id +
                      ",\"since\":" + Js(presenceSince.ToString("yyyy-MM-ddTHH:mm:ss")) + ",\"version\":" + Js(VERSION) + ",\"win\":" + Js(winMode) + ",\"why\":" + Js(winWhy) + "}";
        int n = 0;
        while (true)
        {
            try { Directory.CreateDirectory(PresenceDir()); File.WriteAllText(fp, mk(), Utf8); File.SetLastWriteTimeUtc(fp, DateTime.UtcNow); } catch { }
            // co ok. 5 min sprzątanie starych plików (komputery wyłączone bez zamknięcia programu)
            if (n++ % 30 == 0)
            {
                try { foreach (string f in Directory.GetFiles(PresenceDir(), "*.json")) if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalMinutes > 10) { try { File.Delete(f); } catch { } } } catch { }
                try { string zd = PresenceDirFor("zbrojenie"); if (zd != PresenceDir() && Directory.Exists(zd)) foreach (string f in Directory.GetFiles(zd, "*.json")) if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalMinutes > 10) { try { File.Delete(f); } catch { } } } catch { }
                try { string pd = PresenceDirFor("panasonic"); if (Directory.Exists(pd)) foreach (string f in Directory.GetFiles(pd, "*.json")) if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalMinutes > 10) { try { File.Delete(f); } catch { } } } catch { }
            }
            // zakładka Zbrojenie JUKI przestała się odzywać (zamknięta strona) – zdejmij ten komputer z listy Zbrojenia
            if (zbBeat != DateTime.MinValue && (DateTime.Now - zbBeat).TotalSeconds > 60) ZbPresenceRemove();
            if (paBeat != DateTime.MinValue && (DateTime.Now - paBeat).TotalSeconds > 60) PaPresenceRemove();
            Thread.Sleep(10000);
        }
    }
    static void PresenceRemove() { try { File.Delete(PresenceFile()); } catch { } ZbPresenceRemove(); PaPresenceRemove(); }
    // zakładka Zbrojenie Panasonic otwarta w tym programie – osobna lista komputerów (folder „obecnosc-panasonic”) do trybu „tylko na 1 komputerze”
    static DateTime paBeat = DateTime.MinValue, paSince = DateTime.MinValue;
    static string PaPresenceFile()
    {
        string nm = Environment.MachineName + "_" + Process.GetCurrentProcess().Id + ".json";
        foreach (char ch in Path.GetInvalidFileNameChars()) nm = nm.Replace(ch, '_');
        return Path.Combine(PresenceDirFor("panasonic"), nm);
    }
    static void PaPresenceBeat()
    {
        lock (zbLock)
        {
            if (paBeat == DateTime.MinValue || (DateTime.Now - paBeat).TotalSeconds > 60) paSince = DateTime.Now;
            paBeat = DateTime.Now;
            try
            {
                string fp = PaPresenceFile();
                Directory.CreateDirectory(Path.GetDirectoryName(fp));
                File.WriteAllText(fp, "{\"pc\":" + Js(Environment.MachineName) + ",\"user\":" + Js(Environment.UserName) + ",\"pid\":" + Process.GetCurrentProcess().Id +
                    ",\"since\":" + Js(paSince.ToString("yyyy-MM-ddTHH:mm:ss")) + ",\"version\":" + Js(VERSION) + "}", Utf8);
                File.SetLastWriteTimeUtc(fp, DateTime.UtcNow);
            }
            catch { }
        }
    }
    static void PaPresenceRemove() { lock (zbLock) { paBeat = DateTime.MinValue; try { File.Delete(PaPresenceFile()); } catch { } } }
    // zakładka Zbrojenie JUKI otwarta w tym programie – osobna lista komputerów (folder „obecnosc-zbrojenie”), odświeżana przez stronę co 10 s
    static DateTime zbBeat = DateTime.MinValue, zbSince = DateTime.MinValue;
    static readonly object zbLock = new object();
    static string ZbPresenceFile()
    {
        string nm = Environment.MachineName + "_" + Process.GetCurrentProcess().Id + ".json";
        foreach (char ch in Path.GetInvalidFileNameChars()) nm = nm.Replace(ch, '_');
        return Path.Combine(PresenceDirFor("zbrojenie"), nm);
    }
    static void ZbPresenceBeat()
    {
        lock (zbLock)
        {
            if (zbBeat == DateTime.MinValue || (DateTime.Now - zbBeat).TotalSeconds > 60) zbSince = DateTime.Now;
            zbBeat = DateTime.Now;
            try
            {
                string fp = ZbPresenceFile();
                Directory.CreateDirectory(Path.GetDirectoryName(fp));
                File.WriteAllText(fp, "{\"pc\":" + Js(Environment.MachineName) + ",\"user\":" + Js(Environment.UserName) + ",\"pid\":" + Process.GetCurrentProcess().Id +
                    ",\"since\":" + Js(zbSince.ToString("yyyy-MM-ddTHH:mm:ss")) + ",\"version\":" + Js(VERSION) + "}", Utf8);
                File.SetLastWriteTimeUtc(fp, DateTime.UtcNow);
            }
            catch { }
        }
    }
    static void ZbPresenceRemove() { lock (zbLock) { zbBeat = DateTime.MinValue; try { File.Delete(ZbPresenceFile()); } catch { } } }
    static string PresenceList() { return PresenceList(PresenceDir()); }
    static readonly Dictionary<string, DateTime[]> presSeen = new Dictionary<string, DateTime[]>(StringComparer.OrdinalIgnoreCase);
    static bool PresenceAlive(string f, DateTime mt)
    {
        lock (presSeen)
        {
            DateTime now = DateTime.UtcNow; DateTime[] v;
            if (!presSeen.TryGetValue(f, out v)) { v = new DateTime[] { mt, Math.Abs((now - mt).TotalSeconds) < 600 ? now : now.AddSeconds(-41) }; presSeen[f] = v; }
            else if (v[0] != mt) { v[0] = mt; v[1] = now; }
            return (now - v[1]).TotalSeconds <= 40 || Math.Abs((now - mt).TotalSeconds) <= 40;
        }
    }
    static string PresenceList(string dir)
    {
        StringBuilder sb = new StringBuilder("{\"me\":" + Js(Environment.MachineName) + ",\"mePid\":" + Process.GetCurrentProcess().Id + ",\"list\":[");
        bool first = true;
        try
        {
            foreach (string f in Directory.GetFiles(dir, "*.json"))
            {
                try
                {
                    DateTime t = File.GetLastWriteTimeUtc(f);
                    // zegary komputerów (i NAS) mogą się różnić o minuty – „żywy” = plik zmienił się w ciągu ostatnich 40 s
                    // wg TEGO komputera (śledzimy zmiany daty pliku), albo jego data jest świeża
                    if (!PresenceAlive(f, t)) continue;
                    string s = File.ReadAllText(f, Utf8).Trim();
                    if (!s.StartsWith("{") || !s.EndsWith("}")) continue;
                    if (!first) sb.Append(","); first = false;
                    sb.Append(s.Substring(0, s.Length - 1)).Append(",\"seen\":").Append(Js(t.ToLocalTime().ToString("yyyy-MM-ddTHH:mm:ss"))).Append("}");
                }
                catch { }
            }
        }
        catch { }
        sb.Append("]}");
        return sb.ToString();
    }

    // Zamyka okno programu, procesy WebView2 / Edge uruchomione przez program i sam program
    static void QuitAll()
    {
        Thread.Sleep(500);
        int me = Process.GetCurrentProcess().Id;
        List<int> kill = new List<int>();
        try
        {
            string wvDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LOCALDIR);
            using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT ProcessId, ParentProcessId, CommandLine FROM Win32_Process WHERE Name='msedgewebview2.exe' OR Name='msedge.exe' OR Name='chrome.exe'"))
            {
                foreach (ManagementObject o in s.Get())
                {
                    string cl = Convert.ToString(o["CommandLine"]) ?? "";
                    int pid = Convert.ToInt32(o["ProcessId"]), ppid = Convert.ToInt32(o["ParentProcessId"]);
                    if (ppid == me || cl.IndexOf(wvDir, StringComparison.OrdinalIgnoreCase) >= 0) kill.Add(pid);
                }
            }
        }
        catch { }
        try { if (win != null && !win.HasExited) kill.Add(win.Id); } catch { }
        foreach (int pid in kill) { try { Process.GetProcessById(pid).Kill(); } catch { } }
        PresenceRemove();
        try { listener.Stop(); } catch { }
        Environment.Exit(0);
    }

    static void WatchWindow()
    {
        while (true)
        {
            Thread.Sleep(1000);
            DateTime now = DateTime.Now;
            if (closeRequested != DateTime.MinValue && (now - closeRequested).TotalSeconds > 5 && lastPing < closeRequested) { quit.Set(); return; }
            if (everPinged && (now - lastPing).TotalMinutes > 3) { quit.Set(); return; }
            if (!everPinged && (now - started).TotalMinutes > 3) { quit.Set(); return; }
        }
    }

    static string StablePortFile() { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LOCALDIR, "port-staly.txt"); }
    static int StartListener()
    {
        List<int> tryPorts = new List<int>();
        try { int sp; if (File.Exists(StablePortFile()) && int.TryParse(File.ReadAllText(StablePortFile()).Trim(), out sp) && sp > 1024 && sp < 65536) tryPorts.Add(sp); } catch { }
        int h = 0; foreach (char c in (Environment.UserName + "|" + LOCALDIR).ToLowerInvariant()) h = (h * 31 + c) & 0x7fffffff;
        int basePort = 47100 + (h % 700) * 3;
        for (int i = 0; i < 4; i++) if (!tryPorts.Contains(basePort + i)) tryPorts.Add(basePort + i);
        tryPorts.Add(0);   // ostatecznie – dowolny wolny port
        foreach (int tp in tryPorts)
        {
            int port = tp == 0 ? FreePort() : tp;
            HttpListener l = new HttpListener();
            try
            {
                l.Prefixes.Add("http://localhost:" + port + "/");
                // duże załączniki (do 5 GB) – dłuższy czas na przesłanie treści żądania
                try { l.TimeoutManager.EntityBody = TimeSpan.FromHours(2); l.TimeoutManager.DrainEntityBody = TimeSpan.FromHours(2); } catch { }
                l.Start();
            }
            catch { try { l.Close(); } catch { } continue; }
            listener = l;
            if (tp != 0) try { Directory.CreateDirectory(Path.GetDirectoryName(StablePortFile())); File.WriteAllText(StablePortFile(), port.ToString()); } catch { }
            return port;
        }
        throw new Exception("Nie udało się uruchomić lokalnego serwera programu (brak wolnego portu)");
    }
    static int FreePort()
    {
        TcpListener l = new TcpListener(IPAddress.Loopback, 0);
        l.Start(); int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        return p;
    }

    static List<string> BrowserCandidates()
    {
        List<string> candidates = new List<string>();
        string pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
        string pf = Environment.GetEnvironmentVariable("ProgramFiles");
        string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (string root in new string[] { pf86, pf, lad })
            if (!string.IsNullOrEmpty(root)) candidates.Add(Path.Combine(root, @"Microsoft\Edge\Application\msedge.exe"));
        foreach (string root in new string[] { pf, pf86, lad })
            if (!string.IsNullOrEmpty(root)) candidates.Add(Path.Combine(root, @"Google\Chrome\Application\chrome.exe"));
        return candidates;
    }

    static string FindBrowser()
    {
        foreach (string exe in BrowserCandidates()) if (File.Exists(exe)) return exe;
        return null;
    }

    static Process OpenWindow(string url)
    {
        List<string> candidates = BrowserCandidates();
        string args = "--app=\"" + url + "\" --user-data-dir=\"" + edgeProfile + "\" " +
                      "--no-first-run --no-default-browser-check --disable-sync --disable-extensions " +
                      "--disable-features=Translate,msEdgeSidebarV2,msHubApps,msUndersideButton,EdgeCollections,msImplicitSignin,PasswordManagerOnboarding,AutofillServerCommunication " +
                      "--disable-pinch --window-size=1480,940 --lang=pl";
        foreach (string exe in candidates)
        {
            if (!File.Exists(exe)) continue;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                Process p = Process.Start(psi);
                WriteLog("system", "info", "Otwieranie okna aplikacji (" + Path.GetFileNameWithoutExtension(exe) + ")");
                return p;
            }
            catch (Exception ex) { WriteLog("bledy", "error", "Nie udało się otworzyć okna przez " + exe + ": " + ex.Message); }
        }
        try { Process.Start(url + (MODE == "admin" ? "?mode=admin" : "")); WriteLog("system", "info", "Otwarto w domyślnej przeglądarce (nie znaleziono Microsoft Edge)"); }
        catch (Exception ex) { WriteLog("bledy", "error", "Nie udało się otworzyć przeglądarki: " + ex.Message); }
        return null;
    }

    // ---------- kolor paska tytułu okna (Windows 11) ----------
    delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

    static void SetTitleBar(int bgRgb, int fgRgb, bool dark)
    {
        uint pid = 0;
        try { if (win != null && !win.HasExited) pid = (uint)win.Id; } catch { }
        string prefix = TITLE + " v";
        EnumWindows(delegate (IntPtr h, IntPtr l)
        {
            if (!IsWindowVisible(h)) return true;
            uint p; GetWindowThreadProcessId(h, out p);
            StringBuilder sb = new StringBuilder(256); GetWindowText(h, sb, 256);
            string t = sb.ToString();
            if ((pid != 0 && p == pid && t.Length > 0) || t.StartsWith(prefix))
            {
                int d = dark ? 1 : 0;
                int bg = ((bgRgb & 0xFF) << 16) | (bgRgb & 0xFF00) | ((bgRgb >> 16) & 0xFF);   // COLORREF = 0x00BBGGRR
                int fg = ((fgRgb & 0xFF) << 16) | (fgRgb & 0xFF00) | ((fgRgb >> 16) & 0xFF);
                try
                {
                    DwmSetWindowAttribute(h, 20, ref d, 4);   // tryb ciemny paska
                    DwmSetWindowAttribute(h, 35, ref bg, 4);  // kolor paska
                    DwmSetWindowAttribute(h, 36, ref fg, 4);  // kolor tekstu
                    DwmSetWindowAttribute(h, 34, ref bg, 4);  // kolor ramki
                }
                catch { }
            }
            return true;
        }, IntPtr.Zero);
    }

    // ---------- serwer ----------
    static void Serve()
    {
        while (listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = listener.GetContext(); } catch { return; }
            ThreadPool.QueueUserWorkItem(delegate (object o) { Handle((HttpListenerContext)o); }, ctx);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileTime(Microsoft.Win32.SafeHandles.SafeFileHandle h, out long created, out long accessed, out long written);

    // Wersja pliku: czas zapisu + rozmiar, odczytane z otwartego pliku (omija pamięć podręczną dysku sieciowego)
    static string Rev(string path)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long c, a, w;
                    if (!GetFileTime(fs.SafeFileHandle, out c, out a, out w)) w = File.GetLastWriteTimeUtc(path).ToFileTimeUtc();
                    return w.ToString() + "-" + fs.Length.ToString();
                }
            }
            catch (FileNotFoundException) { return "0"; }
            catch (DirectoryNotFoundException) { return "0"; }
            catch (IOException) { if (i > 40) throw; Thread.Sleep(50); }
        }
    }

    // Blokada pliku – działa także między komputerami (dysk sieciowy)
    static T WithLock<T>(Func<T> f) { return WithLockFile(lockFile, f); }
    static readonly object localLockObj = new object();
    static T LocalLock<T>(Func<T> f) { lock (localLockObj) return f(); }   // blokada tylko w tym programie (pliki jednego komputera)

    static T WithLockFile<T>(string lockPath, Func<T> f)
    {
        lock (lockPath == lockFile ? fileLock : bkSync)
        {
            FileStream lf = null;
            for (int i = 0; i < 120 && lf == null; i++)
            {
                try { lf = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { Thread.Sleep(50); }
                catch (UnauthorizedAccessException) { break; }
            }
            try { return f(); }
            finally { if (lf != null) lf.Dispose(); }
        }
    }

    static string ReadShared(string path)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader r = new StreamReader(fs, Encoding.UTF8)) return r.ReadToEnd();
            }
            catch (IOException) { if (i > 40) throw; Thread.Sleep(50); }
        }
    }

    static void Handle(HttpListenerContext ctx)
    {
        HttpListenerRequest req = ctx.Request;
        HttpListenerResponse res = ctx.Response;
        try
        {
            res.Headers["Cache-Control"] = "no-store";
            string path = req.Url.AbsolutePath, method = req.HttpMethod;
            if (path.StartsWith("/api/")) { lastPing = DateTime.Now; everPinged = true; }

            if (path == "/" || path == "/index.html") { Send(res, 200, "text/html; charset=utf-8", html); return; }
            if (path == "/zbrojenie.html")
            {
                if (htmlZb == null) { Send(res, 404, "text/html; charset=utf-8", Utf8.GetBytes("<!DOCTYPE html><meta charset=utf-8><body style=\"font:16px Segoe UI;padding:40px;background:#0a1020;color:#e8eef8\">Brak strony Zbrojenie JUKI w programie – uruchom ZBUDUJ_EXE.bat (plik zbrojenie.html musi być w tym samym folderze).</body>")); return; }
                Send(res, 200, "text/html; charset=utf-8", htmlZb); return;
            }
            if (path == "/sita.html")
            {
                if (htmlSi == null) { Send(res, 404, "text/html; charset=utf-8", Utf8.GetBytes("<!DOCTYPE html><meta charset=utf-8><body style=\"font:16px Segoe UI;padding:40px;background:#0a1020;color:#e8eef8\">Brak strony Sita w programie – uruchom ZBUDUJ_EXE.bat (plik sita.html musi być w tym samym folderze).</body>")); return; }
                Send(res, 200, "text/html; charset=utf-8", htmlSi); return;
            }
            if (path == "/panasonic.html")
            {
                if (htmlPa == null) { Send(res, 404, "text/html; charset=utf-8", Utf8.GetBytes("<!DOCTYPE html><meta charset=utf-8><body style=\"font:16px Segoe UI;padding:40px;background:#0a1020;color:#e8eef8\">Brak strony Zbrojenie Panasonic w programie – uruchom ZBUDUJ_EXE.bat (plik panasonic.html musi być w tym samym folderze).</body>")); return; }
                Send(res, 200, "text/html; charset=utf-8", htmlPa); return;
            }
            if (path == "/lib/pdf.mjs" || path == "/lib/pdf.worker.mjs")
            {
                byte[] lb = LibRes(path.Substring(5));
                if (lb == null) { SendJson(res, 404, "{\"error\":\"brak biblioteki PDF w programie\"}"); return; }
                res.Headers["Cache-Control"] = "max-age=86400";
                Send(res, 200, "text/javascript; charset=utf-8", lb); return;
            }

            // ustawienia tego komputera (motyw jasny/ciemny, sortowanie…) – plik w folderze programu: ustawienia-komputerow\<KOMPUTER>.json
            // (?k=pana – Zlecenia SMT Panasonic: <KOMPUTER>-panasonic.json); jednorazowo przenosi stary plik z %LOCALAPPDATA%
            if (path == "/api/pcprefs")
            {
                bool kPa = (Q(req, "k") ?? "") == "pana";
                string pf = PcFile(kPa ? "-panasonic.json" : ".json");
                if (!kPa && !File.Exists(pf))
                {
                    try { string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LOCALDIR, "ustawienia-komputera.json"); if (File.Exists(old)) { Directory.CreateDirectory(Path.GetDirectoryName(pf)); File.Copy(old, pf); File.Delete(old); } } catch { }
                }
                if (method == "POST")
                {
                    string txt; using (StreamReader sr = new StreamReader(req.InputStream, Encoding.UTF8)) txt = sr.ReadToEnd();
                    if (txt.Length > 200000 || !txt.TrimStart().StartsWith("{")) { SendJson(res, 400, "{\"error\":\"zły format\"}"); return; }
                    try { Directory.CreateDirectory(Path.GetDirectoryName(pf)); string tmp = pf + ".tmp"; File.WriteAllText(tmp, txt, Utf8); if (File.Exists(pf)) File.Delete(pf); File.Move(tmp, pf); }
                    catch (Exception ex) { SendJson(res, 500, "{\"error\":" + Js(ex.Message) + "}"); return; }
                    SendJson(res, 200, "{\"ok\":true}");
                    return;
                }
                string cur = "{}";
                try { if (File.Exists(pf)) cur = File.ReadAllText(pf, Encoding.UTF8); } catch { }
                if (!cur.TrimStart().StartsWith("{")) cur = "{}";
                SendJson(res, 200, cur);
                return;
            }
            if (path == "/api/ping")
            {
                SendJson(res, 200, "{\"ok\":true,\"version\":\"" + VERSION + "\",\"mode\":\"" + MODE + "\",\"dir\":" + Js(baseDir) +
                    ",\"machine\":" + Js(Environment.MachineName) + ",\"winUser\":" + Js(Environment.UserName) + "}");
                return;
            }
            if (path == "/api/file")
            {
                string name = Q(req, "name") ?? "";
                if (!files.ContainsKey(name)) { SendJson(res, 400, "{\"error\":\"nieznany plik\"}"); return; }
                string fp = files[name];
                // stan Zbrojenia JUKI tego komputera – zapisuje go tylko ten komputer, więc bez wspólnej blokady (nie czeka na zapisy Zleceń)
                bool ownFile = name == "zbrojenie-stan" || name == "panasonic-stan";
                if (method == "GET")
                {
                    string txt = null, rev = null;
                    Exception last = null;
                    // kilka prób – dysk sieciowy bywa chwilowo zajęty przez inny komputer
                    for (int i = 0; i < 8; i++)
                    {
                        try
                        {
                            Func<bool> rd = delegate { txt = ReadShared(fp); rev = Rev(fp); return true; };
                            if (ownFile) LocalLock<bool>(rd); else WithLock<bool>(rd);
                            last = null; break;
                        }
                        catch (Exception ex) { last = ex; Thread.Sleep(250 + i * 150); }
                    }
                    if (last != null)
                    {
                        string msg = "Odczyt pliku " + Path.GetFileName(fp) + ": " + last.GetType().Name + " – " + last.Message;
                        try { WriteLog("bledy", "error", msg); } catch { }
                        SendJson(res, 500, "{\"error\":" + Js(msg) + "}");
                        return;
                    }
                    if (txt == null || txt.Trim().Length == 0) txt = "null";
                    res.Headers["X-Rev"] = rev;
                    SendJson(res, 200, txt);
                    return;
                }
                string body = ReadBody(req), want = req.Headers["X-Rev"];
                bool allowEmpty = req.Headers["X-Allow-Empty"] == "1";
                Func<string> wr = delegate
                {
                    string cur = Rev(fp);
                    if (want != null && want != cur) return null;
                    // ochrona: nie nadpisuj listy zleceń pustą listą (np. po błędzie odczytu na innym komputerze)
                    if (name == "dane" && !allowEmpty && CountOrders(body) == 0)
                    {
                        string old = ReadShared(fp);
                        if (old != null && CountOrders(old) > 0) return "SAFETY";
                    }
                    SafeWrite(fp, body, name == "dane");
                    return Rev(fp);
                };
                string result = ownFile ? LocalLock<string>(wr) : WithLock<string>(wr);
                if (result == null) SendJson(res, 409, "{\"conflict\":true}");
                else if (result == "SAFETY")
                {
                    WriteLog("bledy", "error", "Zablokowano zapis pustej listy zleceń (ochrona danych) – komputer " + Environment.MachineName);
                    SendJson(res, 409, "{\"safety\":true}");
                }
                else SendJson(res, 200, "{\"ok\":true,\"rev\":" + Js(result) + "}");
                return;
            }
            if (path == "/api/revs")
            {
                StringBuilder sb = new StringBuilder("{");
                foreach (KeyValuePair<string, string> kv in files) sb.Append(Js(kv.Key)).Append(':').Append(Js(Rev(kv.Value))).Append(',');
                sb.Append("\"logi\":").Append(Js(Rev(logFile))).Append(",\"_act\":").Append(activations).Append(",\"_win\":").Append(Js(winMode)).Append(",\"_why\":").Append(Js(winWhy)).Append('}');
                SendJson(res, 200, sb.ToString());
                return;
            }
            if (path == "/api/logs" && method == "GET")
            {
                StringBuilder sb = new StringBuilder("[");
                string rev = null, all = null;
                WithLock<bool>(delegate { all = ReadShared(logFile); rev = Rev(logFile); return true; });
                if (all != null)
                {
                    bool first = true;
                    foreach (string line in all.Split('\n'))
                    {
                        string l = line.Trim();
                        if (l.Length < 2 || l[0] != '{' || l[l.Length - 1] != '}') continue;
                        if (!first) sb.Append(',');
                        sb.Append(l); first = false;
                    }
                }
                sb.Append(']');
                res.Headers["X-Rev"] = rev;
                SendJson(res, 200, sb.ToString());
                return;
            }
            if (path == "/api/log" && method == "POST")
            {
                string body = ReadBody(req).Replace("\r", " ").Replace("\n", " ").Trim();
                if (body.StartsWith("{") && body.EndsWith("}")) AppendLogLine(body);
                SendJson(res, 200, "{\"ok\":true}");
                return;
            }
            if (path == "/api/logs/clear" && method == "POST")
            {
                WithLock<bool>(delegate { File.WriteAllText(logFile, "", Utf8); return true; });
                SendJson(res, 200, "{\"ok\":true}");
                return;
            }
            if (path == "/api/theme")
            {
                int bg = 0x0a1020, fg = 0xe8eef8;
                try { bg = Convert.ToInt32(Q(req, "bg") ?? "0a1020", 16); fg = Convert.ToInt32(Q(req, "fg") ?? "e8eef8", 16); } catch { }
                bool dark = Q(req, "dark") == "1";
                SetTitleBar(bg, fg, dark);
                // okno mogło się jeszcze nie pojawić – ponów po chwili
                ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(1500); SetTitleBar(bg, fg, dark); });
                SendJson(res, 200, "{\"ok\":true}");
                return;
            }
            // skrzynka linii PANASONIC (?line=pana) – osobny folder skrzynka-panasonic
            bool lineP = Q(req, "line") == "pana";
            string inDir = lineP ? inboxDirPa : inboxDir;
            if (path == "/api/inbox" && method == "GET")
            {

                StringBuilder sb = new StringBuilder("[");
                if (Directory.Exists(inDir))
                {
                    string[] fl = Directory.GetFiles(inDir, "*.txt");
                    Array.Sort(fl, StringComparer.Ordinal);
                    int n = 0;
                    foreach (string f in fl)
                    {
                        if (n >= 100) break;
                        string t = null;
                        try { t = ReadShared(f); } catch { continue; }
                        if (t == null) continue;
                        if (n > 0) sb.Append(',');
                        sb.Append("{\"name\":").Append(Js(Path.GetFileName(f))).Append(",\"text\":").Append(Js(t)).Append('}');
                        n++;
                    }
                }
                SendJson(res, 200, sb.Append(']').ToString());
                return;
            }
            if (path == "/api/inbox/done" && method == "POST")
            {

                foreach (string raw in ReadBody(req).Split('\n'))
                {
                    string nm = raw.Trim();
                    if (nm.Length == 0 || nm.IndexOfAny(new char[] { '\\', '/', ':' }) >= 0 || nm.Contains("..")) continue;
                    try { File.Delete(Path.Combine(inDir, nm)); } catch { }
                }
                SendJson(res, 200, "{\"ok\":true}");
                return;
            }
            if (path == "/api/inbox/send" && method == "POST")
            {
                string zrodlo = lineP ? "Zbrojenie Panasonic" : "Zbrojenie JUKI";
                // Zbrojenie JUKI → Zlecenia SMT: ten sam format co makro Excela (ZLECENIE=PSMD<TAB>data, numer, ilość szt)
                string body = ReadBody(req).Replace("\r\n", "\n").Replace("\n", "\r\n").Trim();
                if (body.Length == 0 || (body.IndexOf("ZLECENIE=", StringComparison.OrdinalIgnoreCase) < 0 && body.IndexOf("PRZYGOTOWANY=", StringComparison.OrdinalIgnoreCase) < 0)) { SendJson(res, 400, "{\"error\":\"Brak zleceń do wysłania\"}"); return; }
                Directory.CreateDirectory(inDir);
                string pcn = Environment.MachineName;
                foreach (char ch in Path.GetInvalidFileNameChars()) pcn = pcn.Replace(ch, '_');
                string nm = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + pcn + "_ZBR_" + new Random().Next(0, 999999).ToString("000000");
                string tmp = Path.Combine(inDir, nm + ".tmp"), fin = Path.Combine(inDir, nm + ".txt");
                string content = "UZYTKOWNIK=" + Environment.UserName + "\r\nKOMPUTER=" + Environment.MachineName + "\r\nZRODLO=" + zrodlo + "\r\n" + body + "\r\n";
                File.WriteAllText(tmp, content, new UTF8Encoding(true));
                if (File.Exists(fin)) File.Delete(fin);
                File.Move(tmp, fin);
                WriteLog("import", "ok", "✓ " + zrodlo + ": wysłano zlecenia do skrzynki (" + Environment.MachineName + ") – plik " + nm + ".txt");
                SendJson(res, 200, "{\"ok\":true,\"file\":" + Js(fin) + "}");
                return;
            }
            if (path == "/api/printers")
            {
                // drukarki zainstalowane w Windows (do okna DRUKUJ w Zbrojeniu JUKI)
                StringBuilder sb = new StringBuilder("{\"default\":");
                string def = "";
                try { def = new System.Drawing.Printing.PrinterSettings().PrinterName ?? ""; } catch { }
                sb.Append(Js(def)).Append(",\"list\":[");
                bool firstP = true;
                try
                {
                    foreach (string pn in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
                    {
                        if (!firstP) sb.Append(',');
                        sb.Append(Js(pn)); firstP = false;
                    }
                }
                catch { }
                SendJson(res, 200, sb.Append("]}").ToString());
                return;
            }
            if (path == "/api/printdriver")
            {
                // sterownik drukarki z Windows: nazwa sterownika, wersja, port + obszar wydruku A4 (poziomo i pionowo) – program zapisuje to jako „wgrany sterownik”
                string pn = (Q(req, "name") ?? "").Trim();
                try
                {
                    System.Drawing.Printing.PrinterSettings pset = new System.Drawing.Printing.PrinterSettings();
                    if (pn.Length > 0) pset.PrinterName = pn;
                    if (!pset.IsValid) { SendJson(res, 200, "{\"ok\":false,\"error\":\"Drukarka niedostępna\"}"); return; }
                    string realName = pset.PrinterName, drv = "", port = "", ver = "", date = "", inf = "", mfr = "";
                    try
                    {
                        using (ManagementObjectSearcher q = new ManagementObjectSearcher("SELECT DriverName, PortName FROM Win32_Printer WHERE Name='" + realName.Replace("\\", "\\\\").Replace("'", "\\'") + "'"))
                            foreach (ManagementObject o in q.Get()) { drv = Convert.ToString(o["DriverName"]) ?? ""; port = Convert.ToString(o["PortName"]) ?? ""; }
                    }
                    catch { }
                    if (drv.Length == 0)
                    {
                        try { using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Print\Printers\" + realName)) if (k != null) { drv = Convert.ToString(k.GetValue("Printer Driver")) ?? ""; port = Convert.ToString(k.GetValue("Port")) ?? ""; } } catch { }
                    }
                    if (drv.Length > 0)
                    {
                        foreach (string env in new string[] { "Windows x64", "Windows NT x86", "Windows ARM64" })
                        {
                            try
                            {
                                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Print\Environments\" + env + @"\Drivers\Version-3\" + drv))
                                {
                                    if (k == null) continue;
                                    ver = Convert.ToString(k.GetValue("DriverVersion")) ?? "";
                                    date = Convert.ToString(k.GetValue("DriverDate")) ?? "";
                                    inf = Path.GetFileName(Convert.ToString(k.GetValue("InfPath")) ?? "");
                                    mfr = Convert.ToString(k.GetValue("Manufacturer")) ?? "";
                                    break;
                                }
                            }
                            catch { }
                        }
                    }
                    StringBuilder sb = new StringBuilder("{\"ok\":true,\"name\":" + Js(realName) + ",\"driver\":" + Js(drv) + ",\"port\":" + Js(port) + ",\"version\":" + Js(ver) + ",\"date\":" + Js(date) + ",\"inf\":" + Js(inf) + ",\"mfr\":" + Js(mfr));
                    sb.Append(",\"L\":").Append(AreaJson(realName, true)).Append(",\"P\":").Append(AreaJson(realName, false)).Append('}');
                    SendJson(res, 200, sb.ToString());
                }
                catch (Exception ex) { SendJson(res, 200, "{\"ok\":false,\"error\":" + Js(ex.Message) + "}"); }
                return;
            }
            if (path == "/api/driverpage")
            {
                // strona producenta z najnowszym sterownikiem (Brother: wyszukiwarka pobierania na support.brother.com), inna drukarka: wyszukiwanie w internecie
                string model = (Q(req, "model") ?? "").Trim();
                model = Regex.Replace(model, @"[^\w\- .]", "");
                string url;
                if (Regex.IsMatch(model, @"^(MFC|DCP|HL|ADS|PJ|QL|PT)-", RegexOptions.IgnoreCase) || model.ToLowerInvariant().Contains("brother"))
                    url = "https://support.brother.com/g/b/productsearch.aspx?c=pl&lang=pl&content=dl&q=" + Uri.EscapeDataString(Regex.Replace(model, @"(?i)brother\s*", "").Trim());
                else url = "https://www.bing.com/search?q=" + Uri.EscapeDataString(model + " sterownik drukarki Windows pobierz");
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
                SendJson(res, 200, "{\"ok\":true,\"url\":" + Js(url) + "}");
                return;
            }
            if (path == "/api/openprinters")
            {
                try { Process.Start(new ProcessStartInfo("ms-settings:printers") { UseShellExecute = true }); }
                catch { try { Process.Start("control.exe", "printers"); } catch { } }
                SendJson(res, 200, "{\"ok\":true}");
                return;
            }
            if (path == "/api/installdriver")
            {
                // wgranie nowego sterownika: wybór pobranego instalatora (.exe/.msi) albo pliku .inf – Windows zapyta o uprawnienia administratora
                string picked = null, err = "";
                Rectangle area = DialogArea(GetForegroundWindow());
                Thread t = new Thread(delegate ()
                {
                    using (Form owner = DialogOwner(area))
                    using (System.Windows.Forms.Timer ct = CenterDialogSoon(area))
                    using (OpenFileDialog d = new OpenFileDialog())
                    {
                        d.Title = "Wybierz pobrany sterownik drukarki (instalator .exe / .msi albo plik .inf)";
                        d.Filter = "Sterownik drukarki (*.exe;*.msi;*.inf)|*.exe;*.msi;*.inf|Wszystkie pliki (*.*)|*.*";
                        try { d.InitialDirectory = DownloadsDir(); } catch { }
                        if (d.ShowDialog(owner) == DialogResult.OK) picked = d.FileName;
                    }
                });
                t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
                if (picked == null) { SendJson(res, 200, "{\"ok\":false,\"cancel\":true}"); return; }
                try
                {
                    string ext = Path.GetExtension(picked).ToLowerInvariant();
                    ProcessStartInfo psi;
                    if (ext == ".inf")
                    {
                        psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), "/add-driver \"" + picked + "\" /install");
                        psi.Verb = "runas"; psi.UseShellExecute = true;
                    }
                    else if (ext == ".msi") { psi = new ProcessStartInfo("msiexec.exe", "/i \"" + picked + "\""); psi.UseShellExecute = true; }
                    else { psi = new ProcessStartInfo(picked); psi.UseShellExecute = true; psi.WorkingDirectory = Path.GetDirectoryName(picked); }
                    AllowSetForegroundWindow(-1);
                    Process.Start(psi);
                    WriteLog("system", "info", "Uruchomiono instalację sterownika drukarki: " + picked);
                }
                catch (Exception ex) { err = ex.Message; }
                SendJson(res, 200, err.Length > 0 ? "{\"ok\":false,\"error\":" + Js(err) + ",\"file\":" + Js(picked) + "}" : "{\"ok\":true,\"file\":" + Js(picked) + "}");
                return;
            }
            if (path == "/api/printarea")
            {
                // obszar, który drukarka potrafi zadrukować na A4 (marginesy sprzętowe w mm, kartka pionowo) – Zbrojenie JUKI dopasowuje do niego listę
                string pn = (Q(req, "name") ?? "").Trim();
                try
                {
                    System.Drawing.Printing.PrinterSettings pset = new System.Drawing.Printing.PrinterSettings();
                    if (pn.Length > 0) pset.PrinterName = pn;
                    if (!pset.IsValid) { SendJson(res, 200, "{\"ok\":false}"); return; }
                    System.Drawing.Printing.PageSettings pg = pset.DefaultPageSettings;
                    try { foreach (System.Drawing.Printing.PaperSize sz in pset.PaperSizes) if (sz.Kind == System.Drawing.Printing.PaperKind.A4) { pg.PaperSize = sz; break; } } catch { }
                    bool land = Q(req, "landscape") == "1";
                    try { pg.Landscape = land; } catch { }
                    RectangleF pa = pg.PrintableArea;   // z uwzględnieniem orientacji (jak w ustawieniach drukarki w Windows)
                    double W = pg.PaperSize.Width * 0.254, H = pg.PaperSize.Height * 0.254;
                    if (land) { double t = W; W = H; H = t; }
                    double hx = pg.HardMarginX * 0.254, hy = pg.HardMarginY * 0.254;
                    double x = pa.X * 0.254, y = pa.Y * 0.254, w = pa.Width * 0.254, h = pa.Height * 0.254;
                    System.Globalization.CultureInfo ic = System.Globalization.CultureInfo.InvariantCulture;
                    SendJson(res, 200, "{\"ok\":true,\"name\":" + Js(pset.PrinterName) + ",\"W\":" + W.ToString("0.##", ic) + ",\"H\":" + H.ToString("0.##", ic) +
                        ",\"x\":" + x.ToString("0.##", ic) + ",\"y\":" + y.ToString("0.##", ic) + ",\"w\":" + w.ToString("0.##", ic) + ",\"h\":" + h.ToString("0.##", ic) +
                        ",\"hx\":" + hx.ToString("0.##", ic) + ",\"hy\":" + hy.ToString("0.##", ic) + ",\"landscape\":" + (land ? "true" : "false") + "}");
                }
                catch (Exception ex) { SendJson(res, 200, "{\"ok\":false,\"error\":" + Js(ex.Message) + "}"); }
                return;
            }
            if (path == "/api/inbox/count")
            {
                int cnt = 0;
                try { if (Directory.Exists(inDir)) cnt = Directory.GetFiles(inDir, "*.txt").Length; } catch { }
                SendJson(res, 200, "{\"count\":" + cnt + ",\"dir\":" + Js(inDir) + "}");
                return;
            }
            if (path == "/api/launch" && method == "POST")
            {
                // uruchamia drugi program z tego samego folderu (Zlecenia SMT ⇄ Zbrojenie JUKI)
                string app = Q(req, "app") ?? "";
                string exe = app == "zlecenia" ? "ZleceniaSMT.exe" : app == "zbrojenie" ? "ZbrojenieSMT.exe" : "";
                string fp = exe.Length > 0 ? Path.Combine(baseDir, exe) : "";
                if (fp.Length == 0 || !File.Exists(fp)) { SendJson(res, 404, "{\"error\":" + Js("Nie znaleziono pliku " + (exe.Length > 0 ? exe : "programu") + " w folderze " + baseDir) + "}"); return; }
                try { AllowSetForegroundWindow(-1); ProcessStartInfo psi = new ProcessStartInfo(fp); psi.WorkingDirectory = baseDir; psi.UseShellExecute = true; Process.Start(psi); }
                catch (Exception ex) { SendJson(res, 500, "{\"error\":" + Js(ex.Message) + "}"); return; }
                SendJson(res, 200, "{\"ok\":true}");
                return;
            }
            if (path == "/api/backup/list")
            {
                string dir = BackupDir(lineP), ordName = lineP ? "zlecenia-panasonic-dane.json" : "zlecenia-dane.json";
                StringBuilder sb = new StringBuilder("{\"dir\":" + Js(dir) + ",\"keep\":" + BK_KEEP + ",\"inbox\":" + Js(inDir) + ",\"items\":[");
                if (Directory.Exists(dir))
                {
                    string[] fl = Directory.GetFiles(dir, BK_PREFIX + "*.zip");
                    Array.Sort(fl, StringComparer.Ordinal); Array.Reverse(fl);
                    for (int i = 0; i < fl.Length; i++)
                    {
                        FileInfo fi = new FileInfo(fl[i]);
                        if (i > 0) sb.Append(',');
                        int ord = -1;
                        try
                        {
                            using (ZipArchive za = new ZipArchive(File.OpenRead(fl[i]), ZipArchiveMode.Read))
                                foreach (ZipArchiveEntry e in za.Entries)
                                    if (e.Name.ToLowerInvariant() == ordName)
                                        using (StreamReader r = new StreamReader(e.Open(), Encoding.UTF8)) ord = CountOrders(r.ReadToEnd());
                        }
                        catch { }
                        sb.Append("{\"name\":").Append(Js(fi.Name)).Append(",\"size\":").Append(fi.Length).Append(",\"orders\":").Append(ord).Append(",\"time\":").Append(Js(fi.LastWriteTime.ToString("yyyy-MM-ddTHH:mm:ss"))).Append('}');
                    }
                }
                SendJson(res, 200, sb.Append("]}").ToString());
                return;
            }
            // kopie kategorii (osobne pliki .json): lista i zawartość jednego pliku – przywracanie robi strona (tylko ta część danych)
            if (path == "/api/backup/cats")
            {
                string root = Path.Combine(BackupDir(), lineP ? "PANASONIC" : "JUKI");
                string[] cats = lineP ? new string[] { "Zlecenia", "Uwagi_Product", "Statystyki" } : new string[] { "Zlecenia", "Powiazania", "Uwagi", "Statystyki" };
                StringBuilder sb = new StringBuilder("{\"root\":" + Js(root) + ",\"cats\":[");
                for (int c = 0; c < cats.Length; c++)
                {
                    if (c > 0) sb.Append(',');
                    sb.Append("{\"cat\":").Append(Js(cats[c])).Append(",\"files\":[");
                    string d = Path.Combine(root, cats[c]);
                    if (Directory.Exists(d))
                    {
                        string[] fl = Directory.GetFiles(d, "*.json"); Array.Sort(fl, StringComparer.Ordinal); Array.Reverse(fl);
                        for (int i = 0; i < fl.Length; i++)
                        {
                            FileInfo fi = new FileInfo(fl[i]);
                            if (i > 0) sb.Append(',');
                            sb.Append("{\"name\":").Append(Js(fi.Name)).Append(",\"size\":").Append(fi.Length).Append(",\"time\":").Append(Js(fi.LastWriteTime.ToString("yyyy-MM-ddTHH:mm:ss"))).Append('}');
                        }
                    }
                    sb.Append("]}");
                }
                SendJson(res, 200, sb.Append("]}").ToString());
                return;
            }
            if (path == "/api/backup/catfile")
            {
                string cat = Q(req, "cat") ?? "", nm = Q(req, "name") ?? "";
                if (cat.Length == 0 || nm.Length == 0 || cat.IndexOfAny(new char[] { '\\', '/', '.', ':' }) >= 0 || nm.IndexOfAny(new char[] { '\\', '/', ':' }) >= 0 || nm.Contains("..") || !nm.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                { SendJson(res, 400, "{\"error\":\"zła nazwa pliku\"}"); return; }
                string fp = Path.Combine(BackupDir(), lineP ? "PANASONIC" : "JUKI", cat, nm);
                if (!File.Exists(fp)) { SendJson(res, 404, "{\"error\":\"nie ma takiej kopii\"}"); return; }
                Send(res, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(File.ReadAllText(fp, Encoding.UTF8)));
                return;
            }
            // ---- Sita: eksport pliku Excela (zawsze jeden plik sita_(data).xlsx w folderze z ustawień) i kopie kopie\SITA ----
            if (path == "/api/sita/export" && method == "POST")
            {
                string dir = (Q(req, "dir") ?? "").Trim(), nm = (Q(req, "name") ?? "").Trim();
                if (!Regex.IsMatch(nm, @"^sita_[\w.\-]+\.xlsx$", RegexOptions.IgnoreCase)) { SendJson(res, 400, "{\"error\":\"zła nazwa pliku\"}"); return; }
                if (dir.Length == 0 || !Directory.Exists(dir)) { SendJson(res, 400, "{\"error\":" + Js("folder eksportu nie istnieje albo jest niedostępny: " + dir) + "}"); return; }
                byte[] data;
                using (MemoryStream ms = new MemoryStream()) { req.InputStream.CopyTo(ms); data = ms.ToArray(); }
                if (data.Length < 100) { SendJson(res, 400, "{\"error\":\"pusty plik\"}"); return; }
                string fp = Path.Combine(dir, nm), tmp = Path.Combine(dir, "~sita_zapis.tmp");
                try
                {
                    File.WriteAllBytes(tmp, data);
                    if (File.Exists(fp)) File.Delete(fp);
                    File.Move(tmp, fp);
                }
                catch (Exception ex) { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } SendJson(res, 423, "{\"error\":" + Js("plik jest używany (otwarty w Excelu?) – " + ex.Message) + "}"); return; }
                // zawsze jeden plik: starsze sita_….xlsx w tym folderze usuwane
                int del = 0;
                try { foreach (string f in Directory.GetFiles(dir, "sita_*.xlsx")) if (!string.Equals(Path.GetFileName(f), nm, StringComparison.OrdinalIgnoreCase)) { try { File.Delete(f); del++; } catch { } } } catch { }
                SendJson(res, 200, "{\"ok\":true,\"path\":" + Js(fp) + ",\"removed\":" + del + "}");
                return;
            }
            // ---- przeglądanie folderów i plików w oknie w stylu programu (Sita: import, eksport) ----
            if (path == "/api/fs/list")
            {
                string p = (Q(req, "path") ?? "").Trim();
                string[] exts = (Q(req, "ext") ?? "").ToLowerInvariant().Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                StringBuilder sb = new StringBuilder("{");
                // miejsca: Pulpit, Dokumenty, Pobrane, folder programu, kopie, dyski
                sb.Append("\"places\":[");
                List<string[]> pl = new List<string[]>();
                try { pl.Add(new string[] { "Pulpit", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "desk" }); } catch { }
                try { pl.Add(new string[] { "Dokumenty", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "doc" }); } catch { }
                try { pl.Add(new string[] { "Pobrane", DownloadsDir(), "dl" }); } catch { }
                pl.Add(new string[] { "Folder programu", baseDir.TrimEnd('\\'), "app" });
                try { pl.Add(new string[] { "Kopie zapasowe", BackupDir(), "bk" }); } catch { }
                bool first = true;
                foreach (string[] x in pl) { if (string.IsNullOrEmpty(x[1])) continue; if (!first) sb.Append(','); first = false; sb.Append("{\"name\":").Append(Js(x[0])).Append(",\"path\":").Append(Js(x[1])).Append(",\"ico\":").Append(Js(x[2])).Append('}'); }
                sb.Append("],\"drives\":[");
                first = true;
                try
                {
                    foreach (DriveInfo di in DriveInfo.GetDrives())
                    {
                        string lab = ""; bool ready = false;
                        try { ready = di.IsReady; if (ready) lab = di.VolumeLabel; } catch { }
                        if (!first) sb.Append(','); first = false;
                        sb.Append("{\"name\":").Append(Js(di.Name.TrimEnd('\\'))).Append(",\"label\":").Append(Js(lab)).Append(",\"type\":").Append(Js(di.DriveType.ToString())).Append(",\"ready\":").Append(ready ? "true" : "false").Append(",\"path\":").Append(Js(di.Name)).Append('}');
                    }
                }
                catch { }
                sb.Append("]");
                if (p.Length > 0)
                {
                    try
                    {
                        DirectoryInfo d = new DirectoryInfo(p);
                        if (!d.Exists) { SendJson(res, 200, sb.Append(",\"path\":").Append(Js(p)).Append(",\"error\":\"Folder nie istnieje albo jest niedostępny\"}").ToString()); return; }
                        sb.Append(",\"path\":").Append(Js(d.FullName)).Append(",\"parent\":").Append(Js(d.Parent != null ? d.Parent.FullName : "")).Append(",\"dirs\":[");
                        first = true;
                        DirectoryInfo[] ds = d.GetDirectories(); Array.Sort(ds, delegate (DirectoryInfo x, DirectoryInfo y) { return string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase); });
                        foreach (DirectoryInfo x in ds)
                        {
                            try { if ((x.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue; } catch { }
                            if (!first) sb.Append(','); first = false;
                            sb.Append("{\"name\":").Append(Js(x.Name)).Append(",\"time\":").Append(Js(x.LastWriteTime.ToString("yyyy-MM-ddTHH:mm:ss"))).Append('}');
                        }
                        sb.Append("],\"files\":[");
                        first = true;
                        FileInfo[] fs = d.GetFiles(); Array.Sort(fs, delegate (FileInfo x, FileInfo y) { return string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase); });
                        foreach (FileInfo x in fs)
                        {
                            try { if ((x.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue; } catch { }
                            string e = x.Extension.TrimStart('.').ToLowerInvariant();
                            if (exts.Length > 0 && Array.IndexOf(exts, e) < 0) continue;
                            if (!first) sb.Append(','); first = false;
                            sb.Append("{\"name\":").Append(Js(x.Name)).Append(",\"size\":").Append(x.Length).Append(",\"time\":").Append(Js(x.LastWriteTime.ToString("yyyy-MM-ddTHH:mm:ss"))).Append('}');
                        }
                        sb.Append("]");
                    }
                    catch (Exception ex) { sb.Append(",\"path\":").Append(Js(p)).Append(",\"error\":").Append(Js(ex.Message)); }
                }
                SendJson(res, 200, sb.Append('}').ToString());
                return;
            }
            if (path == "/api/fs/read")
            {
                string fp = (Q(req, "path") ?? "").Trim();
                // v1.15.5: okno plików programu używane wszędzie (CSV, Excel, kopie .zip, makra, zdjęcia, załączniki notatek…)
                try
                {
                    FileInfo fi = new FileInfo(fp);
                    if (!fi.Exists) { SendJson(res, 404, "{\"error\":\"plik nie istnieje\"}"); return; }
                    if (fi.Length > 60L * 1024 * 1024) { SendJson(res, 400, "{\"error\":\"plik jest za duży\"}"); return; }
                    byte[] b;
                    using (FileStream st = new FileStream(fp, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { b = new byte[st.Length]; int o = 0, n; while (o < b.Length && (n = st.Read(b, o, b.Length - o)) > 0) o += n; }
                    Send(res, 200, "application/octet-stream", b);
                }
                catch (Exception ex) { SendJson(res, 500, "{\"error\":" + Js(ex.Message) + "}"); }
                return;
            }
            if (path == "/api/fs/write" && method == "POST")
            {
                // zapis pliku do folderu wybranego w oknie programu (eksporty: CSV, kopie .zip, moduły .bas…); istniejący plik → „nazwa (2).ext”
                string dir = (Q(req, "dir") ?? "").Trim();
                string nm = Path.GetFileName((Q(req, "name") ?? "").Trim());
                foreach (char ch in Path.GetInvalidFileNameChars()) nm = nm.Replace(ch, '_');
                if (nm.Length == 0 || nm.StartsWith(".")) { SendJson(res, 400, "{\"error\":\"niedozwolona nazwa pliku\"}"); return; }
                if (dir.Length == 0 || !Directory.Exists(dir)) { SendJson(res, 400, "{\"error\":" + Js("folder nie istnieje albo jest niedostępny: " + dir) + "}"); return; }
                byte[] data;
                using (MemoryStream ms = new MemoryStream()) { req.InputStream.CopyTo(ms); data = ms.ToArray(); }
                if (Q(req, "enc") == "ansi") data = Encoding.GetEncoding(1250).GetBytes(Utf8.GetString(data));
                string fp = Path.Combine(dir, nm), stem = Path.GetFileNameWithoutExtension(nm), ext = Path.GetExtension(nm);
                if (Q(req, "over") != "1") for (int i = 2; File.Exists(fp) && i < 1000; i++) fp = Path.Combine(dir, stem + " (" + i + ")" + ext);
                try { File.WriteAllBytes(fp, data); }
                catch (Exception ex) { SendJson(res, 423, "{\"error\":" + Js("nie udało się zapisać (plik otwarty w innym programie?) – " + ex.Message) + "}"); return; }
                SendJson(res, 200, "{\"ok\":true,\"path\":" + Js(fp) + "}");
                return;
            }
            if (path == "/api/fs/mkdir" && method == "POST")
            {
                string p = (Q(req, "path") ?? "").Trim(), nm = (Q(req, "name") ?? "").Trim();
                if (nm.Length == 0 || nm.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || nm == "." || nm == "..") { SendJson(res, 400, "{\"error\":\"niedozwolona nazwa folderu\"}"); return; }
                try { string np = Path.Combine(p, nm); Directory.CreateDirectory(np); SendJson(res, 200, "{\"ok\":true,\"path\":" + Js(np) + "}"); }
                catch (Exception ex) { SendJson(res, 500, "{\"error\":" + Js(ex.Message) + "}"); }
                return;
            }
            if (path == "/api/sita/backup" && method == "POST")
            {
                string type = Q(req, "type") ?? "reczna";
                if (!Regex.IsMatch(type, @"^[a-z\-]{1,30}$")) type = "reczna";
                string si = null;
                WithLock<bool>(delegate { try { si = ReadShared(files["sita"]); } catch { } return true; });
                try { CatBackup(BackupDir(), "SITA", "sita", si, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + "_" + type); }
                catch (Exception ex) { SendJson(res, 500, "{\"error\":" + Js(ex.Message) + "}"); return; }
                SendJson(res, 200, "{\"ok\":true}");
                return;
            }
            if (path == "/api/sita/backups")
            {
                string d = Path.Combine(BackupDir(), "SITA");
                StringBuilder sb = new StringBuilder("{\"dir\":" + Js(d) + ",\"files\":[");
                if (Directory.Exists(d))
                {
                    string[] fl = Directory.GetFiles(d, "sita_*.json"); Array.Sort(fl, StringComparer.Ordinal); Array.Reverse(fl);
                    for (int i = 0; i < fl.Length; i++) { FileInfo fi = new FileInfo(fl[i]); if (i > 0) sb.Append(','); sb.Append("{\"name\":").Append(Js(fi.Name)).Append(",\"size\":").Append(fi.Length).Append('}'); }
                }
                SendJson(res, 200, sb.Append("]}").ToString());
                return;
            }
            if (path == "/api/sita/backupfile")
            {
                string nm = Path.GetFileName(Q(req, "name") ?? "");
                if (!Regex.IsMatch(nm, @"^sita_[\w.\-]+\.json$")) { SendJson(res, 400, "{\"error\":\"zła nazwa pliku\"}"); return; }
                string fp = Path.Combine(BackupDir(), "SITA", nm);
                if (!File.Exists(fp)) { SendJson(res, 404, "{\"error\":\"nie ma takiej kopii\"}"); return; }
                Send(res, 200, "application/json; charset=utf-8", File.ReadAllBytes(fp));
                return;
            }
            if (path == "/api/backup/run" && method == "POST")
            {
                string nm = WithLockFile<string>(bkLockFile, delegate { return CreateBackup("reczna", lineP); });
                WriteLog("kopie", "ok", "✓ Kopia ręczna " + (lineP ? "PANASONIC" : "JUKI") + " – komputer: " + Environment.MachineName + " · plik: " + Path.Combine(BackupDir(lineP), nm));
                SendJson(res, 200, "{\"ok\":true,\"name\":" + Js(nm) + ",\"pc\":" + Js(Environment.MachineName) + ",\"path\":" + Js(Path.Combine(BackupDir(lineP), nm)) + "}");
                return;
            }
            if (path == "/api/backup/download")
            {
                string nm = Q(req, "name") ?? "";
                res.ContentType = "application/zip";
                if (nm.Length == 0)
                {
                    string tmp = Path.Combine(Path.GetTempPath(), "ZleceniaSMT-eksport-" + Guid.NewGuid().ToString("N") + ".zip");
                    try { using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write)) BuildZip(fs, lineP); SendFile(req, res, tmp); }
                    finally { try { File.Delete(tmp); } catch { } }
                }
                else
                {
                    if (!SafeBackupName(nm)) { SendJson(res, 400, "{\"error\":\"zła nazwa\"}"); return; }
                    SendFile(req, res, Path.Combine(BackupDir(lineP), nm));
                }
                return;
            }
            if (path == "/api/backup/delete" && method == "POST")
            {
                // usunięcie wybranej kopii zapasowej
                string nm = Path.GetFileName(Q(req, "name") ?? "");
                if (!Regex.IsMatch(nm, "^ZleceniaSMT_kopia_[A-Za-z0-9_\\-]+\\.zip$")) { SendJson(res, 400, "{\"error\":\"Niedozwolona nazwa kopii\"}"); return; }
                string fp = Path.Combine(BackupDir(lineP), nm);
                if (!File.Exists(fp)) { SendJson(res, 404, "{\"error\":\"Nie ma takiej kopii\"}"); return; }
                File.Delete(fp);
                WriteLog("kopie", "info", "Usunięto kopię zapasową: " + fp);
                SendJson(res, 200, "{\"ok\":true}");
                return;
            }
            if ((path == "/api/backup/restore" || path == "/api/backup/upload") && method == "POST")
            {
                int restored;
                if (path == "/api/backup/restore")
                {
                    string nm = Q(req, "name") ?? "";
                    if (!SafeBackupName(nm)) { SendJson(res, 400, "{\"error\":\"zła nazwa\"}"); return; }
                    using (FileStream fs = new FileStream(Path.Combine(BackupDir(lineP), nm), FileMode.Open, FileAccess.Read, FileShare.Read)) restored = Restore(fs, lineP);
                }
                else
                {
                    string tmp = Path.Combine(Path.GetTempPath(), "ZleceniaSMT-import-" + Guid.NewGuid().ToString("N") + ".zip");
                    try
                    {
                        SaveStream(req.InputStream, tmp, long.MaxValue);
                        using (FileStream fs = new FileStream(tmp, FileMode.Open, FileAccess.Read)) restored = Restore(fs, lineP);
                    }
                    finally { try { File.Delete(tmp); } catch { } }
                }
                SendJson(res, 200, "{\"ok\":true,\"files\":" + restored + "}");
                return;
            }
            if (path == "/api/pickfile")
            {
                // okno „Otwórz plik” startujące w podanym folderze (Zbrojenie JUKI: folder JOB / folder stanów z Ustawień)
                string picked = null, dir = Q(req, "dir"), title = Q(req, "title");
                Rectangle area = DialogArea(GetForegroundWindow());
                Thread t = new Thread(delegate ()
                {
                    using (Form owner = DialogOwner(area))
                    using (System.Windows.Forms.Timer ct = CenterDialogSoon(area))
                    {
                        using (OpenFileDialog d = new OpenFileDialog())
                        {
                            d.Title = string.IsNullOrEmpty(title) ? "Wybierz plik CSV" : title;
                            d.Filter = "Pliki CSV (*.csv;*.txt)|*.csv;*.txt|Wszystkie pliki (*.*)|*.*";
                            d.CheckFileExists = true; d.Multiselect = false; d.RestoreDirectory = false;
                            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) d.InitialDirectory = dir;
                            if (d.ShowDialog(owner) == DialogResult.OK) picked = d.FileName;
                        }
                    }
                });
                t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
                if (picked == null) { SendJson(res, 200, "{\"cancel\":true}"); return; }
                try
                {
                    byte[] data = File.ReadAllBytes(picked);
                    SendJson(res, 200, "{\"name\":" + Js(Path.GetFileName(picked)) + ",\"path\":" + Js(picked) + ",\"data\":\"" + Convert.ToBase64String(data) + "\"}");
                }
                catch (Exception ex) { SendJson(res, 500, "{\"error\":" + Js(ex.Message) + "}"); }
                return;
            }
            if (path == "/api/pickfolder")
            {
                string picked = null, start = Q(req, "start");
                Rectangle area = DialogArea(GetForegroundWindow());
                Thread t = new Thread(delegate ()
                {
                    using (Form owner = DialogOwner(area))
                    using (System.Windows.Forms.Timer ct = CenterDialogSoon(area))
                    {
                        using (FolderBrowserDialog d = new FolderBrowserDialog())
                        {
                            string ttl = Q(req, "title");
                            d.Description = string.IsNullOrEmpty(ttl) ? "Wybierz folder na kopie zapasowe Zlecenia SMT" : ttl;
                            d.ShowNewFolderButton = true;
                            if (!string.IsNullOrEmpty(start) && Directory.Exists(start)) d.SelectedPath = start;
                            if (d.ShowDialog(owner) == DialogResult.OK) picked = d.SelectedPath;
                        }
                    }
                });
                t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
                SendJson(res, 200, "{\"path\":" + (picked == null ? "null" : Js(picked)) + "}");
                return;
            }
            if (path == "/api/pdf" && method == "POST")
            {
                string body = ReadBody(req);
                string exe = FindBrowser();
                if (exe == null) { SendJson(res, 500, "{\"error\":\"Nie znaleziono Microsoft Edge\"}"); return; }
                string tmpDir = Path.Combine(Path.GetTempPath(), "ZleceniaSMT_pdf_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tmpDir);
                string hp = Path.Combine(tmpDir, "dokument.html"), pp = Path.Combine(tmpDir, "dokument.pdf");
                File.WriteAllText(hp, body, new UTF8Encoding(true));
                ProcessStartInfo psi = new ProcessStartInfo(exe,
                    "--headless --disable-gpu --no-first-run --no-default-browser-check --no-pdf-header-footer --print-to-pdf-no-header " +
                    "--user-data-dir=\"" + Path.Combine(tmpDir, "profil") + "\" --print-to-pdf=\"" + pp + "\" \"" + new Uri(hp).AbsoluteUri + "\"");
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                Process p = Process.Start(psi);
                p.WaitForExit(45000);
                for (int i = 0; i < 40 && !(File.Exists(pp) && new FileInfo(pp).Length > 0); i++) Thread.Sleep(100);
                if (!File.Exists(pp)) { SendJson(res, 500, "{\"error\":\"Nie udało się utworzyć PDF\"}"); return; }
                byte[] pdf = File.ReadAllBytes(pp);
                ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(3000); try { Directory.Delete(tmpDir, true); } catch { } });
                Send(res, 200, "application/pdf", pdf);
                return;
            }
            if (path == "/api/history/list")
            {
                StringBuilder sb = new StringBuilder("[");
                string hd = HistoryDir();
                string bak = files["dane"] + ".bak";
                bool any = false;
                if (File.Exists(bak))
                {
                    FileInfo bi = new FileInfo(bak);
                    int bc = 0; try { bc = CountOrders(ReadShared(bak)); } catch { }
                    sb.Append("{\"name\":\"zlecenia-dane.json.bak\",\"bak\":true,\"size\":").Append(bi.Length).Append(",\"orders\":").Append(bc).Append(",\"time\":").Append(Js(bi.LastWriteTime.ToString("yyyy-MM-ddTHH:mm:ss"))).Append('}');
                    any = true;
                }
                if (Directory.Exists(hd))
                {
                    string[] fl = Directory.GetFiles(hd, "zlecenia-dane_*.json");
                    Array.Sort(fl, StringComparer.Ordinal); Array.Reverse(fl);
                    for (int i = 0; i < fl.Length; i++)
                    {
                        FileInfo fi = new FileInfo(fl[i]);
                        int cnt = 0; try { cnt = CountOrders(ReadShared(fl[i])); } catch { }
                        if (i > 0 || any) sb.Append(',');
                        sb.Append("{\"name\":").Append(Js(fi.Name)).Append(",\"size\":").Append(fi.Length).Append(",\"orders\":").Append(cnt).Append(",\"time\":").Append(Js(fi.LastWriteTime.ToString("yyyy-MM-ddTHH:mm:ss"))).Append('}');
                    }
                }
                SendJson(res, 200, sb.Append(']').ToString());
                return;
            }
            if (path == "/api/history/restore" && method == "POST")
            {
                string nm = Path.GetFileName(Q(req, "name") ?? "");
                string src = nm == "zlecenia-dane.json.bak" ? files["dane"] + ".bak" : Path.Combine(HistoryDir(), nm);
                if (!(nm.StartsWith("zlecenia-dane_") || nm == "zlecenia-dane.json.bak") || !File.Exists(src)) { SendJson(res, 400, "{\"error\":\"Nie znaleziono zapisu\"}"); return; }
                string content = ReadShared(src);
                if (nm.EndsWith(".bak"))
                {
                    // kopia .bak zostałaby nadpisana przy zapisie – najpierw zachowaj ją w historii
                    try { Directory.CreateDirectory(HistoryDir()); File.Copy(src, Path.Combine(HistoryDir(), "zlecenia-dane_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff") + "_bak.json"), true); } catch { }
                }
                WithLock<bool>(delegate { SafeWrite(files["dane"], content, true); return true; });
                WriteLog("kopie", "ok", "✓ Przywrócono zlecenia z historii zapisów: " + nm + " (" + CountOrders(content) + " zleceń)");
                SendJson(res, 200, "{\"ok\":true,\"orders\":" + CountOrders(content) + "}");
                return;
            }
            if (path == "/api/savepick" && method == "POST")
            {
                // okno „Zapisz jako” (na środku okna programu) i zapis przesłanych bajtów – NEW BOM JUKI → Eksportuj CSV
                byte[] data;
                using (MemoryStream ms = new MemoryStream()) { req.InputStream.CopyTo(ms); data = ms.ToArray(); }
                string nm = Path.GetFileName((Q(req, "name") ?? "").Trim()), dir = Q(req, "dir"), title = Q(req, "title"), picked = null;
                foreach (char ch in Path.GetInvalidFileNameChars()) nm = nm.Replace(ch, '_');
                if (nm.Length == 0) nm = "plik.csv";
                Rectangle area = DialogArea(GetForegroundWindow());
                Thread t = new Thread(delegate ()
                {
                    using (Form owner = DialogOwner(area))
                    using (System.Windows.Forms.Timer ct = CenterDialogSoon(area))
                    using (SaveFileDialog d = new SaveFileDialog())
                    {
                        d.Title = string.IsNullOrEmpty(title) ? "Zapisz plik" : title;
                        d.Filter = "CSV Files (*.csv)|*.csv|Wszystkie pliki (*.*)|*.*";
                        d.FileName = nm; d.DefaultExt = "csv"; d.AddExtension = true; d.OverwritePrompt = true; d.RestoreDirectory = false;
                        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) d.InitialDirectory = dir;
                        if (d.ShowDialog(owner) == DialogResult.OK) picked = d.FileName;
                    }
                });
                t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
                if (picked == null) { SendJson(res, 200, "{\"cancel\":true}"); return; }
                try { File.WriteAllBytes(picked, data); SendJson(res, 200, "{\"ok\":true,\"path\":" + Js(picked) + "}"); }
                catch (Exception ex) { SendJson(res, 500, "{\"error\":" + Js(ex.Message) + "}"); }
                return;
            }
            if (path == "/api/savefile" && method == "POST")
            {
                string nm = (Q(req, "name") ?? "").Trim();
                if (!Regex.IsMatch(nm, @"^[\w\-. ]+\.(bas|txt)$") || nm.Contains("..")) { SendJson(res, 400, "{\"error\":\"Niedozwolona nazwa pliku\"}"); return; }
                string body = ReadBody(req), fp = Path.Combine(baseDir, nm);
                // moduł .bas – kodowanie Windows-1250 (tak czyta go edytor VBA), .txt – UTF-8
                Encoding enc = Q(req, "enc") == "ansi" ? Encoding.GetEncoding(1250) : (Encoding)new UTF8Encoding(true);
                File.WriteAllText(fp, body, enc);
                SendJson(res, 200, "{\"ok\":true,\"path\":" + Js(fp) + "}");
                return;
            }
            if (path == "/api/savedl" && method == "POST")
            {
                // zapis pliku do folderu Pobrane przez program (zamiast pobierania przez przeglądarkę)
                string nm = Path.GetFileName((Q(req, "name") ?? "").Trim());
                foreach (char ch in Path.GetInvalidFileNameChars()) nm = nm.Replace(ch, '_');
                if (nm.Length == 0 || nm.StartsWith(".")) { SendJson(res, 400, "{\"error\":\"Niedozwolona nazwa pliku\"}"); return; }
                byte[] data;
                using (MemoryStream ms = new MemoryStream()) { req.InputStream.CopyTo(ms); data = ms.ToArray(); }
                if (Q(req, "enc") == "ansi") data = Encoding.GetEncoding(1250).GetBytes(Utf8.GetString(data));
                string dir = DownloadsDir();
                Directory.CreateDirectory(dir);
                string fp = Path.Combine(dir, nm), stem = Path.GetFileNameWithoutExtension(nm), ext = Path.GetExtension(nm);
                for (int i = 2; File.Exists(fp) && i < 1000; i++) fp = Path.Combine(dir, stem + " (" + i + ")" + ext);
                File.WriteAllBytes(fp, data);
                SendJson(res, 200, "{\"ok\":true,\"path\":" + Js(fp) + "}");
                return;
            }
            if (path == "/api/openfolder" && Q(req, "what") == "path")
            {
                string fp = Q(req, "file") ?? "";
                try
                {
                    if (File.Exists(fp)) Process.Start("explorer.exe", "/select,\"" + fp + "\"");
                    else if (Directory.Exists(Path.GetDirectoryName(fp) ?? "")) Process.Start("explorer.exe", "\"" + Path.GetDirectoryName(fp) + "\"");
                }
                catch { }
                SendJson(res, 200, "{\"ok\":true}");
                return;
            }
            if (path == "/api/openfolder")
            {
                bool bkDir = Q(req, "what") == "backup", siDir = Q(req, "what") == "sita";
                string root = siDir ? Path.Combine(BackupDir(), "SITA") : bkDir ? BackupDir(lineP) : baseDir;
                if (siDir) { try { Directory.CreateDirectory(root); } catch { } }
                if (bkDir) { try { Directory.CreateDirectory(root); } catch { } }
                string nm = (Q(req, "file") ?? "").Trim(), fp = Path.Combine(root, Path.GetFileName(nm));
                if (bkDir && nm.Length == 0 && Directory.Exists(root))
                {
                    string[] fl = Directory.GetFiles(root, BK_PREFIX + "*.zip");
                    Array.Sort(fl, StringComparer.Ordinal);
                    if (fl.Length > 0) { fp = fl[fl.Length - 1]; nm = Path.GetFileName(fp); }
                }
                try
                {
                    if (nm.Length > 0 && File.Exists(fp)) Process.Start("explorer.exe", "/select,\"" + fp + "\"");
                    else Process.Start("explorer.exe", "\"" + root + "\"");
                }
                catch { }
                SendJson(res, 200, "{\"ok\":true}");
                return;
            }
            if (path == "/api/img" && method == "POST")
            {
                // zdjęcie do notatki – zapis w folderze notatki-zdjecia
                string ext = (Q(req, "ext") ?? "jpg").ToLowerInvariant();
                if (ext != "jpg" && ext != "png" && ext != "gif" && ext != "webp") ext = "jpg";
                if (req.ContentLength64 > IMG_MAX) { SendJson(res, 400, "{\"error\":\"Zdjęcie jest za duże (maks. 2 GB)\"}"); return; }
                Directory.CreateDirectory(ImgDir());
                string nm = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + "." + ext;
                long got = SaveStream(req.InputStream, Path.Combine(ImgDir(), nm), IMG_MAX);
                if (got < 0) { SendJson(res, 400, "{\"error\":\"Zdjęcie jest za duże (maks. 2 GB)\"}"); return; }
                if (got == 0) { try { File.Delete(Path.Combine(ImgDir(), nm)); } catch { } SendJson(res, 400, "{\"error\":\"Puste zdjęcie\"}"); return; }
                SendJson(res, 200, "{\"ok\":true,\"name\":" + Js(nm) + "}");
                return;
            }
            if (path == "/api/img")
            {
                string nm = Q(req, "name") ?? "";
                string fp = Path.Combine(ImgDir(), Path.GetFileName(nm));
                if (!Regex.IsMatch(nm, "^[A-Za-z0-9._-]+$") || !File.Exists(fp)) { res.StatusCode = 404; res.Close(); return; }
                string e = Path.GetExtension(fp).ToLowerInvariant();
                res.ContentType = e == ".png" ? "image/png" : e == ".gif" ? "image/gif" : e == ".webp" ? "image/webp" : "image/jpeg";
                res.AddHeader("Cache-Control", "private, max-age=31536000");
                SendFile(req, res, fp);
                return;
            }
            if (path == "/api/activate")
            {
                activations++;
#if WEBVIEW2
                try { if (mainForm != null) mainForm.BeginInvoke((MethodInvoker)delegate { mainForm.BringToFrontNow(); }); } catch { }
#endif
                try { if (win != null && !win.HasExited) { IntPtr h = win.MainWindowHandle; if (h != IntPtr.Zero) { ShowWindow(h, 9); SetForegroundWindow(h); } } } catch { }
                SendJson(res, 200, "{\"ok\":true}");
                return;
            }
            if (path == "/api/autostart")
            {
                // uruchamianie programu razem z Windows (dla zalogowanego użytkownika tego komputera)
                const string RUNKEY = @"Software\Microsoft\Windows\CurrentVersion\Run";
                string exe = Application.ExecutablePath;
                if (method == "POST")
                {
                    bool on = Q(req, "on") == "1";
                    using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RUNKEY))
                    {
                        if (on) k.SetValue("ZleceniaSMT", "\"" + exe + "\"");
                        else if (k.GetValue("ZleceniaSMT") != null) k.DeleteValue("ZleceniaSMT", false);
                    }
                    WriteLog("ustawienia", "info", (on ? "Włączono" : "Wyłączono") + " uruchamianie z Windows – komputer: " + Environment.MachineName);
                }
                string cur = "";
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RUNKEY))
                    if (k != null) cur = Convert.ToString(k.GetValue("ZleceniaSMT") ?? "");
                bool isOn = cur.Length > 0;
                bool same = isOn && string.Equals(cur.Trim('"'), exe, StringComparison.OrdinalIgnoreCase);
                SendJson(res, 200, "{\"ok\":true,\"on\":" + (isOn ? "true" : "false") + ",\"same\":" + (same ? "true" : "false") + ",\"path\":" + Js(cur.Trim('"')) + ",\"exe\":" + Js(exe) + ",\"pc\":" + Js(Environment.MachineName) + "}");
                return;
            }
            if (path == "/api/shortcut" && method == "POST")
            {
                // skrót na pulpicie i w menu Start (potem: prawy przycisk → Przypnij do paska zadań)
                string exe = Application.ExecutablePath, made = "";
                string[] dirs = { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "") };
                try { made = EnsureStartShortcut(StartMenuDir()); } catch { }
                foreach (string d in dirs)
                {
                    if (d == dirs[1]) continue;   // menu Start – wyżej (z AppUserModelID, działa też na NAS)
                    try
                    {
                        string lnk = Path.Combine(d, "Zlecenia SMT.lnk");
                        Type t = Type.GetTypeFromProgID("WScript.Shell");
                        object sh = Activator.CreateInstance(t);
                        object sc = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                        Type st = sc.GetType();
                        st.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { StartExe() });
                        st.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(exe) });
                        st.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { (LocalIconPath() ?? exe) + ",0" });
                        st.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { "Zlecenia SMT – zlecenia produkcyjne SMT" });
                        st.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, sc, null);
                        made += (made.Length > 0 ? "|" : "") + lnk;
                    }
                    catch { }
                }
                if (made.Length == 0) { SendJson(res, 500, "{\"error\":\"Nie udało się utworzyć skrótu\"}"); return; }
                SendJson(res, 200, "{\"ok\":true,\"paths\":" + Js(made) + ",\"exe\":" + Js(exe) + "}");
                return;
            }
            if (path == "/api/att/save" && method == "POST")
            {
                // pobranie załącznika do folderu Pobrane – kopiowanie pliku (działa dla plików do 5 GB)
                string sn = Path.GetFileName(Q(req, "name") ?? "");
                string src = Path.Combine(AttDir(), sn);
                if (sn.Length == 0 || sn.Contains("..") || !File.Exists(src)) { SendJson(res, 404, "{\"error\":\"pliku nie ma w folderze notatki-zalaczniki\"}"); return; }
                string nm = Path.GetFileName((Q(req, "as") ?? sn).Trim());
                foreach (char ch in Path.GetInvalidFileNameChars()) nm = nm.Replace(ch, '_');
                if (nm.Length == 0 || nm.StartsWith(".")) nm = "plik";
                string dir = DownloadsDir();
                Directory.CreateDirectory(dir);
                string fp = Path.Combine(dir, nm), stem = Path.GetFileNameWithoutExtension(nm), ext = Path.GetExtension(nm);
                for (int i = 2; File.Exists(fp) && i < 1000; i++) fp = Path.Combine(dir, stem + " (" + i + ")" + ext);
                File.Copy(src, fp);
                SendJson(res, 200, "{\"ok\":true,\"path\":" + Js(fp) + "}");
                return;
            }
            if (path == "/api/att" && method == "POST")
            {
                // załącznik do notatki – dowolny plik
                string nm = Path.GetFileName((Q(req, "name") ?? "plik").Trim());
                foreach (char ch in Path.GetInvalidFileNameChars()) nm = nm.Replace(ch, '_');
                if (nm.Length == 0) nm = "plik";
                if (req.ContentLength64 > ATT_MAX) { SendJson(res, 400, "{\"error\":\"Plik jest za duży (maks. 5 GB)\"}"); return; }
                Directory.CreateDirectory(AttDir());
                string stored = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + "__" + nm;
                long got = SaveStream(req.InputStream, Path.Combine(AttDir(), stored), ATT_MAX);
                if (got < 0) { SendJson(res, 400, "{\"error\":\"Plik jest za duży (maks. 5 GB)\"}"); return; }
                SendJson(res, 200, "{\"ok\":true,\"stored\":" + Js(stored) + ",\"size\":" + got + "}");
                return;
            }
            if (path == "/api/att")
            {
                string nm = Path.GetFileName(Q(req, "name") ?? "");
                string fp = Path.Combine(AttDir(), nm);
                if (nm.Length == 0 || nm.Contains("..") || !File.Exists(fp)) { res.StatusCode = 404; res.Close(); return; }
                res.ContentType = "application/octet-stream";
                if (Q(req, "view") == "1")
                {
                    // podgląd w programie – właściwy typ pliku (HTML/SVG tylko jako tekst, bez uruchamiania skryptów)
                    string vx = Path.GetExtension(nm).ToLowerInvariant();
                    switch (vx)
                    {
                        case ".pdf": res.ContentType = "application/pdf"; break;
                        case ".png": res.ContentType = "image/png"; break;
                        case ".jpg": case ".jpeg": res.ContentType = "image/jpeg"; break;
                        case ".gif": res.ContentType = "image/gif"; break;
                        case ".bmp": res.ContentType = "image/bmp"; break;
                        case ".webp": res.ContentType = "image/webp"; break;
                        case ".ico": res.ContentType = "image/x-icon"; break;
                        case ".mp4": res.ContentType = "video/mp4"; break;
                        case ".webm": res.ContentType = "video/webm"; break;
                        case ".mp3": res.ContentType = "audio/mpeg"; break;
                        case ".wav": res.ContentType = "audio/wav"; break;
                        case ".ogg": res.ContentType = "audio/ogg"; break;
                        default: res.ContentType = "text/plain; charset=utf-8"; break;
                    }
                    res.AddHeader("Content-Disposition", "inline");
                    res.AddHeader("X-Content-Type-Options", "nosniff");
                }
                SendFile(req, res, fp);
                return;
            }
            if (path == "/api/clipboard" && method == "POST")
            {
                // zapis tekstu do schowka Windows (np. „Kopiuj numery” w zakładce Przygotowanie)
                string body;
                using (StreamReader sr = new StreamReader(req.InputStream, Utf8)) body = sr.ReadToEnd();
                bool ok = false;
                Thread t = new Thread(delegate () { try { System.Windows.Forms.Clipboard.SetText(body.Length > 0 ? body : " "); ok = true; } catch { } });
                t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(2000);
                if (!ok) { SendJson(res, 500, "{\"error\":\"Schowek jest niedostępny\"}"); return; }
                SendJson(res, 200, "{\"ok\":true}");
                return;
            }
            if (path == "/api/clipboard")
            {
                // tekst ze schowka Windows – dla menu „Wklej” w stylu programu
                string txt = null;
                Thread t = new Thread(delegate () { try { if (System.Windows.Forms.Clipboard.ContainsText()) txt = System.Windows.Forms.Clipboard.GetText(); else txt = ""; } catch { txt = null; } });
                t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(2000);
                if (txt == null) { SendJson(res, 500, "{\"error\":\"Schowek jest niedostępny\"}"); return; }
                SendJson(res, 200, "{\"text\":" + Js(txt) + "}");
                return;
            }
            if (path == "/api/presence/beat")
            {
                bool paApp = Q(req, "app") == "panasonic";
                if (Q(req, "leave") == "1") { if (paApp) PaPresenceRemove(); else ZbPresenceRemove(); }
                else { if (paApp) PaPresenceBeat(); else ZbPresenceBeat(); }
                SendJson(res, 200, "{\"ok\":true}");
                return;
            }
            if (path == "/api/presence")
            {
                string pa = Q(req, "app");   // ?app=zlecenia | zbrojenie – lista komputerów z drugim programem
                SendJson(res, 200, string.IsNullOrEmpty(pa) ? PresenceList() : PresenceList(PresenceDirFor(pa)));
                return;
            }
            if (path == "/api/quit" && method == "POST")
            {
                // przycisk „Zamknij aplikację” – całkowite wyłączenie programu i wszystkich jego procesów
                ReadBody(req);
                WriteLog("system", "info", "Zamknięto aplikację przyciskiem „Zamknij aplikację” – wyłączono wszystkie procesy programu");
                SendJson(res, 200, "{\"ok\":true}");
#if WEBVIEW2
                try { if (mainForm != null && !mainForm.IsDisposed) mainForm.Invoke((MethodInvoker)delegate { mainForm.SaveWindowNow(); }); } catch { }   // zapamiętaj okno (pełny ekran / wielkość)
#endif
                Thread q = new Thread(QuitAll); q.IsBackground = true; q.Start();
                return;
            }
            if (path == "/api/close")
            {
                ReadBody(req);
                closeRequested = DateTime.Now;
                WriteLog("system", "info", "Zamknięto okno aplikacji" + (MODE == "admin" ? " (panel administratora)" : ""));
                SendJson(res, 200, "{\"ok\":true}");
                return;
            }
            Send(res, 404, "text/plain; charset=utf-8", Utf8.GetBytes("Nie znaleziono"));
        }
        catch (Exception ex)
        {
            try { WriteLog("bledy", "error", "Błąd serwera: " + ex.Message); } catch { }
            try { Send(res, 500, "text/plain; charset=utf-8", Utf8.GetBytes(ex.Message)); } catch { }
        }
    }

    // ---------- bezpieczny zapis + historia zapisów ----------
    static int CountOrders(string json) { return json == null ? 0 : Regex.Matches(json, "\"nr\"\\s*:").Count; }

    static string HistoryDir() { return Path.Combine(baseDir, "historia-zapisow"); }

    // Plik nigdy nie znika (brak chwili „pliku nie ma” widocznej dla innych komputerów)
    static void SafeWrite(string fp, string body, bool keepHistory)
    {
        string tmp = fp + "." + Environment.MachineName + ".tmp";
        File.WriteAllText(tmp, body, Utf8);
        if (!File.Exists(fp)) { File.Move(tmp, fp); return; }
        if (keepHistory)
        {
            try
            {
                string hd = HistoryDir();
                Directory.CreateDirectory(hd);
                File.Copy(fp, Path.Combine(hd, "zlecenia-dane_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff") + "_" + Environment.MachineName + ".json"), true);
                string[] fl = Directory.GetFiles(hd, "zlecenia-dane_*.json");
                Array.Sort(fl, StringComparer.Ordinal);
                for (int i = 0; i < fl.Length - 60; i++) { try { File.Delete(fl[i]); } catch { } }
            }
            catch { }
        }
        try { File.Replace(tmp, fp, fp + ".bak", true); return; }
        catch { }
        try { File.Copy(fp, fp + ".bak", true); } catch { }
        File.Copy(tmp, fp, true);
        try { File.Delete(tmp); } catch { }
    }

    // ---------- kopie zapasowe ----------
    // kopie linii PANASONIC – osobny folder kopie\PANASONIC (osobny harmonogram w ustawieniach: backupTimePa / backupDaysPa)
    static string BackupDir(bool pa) { string d = BackupDir(); return pa ? Path.Combine(d, "PANASONIC") : d; }
    static string BackupDir()
    {
        string dir = null;
        try
        {
            string s = ReadShared(files["ustawienia"]);
            if (s != null)
            {
                Match m = Regex.Match(s, "\"backupDir\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                if (m.Success) dir = Regex.Unescape(m.Groups[1].Value).Trim();
            }
        }
        catch { }
        if (string.IsNullOrEmpty(dir)) dir = Path.Combine(baseDir, "kopie");
        return dir;
    }

    static bool SafeBackupName(string nm)
    {
        return nm.StartsWith(BK_PREFIX) && nm.EndsWith(".zip") && nm.IndexOfAny(new char[] { '\\', '/', ':' }) < 0 && !nm.Contains("..");
    }

    static readonly string[] PA_KEYS = new string[] { "pana-dane", "pana-zuzycie", "pana-zbrojenie", "panasonic", "panasonic-stany", "pana-instrukcja", "pana-notatki" };
    static Dictionary<string, string> AllDataFiles() { return AllDataFiles(false); }
    // pliki kopii: JUKI – wszystko poza danymi PANASONIC (z ustawieniami, kontami, logami); PANASONIC – tylko dane PANASONIC
    static Dictionary<string, string> AllDataFiles(bool pa)
    {
        Dictionary<string, string> all = new Dictionary<string, string>();
        foreach (KeyValuePair<string, string> kv in files)
        {
            if (kv.Key == "sita") continue;   // Sita – osobne kopie (kopie\SITA), nie w .zip JUKI / PANASONIC
            bool isPa = Array.IndexOf(PA_KEYS, kv.Key) >= 0 || kv.Key == "panasonic-stan";
            if (isPa == pa) all[kv.Key] = kv.Value;
        }
        if (!pa) all["logi"] = logFile;
        return all;
    }

    // limity: załącznik notatki 5 GB, zdjęcie w treści notatki 2 GB; do kopii zapasowych trafiają załączniki do 1 GB
    const long ATT_MAX = 5L * 1024 * 1024 * 1024, IMG_MAX = 2L * 1024 * 1024 * 1024, BK_ATT_MAX = 1L * 1024 * 1024 * 1024;

    // zapis strumienia na dysk bez wczytywania do pamięci; -1 = przekroczony limit (plik usunięty)
    static long SaveStream(Stream src, string fp, long max)
    {
        string tmp = fp + ".part";
        long total = 0;
        try
        {
            using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                byte[] buf = new byte[1 << 20]; int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    total += n;
                    if (total > max) break;
                    fs.Write(buf, 0, n);
                }
            }
            if (total > max) { try { File.Delete(tmp); } catch { } return -1; }
            if (File.Exists(fp)) File.Delete(fp);
            File.Move(tmp, fp);
            return total;
        }
        catch { try { File.Delete(tmp); } catch { } throw; }
    }

    // wysłanie pliku strumieniem (także bardzo dużego), z obsługą zakresów (Range) – przewijanie wideo, duże PDF-y
    static void SendFile(HttpListenerRequest req, HttpListenerResponse res, string fp)
    {
        using (FileStream fs = new FileStream(fp, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
        {
            long len = fs.Length, start = 0, end = len - 1;
            res.AddHeader("Accept-Ranges", "bytes");
            string rg = req.Headers["Range"];
            Match m = rg == null ? null : Regex.Match(rg, "^bytes=(\\d*)-(\\d*)$");
            if (m != null && m.Success && len > 0)
            {
                if (m.Groups[1].Value.Length > 0) { start = long.Parse(m.Groups[1].Value); if (m.Groups[2].Value.Length > 0) end = Math.Min(len - 1, long.Parse(m.Groups[2].Value)); }
                else if (m.Groups[2].Value.Length > 0) { start = Math.Max(0, len - long.Parse(m.Groups[2].Value)); }
                if (start > end || start >= len) { res.StatusCode = 416; res.AddHeader("Content-Range", "bytes */" + len); res.Close(); return; }
                res.StatusCode = 206;
                res.AddHeader("Content-Range", "bytes " + start + "-" + end + "/" + len);
            }
            long count = len == 0 ? 0 : end - start + 1;
            res.ContentLength64 = count;
            fs.Position = start;
            byte[] buf = new byte[1 << 20];
            try
            {
                while (count > 0)
                {
                    int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, count));
                    if (n <= 0) break;
                    res.OutputStream.Write(buf, 0, n); count -= n;
                }
                res.OutputStream.Close();
            }
            catch { try { res.Abort(); } catch { } }
        }
    }

    static string ImgDir() { return Path.Combine(baseDir, "notatki-zdjecia"); }
    static string AttDir() { return Path.Combine(baseDir, "notatki-zalaczniki"); }

    static byte[] BuildZip()
    {
        using (MemoryStream ms = new MemoryStream()) { BuildZip(ms, false); return ms.ToArray(); }
    }

    static void BuildZip(Stream ms) { BuildZip(ms, false); }
    static void BuildZip(Stream ms, bool pa)
    {
        {
            using (ZipArchive za = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                Dictionary<string, string> data = new Dictionary<string, string>();
                WithLock<bool>(delegate
                {
                    foreach (KeyValuePair<string, string> kv in AllDataFiles(pa)) { string t = ReadShared(kv.Value); if (t != null) data[Path.GetFileName(kv.Value)] = t; }
                    return true;
                });
                if (!pa && !data.ContainsKey("zlecenia-dane.json") && File.Exists(files["dane"]))
                    throw new Exception("Plik zleceń jest chwilowo niedostępny – kopia nie została utworzona (spróbuj ponownie)");
                foreach (KeyValuePair<string, string> kv in data)
                {
                    ZipArchiveEntry e = za.CreateEntry(kv.Key);
                    using (Stream es = e.Open()) { byte[] b = Utf8.GetBytes(kv.Value); es.Write(b, 0, b.Length); }
                }
                // zdjęcia z notatek
                try
                {
                    if (!pa && Directory.Exists(ImgDir()))
                        foreach (string f in Directory.GetFiles(ImgDir()))
                        {
                            try { if (f.EndsWith(".part")) continue; ZipArchiveEntry ie = za.CreateEntry("notatki-zdjecia/" + Path.GetFileName(f), CompressionLevel.NoCompression); using (Stream es = ie.Open()) using (FileStream fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) fs.CopyTo(es, 1 << 20); } catch { }
                        }
                }
                catch { }
                // załączniki z notatek (pliki powyżej 1 GB zostają tylko w folderze notatki-zalaczniki)
                List<string> skippedAtt = new List<string>();
                try
                {
                    if (!pa && Directory.Exists(AttDir()))
                        foreach (string f in Directory.GetFiles(AttDir()))
                        {
                            try
                            {
                                if (f.EndsWith(".part")) continue;
                                if (new FileInfo(f).Length > BK_ATT_MAX) { skippedAtt.Add(Path.GetFileName(f)); continue; }
                                ZipArchiveEntry ie = za.CreateEntry("notatki-zalaczniki/" + Path.GetFileName(f), CompressionLevel.Fastest);
                                using (Stream es = ie.Open()) using (FileStream fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) fs.CopyTo(es, 1 << 20);
                            }
                            catch { }
                        }
                }
                catch { }
                ZipArchiveEntry inf = za.CreateEntry("kopia-info.txt");
                using (StreamWriter w = new StreamWriter(inf.Open(), Utf8))
                    w.Write("Zlecenia SMT v" + VERSION + (pa ? " – kopia linii PANASONIC" : " – kopia linii JUKI") + "\r\nUtworzono: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\nKomputer: " + Environment.MachineName + "\r\nFolder danych: " + baseDir + "\r\n" +
                        (skippedAtt.Count > 0 ? "\r\nZałączniki powyżej 1 GB nie są w kopii (zostają w folderze notatki-zalaczniki):\r\n" + string.Join("\r\n", skippedAtt.ToArray()) + "\r\n" : ""));
            }
        }
    }

    static string CreateBackup(string type) { return CreateBackup(type, false); }
    static string CreateBackup(string type, bool pa)
    {
        string dir = BackupDir(pa);
        Directory.CreateDirectory(dir);
        string name = BK_PREFIX + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + "_" + type + ".zip";
        string path = Path.Combine(dir, name);
        try { using (FileStream fs = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write)) BuildZip(fs, pa); }
        catch { try { File.Delete(path + ".tmp"); } catch { } throw; }
        if (File.Exists(path)) File.Delete(path);
        File.Move(path + ".tmp", path);
        try { CategoryBackups(BackupDir(), DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + "_" + type, pa); } catch (Exception ex) { try { WriteLog("bledy", "error", "Kopie w folderach JUKI / PANASONIC: " + ex.Message); } catch { } }
        string[] fl = Directory.GetFiles(dir, BK_PREFIX + "*.zip");
        Array.Sort(fl, StringComparer.Ordinal);
        for (int i = 0; i < fl.Length - BK_KEEP; i++) { try { File.Delete(fl[i]); } catch { } }
        return name;
    }

    // osobne kopie w folderach: kopie\JUKI\Zlecenia, kopie\JUKI\Powiazania, kopie\JUKI\Uwagi,
    // kopie\PANASONIC\Zlecenia, kopie\PANASONIC\Uwagi_Product (każdy rodzaj danych w swoim folderze, ostatnie 30 kopii)
    const int BK_CAT_KEEP = 30;
    static void CategoryBackups(string dir, string stamp, bool pa)
    {
        string zl = null, zb = null, pzl = null, pad = null, zu = null, pzu = null, si = null;
        WithLock<bool>(delegate
        {
            try { zl = ReadShared(files["dane"]); } catch { }
            try { zu = ReadShared(files["zuzycie"]); } catch { }
            try { pzu = ReadShared(files["pana-zuzycie"]); } catch { }
            try { si = ReadShared(files["sita"]); } catch { }
            try { zb = ReadShared(files["zbrojenie"]); } catch { }
            try { pzl = ReadShared(files["pana-dane"]); } catch { }
            try { pad = ReadShared(files["panasonic"]); } catch { }
            return true;
        });
        if (!pa)
        {
            CatBackup(dir, "JUKI\\Zlecenia", "zlecenia-juki", zl, stamp);
            CatBackup(dir, "JUKI\\Powiazania", "powiazania-juki", JsonKey(zb, "links"), stamp);
            CatBackup(dir, "JUKI\\Uwagi", "uwagi-psmd-juki", JsonKey(zb, "pnotes"), stamp);
            CatBackup(dir, "JUKI\\Statystyki", "statystyki-juki", zu, stamp);   // zużycie / elementy zmontowane
        }
        else
        {
            CatBackup(dir, "PANASONIC\\Zlecenia", "zlecenia-panasonic", pzl, stamp);
            CatBackup(dir, "PANASONIC\\Uwagi_Product", "uwagi-product-panasonic", JsonKey(pad, "uwagi"), stamp);
            CatBackup(dir, "PANASONIC\\Statystyki", "statystyki-panasonic", pzu, stamp);   // zużycie / elementy zmontowane
        }
        CatBackup(dir, "SITA", "sita", si, stamp);   // grupa Sita – przy każdej kopii (JUKI i PANASONIC)
    }
    static void CatBackup(string root, string sub, string prefix, string content, string stamp)
    {
        if (content == null || content.Trim().Length == 0 || content.Trim() == "null") return;
        string d = Path.Combine(root, sub);
        Directory.CreateDirectory(d);
        string fp = Path.Combine(d, prefix + "_" + stamp + ".json");
        File.WriteAllText(fp + ".tmp", content, Utf8);
        if (File.Exists(fp)) File.Delete(fp);
        File.Move(fp + ".tmp", fp);
        string[] fl = Directory.GetFiles(d, prefix + "_*.json");
        Array.Sort(fl, StringComparer.Ordinal);
        for (int i = 0; i < fl.Length - BK_CAT_KEEP; i++) { try { File.Delete(fl[i]); } catch { } }
    }
    // wartość klucza na najwyższym poziomie obiektu JSON (bez parsowania całości) – null gdy brak
    static string JsonKey(string json, string key)
    {
        if (string.IsNullOrEmpty(json)) return null;
        int depth = 0, n = json.Length;
        for (int i = 0; i < n; i++)
        {
            char c = json[i];
            if (c == '"')
            {
                int st = i; i++;
                while (i < n && json[i] != '"') { if (json[i] == '\\') i++; i++; }
                if (depth == 1)
                {
                    string k = json.Substring(st + 1, i - st - 1);
                    int j = i + 1; while (j < n && char.IsWhiteSpace(json[j])) j++;
                    if (j < n && json[j] == ':' && k == key)
                    {
                        j++; while (j < n && char.IsWhiteSpace(json[j])) j++;
                        int vs = j, d2 = 0; bool inStr = false;
                        for (; j < n; j++)
                        {
                            char ch = json[j];
                            if (inStr) { if (ch == '\\') j++; else if (ch == '"') inStr = false; continue; }
                            if (ch == '"') { inStr = true; continue; }
                            if (ch == '{' || ch == '[') d2++;
                            else if (ch == '}' || ch == ']') { if (d2 == 0) break; d2--; if (d2 == 0) { j++; break; } }
                            else if (ch == ',' && d2 == 0) break;
                        }
                        return json.Substring(vs, j - vs).Trim();
                    }
                }
                continue;
            }
            if (c == '{' || c == '[') depth++;
            else if (c == '}' || c == ']') depth--;
        }
        return null;
    }

    static int Restore(Stream zipStream) { return Restore(zipStream, false); }
    static int Restore(Stream zipStream, bool pa)
    {
        Dictionary<string, string> content = new Dictionary<string, string>();
        using (ZipArchive za = new ZipArchive(zipStream, ZipArchiveMode.Read, true))
            foreach (ZipArchiveEntry e in za.Entries)
            {
                if (e.FullName.StartsWith("notatki-zalaczniki/", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        string fp = Path.Combine(AttDir(), Path.GetFileName(e.FullName));
                        if (e.Name.Length > 0 && !File.Exists(fp)) { Directory.CreateDirectory(AttDir()); using (Stream s = e.Open()) using (FileStream fs = File.Create(fp)) s.CopyTo(fs); }
                    }
                    catch { }
                    continue;
                }
                if (e.FullName.StartsWith("notatki-zdjecia/", StringComparison.OrdinalIgnoreCase))
                {
                    // przywróć brakujące zdjęcia z notatek
                    try
                    {
                        string fp = Path.Combine(ImgDir(), Path.GetFileName(e.FullName));
                        if (e.Name.Length > 0 && !File.Exists(fp)) { Directory.CreateDirectory(ImgDir()); using (Stream s = e.Open()) using (FileStream fs = File.Create(fp)) s.CopyTo(fs); }
                    }
                    catch { }
                    continue;
                }
                using (StreamReader r = new StreamReader(e.Open(), Encoding.UTF8)) content[e.Name.ToLowerInvariant()] = r.ReadToEnd();
            }
        if (pa && !content.ContainsKey("zlecenia-panasonic-dane.json") && !content.ContainsKey("panasonic-dane.json")) throw new Exception("To nie jest kopia linii PANASONIC (brak pliku zlecenia-panasonic-dane.json) – wybierz kopię z folderu kopie\\PANASONIC");
        if (!pa && !content.ContainsKey("zlecenia-dane.json")) throw new Exception("Ta kopia nie zawiera zleceń (brak pliku zlecenia-dane.json) – wybierz inną kopię albo Historię zapisów / plik .bak");
        string safety = WithLockFile<string>(bkLockFile, delegate { return CreateBackup("przed-przywroceniem", pa); });
        int n = WithLock<int>(delegate
        {
            int cnt = 0;
            foreach (KeyValuePair<string, string> kv in AllDataFiles(pa))
            {
                string fn = Path.GetFileName(kv.Value).ToLowerInvariant();
                if (!content.ContainsKey(fn)) continue;
                SafeWrite(kv.Value, content[fn], kv.Key == "dane");
                cnt++;
            }
            return cnt;
        });
        WriteLog("kopie", "ok", "✓ Przywrócono dane z kopii zapasowej (" + n + " plików) · kopia bezpieczeństwa: " + safety);
        return n;
    }

    // Codziennie o 8:00 (lub przy pierwszym uruchomieniu po 8:00) – kopia automatyczna
    // Harmonogram z ustawień: "backupTime":"08:00", "backupDays":[1..7] (1 = poniedziałek)
    static void ReadSchedule(out int hh, out int mm, out bool[] days) { ReadSchedule(false, out hh, out mm, out days); }
    static void ReadSchedule(bool pa, out int hh, out int mm, out bool[] days)
    {
        hh = 8; mm = 0; days = new bool[8];
        for (int i = 1; i <= 7; i++) days[i] = true;
        try
        {
            string s = ReadShared(files["ustawienia"]);
            if (s == null) return;
            Match t = Regex.Match(s, "\"backupTime" + (pa ? "Pa" : "") + "\"\\s*:\\s*\"(\\d{1,2}):(\\d{2})\"");
            if (t.Success) { hh = Math.Min(23, int.Parse(t.Groups[1].Value)); mm = Math.Min(59, int.Parse(t.Groups[2].Value)); }
            Match d = Regex.Match(s, "\"backupDays" + (pa ? "Pa" : "") + "\"\\s*:\\s*\\[([0-9,\\s]*)\\]");
            if (d.Success)
            {
                days = new bool[8];
                foreach (string x in d.Groups[1].Value.Split(','))
                {
                    int n; if (int.TryParse(x.Trim(), out n) && n >= 1 && n <= 7) days[n] = true;
                }
            }
        }
        catch { }
    }

    static int IsoDay(DateTime dt) { return ((int)dt.DayOfWeek + 6) % 7 + 1; }

    // ostatni zaplanowany termin kopii (<= teraz), albo null gdy brak dni w harmonogramie
    static DateTime? LastDue(DateTime now, int hh, int mm, bool[] days)
    {
        for (int i = 0; i <= 7; i++)
        {
            DateTime d = now.Date.AddDays(-i).AddHours(hh).AddMinutes(mm);
            if (d <= now && days[IsoDay(d)]) return d;
        }
        return null;
    }

    static DateTime NewestBackupTime(string dir)
    {
        DateTime best = DateTime.MinValue;
        if (!Directory.Exists(dir)) return best;
        foreach (string f in Directory.GetFiles(dir, BK_PREFIX + "*.zip"))
        {
            string n = Path.GetFileName(f);
            if (n.EndsWith("_przed-przywroceniem.zip")) continue;
            DateTime t;
            if (n.Length >= BK_PREFIX.Length + 19 && DateTime.TryParseExact(n.Substring(BK_PREFIX.Length, 19), "yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t) && t > best) best = t;
        }
        return best;
    }

    // Kopia o zaplanowanej godzinie; jeśli komputer/program był wyłączony – zaległa kopia zaraz po uruchomieniu
    static void BackupScheduler()
    {
        Thread.Sleep(4000);
        while (true)
        {
            // dwie linie: JUKI (kopie\) i PANASONIC (kopie\PANASONIC) – każda ze swoim harmonogramem
            foreach (bool pa in new bool[] { false, true })
            {
                try
                {
                    DateTime now = DateTime.Now;
                    int hh, mm; bool[] days;
                    ReadSchedule(pa, out hh, out mm, out days);
                    DateTime? due = LastDue(now, hh, mm, days);
                    string dir = BackupDir(pa);
                    // kopia: o zaplanowanej godzinie (program działa) albo zaległa – ale zaległa tylko wtedy, gdy w folderze
                    // są już wcześniejsze kopie (nowy / pusty folder = pierwsze uruchomienie → czekamy na najbliższą zaplanowaną godzinę)
                    DateTime newest = NewestBackupTime(dir);
                    bool atTime = due.HasValue && (now - due.Value).TotalMinutes < 3;
                    if (due.HasValue && newest < due.Value && (newest > DateTime.MinValue || atTime))
                    {
                        bool paL = pa;
                        WithLockFile<bool>(bkLockFile, delegate
                        {
                            Directory.CreateDirectory(dir);
                            if (NewestBackupTime(dir) < due.Value)
                            {
                                string nm = CreateBackup("auto", paL);
                                bool late = (DateTime.Now - due.Value).TotalMinutes > 5;
                                WriteLog("kopie", "ok", "✓ " + (late ? "Zaległa automatyczna kopia zapasowa" + (paL ? " PANASONIC" : " JUKI") + " (zaplanowana na " + due.Value.ToString("dd.MM.yyyy HH:mm") + " – program był wtedy wyłączony)" : "Automatyczna kopia zapasowa" + (paL ? " PANASONIC" : " JUKI")) + " – komputer: " + Environment.MachineName + " · plik: " + Path.Combine(dir, nm));
                            }
                            return true;
                        });
                    }
                }
                catch (Exception ex)
                {
                    if (lastBkErrDay != DateTime.Today)
                    {
                        lastBkErrDay = DateTime.Today;
                        try { WriteLog("bledy", "error", "Automatyczna kopia zapasowa" + (pa ? " PANASONIC" : " JUKI") + " nie powiodła się: " + ex.Message); } catch { }
                    }
                }
            }
            Thread.Sleep(30000);
        }
    }

    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
    static string DownloadsDir()
    {
        try
        {
            IntPtr p;
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) == 0)
            {
                string s = Marshal.PtrToStringUni(p); Marshal.FreeCoTaskMem(p);
                if (!string.IsNullOrEmpty(s)) return s;
            }
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
    static string ReadBody(HttpListenerRequest req)
    {
        using (StreamReader r = new StreamReader(req.InputStream, Encoding.UTF8)) return r.ReadToEnd();
    }
    // obszar wydruku A4 wg sterownika (mm): papier W×H, obszar x,y,w,h, marginesy sprzętowe hx,hy
    static string AreaJson(string pn, bool land)
    {
        try
        {
            System.Drawing.Printing.PrinterSettings pset = new System.Drawing.Printing.PrinterSettings();
            if (pn.Length > 0) pset.PrinterName = pn;
            if (!pset.IsValid) return "null";
            System.Drawing.Printing.PageSettings pg = pset.DefaultPageSettings;
            try { foreach (System.Drawing.Printing.PaperSize sz in pset.PaperSizes) if (sz.Kind == System.Drawing.Printing.PaperKind.A4) { pg.PaperSize = sz; break; } } catch { }
            try { pg.Landscape = land; } catch { }
            RectangleF pa = pg.PrintableArea;
            double W = pg.PaperSize.Width * 0.254, H = pg.PaperSize.Height * 0.254;
            if (land) { double tt = W; W = H; H = tt; }
            double hx = pg.HardMarginX * 0.254, hy = pg.HardMarginY * 0.254;
            double x = pa.X * 0.254, y = pa.Y * 0.254, w = pa.Width * 0.254, h = pa.Height * 0.254;
            System.Globalization.CultureInfo ic = System.Globalization.CultureInfo.InvariantCulture;
            return "{\"name\":" + Js(pset.PrinterName) + ",\"W\":" + W.ToString("0.##", ic) + ",\"H\":" + H.ToString("0.##", ic) +
                ",\"x\":" + x.ToString("0.##", ic) + ",\"y\":" + y.ToString("0.##", ic) + ",\"w\":" + w.ToString("0.##", ic) + ",\"h\":" + h.ToString("0.##", ic) +
                ",\"hx\":" + hx.ToString("0.##", ic) + ",\"hy\":" + hy.ToString("0.##", ic) + ",\"landscape\":" + (land ? "true" : "false") + "}";
        }
        catch { return "null"; }
    }
    // v1.15.6: parametry adresu zawsze jako UTF-8 (HttpListener.QueryString dekoduje stroną kodową Windows – „PANAŚ” zamieniało się w „PANAĹš”)
    static string Q(HttpListenerRequest req, string key)
    {
        string raw = req.RawUrl ?? ""; int i = raw.IndexOf('?'); if (i < 0) return null;
        foreach (string part in raw.Substring(i + 1).Split('&'))
        {
            if (part.Length == 0) continue;
            int e = part.IndexOf('=');
            if (QDec(e < 0 ? part : part.Substring(0, e)) == key) return e < 0 ? "" : QDec(part.Substring(e + 1));
        }
        return null;
    }
    static string QDec(string s) { try { return Uri.UnescapeDataString(s.Replace('+', ' ')); } catch { return s; } }
    static void SendJson(HttpListenerResponse res, int code, string text) { Send(res, code, "application/json; charset=utf-8", Utf8.GetBytes(text)); }
    // biblioteka podglądu PDF (pdf.js) wbudowana w exe jako zasób
    static readonly Dictionary<string, byte[]> libCache = new Dictionary<string, byte[]>();
    static byte[] LibRes(string name)
    {
        lock (libCache)
        {
            byte[] b;
            if (libCache.TryGetValue(name, out b)) return b;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("lib." + name))
            {
                if (s == null) return null;
                using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); b = ms.ToArray(); }
            }
            libCache[name] = b; return b;
        }
    }

    static void Send(HttpListenerResponse res, int code, string type, byte[] bytes)
    {
        res.StatusCode = code; res.ContentType = type; res.ContentLength64 = bytes.Length;
        res.OutputStream.Write(bytes, 0, bytes.Length); res.OutputStream.Close();
    }

    static void AppendLogLine(string line)
    {
        WithLock<bool>(delegate
        {
            for (int i = 0; ; i++)
            {
                try { File.AppendAllText(logFile, line + "\r\n", Utf8); return true; }
                catch (IOException) { if (i > 40) throw; Thread.Sleep(50); }
            }
        });
    }

    static void WriteLog(string cat, string lvl, string msg)
    {
        long t = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        AppendLogLine("{\"t\":" + t + ",\"cat\":" + Js(cat) + ",\"lvl\":" + Js(lvl) + ",\"msg\":" + Js(msg) + ",\"u\":\"\",\"pc\":" + Js(Environment.MachineName) + "}");
    }

    static string Js(string s)
    {
        StringBuilder sb = new StringBuilder("\"");
        foreach (char c in s ?? "")
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u" + ((int)c).ToString("x4")); else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }
}

#if WEBVIEW2
// Okno bez ramki: pasek tytułu, przyciski i przeciąganie rysuje sama aplikacja (index.html)
class AppForm : Form
{
    readonly string url, dataDir;
    readonly Microsoft.Web.WebView2.WinForms.WebView2 wv;
    CoreWebView2Environment envRef;
    public bool Failed;
    public string FailReason = "";
    const int GRIP = 5;

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

    public AppForm(string url, string title, string dataDir)
    {
        this.url = url; this.dataDir = dataDir;
        Text = title;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1480, 940);
        MinimumSize = new Size(1000, 620);
        BackColor = Color.FromArgb(10, 16, 32);
        Padding = new Padding(GRIP);
        wv = new Microsoft.Web.WebView2.WinForms.WebView2();
        wv.Dock = DockStyle.Fill;
        wv.DefaultBackgroundColor = BackColor;
        Controls.Add(wv);
        RestoreWindowState();
        Load += async (s, e) => { await InitAsync(); };
        Shown += delegate { Program.ApplyWindowIdentity(Handle); winReady = true; };
        winTimer.Interval = 600;
        winTimer.Tick += delegate { winTimer.Stop(); SaveWindowState(); };
    }

    // ---------- okno zapamiętane na tym komputerze (pełny ekran albo wielkość i położenie) ----------
    // plik ustawienia-komputerow\<KOMPUTER>-okno.txt w folderze programu: max|x|y|szerokość|wysokość – zapis chwilę po każdej zmianie okna
    bool winReady = false;
    readonly System.Windows.Forms.Timer winTimer = new System.Windows.Forms.Timer();
    // okno.txt w folderze programu (ustawienia-komputerow\<KOMPUTER>-okno.txt); stary plik z %LOCALAPPDATA% przenoszony jednorazowo
    string WinFile()
    {
        try
        {
            string f = Program.PcFile("-okno.txt");
            if (!File.Exists(f)) { string old = Path.Combine(Path.GetDirectoryName(dataDir), "okno.txt"); if (File.Exists(old)) { Directory.CreateDirectory(Path.GetDirectoryName(f)); File.Copy(old, f); File.Delete(old); } }
            return f;
        }
        catch { return null; }
    }
    void RestoreWindowState()
    {
        try
        {
            string f = WinFile(); if (f == null || !File.Exists(f)) return;
            string[] p = File.ReadAllText(f).Trim().Split('|');
            if (p.Length < 5) return;
            int x, y, w, h;
            if (!int.TryParse(p[1], out x) || !int.TryParse(p[2], out y) || !int.TryParse(p[3], out w) || !int.TryParse(p[4], out h)) return;
            Rectangle r = new Rectangle(x, y, Math.Max(w, MinimumSize.Width), Math.Max(h, MinimumSize.Height));
            // tylko gdy okno jest choć częściowo na którymś z ekranów (np. po odłączeniu drugiego monitora – na środku głównego)
            bool vis = false;
            foreach (Screen sc in Screen.AllScreens) { Rectangle i = Rectangle.Intersect(sc.WorkingArea, r); if (i.Width >= 200 && i.Height >= 100) { vis = true; break; } }
            if (vis) { StartPosition = FormStartPosition.Manual; Bounds = r; }
            if (p[0] == "max") WindowState = FormWindowState.Maximized;
        }
        catch { }
    }
    void SaveWindowState()
    {
        try
        {
            if (!winReady || WindowState == FormWindowState.Minimized) return;
            string f = WinFile(); if (f == null) return;
            Rectangle r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (r.Width < 200 || r.Height < 100) return;
            string t = (WindowState == FormWindowState.Maximized ? "max" : "normal") + "|" + r.X + "|" + r.Y + "|" + r.Width + "|" + r.Height;
            Directory.CreateDirectory(Path.GetDirectoryName(f));
            File.WriteAllText(f, t);
        }
        catch { }
    }
    void WinChanged() { if (!winReady) return; winTimer.Stop(); winTimer.Start(); }
    public void SaveWindowNow() { winTimer.Stop(); SaveWindowState(); }
    protected override void OnFormClosing(FormClosingEventArgs e) { winTimer.Stop(); SaveWindowState(); base.OnFormClosing(e); }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ClassStyle |= 0x20000;            // cień okna
            cp.Style |= 0x00020000 | 0x00010000; // WS_MINIMIZEBOX | WS_MAXIMIZEBOX (minimalizacja z paska zadań)
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }   // zaokrąglone rogi (Windows 11)
        Program.ApplyWindowIdentity(Handle);   // ikona na pasku zadań (Windows 10 i 11)
        UpdateMaxBounds();
    }

    void UpdateMaxBounds()
    {
        try
        {
            Screen sc = Screen.FromHandle(Handle);
            Rectangle wa = sc.WorkingArea, b = sc.Bounds;
            MaximizedBounds = new Rectangle(wa.X - b.X, wa.Y - b.Y, wa.Width, wa.Height);
        }
        catch { }
    }

    protected override void OnMove(EventArgs e) { base.OnMove(e); UpdateMaxBounds(); WinChanged(); }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Padding = WindowState == FormWindowState.Maximized ? new Padding(0) : new Padding(GRIP);
        try { if (wv != null && wv.CoreWebView2 != null) wv.CoreWebView2.PostWebMessageAsString(WindowState == FormWindowState.Maximized ? "state:max" : "state:normal"); } catch { }
        WinChanged();
    }

    // zmiana rozmiaru za krawędzie okna (wąski margines wokół widoku)
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x84 && WindowState == FormWindowState.Normal)
        {
            base.WndProc(ref m);
            long v = m.LParam.ToInt64() & 0xFFFFFFFF;
            Point p = PointToClient(new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF)));
            int w = ClientSize.Width, h = ClientSize.Height, g = GRIP + 2;
            bool l = p.X < g, r = p.X >= w - g, t = p.Y < g, bt = p.Y >= h - g;
            if (t && l) m.Result = (IntPtr)13; else if (t && r) m.Result = (IntPtr)14;
            else if (bt && l) m.Result = (IntPtr)16; else if (bt && r) m.Result = (IntPtr)17;
            else if (l) m.Result = (IntPtr)10; else if (r) m.Result = (IntPtr)11;
            else if (t) m.Result = (IntPtr)12; else if (bt) m.Result = (IntPtr)15;
            return;
        }
        base.WndProc(ref m);
    }

    async System.Threading.Tasks.Task InitAsync()
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, dataDir, null);
            envRef = env;
            await wv.EnsureCoreWebView2Async(env);
            CoreWebView2Settings st = wv.CoreWebView2.Settings;
            st.AreDevToolsEnabled = false;
            st.IsZoomControlEnabled = false;
            st.IsStatusBarEnabled = false;
            st.AreBrowserAcceleratorKeysEnabled = false;
            st.IsPasswordAutosaveEnabled = false;
            st.IsGeneralAutofillEnabled = false;
            try
            {
                System.Reflection.PropertyInfo pi = st.GetType().GetProperty("IsNonClientRegionSupportEnabled");
                if (pi != null) pi.SetValue(st, true, null);   // CSS app-region: drag (nowsze WebView2)
            }
            catch { }
            wv.CoreWebView2.WebMessageReceived += OnMessage;
            wv.CoreWebView2.DocumentTitleChanged += delegate { try { Text = wv.CoreWebView2.DocumentTitle; } catch { } };
            wv.CoreWebView2.NewWindowRequested += delegate (object s, CoreWebView2NewWindowRequestedEventArgs a) { a.Handled = true; };
            // bez okienka „Pobrane” przeglądarki – pliki zapisuje program (/api/savedl)
            // wygląd programu, nie przeglądarki: bez menu przeglądarki, paska statusu, autouzupełniania i skrótów przeglądarki
            try { wv.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false; } catch { }
            try { wv.CoreWebView2.Settings.IsStatusBarEnabled = false; } catch { }
            try { wv.CoreWebView2.Settings.IsGeneralAutofillEnabled = false; } catch { }
            try { wv.CoreWebView2.Settings.IsPasswordAutosaveEnabled = false; } catch { }
            try { wv.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false; } catch { }
            try { wv.CoreWebView2.Settings.IsSwipeNavigationEnabled = false; } catch { }
            try { wv.CoreWebView2.DownloadStarting += delegate (object s, CoreWebView2DownloadStartingEventArgs a) { a.Handled = true; }; } catch { }
            wv.CoreWebView2.Navigate(url);
        }
        catch (Exception ex)
        {
            Failed = true; FailReason = ex.GetType().Name + ": " + ex.Message;
            Close();
        }
    }

    void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string m = "";
        try { m = e.TryGetWebMessageAsString() ?? ""; } catch { return; }
        if (m == "drag")
        {
            if (WindowState == FormWindowState.Maximized) return;
            ReleaseCapture();
            SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);   // WM_NCLBUTTONDOWN, HTCAPTION
        }
        else if (m == "min") WindowState = FormWindowState.Minimized;
        else if (m == "max") { UpdateMaxBounds(); WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; }
        else if (m == "close") Close();
        else if (m.StartsWith("theme:"))
        {
            try
            {
                int rgb = Convert.ToInt32(m.Substring(6).TrimStart('#'), 16);
                BackColor = Color.FromArgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
                wv.DefaultBackgroundColor = BackColor;
            }
            catch { }
        }
        else if (m == "state?") { try { wv.CoreWebView2.PostWebMessageAsString(WindowState == FormWindowState.Maximized ? "state:max" : "state:normal"); } catch { } }
        else if (m.StartsWith("urgent:")) { int n = 0; int.TryParse(m.Substring(7), out n); SetUrgent(n); }
        else if (m.StartsWith("print|")) DoPrint(m);
    }

    // ---------- drukowanie bez okna przeglądarki (Zbrojenie JUKI: własne okno DRUKUJ) ----------
    // wiadomość: print|id=..|printer=..|copies=..|orient=landscape|portrait  (wartości zakodowane encodeURIComponent)
    static void SetPS(object o, string name, object val)
    {
        try
        {
            System.Reflection.PropertyInfo pi = o.GetType().GetProperty(name);
            if (pi == null || !pi.CanWrite) return;
            object v = val;
            if (pi.PropertyType.IsEnum) v = Enum.Parse(pi.PropertyType, Convert.ToString(val), true);
            else v = Convert.ChangeType(val, pi.PropertyType, System.Globalization.CultureInfo.InvariantCulture);
            pi.SetValue(o, v, null);
        }
        catch { }
    }
    async void DoPrint(string m)
    {
        string id = "", printer = "", orient = "landscape"; int copies = 1;
        double mL = 0, mT = 0, mR = 0, mB = 0;   // marginesy (mm) = obszar wydruku z wgranego sterownika – sterownik nic nie przesuwa ani nie zmniejsza
        foreach (string part in m.Split('|'))
        {
            int eq = part.IndexOf('='); if (eq < 0) continue;
            string k = part.Substring(0, eq), v = Uri.UnescapeDataString(part.Substring(eq + 1));
            if (k == "id") id = v; else if (k == "printer") printer = v; else if (k == "orient") orient = v;
            else if (k == "copies") { int.TryParse(v, out copies); if (copies < 1) copies = 1; if (copies > 99) copies = 99; }
            else if (k == "ml" || k == "mt" || k == "mr" || k == "mb")
            {
                double mm; if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out mm) && mm >= 0 && mm <= 30)
                { if (k == "ml") mL = mm; else if (k == "mt") mT = mm; else if (k == "mr") mR = mm; else mB = mm; }
            }
        }
        string result;
        try
        {
            // te same ustawienia co w oknie drukowania Edge (Rzeczywisty rozmiar, marginesy ze strony, bez grafiki tła, bez nagłówków):
            // tło okna programu nie trafia na papier (wcześniej drukowało się jako czarne paski z boków), kolory tabeli wymusza strona
            CoreWebView2PrintSettings ps = envRef.CreatePrintSettings();
            SetPS(ps, "Orientation", orient == "portrait" ? "Portrait" : "Landscape");
            SetPS(ps, "ShouldPrintBackgrounds", false);
            SetPS(ps, "ShouldPrintHeaderAndFooter", false);
            SetPS(ps, "ShouldPrintSelectionOnly", false);
            SetPS(ps, "ScaleFactor", 1.0);
            SetPS(ps, "PagesPerSide", 1);
            // rozmiar papieru: NIE wymuszamy (wcześniej 8,27 × 11,69 cala) – sterownik traktował to jako papier niestandardowy i zmniejszał
            // cały wydruk do obszaru wydruku (szersze białe pasy po bokach niż przy drukowaniu z okna); teraz papier drukarki (A4), jak w oknie drukowania
            SetPS(ps, "MarginTop", mT / 25.4); SetPS(ps, "MarginBottom", mB / 25.4); SetPS(ps, "MarginLeft", mL / 25.4); SetPS(ps, "MarginRight", mR / 25.4);
            SetPS(ps, "Copies", copies);
            if (printer.Length > 0) SetPS(ps, "PrinterName", printer);
            Color bgWas = wv.DefaultBackgroundColor;
            try { wv.DefaultBackgroundColor = Color.White; } catch { }
            CoreWebView2PrintStatus st;
            try { st = await wv.CoreWebView2.PrintAsync(ps); }
            finally { try { wv.DefaultBackgroundColor = bgWas; } catch { } }
            result = st == CoreWebView2PrintStatus.Succeeded ? "ok" : (st == CoreWebView2PrintStatus.PrinterUnavailable ? "err:Drukarka niedostępna" : "err:Błąd drukowania (" + st + ")");
        }
        catch (Exception ex) { result = "err:" + ex.Message; }
        try { wv.CoreWebView2.PostWebMessageAsString("printed:" + id + ":" + result); } catch { }
    }

    // ---------- przełączenie do okna (gdy ktoś uruchomi program drugi raz) ----------
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    public void BringToFrontNow()
    {
        try
        {
            if (WindowState == FormWindowState.Minimized) ShowWindow(Handle, 9);
            TopMost = true; Activate(); SetForegroundWindow(Handle); TopMost = false;
        }
        catch { }
    }

    // ---------- czerwona migająca nakładka na ikonie paska zadań (pilne) ----------
    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITaskbarList3
    {
        void HrInit(); void AddTab(IntPtr h); void DeleteTab(IntPtr h); void ActivateTab(IntPtr h); void SetActiveAlt(IntPtr h);
        void MarkFullscreenWindow(IntPtr h, [MarshalAs(UnmanagedType.Bool)] bool f);
        void SetProgressValue(IntPtr h, ulong done, ulong total); void SetProgressState(IntPtr h, int flags);
        void RegisterTab(IntPtr tab, IntPtr main); void UnregisterTab(IntPtr tab); void SetTabOrder(IntPtr tab, IntPtr before);
        void SetTabActive(IntPtr tab, IntPtr main, uint r); void ThumbBarAddButtons(IntPtr h, uint n, IntPtr b); void ThumbBarUpdateButtons(IntPtr h, uint n, IntPtr b);
        void ThumbBarSetImageList(IntPtr h, IntPtr il);
        void SetOverlayIcon(IntPtr h, IntPtr icon, [MarshalAs(UnmanagedType.LPWStr)] string desc);
    }
    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)] class TaskbarListCls { }
    [StructLayout(LayoutKind.Sequential)] struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }
    [DllImport("user32.dll")] static extern bool FlashWindowEx(ref FLASHWINFO fi);
    ITaskbarList3 tbl; Icon redIcon; System.Windows.Forms.Timer blink; bool blinkOn; int urgentN;
    void SetUrgent(int n)
    {
        urgentN = n;
        try
        {
            if (tbl == null) { tbl = (ITaskbarList3)new TaskbarListCls(); tbl.HrInit(); }
            if (redIcon == null)
            {
                Bitmap bmp = new Bitmap(32, 32);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.FillEllipse(new SolidBrush(Color.FromArgb(239, 68, 68)), 1, 1, 30, 30);
                    g.DrawEllipse(new Pen(Color.White, 2), 1, 1, 30, 30);
                    using (Font f = new Font("Segoe UI", 17, FontStyle.Bold, GraphicsUnit.Pixel))
                    { StringFormat sf = new StringFormat(); sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center; g.DrawString("!", f, Brushes.White, new RectangleF(0, 0, 32, 33), sf); }
                }
                redIcon = Icon.FromHandle(bmp.GetHicon());
            }
            if (blink == null) { blink = new System.Windows.Forms.Timer(); blink.Interval = 700; blink.Tick += delegate { blinkOn = !blinkOn; try { tbl.SetOverlayIcon(Handle, blinkOn ? redIcon.Handle : IntPtr.Zero, blinkOn ? "Pilne" : ""); } catch { } }; }
            if (n > 0)
            {
                if (!blink.Enabled) { blinkOn = true; tbl.SetOverlayIcon(Handle, redIcon.Handle, n + " pilnych"); blink.Start(); }
                if (!ContainsFocus) { FLASHWINFO fi = new FLASHWINFO(); fi.cbSize = (uint)Marshal.SizeOf(typeof(FLASHWINFO)); fi.hwnd = Handle; fi.dwFlags = 2 | 12; fi.uCount = 0; fi.dwTimeout = 0; FlashWindowEx(ref fi); }
            }
            else
            {
                blink.Stop(); blinkOn = false; tbl.SetOverlayIcon(Handle, IntPtr.Zero, "");
                FLASHWINFO fi = new FLASHWINFO(); fi.cbSize = (uint)Marshal.SizeOf(typeof(FLASHWINFO)); fi.hwnd = Handle; fi.dwFlags = 0; FlashWindowEx(ref fi);
            }
        }
        catch { }
    }
}
#endif

// Okienko „proszę czekać” w stylu aplikacji (np. instalacja WebView2)
class StyledWait : Form
{
    public static void Run(string head, string text, ThreadStart work)
    {
        try { Application.EnableVisualStyles(); } catch { }
        using (StyledWait f = new StyledWait(head, text))
        {
            Thread t = new Thread(delegate () { try { work(); } finally { try { f.BeginInvoke((MethodInvoker)delegate { f.Close(); }); } catch { } } });
            t.IsBackground = true;
            f.Shown += delegate { t.Start(); };
            Application.Run(f);
            t.Join(1000);
        }
    }
    StyledWait(string head, string text)
    {
        Text = "Zlecenia SMT"; FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.CenterScreen; ShowInTaskbar = true; TopMost = true;
        BackColor = Color.FromArgb(15, 23, 42); ForeColor = Color.FromArgb(226, 232, 240); Size = new Size(460, 170); Font = new Font("Segoe UI", 10f);
        try { Icon = Program.AppIcon(); } catch { }
        Panel bar = new Panel(); bar.Dock = DockStyle.Top; bar.Height = 4; bar.BackColor = Color.FromArgb(59, 130, 246); Controls.Add(bar);
        Label h = new Label(); h.Text = head; h.Font = new Font("Segoe UI Semibold", 13f, FontStyle.Bold); h.ForeColor = Color.White; h.AutoSize = false; h.Location = new Point(24, 24); h.Size = new Size(412, 30); Controls.Add(h);
        Label t = new Label(); t.Text = text; t.ForeColor = Color.FromArgb(148, 163, 184); t.AutoSize = false; t.Location = new Point(24, 58); t.Size = new Size(412, 48); Controls.Add(t);
        ProgressBar pb = new ProgressBar(); pb.Style = ProgressBarStyle.Marquee; pb.MarqueeAnimationSpeed = 25; pb.Location = new Point(24, 118); pb.Size = new Size(412, 8); Controls.Add(pb);
        Paint += delegate (object s, PaintEventArgs e) { using (Pen p = new Pen(Color.FromArgb(51, 65, 85))) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1); };
    }
}

// Okienko komunikatu w stylu aplikacji (zamiast szarego okna Windows)
class StyledBox : Form
{
    public static void Show(string title, string head, string text)
    {
        try { Application.EnableVisualStyles(); } catch { }
        using (StyledBox f = new StyledBox(title, head, text)) f.ShowDialog();
    }
    Point drag;
    StyledBox(string title, string head, string text)
    {
        Text = title; FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.CenterScreen; ShowInTaskbar = true; TopMost = true;
        BackColor = Color.FromArgb(15, 23, 42); ForeColor = Color.FromArgb(226, 232, 240);
        Size = new Size(460, 210); Font = new Font("Segoe UI", 10f);
        try { Icon = Program.AppIcon(); } catch { }
        Panel bar = new Panel(); bar.Dock = DockStyle.Top; bar.Height = 4; bar.BackColor = Color.FromArgb(59, 130, 246); Controls.Add(bar);
        PictureBox ic = new PictureBox(); ic.Location = new Point(24, 30); ic.Size = new Size(44, 44); ic.SizeMode = PictureBoxSizeMode.Zoom;
        try { ic.Image = Program.AppIcon().ToBitmap(); } catch { }
        Controls.Add(ic);
        Label h = new Label(); h.Text = head; h.Font = new Font("Segoe UI Semibold", 13f, FontStyle.Bold); h.ForeColor = Color.White; h.AutoSize = false; h.Location = new Point(84, 28); h.Size = new Size(350, 52); Controls.Add(h);
        Label t = new Label(); t.Text = text; t.ForeColor = Color.FromArgb(148, 163, 184); t.AutoSize = false; t.Location = new Point(84, 82); t.Size = new Size(350, 58); Controls.Add(t);
        Button ok = new Button(); ok.Text = "OK"; ok.FlatStyle = FlatStyle.Flat; ok.FlatAppearance.BorderSize = 0; ok.BackColor = Color.FromArgb(59, 130, 246); ok.ForeColor = Color.White;
        ok.Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold); ok.Size = new Size(110, 38); ok.Location = new Point(Width - 134, Height - 58); ok.Cursor = Cursors.Hand;
        ok.Click += delegate { Close(); }; Controls.Add(ok); AcceptButton = ok; CancelButton = ok;
        MouseDown += delegate (object s, MouseEventArgs e) { drag = e.Location; };
        MouseMove += delegate (object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Location = new Point(Location.X + e.X - drag.X, Location.Y + e.Y - drag.Y); };
        Paint += delegate (object s, PaintEventArgs e) { using (Pen p = new Pen(Color.FromArgb(51, 65, 85))) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1); };
    }
}

// skrót .lnk (IShellLink) – do skrótu w menu Start z AppUserModelID
[ComImport, Guid("00021401-0000-0000-C000-000000000046")]
class ShellLinkCo { }
[ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellLinkW
{
    void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
    void GetIDList(out IntPtr ppidl);
    void SetIDList(IntPtr pidl);
    void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
    void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
    void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
    void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
    void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
    void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
    void GetHotkey(out short pwHotkey);
    void SetHotkey(short wHotkey);
    void GetShowCmd(out int piShowCmd);
    void SetShowCmd(int iShowCmd);
    void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
    void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
    void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
    void Resolve(IntPtr hwnd, uint fFlags);
    void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
}
[ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPersistFile
{
    void GetClassID(out Guid pClassID);
    [PreserveSig] int IsDirty();
    void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
    void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
    void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
    void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
}

// interfejs właściwości okna (ikona i nazwa programu na pasku zadań)
[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPropertyStore
{
    [PreserveSig] int GetCount(out uint c);
    [PreserveSig] int GetAt(uint i, out PropertyKey k);
    [PreserveSig] int GetValue(ref PropertyKey k, [Out] PropVariant v);
    [PreserveSig] int SetValue(ref PropertyKey k, [In] PropVariant v);
    [PreserveSig] int Commit();
}
[StructLayout(LayoutKind.Sequential, Pack = 4)]
struct PropertyKey { public Guid fmtid; public uint pid; }
[StructLayout(LayoutKind.Sequential)]
class PropVariant { public ushort vt; public ushort r1; public ushort r2; public ushort r3; public IntPtr p; public IntPtr p2; }
