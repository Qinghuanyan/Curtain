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

    // 单文件 5MB 就切分，切出来的 .1 保留一份；目录里超过 7 天的日志一次会话清一次。
    private const long MaxBytes = 5 * 1024 * 1024;
    private const int KeepDays = 7;

    private static bool _pruned;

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

                if (!_pruned)
                {
                    _pruned = true;
                    Prune();
                }

                Rotate();

                File.AppendAllText(TodayFile, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch
            {
                // 日志写不了不应影响主流程。
            }
        }
    }

    /// <summary>当前文件超过 5MB 时切成 .1（覆盖旧的 .1），避免长跑一天写出一个巨大的文件。</summary>
    private static void Rotate()
    {
        try
        {
            var file = new FileInfo(TodayFile);
            if (!file.Exists || file.Length < MaxBytes) return;

            var backup = TodayFile + ".1";
            if (File.Exists(backup)) File.Delete(backup);
            File.Move(TodayFile, backup);
        }
        catch
        {
            // 切分失败就继续往原文件写。
        }
    }

    /// <summary>删掉 KeepDays 天以前的日志文件（每个会话只做一次）。</summary>
    private static void Prune()
    {
        try
        {
            var cutoff = DateTime.Now.AddDays(-KeepDays);

            foreach (var file in Directory.EnumerateFiles(Folder, "*.log").Concat(Directory.EnumerateFiles(Folder, "*.log.1")))
            {
                try
                {
                    if (File.GetLastWriteTime(file) < cutoff) File.Delete(file);
                }
                catch
                {
                    // 单个文件删不掉就跳过
                }
            }
        }
        catch
        {
            // 目录不存在等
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
