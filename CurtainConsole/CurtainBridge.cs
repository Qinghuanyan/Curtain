using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Curtain;

/// <summary>
/// 控制台与载荷之间的唯一接口。
/// 只走两条路：注册表配置键（读写）与只读查询（进程/窗口枚举、注入状态）。
/// 不新增命名管道、不建监听端口。
/// </summary>
internal static class Bridge
{
    private const string ConfigSubKey = @"SOFTWARE\$7cconfig";
    private const string HidePrefix = "$7c";

    private static readonly (string Kind, string Label)[] Groups =
    {
        ("process_names", "进程名"),
        ("paths", "文件路径"),
        ("registry_paths", "注册表路径"),
        ("service_names", "服务名"),
        ("user_names", "用户名"),
        ("tcp_local", "TCP 本地端口"),
        ("tcp_remote", "TCP 远端端口"),
        ("udp", "UDP 端口"),
        ("startup", "启动项"),
        ("window_rules", "窗口规则")
    };

    private static readonly string[] ObjectGroups =
    {
        "paths", "registry_paths", "service_names", "user_names",
        "tcp_local", "tcp_remote", "udp", "startup"
    };

    // 常见程序的中文名，只用于显示；找不到就用去掉 .exe 的进程名。
    private static readonly Dictionary<string, string> FriendlyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WeChat.exe"] = "微信",
        ["Weixin.exe"] = "微信",
        ["WeChatAppEx.exe"] = "微信小程序",
        ["QQ.exe"] = "QQ",
        ["msedge.exe"] = "Edge",
        ["chrome.exe"] = "Chrome",
        ["firefox.exe"] = "Firefox",
        ["Code.exe"] = "VS Code",
        ["devenv.exe"] = "Visual Studio",
        ["notepad.exe"] = "记事本",
        ["explorer.exe"] = "资源管理器",
        ["Taskmgr.exe"] = "任务管理器",
        ["WindowsTerminal.exe"] = "终端",
        ["powershell.exe"] = "PowerShell",
        ["pwsh.exe"] = "PowerShell 7",
        ["cmd.exe"] = "命令提示符",
        ["wps.exe"] = "WPS",
        ["et.exe"] = "WPS 表格",
        ["wpp.exe"] = "WPS 演示",
        ["WINWORD.EXE"] = "Word",
        ["EXCEL.EXE"] = "Excel",
        ["POWERPNT.EXE"] = "PowerPoint",
        ["Spotify.exe"] = "Spotify",
        ["Discord.exe"] = "Discord",
        ["Telegram.exe"] = "Telegram",
        ["DingTalk.exe"] = "钉钉",
        ["Feishu.exe"] = "飞书",
        ["WXWork.exe"] = "企业微信",
        ["Bilibili.exe"] = "哔哩哔哩",
        ["CurtainConsole.exe"] = "Curtain 控制台"
    };

    private static readonly List<(string Time, string Text)> Log = new();

    // 最近一次注入尝试的结局（pid → 三态标签）。界面用它解释"为什么这一行没生效"。
    private static readonly Dictionary<int, string> LastInjection = new();

    // 注入台账：界面只检查自己注入过的 pid，不再每次刷新扫全机（246 个进程 ≈ 40–60ms）。
    private static readonly HashSet<int> Ledger = new();

    // 正在后台注入的 pid：界面据此显示"处理中"，命令本身立刻返回。
    private static readonly HashSet<int> Pending = new();

    private static readonly object StateGate = new();
    private static bool _seeded;

    /// <summary>后台注入完成时触发；主窗口把它转发成 WebView 事件，界面再刷新一次。</summary>
    public static event Action<string>? StateChanged;

    /// <summary>
    /// 无界面模式（--exec / --state）下设为 true：命令返回前等后台注入收尾。
    /// GUI 保持 false，命令立即返回，结果通过 StateChanged 事件补上。
    /// </summary>
    public static bool WaitForPending { get; set; }

    /// <summary>关闭窗口时是否缩到托盘（默认是：关掉窗口不等于退出工具）。</summary>
    public static bool CloseToTray => ReadDword("closetotray", 1) == 1;

    /// <summary>全局热键是否真的注册成功（由主窗口写入；自检用它，而不是配置值）。</summary>
    public static bool HotkeyRegistered { get; set; }

    /// <summary>当前进程是否已提权。注入高权限目标需要管理员；早点区分“没权限”和“受保护”。</summary>
    public static bool IsElevated { get; } = new System.Security.Principal.WindowsPrincipal(
        System.Security.Principal.WindowsIdentity.GetCurrent())
        .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

    /// <summary>托盘提示用的摘要（BuildState 顺带更新，避免再枚举一次进程）。</summary>
    public static string SnapshotHint { get; private set; } = "";

    /// <summary>主窗口订阅：打开"验证防截屏"窗口。</summary>
    public static Action? VerifyWindowRequested;

    /// <summary>主窗口订阅：打开"采集预览"窗口（录屏视角）。</summary>
    public static Action? CapturePreviewRequested;

    private static JsonObject? _updateInfo;
    private static DateTime _updateAt = DateTime.MinValue;

    /// <summary>由主窗口在加载完成后写入，用于查询自身窗口亲和性。</summary>
    public static IntPtr WindowHandle { get; set; }

    /// <summary>热键开关变化时通知主窗口重新注册/注销。</summary>
    public static Action<bool>? HotkeySettingsChanged { get; set; }

    public static bool HotkeyEnabled => ReadDword("hotkey", 1) != 0;

    /// <summary>热键动作：全部隐藏 / 全部恢复。返回给界面做 toast 的结果。</summary>
    public static JsonObject ToggleHideAllFromHotkey() => ToggleHideAll(null);

    private static string Dll64 => Path.Combine(AppContext.BaseDirectory, "payload", "ctcore-x64.dll");
    private static string Dll32 => Path.Combine(AppContext.BaseDirectory, "payload", "ctcore-x86.dll");

    // ------------------------------------------------------------------ 入口

    public static string Handle(string json)
    {
        // 从 UI 线程同步等待 HandleAsync 会死锁（await 的续体排回 Dispatcher），
        // 所以放到线程池上跑，那里没有 SynchronizationContext。
        return Task.Run(() => HandleAsync(json)).GetAwaiter().GetResult();
    }

    public static async Task<string> HandleAsync(string json)
    {
        long id = 0;

        try
        {
            var node = JsonNode.Parse(json)?.AsObject() ?? new JsonObject();
            id = node["id"]?.GetValue<long>() ?? 0;
            var command = node["cmd"]?.GetValue<string>() ?? "";
            var args = node["args"] as JsonObject ?? new JsonObject();

            // 枚举与注入都不快，放到后台线程，界面不会卡住。
            var result = await Task.Run(() => Dispatch(command, args));

            // 无界面模式：命令本身的注入已经被排到后台，进程退出前等它收尾。
            if (WaitForPending) WaitForBackgroundWork();

            return Envelope(id, result, null);
        }
        catch (Exception ex)
        {
            Logger.Write($"命令失败：{ex.Message}");
            return Envelope(id, null, ex.Message);
        }
    }

    private static void WaitForBackgroundWork()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();

        while (watch.ElapsedMilliseconds < 60000)
        {
            lock (StateGate)
            {
                if (Pending.Count == 0) return;
            }

            Thread.Sleep(50);
        }
    }

    private static JsonObject Dispatch(string command, JsonObject args)
    {
        switch (command)
        {
            case "state":
                return BuildState();

            case "setHidePid":
                return SetHidePid(args);

            case "setHideApp":
                return SetHideApp(args);

            case "pickWindow":
                return PickWindow();

            case "emergencyRestore":
            case "fullRestore":
                return FullRestore();

            case "reinjectAll":
                return ReinjectAll();

            case "reinjectPid":
                return ReinjectPid(args["pid"]?.GetValue<int>() ?? 0);

            case "checkUpdate":
                return CheckUpdate();

            case "listWindows":
                return ListWindows();

            case "addWindowRule":
                return AddWindowRule(args);

            case "removeWindowRuleForHwnd":
                return RemoveWindowRuleForHwnd(args);

            case "windowAffinity":
                return WindowAffinityInfo(args);

            case "openVerifyWindow":
                VerifyWindowRequested?.Invoke();
                return new JsonObject { ["ok"] = true, ["summary"] = "已打开验证窗" };

            case "capturePreview":
                CapturePreviewRequested?.Invoke();
                return new JsonObject { ["ok"] = true, ["summary"] = "已打开采集预览" };

            case "setAutoUpdate":
                WriteDword("autoupdate", (args["enabled"]?.GetValue<bool>() ?? false) ? 1 : 0);
                InvalidateCaches();
                return Ok();

            case "downloadUpdate":
                return DownloadUpdate();

            case "openUrl":
                OpenUrl(args["url"]?.GetValue<string>() ?? "");
                return Ok();

            case "prunePids":
                return new JsonObject { ["ok"] = true, ["removed"] = PruneDeadPidRules(force: true) };

            case "setCloseToTray":
                WriteDword("closetotray", (args["enabled"]?.GetValue<bool>() ?? true) ? 1 : 0);
                InvalidateCaches();
                return Ok();

            case "setPaused":
                return SetPaused(args["enabled"]?.GetValue<bool>() ?? false);

            case "togglePause":
                return SetPaused(ReadDword("pause", 0) == 0);

            case "saveProfile":
                return SaveProfile(args["name"]?.GetValue<string>() ?? "");

            case "deleteProfile":
                return DeleteProfile(args["name"]?.GetValue<string>() ?? "");

            case "applyProfile":
                return ApplyProfile(args["name"]?.GetValue<string>() ?? "");

            case "setCapture":
                return SetCapture(args);

            case "setTaskbar":
                return SetTaskbar(args);

            case "addRule":
            {
                var kind = args["kind"]?.GetValue<string>() ?? "";
                var value = args["value"]?.GetValue<string>() ?? "";
                if (value.Length > 0)
                {
                    WriteEntry(kind, value);
                    AddLog($"新增规则 {kind} = {value}");

                    if (ObjectGroups.Contains(kind))
                    {
                        // 对象类规则要靠文件/注册表/服务 hook 才看得到效果，注入观察者。
                        SyncObservers(forceObjects: true);
                    }
                }
                return Ok();
            }

            case "delRule":
            {
                var kind = args["kind"]?.GetValue<string>() ?? "";
                var value = args["value"]?.GetValue<string>() ?? "";
                DeleteEntry(kind, value);
                AddLog($"移除规则 {kind} = {value}");
                return Ok();
            }

            case "injectPids":
            {
                var pids = ReadIntArray(args["pids"]);
                var summary = InjectPids(pids, Injector.FeatureHideProcess, "手动注入");
                return new JsonObject { ["ok"] = true, ["summary"] = summary };
            }

            case "restartElevated":
            {
                // 任务管理器是 High IL 进程，非提权的控制台注入不进去；这里给界面一个"自己提权"的入口。
                var self = Environment.ProcessPath;
                if (self is null) return new JsonObject { ["ok"] = false, ["error"] = "拿不到自身路径" };

                try
                {
                    // 先让出单实例互斥体，否则提权后的新实例会被当成"第二个控制台"直接退出。
                    App.ReleaseSingleInstance();
                    Process.Start(new ProcessStartInfo(self)
                    {
                        UseShellExecute = true,
                        Verb = "runas",
                        Arguments = "--launch"
                    });
                    AddLog("正在以管理员身份重启控制台…");
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(
                        new Action(() => System.Windows.Application.Current.Shutdown()));
                    return new JsonObject { ["ok"] = true, ["summary"] = "已请求以管理员身份重启" };
                }
                catch (Exception ex)
                {
                    AddLog($"提权被拒或失败：{ex.Message}");
                    return new JsonObject { ["ok"] = false, ["error"] = "提权失败：" + ex.Message };
                }
            }

            case "detachAll":
            {
                var (detached, failed) = Injector.DetachAll();
                PauseObserverWatch(); // 规则还在时，看门狗不许立刻把钩子注回去
                TaskbarStyles.RestoreAll(); // 任务栏样式是控制台跨进程改的，卸载荷不会自动还原
                AddLog($"脱离全部注入：成功 {detached}，失败 {failed}");
                return new JsonObject { ["ok"] = true, ["detached"] = detached, ["failed"] = failed };
            }

            case "restoreAll":
                foreach (var (kind, _) in Groups) DeleteGroup(kind);
                DeleteGroup("pid");
                DeleteGroup("capture");
                DeleteGroup("nocapture");
                DeleteGroup("taskbar");
                WriteDword("hidecapture", 0);
                WriteDword("hidetaskbar", 0);
                AddLog("已清空全部显式规则（注入仍在，重启即净）");
                return Ok();

            case "hideAll":
                return ToggleHideAll(true);

            case "showAll":
                return ToggleHideAll(false);

            case "toggleHideAll":
                return ToggleHideAll(null);

            case "exportLog":
            {
                var path = Logger.Export();
                AddLog(path.Length > 0 ? $"日志已导出：{path}" : "日志导出失败");
                return new JsonObject { ["ok"] = path.Length > 0, ["path"] = path };
            }

            case "openLogFolder":
                try
                {
                    Directory.CreateDirectory(Logger.Folder);
                    Process.Start(new ProcessStartInfo(Logger.Folder) { UseShellExecute = true });
                }
                catch { }
                return Ok();

            case "clearLog":
                Log.Clear();
                return Ok();

            case "setHotkey":
            {
                var enabled = args["enabled"]?.GetValue<bool>() ?? true;
                WriteDword("hotkey", enabled ? 1 : 0);
                AddLog(enabled ? "已启用全局热键 Ctrl+Alt+H" : "已停用全局热键");
                HotkeySettingsChanged?.Invoke(enabled);
                return new JsonObject { ["ok"] = true, ["enabled"] = enabled };
            }

            default:
                throw new InvalidOperationException($"未知命令：{command}");
        }
    }

    // ------------------------------------------------------------------ 隐藏 / 采集 / 任务栏

    private static JsonObject SetHide(JsonObject args)
    {
        var pids = ReadIntArray(args["pids"]);
        var desired = args["desired"]?.GetValue<bool>() ?? false;
        var summary = ApplyHide(pids, desired);
        return new JsonObject { ["ok"] = true, ["summary"] = summary };
    }

    private static JsonObject SetHidePid(JsonObject args)
    {
        var pid = args["pid"]?.GetValue<int>() ?? 0;
        var desired = args["desired"]?.GetValue<bool>() ?? false;
        var summary = ApplyHide(new[] { pid }, desired);
        return new JsonObject { ["ok"] = true, ["summary"] = summary };
    }

    private static JsonObject SetHideApp(JsonObject args)
    {
        var name = args["name"]?.GetValue<string>() ?? "";
        var pids = ReadIntArray(args["pids"]);
        var desired = args["desired"]?.GetValue<bool>() ?? false;

        if (name.Length == 0) return Ok();

        return new JsonObject { ["ok"] = true, ["summary"] = ApplyHideApp(name, pids, desired) };
    }

    /// <summary>按应用（进程名）隐藏：重启后仍然生效；同一应用的 pid 规则一并清掉，避免两套规则打架。</summary>
    private static string ApplyHideApp(string name, IReadOnlyCollection<int> pids, bool desired)
    {
        var targets = pids.Count > 0 ? pids.Distinct().ToList() : PidsOf(name);

        if (desired)
        {
            WriteEntry("process_names", name);

            // 名字规则已经覆盖这个应用的所有实例，旧的 pid 规则就是冗余，删掉。
            foreach (var pid in targets) DeletePidEntry(pid);

            AddLog($"隐藏应用 {name}（进程名规则，{targets.Count} 个进程）");

            // 只需要观察者注入；目标进程一个都不碰。
            SyncObservers(forceObjects: false);

            return $"已隐藏 {name}（{targets.Count} 个进程，重启后仍生效）";
        }

        DeleteEntry("process_names", name);
        AddLog($"恢复应用 {name}");

        QueueWork(targets, () =>
        {
            var rules = ReadRules();
            foreach (var pid in targets) ReconcilePid(pid, rules);
        });

        return $"已恢复 {name}";
    }

    /// <summary>
    /// 只保留"自己拥有可见窗口"的进程。窗口样式与采集排除必须由窗口所属进程设置，
    /// 把同名子进程（Chromium 的 renderer/GPU）一起注入既无效又危险。
    /// </summary>
    private static List<int> WindowOwners(IEnumerable<int> pids)
    {
        var owners = new List<int>();

        foreach (var pid in pids.Distinct())
        {
            if (pid <= 0) continue;
            if (CountWindowsOf(pid) > 0) owners.Add(pid);
        }

        // 一个都没有时退回原集合，避免"全都过滤掉"导致规则像没生效。
        return owners.Count > 0 ? owners : pids.Distinct().ToList();
    }

    // ------------------------------------------------------------------ 失效规则清理

    private static long _lastPruneTicks;

    /// <summary>
    /// 删掉指向已退出进程的 pid 规则。pid 规则天生会过期：进程一重启，旧 pid 就悬空，
    /// 不清就会越攒越多（界面还会显示成"部分隐藏"）。
    /// </summary>
    private static int PruneDeadPidRules(bool force = false)
    {
        var now = Environment.TickCount64;
        if (!force && now - Interlocked.Read(ref _lastPruneTicks) < 30000) return 0;
        Interlocked.Exchange(ref _lastPruneTicks, now);

        var removed = 0;

        foreach (var pid in ReadPidGroup())
        {
            if (pid <= 4 || pid == Environment.ProcessId) continue;
            if (IsProcessAlive(pid)) continue;

            DeletePidEntry(pid);
            lock (StateGate)
            {
                Ledger.Remove(pid);
            }

            LastInjection.Remove(pid);
            removed++;
        }

        if (removed > 0)
        {
            AddLog($"清理了 {removed} 条失效 pid 规则");
        }

        return removed;
    }

    /// <summary>观察者（explorer / 任务管理器）里已经注入的个数——进程隐藏是否真的生效看它。</summary>
    /// <summary>某个"查看程序"（任务管理器 / 资源管理器）是否已被接入。界面直接点名，不用内部术语。</summary>
    private static bool ObserverInjected(IReadOnlyDictionary<int, CtHeader> injected, string processName)
    {
        foreach (var p in Process.GetProcessesByName(processName))
        {
            try { if (injected.ContainsKey(p.Id)) return true; }
            finally { p.Dispose(); }
        }

        return false;
    }

    private static int CountObserversInjected(IReadOnlyDictionary<int, CtHeader> injected)
    {
        var count = 0;

        foreach (var name in new[] { "explorer", "Taskmgr" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                try
                {
                    if (injected.ContainsKey(process.Id)) count++;
                }
                finally
                {
                    process.Dispose();
                }
            }
        }

        return count;
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ 窗口拾取 / 紧急复原

    internal static JsonObject PickWindow()
    {
        if (!GetCursorPos(out var point)) return new JsonObject { ["ok"] = false, ["error"] = "读不到光标位置" };

        // 任务栏 / 桌面同样属于 explorer.exe 且标题为空：直接按 WindowFromPoint 取会命中它们
        // （日志里就出现过「拾取窗口：explorer.exe#29772「」」）。先按 z 序找光标下有标题的顶层窗口。
        var hwnd = TopWindowAt(point);
        if (hwnd == IntPtr.Zero) hwnd = WindowFromPoint(point);
        if (hwnd == IntPtr.Zero) hwnd = GetForegroundWindow();

        var root = hwnd != IntPtr.Zero ? GetAncestor(hwnd, GaRoot) : IntPtr.Zero;
        if (root == IntPtr.Zero) root = hwnd;
        if (root == IntPtr.Zero) return new JsonObject { ["ok"] = false, ["error"] = "光标下没有窗口" };

        GetWindowThreadProcessId(root, out var processId);

        var title = new StringBuilder(260);
        GetWindowTextW(root, title, title.Capacity);

        var name = processId > 0 ? ProcessNameOf((int)processId) : string.Empty;
        AddLog($"拾取窗口：{name}#{processId}「{title}」");

        return new JsonObject
        {
            ["ok"] = true,
            ["hwnd"] = root.ToInt64(),
            ["pid"] = processId,
            ["name"] = name,
            ["class"] = ClassOf(root),
            ["title"] = title.ToString()
        };
    }

    private static readonly HashSet<string> ShellWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "NotifyIconOverflowWindow"
    };

    /// <summary>光标下最上层的「可见、有标题、非 shell」顶层窗口；EnumWindows 按 z 序从上到下枚举。</summary>
    private static IntPtr TopWindowAt(Point point)
    {
        var found = IntPtr.Zero;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (ShellWindowClasses.Contains(ClassOf(hwnd))) return true;
            if (GetWindowTextLengthW(hwnd) == 0) return true;
            if (!GetWindowRect(hwnd, out var rect)) return true;
            if (point.X < rect.Left || point.X > rect.Right || point.Y < rect.Top || point.Y > rect.Bottom) return true;

            found = hwnd;
            return false;
        }, IntPtr.Zero);

        return found;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    /// <summary>
    /// 完全还原：清空全部规则（含对象类）、把模式与暂停归零、卸载所有进程里的载荷。
    /// 载荷在卸载前会把自己改过的窗口属性（任务栏样式、采集排除）还原，所以别的程序看到的界面
    /// 与注入前一致——不用重启，也不会留下"某个窗口莫名不在任务栏"这种残留。
    /// </summary>
    private static JsonObject FullRestore()
    {
        var injectedBefore = Injector.CountInjected();

        foreach (var kind in new[] { "pid", "process_names", "capture", "nocapture", "taskbar" })
        {
            DeleteGroup(kind);
        }

        foreach (var kind in ObjectGroups)
        {
            DeleteGroup(kind);
        }

        WriteDword("hidecapture", 0);
        WriteDword("hidetaskbar", 0);
        WriteDword("pause", 0);

        var (detached, failed) = Injector.DetachAll();

        lock (StateGate)
        {
            Ledger.Clear();
            Pending.Clear();
        }

        LastInjection.Clear();
        InvalidateCaches();
        AddLog($"完全还原：清空规则，卸载 {detached} 个进程的载荷（失败 {failed}）");
        RaiseStateChanged("已完全还原");

        return new JsonObject
        {
            ["ok"] = true,
            ["injectedBefore"] = injectedBefore,
            ["detached"] = detached,
            ["failed"] = failed,
            ["summary"] = $"已完全还原：卸载 {detached} 个进程，规则与窗口状态全部复原"
        };
    }

    // ------------------------------------------------------------------ 重新注入 / 更新检查

    /// <summary>规则在、注入没了（重启或重装之后）时，按当前规则把进程重新注入一遍。</summary>
    private static JsonObject ReinjectAll()
    {
        _watchPaused = false; // 「重新注入」就是让用户撤回上一次「脱离注入」：看门狗恢复工作
        var rules = ReadRules();

        // 邮箱：老的版本会把"隐藏"目标也注进去（mask 0x1）；这里把台账里的 pid 一并对齐，
        // DesiredMaskFor 现在对它们返回 0，于是会被卸掉，不再碰目标进程。
        var targets = new HashSet<int>();
        lock (StateGate)
        {
            foreach (var pid in Ledger) targets.Add(pid);
        }

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var name = process.ProcessName + ".exe";

                if (rules.CaptureMode != 0
                    || rules.CaptureNames.Contains(name, StringComparer.OrdinalIgnoreCase)
                    || rules.NoCaptureNames.Contains(name, StringComparer.OrdinalIgnoreCase)
                    || rules.TaskbarMode
                    || rules.TaskbarNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    if (CountWindowsOf(process.Id) > 0) targets.Add(process.Id);
                }
            }
            catch
            {
                // 读不到名字就跳过
            }
            finally
            {
                process.Dispose();
            }
        }

        SyncObservers(forceObjects: rules.HasObjectRules);

        if (targets.Count == 0)
        {
            return new JsonObject { ["ok"] = true, ["count"] = 0, ["summary"] = "任务管理器 / 资源管理器已接入，没有需要对立的进程" };
        }

        QueueWork(targets, () =>
        {
            var current = ReadRules();
            foreach (var pid in targets) ReconcilePid(pid, current);
        });

        return new JsonObject { ["ok"] = true, ["count"] = targets.Count, ["summary"] = $"正在接入任务管理器 / 资源管理器（{targets.Count} 个进程）" };
    }

    private static JsonObject ReinjectPid(int pid)
    {
        if (pid <= 0) return new JsonObject { ["ok"] = false, ["error"] = "缺少 pid" };

        QueueWork(new[] { pid }, () =>
        {
            var rules = ReadRules();
            ReconcilePid(pid, rules);
        });

        return new JsonObject { ["ok"] = true, ["summary"] = $"正在重试 PID {pid}" };
    }

    /// <summary>查 GitHub 最新 Release（5 秒超时；失败只写进结果，不弹窗、不影响界面）。</summary>
    private static JsonObject CheckUpdate()
    {
        // 缓存节点只能属于一个父节点：每次返回克隆，否则第二次嵌进响应就会抛
        // "The node already has a parent"，把后续 state 调用全部打挂。
        if (_updateInfo is not null && (DateTime.UtcNow - _updateAt).TotalMinutes < 30) return (JsonObject)_updateInfo.DeepClone();

        var result = new JsonObject
        {
            ["checked"] = true,
            ["hasUpdate"] = false,
            ["latest"] = BuildInfo.Version,
            ["url"] = "https://github.com/Qinghuanyan/Curtain/releases/latest"
        };

        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CurtainConsole");

            var json = client.GetStringAsync("https://api.github.com/repos/Qinghuanyan/Curtain/releases/latest").GetAwaiter().GetResult();
            var node = JsonNode.Parse(json)?.AsObject();
            var tag = (node?["tag_name"]?.GetValue<string>() ?? string.Empty).TrimStart('v', 'V');

            if (tag.Length > 0)
            {
                result["latest"] = tag;
                result["hasUpdate"] = !string.Equals(tag, BuildInfo.Version, StringComparison.OrdinalIgnoreCase);

                var url = node?["html_url"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(url)) result["url"] = url;
            }
        }
        catch (Exception ex)
        {
            result["error"] = ex.Message;
        }

        _updateInfo = (JsonObject)result.DeepClone();
        _updateAt = DateTime.UtcNow;
        return result;
    }

    private static void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Write($"打开链接失败：{ex.Message}");
        }
    }

    // ------------------------------------------------------------------ 窗口级规则

    private static JsonObject ListWindows()
    {
        var windows = new JsonArray();

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;

            GetWindowThreadProcessId(hwnd, out var processId);
            if (processId == 0) return true;

            windows.Add(new JsonObject
            {
                ["hwnd"] = hwnd.ToInt64(),
                ["pid"] = processId,
                ["name"] = ProcessNameOf((int)processId),
                ["class"] = ClassOf(hwnd),
                ["title"] = TitleOf(hwnd)
            });

            return true;
        }, IntPtr.Zero);

        return new JsonObject { ["ok"] = true, ["windows"] = windows };
    }

    private static JsonObject AddWindowRule(JsonObject args)
    {
        var hwnd = (IntPtr)(args["hwnd"]?.GetValue<long>() ?? 0);
        var mode = args["mode"]?.GetValue<string>() ?? "capture";

        if (hwnd == IntPtr.Zero) return new JsonObject { ["ok"] = false, ["error"] = "缺少窗口句柄" };

        var className = ClassOf(hwnd);
        if (className.Length == 0) return new JsonObject { ["ok"] = false, ["error"] = "取不到窗口类名" };

        var title = TitleOf(hwnd);
        var spec = $"{mode}|{className}|{title}";

        WriteEntry("window_rules", spec);
        AddLog($"窗口规则：{mode} {className}「{title}」");

        GetWindowThreadProcessId(hwnd, out var processId);
        if (processId != 0)
        {
            var pid = (int)processId;
            QueueWork(new[] { pid }, () =>
            {
                var rules = ReadRules();
                ReconcilePid(pid, rules, force: true);
            });
        }

        return new JsonObject { ["ok"] = true, ["summary"] = $"已对「{title}」应用 {mode} 规则" };
    }

    private static JsonObject RemoveWindowRuleForHwnd(JsonObject args)
    {
        var hwnd = (IntPtr)(args["hwnd"]?.GetValue<long>() ?? 0);
        if (hwnd == IntPtr.Zero) return new JsonObject { ["ok"] = false, ["error"] = "缺少窗口句柄" };

        var className = ClassOf(hwnd);
        var title = TitleOf(hwnd);
        var removed = 0;

        foreach (var spec in ReadGroup("window_rules"))
        {
            var parts = spec.Split('|', 3);
            if (parts.Length < 3) continue;
            if (!string.Equals(parts[1], className, StringComparison.OrdinalIgnoreCase)) continue;
            if (parts[2].Length > 0 && !title.Contains(parts[2], StringComparison.OrdinalIgnoreCase)) continue;

            DeleteEntry("window_rules", spec);
            removed++;
        }

        if (removed > 0)
        {
            AddLog($"已移除 {removed} 条匹配「{title}」的窗口规则");

            GetWindowThreadProcessId(hwnd, out var processId);
            if (processId != 0)
            {
                var pid = (int)processId;
                QueueWork(new[] { pid }, () =>
                {
                    var rules = ReadRules();
                    ReconcilePid(pid, rules, force: true);
                });
            }
        }

        return new JsonObject { ["ok"] = true, ["removed"] = removed, ["summary"] = removed > 0 ? $"已移除 {removed} 条窗口规则" : "没有匹配的窗口规则" };
    }

    private static JsonObject WindowAffinityInfo(JsonObject args)
    {
        var pid = args["pid"]?.GetValue<int>() ?? 0;
        var windows = new JsonArray();

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;

            GetWindowThreadProcessId(hwnd, out var processId);
            if (processId != (uint)pid) return true;

            windows.Add(new JsonObject
            {
                ["hwnd"] = hwnd.ToInt64(),
                ["class"] = ClassOf(hwnd),
                ["title"] = TitleOf(hwnd),
                ["affinity"] = GetWindowDisplayAffinity(hwnd, out var affinity) ? (int)affinity : -1
            });

            return true;
        }, IntPtr.Zero);

        return new JsonObject { ["ok"] = true, ["windows"] = windows };
    }

    /// <summary>下载最新便携版到临时目录，并用 Release 里的 SHA256SUMS.txt 校验。</summary>
    private static JsonObject DownloadUpdate()
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CurtainConsole");

            const string sumsUrl = "https://github.com/Qinghuanyan/Curtain/releases/latest/download/SHA256SUMS.txt";
            const string zipUrl = "https://github.com/Qinghuanyan/Curtain/releases/latest/download/Curtain-Portable.zip";

            var sums = client.GetStringAsync(sumsUrl).GetAwaiter().GetResult();
            var expected = sums.Split('\n')
                .Select(line => line.Trim())
                .FirstOrDefault(line => line.EndsWith("Curtain-Portable.zip", StringComparison.OrdinalIgnoreCase))?
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault();

            if (string.IsNullOrWhiteSpace(expected)) return new JsonObject { ["ok"] = false, ["error"] = "Release 里没有 SHA256SUMS.txt 条目" };

            var folder = Path.Combine(Path.GetTempPath(), "curtain-update");
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, "Curtain-Portable.zip");

            var bytes = client.GetByteArrayAsync(zipUrl).GetAwaiter().GetResult();
            File.WriteAllBytes(target, bytes);

            using var sha = System.Security.Cryptography.SHA256.Create();
            var actual = Convert.ToHexString(sha.ComputeHash(bytes));

            var ok = string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
            AddLog(ok ? $"更新包已下载并校验通过：{target}" : $"更新包校验失败（期望 {expected}，实得 {actual}）");

            return new JsonObject
            {
                ["ok"] = ok,
                ["path"] = target,
                ["folder"] = folder,
                ["expected"] = expected,
                ["actual"] = actual,
                ["summary"] = ok ? $"已下载并校验：{target}" : "校验失败，已保留文件供核对"
            };
        }
        catch (Exception ex)
        {
            return new JsonObject { ["ok"] = false, ["error"] = ex.Message };
        }
    }

    // ------------------------------------------------------------------ 全局暂停

    /// <summary>
    /// 暂停 / 恢复：只翻一个 DWORD，规则原样保留。载荷里的配置线程每 3 秒重读一次，
    /// 暂停时拿到的是一份空规则，所以隐藏与窗口状态会在几秒内自己退回去。
    /// </summary>
    private static JsonObject SetPaused(bool paused)
    {
        WriteDword("pause", paused ? 1 : 0);
        InvalidateCaches();
        AddLog(paused ? "已暂停全部规则（规则保留）" : "已恢复全部规则");
        RaiseStateChanged(paused ? "已暂停" : "已恢复");

        return new JsonObject
        {
            ["ok"] = true,
            ["paused"] = paused,
            ["summary"] = paused ? "已暂停：规则保留，隐藏与窗口状态会在 3 秒内退回" : "已恢复：规则重新生效"
        };
    }

    // ------------------------------------------------------------------ 场景（profile）

    private static string ProfilesPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Curtain", "profiles.json");

    private static JsonObject LoadProfiles()
    {
        try
        {
            if (!File.Exists(ProfilesPath)) return new JsonObject();
            var root = JsonNode.Parse(File.ReadAllText(ProfilesPath))?.AsObject();
            return root?["profiles"] as JsonObject ?? new JsonObject();
        }
        catch
        {
            return new JsonObject();
        }
    }

    private static void SaveProfiles(JsonObject profiles)
    {
        var directory = Path.GetDirectoryName(ProfilesPath)!;
        Directory.CreateDirectory(directory);

        // profiles 可能来自上次解析出来的节点，直接挂到新根上会报 "node already has a parent"。
        var root = new JsonObject
        {
            // schema 版本：以后加字段时按它做迁移，老文件（没有这个字段）按 0 处理。
            ["schema"] = 1,
            ["profiles"] = JsonNode.Parse(profiles.ToJsonString())
        };

        File.WriteAllText(ProfilesPath, root.ToJsonString(new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true
        }));
    }

    private static JsonArray ProfileSummary()
    {
        var array = new JsonArray();

        foreach (var (name, node) in LoadProfiles().OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (node is not JsonObject profile) continue;

            array.Add(new JsonObject
            {
                ["name"] = name,
                ["pids"] = (profile["pid"] as JsonArray)?.Count ?? 0,
                ["apps"] = (profile["process_names"] as JsonArray)?.Count ?? 0,
                ["hidecapture"] = profile["hidecapture"]?.GetValue<int>() ?? 0,
                ["hidetaskbar"] = profile["hidetaskbar"]?.GetValue<int>() ?? 0
            });
        }

        return array;
    }

    private static JsonObject SaveProfile(string name)    {
        name = name.Trim();
        if (name.Length == 0) return new JsonObject { ["ok"] = false, ["error"] = "场景名不能为空" };

        var rules = ReadRules();
        var profiles = LoadProfiles();

        var snapshot = new JsonObject
        {
            ["pid"] = ToArray(rules.PidRules),
            ["process_names"] = ToArray(rules.NameRules),
            ["capture"] = ToArray(rules.CaptureNames),
            ["nocapture"] = ToArray(rules.NoCaptureNames),
            ["taskbar"] = ToArray(rules.TaskbarNames),
            ["hidecapture"] = rules.CaptureMode,
            ["hidetaskbar"] = rules.TaskbarMode ? 1 : 0
        };

        // 对象类规则（文件 / 注册表 / 服务 / 连接 / 用户 / 启动项）也要进场景，否则切换后残留。
        foreach (var kind in ObjectGroups)
        {
            snapshot[kind] = ToArray(ReadGroup(kind));
        }

        profiles[name] = snapshot;

        SaveProfiles(profiles);
        var objectCount = ObjectGroups.Sum(kind => ReadGroup(kind).Count);
        AddLog($"已保存场景「{name}」：{rules.PidRules.Count} 个 pid、{rules.NameRules.Count} 个应用、{rules.TaskbarNames.Count} 条任务栏、{objectCount} 条对象规则");

        return new JsonObject { ["ok"] = true, ["summary"] = $"已保存场景「{name}」" };
    }

    private static JsonArray ToArray(System.Collections.IEnumerable values)
    {
        var array = new JsonArray();

        foreach (var value in values)
        {
            switch (value)
            {
                case int number:
                    array.Add(JsonValue.Create(number));
                    break;
                case string text:
                    array.Add(JsonValue.Create(text));
                    break;
            }
        }

        return array;
    }

    private static JsonObject DeleteProfile(string name)
    {
        var profiles = LoadProfiles();
        if (profiles[name] is null) return new JsonObject { ["ok"] = false, ["error"] = "没有这个场景" };

        profiles.Remove(name);
        SaveProfiles(profiles);
        AddLog($"已删除场景「{name}」");

        return new JsonObject { ["ok"] = true, ["summary"] = $"已删除场景「{name}」" };
    }

    private static JsonObject ApplyProfile(string name)
    {
        var profiles = LoadProfiles();
        if (profiles[name] is not JsonObject profile) return new JsonObject { ["ok"] = false, ["error"] = "没有这个场景" };

        foreach (var kind in new[] { "pid", "process_names", "capture", "nocapture", "taskbar" })
        {
            DeleteGroup(kind);
        }

        foreach (var kind in ObjectGroups)
        {
            DeleteGroup(kind);
        }

        foreach (var pid in ReadIntArray(profile["pid"])) WritePidEntry(pid);
        foreach (var value in ReadStringArray(profile["process_names"])) WriteEntry("process_names", value);
        foreach (var value in ReadStringArray(profile["capture"])) WriteEntry("capture", value);
        foreach (var value in ReadStringArray(profile["nocapture"])) WriteEntry("nocapture", value);
        foreach (var value in ReadStringArray(profile["taskbar"])) WriteEntry("taskbar", value);

        foreach (var kind in ObjectGroups)
        {
            foreach (var value in ReadStringArray(profile[kind])) WriteEntry(kind, value);
        }

        WriteDword("hidecapture", profile["hidecapture"]?.GetValue<int>() ?? 0);
        WriteDword("hidetaskbar", profile["hidetaskbar"]?.GetValue<int>() ?? 0);
        InvalidateCaches();

        AddLog($"已应用场景「{name}」");

        // 规则换了，注入状态跟着对齐：不需要 hook 的卸掉，需要的补上。
        var targets = new HashSet<int>();

        lock (StateGate)
        {
            foreach (var pid in Ledger) targets.Add(pid);
        }

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (IsAppTargeted(process.ProcessName + ".exe")) targets.Add(process.Id);
            }
            catch
            {
                // 读不到名字就跳过
            }
            finally
            {
                process.Dispose();
            }
        }

        QueueWork(targets, () =>
        {
            var rules = ReadRules();
            foreach (var pid in targets) ReconcilePid(pid, rules);
        });

        SyncObservers(forceObjects: false);

        return new JsonObject { ["ok"] = true, ["summary"] = $"已应用场景「{name}」" };
    }

    private static bool IsAppTargeted(string name)
    {
        var rules = ReadRules();
        return rules.NameRules.Contains(name, StringComparer.OrdinalIgnoreCase)
               || rules.CaptureNames.Contains(name, StringComparer.OrdinalIgnoreCase)
               || rules.NoCaptureNames.Contains(name, StringComparer.OrdinalIgnoreCase)
               || rules.TaskbarNames.Contains(name, StringComparer.OrdinalIgnoreCase)
               || rules.TaskbarMode;
    }

    private static List<string> ReadStringArray(JsonNode? node)
    {
        var result = new List<string>();
        if (node is not JsonArray array) return result;

        foreach (var item in array)
        {
            var value = item?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(value)) result.Add(value);
        }

        return result;
    }

    /// <summary>按 pid 写隐藏规则（不再写进程名），注入/卸载放到后台线程，界面立刻就回。</summary>
    private static string ApplyHide(IReadOnlyCollection<int> pids, bool desired)
    {
        if (pids.Count == 0) return "没有选中的进程";

        var existing = ReadPidGroup();
        var added = new List<int>();

        foreach (var pid in pids)
        {
            if (desired)
            {
                if (!existing.Contains(pid)) added.Add(pid);
                WritePidEntry(pid);
            }
            else
            {
                DeletePidEntry(pid);
            }
        }

        AddLog(desired ? $"隐藏 {pids.Count} 个进程（按 PID）" : $"恢复 {pids.Count} 个进程");

        if (desired)
        {
            // 进程隐藏靠"查询者"进程里的 hook 过滤：只需要注入观察者（explorer / 任务管理器），
            // 不需要碰目标进程本身。之前连目标一起注入，遇到 Edge/Chrome 这种多进程应用会把
            // 渲染进程也打进去，轻则白付开销，重则标签页崩溃重载——这就是"一注入就像重启"的原因。
            SyncObservers(forceObjects: false);
            return $"已隐藏 {pids.Count} 个进程（任务管理器 / 资源管理器已接入）";
        }

        QueueWork(pids, () =>
        {
            var rules = ReadRules();
            foreach (var pid in pids) ReconcilePid(pid, rules);
        });

        return $"已恢复 {pids.Count} 个进程（后台卸载中）";
    }

    /// <summary>
    /// 后台注入一组 pid。命令立即返回，完成后通过 StateChanged 通知界面刷新。
    /// 失败时按原语义回滚本次已成功的部分，并撤销本次新写的规则。
    /// </summary>
    private static void QueueInjection(IReadOnlyCollection<int> pids, int mask, string reason,
        IReadOnlyCollection<int>? addedRules = null, Action? onDone = null)
    {
        var list = pids.Distinct().ToList();

        lock (StateGate)
        {
            foreach (var pid in list) Pending.Add(pid);
        }

        _ = Task.Run(() =>
        {
            var failures = new List<string>();
            var injected = 0;
            var rolledBack = 0;

            try
            {
                var (results, rollback) = Injector.InjectGroup(list, Dll64, Dll32, mask);
                rolledBack = rollback;

                foreach (var (pid, outcome) in results)
                {
                    AddLog($"{reason} PID {pid}：{outcome.Label}（{outcome.Detail}）");
                    RememberOutcome(pid, outcome);

                    if (outcome.Injected) injected++;
                    else if (outcome.Status is InjectStatus.Unauthorized or InjectStatus.Protected
                             or InjectStatus.Failed or InjectStatus.MissingPayload)
                    {
                        failures.Add($"{ProcessNameOf(pid)} {pid} {outcome.Label}");
                    }

                    lock (StateGate)
                    {
                        if (outcome.Injected) Ledger.Add(pid);
                        else Ledger.Remove(pid);
                    }
                }

                if (rolledBack > 0 && addedRules is not null)
                {
                    // 回滚时把这次新加的规则也撤掉，避免界面显示"已隐藏"但实际没生效。
                    foreach (var pid in addedRules) DeletePidEntry(pid);
                    AddLog($"{reason} 失败，已回滚 {rolledBack} 个进程并撤销新增规则");
                }

                onDone?.Invoke();
            }
            catch (Exception ex)
            {
                failures.Add(ex.Message);
                AddLog($"{reason} 失败：{ex.Message}");
            }
            finally
            {
                lock (StateGate)
                {
                    foreach (var pid in list) Pending.Remove(pid);
                }

                InvalidateCaches();

                var message = failures.Count > 0
                    ? $"{reason}：{string.Join("、", failures.Take(3))}" + (rolledBack > 0 ? $"，已回滚 {rolledBack} 个" : string.Empty)
                    : $"{reason}完成：成功 {injected} 个";

                RaiseStateChanged(message);
            }
        });
    }

    /// <summary>后台做一次轻量状态对齐（例如取消隐藏后的卸载），完成后再通知界面。</summary>
    private static void QueueWork(IReadOnlyCollection<int> pids, Action work)
    {
        var list = pids.Distinct().ToList();

        lock (StateGate)
        {
            foreach (var pid in list) Pending.Add(pid);
        }

        _ = Task.Run(() =>
        {
            try
            {
                work();
            }
            catch (Exception ex)
            {
                AddLog($"对齐失败：{ex.Message}");
            }
            finally
            {
                lock (StateGate)
                {
                    foreach (var pid in list) Pending.Remove(pid);
                }

                InvalidateCaches();
                RaiseStateChanged("状态已更新");
            }
        });
    }

    private static void RaiseStateChanged(string message)
    {
        try
        {
            StateChanged?.Invoke(message);
        }
        catch
        {
            // 界面未就绪时忽略
        }
    }

    private static JsonObject SetCapture(JsonObject args)
    {
        var name = args["name"]?.GetValue<string>() ?? "";
        var desired = args["desired"]?.GetValue<bool>() ?? false;
        var pids = ReadIntArray(args["pids"]);

        if (name.Length == 0) return Ok();

        // 覆盖写进对应子键，并把另一侧的同名条目删掉，保证"一行一个决定"。
        if (desired)
        {
            WriteEntry("capture", name);
            DeleteEntry("nocapture", name);
        }
        else
        {
            WriteEntry("nocapture", name);
            DeleteEntry("capture", name);
        }

        AddLog($"{(desired ? "允许" : "取消")}防截屏 {name}");

        var targets = WindowOwners(pids.Count > 0 ? pids : PidsOf(name));
        if (targets.Count > 0)
        {
            QueueWork(targets, () =>
            {
                var rules = ReadRules();
                foreach (var pid in targets) ReconcilePid(pid, rules, force: true);
            });
        }

        return Ok();
    }

    private static JsonObject SetTaskbar(JsonObject args)
    {
        var name = args["name"]?.GetValue<string>() ?? "";
        var desired = args["desired"]?.GetValue<bool>() ?? false;
        var pids = ReadIntArray(args["pids"]);

        if (name.Length > 0)
        {
            if (desired) WriteEntry("taskbar", name);
            else DeleteEntry("taskbar", name);

            AddLog($"{(desired ? "隐藏" : "恢复")}任务栏 {name}");

            var targets = WindowOwners(pids.Count > 0 ? pids : PidsOf(name));
            if (targets.Count > 0)
            {
                QueueWork(targets, () =>
                {
                    var rules = ReadRules();
                    foreach (var pid in targets) ReconcilePid(pid, rules, force: true);
                });
            }
        }

        return Ok();
    }

    /// <summary>热键：全部隐藏 / 全部恢复。desired 为 null 时按当前状态取反。</summary>
    private static JsonObject ToggleHideAll(bool? desired)
    {
        var pidRules = ReadPidGroup();
        var nameRules = ReadGroup("process_names");
        var isHidden = pidRules.Count > 0 || nameRules.Count > 0;

        if (desired ?? !isHidden)
        {
            // 只挑"有可见窗口"的进程：系统服务、后台进程没有呈现需求，不必碰。
            // 再排除外壳/系统宿主/宿主进程：把它们隐藏掉会让任务栏与开始菜单整体消失。
            var targets = Process.GetProcesses()
                .Where(p => !Injector.IsBulkExcluded(SafeName(p)) && p.Id != Environment.ProcessId)
                .Where(p => CountWindowsOf(p.Id) > 0)
                .Select(p => p.Id)
                .ToList();

            if (targets.Count == 0)
            {
                return new JsonObject { ["ok"] = true, ["hidden"] = false, ["count"] = 0, ["summary"] = "没有带窗口的进程" };
            }

            // 只写规则 + 注入观察者：目标进程一个都不碰，受保护进程也能被过滤掉。
            foreach (var pid in targets) WritePidEntry(pid);

            SyncObservers(forceObjects: false);

            AddLog($"热键：全部隐藏（{targets.Count} 个进程，观察者已就绪）");

            return new JsonObject
            {
                ["ok"] = true,
                ["hidden"] = true,
                ["count"] = targets.Count,
                ["summary"] = $"已隐藏 {targets.Count} 个带窗口的进程"
            };
        }
        else
        {
            DeleteGroup("pid");
            DeleteGroup("process_names");
            AddLog("热键：全部恢复");
            return new JsonObject { ["ok"] = true, ["hidden"] = false, ["count"] = 0, ["summary"] = "隐藏规则已清空" };
        }
    }

    // ------------------------------------------------------------------ 注入与掩码

    /// <summary>按规则算出某进程需要哪些 hook 组。</summary>
    private static int MaskFor(bool hide, bool window, bool objects)
    {
        var mask = 0;
        if (hide) mask |= Injector.FeatureHideProcess;
        // 窗口类需求（采集排除 / 任务栏）只需要维护线程（BIT2）；窗口列表 hook（BIT1）只给观察者。
        if (window) mask |= Injector.FeatureHideCapture;
        if (objects) mask |= Injector.FeatureHideObjects;
        return mask;
    }

    /// <summary>
    /// 纯函数：给定规则与"该进程是否有可见顶层窗口"，算出需要的掩码。
    /// 不读注册表、不枚举窗口、无副作用 —— 这样"19 个同名进程只该有 1 个拿到 0x4"能被断言钉死。
    /// </summary>
    private static int DesiredMaskPure(string processName, RuleSnapshot rules, bool hide, bool hasVisibleWindow)
    {
        // 只有"采集排除"需要载荷：SetWindowDisplayAffinity 被 Windows 限定在窗口所属进程内。
        // 任务栏样式（WS_EX_TOOLWINDOW）已由控制台跨进程处理（TaskbarStyles.cs），
        // 因此任务栏规则不再需要注入目标进程 —— 少注入一个进程就少一分风险。
        var captureWanted = rules.CaptureMode == 2
                             || (rules.CaptureMode == 1 && hide)
                             || rules.CaptureNames.Contains(processName, StringComparer.OrdinalIgnoreCase)
                             || rules.NoCaptureNames.Contains(processName, StringComparer.OrdinalIgnoreCase)
                             || rules.HasWindowLevelRules;

        var windowWanted = captureWanted;

        // 目标进程永远不拿"隐藏"位：进程隐藏由观察者过滤，目标只可能因窗口类规则被注入。
        return MaskFor(hide: false, window: windowWanted && hasVisibleWindow, objects: false);
    }

    private static int DesiredMaskFor(int pid, string processName, RuleSnapshot rules)
    {
        var hide = rules.PidRules.Contains(pid) ||
                   rules.NameRules.Contains(processName, StringComparer.OrdinalIgnoreCase);

        return DesiredMaskPure(processName, rules, hide, CountWindowsOf(pid) > 0);
    }


    /// <summary>一次命令只读一遍规则，避免 per-pid 反复打开注册表子键。</summary>
    private sealed record RuleSnapshot(
        List<int> PidRules,
        List<string> NameRules,
        List<string> CaptureNames,
        List<string> NoCaptureNames,
        List<string> TaskbarNames,
        int CaptureMode,
        bool TaskbarMode,
        bool HasObjectRules,
        bool HasWindowLevelRules)
    {
        public bool HasHideRules => PidRules.Count > 0 || NameRules.Count > 0;

        public bool HasWindowRules => CaptureMode != 0 || TaskbarMode || TaskbarNames.Count > 0 ||
                                      CaptureNames.Count > 0 || NoCaptureNames.Count > 0;
    }

    private static RuleSnapshot ReadRules()
    {
        var captureMode = ReadDword("hidecapture", 0);
        var taskbarMode = ReadDword("hidetaskbar", 0) != 0;

        return new RuleSnapshot(
            ReadPidGroup(),
            ReadGroup("process_names"),
            ReadGroup("capture"),
            ReadGroup("nocapture"),
            ReadGroup("taskbar"),
            captureMode,
            taskbarMode,
            ObjectGroups.Any(kind => ReadGroup(kind).Count > 0),
            ReadGroup("window_rules").Count > 0);
    }

    /// <summary>把单个进程的注入状态对齐到当前规则：不需要任何 hook 就卸掉，需要就补上。</summary>
    private static void ReconcilePid(int pid, RuleSnapshot rules, bool force = false)
    {
        if (pid <= 0 || pid == Environment.ProcessId) return;

        var name = ProcessNameOf(pid);
        var mask = DesiredMaskFor(pid, name, rules);

        if (mask == 0)
        {
            if (Injector.DetachOne(pid)) AddLog($"PID {pid} 不再需要 hook，已脱离");
            return;
        }

        // 已经证实注不进去的（ACG/反注入）不再重试：每次重试都可能把目标进程带走一次。
        lock (StateGate)
        {
            if (_injectBlocked.Contains(pid)) return;
        }

        var outcome = Injector.InjectOne(pid, Dll64, Dll32, mask, force);
        AddLog($"PID {pid} 注入对齐（mask=0x{mask:X}）：{outcome.Label}");

        if (outcome.Status == InjectStatus.Protected)
        {
            lock (StateGate) { _injectBlocked.Add(pid); }
            AddLog($"PID {pid} 有反注入/缓解措施：本会话不再重试（重试可能让该进程崩溃）");
        }

        lock (StateGate)
        {
            if (outcome.Injected) Ledger.Add(pid); else Ledger.Remove(pid);
        }
    }

    /// <summary>观察者：explorer 渲染 Alt-Tab/任务栏，任务管理器枚举进程；它们不注入就看不到隐藏效果。</summary>
    // 观察者看门狗：规则只在"点开关那一刻"同步一次，而任务管理器往往之后才被打开、explorer 也可能重启。
    // 没有看门狗时，后开的观察者拿到的是未过滤的原始结果 —— 进程照样列得出来。
    private static readonly object ObserverGate = new();
    private static readonly Dictionary<string, string> ObserverLogged = new();
    private static System.Threading.Timer? _observerTimer;

    // 「脱离注入」是用户明确要求的"先卸掉"：看门狗不许在 2.5 秒后把它又注回去。
    // 任何规则变更都会清掉这个暂停（走 SyncObservers 的非看门狗路径）。
    private static bool _watchPaused;

    // 已经被证实注入不进去的进程（ACG / 反注入）：同会话内不再尝试，避免反复把目标带走。
    private static readonly HashSet<int> _injectBlocked = new();

    /// <summary>
    /// 任务栏样式维护（跨进程）：规则说要移除的窗口加 WS_EX_TOOLWINDOW，规则撤销的还原。
    /// 载荷只做 WDA，窗口样式由控制台直接改目标 HWND —— 避免在被注入的 Chromium 里做窗口操作
    /// （injector2 实测会让目标 fail-fast 0xc0000409）。
    /// </summary>
    public static string MaintainTaskbarStyles()
    {
        var rules = ReadRules();
        var modeOn = rules.TaskbarMode;
        var applied = 0;
        var reverted = 0;

        foreach (var (hwnd, pid) in TaskbarStyles.VisibleWindows())
        {
            if (pid == Environment.ProcessId || pid <= 0) continue;

            var name = ProcessNameOf(pid);
            if (string.IsNullOrEmpty(name) || Injector.IsExcluded(name)) continue;

            var windowRule = TaskbarWindowRule(hwnd);
            var want = windowRule ?? (modeOn || rules.TaskbarNames.Contains(name, StringComparer.OrdinalIgnoreCase));

            if (want)
            {
                if (TaskbarStyles.Apply(hwnd)) applied++;
            }
            else
            {
                if (TaskbarStyles.Revert(hwnd)) reverted++;
            }
        }

        return $"taskbar applied={applied} reverted={reverted} tracked={TaskbarStyles.AppliedCount}";
    }

    /// <summary>窗口级规则（mode|class|title）：命中返回是否要移出任务栏，未命中返回 null。</summary>
    private static bool? TaskbarWindowRule(IntPtr hwnd)
    {
        foreach (var spec in ReadGroup("window_rules"))
        {
            var parts = spec.Split('|');
            if (parts.Length < 3) continue;

            var mode = parts[0];
            var className = parts[1];
            var title = parts[2];

            if (className.Length > 0 && !string.Equals(TaskbarStyles.ClassName(hwnd), className, StringComparison.OrdinalIgnoreCase)) continue;
            if (title.Length > 0 && TaskbarStyles.Title(hwnd).IndexOf(title, StringComparison.OrdinalIgnoreCase) < 0) continue;

            return mode is "taskbar" or "both";
        }

        return null;
    }

    /// <summary>启动观察者看门狗（幂等）。只在隐藏/对象规则存在时真正干活。</summary>
    public static void StartObserverWatch()
    {
        if (_observerTimer != null) return;

        _observerTimer = new System.Threading.Timer(
            _ =>
            {
                try { SyncObservers(forceObjects: false, fromWatch: true); }
                catch (Exception ex) { Logger.Write($"观察者看门狗异常：{ex.Message}"); }

                try { MaintainTaskbarStyles(); }
                catch (Exception ex) { Logger.Write($"任务栏维护异常：{ex.Message}"); }
            },
            null,
            dueTime: 2000,
            period: 2500);
    }


    /// <summary>「脱离注入」后暂停看门狗，避免它把刚卸掉的钩子又注回去。</summary>
    public static void PauseObserverWatch()
    {
        _watchPaused = true;
        lock (StateGate) { _injectBlocked.Clear(); }
    }

    /// <summary>诊断用：立刻做一次观察者同步（--observers）。</summary>
    public static void SyncObserversNow() => SyncObservers(forceObjects: false);

    /// <summary>诊断用：报告 explorer / 任务管理器是否带 ct 头（排查"任务管理器还看得见"）。</summary>
    public static string ObserverReport()
    {
        var rules = ReadRules();
        var parts = new List<string>();

        foreach (var name in new[] { "explorer", "Taskmgr" })
        {
            var running = Process.GetProcessesByName(name);
            if (running.Length == 0)
            {
                parts.Add(name + "=not-running");
                continue;
            }

            var injected = Injector.ReadInjected(running.Select(p => p.Id).ToArray());
            foreach (var p in running)
            {
                try { parts.Add($"{name}({p.Id})={(injected.ContainsKey(p.Id) ? "injected" : "none")}"); }
                finally { p.Dispose(); }
            }
        }

        var count = rules.PidRules.Count + rules.NameRules.Count;
        return $"elevated={IsElevated} hideRules={count} watchPaused={_watchPaused} " + string.Join(" ", parts);
    }

    private static void SyncObservers(bool forceObjects, bool fromWatch = false)
    {
        if (fromWatch)
        {
            if (_watchPaused) return;
        }
        else
        {
            _watchPaused = false;
        }

        var rules = ReadRules();
        var hideRules = rules.HasHideRules;
        var objects = forceObjects || rules.HasObjectRules;

        if (!hideRules && !objects)
        {
            ObserverLogged.Clear();
            return;
        }

        // 观察者只要"看得见隐藏结果"：进程枚举 + 窗口列表过滤；不需要采集维护能力。
        var mask = 0;
        if (hideRules) mask |= Injector.FeatureHideProcess | Injector.FeatureHideWindow;
        if (objects) mask |= Injector.FeatureHideObjects;

        lock (ObserverGate)
        {
            foreach (var observer in new[] { "explorer", "Taskmgr" })
            {
                foreach (var process in Process.GetProcessesByName(observer))
                {
                    try
                    {
                        var outcome = Injector.InjectOne(process.Id, Dll64, Dll32, mask);

                        lock (StateGate)
                        {
                            if (outcome.Injected) Ledger.Add(process.Id);
                        }

                        if (outcome.Status == InjectStatus.AlreadyCurrent) continue;

                        // 看门狗每 2.5 秒跑一遍：同一"观察者+PID+结局"只记一次，不能刷日志。
                        var logKey = observer + ":" + process.Id;
                        if (ObserverLogged.TryGetValue(logKey, out var lastLabel) && lastLabel == outcome.Label) continue;
                        ObserverLogged[logKey] = outcome.Label;

                        AddLog($"接入 {observer}（{process.Id}）：{outcome.Label}（{outcome.Detail}）");

                        // 任务管理器是 High IL：控制台没提权时 OpenProcess 必然返回 5，
                        // 这不是"进程不存在"，要直接说清为什么任务管理器里还看得见。
                        if (outcome.Status == InjectStatus.Unauthorized && observer == "Taskmgr")
                        {
                            AddLog("任务管理器需要管理员权限才能注入：请右键以管理员身份重新启动控制台。");
                        }
                    }
                    catch (Exception ex)
                    {
                        AddLog($"注入观察者 {observer} 失败：{ex.Message}");
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }
        }
    }

    /// <summary>隐藏规则生效时，给界面一句"为什么任务管理器还看得见"。</summary>
    private static string ObserverHint(IReadOnlyDictionary<int, CtHeader> injected)
    {
        try
        {
            var rules = ReadRules();
            if (!rules.HasHideRules) return string.Empty;

            // 脱离注入后看门狗是暂停的：这时候再说"2 秒内自动补上"就是骗人。
            if (_watchPaused)
                return "已脱离注入（规则仍在）：不会自动重注，点「重新注入」或改一次规则即可恢复。";

            var running = Process.GetProcessesByName("Taskmgr");
            if (running.Length == 0) return string.Empty;

            var anyInjected = false;
            foreach (var p in running)
            {
                try { if (injected.ContainsKey(p.Id)) anyInjected = true; }
                finally { p.Dispose(); }
            }

            if (anyInjected) return string.Empty;
            return IsElevated
                ? "任务管理器还没被注入（2 秒内自动补上）。"
                : "任务管理器是 High IL 进程，当前控制台未提权，注入不进去：右键以管理员身份重新启动控制台。";
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string InjectPids(IEnumerable<int> pids, int mask, string reason)
    {
        var (results, rolledBack) = Injector.InjectGroup(pids, Dll64, Dll32, mask);

        foreach (var (pid, outcome) in results)
        {
            AddLog($"{reason} PID {pid}：{outcome.Label}（{outcome.Detail}）");
            RememberOutcome(pid, outcome);
        }

        if (rolledBack > 0) AddLog($"{reason} 有失败，已回滚 {rolledBack} 个已注入进程");

        var ok = results.Count(r => r.Outcome.Injected);
        var rollbackText = rolledBack > 0 ? $"，已回滚 {rolledBack} 个" : string.Empty;
        return $"成功 {ok} / 共 {results.Count}{rollbackText}";
    }

    /// <summary>--selftest-rules：规则→掩码的判断自检（不需要注入、不需要 GUI、不需要管理员）。</summary>
    public static (string Text, int Failures) RunRuleSelfTest()
    {
        var lines = new List<string>();
        var failures = 0;

        void Check(string name, bool ok, string detail)
        {
            if (!ok) failures++;
            lines.Add($"{(ok ? "PASS" : "FAIL")}  {name}  {detail}");
        }

        static RuleSnapshot Rules(int captureMode = 0, bool taskbarMode = false,
            List<string>? names = null, List<string>? capture = null, List<string>? taskbar = null)
            => new(new List<int>(), names ?? new List<string>(), capture ?? new List<string>(),
                   new List<string>(), taskbar ?? new List<string>(), captureMode, taskbarMode, false, false);

        var none = Rules();
        Check("无规则 → 不注入", DesiredMaskPure("msedge.exe", none, false, true) == 0,
              $"mask=0x{DesiredMaskPure("msedge.exe", none, false, true):X}");

        // 回归点：2026-12-05 给所有同名 Chromium 进程发 0x4，把 renderer 注崩。
        var capAll = Rules(captureMode: 2);
        Check("全局采集 + 有窗口 → 0x4", DesiredMaskPure("msedge.exe", capAll, false, true) == 0x4,
              $"mask=0x{DesiredMaskPure("msedge.exe", capAll, false, true):X}");
        Check("全局采集 + 无窗口 → 0（renderer 不再被注入）", DesiredMaskPure("msedge.exe", capAll, false, false) == 0,
              $"mask=0x{DesiredMaskPure("msedge.exe", capAll, false, false):X}");

        var capByName = Rules(capture: new List<string> { "msedge.exe" });
        Check("按名采集 + 有窗口 → 0x4", DesiredMaskPure("msedge.exe", capByName, false, true) == 0x4,
              $"mask=0x{DesiredMaskPure("msedge.exe", capByName, false, true):X}");
        Check("按名采集 + 无窗口 → 0", DesiredMaskPure("msedge.exe", capByName, false, false) == 0,
              $"mask=0x{DesiredMaskPure("msedge.exe", capByName, false, false):X}");

        var taskbar = Rules(taskbar: new List<string> { "notepad.exe" });
        Check("任务栏规则 + 有窗口 → 0（样式由控制台跨进程做，不注载荷）",
              DesiredMaskPure("notepad.exe", taskbar, false, true) == 0,
              $"mask=0x{DesiredMaskPure("notepad.exe", taskbar, false, true):X}");

        var hideOnly = Rules(names: new List<string> { "msedge.exe" });
        Check("只有隐藏规则 → 目标 mask=0（靠观察者过滤）", DesiredMaskPure("msedge.exe", hideOnly, true, true) == 0,
              $"mask=0x{DesiredMaskPure("msedge.exe", hideOnly, true, true):X}");

        var hideMode = Rules(captureMode: 1);
        Check("采集模式1 + 已隐藏 + 有窗口 → 0x4", DesiredMaskPure("x.exe", hideMode, true, true) == 0x4,
              $"mask=0x{DesiredMaskPure("x.exe", hideMode, true, true):X}");
        Check("采集模式1 + 未隐藏 → 0", DesiredMaskPure("x.exe", hideMode, false, true) == 0,
              $"mask=0x{DesiredMaskPure("x.exe", hideMode, false, true):X}");

        lines.Add($"失败 {failures} 项 / 共 {lines.Count} 项");
        return (string.Join(Environment.NewLine, lines), failures);
    }

    // ------------------------------------------------------------------ 状态

    private static Dictionary<int, CtHeader>? _injectedCache;
    private static DateTime _injectedAt = DateTime.MinValue;

    private static Dictionary<int, CtHeader> GetInjected()
    {
        if (_injectedCache is not null && (DateTime.UtcNow - _injectedAt).TotalSeconds < 2) return _injectedCache;

        List<int>? targets;

        lock (StateGate)
        {
            targets = Ledger.ToList();
        }

        // 第一次刷新做一次全机扫描：认领本进程启动前就存在的注入（例如上次控制台留下的）。
        // 之后只检查台账里的 pid，避免每次点击都扫 246 个进程（约 40–60ms）。
        if (!_seeded || targets.Count == 0)
        {
            var all = Injector.ReadInjected();
            lock (StateGate)
            {
                Ledger.Clear();
                foreach (var pid in all.Keys) Ledger.Add(pid);
            }

            _seeded = true;
            _injectedCache = all;
            _injectedAt = DateTime.UtcNow;
            return all;
        }

        var map = Injector.ReadInjected(targets);

        lock (StateGate)
        {
            // 台账里不再有 header 的 pid 说明已经被卸载/进程退出，移出台账。
            foreach (var pid in targets)
            {
                if (!map.ContainsKey(pid)) Ledger.Remove(pid);
            }
        }

        _injectedCache = map;
        _injectedAt = DateTime.UtcNow;
        return map;
    }

    private static Dictionary<int, List<WindowInfo>>? _windowCache;
    private static DateTime _windowAt = DateTime.MinValue;

    private readonly record struct WindowInfo(string Title, bool Visible);

    private static Dictionary<int, List<WindowInfo>> GetWindows()
    {
        if (_windowCache is not null && (DateTime.UtcNow - _windowAt).TotalSeconds < 3) return _windowCache;

        _windowCache = EnumerateWindows();
        _windowAt = DateTime.UtcNow;
        return _windowCache;
    }

    /// <summary>
    /// 应用显示名。UWP 应用全部跑在 ApplicationFrameHost 里，按进程只能选中"整个 UWP 宿主"，
    /// 所以这里明确标出来，避免用户以为自己只藏了某一个应用。
    /// </summary>
    private static string BuildDisplayName(string name)
    {
        if (string.Equals(name, "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            return "UWP 宿主（勾选=全部 UWP 应用）";
        }

        return FriendlyNames.TryGetValue(name, out var friendly) ? friendly : Path.GetFileNameWithoutExtension(name);
    }

    private static JsonObject BuildState()
    {
        // pid 规则会随进程重启失效，顺手清一遍（30 秒一次，成本可忽略）。
        PruneDeadPidRules();

        var config = new JsonObject
        {
            ["hidecapture"] = ReadDword("hidecapture", 0),
            ["hidetaskbar"] = ReadDword("hidetaskbar", 0),
            ["hotkey"] = ReadDword("hotkey", 1),
            ["closetotray"] = ReadDword("closetotray", 1),
            ["autoupdate"] = ReadDword("autoupdate", 0),
            ["paused"] = ReadDword("pause", 0)
        };

        var captureMode = config["hidecapture"]!.GetValue<int>();
        var taskbarMode = config["hidetaskbar"]!.GetValue<int>() != 0;

        // 规则一次性读进来：原先每个进程都会重新打开 process_names / capture / nocapture 子键，
        // 一次刷新约 900 次注册表组读。
        var rules = ReadRules();
        var hiddenPids = rules.PidRules;
        var hiddenNames = rules.NameRules;
        var captureNames = rules.CaptureNames;
        var noCaptureNames = rules.NoCaptureNames;
        var taskbarNames = rules.TaskbarNames;
        var windows = GetWindows();

        // 进程列表只枚举一次，后面的注入检查与自检都用它。
        var processes = Process.GetProcesses();
        var listedPids = new List<int>(processes.Length);

        foreach (var process in processes)
        {
            try
            {
                listedPids.Add(process.Id);
            }
            catch
            {
                // 读不到 pid 的进程直接跳过。
            }
        }

        var injected = GetInjected();
        var groups = new Dictionary<string, List<Instance>>(StringComparer.OrdinalIgnoreCase);

        foreach (var process in processes)
        {
            string name;
            int pid;

            try
            {
                name = process.ProcessName + ".exe";
                pid = process.Id;
            }
            catch
            {
                // 受保护进程可能连名字都读不到，跳过而不是让整页失败。
                continue;
            }
            finally
            {
                process.Dispose();
            }

            if (pid == Environment.ProcessId) continue;

            var hidden = hiddenPids.Contains(pid) || hiddenNames.Contains(name, StringComparer.OrdinalIgnoreCase);
            var overrideState = captureNames.Contains(name, StringComparer.OrdinalIgnoreCase) ? "on"
                : noCaptureNames.Contains(name, StringComparer.OrdinalIgnoreCase) ? "off"
                : null;

            var capture = overrideState == "on"
                          || (overrideState is null && (captureMode == 2 || (captureMode == 1 && hidden)));

            var taskbar = taskbarMode || taskbarNames.Contains(name, StringComparer.OrdinalIgnoreCase);

            var owned = windows.TryGetValue(pid, out var list) ? list : new List<WindowInfo>();
            var visible = owned.Where(w => w.Visible).ToList();
            var title = visible.Select(w => w.Title).FirstOrDefault(t => t.Length > 0) ?? string.Empty;

            var header = injected.TryGetValue(pid, out var h) ? h : default;
            var injectState = !header.Present ? "none"
                : header.Build == Injector.PayloadBuild ? "current"
                : "stale";

            var instance = new Instance(pid, title, visible.Count, hidden, taskbar, capture, overrideState, injectState, header.Build, header.Mask,
                LastInjection.TryGetValue(pid, out var lastResult) ? lastResult : null);

            if (!groups.TryGetValue(name, out var bucket))
            {
                bucket = new List<Instance>();
                groups[name] = bucket;
            }

            bucket.Add(instance);
        }

        var apps = new JsonArray();

        foreach (var (name, instances) in groups.OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            instances.Sort((a, b) => a.Pid.CompareTo(b.Pid));

            var hiddenCount = instances.Count(i => i.Hidden);
            var captureCount = instances.Count(i => i.Capture);
            var taskbarCount = instances.Count(i => i.Taskbar);
            var currentCount = instances.Count(i => i.InjectState == "current");
            var staleCount = instances.Count(i => i.InjectState == "stale");
            var failureLabels = instances.Select(i => i.LastResult)
                .Where(x => !string.IsNullOrEmpty(x))
                .Distinct()
                .ToList();

            var instanceArray = new JsonArray();
            foreach (var i in instances)
            {
                instanceArray.Add(new JsonObject
                {
                    ["pid"] = i.Pid,
                    ["title"] = i.Title,
                    ["windows"] = i.Windows,
                    ["hidden"] = i.Hidden,
                    ["capture"] = i.Capture,
                    ["taskbar"] = i.Taskbar,
                    ["captureOverride"] = i.CaptureOverride,
                    ["injectState"] = i.InjectState,
                    ["build"] = i.Build,
                    ["mask"] = i.Mask,
                    ["lastResult"] = i.LastResult
                });
            }

            apps.Add(new JsonObject
            {
                ["key"] = name,
                ["display"] = BuildDisplayName(name),
                ["name"] = name,
                ["pids"] = new JsonArray(instances.Select(i => (JsonNode)JsonValue.Create(i.Pid)).ToArray()),
                ["instances"] = instanceArray,
                ["count"] = instances.Count,
                ["windows"] = instances.Sum(i => i.Windows),
                ["hiddenCount"] = hiddenCount,
                ["captureCount"] = captureCount,
                ["taskbarCount"] = taskbarCount,
                ["hidden"] = hiddenCount == instances.Count,
                ["capture"] = captureCount == instances.Count,
                ["taskbar"] = taskbarCount == instances.Count,
                ["nameRule"] = rules.NameRules.Contains(name, StringComparer.OrdinalIgnoreCase),
                ["injectedCurrent"] = currentCount,
                ["injectedStale"] = staleCount,
                ["injectLabel"] = currentCount == instances.Count ? "已注入"
                    : staleCount > 0 ? "已注入（旧版）"
                    : currentCount > 0 ? $"已注入 {currentCount}/{instances.Count}"
                    : failureLabels.Count > 0 ? string.Join(" / ", failureLabels.Take(2))
                    : "未注入"
            });
        }

        var objectEntries = new JsonArray();
        foreach (var (kind, label) in Groups)
        {
            var items = new JsonArray();
            foreach (var item in ReadGroup(kind))
            {
                items.Add(new JsonObject { ["name"] = item, ["meta"] = label });
            }

            objectEntries.Add(new JsonObject
            {
                ["kind"] = kind,
                ["label"] = label,
                ["items"] = items
            });
        }

        var log = new JsonArray();
        foreach (var (time, text) in Log.Take(100))
        {
            log.Add(new JsonObject { ["time"] = time, ["text"] = text });
        }

        SnapshotHint = $"{(config["paused"]!.GetValue<int>() != 0 ? "已暂停 · " : string.Empty)}规则 {rules.PidRules.Count + rules.NameRules.Count} 条 · 已注入 {injected.Count}";

        return new JsonObject
        {
            ["preview"] = false,
            ["version"] = new JsonObject
            {
                ["version"] = BuildInfo.Version,
                ["build"] = BuildInfo.Number,
                ["payloadBuild"] = Injector.PayloadBuild,
                ["time"] = BuildInfo.BuildTime,
                ["display"] = BuildInfo.Display
            },
            ["config"] = config,
            ["apps"] = apps,
            ["injected"] = injected.Count,
            ["injectedStale"] = injected.Values.Count(h => h.Build != Injector.PayloadBuild),
            ["pending"] = PendingArray(),
            ["ruleSummary"] = new JsonObject
            {
                ["hiddenRules"] = rules.PidRules.Count + rules.NameRules.Count,
                ["injected"] = injected.Count,
                ["observers"] = CountObserversInjected(injected),
                ["observerExplorer"] = ObserverInjected(injected, "explorer"),
                ["observerTaskmgr"] = ObserverInjected(injected, "Taskmgr"),
                ["observerHint"] = ObserverHint(injected),
                ["paused"] = config["paused"]!.GetValue<int>()
            },
            ["update"] = _updateInfo is null
                ? new JsonObject { ["checked"] = false, ["hasUpdate"] = false, ["latest"] = BuildInfo.Version }
                : (JsonNode)_updateInfo.DeepClone(),
            ["elevated"] = IsElevated,
            ["profiles"] = ProfileSummary(),
            ["objects"] = objectEntries,
            ["selfcheck"] = BuildSelfCheck(injected.Count, listedPids.Count),
            ["log"] = log,
            ["paths"] = new JsonObject
            {
                ["config"] = @"HKLM\" + ConfigSubKey,
                ["log"] = Logger.TodayFile,
                ["logFolder"] = Logger.Folder,
                ["profiles"] = ProfilesPath
            }
        };
    }

    private sealed record Instance(
        int Pid,
        string Title,
        int Windows,
        bool Hidden,
        bool Taskbar,
        bool Capture,
        string? CaptureOverride,
        string InjectState,
        ushort Build,
        ushort Mask,
        string? LastResult);

    private static JsonArray BuildSelfCheck(int injectedCount, int processCount)
    {
        var rows = new JsonArray();

        void Add(string name, string expected, string actualValue, string verdict)
        {
            rows.Add(new JsonObject
            {
                ["name"] = name,
                ["expected"] = expected,
                ["actual"] = actualValue,
                ["verdict"] = verdict
            });
        }

        Add("载荷版本", $"构建 {Injector.PayloadBuild}",
            $"{BuildInfo.Version} · 控制台 {BuildInfo.Number} / 载荷 {Injector.PayloadBuild}", "pass");

        Add("注入模式", "按需注入（无常驻服务）", $"已注入 {injectedCount} 个进程", "pass");

        var keyReadable = TryOpenConfig(out var key);
        key?.Dispose();
        Add("配置键可读", @"HKLM\" + ConfigSubKey, keyReadable ? "可读" : "不存在或无权限",
            keyReadable ? "pass" : "fail");

        var build = Environment.OSVersion.Version.Build;
        Add("窗口亲和性 API 支持", "build ≥ 19041", build.ToString(), build >= 19041 ? "pass" : "fail");

        var actual = CountProcessesWithNtGetNextProcess();
        Add("进程视图交叉验证", "NtGetNextProcess ≥ 枚举结果",
            $"枚举 {processCount} · NtGetNextProcess {actual}",
            actual >= processCount ? "pass" : "unknown");

        Add("日志落盘", Logger.Folder, File.Exists(Logger.TodayFile) ? "已写入" : "尚无日志",
            Directory.Exists(Logger.Folder) ? "pass" : "unknown");

        var hotkeyOn = ReadDword("hotkey", 1) == 1;
        var hotkeyText = !hotkeyOn ? "已停用"
            : WindowHandle == IntPtr.Zero ? "无界面模式，未注册"
            : HotkeyRegistered ? "已启用" : "注册失败（可能被其它程序占用）";
        Add("全局热键", "Ctrl+Alt+H（可关）", hotkeyText,
            !hotkeyOn || WindowHandle == IntPtr.Zero || HotkeyRegistered ? "pass" : "fail");

        return rows;
    }

    private static string ClassOf(IntPtr hwnd)
    {
        var builder = new StringBuilder(256);
        return GetClassNameW(hwnd, builder, builder.Capacity) > 0 ? builder.ToString() : string.Empty;
    }

    private static string TitleOf(IntPtr hwnd)
    {
        var length = GetWindowTextLengthW(hwnd);
        if (length <= 0) return string.Empty;

        var builder = new StringBuilder(length + 1);
        GetWindowTextW(hwnd, builder, builder.Capacity);
        return builder.ToString();
    }

    private static int QueryOwnAffinity()
    {
        if (WindowHandle == IntPtr.Zero) return -1;
        return GetWindowDisplayAffinity(WindowHandle, out var affinity) ? (int)affinity : -1;
    }

    // ------------------------------------------------------------------ 窗口枚举

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, System.Text.StringBuilder text, int count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hwnd, StringBuilder name, int count);

    // 窗口拾取器：光标位置 → 该点窗口 → 顶层窗口。
    private const uint GaRoot = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static Dictionary<int, List<WindowInfo>> EnumerateWindows()
    {
        var result = new Dictionary<int, List<WindowInfo>>();

        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return true;

            var visible = IsWindowVisible(hwnd);
            var length = GetWindowTextLengthW(hwnd);
            var title = string.Empty;

            if (length > 0)
            {
                var builder = new System.Text.StringBuilder(Math.Min(length + 1, 256));
                GetWindowTextW(hwnd, builder, builder.Capacity);
                title = builder.ToString().Trim();
            }

            var key = (int)pid;
            if (!result.TryGetValue(key, out var list))
            {
                list = new List<WindowInfo>();
                result[key] = list;
            }

            list.Add(new WindowInfo(title, visible));
            return true;
        }, IntPtr.Zero);

        return result;
    }

    private static int CountWindowsOf(int pid)
    {
        var windows = GetWindows();
        return windows.TryGetValue(pid, out var list) ? list.Count(w => w.Visible) : 0;
    }

    // ------------------------------------------------------------------ 注册表

    private static RegistryKey? OpenConfig(bool writable)
    {
        var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return baseKey.OpenSubKey(ConfigSubKey, writable);
    }

    private static bool TryOpenConfig(out RegistryKey? key)
    {
        key = OpenConfig(false);
        return key is not null;
    }

    private static int ReadDword(string name, int fallback)
    {
        using var key = OpenConfig(false);
        var value = key?.GetValue(name);
        return value is int number ? number : fallback;
    }

    private static void WriteDword(string name, int value)
    {
        using var key = OpenConfig(true) ?? CreateConfig();
        key?.SetValue(name, value, RegistryValueKind.DWord);
        InvalidateCaches();
    }

    private static RegistryKey CreateConfig()
    {
        var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return baseKey.CreateSubKey(ConfigSubKey, true);
    }

    private static List<string> ReadGroup(string kind)
    {
        var result = new List<string>();
        using var key = OpenConfig(false);
        using var group = key?.OpenSubKey(kind);
        if (group is null) return result;

        foreach (var name in group.GetValueNames())
        {
            // 约定：条目是 REG_SZ 的**值数据**，值名只是索引。
            if (group.GetValue(name) is string item && item.Length > 0) result.Add(item);
        }

        return result;
    }

    private static List<int> ReadPidGroup()
    {
        var result = new List<int>();
        using var key = OpenConfig(false);
        using var group = key?.OpenSubKey("pid");
        if (group is null) return result;

        foreach (var name in group.GetValueNames())
        {
            if (group.GetValue(name) is int pid && pid > 0) result.Add(pid);
        }

        return result;
    }

    private static void WriteEntry(string kind, string value)
    {
        using var key = OpenConfig(true) ?? CreateConfig();
        using var group = key?.CreateSubKey(kind, true);
        if (group is null) return;

        // 同名条目只保留一条。
        foreach (var name in group.GetValueNames())
        {
            if (group.GetValue(name) is string item && item == value) return;
        }

        var index = 0;
        while (group.GetValue(index.ToString()) is not null) index++;
        group.SetValue(index.ToString(), value, RegistryValueKind.String);
        InvalidateCaches();
    }

    private static void WritePidEntry(int pid)
    {
        if (ReadPidGroup().Contains(pid)) return;

        using var key = OpenConfig(true) ?? CreateConfig();
        using var group = key?.CreateSubKey("pid", true);
        if (group is null) return;

        var index = 0;
        while (group.GetValue(index.ToString()) is not null) index++;
        group.SetValue(index.ToString(), pid, RegistryValueKind.DWord);
        InvalidateCaches();
    }

    private static void DeletePidEntry(int pid)
    {
        using var key = OpenConfig(true);
        using var group = key?.OpenSubKey("pid", true);
        if (group is null) return;

        foreach (var name in group.GetValueNames())
        {
            if (group.GetValue(name) is int item && item == pid)
            {
                group.DeleteValue(name, false);
                break;
            }
        }

        InvalidateCaches();
    }

    private static void DeleteEntry(string kind, string value)
    {
        using var key = OpenConfig(true);
        using var group = key?.OpenSubKey(kind, true);
        if (group is null) return;

        foreach (var name in group.GetValueNames())
        {
            if (group.GetValue(name) is string item && item == value)
            {
                group.DeleteValue(name, false);
                break;
            }
        }

        InvalidateCaches();
    }

    private static void DeleteGroup(string kind)
    {
        using var key = OpenConfig(true);
        key?.DeleteSubKeyTree(kind, false);
        InvalidateCaches();
    }

    private static void InvalidateCaches()
    {
        // 只丢注入态缓存：窗口列表与规则无关，写规则不该让它重算（EnumWindows 每次约 1.5ms，
        // 而且一次刷新还会被状态 JSON 再读一遍）。
        _injectedCache = null;
    }

    private static JsonArray PendingArray()
    {
        var array = new JsonArray();
        lock (StateGate)
        {
            foreach (var pid in Pending) array.Add(pid);
        }

        return array;
    }

    // ------------------------------------------------------------------ 小工具

    private static bool HasObjectRules() =>
        ObjectGroups.Any(kind => ReadGroup(kind).Count > 0);

    private static List<int> PidsOf(string processName)
    {
        var bare = Path.GetFileNameWithoutExtension(processName);

        try
        {
            return Process.GetProcessesByName(bare).Select(p =>
            {
                var id = p.Id;
                p.Dispose();
                return id;
            }).ToList();
        }
        catch
        {
            return new List<int>();
        }
    }

    private static string ProcessNameOf(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName + ".exe";
        }
        catch
        {
            return $"pid-{pid}";
        }
    }

    private static string SafeName(Process process)
    {
        try
        {
            return process.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static List<int> ReadIntArray(JsonNode? node)
    {
        if (node is not JsonArray array) return new List<int>();

        var result = new List<int>();
        foreach (var item in array)
        {
            try
            {
                var value = item?.GetValue<int>() ?? 0;
                if (value > 0) result.Add(value);
            }
            catch
            {
                // 非数字项忽略。
            }
        }

        return result;
    }

    private static void AddLog(string text)
    {
        Log.Insert(0, (DateTime.Now.ToString("HH:mm:ss"), text));
        if (Log.Count > 200) Log.RemoveAt(Log.Count - 1);
        Logger.Write(text);
    }

    /// <summary>记住最近一次失败的注入结局，界面据此在行上显示"无权注入 / 受保护"。</summary>
    private static void RememberOutcome(int pid, InjectOutcome outcome)
    {
        if (outcome.Injected)
        {
            LastInjection.Remove(pid);
            return;
        }

        LastInjection[pid] = outcome.Label;
    }

    private static JsonObject Ok() => new() { ["ok"] = true };

    private static string Envelope(long id, JsonNode? result, string? error) => new JsonObject
    {
        ["id"] = id,
        ["result"] = result,
        ["error"] = error
    }.ToJsonString();

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtGetNextProcess(IntPtr handle, uint access, uint flags, uint options, out IntPtr next);

    [DllImport("ntdll.dll")]
    private static extern int NtClose(IntPtr handle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);

    private static int CountProcessesWithNtGetNextProcess()
    {
        const uint queryLimited = 0x1000;

        var count = 0;
        var handle = IntPtr.Zero;

        try
        {
            while (NtGetNextProcess(handle, queryLimited, 0, 0, out var next) == 0)
            {
                if (handle != IntPtr.Zero) NtClose(handle);
                handle = next;
                count++;
                if (count > 10000) break;
            }
        }
        finally
        {
            if (handle != IntPtr.Zero) NtClose(handle);
        }

        return count;
    }
}
