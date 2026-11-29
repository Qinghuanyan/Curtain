using System.IO;
using System.Text;

namespace Curtain;

/// <summary>
/// 落盘日志：%TEMP%\curtain\YYYYMMDD.log。界面上的操作记录一律同时写内存与磁盘，
/// 出问题时可以把当天的文件直接导出来。
/// </summary>
internal static class Logger
{
    private static readonly object Gate = new();

    public static string Folder => Path.Combine(Path.GetTempPath(), "curtain");

    public static string TodayFile => Path.Combine(Folder, DateTime.Now.ToString("yyyyMMdd") + ".log");

    public static void Write(string text)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}";

        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(TodayFile, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch
            {
                // 日志写不了不应影响主流程。
            }
        }
    }

    /// <summary>把当天的日志复制到桌面，返回导出路径；没有日志时返回空串。</summary>
    public static string Export()
    {
        try
        {
            if (!File.Exists(TodayFile)) return string.Empty;

            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var target = Path.Combine(desktop, $"curtain-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            File.Copy(TodayFile, target, true);
            return target;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>最近 N 行，供界面展示。</summary>
    public static List<string> Tail(int lines)
    {
        try
        {
            if (!File.Exists(TodayFile)) return new List<string>();
            var all = File.ReadAllLines(TodayFile);
            return all.Skip(Math.Max(0, all.Length - lines)).ToList();
        }
        catch
        {
            return new List<string>();
        }
    }
}
