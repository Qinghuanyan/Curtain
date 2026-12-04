using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Image = System.Windows.Controls.Image;

namespace Curtain;

/// <summary>
/// 采集预览：按采集端视角（BitBlt 屏幕）实时显示画面。
/// 实测：普通窗口采样为纯色 255,0,0；调用 WDA_EXCLUDEFROMCAPTURE(17) 后同一位置变成桌面底色，
/// 所以这里"看不见"就等价于录屏/共享端也看不见，不需要另开录屏软件。
/// </summary>
internal sealed class CapturePreviewWindow : Window
{
    private readonly Image _image;
    private readonly TextBlock _hint;
    private readonly DispatcherTimer _timer;
    private bool _busy;

    public CapturePreviewWindow()
    {
        Title = "Curtain 采集预览（录屏视角）";
        Width = 780;
        Height = 540;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _image = new Image { Stretch = System.Windows.Media.Stretch.Uniform };
        _hint = new TextBlock
        {
            Text = "这里显示的就是采集端拿到的画面：看不到的窗口 = 已被排除采集。点「验证窗」再对照一次。",
            Margin = new Thickness(12, 6, 12, 8),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = System.Windows.Media.Brushes.Gray
        };

        var root = new DockPanel();
        DockPanel.SetDock(_hint, Dock.Bottom);
        root.Children.Add(_hint);
        root.Children.Add(_image);
        Content = root;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => CaptureOnce();
        Loaded += (_, _) => { CaptureOnce(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    private void CaptureOnce()
    {
        if (_busy || !IsVisible) return;
        _busy = true;

        try
        {
            var x = GetSystemMetrics(SmXVirtualScreen);
            var y = GetSystemMetrics(SmYVirtualScreen);
            var w = GetSystemMetrics(SmCxVirtualScreen);
            var h = GetSystemMetrics(SmCyVirtualScreen);
            if (w <= 0 || h <= 0) return;

            var screen = GetDC(IntPtr.Zero);
            if (screen == IntPtr.Zero) return;

            var mem = CreateCompatibleDC(screen);
            var bmp = CreateCompatibleBitmap(screen, w, h);
            var old = SelectObject(mem, bmp);
            try
            {
                if (!BitBlt(mem, 0, 0, w, h, screen, x, y, SrcCopy)) return;

                var source = Imaging.CreateBitmapSourceFromHBitmap(
                    bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                _image.Source = source;
            }
            finally
            {
                SelectObject(mem, old);
                DeleteObject(bmp);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }
        catch (Exception ex)
        {
            _hint.Text = "采集失败：" + ex.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const int SrcCopy = 0x00CC0020;

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
}
