using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace Curtain;

public partial class MainWindow : Window
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0x4374;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint KeyH = 0x48;

    private HwndSource? _source;
    private IntPtr _handle;
    private bool _hotkeyActive;
    private bool _exiting;
    private System.Windows.Forms.NotifyIcon? _tray;

    public MainWindow()
    {
        InitializeComponent();
        CreateTray();
        Loaded += async (_, _) => await InitializeWebViewAsync();
        Closed += (_, _) =>
        {
            DisposeHotkey();
            _tray?.Dispose();
            _tray = null;
        };
    }

    /// <summary>托盘：窗口关掉之后还能一键恢复，不用重新开控制台。</summary>
    private void CreateTray()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();

        menu.Items.Add("显示主窗口", null, (_, _) => ShowFromTray());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("全部隐藏", null, (_, _) => _ = RunTrayCommand("hideAll"));
        menu.Items.Add("全部恢复", null, (_, _) => _ = RunTrayCommand("restoreAll"));
        menu.Items.Add("暂停 / 恢复（规则保留）", null, (_, _) => _ = RunTrayCommand("togglePause"));
        menu.Items.Add("完全还原（清规则 + 卸注入 + 还原窗口）", null, (_, _) => _ = RunTrayCommand("fullRestore"));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) =>
        {
            _exiting = true;
            Close();
        });

        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ??
                   System.Drawing.SystemIcons.Application,
            Text = $"Curtain（构建 {BuildInfo.Number}）· Ctrl+Alt+H 全部隐藏/恢复",
            ContextMenuStrip = menu,
            Visible = true
        };

        _tray.DoubleClick += (_, _) => ShowFromTray();
    }

    private void ShowFromTray()
    {
        ResumeWebView();
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>托盘提示直接反映当前摘要（暂停 / 规则数 / 已注入数），不用打开窗口就能判断。</summary>
    private void UpdateTrayText()
    {
        if (_tray is null) return;

        var hint = string.IsNullOrWhiteSpace(Bridge.SnapshotHint) ? $"构建 {BuildInfo.Number}" : Bridge.SnapshotHint;
        var text = $"Curtain · {hint}";

        // NotifyIcon.Text 上限 63 个字符，超了会抛异常。
        _tray.Text = text.Length > 63 ? text[..63] : text;
    }

    /// <summary>缩到托盘期间把 WebView2 挂起：省掉它那几十 MB 私有内存和空闲 CPU。</summary>
    private void SuspendWebView()
    {
        try
        {
            _ = Web.CoreWebView2?.TrySuspendAsync();
        }
        catch (Exception ex)
        {
            Logger.Write($"WebView2 挂起失败：{ex.Message}");
        }
    }

    private void ResumeWebView()
    {
        try
        {
            Web.CoreWebView2?.Resume();
        }
        catch (Exception ex)
        {
            Logger.Write($"WebView2 恢复失败：{ex.Message}");
        }
    }

    private async Task RunTrayCommand(string command)
    {
        try
        {
            var reply = await Bridge.HandleAsync($"{{\"id\":0,\"cmd\":\"{command}\"}}");
            var node = JsonNode.Parse(reply)?.AsObject();
            var summary = node?["result"]?["summary"]?.GetValue<string>();

            if (_tray is not null && summary is not null)
            {
                _tray.ShowBalloonTip(2500, "Curtain", summary, System.Windows.Forms.ToolTipIcon.Info);
            }

            UpdateTrayText();

            if (Web.CoreWebView2 is not null)
            {
                Web.CoreWebView2.PostWebMessageAsJson(new JsonObject { ["event"] = "state", ["message"] = "托盘操作已完成" }.ToJsonString());
            }
        }
        catch (Exception ex)
        {
            Logger.Write($"托盘命令失败：{ex.Message}");
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_exiting && Bridge.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            SuspendWebView();
            _tray?.ShowBalloonTip(2000, "Curtain 仍在运行",
                "双击托盘图标打开窗口；右键可全部恢复或退出。", System.Windows.Forms.ToolTipIcon.Info);
            return;
        }

        base.OnClosing(e);
    }

    private async Task InitializeWebViewAsync()
    {
        // A dedicated user data folder keeps the WebView2 profile out of the application directory.
        var userData = Path.Combine(Path.GetTempPath(), "CurtainConsole");
        var environment = await CoreWebView2Environment.CreateAsync(null, userData);

        await Web.EnsureCoreWebView2Async(environment);

        _handle = new WindowInteropHelper(this).Handle;
        Bridge.WindowHandle = _handle;

        // 全局热键：Ctrl+Alt+H 全部隐藏 / 全部恢复。可在设置里关闭。
        _source = HwndSource.FromHwnd(_handle);
        _source?.AddHook(WndProc);
        Bridge.HotkeySettingsChanged = enabled => Dispatcher.Invoke(() => SetHotkey(enabled));
        SetHotkey(Bridge.HotkeyEnabled);

        Web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        Web.CoreWebView2.Settings.IsStatusBarEnabled = false;

        // The UI is served through a virtual host instead of file://, so relative paths and
        // fetch semantics behave like a normal page. No listening socket is created.
        var ui = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        Web.CoreWebView2.SetVirtualHostNameToFolderMapping(
            "app.curtain", ui, CoreWebView2HostResourceAccessKind.DenyCors);

        Web.CoreWebView2.WebMessageReceived += OnWebMessageReceived;

        // 后台注入完成时推一条事件给界面：命令本身立即返回，结果通过这条事件补上。
        Bridge.StateChanged += OnBridgeStateChanged;
        Bridge.VerifyWindowRequested = () => Dispatcher.BeginInvoke(new Action(OpenVerifyWindow));
        Bridge.CapturePreviewRequested = () => Dispatcher.BeginInvoke(new Action(OpenCapturePreviewWindow));

        // 观察者看门狗：任务管理器后开、explorer 重启时自动补注入（否则后开的那个看得到全部进程）。
        Bridge.StartObserverWatch();

        Web.CoreWebView2.Navigate("https://app.curtain/index.html");
    }

    private void OnBridgeStateChanged(string message)
    {
        try
        {
            UpdateTrayText();

            Dispatcher.BeginInvoke(new Action(() =>
            {
                var payload = new JsonObject { ["event"] = "state", ["message"] = message }.ToJsonString();
                Web.CoreWebView2?.PostWebMessageAsJson(payload);
            }));
        }
        catch
        {
            // 窗口关闭过程中忽略
        }
    }

    private void SetHotkey(bool enabled)
    {
        if (_handle == IntPtr.Zero) return;

        if (enabled && !_hotkeyActive)
        {
            _hotkeyActive = RegisterHotKey(_handle, HotkeyId, ModControl | ModAlt, KeyH);
            Bridge.HotkeyRegistered = _hotkeyActive;
            if (!_hotkeyActive) Logger.Write("热键注册失败：Ctrl+Alt+H 可能已被其它程序占用");
        }
        else if (!enabled && _hotkeyActive)
        {
            UnregisterHotKey(_handle, HotkeyId);
            _hotkeyActive = false;
            Bridge.HotkeyRegistered = false;
        }
    }

    private void DisposeHotkey()
    {
        if (_hotkeyActive && _handle != IntPtr.Zero)
        {
            UnregisterHotKey(_handle, HotkeyId);
            _hotkeyActive = false;
            Bridge.HotkeyRegistered = false;
        }

        _source?.RemoveHook(WndProc);
        _source = null;
        Bridge.HotkeySettingsChanged = null;
        Bridge.VerifyWindowRequested = null;
        Bridge.CapturePreviewRequested = null;
    }

    /// <summary>
    /// 验证窗：自己给自己的窗口调 SetWindowDisplayAffinity(17)（同进程允许），
    /// 用户拿录屏软件照一下就能确认"系统层面排除采集"是否真的生效。
    /// </summary>
    private CapturePreviewWindow? _capturePreview;

    /// <summary>采集预览：等价于"录屏软件看到的画面"，被排除的窗口在里面不可见。</summary>
    private void OpenCapturePreviewWindow()
    {
        if (_capturePreview is not null)
        {
            _capturePreview.Activate();
            return;
        }

        _capturePreview = new CapturePreviewWindow();
        _capturePreview.Closed += (_, _) => _capturePreview = null;
        _capturePreview.Show();
    }

    private void OpenVerifyWindow()
    {
        try
        {
            var window = new Window
            {
                Title = "Curtain 防截屏验证窗",
                Width = 560,
                Height = 280,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = new System.Windows.Controls.TextBlock
                {
                    Text = "这个窗口已调用 SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)。\n\n" +
                           "用你的录屏/共享软件看这个窗口：\n" +
                           "· 显示为黑色/空白 = 系统层面的采集排除可用；\n" +
                           "· 仍能看到这段文字 = 你的采集方式不支持该标记（例如某些采集卡、手机拍屏）。",
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(24),
                    FontSize = 14
                }
            };

            window.Show();

            var handle = new WindowInteropHelper(window).Handle;
            SetWindowDisplayAffinity(handle, 17);
        }
        catch (Exception ex)
        {
            Logger.Write($"验证窗打开失败：{ex.Message}");
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            _ = RunHotkeyAsync();
        }

        return IntPtr.Zero;
    }

    private async Task RunHotkeyAsync()
    {
        var result = await Task.Run(() => Bridge.ToggleHideAllFromHotkey());

        // 界面可能还没加载完；此时只落日志，不抛异常。
        try
        {
            var payload = new JsonObject { ["event"] = "hotkey", ["result"] = result }.ToJsonString();
            Web.CoreWebView2?.PostWebMessageAsJson(payload);
        }
        catch
        {
            // WebView2 未就绪
        }
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // 窗口拾取：先把自己的窗口藏起来，给 2.5 秒把鼠标移到目标窗口上，再取该点窗口。
        var node = JsonNode.Parse(e.WebMessageAsJson)?.AsObject();
        if (node?["cmd"]?.GetValue<string>() == "pickWindow")
        {
            var id = node["id"]?.GetValue<long>() ?? 0;
            Hide();
            await Task.Delay(2500);

            JsonNode result;
            try
            {
                result = await Task.Run(() => Bridge.PickWindow());
            }
            catch (Exception ex)
            {
                result = new JsonObject { ["ok"] = false, ["error"] = ex.Message };
            }

            if (!_exiting)
            {
                Show();
                WindowState = WindowState.Normal;
                Activate();
            }

            Web.CoreWebView2.PostWebMessageAsJson(
                new JsonObject { ["id"] = id, ["result"] = result, ["error"] = null }.ToJsonString());
            return;
        }

        var reply = await Bridge.HandleAsync(e.WebMessageAsJson);
        Web.CoreWebView2.PostWebMessageAsJson(reply);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
}
