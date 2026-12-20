using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using TabMergerPreview;

// 测试宿主：把预览处理器跑到真实 COM 通道上，抓图验证渲染结果
static class PvTest
{
    [DllImport("user32.dll")]
    static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("用法: PvTest.exe <要预览的图片或文件路径> [输出png]");
            return;
        }
        string path = args[0];
        string outPng = args.Length > 1 ? args[1] : "pvtest.png";

        Form f = new Form();
        f.Text = "画布";
        f.ClientSize = new Size(560, 520);
        f.BackColor = Color.White;
        f.Show();
        Application.DoEvents();

        Guid g = new Guid("8F3C2A17-64D5-4B9E-9C21-5E0A7B3D6F42");
        Type t = Type.GetTypeFromCLSID(g, true);
        object o = Activator.CreateInstance(t);
        Console.WriteLine("created: " + (o != null));

        IInitializeWithFile initFile = o as IInitializeWithFile;
        if (initFile != null) initFile.Initialize(path, 0);
        else Console.WriteLine("no IInitializeWithFile");

        IPreviewHandler ph = (IPreviewHandler)o;
        RECT r;
        r.left = 0; r.top = 0; r.right = f.ClientSize.Width; r.bottom = f.ClientSize.Height;
        ph.SetWindow(f.Handle);
        ph.SetRect(ref r);
        ph.DoPreview();

        for (int i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(50); }

        Bitmap bmp = new Bitmap(f.ClientSize.Width, f.ClientSize.Height);
        using (Graphics gr = Graphics.FromImage(bmp))
        {
            IntPtr hdc = gr.GetHdc();
            bool ok = PrintWindow(f.Handle, hdc, 2);
            gr.ReleaseHdc(hdc);
            Console.WriteLine("printwindow: " + ok);
        }
        bmp.Save(outPng, ImageFormat.Png);

        try { ph.Unload(); } catch (Exception) { }
        f.Close();
        Console.WriteLine("done -> " + outPng);
    }
}