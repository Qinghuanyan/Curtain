# Curtain

Windows 用户态（ring 3）的窗口与对象呈现管理工具。它做三件事，且只做这三件事：

1. **枚举级隐藏**：让指定进程（按 PID）从任务管理器、Alt-Tab 等程序的结果里消失。
   文件、注册表键值、服务、TCP/UDP、用户名等对象也可显式指定（按值数据匹配）。
2. **任务栏移除**：把窗口从任务栏与 Alt-Tab 中移除（翻转 `WS_EX_TOOLWINDOW`，可逆）。
3. **采集排除**：让指定窗口不出现在屏幕共享与录屏里（`WDA_EXCLUDEFROMCAPTURE`），本机仍然可见可操作。

来源、许可证与合并边界见 [PROVENANCE.md](PROVENANCE.md)。架构、判据与实测数字见 [Project.md](Project.md)，
本轮进展见 [Progress.md](Progress.md)。

## 形态

按需注入，**没有常驻服务**：

- `CurtainConsole.exe` 双击自我提权 → 修配置键 DACL → 打开控制台；不自动注入任何进程。
- 勾选某行的开关才生效：**隐藏进程只注入观察者**（explorer / 任务管理器），目标进程本身不碰；
  **防截屏 / 任务栏**只注入拥有窗口的那个进程（Edge/Chrome 不会打进 renderer 子进程）。
  行级「隐藏进程」按应用写 `process_names`（重启后仍生效）；展开后对单个实例操作才写 `pid`。
- 注入时按需装 hook 子集（进程 / 窗口 / 采集 / 对象类），未勾选的能力不装。
- `--detach-all` 把 DLL 从所有进程卸掉，hook 还原，不需要重启。

## 目录

| 路径 | 作用 |
| --- | --- |
| `ctcore/` | 核心 DLL：hook 表（按功能掩码分组）、配置系统、窗口亲和性 |
| `ctapi/` | 公共 API：配置读取、PEB 遍历、PE 头、ct header、NT 结构定义 |
| `ReflectiveDllMain/` | 反射加载 shellcode（接收 `CT_LOAD_PARAMS`：DLL 基址 + 功能掩码） |
| `Service*/` `Install*/` `Stager/` `Unhook/` `Uninstall*/` | 上游遗留的安装/卸载链路（当前形态不依赖它们） |
| `CurtainConsole/` | 控制台：WPF + WebView2 承载 `wwwroot/index.html`（单文件 HTML） |
| `tools/` | 构建、打包、改名门禁、界面截图、诊断脚本 |
| `tests/run-tests.ps1` | 回归脚本（单进程注入 + 自注入基准，结束时脱钩清规则） |

## 配置

配置键 `HKLM\SOFTWARE\$7cconfig`（启动器自动给 `Users` FullControl）。
字符串条目一律写 **REG_SZ 的值数据**（值名只是索引）；`pid` 子键写 REG_DWORD。

| 名称 | 类型 | 作用 |
| --- | --- | --- |
| `pid` | 子键（DWORD） | 按 PID 隐藏（界面默认走这里） |
| `process_names` | 子键 | 按进程名隐藏 |
| `paths` / `registry_paths` / `service_names` / `user_names` / `startup` | 子键 | 对象类隐藏 |
| `tcp_local` / `tcp_remote` / `udp` | 子键 | 按端口隐藏连接 |
| `capture` / `nocapture` | 子键 | 逐进程强制开 / 关防截屏（覆盖全局模式） |
| `taskbar` | 子键 | 逐进程移除任务栏按钮 |
| `hidecapture` | DWORD | 0 关（默认）/ 1 仅隐藏进程的窗口 / 2 全部注入进程 |
| `hidetaskbar` | DWORD | 1 时额外翻转 `WS_EX_TOOLWINDOW`（默认 0，关闭后自动还原） |
| `hotkey` | DWORD | 1 启用全局热键 Ctrl+Alt+H（默认 1） |
| `closetotray` | DWORD | 1 关闭窗口时缩到托盘（默认 1），0 则关闭即退出 |
| `pause` | DWORD | 1 全局暂停：规则保留，隐藏与窗口状态退回 |

## 日常使用

- 托盘常驻：显示主窗口 / 全部隐藏 / 全部恢复 / 紧急复原 / 退出；关掉窗口默认缩到托盘。
- 「拾取窗口」：控制台先藏 2.5 秒，把鼠标移到目标窗口上就定位到对应行。
- 「完全还原」：清空全部规则（含对象类）、把模式与暂停归零、卸载所有注入；载荷卸载前会把任务栏样式与采集排除还原，
  所以别的程序不会留下残留，觉得机器变卡或误操作时用这个（命令行 `--full-restore` 等价）。
- 行上的注入标记：只有「防截屏 / 任务栏」需要注入目标进程，纯隐藏只显示「观察者已注入 / 未就绪」——
  隐藏由 explorer / 任务管理器里的 hook 过滤，目标进程里没有 DLL 是正常的。
- 失效的 `pid` 规则每 30 秒自动清理一次；对象页每条规则都能直接删除。
- 键盘：↑↓ 选行、空格切换隐藏、Enter 展开、Esc 清筛选；行内失败可直接「重试」。
- 「拾取窗口」选定后可以只对**这一个窗口**生效（排除采集 / 移除任务栏），不影响同进程的其它窗口。
- 命令行：`--list-windows`、`--hide-window=<hwnd>`、`--show-window=<hwnd>`、`--affinity=<pid>`。
- 设置页「检查更新」比 GitHub 最新 Release；托盘悬停显示「已暂停 / 规则数 / 已注入数」。
- 命令行：`--elevate` 显式提权后再执行（对高权限目标注入时用）；`--full-restore` 完全还原。
- 「暂停」：规则保留、只是不生效，适合临时切换；恢复后 3 秒内自动回到原状态。
- 「场景」：把当前整组规则存成快照（`%ProgramData%\Curtain\profiles.json`），一键切换录课 / 演示 / 全关。

## 构建

```powershell
# 一次构建：递增构建号 -> 载荷 DLL -> Stager -> 控制台
# （Windows PowerShell 5.1 与 pwsh 7 都能跑；本机 TrackFileAccess=false，C++ 侧一律 Rebuild）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build.ps1

# 打包（self-contained，目标机无需 .NET）-> release/*.zip + SHA256SUMS.txt
powershell -NoProfile -ExecutionPolicy Bypass -File tools\package.ps1

# 上游遗留链（Service / Install / Uninstall）默认不构建（当前形态用不到），但保持可编译；
# 需要时加 -IncludeLegacy
```

每次构建会自动递增 `ctapi/ctbuild.h` 的构建号，并重新生成 `CurtainConsole/BuildInfo.g.cs` 与
`CurtainConsole/Version.g.props`（后者让 exe/dll 的文件属性版本与界面显示一致）；
已注入的旧副本会被识别为「旧版」并在下次注入时自动替换。

## 性能

- 隐藏目标只装 `0x1`（进程隐藏）；窗口 hook 只给观察者。每窗口的进程名解析走缓存。
- 100×EnumWindows：旧构建 36–38ms → 现在 3ms；注入后不再写诊断日志。
- 命令立即回包（~7ms），注入在后台完成；界面刷新 12ms（首次全机认领 81ms）。

## 验证

```powershell
pwsh -NoProfile -File tests\run-tests.ps1      # 40 项回归（-SkipUi 跳过截图）
pwsh -NoProfile -File tools\rename-gate.ps1    # 期望 GATE: PASS（源码 + 二进制）
pwsh -NoProfile -File tools\ui-shots.ps1       # 1440 / 1024 / 390 三档截图
```

无界面模式：`--detach-all`、`--inject-pid=N [--mask=HEX]`、`--bench [--mask=none|HEX]`、
`--probe=名字`、`--header=pid`、`--state`、`--exec[-file]=JSON`、`--hide-all` / `--restore-all`。

## 边界

这是 ring 3 工具。内核回调、ETW、系统日志 7045、`NtGetNextProcess`、句柄表、
`GetWindowDisplayAffinity`、`PrintWindow`、采集卡与手机拍屏都能看到真实状态。
它改变的是「查询结果」与「采集结果」，不是「事实」。受保护进程（PPL）无法注入，界面会显示「无权注入 / 受保护」。

仅用于自有环境与授权测试。
