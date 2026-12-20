using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// 原型 3（v0.2）：常驻监听，外部打开的资源管理器窗口自动并进已有窗口的新标签
//
// 与 v0.1 的变化：
//  1. 不再用隐藏 Form 当消息宿主，改用 NativeWindow + ApplicationContext，避免窗体生命周期导致程序退出
//  2. 路径查询带重试（新窗口刚创建时可能还没导航完）
//  3. 加崩溃日志（UnhandledException / ThreadException）
//  4. 启动时校验注册状态
//
// 日志：merger.log（exe 同目录）

static class Native
{
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int cmd);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll")]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    public static extern bool RegisterShellHookWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool DeregisterShellHookWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public INPUTUNION u;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
}

static class Keys2
{
    public const byte CTRL = 0x11;
    public const byte ALT = 0x12;
    public const byte T = 0x54;
    public const byte L = 0x4C;
    public const byte V = 0x56;
    public const byte RETURN = 0x0D;
    const uint UP = 0x0002;

    public static void Combo(byte vk)
    {
        Native.keybd_event(CTRL, 0, 0, UIntPtr.Zero);
        Thread.Sleep(15);
        Native.keybd_event(vk, 0, 0, UIntPtr.Zero);
        Thread.Sleep(15);
        Native.keybd_event(vk, 0, UP, UIntPtr.Zero);
        Thread.Sleep(15);
        Native.keybd_event(CTRL, 0, UP, UIntPtr.Zero);
    }

    public static void Press(byte vk)
    {
        Native.keybd_event(vk, 0, 0, UIntPtr.Zero);
        Thread.Sleep(15);
        Native.keybd_event(vk, 0, UP, UIntPtr.Zero);
    }

    // 直接向当前焦点发送 Unicode 字符，不依赖剪贴板、不受输入法影响
    public static bool TypeText(string text)
    {
        const uint INPUT_KEYBOARD = 1;
        const uint KEYEVENTF_UNICODE = 0x0004;
        const uint KEYEVENTF_KEYUP = 0x0002;

        foreach (char c in text)
        {
            Native.INPUT[] pair = new Native.INPUT[2];
            pair[0].type = INPUT_KEYBOARD;
            pair[0].u.ki.wVk = 0;
            pair[0].u.ki.wScan = (ushort)c;
            pair[0].u.ki.dwFlags = KEYEVENTF_UNICODE;

            pair[1].type = INPUT_KEYBOARD;
            pair[1].u.ki.wVk = 0;
            pair[1].u.ki.wScan = (ushort)c;
            pair[1].u.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;

            uint sent = Native.SendInput(2, pair, Marshal.SizeOf(typeof(Native.INPUT)));
            if (sent != 2) return false;
            Thread.Sleep(4);
        }
        return true;
    }

    public static bool Activate(IntPtr hWnd)
    {
        if (Native.IsIconic(hWnd))
        {
            Native.ShowWindow(hWnd, 9);
            Thread.Sleep(120);
        }

        uint pid;
        uint tid = Native.GetWindowThreadProcessId(hWnd, out pid);
        uint cur = Native.GetCurrentThreadId();
        bool attached = false;
        if (tid != cur) attached = Native.AttachThreadInput(cur, tid, true);

        Native.BringWindowToTop(hWnd);
        Native.SetForegroundWindow(hWnd);
        if (attached) Native.AttachThreadInput(cur, tid, false);

        if (Native.GetForegroundWindow() != hWnd)
        {
            Native.keybd_event(ALT, 0, 0, UIntPtr.Zero);
            Native.keybd_event(ALT, 0, UP, UIntPtr.Zero);
            Thread.Sleep(40);
            Native.SetForegroundWindow(hWnd);
            Thread.Sleep(80);
        }
        return Native.GetForegroundWindow() == hWnd;
    }
}

static class SessionStore
{
    static readonly object _lock = new object();
    static string _lastSaved = "";

    public static string FilePath
    {
        get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "session.txt"); }
    }

    public static void Save(List<string> tabs)
    {
        if (tabs == null || tabs.Count == 0) return;   // 全关时保留上一份快照
        string content = string.Join("\r\n", tabs.ToArray());
        lock (_lock)
        {
            if (content == _lastSaved) return;
            try
            {
                File.WriteAllText(FilePath, content, new UTF8Encoding(false));
                _lastSaved = content;
            }
            catch (Exception ex) { Logger.Log("session save err: " + ex.Message); }
        }
    }

    public static List<string> Load()
    {
        List<string> list = new List<string>();
        try
        {
            if (!File.Exists(FilePath)) return list;
            foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
            {
                string s = line.Trim();
                if (s.Length > 0) list.Add(s);
            }
        }
        catch (Exception ex) { Logger.Log("session load err: " + ex.Message); }
        return list;
    }

    public static void Clear()
    {
        lock (_lock)
        {
            try { if (File.Exists(FilePath)) File.Delete(FilePath); _lastSaved = ""; }
            catch (Exception) { }
        }
    }
}

class Job
{
    public IntPtr Hwnd;
    public bool Restore;   // true = 恢复会话，false = 合并到已有窗口
    public List<string> Snap;  // Restore 时要用到的标签列表
}

class HookWindow : NativeWindow
{
    public const string EXPLORER_CLASS = "CabinetWClass";

    public int ShellHookMsg;
    public int TaskbarCreatedMsg;
    public bool Registered;

    public void RegisterHook()
    {
        if (Handle == IntPtr.Zero) return;
        Native.DeregisterShellHookWindow(Handle);   // 已注册过要先注销，否则会返回失败
        Registered = Native.RegisterShellHookWindow(Handle);
        Logger.Log("hook registered = " + Registered);
    }

    public ConcurrentQueue<Job> Queue = new ConcurrentQueue<Job>();
    public volatile bool Busy;
    readonly HashSet<IntPtr> _seen = new HashSet<IntPtr>();

    public HookWindow()
    {
        CreateParams cp = new CreateParams();
        cp.Caption = "TabMergerHookWindow";
        cp.X = -4000;
        cp.Y = -4000;
        cp.Width = 0;
        cp.Height = 0;
        cp.Style = unchecked((int)0x80000000); // WS_POPUP
        cp.ExStyle = 0x00000080;               // WS_EX_TOOLWINDOW，不出现在任务栏/Alt+Tab
        CreateHandle(cp);

        ShellHookMsg = Native.RegisterWindowMessage("SHELLHOOK");
        TaskbarCreatedMsg = Native.RegisterWindowMessage("TaskbarCreated");
        RegisterHook();
        Logger.Log("handle = 0x" + Handle.ToString("X") + ", msg = " + ShellHookMsg);
    }

    protected override void WndProc(ref Message m)
    {
        if (ShellHookMsg != 0 && m.Msg == ShellHookMsg)
        {
            int code = m.WParam.ToInt32();
            if (code == 1) OnWindowCreated(m.LParam); // HSHELL_WINDOWCREATED
            else if (code == 2) Watcher.CaptureNow = true; // HSHELL_WINDOWDESTROYED：立刻补采一次
            else if (code == 4) Watcher.CaptureNow = true; // HSHELL_WINDOWACTIVATED
        }
        else if (TaskbarCreatedMsg != 0 && m.Msg == TaskbarCreatedMsg)
        {
            // explorer.exe 重启（崩溃/被结束），shell 钩子会失效，重新注册
            Logger.Log("TaskbarCreated -> re-register hook");
            RegisterHook();
        }
        base.WndProc(ref m);
    }

    void OnWindowCreated(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        StringBuilder sb = new StringBuilder(256);
        Native.GetClassName(hwnd, sb, sb.Capacity);
        if (sb.ToString() != EXPLORER_CLASS) return;

        // 注意：此刻窗口常常还没显示，不能在这里判断可见性，交给工作线程后面重试

        bool ctrlDown = (Native.GetAsyncKeyState(0x11) & 0x8000) != 0;
        bool nDown = (Native.GetAsyncKeyState(0x4E) & 0x8000) != 0;
        if (ctrlDown && nDown)
        {
            Logger.Log("skip 0x" + hwnd.ToString("X") + " (user pressed Ctrl+N)");
            return;
        }

        if (Busy)
        {
            Logger.Log("busy, skip 0x" + hwnd.ToString("X"));
            return;
        }

        // 快速判断：如果这是唯一的资源管理器窗口（比如刚开机第一次打开，
// 或者你把所有窗口都关掉后重新打开），不要隐藏它。
        // 这时改为尝试恢复上次的标签会话；没有会话则完全不管它。
        IntPtr other = Watcher.FindOtherExplorer(hwnd);
        if (other == IntPtr.Zero)
        {
            // 取走当前累积的会话并清空（新的一轮从这里开始）
            List<string> snap = Watcher.TakeSessionSnapshot();
            if (snap.Count == 0)
            {
                Logger.Log("only window, no session, fast pass 0x" + hwnd.ToString("X"));
                return;
            }

            lock (_seen)
            {
                if (_seen.Contains(hwnd)) { Logger.Log("duplicate hwnd, skip restore"); return; }
                _seen.Add(hwnd);
            }
            Logger.Log("only window, restore session -> 0x" + hwnd.ToString("X") + " (" + snap.Count + " tabs)");

            Job rj = new Job();
            rj.Hwnd = hwnd;
            rj.Restore = true;
            rj.Snap = snap;
            Queue.Enqueue(rj);
            return;
        }

        lock (_seen)
        {
            if (_seen.Contains(hwnd))
            {
                Logger.Log("duplicate hwnd, skip 0x" + hwnd.ToString("X"));
                return;
            }
            _seen.Add(hwnd);
        }

        Logger.Log("+ queued 0x" + hwnd.ToString("X"));

        // 立刻隐藏，抢在窗口被绘制出来之前，把"闪一下"降到最低
        Native.ShowWindow(hwnd, 0); // SW_HIDE

        Job mj = new Job();
        mj.Hwnd = hwnd;
        mj.Restore = false;
        Queue.Enqueue(mj);
    }
}

static class Logger
{
    static readonly object _lock = new object();

    public static void Log(string msg)
    {
        lock (_lock)
        {
            try
            {
                string f = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "merger.log");
                FileInfo fi = new FileInfo(f);
                if (fi.Exists && fi.Length > 2 * 1024 * 1024) File.Delete(f);
                File.AppendAllText(f, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception) { }
        }
    }
}

class Watcher
{
    HookWindow _hook;
    Thread _worker;
    NotifyIcon _tray;

    public Watcher()
    {
        _hook = new HookWindow();

        _tray = new NotifyIcon();
        Icon appIcon = null;
        try { appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
        catch (Exception) { }
        _tray.Icon = appIcon != null ? appIcon : SystemIcons.Application;
        _tray.Text = "资源管理器标签合并（运行中）";
        _tray.Visible = true;
        ContextMenuStrip menu = new ContextMenuStrip();

        ToolStripMenuItem autoItem = new ToolStripMenuItem("开机自启");
        autoItem.CheckOnClick = true;
        autoItem.Checked = AutoStart.IsEnabled();
        autoItem.Click += delegate
        {
            if (autoItem.Checked) AutoStart.Enable();
            else AutoStart.Disable();
        };
        menu.Items.Add(autoItem);
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add("打开日志", null, delegate
        {
            try { System.Diagnostics.Process.Start("notepad.exe", Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "merger.log")); }
            catch (Exception) { }
        });
        menu.Items.Add("忘记当前会话", null, delegate
        {
            ResetSession();
            Logger.Log("session cleared by user");
        });

        menu.Items.Add(new ToolStripSeparator());

        ToolStripMenuItem pvItem = new ToolStripMenuItem("预览栏增强（图片 / Markdown）");
        pvItem.CheckOnClick = true;
        pvItem.Checked = PreviewFix.IsEnabled();
        pvItem.Click += delegate
        {
            bool ok;
            if (pvItem.Checked) ok = PreviewFix.Enable();
            else { PreviewFix.Disable(); ok = true; }

            Logger.Log("preview fix -> " + pvItem.Checked + " ok=" + ok);
            if (!ok)
            {
                _tray.ShowBalloonTip(3000, "预览栏增强", "写入注册表失败，详见 merger.log", ToolTipIcon.Warning);
                pvItem.Checked = PreviewFix.IsEnabled();
            }
            else
            {
                _tray.ShowBalloonTip(3000, "预览栏增强",
                    pvItem.Checked ? "已开启，重新点一下文件看看预览栏" : "已关闭，恢复系统默认",
                    ToolTipIcon.Info);
            }
        };
        menu.Items.Add(pvItem);

        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add("退出", null, delegate
        {
            _tray.Visible = false;
            Logger.Log("=== exit by user ===");
            Application.ExitThread();
        });
        _tray.ContextMenuStrip = menu;

        _worker = new Thread(WorkerLoop);
        _worker.IsBackground = true;
        _worker.SetApartmentState(ApartmentState.STA);
        _worker.Start();

        Thread capture = new Thread(CaptureLoop);
        capture.IsBackground = true;
        capture.SetApartmentState(ApartmentState.STA);
        capture.Start();

        if (!_hook.Registered)
            Logger.Log("WARNING: RegisterShellHookWindow failed!");
    }

    public void Stop()
    {
        try { if (_hook.Handle != IntPtr.Zero) Native.DeregisterShellHookWindow(_hook.Handle); }
        catch (Exception) { }
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
    }

    void WorkerLoop()
    {
        while (true)
        {
            Job job;
            if (!_hook.Queue.TryDequeue(out job))
            {
                Thread.Sleep(60);
                continue;
            }
            _hook.Busy = true;
            try
            {
                if (job.Restore) DoRestore(job.Hwnd, job.Snap);
                else DoMerge(job.Hwnd);
            }
            catch (Exception ex) { Logger.Log("job error: " + ex); }
            finally { _hook.Busy = false; }
        }
    }

    // 持续记录当前所有标签，作为"上次会话"快照
    void CaptureLoop()
    {
        // 启动时先把上次落盘的快照读回内存：
        // 进程被强杀或重启后，不至于把"上次那批标签"忘干净
        try
        {
            List<string> seeded = SessionStore.Load();
            if (seeded.Count > 0)
            {
                lock (_snapLock) _snapWin[-1L] = seeded;
                Logger.Log("seeded from disk: " + seeded.Count + " tabs");
            }
        }
        catch (Exception ex) { Logger.Log("seed err: " + ex.Message); }

        int waited = 0;
        int tick = 0;
        while (true)
        {
            Thread.Sleep(200);
            waited += 200;
            tick++;
            // 每 ~36 秒兜底重注册一次，防止 explorer 重启后钩子静默失效
            if (tick % 180 == 0) _hook.RegisterHook();

            bool due = CaptureNow || waited >= 4000;
            if (!due) continue;
            CaptureNow = false;
            waited = 0;

            if (_hook.Busy) continue;
            try
            {
                Dictionary<long, List<string>> cur = SnapshotByWindow();
                if (cur.Count == 0) continue;   // 全部关掉了：保留已有快照，不要覆盖

                lock (_snapLock)
                {
                    foreach (KeyValuePair<long, List<string>> kv in cur)
                        _snapWin[kv.Key] = kv.Value;   // 窗口关掉后不清除，保留它最后的标签

                    List<string> u = UnionLocked();
                    if (u.Count != _lastUnionCount)
                    {
                        Logger.Log("capture: win=" + _snapWin.Count + " union=" + u.Count);
                        _lastUnionCount = u.Count;
                    }
                    SessionStore.Save(u);
                }
            }
            catch (Exception ex) { Logger.Log("capture err: " + ex.Message); }
        }
    }

    static readonly object _snapLock = new object();
    public static volatile bool CaptureNow;
    static readonly Dictionary<long, List<string>> _snapWin = new Dictionary<long, List<string>>();
    static int _lastUnionCount = -1;

    static Dictionary<long, List<string>> SnapshotByWindow()
    {
        Dictionary<long, List<string>> map = new Dictionary<long, List<string>>();
        foreach (ShellItem it in EnumShellItems())
        {
            if (string.IsNullOrEmpty(it.Url)) continue;
            if (!it.Url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                string p = new Uri(it.Url).LocalPath.TrimEnd('\\');
                if (p.Length == 0) continue;
                long key = it.Hwnd.ToInt64();
                if (!map.ContainsKey(key)) map[key] = new List<string>();
                map[key].Add(p);
            }
            catch (Exception) { }
        }
        return map;
    }

    static List<string> UnionLocked()
    {
        List<string> list = new List<string>();
        foreach (List<string> v in _snapWin.Values)
            foreach (string s in v)
                if (!list.Contains(s)) list.Add(s);
        return list;
    }

    public static List<string> TakeSessionSnapshot()
    {
        lock (_snapLock)
        {
            List<string> u = UnionLocked();
            Logger.Log("take snapshot: win=" + _snapWin.Count + " union=" + u.Count);
            if (u.Count == 0) u = SessionStore.Load();  // 程序刚启动，内存里还没有
            _snapWin.Clear();
            _lastUnionCount = -1;
            return u;
        }
    }

    public static void ResetSession()
    {
        lock (_snapLock) _snapWin.Clear();
        SessionStore.Clear();
    }

    // 恢复上次会话：只在"空白新窗口"上做，已经有明确目标目录的窗口放过
    void DoRestore(IntPtr hwnd, List<string> tabs)
    {
        if (tabs == null || tabs.Count == 0) { Logger.Log("restore: empty session"); return; }

        Thread.Sleep(350);
        if (!Native.IsWindow(hwnd)) { Logger.Log("restore: window gone"); return; }

        string cur = GetPathForWindow(hwnd);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        if (!string.IsNullOrEmpty(cur))
        {
            string c = cur.TrimEnd('\\');
            if (!string.Equals(c, profile, StringComparison.OrdinalIgnoreCase))
            {
                Logger.Log("restore: window already has target [" + cur + "], skip");
                return;
            }
        }

        Logger.Log("restore: start with " + tabs.Count + " tabs");

        bool firstDone = false;
        int ok = 0;

        foreach (string p in tabs)
        {
            if (!Directory.Exists(p))
            {
                Logger.Log("restore: skip missing " + p);
                continue;
            }

            if (!firstDone)
            {
                ShellItem it = FindTab(hwnd);
                bool r = it != null && InvokeNavigate2(it.Com, p);
                if (!r) r = KeyboardNavigate(p);
                firstDone = true;
                if (r) { ok++; RefreshTabF5(hwnd); }
                Thread.Sleep(220);
                continue;
            }

            int before = CountTabs(hwnd);
            Keys2.Activate(hwnd);
            Thread.Sleep(60);
            Keys2.Combo(Keys2.T);
            ShellItem nt = WaitForNewTab(hwnd, before, 2000);
            bool ok2 = nt != null && InvokeNavigate2(nt.Com, p);
            if (!ok2) ok2 = KeyboardNavigate(p);
            if (ok2) { ok++; RefreshTabF5(hwnd); }
            Thread.Sleep(140);
        }

        Keys2.Activate(hwnd);
        Logger.Log("restore: done " + ok + "/" + tabs.Count);
        CaptureNow = true;   // 恢复完立刻把新状态记下来，免得下一次又用旧快照
    }

    // 让标签自己重新枚举一次列表。实测结论（重要，勿改回 COM Refresh）：
    //   ShellItem.Refresh -> 会把本来正常的列表刷成"此文件夹为空"，且不再自愈；
    //   投递键盘 F5      -> 能把空白刷回正常，而且不需要窗口在前台，效果与手动按 F5 一致。
    static void RefreshTabF5(IntPtr hwnd)
    {
        Thread.Sleep(400);            // 等导航真正落地
        if (!Native.IsWindow(hwnd)) return;
        Native.PostMessage(hwnd, 0x0100 /*WM_KEYDOWN*/, (IntPtr)0x74 /*VK_F5*/, IntPtr.Zero);
        Thread.Sleep(60);
        Native.PostMessage(hwnd, 0x0101 /*WM_KEYUP*/, (IntPtr)0x74, IntPtr.Zero);
        Logger.Log("refresh(f5) posted");
    }

    static ShellItem FindTab(IntPtr hwnd)
    {
        ShellItem last = null;
        foreach (ShellItem it in EnumShellItems())
            if (it.Hwnd == hwnd) last = it;
        return last;
    }

    static bool KeyboardNavigate(string path)
    {
        Keys2.Combo(Keys2.L);
        Thread.Sleep(250);
        if (!Keys2.TypeText(path)) return false;
        Thread.Sleep(150);
        Keys2.Press(Keys2.RETURN);
        Thread.Sleep(350);
        return true;
    }

    void DoMerge(IntPtr newHwnd)
    {
        Logger.Log("--- process 0x" + newHwnd.ToString("X"));

        // 关键：立刻隐藏新窗口，避免用户看到"窗口弹出来又被关掉"
        Thread.Sleep(40);
        if (!Native.IsWindow(newHwnd)) { Logger.Log("window gone, abort"); return; }
        Native.ShowWindow(newHwnd, 0); // SW_HIDE
        Logger.Log("hidden immediately");

        string path = null;
        for (int i = 0; i < 20; i++) // 最多约 1.2 秒，每 60ms 探一次
        {
            Thread.Sleep(60);
            if (!Native.IsWindow(newHwnd)) { Logger.Log("window destroyed while probing, abort"); return; }
            path = GetPathForWindow(newHwnd);
            if (!string.IsNullOrEmpty(path)) break;
        }

        if (string.IsNullOrEmpty(path))
        {
            Logger.Log("no navigable path -> show window back");
            Native.ShowWindow(newHwnd, 5); // SW_SHOW
            Native.SetForegroundWindow(newHwnd);
            return;
        }

        IntPtr target = FindOtherExplorer(newHwnd);
        if (target == IntPtr.Zero)
        {
            Logger.Log("no existing explorer window -> show this one, path = " + path);
            Native.ShowWindow(newHwnd, 5); // SW_SHOW
            Native.SetForegroundWindow(newHwnd);
            return;
        }

        Logger.Log("merge [" + path + "] into 0x" + target.ToString("X"));
        bool fg = Keys2.Activate(target);
        Logger.Log("activate = " + fg);
        Thread.Sleep(90);

        int tabsBefore = CountTabs(target);
        Logger.Log("tabs before = " + tabsBefore);

        Keys2.Combo(Keys2.T);

        // 等新标签的 shell browser 出现在 ShellWindows 里
        ShellItem newTab = WaitForNewTab(target, tabsBefore, 2000);
        bool done = false;

        if (newTab != null)
        {
            Logger.Log("new tab found, navigate2 silently");
            if (InvokeNavigate2(newTab.Com, path))
            {
                done = WaitArrived(target, path, 2500);
                Logger.Log("silent navigate result = " + done);
            }
            else Logger.Log("Navigate2 invoke failed");
        }
        else Logger.Log("new tab not detected in time");

        if (!done)
        {
            // 回退：键盘 + 地址栏
            Logger.Log("fallback to keyboard input");
            Keys2.Combo(Keys2.L);
            Thread.Sleep(280);
            bool typed = Keys2.TypeText(path);
            Logger.Log("typed = " + typed);
            if (!typed)
            {
                Keys2.Combo(0x57 /*Ctrl+W*/);
                Logger.Log("typing failed -> closed the new blank tab, show window back");
                Native.ShowWindow(newHwnd, 5);
                return;
            }
            Thread.Sleep(200);
            Keys2.Press(Keys2.RETURN);
            Thread.Sleep(450);
        }

        Native.PostMessage(newHwnd, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero);
        Logger.Log("closed hidden duplicate window");
    }

    // ---------- Shell COM 辅助 ----------

    internal class ShellItem
    {
        public IntPtr Hwnd;
        public string Url;
        public object Com;
    }

    static readonly Type _shellType = Type.GetTypeFromProgID("Shell.Application");
    [ThreadStatic] static object _shellApp;   // COM 对象不能跨线程共用，每个线程一份

    static object GetShellApp()
    {
        if (_shellApp == null) _shellApp = Activator.CreateInstance(_shellType);
        return _shellApp;
    }

    static void DropShellApp()
    {
        _shellApp = null;   // explorer 重启后旧对象可能失效
    }

    internal static List<ShellItem> EnumShellItems()
    {
        List<ShellItem> list = new List<ShellItem>();
        try
        {
            if (_shellType == null) return list;
            object shell = GetShellApp();
            object wins = _shellType.InvokeMember("Windows", BindingFlags.InvokeMethod, null, shell, null);
            if (wins == null) return list;

            Type wt0 = wins.GetType();
            int count = Convert.ToInt32(wt0.InvokeMember("Count", BindingFlags.GetProperty, null, wins, null));

            for (int i = 0; i < count; i++)
            {
                object w = null;
                try { w = wt0.InvokeMember("Item", BindingFlags.InvokeMethod, null, wins, new object[] { i }); }
                catch (Exception) { continue; }
                if (w == null) continue;

                try
                {
                    Type wt = w.GetType();
                    long wh = Convert.ToInt64(wt.InvokeMember("HWND", BindingFlags.GetProperty, null, w, null));
                    string url = wt.InvokeMember("LocationURL", BindingFlags.GetProperty, null, w, null) as string;
                    ShellItem it = new ShellItem();
                    it.Hwnd = new IntPtr(wh);
                    it.Url = url;
                    it.Com = w;
                    list.Add(it);
                }
                catch (Exception) { }
            }
        }
        catch (Exception ex) { Logger.Log("EnumShellItems err: " + ex.Message); DropShellApp(); }
        return list;
    }

    static int CountTabs(IntPtr hwnd)
    {
        int n = 0;
        foreach (ShellItem it in EnumShellItems())
            if (it.Hwnd == hwnd) n++;
        return n;
    }

    static ShellItem WaitForNewTab(IntPtr hwnd, int before, int timeoutMs)
    {
        int waited = 0;
        while (waited < timeoutMs)
        {
            List<ShellItem> list = EnumShellItems();
            ShellItem last = null;
            int n = 0;
            foreach (ShellItem it in list)
            {
                if (it.Hwnd != hwnd) continue;
                n++;
                last = it;
            }
            if (n > before) return last; // 新标签通常在末尾

            Thread.Sleep(40);
            waited += 40;
        }
        return null;
    }

    static bool InvokeNavigate2(object com, string path)
    {
        try
        {
            Type t = com.GetType();
            t.InvokeMember("Navigate2", BindingFlags.InvokeMethod, null, com, new object[] { path });
            return true;
        }
        catch (Exception ex1)
        {
            Logger.Log("Navigate2(1 arg) err: " + ex1.Message);
            try
            {
                Type t = com.GetType();
                object missing = Type.Missing;
                t.InvokeMember("Navigate2", BindingFlags.InvokeMethod, null, com,
                    new object[] { path, missing, missing, missing, missing });
                return true;
            }
            catch (Exception ex2)
            {
                Logger.Log("Navigate2(5 args) err: " + ex2.Message);
                return false;
            }
        }
    }

    static bool WaitArrived(IntPtr hwnd, string path, int timeoutMs)
    {
        string want;
        try { want = new Uri(path).LocalPath.TrimEnd('\\').ToLowerInvariant(); }
        catch (Exception) { want = path.ToLowerInvariant(); }

        int waited = 0;
        while (waited < timeoutMs)
        {
            Thread.Sleep(120);
            waited += 120;
            foreach (ShellItem it in EnumShellItems())
            {
                if (it.Hwnd != hwnd) continue;
                if (string.IsNullOrEmpty(it.Url)) continue;
                if (!it.Url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    string p = new Uri(it.Url).LocalPath.TrimEnd('\\').ToLowerInvariant();
                    if (p == want) return true;
                }
                catch (Exception) { }
            }
        }
        return false;
    }

    static bool SetClipboard(string text)
    {
        for (int i = 0; i < 5; i++)
        {
            try { Clipboard.SetText(text); return true; }
            catch (Exception) { Thread.Sleep(100); }
        }
        return false;
    }

    static string GetPathForWindow(IntPtr hwnd)
    {
        try
        {
            Type t = Type.GetTypeFromProgID("Shell.Application");
            if (t == null) return null;
            object shell = Activator.CreateInstance(t);
            object wins = t.InvokeMember("Windows", BindingFlags.InvokeMethod, null, shell, null);
            if (wins == null) return null;

            Type wt0 = wins.GetType();
            int count = Convert.ToInt32(wt0.InvokeMember("Count", BindingFlags.GetProperty, null, wins, null));

            for (int i = 0; i < count; i++)
            {
                object w = null;
                try { w = wt0.InvokeMember("Item", BindingFlags.InvokeMethod, null, wins, new object[] { i }); }
                catch (Exception) { continue; }
                if (w == null) continue;

                try
                {
                    Type wt = w.GetType();
                    long wh = Convert.ToInt64(wt.InvokeMember("HWND", BindingFlags.GetProperty, null, w, null));
                    if (new IntPtr(wh) != hwnd) continue;

                    string url = wt.InvokeMember("LocationURL", BindingFlags.GetProperty, null, w, null) as string;
                    if (!string.IsNullOrEmpty(url))
                        Logger.Log("url = " + url);
                    if (string.IsNullOrEmpty(url)) return null;
                    if (!url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return null;
                    return new Uri(url).LocalPath;
                }
                catch (Exception) { }
            }
        }
        catch (Exception ex) { Logger.Log("shell enum err: " + ex.Message); }
        return null;
    }

    public static IntPtr FindOtherExplorer(IntPtr exclude)
    {
        List<IntPtr> found = new List<IntPtr>();
        Native.EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (h == exclude) return true;
            if (!Native.IsWindowVisible(h)) return true;
            StringBuilder sb = new StringBuilder(256);
            Native.GetClassName(h, sb, sb.Capacity);
            if (sb.ToString() != HookWindow.EXPLORER_CLASS) return true;
            found.Add(h);
            return true;
        }, IntPtr.Zero);

        return found.Count > 0 ? found[0] : IntPtr.Zero;
    }
}

static class AutoStart
{
    public static string LnkPath
    {
        get
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                "TabMerger.lnk");
        }
    }

    public static string ExePath
    {
        get { return System.Reflection.Assembly.GetExecutingAssembly().Location; }
    }

    public static bool IsEnabled()
    {
        try { return File.Exists(LnkPath); }
        catch (Exception) { return false; }
    }

    public static void Enable()
    {
        try
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) { Logger.Log("autostart: WScript.Shell 不可用"); return; }
            object ws = Activator.CreateInstance(t);
            object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, ws, new object[] { LnkPath });
            Type st = sc.GetType();

            st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { ExePath });
            st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(ExePath) });
            st.InvokeMember("WindowStyle", BindingFlags.SetProperty, null, sc, new object[] { 7 });
            st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { "资源管理器标签合并" });
            st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);

            Logger.Log("autostart enabled -> " + ExePath);
        }
        catch (Exception ex) { Logger.Log("autostart enable err: " + ex.Message); }
    }

    public static void Disable()
    {
        try
        {
            if (File.Exists(LnkPath)) File.Delete(LnkPath);
            Logger.Log("autostart disabled");
        }
        catch (Exception ex) { Logger.Log("autostart disable err: " + ex.Message); }
    }

    // 程序被移动到别的目录后，运行一次就把快捷方式指向新位置
    public static void SyncIfEnabled()
    {
        if (!IsEnabled()) return;
        try
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object ws = Activator.CreateInstance(t);
            object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, ws, new object[] { LnkPath });
            Type st = sc.GetType();
            string cur = st.InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null) as string;

            if (!string.Equals(cur, ExePath, StringComparison.OrdinalIgnoreCase))
            {
                Logger.Log("autostart path changed: " + cur + " -> " + ExePath);
                Enable();
            }
        }
        catch (Exception ex) { Logger.Log("autostart sync err: " + ex.Message); }
    }
}

static class TextScaleFix
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, string lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    // 登录后把"文本大小"设置重新广播一次，尽量让资源管理器按已保存的 125% 渲染
    public static void Broadcast()
    {
        try
        {
            IntPtr res;
            IntPtr ok = SendMessageTimeout(new IntPtr(0xFFFF) /*HWND_BROADCAST*/, 0x001A /*WM_SETTINGCHANGE*/,
                IntPtr.Zero, "TextScaleFactor", 0x0002 /*SMTO_ABORTIFHUNG*/, 3000, out res);
            Logger.Log("broadcast TextScaleFactor, ret = " + ok.ToString());
        }
        catch (Exception ex) { Logger.Log("broadcast TextScaleFactor err: " + ex.Message); }
    }
}

static class Program
{
    static Mutex _mutex;
    static Watcher _watcher;

    // 说明：曾试过用 ShellItem.Refresh 主动刷新标签视图来治"目录显示为空"，
    // 实测在本版本 Windows 上适得其反 —— 刷新反而把正常列表刷成空白，已全部移除。
    // 需要时手动按 F5 即可。

    [STAThread]
    static void Main()
    {
        // 命令行开关（也方便脚本/测试调用）
        string[] argv = Environment.GetCommandLineArgs();
        if (argv.Length > 1)
        {
            string a = argv[1].TrimStart('/', '-').ToLowerInvariant();
            if (a == "autostart-on") { AutoStart.Enable(); return; }
            if (a == "autostart-off") { AutoStart.Disable(); return; }
            if (a == "autostart-status")
            {
                Logger.Log("autostart status = " + AutoStart.IsEnabled() + " | lnk = " + AutoStart.LnkPath + " | exe = " + AutoStart.ExePath);
                return;
            }
            if (a == "preview-on") { PreviewFix.Enable(); return; }
            if (a == "preview-off") { PreviewFix.Disable(); return; }
            if (a == "refresh-f5")
            {
                // 手动救急：给每个已打开窗口按一次 F5，把显示为空白的目录刷回来
                Dictionary<IntPtr, bool> seen = new Dictionary<IntPtr, bool>();
                int n = 0;
                foreach (Watcher.ShellItem it in Watcher.EnumShellItems())
                {
                    if (it.Hwnd == IntPtr.Zero || seen.ContainsKey(it.Hwnd)) continue;
                    seen[it.Hwnd] = true;
                    Native.PostMessage(it.Hwnd, 0x0100, (IntPtr)0x74, IntPtr.Zero);
                    Thread.Sleep(60);
                    Native.PostMessage(it.Hwnd, 0x0101, (IntPtr)0x74, IntPtr.Zero);
                    n++;
                }
                Logger.Log("refresh-f5 -> " + n + " windows");
                return;
            }
            if (a == "preview-status")
            {
                Logger.Log("preview fix status: " + PreviewFix.StatusText());
                return;
            }
        }

        bool created;
        _mutex = new Mutex(true, "Doubao_ExplorerTabMerger_SingleInstance", out created);
        if (!created)
        {
            MessageBox.Show("已经在运行了（看任务栏右下角托盘图标）。", "资源管理器标签合并");
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
        {
            Logger.Log("FATAL: " + e.ExceptionObject);
        };
        Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
        {
            Logger.Log("UI EXCEPTION: " + e.Exception);
        };
        AppDomain.CurrentDomain.ProcessExit += delegate
        {
            Logger.Log("=== process exit ===");
        };

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        Logger.Log("=== start v0.2 ===");
        AutoStart.SyncIfEnabled();   // 程序被挪过位置的话，把自启快捷方式指到新路径
        PreviewFix.SyncIfEnabled();  // 同理，预览处理器的路径也跟着走
        TextScaleFix.Broadcast();    // 登录后重新广播文本大小，试试修"字变小"
        _watcher = new Watcher();

        Application.Run(new ApplicationContext());
    }
}