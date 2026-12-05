using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Curtain;

/// <summary>一次注入的结局。界面上的三态由这里决定，不允许出现"失败"这种没有原因的说法。</summary>
internal enum InjectStatus
{
    /// <summary>注入成功，且 ct header 已出现在目标进程。</summary>
    Success,
    /// <summary>目标已经是当前构建、同一功能掩码，无需重复注入。</summary>
    AlreadyCurrent,
    /// <summary>OpenProcess 失败 —— 没有权限（受保护进程、更高完整性级别、系统进程）。</summary>
    Unauthorized,
    /// <summary>线程已创建但 header 未出现 —— 目标有反注入/缓解措施。</summary>
    Protected,
    /// <summary>目标进程已退出。</summary>
    Gone,
    /// <summary>找不到目标位数对应的载荷文件。</summary>
    MissingPayload,
    /// <summary>其它失败（分配、写入、线程创建返回错误等）。</summary>
    Failed
}

internal readonly struct InjectOutcome
{
    public InjectOutcome(InjectStatus status, string detail)
    {
        Status = status;
        Detail = detail;
    }

    public InjectStatus Status { get; }
    public string Detail { get; }

    public bool Injected => Status is InjectStatus.Success or InjectStatus.AlreadyCurrent;

    public string Label => Status switch
    {
        InjectStatus.Success => "成功",
        InjectStatus.AlreadyCurrent => "已注入（当前版）",
        InjectStatus.Unauthorized => "无权注入",
        InjectStatus.Protected => "受保护",
        InjectStatus.Gone => "进程已退出",
        InjectStatus.MissingPayload => "缺少载荷",
        _ => "失败"
    };
}

/// <summary>读到的 ct header：签名 + detach 指针 + 构建号 + 已安装功能掩码。</summary>
internal readonly struct CtHeader
{
    public const ushort SignatureValue = 0x6374;

    public CtHeader(ushort signature, ulong detach, ushort build, ushort mask)
    {
        Signature = signature;
        Detach = detach;
        Build = build;
        Mask = mask;
    }

    public ushort Signature { get; }
    public ulong Detach { get; }
    public ushort Build { get; }
    public ushort Mask { get; }

    public bool Present => Signature == SignatureValue;
}

/// <summary>
/// 按需注入：把 ctcore 反射加载进目标进程，并把功能掩码一起传进去（只装需要的 hook）。
/// 不做常驻服务、不建命名管道 —— 重启即净，符合便携版形态。
/// </summary>
internal static class Injector
{
    // 与 ctdef.h 的 CT_FEATURE_* 保持一致。
    public const int FeatureHideProcess = 0x0001;
    public const int FeatureHideWindow = 0x0002;
    public const int FeatureHideCapture = 0x0004;
    public const int FeatureHideObjects = 0x0008;
    public const int FeatureAll = FeatureHideProcess | FeatureHideWindow | FeatureHideCapture | FeatureHideObjects;

    // 与 ReflectiveDllMain.h 的 CT_LOAD_PARAMS_MAGIC 保持一致（'CTLP'）。
    private const ulong LoadParamsMagic = 0x504C5443;

    /// <summary>
    /// 虚拟"当前载荷构建号"：从随包的 ctcore DLL 里读 CtPayloadBuild 导出值。
    /// 界面与注入判定都用它，保证"重编了 DLL 但没重编控制台"时也不会误判成已是最新。
    /// </summary>
    public static int PayloadBuild
    {
        get
        {
            if (_payloadBuild is null)
            {
                try
                {
                    var path = Environment.Is64BitProcess ? DllPath64 : DllPath32;
                    var bytes = File.ReadAllBytes(path);
                    var offset = FindExportOffset(bytes, "CtPayloadBuild");
                    _payloadBuild = offset > 0 ? (int)BitConverter.ToUInt32(bytes, offset) : BuildInfo.Number;
                }
                catch
                {
                    _payloadBuild = BuildInfo.Number;
                }
            }

            return _payloadBuild.Value;
        }
    }

    private static int? _payloadBuild;

    private static string DllPath64 => Path.Combine(AppContext.BaseDirectory, "payload", "ctcore-x64.dll");
    private static string DllPath32 => Path.Combine(AppContext.BaseDirectory, "payload", "ctcore-x86.dll");

    private const int ProcessAllAccess = 0x1F0FFF;
    private const int ProcessQueryLimited = 0x1000;
    private const int MemCommitReserve = 0x3000;
    private const int PageExecuteReadWrite = 0x40;

    private static readonly string[] Exclusions =
    {
        "winlogon", "MsMpEng", "MSBuild", "CurtainConsole",
        "System", "Idle", "Registry", "Memory Compression", "Secure System", "smss", "csrss"
    };

    /// <summary>
    /// "全部隐藏"（热键）额外排除：外壳与系统宿主进程被隐藏后，任务栏/开始菜单会整体消失，
    /// 看起来像系统崩了；宿主进程（本工具、编辑器、Agent 宿主、终端）被批量注入也只会添乱。
    /// 单个进程的显式隐藏不受这份名单限制。
    /// </summary>
    private static readonly string[] BulkExclusions =
    {
        "explorer", "dwm", "sihost", "ctfmon", "TextInputHost", "ApplicationFrameHost",
        "SystemSettings", "StartMenuExperienceHost", "SearchHost", "ShellExperienceHost",
        "RuntimeBroker", "Taskmgr", "DSH Desktop", "msedgewebview2", "CurtainConsole",
        "node", "python", "pythonw", "powershell", "pwsh", "cmd", "WindowsTerminal"
    };

    public static bool IsExcluded(string processName) =>
        Exclusions.Any(x => string.Equals(x, processName, StringComparison.OrdinalIgnoreCase));

    public static bool IsBulkExcluded(string processName) =>
        IsExcluded(processName) ||
        BulkExclusions.Any(x => string.Equals(x, processName, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ 单一进程

    /// <summary>
    /// 注入一个进程。已注入但不是当前构建/掩码时先 detach 再注入，保证内存里跑的是当前载荷。
    /// </summary>
    public static InjectOutcome InjectOne(int processId, string dll64Path, string dll32Path, int featureMask, bool force = false)
    {
        if (featureMask <= 0) featureMask = FeatureAll;

        var handle = OpenProcess(ProcessAllAccess, false, processId);
        if (handle == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();

            // 5 = ERROR_ACCESS_DENIED：进程在，但没权限（受保护/更高完整性级别）。这是"无权注入"，
            // 不是"进程已退出"。winlogon 这类进程连 HasExited 都查不了，所以先看错误码。
            var unauthorized = error == 5 || IsProcessAlive(processId);
            return new InjectOutcome(
                unauthorized ? InjectStatus.Unauthorized : InjectStatus.Gone,
                $"OpenProcess={error}");
        }

        try
        {
            // 先问"这个进程允许我注入吗"：ACG/CIG 命中的目标一次都不试。
            // 实测（2026-12-05）：往 Chromium renderer 里注会触发 0xc0000005 / WER BEX64，
            // 不是返回失败，是把整个进程带走——所以这里必须前置拦截，而不是"注了再看受保护"。
            var blockedBy = BlockedByMitigation(handle);
            if (blockedBy is not null) return new InjectOutcome(InjectStatus.Protected, blockedBy);

            var is64 = IsTarget64Bit(processId);
            var dllPath = is64 ? dll64Path : dll32Path;
            if (!File.Exists(dllPath)) return new InjectOutcome(InjectStatus.MissingPayload, dllPath);

            var dll = File.ReadAllBytes(dllPath);
            var imageBase = GetImageBase(handle, processId);

            if (imageBase != IntPtr.Zero)
            {
                var existing = ReadHeader(handle, imageBase);
                if (existing.Present)
                {
                    if (!force && existing.Build == PayloadBuild && existing.Mask == featureMask)
                    {
                        return new InjectOutcome(InjectStatus.AlreadyCurrent,
                            $"header build={existing.Build} mask=0x{existing.Mask:X}");
                    }

                    // 版本或功能集不同：先卸掉旧的，再按当前参数注入。
                    if (!DetachViaHeader(handle, processId, imageBase, existing))
                    {
                        return new InjectOutcome(InjectStatus.Protected, "旧载荷无法卸载");
                    }

                    if (!WaitForHeaderCleared(handle, imageBase, 1500))
                    {
                        return new InjectOutcome(InjectStatus.Protected, "旧载荷卸载后 header 仍在");
                    }
                }
            }

            return Inject(handle, processId, dll, featureMask);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    // ---- 目标缓解措施预检（ACG / CIG） ----

    private const int ProcessMitigationDynamicCode = 2;   // PROCESS_MITIGATION_DYNAMIC_CODE_POLICY (ACG)
    private const int ProcessMitigationSignature = 8;     // PROCESS_MITIGATION_BINARY_SIGNATURE_POLICY (CIG)

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessMitigationPolicy(IntPtr process, int policy, out uint flags, IntPtr size);

    /// <summary>返回 null 表示可以尝试注入；否则给出拦截原因。</summary>
    private static string? BlockedByMitigation(IntPtr process)
    {
        // ProhibitDynamicCode = BIT0：进程禁止生成/修改可执行内存，反射加载器必然失败。
        if (ReadMitigation(process, ProcessMitigationDynamicCode, out var acg) && (acg & 0x1) != 0)
            return "ACG=1（禁止动态代码，注入必然失败，已跳过）";

        // MicrosoftSignedOnly/StoreSignedOnly = BIT0/BIT1：只允许签名映像，手工映射同样过不去。
        if (ReadMitigation(process, ProcessMitigationSignature, out var cig) && (cig & 0x3) != 0)
            return "CIG=1（只允许签名映像，已跳过）";

        return null;
    }

    private static bool ReadMitigation(IntPtr process, int policy, out uint flags)
    {
        flags = 0;
        try { return GetProcessMitigationPolicy(process, policy, out flags, (IntPtr)sizeof(uint)); }
        catch { return false; }
    }

    private static InjectOutcome Inject(IntPtr process, int processId, byte[] dll, int featureMask)
    {
        var entryPoint = GetExecutableFunction(dll, "ReflectiveDllMain");
        if (entryPoint == 0) return new InjectOutcome(InjectStatus.Failed, "载荷缺少导出");

        var is64Payload = BitConverter.ToInt16(dll, BitConverter.ToInt32(dll, 0x3C) + 0x18) == 0x20B;
        var parametersOffset = (dll.Length + 15) & ~15;
        var parameters = BuildLoadParameters(is64Payload, parametersOffset, featureMask, out var parametersSize);

        var memory = VirtualAllocEx(process, IntPtr.Zero,
            (uint)(parametersOffset + parametersSize), MemCommitReserve, PageExecuteReadWrite);
        if (memory == IntPtr.Zero) return new InjectOutcome(InjectStatus.Failed, "VirtualAllocEx 失败");

        var ok = false;

        try
        {
            if (!WriteProcessMemory(process, memory, dll, dll.Length, out _))
            {
                return new InjectOutcome(InjectStatus.Failed, "写入载荷失败");
            }

            var headerOffset = (long)memory + parametersOffset;

            // 参数块里的 DllBase 必须先写进目标内存，所以这里按目标位宽把指针值算出来再写。
            if (is64Payload)
            {
                BitConverter.GetBytes((ulong)memory).CopyTo(parameters, 8);
            }
            else
            {
                BitConverter.GetBytes((uint)memory.ToInt64()).CopyTo(parameters, 4);
            }

            if (!WriteProcessMemory(process, (IntPtr)headerOffset, parameters, parameters.Length, out _))
            {
                return new InjectOutcome(InjectStatus.Failed, "写入参数块失败");
            }

            var thread = IntPtr.Zero;
            var status = NtCreateThreadEx(ref thread, 0x1FFFFF, IntPtr.Zero, process,
                (IntPtr)((long)memory + entryPoint), (IntPtr)headerOffset, false, 0, 0, 0, IntPtr.Zero);

            if (thread == IntPtr.Zero)
            {
                // 线程都没起来：多半是缓解措施/受保护进程。
                return new InjectOutcome(InjectStatus.Protected, $"NtCreateThreadEx=0x{status:X}");
            }

            WaitForSingleObject(thread, 1500);
            CloseHandle(thread);

            var imageBase = GetImageBase(process, processId);
            if (imageBase == IntPtr.Zero) return new InjectOutcome(InjectStatus.Failed, "读不到主模块基址");

            // DllMain 里要读注册表、装 hook，给它一点时间；header 出现即视为成功。
            for (var i = 0; i < 60; i++)
            {
                var header = ReadHeader(process, imageBase);
                if (header.Present)
                {
                    ok = true;

                    // header 里的构建号告诉界面这是当前版还是旧版载荷。
                    return new InjectOutcome(InjectStatus.Success, $"build={header.Build} mask=0x{header.Mask:X}");
                }

                Thread.Sleep(50);
            }

            return new InjectOutcome(InjectStatus.Protected, "线程已执行但 header 未出现");
        }
        finally
        {
            // 失败时把 RWX 区还回去；成功时这块内存由 DllMain 自己释放。
            if (!ok) VirtualFreeEx(process, memory, 0, 0x8000);
        }
    }

    /// <summary>按目标位宽构造 CT_LOAD_PARAMS 字节（x64: 8/8/4/4，x86: 4/4/4/4）。</summary>
    private static byte[] BuildLoadParameters(bool is64, int dllOffset, int featureMask, out int size)
    {
        size = is64 ? 24 : 16;
        var buffer = new byte[size];

        if (is64)
        {
            BitConverter.GetBytes(LoadParamsMagic).CopyTo(buffer, 0);
            BitConverter.GetBytes((ulong)dllOffset).CopyTo(buffer, 8); // 占位，实际值稍后写入
            BitConverter.GetBytes(featureMask).CopyTo(buffer, 16);
            BitConverter.GetBytes(0).CopyTo(buffer, 20);
        }
        else
        {
            BitConverter.GetBytes((uint)LoadParamsMagic).CopyTo(buffer, 0);
            BitConverter.GetBytes((uint)dllOffset).CopyTo(buffer, 4);
            BitConverter.GetBytes(featureMask).CopyTo(buffer, 8);
            BitConverter.GetBytes(0).CopyTo(buffer, 12);
        }

        return buffer;
    }

    // ------------------------------------------------------------------ 批量 / 回滚

    /// <summary>
    /// 一次操作注入多个 pid。rollbackOnFailure=true 时，任一失败就 detach 本次已成功的部分，
    /// 避免出现"一半隐藏一半没隐藏"；批量（热键全隐藏）用 false，保留成功的部分并如实报告。
    /// </summary>
    public static (List<(int Pid, InjectOutcome Outcome)> Results, int RolledBack) InjectGroup(
        IEnumerable<int> processIds, string dll64Path, string dll32Path, int featureMask, bool rollbackOnFailure = true)
    {
        var results = new List<(int Pid, InjectOutcome Outcome)>();
        var succeeded = new List<int>();

        foreach (var pid in processIds.Distinct())
        {
            var outcome = InjectOne(pid, dll64Path, dll32Path, featureMask);
            results.Add((pid, outcome));
            if (outcome.Status == InjectStatus.Success) succeeded.Add(pid);
        }

        // "进程已退出" 不算失败：枚举到执行之间进程消失是常态，不该因此回滚整组。
        var failed = results.Any(r => r.Outcome.Status is InjectStatus.Unauthorized
            or InjectStatus.Protected or InjectStatus.Failed or InjectStatus.MissingPayload);
        var rolledBack = 0;

        if (rollbackOnFailure && failed)
        {
            foreach (var pid in succeeded)
            {
                if (DetachOne(pid)) rolledBack++;
            }
        }

        return (results, rolledBack);
    }

    public static (int Ok, int Fail, int Skipped) InjectAll(string dll64Path, string dll32Path, int featureMask)
    {
        int ok = 0, fail = 0, skipped = 0;
        var self = Environment.ProcessId;

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == self || process.Id <= 4) { skipped++; continue; }
                if (IsExcluded(process.ProcessName)) { skipped++; continue; }

                var outcome = InjectOne(process.Id, dll64Path, dll32Path, featureMask);
                if (outcome.Injected) ok++; else fail++;
            }
            catch
            {
                fail++;
            }
            finally
            {
                process.Dispose();
            }
        }

        return (ok, fail, skipped);
    }

    // ------------------------------------------------------------------ 卸载

    public static (int Detached, int Failed) DetachAll()
    {
        int detached = 0, failed = 0;
        var self = Environment.ProcessId;

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == self || process.Id <= 4) continue;

                var handle = OpenProcess(ProcessAllAccess, false, process.Id);
                if (handle == IntPtr.Zero) continue;

                try
                {
                    var imageBase = GetImageBase(handle, process.Id);
                    if (imageBase == IntPtr.Zero) continue;

                    var header = ReadHeader(handle, imageBase);
                    if (!header.Present) continue;

                    if (DetachViaHeader(handle, process.Id, imageBase, header)) detached++;
                    else failed++;
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
            catch
            {
                failed++;
            }
        }

        return (detached, failed);
    }

    public static bool DetachOne(int processId)
    {
        var handle = OpenProcess(ProcessAllAccess, false, processId);
        if (handle == IntPtr.Zero) return false;

        try
        {
            var imageBase = GetImageBase(handle, processId);
            if (imageBase == IntPtr.Zero) return false;

            var header = ReadHeader(handle, imageBase);
            return header.Present && DetachViaHeader(handle, processId, imageBase, header);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static bool DetachViaHeader(IntPtr process, int processId, IntPtr imageBase, CtHeader header)
    {
        if (header.Detach == 0) return false;

        var thread = CreateRemoteThread(process, IntPtr.Zero, 0, (IntPtr)(long)header.Detach, IntPtr.Zero, 0, out _);
        if (thread == IntPtr.Zero) return false;

        WaitForSingleObject(thread, 5000);
        CloseHandle(thread);

        return WaitForHeaderCleared(process, imageBase, 2000);
    }

    // ------------------------------------------------------------------ 状态读取

    /// <summary>pid → (构建号, 功能掩码)，用于界面显示注入状态。</summary>
    public static Dictionary<int, CtHeader> ReadInjected() =>
        ReadInjected(null);

    /// <summary>
    /// 只检查指定 pid 的 header。界面刷新走这条路径：全机扫描要 OpenProcess + 读 PEB，246 个进程
    /// 约 40–60ms，而界面真正关心的只有"自己注入过的那几个"。
    /// </summary>
    public static Dictionary<int, CtHeader> ReadInjected(IEnumerable<int>? processIds)
    {
        var result = new Dictionary<int, CtHeader>();
        var self = Environment.ProcessId;
        var candidates = processIds is null
            ? Process.GetProcesses().Select(p => p.Id).ToList()
            : processIds.Distinct().ToList();

        foreach (var pid in candidates)
        {
            if (pid == self || pid <= 4) continue;

            try
            {
                var handle = OpenProcess(ProcessQueryLimited | 0x0010, false, pid);
                if (handle == IntPtr.Zero) continue;

                try
                {
                    var imageBase = GetImageBase(handle, pid);
                    if (imageBase == IntPtr.Zero) continue;

                    var header = ReadHeader(handle, imageBase);
                    if (header.Present) result[pid] = header;
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
            catch
            {
                // 受保护进程读不到就当没注入，不要影响整页。
            }
        }

        return result;
    }

    public static int CountInjected() => ReadInjected().Count;

    /// <summary>读取单个进程的 ct header（验证用）：signature / 构建号 / 功能掩码。</summary>
    public static string InspectHeader(int processId)
    {
        var handle = OpenProcess(ProcessAllAccess, false, processId);
        if (handle == IntPtr.Zero) return $"pid={processId} header=none reason=OpenProcess";
        try
        {
            var imageBase = GetImageBase(handle, processId);
            if (imageBase == IntPtr.Zero) return $"pid={processId} header=none reason=base";

            var header = ReadHeader(handle, imageBase);
            return header.Present
                ? $"pid={processId} header=0x{header.Signature:X4} build={header.Build} mask=0x{header.Mask:X} detach=0x{header.Detach:X}"
                : $"pid={processId} header=none";
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    // ------------------------------------------------------------------ 自检 / 基准 / 探针

    public static string SelfTest(string dll64Path, string dll32Path)
    {
        var result = InjectAll(dll64Path, dll32Path, FeatureAll);

        // 关键：把自己也注入，否则本进程的枚举视图是"未被过滤"的，测出来的永远是可见。
        var selfPath = Environment.Is64BitProcess ? dll64Path : dll32Path;
        var self = InjectSelf(selfPath, FeatureHideProcess);

        // 配置线程是异步加载的，等它把 Configuration 建好再统计，否则永远是"未隐藏"。
        Thread.Sleep(1500);

        var visible = Process.GetProcesses();
        var notepads = visible.Count(p => p.ProcessName.Equals("notepad", StringComparison.OrdinalIgnoreCase));

        return $"inject ok={result.Ok} fail={result.Fail} skipped={result.Skipped}; selfInjected={self} visible={visible.Length} notepadVisible={notepads}";
    }

    public static InjectOutcome InjectSelf(string dllPath, int featureMask) =>
        InjectOne(Environment.ProcessId, dllPath, dllPath, featureMask);

    /// <summary>
    /// 性能判据：同一个进程里测目录枚举耗时，再自注入指定掩码后重测。
    /// 只勾「隐藏进程」（掩码 1）时，文件/注册表 hook 不装，耗时应回到接近基线。
    /// </summary>
    public static string Bench(string dllPath, int featureMask, string directory)
    {
        var baseline = MeasureBest(directory, 3);
        var baselineCount = BenchCount;
        var cpuBefore = MeasureCpu();
        var windowsBefore = MeasureWindows();
        var label = "未注入（对照）";

        if (featureMask >= 0)
        {
            label = InjectSelf(dllPath, featureMask).Label;
            Thread.Sleep(1200);
        }

        var after = MeasureBest(directory, 3);
        var afterCount = BenchCount;
        var windowsAfter = MeasureWindows();

        // 同时测一次纯 CPU 计算：如果它也变慢，说明不是 hook 的逐调用开销，而是进程级状态。
        var cpuAfter = MeasureCpu();

        // 第三段：把自己身上的载荷脱掉再测一次，用来分清"hook 开销"和"注入后进程状态"。
        var post = -1L;
        if (featureMask >= 0)
        {
            DetachOne(Environment.ProcessId);
            Thread.Sleep(400);
            post = MeasureBest(directory, 3);
        }

        return $"dir={directory} mask=0x{featureMask:X} entries={baselineCount}/{afterCount} baseline={baseline}ms after={after}ms post={post}ms cpu={cpuBefore}/{cpuAfter}ms win={windowsBefore}/{windowsAfter}ms inject={label}";
    }

    /// <summary>
    /// 窗口枚举耗时（100 次 EnumWindows 取最小）。窗口 hook 的代价就体现在这里：
    /// 每次枚举每个窗口都要判一次隐藏，未缓存时还要 OpenProcess 拿进程名。
    /// </summary>
    private static long MeasureWindows()
    {
        var best = long.MaxValue;

        for (var round = 0; round < 3; round++)
        {
            var watch = Stopwatch.StartNew();

            for (var i = 0; i < 100; i++)
            {
                EnumWindows((_, _) => true, IntPtr.Zero);
            }

            watch.Stop();
            if (watch.ElapsedMilliseconds < best) best = watch.ElapsedMilliseconds;
        }

        return best;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    /// <summary>纯 CPU 计算耗时（固定迭代次数），用于判断进程级 vs 调用级开销。</summary>
    private static long MeasureCpu()
    {
        var watch = Stopwatch.StartNew();
        var acc = 0L;

        for (var i = 0; i < 20_000_000; i++)
        {
            acc += (long)i * i % 7;
        }

        watch.Stop();
        BenchCpuSink = acc;
        return watch.ElapsedMilliseconds;
    }

    private static long BenchCpuSink { get; set; }

    /// <summary>多轮取最小值：First-pass 抖动（杀软/文件缓存）会把单次测量拉高。</summary>
    private static long MeasureBest(string directory, int rounds)
    {
        var best = long.MaxValue;

        for (var i = 0; i < rounds; i++)
        {
            var value = MeasureEnumeration(directory);
            if (value < best) best = value;
        }

        return best;
    }

    private static long MeasureEnumeration(string directory)
    {
        // 预热一次，避免首次目录缓存把基线抬高。
        _ = EnumerateTree(directory);

        var watch = Stopwatch.StartNew();
        var count = EnumerateTree(directory);
        watch.Stop();

        BenchCount = count;
        return watch.ElapsedMilliseconds;
    }

    /// <summary>当前进程最近一次基准枚举到的条目数（只用于报告，不参与判定）。</summary>
    public static long BenchCount { get; private set; }

    /// <summary>手工遍历：跳过无权访问的子目录，保证在 System32 / Program Files 上也跑得完。</summary>
    private static long EnumerateTree(string root)
    {
        long count = 0;
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();

            try
            {
                foreach (var sub in Directory.EnumerateDirectories(current))
                {
                    count++;
                    stack.Push(sub);
                }
            }
            catch
            {
                // 无权限的子目录直接跳过
            }

            try
            {
                count += Directory.EnumerateFiles(current).Count();
            }
            catch
            {
                // 同上
            }
        }

        return count;
    }

    /// <summary>
    /// 隐藏判据探针：自注入进程隐藏 hook 后，统计指定进程名在当前进程视图里还剩几个。
    /// </summary>
    public static string Probe(string dllPath, string processName)
    {
        var before = Process.GetProcessesByName(processName).Select(p => p.Id).OrderBy(x => x).ToArray();
        var outcome = InjectSelf(dllPath, FeatureHideProcess);
        Thread.Sleep(1500);
        var after = Process.GetProcessesByName(processName).Select(p => p.Id).OrderBy(x => x).ToArray();

        return $"name={processName} before=[{string.Join(",", before)}] after=[{string.Join(",", after)}] inject={outcome.Label}";
    }

    // ------------------------------------------------------------------ 底层

    private static bool IsProcessAlive(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsTarget64Bit(int processId)
    {
        if (!Environment.Is64BitOperatingSystem) return false;

        var handle = OpenProcess(ProcessQueryLimited, false, processId);
        if (handle == IntPtr.Zero) return Environment.Is64BitProcess;

        try
        {
            return !IsWow64Process(handle, out var wow64) || !wow64;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// 目标主模块基址。打包应用（任务管理器）的 MainModule 会抛异常，此时退回读 PEB。
    /// </summary>
    private static IntPtr GetImageBase(IntPtr handle, int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            var main = process.MainModule;
            if (main is not null && main.BaseAddress != IntPtr.Zero) return main.BaseAddress;
        }
        catch
        {
            // 包了一层壳的进程读不到 MainModule，继续走 PEB。
        }

        return ReadPebImageBase(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr ExitStatus;
        public IntPtr PebBaseAddress;
        public IntPtr AffinityMask;
        public IntPtr BasePriority;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    private static IntPtr ReadPebImageBase(IntPtr handle)
    {
        var info = new ProcessBasicInformation();
        var size = Marshal.SizeOf<ProcessBasicInformation>();
        var buffer = Marshal.AllocHGlobal(size);

        try
        {
            if (NtQueryInformationProcess(handle, 0, buffer, size, out _) != 0) return IntPtr.Zero;
            info = Marshal.PtrToStructure<ProcessBasicInformation>(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        if (info.PebBaseAddress == IntPtr.Zero) return IntPtr.Zero;

        // PEB.ImageBaseAddress: 0x10 (x64) / 0x08 (x86). 64 位读取器读 WOW64 目标的 PEB 时，
        // 该字段仍然是 32 位映像基址。
        var offset = Environment.Is64BitProcess ? 0x10 : 0x08;
        var buffer2 = new byte[IntPtr.Size];

        if (!ReadProcessMemory(handle, info.PebBaseAddress + offset, buffer2, buffer2.Length, out _)) return IntPtr.Zero;

        var value = IntPtr.Size == 8 ? (IntPtr)BitConverter.ToInt64(buffer2, 0) : (IntPtr)BitConverter.ToInt32(buffer2, 0);
        return value;
    }

    private static CtHeader ReadHeader(IntPtr handle, IntPtr imageBase)
    {
        var buffer = new byte[14];
        if (!ReadProcessMemory(handle, imageBase + 40, buffer, buffer.Length, out _)) return default;

        var signature = BitConverter.ToUInt16(buffer, 0);
        var detach = BitConverter.ToUInt64(buffer, 2);
        var build = BitConverter.ToUInt16(buffer, 10);
        var mask = BitConverter.ToUInt16(buffer, 12);

        return new CtHeader(signature, detach, build, mask);
    }

    private static bool WaitForHeaderCleared(IntPtr handle, IntPtr imageBase, int timeoutMs)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            if (!ReadHeader(handle, imageBase).Present) return true;
            Thread.Sleep(50);
        }

        return !ReadHeader(handle, imageBase).Present;
    }

    /// <summary>取某个导出符号在文件里的偏移（用于读 CtPayloadBuild 这类数据导出）。</summary>
    private static int FindExportOffset(byte[] image, string symbol)
    {
        var ntHeaders = BitConverter.ToInt32(image, 0x3C);
        var optionalOffset = ntHeaders + 0x18;
        var is64 = BitConverter.ToInt16(image, optionalOffset) == 0x20B;
        var exportRva = BitConverter.ToInt32(image, optionalOffset + (is64 ? 0x70 : 0x60));
        if (exportRva == 0) return 0;

        var exportDirectory = RvaToOffset(image, exportRva);
        var numberOfNames = RvaToOffset(image, BitConverter.ToInt32(image, exportDirectory + 0x18));
        var names = RvaToOffset(image, BitConverter.ToInt32(image, exportDirectory + 0x20));
        var ordinals = RvaToOffset(image, BitConverter.ToInt32(image, exportDirectory + 0x24));
        var functions = RvaToOffset(image, BitConverter.ToInt32(image, exportDirectory + 0x1C));

        for (var i = 0; i < numberOfNames; i++)
        {
            var nameOffset = RvaToOffset(image, BitConverter.ToInt32(image, names + i * 4));
            if (ReadAscii(image, nameOffset) != symbol) continue;

            var ordinal = BitConverter.ToInt16(image, ordinals + i * 2);
            return RvaToOffset(image, BitConverter.ToInt32(image, functions + ordinal * 4));
        }

        return 0;
    }

    private static string ReadAscii(byte[] image, int offset)
    {
        var end = offset;
        while (end < image.Length && image[end] != 0) end++;
        return System.Text.Encoding.ASCII.GetString(image, offset, end - offset);
    }

    private static int GetExecutableFunction(byte[] image, string functionName)    {
        var ntHeaders = BitConverter.ToInt32(image, 0x3C);
        var optionalOffset = ntHeaders + 0x18;
        var is64 = BitConverter.ToInt16(image, optionalOffset) == 0x20B;
        var exportRva = BitConverter.ToInt32(image, optionalOffset + (is64 ? 0x70 : 0x60));

        var exportDirectory = RvaToOffset(image, exportRva);
        var numberOfNames = RvaToOffset(image, BitConverter.ToInt32(image, exportDirectory + 0x18));
        var names = RvaToOffset(image, BitConverter.ToInt32(image, exportDirectory + 0x20));
        var ordinals = RvaToOffset(image, BitConverter.ToInt32(image, exportDirectory + 0x24));

        for (var i = 0; i < numberOfNames; i++)
        {
            var nameOffset = RvaToOffset(image, BitConverter.ToInt32(image, names));
            var name = new string(image.Skip(nameOffset).Take(functionName.Length + 10).Select(b => (char)b).ToArray());

            if (name.Contains(functionName))
            {
                var functions = RvaToOffset(image, BitConverter.ToInt32(image, exportDirectory + 0x1C));
                return RvaToOffset(image, BitConverter.ToInt32(image, functions + BitConverter.ToInt16(image, ordinals) * 4));
            }

            names += 4;
            ordinals += 2;
        }

        return 0;
    }

    private static int RvaToOffset(byte[] image, int rva)
    {
        var ntHeaders = BitConverter.ToInt32(image, 0x3C);
        short sections = BitConverter.ToInt16(image, ntHeaders + 0x6);
        short optionalSize = BitConverter.ToInt16(image, ntHeaders + 0x14);

        for (short i = 0; i < sections; i++)
        {
            var section = new byte[0x28];
            Buffer.BlockCopy(image, ntHeaders + 0x18 + optionalSize + i * 0x28, section, 0, 0x28);

            var virtualAddress = BitConverter.ToInt32(section, 0xC);
            var sizeOfRawData = BitConverter.ToInt32(section, 0x10);
            var pointerToRawData = BitConverter.ToInt32(section, 0x14);

            if (i == 0 && rva < pointerToRawData) return rva;
            if (rva >= virtualAddress && rva < virtualAddress + sizeOfRawData)
                return rva - virtualAddress + pointerToRawData;
        }

        return 0;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, uint size, uint allocationType, uint protect);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern bool VirtualFreeEx(IntPtr process, IntPtr address, uint size, uint freeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr process, IntPtr baseAddress, byte[] buffer, int size, out IntPtr written);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr process, IntPtr baseAddress, byte[] buffer, int size, out IntPtr read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateRemoteThread(IntPtr process, IntPtr attributes, uint stackSize,
        IntPtr startAddress, IntPtr parameter, uint flags, out uint threadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsWow64Process(IntPtr process, out bool wow64);

    [DllImport("ntdll.dll", SetLastError = true)]
    private static extern IntPtr NtCreateThreadEx(ref IntPtr thread, uint desiredAccess, IntPtr objectAttributes,
        IntPtr process, IntPtr startAddress, IntPtr parameter, bool suspended, int stackZeroBits, int sizeOfStack,
        int maximumStackSize, IntPtr attributeList);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int informationClass, IntPtr information,
        int informationLength, out int returnLength);
}
