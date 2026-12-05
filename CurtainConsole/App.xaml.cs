using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace Curtain;

// UseWindowsForms 会把 System.Windows.Forms 也放进隐式 using，Application / MessageBox 这类名字会撞车，
// 所以这里显式写成 WPF 的基类。
public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var args = e.Args.Select(a => a.ToLowerInvariant()).ToList();
        var raw = e.Args;

        RegisterCrashHandlers();

        // 显式 --elevate：脚本里对高权限目标注入时用，避免拿到含糊的“无权注入”。
        if (raw.Any(a => a.Equals("--elevate", StringComparison.OrdinalIgnoreCase)) && !IsElevatedProcess())
        {
            if (TryRelaunchElevated(raw))
            {
                Shutdown(0);
                return;
            }
        }

        // 无界面模式里命令会立刻返回、注入在后台跑；进程退出前必须等它收尾。
        Bridge.WaitForPending = raw.Any(a => a.StartsWith("--", StringComparison.Ordinal) &&
                                              !a.Equals("--launch", StringComparison.OrdinalIgnoreCase) &&
                                              !a.Equals("--observers", StringComparison.OrdinalIgnoreCase));

        // 无界面模式，便于脚本化与判据验证。
        var mask = ParseMask(raw);
        var baseDir = AppContext.BaseDirectory;
        var dll64 = Path.Combine(baseDir, "payload", "ctcore-x64.dll");
        var dll32 = Path.Combine(baseDir, "payload", "ctcore-x86.dll");
        var selfDll = Environment.Is64BitProcess ? dll64 : dll32;

        if (args.Contains("--detach-all"))
        {
            var (detached, failed) = Injector.DetachAll();
            Bridge.PauseObserverWatch(); // 规则还在时，看门狗不许立刻把钩子注回去
            Finish($"detached={detached} failed={failed}");
            return;
        }

        if (args.Contains("--maintain-taskbar"))
        {
            // 任务栏样式维护现在是控制台跨进程做的：这个入口给脚本化验证用。
            Finish(Bridge.MaintainTaskbarStyles());
            return;
        }

        if (args.Contains("--selftest-rules"))
        {
            // 规则→掩码的纯逻辑自检：不需要注入、不需要管理员，秒级，可进 CI。
            var (text, failures) = Bridge.RunRuleSelfTest();
            Finish(text, failures == 0 ? 0 : 1);
            return;
        }

        if (args.Contains("--observers"))
        {
            // 排查"隐藏了但任务管理器还看得见"：先同步一次，再报观察者状态。
            Bridge.SyncObserversNow();
            Finish(Bridge.ObserverReport());
            return;
        }

        if (args.Contains("--list-windows"))
        {
            var reply = Bridge.Handle("{\"id\":1,\"cmd\":\"listWindows\"}");
            var node = System.Text.Json.Nodes.JsonNode.Parse(reply)?["result"]?["windows"] as System.Text.Json.Nodes.JsonArray;
            var lines = new List<string>();

            if (node is not null)
            {
                foreach (var item in node)
                {
                    var hwnd = item?["hwnd"]?.GetValue<long>() ?? 0;
                    var pid = item?["pid"]?.GetValue<int>() ?? 0;
                    var cls = item?["class"]?.GetValue<string>() ?? "";
                    var title = item?["title"]?.GetValue<string>() ?? "";
                    var name = item?["name"]?.GetValue<string>() ?? "";
                    lines.Add($"0x{hwnd:X} pid={pid} {name} [{cls}] {title}");
                }
            }

            Finish($"windows={lines.Count}" + Environment.NewLine + string.Join(Environment.NewLine, lines));
            return;
        }

        foreach (var (prefix, hide) in new[] { ("--hide-window=", true), ("--show-window=", false) })
        {
            var windowArg = raw.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (windowArg is null) continue;

            var text = windowArg.Substring(prefix.Length).Trim();
            var handle = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? long.Parse(text[2..], System.Globalization.NumberStyles.HexNumber)
                : long.Parse(text);

            var command = hide ? "addWindowRule" : "removeWindowRuleForHwnd";
            var payload = hide
                ? $"{{\"id\":1,\"cmd\":\"{command}\",\"args\":{{\"hwnd\":{handle},\"mode\":\"capture\"}}}}"
                : $"{{\"id\":1,\"cmd\":\"{command}\",\"args\":{{\"hwnd\":{handle}}}}}";

            var reply = Bridge.Handle(payload);
            var summary = System.Text.Json.Nodes.JsonNode.Parse(reply)?["result"]?["summary"]?.GetValue<string>();
            Finish(summary ?? reply);
            return;
        }

        var affinityArg = raw.FirstOrDefault(a => a.StartsWith("--affinity=", StringComparison.OrdinalIgnoreCase));
        if (affinityArg is not null)
        {
            var pid = int.Parse(affinityArg.Substring("--affinity=".Length));
            var reply = Bridge.Handle($"{{\"id\":1,\"cmd\":\"windowAffinity\",\"args\":{{\"pid\":{pid}}}}}");
            var windows = System.Text.Json.Nodes.JsonNode.Parse(reply)?["result"]?["windows"] as System.Text.Json.Nodes.JsonArray;
            var lines = new List<string>();

            if (windows is not null)
            {
                foreach (var item in windows)
                {
                    lines.Add($"0x{item?["hwnd"]?.GetValue<long>() ?? 0:X} affinity={item?["affinity"]?.GetValue<int>() ?? -1} [{item?["class"]}] {item?["title"]}");
                }
            }

            Finish($"pid={pid} windows={lines.Count}" + Environment.NewLine + string.Join(Environment.NewLine, lines));
            return;
        }

        if (args.Contains("--full-restore"))
        {
            // 完全还原：清规则 + 卸载荷（载荷卸载前会把自己的窗口改动还原）。
            var reply = Bridge.Handle("{\"id\":1,\"cmd\":\"fullRestore\"}");
            var summary = System.Text.Json.Nodes.JsonNode.Parse(reply)?["result"]?["summary"]?.GetValue<string>();
            Finish(summary ?? reply);
            return;
        }

        var pidArg = raw.FirstOrDefault(a => a.StartsWith("--inject-pid=", StringComparison.OrdinalIgnoreCase));
        if (pidArg is not null)
        {
            var target = int.Parse(pidArg.Substring("--inject-pid=".Length));
            var outcome = Injector.InjectOne(target, dll64, dll32, mask);

            // 记录实际注入的文件哈希，用于排除"注入了旧 DLL"这种可能。
            var hash = "n/a";
            try
            {
                using var sha = System.Security.Cryptography.SHA256.Create();
                using var stream = File.OpenRead(Environment.Is64BitProcess ? dll64 : dll32);
                hash = Convert.ToHexString(sha.ComputeHash(stream)).Substring(0, 12);
            }
            catch { }

            Finish($"pid={target} mask=0x{mask:X} injected={outcome.Injected} status={outcome.Status} detail={outcome.Detail} build={BuildInfo.Number} sha={hash}");
            return;
        }

        var probeArg = raw.FirstOrDefault(a => a.StartsWith("--probe=", StringComparison.OrdinalIgnoreCase));
        if (probeArg is not null)
        {
            var name = probeArg.Substring("--probe=".Length);
            Finish(Injector.Probe(selfDll, name));
            return;
        }

        var headerArg = raw.FirstOrDefault(a => a.StartsWith("--header=", StringComparison.OrdinalIgnoreCase));
        if (headerArg is not null)
        {
            Finish(Injector.InspectHeader(int.Parse(headerArg.Substring("--header=".Length))));
            return;
        }

        if (args.Any(a => a.StartsWith("--bench", StringComparison.Ordinal)))
        {
            var dirArg = raw.FirstOrDefault(a => a.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase));
            var directory = dirArg is not null ? dirArg.Substring("--dir=".Length) : @"C:\Windows\System32";
            Finish(Injector.Bench(selfDll, mask, directory));
            return;
        }

        if (args.Contains("--inject-all"))
        {
            var result = Injector.InjectAll(dll64, dll32, mask);
            Finish($"mask=0x{mask:X} ok={result.Ok} fail={result.Fail} skipped={result.Skipped}");
            return;
        }

        if (args.Contains("--selftest"))
        {
            Finish(Injector.SelfTest(dll64, dll32));
            return;
        }

        if (args.Contains("--hide-all") || args.Contains("--restore-all"))
        {
            var result = Bridge.ToggleHideAllFromHotkey();
            Finish(result.ToJsonString());
            return;
        }

        if (args.Contains("--state"))
        {
            // 无界面导出界面状态 JSON：用于脚本核对分组/注入状态/版本，不依赖 WebView2。
            // 跑两次并记时：第一次会做一次全机注入扫描（把已有 header 认领进台账），
            // 第二次才是界面长驻时的真实刷新成本。
            var path = Path.Combine(Path.GetTempPath(), "curtain-state.json");
            var first = System.Diagnostics.Stopwatch.StartNew();
            Bridge.Handle("{\"id\":1,\"cmd\":\"state\"}");
            first.Stop();

            var second = System.Diagnostics.Stopwatch.StartNew();
            var json = Bridge.Handle("{\"id\":2,\"cmd\":\"state\"}");
            second.Stop();

            File.WriteAllText(path, json);
            Finish($"state -> {path} build1={first.ElapsedMilliseconds}ms build2={second.ElapsedMilliseconds}ms");
            return;
        }

        var execArg = raw.FirstOrDefault(a => a.StartsWith("--exec=", StringComparison.OrdinalIgnoreCase) ||
                                              a.StartsWith("--exec-file=", StringComparison.OrdinalIgnoreCase));
        if (execArg is not null)
        {
            // 直接跑一条桥命令（脚本化验证用），不经过 WebView2。
            var payload = execArg.StartsWith("--exec-file=", StringComparison.OrdinalIgnoreCase)
                ? File.ReadAllText(execArg.Substring("--exec-file=".Length))
                : execArg.Substring("--exec=".Length);

            var reply = Bridge.Handle(payload);
            var path = Path.Combine(Path.GetTempPath(), "curtain-exec.json");
            File.WriteAllText(path, reply);
            Finish($"exec -> {path} :: {reply}");
            return;
        }

        // 双击启动即启动器：自己提权 → 修配置键 ACL → 打开控制台。
        // 不再依赖 .cmd（cmd 在 936 代码页下会把 UTF-8 中文显示成乱码）。
        var principal = new System.Security.Principal.WindowsPrincipal(
            System.Security.Principal.WindowsIdentity.GetCurrent());
        var isAdmin = principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

        if (!isAdmin)
        {
            var self = Environment.ProcessPath;

            if (self is not null)
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(self)
                    {
                        UseShellExecute = true,
                        Verb = "runas",
                        Arguments = "--launch"
                    });
                }
                catch (Exception ex)
                {
                    // 用户取消了 UAC（或被策略拒绝）：仍然以普通权限打开控制台，但要留下原因并让界面提示。
                    Logger.Write($"提权启动失败：{ex.Message}");
                    new MainWindow().Show();
                    return;
                }
            }

            Shutdown(0);
            return;
        }

        // 单实例：第二个控制台只把已有窗口激活，不再抢热键、不再并发改规则。
        if (!TryAcquireSingleInstance())
        {
            ActivateExistingInstance();
            Shutdown(0);
            return;
        }

        FixConfigAcl();

        // 不做任何自动注入：注入哪些进程由用户在控制台里逐行选择。
        new MainWindow().Show();
    }

    private static Mutex? _instanceMutex;
    private static int _crashReported;

    private static bool IsElevatedProcess() =>
        new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

    /// <summary>提权重启前让出单实例互斥体，否则新实例会被判成"第二个控制台"直接退出。</summary>
    internal static void ReleaseSingleInstance()
    {
        try
        {
            _instanceMutex?.ReleaseMutex();
            _instanceMutex?.Dispose();
            _instanceMutex = null;
        }
        catch
        {
            // 没拿到互斥体时 ReleaseMutex 会抛；忽略即可。
        }
    }

    private static bool TryAcquireSingleInstance()
    {
        try
        {
            _instanceMutex = new Mutex(true, @"Global\CurtainConsole.SingleInstance", out var createdNew);
            return createdNew;
        }
        catch
        {
            // 拿不到互斥体（权限异常等）时按单实例放行，不能让工具打不开。
            return true;
        }
    }

    private static void ActivateExistingInstance()
    {
        try
        {
            foreach (var process in System.Diagnostics.Process.GetProcessesByName("CurtainConsole"))
            {
                if (process.Id == Environment.ProcessId) continue;

                var handle = process.MainWindowHandle;
                if (handle == IntPtr.Zero) continue;

                ShowWindow(handle, SwRestore);
                SetForegroundWindow(handle);
                return;
            }
        }
        catch
        {
            // 激活失败就静默退出
        }
    }

    private static bool TryRelaunchElevated(string[] raw)
    {
        var self = Environment.ProcessPath;
        if (self is null) return false;

        try
        {
            var info = new System.Diagnostics.ProcessStartInfo(self)
            {
                UseShellExecute = true,
                Verb = "runas"
            };

            foreach (var argument in raw.Where(a => !a.Equals("--elevate", StringComparison.OrdinalIgnoreCase)))
            {
                info.ArgumentList.Add(argument);
            }

            using var child = System.Diagnostics.Process.Start(info);
            child?.WaitForExit();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void RegisterCrashHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportCrash("AppDomain", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            ReportCrash("Task", e.Exception);
            e.SetObserved();
        };
        DispatcherUnhandledException += (_, e) =>
        {
            ReportCrash("Dispatcher", e.Exception);
            e.Handled = true;
        };
    }

    private static void ReportCrash(string source, Exception? exception)
    {
        try
        {
            Logger.Write($"崩溃（{source}）：{exception?.ToString() ?? "未知异常"}");
        }
        catch
        {
            // 日志写不了也要继续弹窗
        }

        if (Interlocked.Exchange(ref _crashReported, 1) == 1) return;

        try
        {
            System.Windows.MessageBox.Show(
                $"Curtain 遇到未处理的异常：\n\n{exception?.Message}\n\n详情已写入 {Logger.TodayFile}",
                "Curtain", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch
        {
            // 界面已不可用时只留日志
        }
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private const int SwRestore = 9;

    private static int ParseMask(string[] args)
    {
        var arg = args.FirstOrDefault(a => a.StartsWith("--mask=", StringComparison.OrdinalIgnoreCase));
        if (arg is null) return Injector.FeatureAll;

        var text = arg.Substring("--mask=".Length).Trim();

        // --mask=none：只测量、不注入，作为对照。
        if (text.Equals("none", StringComparison.OrdinalIgnoreCase)) return -1;

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.TryParse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex)
                ? hex
                : Injector.FeatureAll;
        }

        return int.TryParse(text, out var value) ? value : Injector.FeatureAll;
    }

    private static void Finish(string line) => Finish(line, 0);

    private static void Finish(string line, int exitCode)
    {
        Logger.Write(line);

        try
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "curtain-cli.log"),
                $"build={BuildInfo.Number} {line}");
        }
        catch
        {
            // 写不了日志不影响结果
        }

        Current?.Shutdown(exitCode);
    }

    private static void FixConfigAcl()
    {
        // 让普通用户也能读写规则（服务不常驻，这一步由启动器代劳）
        const string script =
            "$p='HKLM:\\SOFTWARE\\$7cconfig'; " +
            "if(-not (Test-Path $p)){New-Item -Path $p -Force|Out-Null}; " +
            "$a=Get-Acl $p; " +
            "$r=New-Object System.Security.AccessControl.RegistryAccessRule('Users','FullControl','ContainerInherit','None','Allow'); " +
            "$a.SetAccessRule($r); Set-Acl -Path $p -AclObject $a";

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",
                $"-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -Command \"{script}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            })?.WaitForExit(15000);
        }
        catch
        {
            // 修不了 ACL 只影响非管理员写规则，不影响注入
        }
    }
}
