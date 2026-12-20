using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

// ============================================================
//  预览栏增强（v0.5 精简版）
//
//  只做"接线"：把扩展名接到系统里已有的预览处理器上，
//  自己不再写任何预览处理器（那套在 prevhost 里会拖死资源管理器，
//  2026-12-09 实测 explorer 未响应，已彻底放弃）。
//
//  当前接线范围：
//    - .md / .markdown / .mdown  -> 系统 TXT 预览器（直接看正文）
//    - .json .py .yml 等代码配置  -> 系统 TXT 预览器
//    - .pdf                      -> Edge 的 PDF 预览器（WPS 那个是坏的）
//
//  图片：完全交给系统内置预览，本程序一个字都不写。
//  视频/音频/docx/zip：不碰（系统没有可用处理器，做了会卡）。
//
//  全部写在 HKCU，不需要管理员，托盘取消勾选即恢复原状。
// ============================================================

static class PreviewFix
{
    const string PreviewHandlerGuid = "{8895b1c6-b41f-4c1c-a562-0d564250836f}";
    const string TxtPreviewerClsid = "{1531d583-8375-4d3f-b5fb-d23bbd169f22}";
    const string EdgePdfClsid = "{3A84F9C2-6164-485C-A7D9-4B27F8AC009E}";
    const string WpsBrokenClsid = "{d7ac9243-9d84-4498-8192-d7ad263b63c8}";

    static readonly string[] MdExts = { ".md", ".markdown", ".mdown" };

    // 代码 / 配置 / 日志类：都交给系统 TXT 预览器（显示纯文本）
    static readonly string[] TextExts = {
        ".txt", ".log", ".ini", ".cfg", ".conf", ".properties", ".toml",
        ".json", ".jsonc", ".xml", ".yml", ".yaml", ".reg",
        ".py", ".js", ".ts", ".css", ".scss", ".less", ".html", ".htm",
        ".ps1", ".psm1", ".bat", ".cmd", ".sh", ".bash",
        ".cs", ".java", ".go", ".rs", ".php", ".sql", ".lua", ".vue", ".svelte"
    };

    // ---------------- 基础工具 ----------------

    static void SetHandler(string keyName, string clsid)
    {
        string path = @"Software\Classes\" + keyName + @"\ShellEx\" + PreviewHandlerGuid;
        try
        {
            if (clsid == null)
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(path, false); }
                catch (Exception) { }
            }
            else
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(path))
                    k.SetValue("", clsid, RegistryValueKind.String);
            }
        }
        catch (Exception ex) { Logger.Log("preview set err " + keyName + ": " + ex.Message); }
    }

    static string ReadUserHandler(string keyName)
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\" + keyName + @"\ShellEx\" + PreviewHandlerGuid))
            {
                return k == null ? null : (k.GetValue("") as string);
            }
        }
        catch (Exception) { return null; }
    }

    static string ReadHklmHandler(string keyName)
    {
        try
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(
                @"Software\Classes\" + keyName + @"\ShellEx\" + PreviewHandlerGuid))
            {
                return k == null ? null : (k.GetValue("") as string);
            }
        }
        catch (Exception) { return null; }
    }

    static string ResolveProgId(string ext)
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + ext))
            {
                if (k != null)
                {
                    string v = k.GetValue("") as string;
                    if (!string.IsNullOrEmpty(v)) return v;
                }
            }
        }
        catch (Exception) { }

        try
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"Software\Classes\" + ext))
            {
                if (k != null)
                {
                    string v = k.GetValue("") as string;
                    if (!string.IsNullOrEmpty(v)) return v;
                }
            }
        }
        catch (Exception) { }

        return null;
    }

    static bool HasAnyHandler(string ext)
    {
        if (!string.IsNullOrEmpty(ReadUserHandler(ext))) return true;
        if (!string.IsNullOrEmpty(ReadHklmHandler(ext))) return true;

        string progId = ResolveProgId(ext);
        if (progId != null && progId.Length > 0 && progId[0] != '.')
        {
            if (!string.IsNullOrEmpty(ReadUserHandler(progId))) return true;
            if (!string.IsNullOrEmpty(ReadHklmHandler(progId))) return true;
        }
        return false;
    }

    // ---------------- 对外接口 ----------------

    public static bool IsEnabled()
    {
        try
        {
            string v = ReadUserHandler(".md");
            return v != null && string.Equals(v, TxtPreviewerClsid, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    public static bool Enable()
    {
        try
        {
            // 1) Markdown -> 系统 TXT 预览器
            foreach (string ext in MdExts) SetHandler(ext, TxtPreviewerClsid);

            // 2) 代码 / 配置 / 日志 -> 系统 TXT 预览器（已有处理器的跳过）
            int added = 0;
            foreach (string ext in TextExts)
            {
                if (HasAnyHandler(ext)) continue;
                SetHandler(ext, TxtPreviewerClsid);
                added++;
            }

            // 3) PDF -> Edge PDF 预览器（WPS 那个坏组件或压根没有时才接）
            string pdfMachine = ReadHklmHandler(".pdf");
            bool pdfNeeds = string.Equals(pdfMachine, WpsBrokenClsid, StringComparison.OrdinalIgnoreCase)
                            || string.IsNullOrEmpty(pdfMachine);
            if (pdfNeeds)
            {
                SetHandler(".pdf", EdgePdfClsid);
                string progId = ResolveProgId(".pdf");
                if (progId != null && progId.Length > 0 && progId[0] != '.')
                    SetHandler(progId, EdgePdfClsid);
            }

            Logger.Log("preview: markdown=TXT, 文本新增=" + added + ", pdf=" + (pdfNeeds ? "Edge" : "保持原样"));
            return true;
        }
        catch (Exception ex)
        {
            Logger.Log("preview enable err: " + ex.Message);
            return false;
        }
    }

    public static void Disable()
    {
        foreach (string ext in MdExts) SetHandler(ext, null);
        foreach (string ext in TextExts) SetHandler(ext, null);
        SetHandler(".pdf", null);

        // 早期版本写过的自家处理器注册，一并清掉
        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\CLSID\{8F3C2A17-64D5-4B9E-9C21-5E0A7B3D6F42}", false); }
        catch (Exception) { }

        Logger.Log("preview: 已恢复系统原状");
    }

    public static void SyncIfEnabled()
    {
        if (IsEnabled()) Enable();
    }

    public static string StatusText()
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("enabled=").Append(IsEnabled());
        sb.Append(" | markdown=").Append(ReadUserHandler(".md"));
        sb.Append(" | pdf=").Append(ReadUserHandler(".pdf"));
        return sb.ToString();
    }
}