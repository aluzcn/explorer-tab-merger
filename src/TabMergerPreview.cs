using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using WpfMedia = System.Windows.Media;
using WpfControls = System.Windows.Controls;
using WpfImaging = System.Windows.Media.Imaging;
using WpfHost = System.Windows.Forms.Integration;
using WpfBase = System.Windows;

[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: AssemblyTitle("TabMerger 预览处理器")]

// ============================================================
//  TabMerger 预览处理器
//
//  标准 IPreviewHandler，注册在 HKCU（不动系统、不用管理员），
//  由系统自己的 prevhost.exe 加载，显示位置仍在资源管理器预览栏。
//
//  分工：
//    - 图片：优先系统内置预览，本处理器只是 WPS 抢回时的备胎；
//            另外负责 GDI+ 解不了的 WebP / HEIC / AVIF（走 WIC）
//    - 视频音频：本处理器里嵌 WPF MediaElement，带播放/暂停按钮
//    - SVG：用 IE 内核渲染
// ============================================================

namespace TabMergerPreview
{
    // 诊断日志：写到 %TEMP%\tabmerger-preview.log
    static class PvLog
    {
        static readonly object _lock = new object();
        public static readonly string FilePath = Path.Combine(Path.GetTempPath(), "tabmerger-preview.log");

        public static void Write(string msg)
        {
            lock (_lock)
            {
                try
                {
                    File.AppendAllText(FilePath,
                        DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + Environment.NewLine);
                }
                catch (Exception) { }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int left, top, right, bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct LOGFONTW
    {
        public int lfHeight;
        public int lfWidth;
        public int lfEscapement;
        public int lfOrientation;
        public int lfWeight;
        public byte lfItalic;
        public byte lfUnderline;
        public byte lfStrikeOut;
        public byte lfCharSet;
        public byte lfOutPrecision;
        public byte lfClipPrecision;
        public byte lfQuality;
        public byte lfPitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string lfFaceName;
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("00000114-0000-0000-C000-000000000046")]
    public interface IOleWindow
    {
        void GetWindow(out IntPtr phwnd);
        void ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("8895b1c6-b41f-4c1c-a562-0d564250836f")]
    public interface IPreviewHandler
    {
        void SetWindow(IntPtr hwnd);
        void SetRect(ref RECT rect);
        void DoPreview();
        void Unload();
        void SetFocus();
        void QueryFocus(out IntPtr phwnd);
        [PreserveSig]
        int TranslateAccelerator(ref MSG pmsg);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("196bf9a5-b346-4ef0-aa1e-5dcdb76768b1")]
    public interface IPreviewHandlerVisuals
    {
        void SetBackgroundColor(uint color);
        void SetFont(ref LOGFONTW plf);
        void SetTextColor(uint color);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("b7d14566-0509-4cce-a71f-0a554233bd9b")]
    public interface IInitializeWithFile
    {
        void Initialize([MarshalAs(UnmanagedType.LPWStr)] string pszFilePath, uint grfMode);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f")]
    public interface IInitializeWithStream
    {
        void Initialize(IStream pstream, uint grfMode);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE
    {
        public int cx, cy;
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    public interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, out IntPtr ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("7F73BE3F-FB79-493C-A6C7-7EE14E245841")]
    public interface IInitializeWithItem
    {
        void Initialize(IShellItem psi, uint grfMode);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("fc4801a3-2ba9-11cf-a229-00aa003d7352")]
    public interface IObjectWithSite
    {
        void SetSite([MarshalAs(UnmanagedType.IUnknown)] object pUnkSite);
        void GetSite(ref Guid riid, out IntPtr ppvSite);
    }

    // ---------------- 各种预览面板 ----------------

    abstract class PaneBase : Control
    {
        protected string Note;

        public PaneBase()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(250, 249, 247);
        }

        public abstract void LoadFile(string path);

        protected void DrawNote(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            using (SolidBrush b = new SolidBrush(Color.FromArgb(140, 135, 130)))
            using (Font f = new Font("Microsoft YaHei UI", 9f))
            {
                string t = Note == null ? "没有可预览的内容" : Note;
                g.DrawString(t, f, b, new RectangleF(16, 14, Math.Max(40, ClientSize.Width - 32), Math.Max(40, ClientSize.Height - 28)));
            }
        }
    }

    // 静态图片：GDI+ 打不开就退到 WIC（WebP / HEIC / AVIF 靠这个）
    class ImagePane : PaneBase
    {
        Image _img;

        public override void LoadFile(string path)
        {
            DisposeImage();
            try { _img = Load(path); }
            catch (Exception ex) { Note = "打不开这个文件：" + ex.Message; }

            if (_img != null)
                Note = Path.GetFileName(path) + "    " + _img.Width + " x " + _img.Height;
            Invalidate();
        }

        static Image Load(string path)
        {
            try
            {
                byte[] data = File.ReadAllBytes(path);
                return Image.FromStream(new MemoryStream(data), true, true);
            }
            catch (Exception) { }

            return FromWic(path);
        }

        // WIC 解码（WPF 的 Imaging 就是 WIC 的封装）
        static Image FromWic(string path)
        {
            using (FileStream fs = File.OpenRead(path))
            {
                WpfImaging.BitmapDecoder dec = WpfImaging.BitmapDecoder.Create(
                    fs, WpfImaging.BitmapCreateOptions.PreservePixelFormat, WpfImaging.BitmapCacheOption.OnLoad);

                WpfImaging.BitmapSource src = dec.Frames[0];
                if (src.Format != WpfMedia.PixelFormats.Bgra32)
                    src = new WpfImaging.FormatConvertedBitmap(src, WpfMedia.PixelFormats.Bgra32, null, 0);

                int w = src.PixelWidth;
                int h = src.PixelHeight;
                Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    src.CopyPixels(new WpfBase.Int32Rect(0, 0, w, h), bd.Scan0, bd.Stride * h, bd.Stride);
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }
                bmp.SetResolution(96, 96);
                return bmp;
            }
        }

        public void DisposeImage()
        {
            if (_img != null) { try { _img.Dispose(); } catch (Exception) { } _img = null; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.HighQuality;
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            using (SolidBrush bg = new SolidBrush(Color.FromArgb(250, 249, 247)))
                e.Graphics.FillRectangle(bg, ClientRectangle);

            if (_img == null)
            {
                DrawNote(e.Graphics);
                return;
            }

            int pad = 8;
            float sw = (ClientSize.Width - pad * 2) / (float)_img.Width;
            float sh = (ClientSize.Height - pad * 2) / (float)_img.Height;
            float scale = Math.Min(sw, sh);
            if (scale <= 0) scale = 0.01f;

            int w = Math.Max(1, (int)(_img.Width * scale));
            int h = Math.Max(1, (int)(_img.Height * scale));
            int x = (ClientSize.Width - w) / 2;
            int y = (ClientSize.Height - h) / 2;

            e.Graphics.DrawImage(_img, new Rectangle(x, y, w, h));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) DisposeImage();
            base.Dispose(disposing);
        }
    }

    // 视频 / 音频：显示首帧或专辑封面 + 播放按钮，点了交给系统默认播放器
    // （原来在这里嵌 WPF MediaElement 就地播放，在 prevhost 低权限宿主里会把
    //   资源管理器拖死，实测 explorer "未响应"，所以改成这个更稳的做法）
    class MediaPane : PaneBase
    {
        Image _frame;
        string _path;
        bool _isAudio;
        Rectangle _btnRect;

        public static bool IsMedia(string ext)
        {
            switch (ext.ToLowerInvariant())
            {
                case ".mp4": case ".m4v": case ".mov": case ".wmv": case ".avi":
                case ".webm": case ".mkv": case ".mpg": case ".mpeg":
                case ".mp3": case ".wav": case ".flac": case ".m4a":
                case ".aac": case ".ogg": case ".opus": case ".wma":
                    return true;
            }
            return false;
        }

        public override void LoadFile(string path)
        {
            _path = path;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            _isAudio = ext == ".mp3" || ext == ".wav" || ext == ".flac" || ext == ".m4a"
                       || ext == ".aac" || ext == ".ogg" || ext == ".opus" || ext == ".wma";
            try { _frame = ThumbOf(path); }
            catch (Exception ex) { PvLog.Write("MediaPane thumb err: " + ex.Message); }

            Note = null;
            Invalidate();
        }

        // 用系统的缩略图服务取首帧 / 专辑封面
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            void GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object ppv);

        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr hObject);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int ShellExecute(IntPtr hwnd, string op, string file, string pars, string dir, int show);

        const int SIIGBF_BIGGERSIZEOK = 0x01;
        const int SIIGBF_THUMBNAILONLY = 0x08;

        static Image ThumbOf(string path)
        {
            Guid iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
            object o;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out o);
            IShellItemImageFactory f = (IShellItemImageFactory)o;
            SIZE sz;
            sz.cx = 640; sz.cy = 640;
            IntPtr hbm;
            f.GetImage(sz, SIIGBF_THUMBNAILONLY | SIIGBF_BIGGERSIZEOK, out hbm);
            if (hbm == IntPtr.Zero) return null;
            try { return Image.FromHbitmap(hbm); }
            finally { DeleteObject(hbm); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.HighQuality;
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;

            using (SolidBrush bg = new SolidBrush(Color.FromArgb(26, 27, 30)))
                e.Graphics.FillRectangle(bg, ClientRectangle);

            if (Note != null) { DrawNote(e.Graphics); return; }

            // 画面（视频首帧 / 专辑封面）
            if (_frame != null)
            {
                int pad = 10;
                float sw = (ClientSize.Width - pad * 2) / (float)_frame.Width;
                float sh = (ClientSize.Height - pad * 2) / (float)_frame.Height;
                float sc = Math.Min(sw, sh);
                if (sc > 0)
                {
                    int w = Math.Max(1, (int)(_frame.Width * sc));
                    int h = Math.Max(1, (int)(_frame.Height * sc));
                    e.Graphics.DrawImage(_frame, new Rectangle((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h));
                }
            }

            // 中间播放按钮
            int bs = 62;
            _btnRect = new Rectangle((ClientSize.Width - bs) / 2, (ClientSize.Height - bs) / 2, bs, bs);
            using (SolidBrush sh2 = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
                e.Graphics.FillEllipse(sh2, _btnRect);
            using (Pen pen = new Pen(Color.FromArgb(235, 235, 235), 2f))
                e.Graphics.DrawEllipse(pen, _btnRect);
            using (SolidBrush w = new SolidBrush(Color.FromArgb(245, 245, 245)))
            {
                PointF[] tri = new PointF[3];
                tri[0] = new PointF(_btnRect.Left + bs * 0.40f, _btnRect.Top + bs * 0.30f);
                tri[1] = new PointF(_btnRect.Left + bs * 0.40f, _btnRect.Top + bs * 0.70f);
                tri[2] = new PointF(_btnRect.Left + bs * 0.72f, _btnRect.Top + bs * 0.50f);
                e.Graphics.FillPolygon(w, tri);
            }

            // 底部文件名
            using (SolidBrush tb = new SolidBrush(Color.FromArgb(180, 178, 174)))
            using (Font f = new Font("Microsoft YaHei UI", 8.5f))
            {
                string label = Path.GetFileName(_path);
                if (_isAudio) label += "    （音频）";
                e.Graphics.DrawString(label, f, tb, new PointF(10, ClientSize.Height - 24));
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_btnRect.IsEmpty && _btnRect.Contains(e.Location)) Play();
        }

        void Play()
        {
            try
            {
                ShellExecute(IntPtr.Zero, "open", _path, null, Path.GetDirectoryName(_path), 1);
                PvLog.Write("MediaPane shell open " + _path);
            }
            catch (Exception ex) { PvLog.Write("MediaPane open err: " + ex.Message); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _frame != null) { try { _frame.Dispose(); } catch (Exception) { } _frame = null; }
            base.Dispose(disposing);
        }
    }
    // SVG：借 IE 内核渲染
    class SvgPane : PaneBase
    {
        WebBrowser _wb;

        public override void LoadFile(string path)
        {
            try
            {
                _wb = new WebBrowser();
                _wb.ScriptErrorsSuppressed = true;
                _wb.AllowNavigation = true;
                _wb.Dock = DockStyle.Fill;
                Controls.Add(_wb);
                _wb.Navigate(new Uri(path));
                Note = null;
                PvLog.Write("SvgPane navigate ok");
            }
            catch (Exception ex)
            {
                Note = "SVG 预览失败：" + ex.Message;
                PvLog.Write("SvgPane err: " + ex);
                Invalidate();
            }
        }
    }

    // Word 文档：直接读 docx 里的正文 XML，剥掉标签，显示纯文字
    class DocPane : PaneBase
    {
        TextBox _tb;

        public override void LoadFile(string path)
        {
            string text = null;
            try { text = DocxText(path); }
            catch (Exception ex) { Note = "读不了这个文档：" + ex.Message; }

            if (text == null)
            {
                Note = Note ?? "这个文档里没有正文";
                Invalidate();
                return;
            }

            _tb = new TextBox();
            _tb.Multiline = true;
            _tb.ReadOnly = true;
            _tb.ScrollBars = ScrollBars.Vertical;
            _tb.BorderStyle = BorderStyle.None;
            _tb.BackColor = Color.FromArgb(250, 249, 247);
            _tb.ForeColor = Color.FromArgb(48, 46, 44);
            _tb.Font = new Font("Microsoft YaHei UI", 9.5f);
            _tb.Dock = DockStyle.Fill;
            _tb.Text = text;
            _tb.Select(0, 0);
            Controls.Add(_tb);
            Note = null;
        }

        static string DocxText(string path)
        {
            string xml;
            using (ZipArchive zip = ZipFile.OpenRead(path))
            {
                ZipArchiveEntry e = zip.GetEntry("word/document.xml");
                if (e == null) return null;
                using (StreamReader sr = new StreamReader(e.Open(), Encoding.UTF8))
                    xml = sr.ReadToEnd();
            }

            xml = Regex.Replace(xml, @"<w:tab[^>]*/>", "\t");
            xml = Regex.Replace(xml, @"<w:br[^>]*/>", "\n");
            xml = Regex.Replace(xml, @"</w:p>", "\n");
            xml = Regex.Replace(xml, @"<[^>]+>", "");
            xml = System.Net.WebUtility.HtmlDecode(xml);
            return xml.Trim();
        }
    }

    // 压缩包：列出里面的文件清单
    class ZipPane : PaneBase
    {
        ListView _lv;

        public override void LoadFile(string path)
        {
            try
            {
                _lv = new ListView();
                _lv.View = View.Details;
                _lv.FullRowSelect = true;
                _lv.BorderStyle = BorderStyle.None;
                _lv.BackColor = Color.FromArgb(250, 249, 247);
                _lv.Dock = DockStyle.Fill;
                _lv.Columns.Add("名称", 240);
                _lv.Columns.Add("大小", 90, HorizontalAlignment.Right);

                using (ZipArchive zip = ZipFile.OpenRead(path))
                {
                    foreach (ZipArchiveEntry e in zip.Entries)
                    {
                        ListViewItem it = new ListViewItem(e.FullName);
                        it.SubItems.Add(e.Length >= 1024 * 1024
                            ? (e.Length / 1024.0 / 1024.0).ToString("0.0") + " MB"
                            : (e.Length / 1024.0).ToString("0") + " KB");
                        _lv.Items.Add(it);
                    }
                }

                Controls.Add(_lv);
                Note = null;
            }
            catch (Exception ex)
            {
                Note = "读不了这个压缩包：" + ex.Message;
                Invalidate();
                PvLog.Write("ZipPane err: " + ex.Message);
            }
        }
    }

    [ComVisible(true)]
    [Guid("8F3C2A17-64D5-4B9E-9C21-5E0A7B3D6F42")]
    [ClassInterface(ClassInterfaceType.None)]
    [ProgId("TabMergerPreview.ImagePreviewHandler")]
    public class ImagePreviewHandler : IPreviewHandler, IPreviewHandlerVisuals,
        IInitializeWithFile, IInitializeWithStream, IInitializeWithItem, IOleWindow, IObjectWithSite
    {
        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int X, int Y, int cx, int cy, uint uFlags);

        static readonly IntPtr HWND_TOP = IntPtr.Zero;
        const uint SWP_NOZORDER = 0x0004;
        const uint SWP_NOACTIVATE = 0x0010;

        IntPtr _parent;
        RECT _rect;
        PaneBase _pane;
        string _path;
        string _loadedPath;
        IntPtr _site;

        public ImagePreviewHandler()
        {
            PvLog.Write("ctor");
        }

        // ---------- 内部 ----------

        static PaneBase CreatePane(string path)
        {
            string ext = string.IsNullOrEmpty(path) ? "" : Path.GetExtension(path).ToLowerInvariant();
            if (MediaPane.IsMedia(ext)) return new MediaPane();
            if (ext == ".svg") return new SvgPane();
            if (ext == ".docx" || ext == ".docm") return new DocPane();
            if (ext == ".zip") return new ZipPane();
            return new ImagePane();
        }

        void EnsurePane()
        {
            if (_pane != null) return;
            _pane = CreatePane(_path);
            _pane.CreateControl();          // 先建出 HWND
            _pane.Visible = true;
            if (_parent != IntPtr.Zero) SetParent(_pane.Handle, _parent);
            ApplyRect();
            PvLog.Write("pane created, type=" + _pane.GetType().Name + " hwnd=" + _pane.Handle + " parent=" + _parent);
        }

        void ApplyRect()
        {
            if (_pane == null) return;
            int w = Math.Max(1, _rect.right - _rect.left);
            int h = Math.Max(1, _rect.bottom - _rect.top);
            SetWindowPos(_pane.Handle, HWND_TOP, _rect.left, _rect.top, w, h, SWP_NOACTIVATE);
        }

        void Release()
        {
            if (_pane != null)
            {
                try
                {
                    SetParent(_pane.Handle, IntPtr.Zero);
                    _pane.Visible = false;
                    _pane.Dispose();
                }
                catch (Exception) { }
                _pane = null;
            }
            _loadedPath = null;
        }

        // ---------- IInitializeWithFile ----------

        public void Initialize(string pszFilePath, uint grfMode)
        {
            _path = pszFilePath;
            PvLog.Write("Initialize(file) " + pszFilePath);
        }

        // ---------- IInitializeWithItem ----------

        public void Initialize(IShellItem psi, uint grfMode)
        {
            try
            {
                IntPtr psz = IntPtr.Zero;
                psi.GetDisplayName(0x80058000, out psz);   // SIGDN_FILESYSPATH
                _path = Marshal.PtrToStringUni(psz);
                if (psz != IntPtr.Zero) Marshal.FreeCoTaskMem(psz);
                PvLog.Write("Initialize(item) " + _path);
            }
            catch (Exception ex) { PvLog.Write("Initialize(item) err: " + ex.Message); }
        }

        // ---------- IInitializeWithStream ----------

        public void Initialize(IStream pstream, uint grfMode)
        {
            PvLog.Write("Initialize(stream)");
            try
            {
                System.Runtime.InteropServices.ComTypes.STATSTG st;
                pstream.Stat(out st, 0);
                byte[] buf = new byte[st.cbSize];
                pstream.Read(buf, buf.Length, IntPtr.Zero);
                string tmp = Path.Combine(Path.GetTempPath(), "tabmerger_pv_" + Guid.NewGuid().ToString("N") + ".img");
                File.WriteAllBytes(tmp, buf);
                _path = tmp;
                PvLog.Write("Initialize(stream) dumped " + buf.Length + " bytes");
            }
            catch (Exception ex) { PvLog.Write("Initialize(stream) err: " + ex.Message); }
        }

        // ---------- IPreviewHandler ----------

        public void SetWindow(IntPtr hwnd)
        {
            _parent = hwnd;
            PvLog.Write("SetWindow " + hwnd);
            if (_pane != null) SetParent(_pane.Handle, hwnd);
        }

        public void SetRect(ref RECT rect)
        {
            _rect = rect;
            PvLog.Write("SetRect " + rect.left + "," + rect.top + "," + rect.right + "," + rect.bottom);
            ApplyRect();
        }

        public void DoPreview()
        {
            try
            {
                EnsurePane();
                if (!string.IsNullOrEmpty(_path) && File.Exists(_path))
                {
                    if (!string.Equals(_path, _loadedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        _pane.LoadFile(_path);
                        _loadedPath = _path;
                    }
                }
                _pane.Invalidate();
                PvLog.Write("DoPreview ok, path=" + _path);
            }
            catch (Exception ex)
            {
                PvLog.Write("DoPreview err: " + ex);
            }
        }

        public void Unload()
        {
            PvLog.Write("Unload");
            Release();
        }

        public void SetFocus()
        {
            if (_pane != null)
            {
                try { _pane.Focus(); } catch (Exception) { }
            }
        }

        public void QueryFocus(out IntPtr phwnd)
        {
            phwnd = _pane != null ? _pane.Handle : IntPtr.Zero;
        }

        public int TranslateAccelerator(ref MSG pmsg)
        {
            return 1;   // S_FALSE：不处理，交给宿主
        }

        // ---------- IPreviewHandlerVisuals ----------

        public void SetBackgroundColor(uint color)
        {
            if (_pane != null)
            {
                _pane.BackColor = ColorTranslator.FromWin32((int)color);
                _pane.Invalidate();
            }
        }

        public void SetFont(ref LOGFONTW plf) { }

        public void SetTextColor(uint color) { }

        // ---------- IOleWindow ----------

        public void GetWindow(out IntPtr phwnd)
        {
            phwnd = _pane != null ? _pane.Handle : IntPtr.Zero;
        }

        public void ContextSensitiveHelp(bool fEnterMode) { }

        // ---------- IObjectWithSite ----------

        public void SetSite(object pUnkSite)
        {
            _site = IntPtr.Zero;
        }

        public void GetSite(ref Guid riid, out IntPtr ppvSite)
        {
            ppvSite = IntPtr.Zero;
        }
    }
}

