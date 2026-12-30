using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using FocusSearch.Core.Clipboard;
using FocusSearch.Core.Config;
using FocusSearch.Core.Models;

namespace FocusSearch.App.Services;

/// <summary>
/// 动作执行器。把搜索结果的 ActionId 落到具体操作上。
/// 高风险动作由 UI 先确认，这里只负责执行。
/// </summary>
public sealed class ActionExecutor
{
    private readonly SettingsService _settingsService;
    private readonly ClipboardHistory _clipboard;
    private readonly ClipboardListener _clipboardListener;
    private readonly ThemeManager _theme;

    public ActionExecutor(SettingsService settingsService, ClipboardHistory clipboard,
        ClipboardListener clipboardListener, ThemeManager theme)
    {
        _settingsService = settingsService;
        _clipboard = clipboard;
        _clipboardListener = clipboardListener;
        _theme = theme;
    }

    /// <summary>执行结果提示回调（用于窗口内轻提示）。</summary>
    public Action<string>? Toast { get; set; }

    /// <summary>执行一条结果。返回是否成功。</summary>
    public bool Execute(SearchResult result, string queryKeyword, out string? error)
    {
        error = null;
        var arg = result.ActionArg ?? string.Empty;

        try
        {
            switch (result.ActionId)
            {
                case "app.launch":
                    return Start(arg, result.ActionArguments, out error);

                case "file.open":
                case "folder.open":
                    return Start(arg, null, out error);

                case "file.reveal":
                    return Reveal(arg, out error);

                case "setting.open":
                    return Start(arg, null, out error);

                case "web.search":
                    return Start(arg, null, out error);

                case "clip.copy":
                    return CopyText(arg, out error);

                case "clip.paste":
                    return PasteClipboardItem(result.ClipboardId, out error);

                case "clip.delete":
                    return DeleteClipboardItem(result.ClipboardId, out error);

                case "script.run":
                    return RunScript(arg, queryKeyword, out error);

                case "sys.lock":
                    return Start("rundll32.exe", "user32.dll,LockWorkStation", out error);

                case "sys.logoff":
                    return Start("shutdown.exe", "/l", out error);

                case "sys.restart":
                    return Start("shutdown.exe", "/r /t 0", out error);

                case "sys.shutdown":
                    return Start("shutdown.exe", "/s /t 0", out error);

                case "sys.screenshot":
                    return Start("ms-screenclip:", null, out error);

                case "sys.calc":
                    return Start("calc", null, out error);

                case "sys.settings":
                    return Start("ms-settings:", null, out error);

                case "sys.explorer":
                    return Start("explorer.exe", null, out error);

                case "sys.taskmgr":
                    return Start("taskmgr", null, out error);

                case "sys.theme.dark":
                    ApplyTheme(ThemeMode.Dark);
                    return true;

                case "sys.theme.light":
                    ApplyTheme(ThemeMode.Light);
                    return true;

                case "sys.kill":
                    return KillProcess(queryKeyword, out error);

                case "sys.emptybin":
                    return EmptyRecycleBin(out error);

                case "sys.copy":
                    return CopyText(queryKeyword, out error);

                default:
                    error = $"未知的动作：{result.ActionId}";
                    return false;
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool Start(string target, string? arguments, out string? error)
    {
        error = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true
            };
            if (!string.IsNullOrWhiteSpace(arguments)) psi.Arguments = arguments;

            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            error = $"无法打开：{ex.Message}";
            return false;
        }
    }

    private static bool Reveal(string path, out string? error)
    {
        error = null;
        try
        {
            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
                return true;
            }

            if (!File.Exists(path))
            {
                error = "文件不存在";
                return false;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private bool CopyText(string text, out string? error)
    {
        error = null;
        if (string.IsNullOrEmpty(text))
        {
            error = "没有可复制的内容";
            return false;
        }

        try
        {
            Clipboard.SetText(text);
            _clipboardListener.MarkOwnWrite();
            Toast?.Invoke("已复制到剪贴板");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private bool PasteClipboardItem(long id, out string? error)
    {
        error = null;
        var item = _clipboard.GetById(id);
        if (item is null)
        {
            error = "条目已过期";
            return false;
        }

        try
        {
            switch (item.Kind)
            {
                case ClipboardItemKind.Image when item.ImagePath is not null:
                {
                    var image = new System.Windows.Media.Imaging.BitmapImage();
                    image.BeginInit();
                    image.UriSource = new Uri(item.ImagePath);
                    image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    image.EndInit();
                    Clipboard.SetImage(image);
                    break;
                }
                case ClipboardItemKind.Files when item.Files.Count > 0:
                {
                    var data = new System.Collections.Specialized.StringCollection();
                    foreach (var f in item.Files) data.Add(f);
                    Clipboard.SetFileDropList(data);
                    break;
                }
                default:
                    Clipboard.SetText(item.Text ?? string.Empty);
                    break;
            }

            _clipboardListener.MarkOwnWrite();
            Toast?.Invoke("已放回剪贴板，可直接粘贴");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private bool DeleteClipboardItem(long id, out string? error)
    {
        error = null;
        if (!_clipboard.Remove(id))
        {
            error = "条目已过期";
            return false;
        }

        Toast?.Invoke("已删除该条记录");
        return true;
    }

    private bool RunScript(string name, string queryKeyword, out string? error)
    {
        error = null;
        var script = _settingsService.Current.ScriptActions
            .FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

        if (script is null)
        {
            error = "找不到该脚本动作";
            return false;
        }

        try
        {
            var args = script.Arguments.Replace("{query}", queryKeyword);
            var psi = new ProcessStartInfo
            {
                FileName = script.Command,
                Arguments = args,
                UseShellExecute = true,
                WorkingDirectory = script.WorkingDirectory ?? Environment.CurrentDirectory
            };

            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private void ApplyTheme(ThemeMode mode)
    {
        _settingsService.Current.Theme = mode;
        _settingsService.Save();
        _theme.Apply(mode);
        Toast?.Invoke(mode == ThemeMode.Dark ? "已切换到深色主题" : "已切换到浅色主题");
    }

    private static bool KillProcess(string keyword, out string? error)
    {
        error = null;
        var name = keyword.Trim();
        if (string.IsNullOrEmpty(name))
        {
            error = "请在输入框里写要结束的进程名";
            return false;
        }

        // 去掉可能的 .exe 后缀与多余描述
        var tokens = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var target = tokens[^1].Replace(".exe", string.Empty, StringComparison.OrdinalIgnoreCase);

        var processes = Process.GetProcessesByName(target);
        if (processes.Length == 0)
        {
            error = $"没有找到进程 {target}";
            return false;
        }

        foreach (var p in processes)
        {
            try { p.Kill(); } catch (Exception) { /* 权限不足 */ }
            finally { p.Dispose(); }
        }

        return true;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    private static bool EmptyRecycleBin(out string? error)
    {
        error = null;
        try
        {
            // SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND
            var hr = SHEmptyRecycleBin(IntPtr.Zero, null, 0x00000007);
            if (hr != 0)
            {
                error = $"清空回收站失败（{hr:X8}）";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
