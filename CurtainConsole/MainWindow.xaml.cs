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

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await InitializeWebViewAsync();
        Closed += (_, _) => DisposeHotkey();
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

        Web.CoreWebView2.Navigate("https://app.curtain/index.html");
    }

    private void OnBridgeStateChanged(string message)
    {
        try
        {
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
            if (!_hotkeyActive) Logger.Write("热键注册失败：Ctrl+Alt+H 可能已被其它程序占用");
        }
        else if (!enabled && _hotkeyActive)
        {
            UnregisterHotKey(_handle, HotkeyId);
            _hotkeyActive = false;
        }
    }

    private void DisposeHotkey()
    {
        if (_hotkeyActive && _handle != IntPtr.Zero)
        {
            UnregisterHotKey(_handle, HotkeyId);
            _hotkeyActive = false;
        }

        _source?.RemoveHook(WndProc);
        _source = null;
        Bridge.HotkeySettingsChanged = null;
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
        var reply = await Bridge.HandleAsync(e.WebMessageAsJson);
        Web.CoreWebView2.PostWebMessageAsJson(reply);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
