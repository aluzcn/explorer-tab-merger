using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// 原型 1：把指定路径，在"已经存在的资源管理器窗口"里用新标签页打开
// 用法： OpenInNewTab.exe "D:\some\folder"
// 退出码：0 成功进标签；2 没有已开的资源管理器窗口（已用原生方式打开）；1 参数错误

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
    public static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
}

static class Program
{
    const string EXPLORER_CLASS = "CabinetWClass";      // 资源管理器主窗口类名
    const string EXPLORER_HOST_CLASS = "ExploreWClass"; // 老式资源管理器窗口

    const byte VK_CONTROL = 0x11;
    const byte VK_T = 0x54;
    const byte VK_L = 0x4C;
    const byte VK_V = 0x56;
    const byte VK_RETURN = 0x0D;
    const byte VK_MENU = 0x12;

    const uint KEYUP = 0x0002;

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length < 1)
        {
            Console.WriteLine("用法: OpenInNewTab.exe \"D:\\目标文件夹\"");
            return 1;
        }

        string target = args[0].Trim().Trim('"');
        if (target.Length == 0)
        {
            Console.WriteLine("路径为空");
            return 1;
        }

        bool isFile = File.Exists(target);
        bool isDir = Directory.Exists(target);
        if (!isFile && !isDir)
        {
            Console.WriteLine("路径不存在: " + target);
            return 1;
        }

        // 文件的话，先定位到它所在的目录（MVP 阶段不进标签选中，先保证目录能开）
        string folder = isDir ? target : Path.GetDirectoryName(target);

        IntPtr host = FindExplorerWindow();
        if (host == IntPtr.Zero)
        {
            Console.WriteLine("没有已打开的资源管理器窗口，交给系统原生打开。");
            try
            {
                if (isFile) System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + target + "\"");
                else System.Diagnostics.Process.Start("explorer.exe", "\"" + folder + "\"");
            }
            catch (Exception ex) { Console.WriteLine("启动失败: " + ex.Message); return 1; }
            return 2;
        }

        Console.WriteLine("目标窗口: 0x" + host.ToString("X"));
        Console.WriteLine("在新标签打开: " + folder);

        if (!ActivateWindow(host))
        {
            Console.WriteLine("警告: 窗口前置失败，仍然继续尝试发送按键。");
        }
        Thread.Sleep(150);

        // Ctrl+T 新建标签
        KeyCombo(VK_T);
        Thread.Sleep(400);

        // Ctrl+L 聚焦地址栏
        KeyCombo(VK_L);
        Thread.Sleep(250);

        // 剪贴板粘贴路径（比模拟逐字输入更稳，避免中文输入法干扰）
        if (!SetClipboard(folder))
        {
            Console.WriteLine("剪贴板写入失败，退出。");
            return 1;
        }
        Thread.Sleep(80);
        KeyCombo(VK_V);
        Thread.Sleep(250);

        // 回车
        Native.keybd_event(VK_RETURN, 0, 0, UIntPtr.Zero);
        Native.keybd_event(VK_RETURN, 0, KEYUP, UIntPtr.Zero);

        Thread.Sleep(200);
        Console.WriteLine("完成。");
        return 0;
    }

    static bool SetClipboard(string text)
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (Exception)
            {
                Thread.Sleep(120);
            }
        }
        return false;
    }

    static void KeyCombo(byte vk)
    {
        Native.keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
        Thread.Sleep(15);
        Native.keybd_event(vk, 0, 0, UIntPtr.Zero);
        Thread.Sleep(15);
        Native.keybd_event(vk, 0, KEYUP, UIntPtr.Zero);
        Thread.Sleep(15);
        Native.keybd_event(VK_CONTROL, 0, KEYUP, UIntPtr.Zero);
    }

    static bool ActivateWindow(IntPtr hWnd)
    {
        if (Native.IsIconic(hWnd))
        {
            Native.ShowWindow(hWnd, 9); // SW_RESTORE
            Thread.Sleep(120);
        }

        uint pid;
        uint tid = Native.GetWindowThreadProcessId(hWnd, out pid);
        uint cur = Native.GetCurrentThreadId();
        bool attached = false;
        if (tid != cur)
        {
            attached = Native.AttachThreadInput(cur, tid, true);
        }

        Native.BringWindowToTop(hWnd);
        bool ok = Native.SetForegroundWindow(hWnd);

        if (attached) Native.AttachThreadInput(cur, tid, false);

        // 前台锁定绕过：模拟一次 Alt 键
        if (!ok || Native.GetForegroundWindow() != hWnd)
        {
            Native.keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
            Native.keybd_event(VK_MENU, 0, KEYUP, UIntPtr.Zero);
            Thread.Sleep(40);
            ok = Native.SetForegroundWindow(hWnd);
            Thread.Sleep(80);
        }

        return Native.GetForegroundWindow() == hWnd;
    }

    static IntPtr FindExplorerWindow()
    {
        IntPtr foreground = Native.GetForegroundWindow();
        List<IntPtr> found = new List<IntPtr>();

        Native.EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (!Native.IsWindowVisible(h)) return true;

            StringBuilder sb = new StringBuilder(256);
            Native.GetClassName(h, sb, sb.Capacity);
            string cls = sb.ToString();
            if (cls != EXPLORER_CLASS && cls != EXPLORER_HOST_CLASS) return true;

            found.Add(h);
            return true;
        }, IntPtr.Zero);

        if (found.Count == 0) return IntPtr.Zero;

        // 优先用当前前台窗口（如果它本身就是资源管理器）
        foreach (IntPtr h in found)
        {
            if (h == foreground) return h;
        }

        // EnumWindows 按 Z 序枚举，第一个就是最上层那个
        return found[0];
    }
}