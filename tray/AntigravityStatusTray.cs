using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace WinRustAntigravityStatus
{
    internal static class Native
    {
        public const int WM_APP = 0x8000;
        public const int WM_TRAY = WM_APP + 1;
        public const int WM_MOUSEMOVE = 0x0200;
        public const int WM_LBUTTONUP = 0x0202;
        public const int WM_RBUTTONUP = 0x0205;
        public const int WM_CONTEXTMENU = 0x007B;
        public const int NIN_SELECT = 0x0400;
        public const int NIN_POPUPOPEN = 0x0406;
        public const int NIN_POPUPCLOSE = 0x0407;

        public const uint NIM_ADD = 0x00000000;
        public const uint NIM_MODIFY = 0x00000001;
        public const uint NIM_DELETE = 0x00000002;
        public const uint NIM_SETVERSION = 0x00000004;

        public const uint NIF_MESSAGE = 0x00000001;
        public const uint NIF_ICON = 0x00000002;
        public const uint NIF_TIP = 0x00000004;
        // Do NOT set NIF_SHOWTIP (0x80) so WinRust topbar sends NIN_POPUPOPEN / NIN_POPUPCLOSE.

        public const int WS_EX_TOPMOST = 0x00000008;
        public const int WS_EX_TOOLWINDOW = 0x00000080;

        public const int SW_RESTORE = 9;
        public const int SW_SHOW = 5;

        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWCP_ROUND = 2;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct NOTIFYICONDATAW
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;
            public uint uVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint RegisterWindowMessageW(string lpString);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextLengthW(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        public const int VK_LBUTTON = 0x01;

        [DllImport("user32.dll")]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("powrprof.dll")]
        public static extern bool IsPwrHibernateAllowed();
    }

    internal sealed class SessionItem
    {
        public string Key;
        public string Id;
        public string State;
        public string ToolDetail;
        public string Workspace;
        public string Cwd;
        public string Prompt;
        public string Model;
        public long StartedAt;
        public long StateChangedAt;
        public long UpdatedAt;
        public long LastEventAt;

        public bool IsQuiet()
        {
            return State == "idle" || State == "stopped" || State == "error";
        }

        public int SortPriority()
        {
            if (State == "waiting") return 0;
            if (State == "background") return 2;
            if (State == "error" || State == "stopped") return 3;
            if (State == "idle") return 4;
            return 1;
        }
    }

    internal sealed class StatusSnapshot
    {
        public string Prefix;
        public double IdleMinutes;
        public int PillXOffset;
        public string Summary;
        public string AggregateKind;
        public List<SessionItem> Sessions;

        public StatusSnapshot()
        {
            Prefix = "Antigravity";
            IdleMinutes = 5.0;
            PillXOffset = 0;
            Summary = "";
            AggregateKind = "empty";
            Sessions = new List<SessionItem>();
        }
    }

    internal static class StateReader
    {
        private const long BusyMaxSilenceSec = 1800;

        public static long NowUnix()
        {
            TimeSpan span = DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return (long)Math.Floor(span.TotalSeconds);
        }

        public static string DefaultIniPath()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "WinRust", "mods", "settings", "antigravity-status.ini");
        }

        public static StatusSnapshot Read(string explicitStateDir, string iniPath)
        {
            StatusSnapshot snap = new StatusSnapshot();
            long nowSec = NowUnix();

            Dictionary<string, string> iniMap = ParseIni(iniPath);
            string rawPrefix;
            if (iniMap.TryGetValue("prefix", out rawPrefix))
            {
                string clean = Sanitize(rawPrefix);
                if (clean.Length > 0)
                {
                    snap.Prefix = clean.Length > 16 ? clean.Substring(0, 16) : clean;
                }
            }

            string rawIdle;
            if (iniMap.TryGetValue("idle_minutes", out rawIdle))
            {
                double parsed;
                if (double.TryParse(rawIdle.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out parsed) && parsed > 0)
                {
                    if (parsed < 0.5) parsed = 0.5;
                    if (parsed > 120.0) parsed = 120.0;
                    snap.IdleMinutes = parsed;
                }
            }

            string rawOffset;
            if (iniMap.TryGetValue("pill_x_offset", out rawOffset))
            {
                int parsedOff;
                if (int.TryParse(rawOffset.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out parsedOff))
                {
                    if (parsedOff < -800) parsedOff = -800;
                    if (parsedOff > 800) parsedOff = 800;
                    snap.PillXOffset = parsedOff;
                }
            }

            long idleMaxSec = (long)Math.Round(snap.IdleMinutes * 60.0);
            string stateFile = PickNewestStateFile(explicitStateDir);
            List<SessionItem> items = new List<SessionItem>();

            if (!string.IsNullOrEmpty(stateFile))
            {
                items = ReadFromStateJson(stateFile);
            }

            if (items.Count == 0 && string.IsNullOrEmpty(stateFile))
            {
                items = ReadFromIniFallback(iniMap);
            }

            for (int i = 0; i < items.Count; i++)
            {
                SessionItem s = items[i];
                long lastRef = s.LastEventAt > 0 ? s.LastEventAt : s.UpdatedAt;
                long age = nowSec - lastRef;
                bool expired = s.IsQuiet() ? (age >= idleMaxSec) : (age >= BusyMaxSilenceSec);
                if (!expired)
                {
                    snap.Sessions.Add(s);
                }
            }

            snap.Sessions.Sort(delegate(SessionItem a, SessionItem b)
            {
                int pa = a.SortPriority();
                int pb = b.SortPriority();
                if (pa != pb) return pa.CompareTo(pb);
                long ta = a.LastEventAt > 0 ? a.LastEventAt : a.UpdatedAt;
                long tb = b.LastEventAt > 0 ? b.LastEventAt : b.UpdatedAt;
                return tb.CompareTo(ta);
            });

            ComputeAggregate(snap);
            return snap;
        }

        private static void ComputeAggregate(StatusSnapshot snap)
        {
            if (snap.Sessions.Count == 0)
            {
                if (WindowHelper.IsAntigravityProcessRunning())
                {
                    snap.AggregateKind = "idle";
                    snap.Summary = snap.Prefix + " · idle";
                }
                else
                {
                    snap.AggregateKind = "empty";
                    snap.Summary = snap.Prefix + " · aktif oturum yok";
                }
                return;
            }

            bool hasWaiting = false;
            bool hasBusy = false;
            bool hasIdle = false;
            bool hasError = false;
            int busyCount = 0;
            int waitCount = 0;
            string singleBusyState = "";

            for (int i = 0; i < snap.Sessions.Count; i++)
            {
                SessionItem s = snap.Sessions[i];
                if (s.State == "waiting")
                {
                    hasWaiting = true;
                    waitCount++;
                }
                if (!s.IsQuiet())
                {
                    hasBusy = true;
                    busyCount++;
                    singleBusyState = s.State;
                }
                if (s.State == "idle") hasIdle = true;
                if (s.State == "error") hasError = true;
            }

            if (hasWaiting) snap.AggregateKind = "waiting";
            else if (hasBusy) snap.AggregateKind = "busy";
            else if (hasIdle) snap.AggregateKind = "idle";
            else if (hasError) snap.AggregateKind = "error";
            else snap.AggregateKind = "stopped";

            if (snap.Sessions.Count == 1)
            {
                snap.Summary = snap.Prefix + " · " + snap.Sessions[0].State;
            }
            else if (busyCount == 0)
            {
                snap.Summary = string.Format("{0} ×{1} · boşta", snap.Prefix, snap.Sessions.Count);
            }
            else if (busyCount == 1)
            {
                snap.Summary = string.Format("{0} ×{1} · {2}", snap.Prefix, snap.Sessions.Count, singleBusyState);
            }
            else if (waitCount == busyCount)
            {
                snap.Summary = string.Format("{0} ×{1} · {2} bekliyor", snap.Prefix, snap.Sessions.Count, waitCount);
            }
            else
            {
                snap.Summary = string.Format("{0} ×{1} · {2} çalışıyor", snap.Prefix, snap.Sessions.Count, busyCount);
            }
        }

        private static string PickNewestStateFile(string explicitStateDir)
        {
            List<string> candidates = new List<string>();
            if (!string.IsNullOrEmpty(explicitStateDir))
            {
                candidates.Add(Path.Combine(explicitStateDir, "state.json"));
            }
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(userProfile))
            {
                candidates.Add(Path.Combine(userProfile, ".gemini", "antigravity", "plugin_data", "winrust-antigravity-status", "state.json"));
            }
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localAppData))
            {
                candidates.Add(Path.Combine(localAppData, "winrust-antigravity-status", "state.json"));
            }

            string best = null;
            DateTime bestTime = DateTime.MinValue;
            for (int i = 0; i < candidates.Count; i++)
            {
                string path = candidates[i];
                try
                {
                    if (File.Exists(path))
                    {
                        DateTime mt = File.GetLastWriteTimeUtc(path);
                        if (best == null || mt > bestTime)
                        {
                            best = path;
                            bestTime = mt;
                        }
                    }
                }
                catch { }
            }
            return best;
        }

        private static Dictionary<string, string> ParseIni(string iniPath)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(iniPath)) return map;
            try
            {
                if (!File.Exists(iniPath)) return map;
                string text = ReadSharedText(iniPath);
                string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim().TrimStart('\uFEFF');
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    int eq = line.IndexOf('=');
                    if (eq > 0)
                    {
                        string k = line.Substring(0, eq).Trim();
                        string v = line.Substring(eq + 1).Trim();
                        if (map.ContainsKey(k)) map[k] = v;
                        else map.Add(k, v);
                    }
                }
            }
            catch { }
            return map;
        }

        private static List<SessionItem> ReadFromStateJson(string stateFile)
        {
            List<SessionItem> list = new List<SessionItem>();
            try
            {
                string json = ReadSharedText(stateFile);
                if (string.IsNullOrEmpty(json)) return list;
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = 2 * 1024 * 1024;
                Dictionary<string, object> root = ser.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null) return list;

                object sessionsObj;
                if (!root.TryGetValue("sessions", out sessionsObj)) return list;
                Dictionary<string, object> sessions = sessionsObj as Dictionary<string, object>;
                if (sessions == null) return list;

                foreach (KeyValuePair<string, object> kv in sessions)
                {
                    Dictionary<string, object> d = kv.Value as Dictionary<string, object>;
                    if (d == null) continue;

                    SessionItem item = new SessionItem();
                    item.Key = kv.Key;
                    item.Id = GetString(d, "id", kv.Key);
                    item.State = Sanitize(GetString(d, "state", "idle"));
                    item.ToolDetail = Sanitize(GetString(d, "toolDetail", ""));
                    item.Workspace = Sanitize(GetString(d, "workspace", ""));
                    item.Cwd = Sanitize(GetString(d, "cwd", ""));
                    item.Prompt = Sanitize(GetString(d, "prompt", ""));
                    item.Model = Sanitize(GetString(d, "model", ""));
                    item.StartedAt = GetLong(d, "startedAt", 0);
                    item.StateChangedAt = GetLong(d, "stateChangedAt", 0);
                    item.UpdatedAt = GetLong(d, "updatedAt", 0);
                    item.LastEventAt = GetLong(d, "lastEventAt", item.UpdatedAt);
                    list.Add(item);
                }
            }
            catch { }
            return list;
        }

        private static List<SessionItem> ReadFromIniFallback(Dictionary<string, string> iniMap)
        {
            List<SessionItem> list = new List<SessionItem>();
            foreach (KeyValuePair<string, string> kv in iniMap)
            {
                if (!kv.Key.StartsWith("s.")) continue;
                string[] parts = kv.Value.Split('|');
                if (parts.Length == 0) continue;
                SessionItem item = new SessionItem();
                item.Key = kv.Key.Substring(2);
                item.Id = item.Key;
                item.State = Sanitize(parts[0]);
                item.ToolDetail = "";
                item.Workspace = "";
                item.Cwd = "";
                item.Prompt = "";
                item.Model = "";
                long ts = 0;
                if (parts.Length > 1) long.TryParse(parts[1], out ts);
                item.UpdatedAt = ts;
                item.LastEventAt = ts;
                item.StateChangedAt = ts;
                list.Add(item);
            }
            return list;
        }

        private static string ReadSharedText(string path)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true))
            {
                return sr.ReadToEnd();
            }
        }

        private static string GetString(Dictionary<string, object> dict, string key, string fallback)
        {
            object val;
            if (dict.TryGetValue(key, out val) && val != null)
            {
                return val.ToString();
            }
            return fallback;
        }

        private static long GetLong(Dictionary<string, object> dict, string key, long fallback)
        {
            object val;
            if (dict.TryGetValue(key, out val) && val != null)
            {
                try
                {
                    return Convert.ToInt64(val, System.Globalization.CultureInfo.InvariantCulture);
                }
                catch { }
            }
            return fallback;
        }

        public static string Sanitize(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            StringBuilder sb = new StringBuilder(input.Length);
            bool prevSpace = false;
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c < 0x20 || c == 0x7F)
                {
                    if (!prevSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                    continue;
                }
                if (c == ' ')
                {
                    if (!prevSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                }
                else
                {
                    sb.Append(c);
                    prevSpace = false;
                }
            }
            return sb.ToString().Trim();
        }
    }

    internal static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(20, 24, 33);
        public static readonly Color Card = Color.FromArgb(27, 33, 46);
        public static readonly Color CardHover = Color.FromArgb(35, 43, 60);
        public static readonly Color Border = Color.FromArgb(47, 57, 77);
        public static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
        public static readonly Color TextSecondary = Color.FromArgb(148, 163, 184);
        public static readonly Color TextMuted = Color.FromArgb(100, 116, 139);
        public static readonly Color ButtonBg = Color.FromArgb(30, 37, 52);
        public static readonly Color ButtonHover = Color.FromArgb(43, 52, 72);

        public static readonly Color Cyan = Color.FromArgb(56, 189, 248);
        public static readonly Color Amber = Color.FromArgb(251, 191, 36);
        public static readonly Color Emerald = Color.FromArgb(52, 211, 153);
        public static readonly Color Rose = Color.FromArgb(248, 113, 113);
        public static readonly Color Slate = Color.FromArgb(148, 163, 184);

        public static Color ColorForKind(string kind)
        {
            if (kind == "waiting") return Amber;
            if (kind == "busy") return Cyan;
            if (kind == "idle") return Emerald;
            if (kind == "error") return Rose;
            return Slate;
        }

        public static Color ColorForState(string state)
        {
            if (state == "waiting") return Amber;
            if (state == "idle") return Emerald;
            if (state == "error") return Rose;
            if (state == "stopped") return Slate;
            return Cyan;
        }

        public static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = radius * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal static class IconRenderer
    {
        public static IntPtr CreateIcon(string aggregateKind)
        {
            Color dotColor = Theme.ColorForKind(aggregateKind);
            using (Bitmap bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                using (GraphicsPath bgPath = Theme.RoundedRect(new Rectangle(1, 1, 29, 29), 8))
                using (SolidBrush bgBrush = new SolidBrush(Color.FromArgb(24, 28, 38)))
                using (Pen borderPen = new Pen(Color.FromArgb(51, 65, 85), 1.5f))
                {
                    g.FillPath(bgBrush, bgPath);
                    g.DrawPath(borderPen, bgPath);
                }

                // Crisp geometric "A" / delta mark
                using (Pen aPen = new Pen(Color.FromArgb(241, 245, 249), 2.8f))
                {
                    aPen.StartCap = LineCap.Round;
                    aPen.EndCap = LineCap.Round;
                    aPen.LineJoin = LineJoin.Round;
                    g.DrawLine(aPen, 15.5f, 7.5f, 8.5f, 22.5f);
                    g.DrawLine(aPen, 15.5f, 7.5f, 22.5f, 22.5f);
                    g.DrawLine(aPen, 11.4f, 17.5f, 19.6f, 17.5f);
                }

                // Aggregate status badge dot
                using (SolidBrush ringBrush = new SolidBrush(Color.FromArgb(20, 24, 33)))
                using (SolidBrush dotBrush = new SolidBrush(dotColor))
                {
                    g.FillEllipse(ringBrush, 19, 19, 12, 12);
                    g.FillEllipse(dotBrush, 21, 21, 8, 8);
                }

                return bmp.GetHicon();
            }
        }
    }

    internal static class WindowHelper
    {
        public static bool IsAntigravityProcessRunning()
        {
            string[] names = new string[] { "Antigravity", "language_server", "agy" };
            for (int i = 0; i < names.Length; i++)
            {
                try
                {
                    Process[] procs = Process.GetProcessesByName(names[i]);
                    bool found = procs.Length > 0;
                    for (int j = 0; j < procs.Length; j++) procs[j].Dispose();
                    if (found) return true;
                }
                catch { }
            }
            return false;
        }

        public static void FocusAntigravity(string workspaceHint)
        {
            HashSet<uint> agyPids = new HashSet<uint>();
            try
            {
                Process[] procs = Process.GetProcessesByName("Antigravity");
                for (int i = 0; i < procs.Length; i++)
                {
                    try { agyPids.Add((uint)procs[i].Id); } catch { }
                    procs[i].Dispose();
                }
            }
            catch { }

            if (agyPids.Count == 0) return;

            IntPtr matched = IntPtr.Zero;
            IntPtr firstVisible = IntPtr.Zero;
            string hint = string.IsNullOrEmpty(workspaceHint) ? "" : workspaceHint.ToLowerInvariant();

            Native.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!Native.IsWindowVisible(hWnd)) return true;
                uint pid;
                Native.GetWindowThreadProcessId(hWnd, out pid);
                if (!agyPids.Contains(pid)) return true;

                int len = Native.GetWindowTextLengthW(hWnd);
                if (len <= 0) return true;

                StringBuilder sb = new StringBuilder(len + 1);
                Native.GetWindowTextW(hWnd, sb, sb.Capacity);
                string title = sb.ToString();
                if (string.IsNullOrEmpty(title.Trim())) return true;

                if (firstVisible == IntPtr.Zero) firstVisible = hWnd;
                if (hint.Length > 0 && title.ToLowerInvariant().Contains(hint))
                {
                    matched = hWnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            IntPtr target = matched != IntPtr.Zero ? matched : firstVisible;
            if (target != IntPtr.Zero)
            {
                if (Native.IsIconic(target))
                {
                    Native.ShowWindow(target, Native.SW_RESTORE);
                }
                else
                {
                    Native.ShowWindow(target, Native.SW_SHOW);
                }
                Native.SetForegroundWindow(target);
            }
        }
    }

    internal sealed class BarPillTracker
    {
        private readonly string _widgetsPath;
        private readonly string _appDataDir;
        private DateTime _lastWidgetsMtime = DateTime.MinValue;
        private List<string> _cachedLines = new List<string>();
        private float _scale = 1.0f;

        public BarPillTracker()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _widgetsPath = Path.Combine(localAppData, "WinRust", "widgets.txt");
            _appDataDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            RefreshScale();
        }

        private void RefreshScale()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    if (g.DpiX > 0) _scale = g.DpiX / 96.0f;
                }
            }
            catch
            {
                _scale = 1.0f;
            }
        }

        private int Sc(int v)
        {
            return (int)(v * _scale);
        }

        private bool ReadOptFlag(string fileName)
        {
            try
            {
                string p = Path.Combine(_appDataDir, fileName);
                if (!File.Exists(p)) return false;
                string txt = File.ReadAllText(p, Encoding.UTF8).Trim();
                return txt == "1" || string.Equals(txt, "true", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private int ReadOptInt(string fileName, int fallback)
        {
            try
            {
                string p = Path.Combine(_appDataDir, fileName);
                if (!File.Exists(p)) return fallback;
                string txt = File.ReadAllText(p, Encoding.UTF8).Trim();
                int v;
                if (int.TryParse(txt, out v)) return v;
            }
            catch { }
            return fallback;
        }

        private List<string> ReadWidgetsLines()
        {
            try
            {
                if (!File.Exists(_widgetsPath))
                {
                    _cachedLines = new List<string>();
                    _lastWidgetsMtime = DateTime.MinValue;
                    return _cachedLines;
                }
                DateTime mt = File.GetLastWriteTimeUtc(_widgetsPath);
                if (mt != _lastWidgetsMtime)
                {
                    _lastWidgetsMtime = mt;
                    List<string> next = new List<string>();
                    string text;
                    using (FileStream fs = new FileStream(_widgetsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true))
                    {
                        text = sr.ReadToEnd();
                    }
                    string[] rawLines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < rawLines.Length && next.Count < 6; i++)
                    {
                        string t = rawLines[i].Trim();
                        if (t.Length == 0) continue;
                        if (t.Length > 40) t = t.Substring(0, 40);
                        next.Add(t);
                    }
                    _cachedLines = next;
                }
            }
            catch { }
            return _cachedLines;
        }

        private static Size MeasureBarText(string text, Font font)
        {
            TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            return TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue), flags);
        }

        private Rectangle GetBarStrip(out bool isBottom)
        {
            Screen primary = Screen.PrimaryScreen;
            Rectangle b = primary.Bounds;
            Rectangle wa = primary.WorkingArea;
            if (wa.Bottom < b.Bottom)
            {
                isBottom = true;
                return new Rectangle(b.Left, wa.Bottom, b.Width, b.Bottom - wa.Bottom);
            }
            if (wa.Top > b.Top)
            {
                isBottom = false;
                return new Rectangle(b.Left, b.Top, b.Width, wa.Top - b.Top);
            }
            isBottom = true;
            int bh = Sc(48);
            return new Rectangle(b.Left, b.Bottom - bh, b.Width, bh);
        }

        private static bool CanHibernate()
        {
            try
            {
                return Native.IsPwrHibernateAllowed();
            }
            catch
            {
                return false;
            }
        }

        private void GetPowerLayout(out int powerCount, out int powerW)
        {
            bool noPower = ReadOptFlag("topbar-no-power.txt");
            bool keyboard = ReadOptFlag("topbar-keyboard.txt");
            bool noBarHib = ReadOptFlag("topbar-no-bar-hibernate.txt");
            powerCount = (keyboard ? 1 : 0) + (!noPower ? (2 + (!noBarHib && CanHibernate() ? 1 : 0)) : 0);
            powerW = powerCount > 0 ? (Sc(4) + powerCount * Sc(32)) : 0;
        }

        public Rectangle GetPillRect(string prefix, int pillXOffset)
        {
            List<string> lines = ReadWidgetsLines();
            if (lines.Count == 0) return Rectangle.Empty;

            string matchPrefix = string.IsNullOrEmpty(prefix) ? "Antigravity" : prefix;
            int targetIdx = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].StartsWith(matchPrefix + " ", StringComparison.Ordinal) || lines[i] == matchPrefix)
                {
                    targetIdx = i;
                    break;
                }
            }
            if (targetIdx < 0) return Rectangle.Empty;

            RefreshScale();
            bool isBottom;
            Rectangle bar = GetBarStrip(out isBottom);

            bool noClock = ReadOptFlag("topbar-no-clock.txt");
            bool noLang = ReadOptFlag("topbar-no-lang.txt");
            bool noNet = ReadOptFlag("topbar-no-network.txt");
            bool noSound = ReadOptFlag("topbar-no-sound.txt");
            int fontPct = ReadOptInt("topbar-font-pct.txt", 0);
            if (fontPct <= 0) fontPct = 100;

            float txtPx = Math.Max(1.0f, (float)Math.Round(((13 * fontPct) / 100) * _scale));
            float smallPx = Math.Max(1.0f, (float)Math.Round(((12 * fontPct) / 100) * _scale));

            int pad = Sc(6);
            int end = bar.Right - pad;

            using (Font fBold = new Font("Segoe UI", txtPx, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fSmall = new Font("Segoe UI", smallPx, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                int clockW = 0;
                if (!noClock)
                {
                    string tm = DateTime.Now.ToString("HH:mm");
                    string dt = DateTime.Now.ToShortDateString();
                    int tw = MeasureBarText(tm, fBold).Width;
                    int dw = MeasureBarText(dt, fSmall).Width;
                    clockW = Math.Max(Math.Max(tw, dw) + 2 * Sc(6), Sc(72));
                }
                int clockLeft = end - clockW;

                int powerCount;
                int powerW;
                GetPowerLayout(out powerCount, out powerW);
                int powerLeft = clockLeft - powerW;

                int langSlot = noLang ? 0 : 42;
                int wifiSlot = noNet ? 0 : 32;
                int volSlot = noSound ? 0 : 22;
                bool hasBattery = (SystemInformation.PowerStatus.BatteryChargeStatus != BatteryChargeStatus.NoSystemBattery);
                int batSlot = hasBattery ? 70 : 0;
                int pill = wifiSlot + volSlot + batSlot;
                int sysW = Sc(langSlot + (pill > 0 ? pill + 2 : 0));
                int sysLeft = powerLeft - Sc(4) - sysW;

                int cell = Math.Max(1, MeasureBarText("0", fSmall).Width);
                int[] slotW = new int[lines.Count];
                int totalWidW = Sc(4);
                for (int i = 0; i < lines.Count; i++)
                {
                    int want = MeasureBarText(lines[i], fSmall).Width + 2 * Sc(10);
                    int w = ((want + cell - 1) / cell) * cell;
                    slotW[i] = w;
                    totalWidW += w + Sc(4);
                }

                int widLeft = sysLeft - totalWidW;
                int pillX = widLeft + Sc(4);
                for (int k = 0; k < targetIdx; k++)
                {
                    pillX += slotW[k] + Sc(4);
                }
                pillX += Sc(pillXOffset);
                int pillW = slotW[targetIdx];

                return new Rectangle(pillX - Sc(6), bar.Top, pillW + Sc(12), bar.Height);
            }
        }

        public static bool IsFullscreenForeground()
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;

            StringBuilder cls = new StringBuilder(64);
            Native.GetClassNameW(fg, cls, cls.Capacity);
            string clsName = cls.ToString();
            if (clsName == "Shell_TrayWnd" || clsName == "Progman" || clsName == "WorkerW" || clsName == "topbar")
            {
                return false;
            }

            Native.RECT r;
            if (!Native.GetWindowRect(fg, out r)) return false;
            Screen scr = Screen.FromHandle(fg);
            Rectangle sb = scr.Bounds;
            return r.Left <= sb.Left && r.Top <= sb.Top && r.Right >= sb.Right && r.Bottom >= sb.Bottom;
        }

        public string DescribeDebug(string prefix, int pillXOffset)
        {
            RefreshScale();
            Screen primary = Screen.PrimaryScreen;
            List<string> lines = ReadWidgetsLines();
            int powerCount;
            int powerW;
            GetPowerLayout(out powerCount, out powerW);
            Rectangle rect = GetPillRect(prefix, pillXOffset);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(string.Format("DPI scale: {0:F2}", _scale));
            sb.AppendLine(string.Format("Primary Bounds: {0}", primary.Bounds));
            sb.AppendLine(string.Format("Primary WorkingArea: {0}", primary.WorkingArea));
            sb.AppendLine(string.Format("Prefix: '{0}', PillXOffset: {1}", prefix, pillXOffset));
            sb.AppendLine(string.Format("Power layout: powerCount={0}, powerW={1}", powerCount, powerW));
            sb.AppendLine(string.Format("widgets.txt lines ({0}):", lines.Count));
            for (int i = 0; i < lines.Count; i++)
            {
                sb.AppendLine(string.Format("  [{0}] {1}", i, lines[i]));
            }
            sb.AppendLine(string.Format("Computed pillRect: {0}", rect));
            return sb.ToString();
        }
    }

    internal sealed class StatusPopupForm : Form
    {
        private readonly string _explicitStateDir;
        private readonly string _iniPath;
        private readonly System.Windows.Forms.Timer _refreshTimer;
        private readonly System.Windows.Forms.Timer _hoverCloseTimer;
        private readonly Font _fontTitle;
        private readonly Font _fontSub;
        private readonly Font _fontBadge;
        private readonly Font _fontSmall;
        private readonly Font _fontBtn;

        private StatusSnapshot _snapshot;
        private bool _isPinned;
        private bool _isBarHover;
        private Point _lastAnchor;
        private Rectangle _lastAnchorRect;
        private int _scrollOffset;
        private int _hoveredRowIndex = -1;
        private int _hoveredBtnIndex = -1; // 0 = Antigravity, 1 = Ayarlar
        private List<Rectangle> _rowRects = new List<Rectangle>();
        private Rectangle _btnFocusRect = Rectangle.Empty;
        private Rectangle _btnSettingsRect = Rectangle.Empty;
        private float _dpiScale = 1.0f;

        private const int BaseWidth = 344;
        private const int BaseHeaderH = 44;
        private const int BaseRowH = 58;
        private const int BaseRowGap = 6;
        private const int BaseEmptyH = 54;
        private const int BaseFooterH = 42;
        private const int BasePad = 12;
        private const int MaxVisibleRows = 6;

        public StatusPopupForm(string explicitStateDir, string iniPath)
        {
            _explicitStateDir = explicitStateDir;
            _iniPath = iniPath;
            _snapshot = StateReader.Read(_explicitStateDir, _iniPath);

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            KeyPreview = true;
            BackColor = Theme.Bg;

            _fontTitle = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            _fontSub = new Font("Segoe UI", 8.5f, FontStyle.Regular);
            _fontBadge = new Font("Segoe UI", 7.8f, FontStyle.Bold);
            _fontSmall = new Font("Segoe UI", 7.8f, FontStyle.Regular);
            _fontBtn = new Font("Segoe UI", 8.2f, FontStyle.Regular);

            using (Graphics g = CreateGraphics())
            {
                _dpiScale = g.DpiX / 96.0f;
            }

            _refreshTimer = new System.Windows.Forms.Timer();
            _refreshTimer.Interval = 1000;
            _refreshTimer.Tick += delegate
            {
                if (Visible)
                {
                    RefreshDataAndLayout(false);
                }
            };

            _hoverCloseTimer = new System.Windows.Forms.Timer();
            _hoverCloseTimer.Interval = 260;
            _hoverCloseTimer.Tick += delegate
            {
                if (_isPinned || !Visible)
                {
                    _hoverCloseTimer.Stop();
                    return;
                }
                Point cur = Cursor.Position;
                Rectangle padded = Rectangle.Inflate(Bounds, Sc(8), Sc(8));
                if (!padded.Contains(cur) && !_lastAnchorRect.Contains(cur))
                {
                    _hoverCloseTimer.Stop();
                    HidePopup();
                }
            };

            ApplyWindowFrame();
            ResizeForSnapshot();
        }

        private int Sc(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return !_isPinned; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyWindowFrame();
        }

        private void ApplyWindowFrame()
        {
            if (!IsHandleCreated) return;
            try
            {
                int dark = 1;
                Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
                int corner = Native.DWMWCP_ROUND;
                Native.DwmSetWindowAttribute(Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, 4);
            }
            catch { }
        }

        public bool IsPinnedVisible
        {
            get { return Visible && _isPinned; }
        }

        public bool IsBarHoverVisible
        {
            get { return Visible && !_isPinned && _isBarHover; }
        }

        public void ShowHover(Point anchor)
        {
            if (_isPinned && Visible)
            {
                return;
            }
            _hoverCloseTimer.Stop();
            _isBarHover = false;
            _lastAnchor = anchor;
            _lastAnchorRect = new Rectangle(anchor.X - Sc(26), anchor.Y - Sc(26), Sc(52), Sc(52));
            _isPinned = false;
            RefreshDataAndLayout(true);
            if (!Visible)
            {
                Visible = true;
            }
            _refreshTimer.Start();
            _hoverCloseTimer.Start();
        }

        public void ShowHoverOnRect(Rectangle anchorRect)
        {
            if (_isPinned && Visible)
            {
                return;
            }
            _hoverCloseTimer.Stop();
            _isBarHover = true;
            _isPinned = false;
            _lastAnchor = new Point(anchorRect.X + anchorRect.Width / 2, anchorRect.Y + anchorRect.Height / 2);
            RefreshDataAndLayout(true);
            UpdateBridgeAnchorRect(anchorRect);
            if (!Visible)
            {
                Visible = true;
            }
            _refreshTimer.Start();
            _hoverCloseTimer.Start();
        }

        public void ScheduleHoverClose()
        {
            if (_isPinned || !Visible) return;
            _hoverCloseTimer.Start();
        }

        public void TogglePinned(Point anchor)
        {
            if (Visible && _isPinned)
            {
                HidePopup();
                return;
            }
            ShowPinned(anchor);
        }

        public void TogglePinnedOnRect(Rectangle anchorRect)
        {
            if (Visible && _isPinned)
            {
                HidePopup();
                return;
            }
            _hoverCloseTimer.Stop();
            _isBarHover = false;
            _isPinned = true;
            _lastAnchor = new Point(anchorRect.X + anchorRect.Width / 2, anchorRect.Y + anchorRect.Height / 2);
            RefreshDataAndLayout(true);
            UpdateBridgeAnchorRect(anchorRect);
            if (!Visible)
            {
                Show();
            }
            Activate();
            Native.SetForegroundWindow(Handle);
            _refreshTimer.Start();
        }

        public void ShowPinned(Point anchor)
        {
            _hoverCloseTimer.Stop();
            _isBarHover = false;
            _lastAnchor = anchor;
            _lastAnchorRect = new Rectangle(anchor.X - Sc(26), anchor.Y - Sc(26), Sc(52), Sc(52));
            _isPinned = true;
            RefreshDataAndLayout(true);
            if (!Visible)
            {
                Show();
            }
            Activate();
            Native.SetForegroundWindow(Handle);
            _refreshTimer.Start();
        }

        private void UpdateBridgeAnchorRect(Rectangle anchorRect)
        {
            int top = Math.Min(anchorRect.Top, Bottom);
            int bot = Math.Max(anchorRect.Bottom, Top);
            if (anchorRect.Top >= Bottom)
            {
                // Bottom bar: bridge from popup bottom down to bar bottom
                top = Bottom - Sc(4);
                bot = anchorRect.Bottom;
            }
            else if (anchorRect.Bottom <= Top)
            {
                // Top bar: bridge from bar top down to popup top
                top = anchorRect.Top;
                bot = Top + Sc(4);
            }
            _lastAnchorRect = new Rectangle(anchorRect.Left - Sc(6), top, anchorRect.Width + Sc(12), Math.Max(anchorRect.Height, bot - top));
        }

        public void HidePopup()
        {
            _isPinned = false;
            _isBarHover = false;
            _hoverCloseTimer.Stop();
            _refreshTimer.Stop();
            _hoveredRowIndex = -1;
            _hoveredBtnIndex = -1;
            if (Visible)
            {
                Visible = false;
            }
        }

        private void RefreshDataAndLayout(bool reposition)
        {
            _snapshot = StateReader.Read(_explicitStateDir, _iniPath);
            int maxOffset = Math.Max(0, _snapshot.Sessions.Count - MaxVisibleRows);
            if (_scrollOffset > maxOffset) _scrollOffset = maxOffset;
            if (_scrollOffset < 0) _scrollOffset = 0;

            int oldH = Height;
            ResizeForSnapshot();
            if (reposition || Height != oldH)
            {
                PositionNear(_lastAnchor);
            }
            Invalidate();
        }

        private void ResizeForSnapshot()
        {
            int w = Sc(BaseWidth);
            int pad = Sc(BasePad);
            int listH;
            if (_snapshot.Sessions.Count == 0)
            {
                listH = Sc(BaseEmptyH);
            }
            else
            {
                int visibleCount = Math.Min(MaxVisibleRows, _snapshot.Sessions.Count);
                listH = visibleCount * Sc(BaseRowH) + Math.Max(0, visibleCount - 1) * Sc(BaseRowGap);
            }
            int h = Sc(BaseHeaderH) + listH + Sc(BaseFooterH) + pad;
            Size = new Size(w, h);
        }

        private void PositionNear(Point anchor)
        {
            Screen scr = Screen.FromPoint(anchor);
            Rectangle wa = scr.WorkingArea;
            int margin = Sc(10);

            int x = anchor.X - (Width / 2);
            if (x < wa.Left + margin) x = wa.Left + margin;
            if (x + Width > wa.Right - margin) x = wa.Right - margin - Width;

            int midY = wa.Top + (wa.Height / 2);
            int y;
            if (anchor.Y >= midY)
            {
                y = wa.Bottom - Height - margin;
            }
            else
            {
                y = wa.Top + margin;
            }
            Location = new Point(x, y);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (_isPinned)
            {
                HidePopup();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                HidePopup();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_snapshot.Sessions.Count <= MaxVisibleRows) return;
            int delta = e.Delta > 0 ? -1 : 1;
            int maxOffset = _snapshot.Sessions.Count - MaxVisibleRows;
            int next = _scrollOffset + delta;
            if (next < 0) next = 0;
            if (next > maxOffset) next = maxOffset;
            if (next != _scrollOffset)
            {
                _scrollOffset = next;
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int nextRow = -1;
            for (int i = 0; i < _rowRects.Count; i++)
            {
                if (_rowRects[i].Contains(e.Location))
                {
                    nextRow = i;
                    break;
                }
            }
            int nextBtn = -1;
            if (_btnFocusRect.Contains(e.Location)) nextBtn = 0;
            else if (_btnSettingsRect.Contains(e.Location)) nextBtn = 1;

            if (nextRow != _hoveredRowIndex || nextBtn != _hoveredBtnIndex)
            {
                _hoveredRowIndex = nextRow;
                _hoveredBtnIndex = nextBtn;
                Cursor = (nextRow >= 0 || nextBtn >= 0) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoveredRowIndex != -1 || _hoveredBtnIndex != -1)
            {
                _hoveredRowIndex = -1;
                _hoveredBtnIndex = -1;
                Cursor = Cursors.Default;
                Invalidate();
            }
            if (!_isPinned)
            {
                _hoverCloseTimer.Start();
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;

            if (_btnFocusRect.Contains(e.Location))
            {
                HidePopup();
                WindowHelper.FocusAntigravity(null);
                return;
            }
            if (_btnSettingsRect.Contains(e.Location))
            {
                HidePopup();
                OpenSettingsFile();
                return;
            }
            for (int i = 0; i < _rowRects.Count; i++)
            {
                if (_rowRects[i].Contains(e.Location))
                {
                    int idx = _scrollOffset + i;
                    string hint = "";
                    if (idx >= 0 && idx < _snapshot.Sessions.Count)
                    {
                        hint = _snapshot.Sessions[idx].Workspace;
                    }
                    HidePopup();
                    WindowHelper.FocusAntigravity(hint);
                    return;
                }
            }
        }

        private void OpenSettingsFile()
        {
            try
            {
                if (!string.IsNullOrEmpty(_iniPath))
                {
                    Process.Start("notepad.exe", "\"" + _iniPath + "\"");
                }
            }
            catch { }
        }

        private static string FormatElapsed(long nowSec, long referenceSec)
        {
            if (referenceSec <= 0) return "";
            long diff = nowSec - referenceSec;
            if (diff < 0) diff = 0;
            if (diff < 5) return "şimdi";
            if (diff < 60) return diff.ToString() + "sn";
            long mins = diff / 60;
            if (mins < 60) return mins.ToString() + "dk";
            long hrs = mins / 60;
            return hrs.ToString() + "sa";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Theme.Bg);

            int pad = Sc(BasePad);
            long nowSec = StateReader.NowUnix();

            // Outer subtle border
            using (Pen borderPen = new Pen(Theme.Border, 1.0f))
            {
                g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
            }

            // Header
            int headerH = Sc(BaseHeaderH);
            Color aggColor = Theme.ColorForKind(_snapshot.AggregateKind);
            int dotSize = Sc(8);
            using (SolidBrush dotBrush = new SolidBrush(aggColor))
            {
                g.FillEllipse(dotBrush, pad, (headerH - dotSize) / 2, dotSize, dotSize);
            }

            Rectangle titleRect = new Rectangle(pad + dotSize + Sc(8), 0, Width - Sc(110), headerH);
            TextRenderer.DrawText(g, _snapshot.Prefix, _fontTitle, titleRect, Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            string countLabel = _snapshot.Sessions.Count == 0
                ? "boşta"
                : string.Format("{0} oturum", _snapshot.Sessions.Count);
            Rectangle countRect = new Rectangle(Width - pad - Sc(88), 0, Sc(88), headerH);
            TextRenderer.DrawText(g, countLabel, _fontSmall, countRect, Theme.TextSecondary,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            using (Pen sepPen = new Pen(Theme.Border, 1.0f))
            {
                g.DrawLine(sepPen, pad, headerH - 1, Width - pad, headerH - 1);
            }

            // Body: session cards
            _rowRects.Clear();
            int y = headerH + Sc(6);

            if (_snapshot.Sessions.Count == 0)
            {
                Rectangle emptyRect = new Rectangle(pad, y, Width - pad * 2, Sc(BaseEmptyH) - Sc(6));
                using (GraphicsPath ep = Theme.RoundedRect(emptyRect, Sc(8)))
                using (SolidBrush eb = new SolidBrush(Theme.Card))
                {
                    g.FillPath(eb, ep);
                }
                TextRenderer.DrawText(g, "Aktif Antigravity oturumu yok", _fontSub, emptyRect, Theme.TextSecondary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                y += Sc(BaseEmptyH);
            }
            else
            {
                int visibleCount = Math.Min(MaxVisibleRows, _snapshot.Sessions.Count);
                for (int i = 0; i < visibleCount; i++)
                {
                    int idx = _scrollOffset + i;
                    SessionItem s = _snapshot.Sessions[idx];
                    Rectangle rowRect = new Rectangle(pad, y, Width - pad * 2, Sc(BaseRowH));
                    _rowRects.Add(rowRect);

                    bool isHovered = (i == _hoveredRowIndex);
                    using (GraphicsPath rp = Theme.RoundedRect(rowRect, Sc(8)))
                    using (SolidBrush rb = new SolidBrush(isHovered ? Theme.CardHover : Theme.Card))
                    using (Pen rpen = new Pen(isHovered ? Color.FromArgb(65, 80, 108) : Theme.Border, 1.0f))
                    {
                        g.FillPath(rb, rp);
                        g.DrawPath(rpen, rp);
                    }

                    Color scColor = Theme.ColorForState(s.State);

                    // Top line: dot + workspace/short-id + state badge
                    int rDot = Sc(7);
                    using (SolidBrush sdb = new SolidBrush(scColor))
                    {
                        g.FillEllipse(sdb, rowRect.X + Sc(10), rowRect.Y + Sc(14), rDot, rDot);
                    }

                    string badgeText = s.State;
                    Size badgeSize = TextRenderer.MeasureText(g, badgeText, _fontBadge, new Size(Sc(140), Sc(20)), TextFormatFlags.NoPrefix);
                    int badgeW = badgeSize.Width + Sc(10);
                    int badgeH = Sc(19);
                    Rectangle badgeRect = new Rectangle(rowRect.Right - Sc(10) - badgeW, rowRect.Y + Sc(8), badgeW, badgeH);
                    using (GraphicsPath bp = Theme.RoundedRect(badgeRect, Sc(5)))
                    using (SolidBrush bb = new SolidBrush(Color.FromArgb(38, scColor.R, scColor.G, scColor.B)))
                    {
                        g.FillPath(bb, bp);
                    }
                    TextRenderer.DrawText(g, badgeText, _fontBadge, badgeRect, scColor,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                    string titleText = !string.IsNullOrEmpty(s.Workspace)
                        ? s.Workspace
                        : ("Oturum " + s.Key);
                    Rectangle wsRect = new Rectangle(
                        rowRect.X + Sc(23),
                        rowRect.Y + Sc(7),
                        Math.Max(Sc(60), badgeRect.Left - (rowRect.X + Sc(29))),
                        Sc(21));
                    TextRenderer.DrawText(g, titleText, _fontTitle, wsRect, Theme.TextPrimary,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                    // Bottom line: toolDetail or prompt + elapsed time
                    long timeRef = s.LastEventAt > 0 ? s.LastEventAt : s.UpdatedAt;
                    string elapsed = FormatElapsed(nowSec, timeRef);
                    Size elSize = TextRenderer.MeasureText(g, elapsed, _fontSmall, new Size(Sc(70), Sc(18)), TextFormatFlags.NoPrefix);
                    Rectangle elRect = new Rectangle(rowRect.Right - Sc(10) - elSize.Width, rowRect.Y + Sc(31), elSize.Width, Sc(19));
                    TextRenderer.DrawText(g, elapsed, _fontSmall, elRect, Theme.TextMuted,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                    string subText;
                    if (!string.IsNullOrEmpty(s.ToolDetail))
                    {
                        subText = s.ToolDetail;
                    }
                    else if (!string.IsNullOrEmpty(s.Prompt))
                    {
                        subText = s.Prompt;
                    }
                    else if (!string.IsNullOrEmpty(s.Model))
                    {
                        subText = s.Model;
                    }
                    else
                    {
                        subText = s.Key;
                    }

                    Rectangle subRect = new Rectangle(
                        rowRect.X + Sc(23),
                        rowRect.Y + Sc(31),
                        Math.Max(Sc(60), elRect.Left - (rowRect.X + Sc(29))),
                        Sc(19));
                    TextRenderer.DrawText(g, subText, _fontSub, subRect, Theme.TextSecondary,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                    y += Sc(BaseRowH);
                    if (i < visibleCount - 1) y += Sc(BaseRowGap);
                }
            }

            // Footer buttons
            int footerTop = Height - Sc(BaseFooterH);
            using (Pen sepPen = new Pen(Theme.Border, 1.0f))
            {
                g.DrawLine(sepPen, pad, footerTop, Width - pad, footerTop);
            }

            int btnH = Sc(26);
            int btnY = footerTop + (Sc(BaseFooterH) - btnH) / 2;
            int btnGap = Sc(8);
            int availW = Width - pad * 2 - btnGap;
            int btnW = availW / 2;

            _btnFocusRect = new Rectangle(pad, btnY, btnW, btnH);
            _btnSettingsRect = new Rectangle(pad + btnW + btnGap, btnY, btnW, btnH);

            DrawFooterButton(g, _btnFocusRect, "Antigravity", _hoveredBtnIndex == 0);
            DrawFooterButton(g, _btnSettingsRect, "Ayarlar", _hoveredBtnIndex == 1);
        }

        private void DrawFooterButton(Graphics g, Rectangle rect, string label, bool hovered)
        {
            using (GraphicsPath bp = Theme.RoundedRect(rect, Sc(6)))
            using (SolidBrush bb = new SolidBrush(hovered ? Theme.ButtonHover : Theme.ButtonBg))
            using (Pen pen = new Pen(Theme.Border, 1.0f))
            {
                g.FillPath(bb, bp);
                g.DrawPath(pen, bp);
            }
            TextRenderer.DrawText(g, label, _fontBtn, rect, hovered ? Theme.TextPrimary : Theme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _refreshTimer.Dispose();
                _hoverCloseTimer.Dispose();
                _fontTitle.Dispose();
                _fontSub.Dispose();
                _fontBadge.Dispose();
                _fontSmall.Dispose();
                _fontBtn.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class TrayApp : ApplicationContext
    {
        private readonly string _explicitStateDir;
        private readonly string _iniPath;
        private readonly bool _autoExit;
        private readonly string _pidPath;
        private readonly TrayMessageWindow _msgWindow;
        private readonly StatusPopupForm _popup;
        private readonly BarPillTracker _barTracker;
        private readonly ContextMenuStrip _menu;
        private readonly System.Windows.Forms.Timer _pollTimer;
        private readonly System.Windows.Forms.Timer _barPollTimer;
        private readonly System.Windows.Forms.Timer _autoExitTimer;
        private readonly uint _taskbarCreatedMsg;

        private IntPtr _currentIcon = IntPtr.Zero;
        private string _lastIconKind = "";
        private string _lastTip = "";
        private string _lastPrefix = "Antigravity";
        private int _lastPillXOffset;
        private bool _wasLeftDown;
        private int _lastLeftTick;
        private int _lastRightTick;
        private int _idleExitStrikes;
        private bool _disposed;

        private sealed class TrayMessageWindow : NativeWindow
        {
            private readonly TrayApp _owner;

            public TrayMessageWindow(TrayApp owner)
            {
                _owner = owner;
                CreateParams cp = new CreateParams();
                cp.Caption = "WinRustAntigravityStatusTrayMsg";
                CreateHandle(cp);
            }

            protected override void WndProc(ref Message m)
            {
                if (_owner.HandleWindowMessage(ref m))
                {
                    return;
                }
                base.WndProc(ref m);
            }
        }

        public TrayApp(string explicitStateDir, string iniPath, bool autoExit, string pidPath)
        {
            _explicitStateDir = explicitStateDir;
            _iniPath = iniPath;
            _autoExit = autoExit;
            _pidPath = pidPath;
            _taskbarCreatedMsg = Native.RegisterWindowMessageW("TaskbarCreated");

            _popup = new StatusPopupForm(_explicitStateDir, _iniPath);
            _barTracker = new BarPillTracker();
            _msgWindow = new TrayMessageWindow(this);

            _menu = new ContextMenuStrip();
            _menu.Items.Add("Durum Listesini Göster", null, delegate
            {
                _popup.ShowPinned(Cursor.Position);
            });
            _menu.Items.Add("Antigravity'yi Öne Getir", null, delegate
            {
                WindowHelper.FocusAntigravity(null);
            });
            _menu.Items.Add("Ayarları Aç (antigravity-status.ini)", null, delegate
            {
                try
                {
                    Process.Start("notepad.exe", "\"" + _iniPath + "\"");
                }
                catch { }
            });
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("Çıkış", null, delegate
            {
                ExitThread();
            });

            AddTrayIcon(true);

            _pollTimer = new System.Windows.Forms.Timer();
            _pollTimer.Interval = 2000;
            _pollTimer.Tick += delegate
            {
                UpdateTrayIcon();
            };
            _pollTimer.Start();

            _barPollTimer = new System.Windows.Forms.Timer();
            _barPollTimer.Interval = 80;
            _barPollTimer.Tick += delegate
            {
                PollBarPill();
            };
            _barPollTimer.Start();

            if (_autoExit)
            {
                _autoExitTimer = new System.Windows.Forms.Timer();
                _autoExitTimer.Interval = 20000;
                _autoExitTimer.Tick += delegate
                {
                    CheckAutoExit();
                };
                _autoExitTimer.Start();
            }
        }

        private void PollBarPill()
        {
            bool leftDown = (Native.GetAsyncKeyState(Native.VK_LBUTTON) & 0x8000) != 0;
            bool leftRising = leftDown && !_wasLeftDown;
            _wasLeftDown = leftDown;

            Rectangle pillRect = _barTracker.GetPillRect(_lastPrefix, _lastPillXOffset);
            if (pillRect.IsEmpty)
            {
                if (_popup.IsBarHoverVisible)
                {
                    _popup.ScheduleHoverClose();
                }
                return;
            }

            Point cur = Cursor.Position;
            bool overPill = pillRect.Contains(cur);
            if (overPill && !BarPillTracker.IsFullscreenForeground())
            {
                if (leftRising)
                {
                    int now = Environment.TickCount;
                    if (unchecked(now - _lastLeftTick) > 180)
                    {
                        _lastLeftTick = now;
                        _popup.TogglePinnedOnRect(pillRect);
                    }
                    return;
                }
                if (!_popup.IsPinnedVisible && !_popup.IsBarHoverVisible)
                {
                    _popup.ShowHoverOnRect(pillRect);
                }
            }
            else if (_popup.IsBarHoverVisible)
            {
                _popup.ScheduleHoverClose();
            }
        }

        private void CheckAutoExit()
        {
            bool alive = WindowHelper.IsAntigravityProcessRunning();
            if (!alive)
            {
                _idleExitStrikes++;
                if (_idleExitStrikes >= 2)
                {
                    ExitThread();
                }
            }
            else
            {
                _idleExitStrikes = 0;
            }
        }

        private bool HandleWindowMessage(ref Message m)
        {
            if ((uint)m.Msg == _taskbarCreatedMsg && _taskbarCreatedMsg != 0)
            {
                AddTrayIcon(true);
                return true;
            }

            if (m.Msg == Native.WM_TRAY)
            {
                long wp = m.WParam.ToInt64();
                long lp = m.LParam.ToInt64();
                int ev = unchecked((int)(lp & 0xFFFF));
                int x = unchecked((short)(wp & 0xFFFF));
                int y = unchecked((short)((wp >> 16) & 0xFFFF));

                if (ev == Native.NIN_POPUPOPEN)
                {
                    Point pt = (x == 0 && y == 0) ? Cursor.Position : new Point(x, y);
                    _popup.ShowHover(pt);
                    return true;
                }
                if (ev == Native.NIN_POPUPCLOSE)
                {
                    _popup.ScheduleHoverClose();
                    return true;
                }
                if (ev == Native.WM_LBUTTONUP || ev == Native.NIN_SELECT)
                {
                    int now = Environment.TickCount;
                    if (unchecked(now - _lastLeftTick) > 180)
                    {
                        _lastLeftTick = now;
                        _popup.TogglePinned(Cursor.Position);
                    }
                    return true;
                }
                if (ev == Native.WM_RBUTTONUP || ev == Native.WM_CONTEXTMENU)
                {
                    int now = Environment.TickCount;
                    if (unchecked(now - _lastRightTick) > 180)
                    {
                        _lastRightTick = now;
                        _popup.HidePopup();
                        Native.SetForegroundWindow(_msgWindow.Handle);
                        _menu.Show(Cursor.Position);
                        Native.PostMessageW(_msgWindow.Handle, 0, IntPtr.Zero, IntPtr.Zero);
                    }
                    return true;
                }
            }

            return false;
        }

        private void AddTrayIcon(bool isInitial)
        {
            StatusSnapshot snap = StateReader.Read(_explicitStateDir, _iniPath);
            _lastPrefix = snap.Prefix;
            _lastPillXOffset = snap.PillXOffset;
            string kind = snap.AggregateKind;
            string tip = TruncateTip(snap.Summary);

            IntPtr newIcon = IconRenderer.CreateIcon(kind);
            IntPtr oldIcon = _currentIcon;
            _currentIcon = newIcon;
            _lastIconKind = kind;
            _lastTip = tip;

            Native.NOTIFYICONDATAW nid = new Native.NOTIFYICONDATAW();
            nid.cbSize = (uint)Marshal.SizeOf(typeof(Native.NOTIFYICONDATAW));
            nid.hWnd = _msgWindow.Handle;
            nid.uID = 1;
            nid.uFlags = Native.NIF_MESSAGE | Native.NIF_ICON | Native.NIF_TIP;
            nid.uCallbackMessage = Native.WM_TRAY;
            nid.hIcon = _currentIcon;
            nid.szTip = tip;

            if (isInitial)
            {
                Native.Shell_NotifyIconW(Native.NIM_ADD, ref nid);
                nid.uVersion = 4;
                Native.Shell_NotifyIconW(Native.NIM_SETVERSION, ref nid);
            }
            else
            {
                Native.Shell_NotifyIconW(Native.NIM_MODIFY, ref nid);
            }

            if (oldIcon != IntPtr.Zero)
            {
                Native.DestroyIcon(oldIcon);
            }
        }

        private void UpdateTrayIcon()
        {
            StatusSnapshot snap = StateReader.Read(_explicitStateDir, _iniPath);
            _lastPrefix = snap.Prefix;
            _lastPillXOffset = snap.PillXOffset;
            string kind = snap.AggregateKind;
            string tip = TruncateTip(snap.Summary);

            if (kind == _lastIconKind && tip == _lastTip)
            {
                return;
            }

            IntPtr oldIcon = IntPtr.Zero;
            bool iconChanged = (kind != _lastIconKind);
            if (iconChanged)
            {
                oldIcon = _currentIcon;
                _currentIcon = IconRenderer.CreateIcon(kind);
                _lastIconKind = kind;
            }
            _lastTip = tip;

            Native.NOTIFYICONDATAW nid = new Native.NOTIFYICONDATAW();
            nid.cbSize = (uint)Marshal.SizeOf(typeof(Native.NOTIFYICONDATAW));
            nid.hWnd = _msgWindow.Handle;
            nid.uID = 1;
            nid.uFlags = (iconChanged ? Native.NIF_ICON : 0) | Native.NIF_TIP;
            nid.hIcon = _currentIcon;
            nid.szTip = tip;
            Native.Shell_NotifyIconW(Native.NIM_MODIFY, ref nid);

            if (oldIcon != IntPtr.Zero)
            {
                Native.DestroyIcon(oldIcon);
            }
        }

        private static string TruncateTip(string s)
        {
            if (string.IsNullOrEmpty(s)) return "Antigravity";
            return s.Length > 120 ? s.Substring(0, 120) : s;
        }

        private void RemoveTrayIcon()
        {
            Native.NOTIFYICONDATAW nid = new Native.NOTIFYICONDATAW();
            nid.cbSize = (uint)Marshal.SizeOf(typeof(Native.NOTIFYICONDATAW));
            nid.hWnd = _msgWindow.Handle;
            nid.uID = 1;
            Native.Shell_NotifyIconW(Native.NIM_DELETE, ref nid);
        }

        private void CleanupPid()
        {
            if (string.IsNullOrEmpty(_pidPath)) return;
            try
            {
                if (File.Exists(_pidPath))
                {
                    string txt = File.ReadAllText(_pidPath, Encoding.UTF8).Trim();
                    int recorded;
                    if (int.TryParse(txt, out recorded) && recorded == Process.GetCurrentProcess().Id)
                    {
                        File.Delete(_pidPath);
                    }
                }
            }
            catch { }
        }

        protected override void ExitThreadCore()
        {
            if (!_disposed)
            {
                _disposed = true;
                _pollTimer.Stop();
                _pollTimer.Dispose();
                _barPollTimer.Stop();
                _barPollTimer.Dispose();
                if (_autoExitTimer != null)
                {
                    _autoExitTimer.Stop();
                    _autoExitTimer.Dispose();
                }
                RemoveTrayIcon();
                if (_currentIcon != IntPtr.Zero)
                {
                    Native.DestroyIcon(_currentIcon);
                    _currentIcon = IntPtr.Zero;
                }
                _popup.HidePopup();
                _popup.Dispose();
                _menu.Dispose();
                _msgWindow.DestroyHandle();
                CleanupPid();
            }
            base.ExitThreadCore();
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            try
            {
                Native.SetProcessDpiAwarenessContext(new IntPtr(-4));
            }
            catch
            {
                try { Native.SetProcessDPIAware(); } catch { }
            }

            string stateDir = "";
            string iniPath = StateReader.DefaultIniPath();
            bool autoExit = false;
            bool debugRect = false;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--state-dir" && i + 1 < args.Length)
                {
                    stateDir = args[++i];
                }
                else if (args[i] == "--ini" && i + 1 < args.Length)
                {
                    iniPath = args[++i];
                }
                else if (args[i] == "--auto-exit")
                {
                    autoExit = true;
                }
                else if (args[i] == "--debug-rect")
                {
                    debugRect = true;
                }
            }

            if (debugRect)
            {
                StatusSnapshot snap = StateReader.Read(stateDir, iniPath);
                BarPillTracker tracker = new BarPillTracker();
                Console.Write(tracker.DescribeDebug(snap.Prefix, snap.PillXOffset));
                return;
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\WinRustAntigravityStatusTray", out createdNew))
            {
                if (!createdNew)
                {
                    return;
                }

                string pidPath = "";
                if (!string.IsNullOrEmpty(stateDir))
                {
                    try
                    {
                        Directory.CreateDirectory(stateDir);
                        pidPath = Path.Combine(stateDir, "tray.pid");
                        File.WriteAllText(pidPath, Process.GetCurrentProcess().Id.ToString() + "\n", new UTF8Encoding(false));
                    }
                    catch
                    {
                        pidPath = "";
                    }
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApp(stateDir, iniPath, autoExit, pidPath));
            }
        }
    }
}
