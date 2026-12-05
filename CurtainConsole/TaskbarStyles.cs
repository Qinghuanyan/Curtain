using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Curtain;

/// <summary>
/// 任务栏移除（WS_EX_TOOLWINDOW）由**控制台跨进程**完成。
///
/// 为什么搬出来：injector2 的实测结论——在被注入的 Chromium 里做 SetWindowPos 这类窗口操作，
/// 目标会当场 fail-fast（0xc0000409，异常数据 0xa）。分界线：只有 Windows 规定"必须由窗口所属
/// 进程调用"的 SetWindowDisplayAffinity 值得注入，其余一律在外面做。
///
/// 原始样式必须落盘：控制台可能退出后重开，而窗口还在（样式也许还是我们改过的）。
/// </summary>
internal static class TaskbarStyles
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    private sealed record Entry(int Pid, string ClassName, long Style);

    /// <summary>hwnd -> 我们改之前的样子。跨进程持久化，否则控制台重启后无法还原。</summary>
    private static readonly Dictionary<IntPtr, Entry> Saved = new();
    private static bool _loaded;

    private static string StatePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Curtain", "window-style.json");

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, StringBuilder buffer, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder buffer, int count);

    internal static string ClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        return GetClassNameW(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : string.Empty;
    }

    internal static string Title(IntPtr hwnd)
    {
        var sb = new StringBuilder(512);
        return GetWindowTextW(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : string.Empty;
    }

    internal static List<(IntPtr Hwnd, int Pid)> VisibleWindows()
    {
        var list = new List<(IntPtr, int)>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (GetWindowThreadProcessId(hwnd, out var pid) == 0) return true;
            list.Add((hwnd, (int)pid));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;

        try
        {
            if (!File.Exists(StatePath)) return;

            var raw = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(StatePath));
            if (raw is null) return;

            foreach (var (key, entry) in raw)
            {
                if (!long.TryParse(key, out var value)) continue;
                Saved[(IntPtr)value] = entry;
            }
        }
        catch
        {
            // 状态文件坏了只影响还原，不影响主流程。
        }
    }

    private static void Persist()
    {
        try
        {
            var directory = Path.GetDirectoryName(StatePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var raw = new Dictionary<string, Entry>();
            foreach (var (hwnd, entry) in Saved) raw[((long)hwnd).ToString()] = entry;

            File.WriteAllText(StatePath, JsonSerializer.Serialize(raw, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 同上：落盘失败不阻断操作。
        }
    }

    /// <summary>需要移出任务栏时调用；幂等。</summary>
    internal static bool Apply(IntPtr hwnd)
    {
        EnsureLoaded();

        var style = GetWindowLongPtrW(hwnd, GWL_EXSTYLE).ToInt64();
        var alreadyHidden = (style & WS_EX_TOOLWINDOW) != 0 && (style & WS_EX_APPWINDOW) == 0;

        if (alreadyHidden && !Saved.ContainsKey(hwnd)) return false; // 本来就没有任务栏项，不是我们改的
        if (Saved.ContainsKey(hwnd) && style == Saved[hwnd].Style) return false;

        if (!Saved.ContainsKey(hwnd)) Saved[hwnd] = new Entry(GetPid(hwnd), ClassName(hwnd), style);

        var wanted = (style & ~WS_EX_APPWINDOW) | WS_EX_TOOLWINDOW;
        if (wanted == style)
        {
            Persist();
            return false;
        }

        SetWindowLongPtrW(hwnd, GWL_EXSTYLE, (IntPtr)wanted);
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        Persist();
        return true;
    }

    /// <summary>恢复某个窗口（仅当我们改过它）。</summary>
    internal static bool Revert(IntPtr hwnd)
    {
        EnsureLoaded();
        if (!Saved.TryGetValue(hwnd, out var entry)) return false;

        if (!IsWindow(hwnd) || !string.Equals(ClassName(hwnd), entry.ClassName, StringComparison.Ordinal))
        {
            Saved.Remove(hwnd); // 窗口没了或句柄被复用：丢弃记录，绝不盲改别人的窗口
            Persist();
            return false;
        }

        SetWindowLongPtrW(hwnd, GWL_EXSTYLE, (IntPtr)entry.Style);
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        Saved.Remove(hwnd);
        Persist();
        return true;
    }

    /// <summary>把本机改过的窗口全部还原（脱离注入 / 完全还原 / 规则清空）。</summary>
    internal static int RestoreAll()
    {
        EnsureLoaded();

        var count = 0;
        foreach (var hwnd in new List<IntPtr>(Saved.Keys))
        {
            if (!IsWindow(hwnd)) { Saved.Remove(hwnd); continue; }
            if (Revert(hwnd)) count++;
        }

        Persist();
        return count;
    }

    internal static int AppliedCount { get { EnsureLoaded(); return Saved.Count; } }

    private static int GetPid(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        return (int)pid;
    }
}
