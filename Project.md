# Curtain（幕）

Windows 用户态（ring 3）的窗口与对象呈现管理工具：把指定进程从「枚举结果」里隐藏，
把指定窗口从「采集结果」里排除，并把窗口从任务栏 / Alt-Tab 移除。三件事相互独立，可单独开启。

来源与许可证见 [PROVENANCE.md](PROVENANCE.md)。

## 真实路径与用途

- 工程根：`D:\Github\Curtain`
- 语言与构建：C（MSVC，`curtain.slnx`）+ FASM（`SlnBin/FASM`）+ C# WPF（控制台，net8.0-windows）
- 隐藏对象：本进程 / 文件与目录 / 注册表键值 / 服务 / TCP-UDP / 联接点 / 命名管道 / 计划任务
- 采集排除：`SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`；任务栏移除：翻转 `WS_EX_TOOLWINDOW`

## 架构：按需注入（**没有常驻服务**）

1. `CurtainConsole.exe` 双击 → 自我提权（UAC）→ 修配置键 DACL → 打开控制台。**不自动注入任何进程**。
2. 用户勾选某行的某个开关 → 写规则 + **只注入该进程**（勾"隐藏进程"时连带注入观察者 `explorer` / 任务管理器）。
3. 规则变更由目标进程内的配置线程 3 秒内轮询生效。
4. `--detach-all` 把 DLL 从所有进程卸掉（hook 还原），不需要重启。

### 两层状态

| 层 | 位置 | 生命周期 | 界面表现 |
|---|---|---|---|
| 规则 | `HKLM\SOFTWARE\$7cconfig` | 持久，重启仍在 | 开关亮/灭 |
| 注入 | 目标进程内存里的 DLL | 易失，重启或 `--detach-all` 消失 | 「已注入 N 个」/ 行上的注入标记 |

「脱离注入」只卸 DLL。「清空规则」只删注册表，需要连点两次确认。

### 观察者

隐藏改的是「查询结果」，所以**查询者自身**必须被注入才看得见效果：任务管理器、Alt-Tab / 任务栏
（由 `explorer.exe` 渲染）。勾选隐藏时控制台自动连带注入它们。

### 功能掩码（hook 子集）

注入时把 `CT_LOAD_PARAMS{ Magic, DllBase, FeatureMask }` 写在 DLL 字节之后，反射加载器把整个参数块
作为 `reserved` 传给 DllMain，DllMain 取 `FeatureMask` 交给 `InitializeRootkit`。载荷只安装被勾选的能力：

| 位 | 含义 | 安装的 hook |
|---|---|---|
| `0x1` | 进程隐藏 | `NtQuerySystemInformation`、`NtResumeThread`（无内嵌载荷时直接短路）、PDH 两个计数器 |
| `0x2` | 窗口类 | `NtUserBuildHwndList` |
| `0x4` | 采集排除 / 任务栏 | 不装 hook；启用窗口亲和性与样式维护线程 |
| `0x8` | 文件/注册表/服务/网络/用户 | `NtQueryDirectoryFile(Ex)`、`NtQueryKey`、`NtEnumerateKey/ValueKey`、`EnumServicesStatus*`、`NtDeviceIoControlFile`、`samlib`、`amsi` |

**掩码分配（性能关键）**：进程隐藏**只注入观察者**（explorer / 任务管理器，`0x1|0x2`），目标进程一个都不碰——
查询结果由查询者进程的 hook 过滤。窗口相关（采集排除 / 任务栏）只注入**窗口宿主**进程（**`0x4` 维护位**，不带窗口 hook），
不碰 Chromium 的 renderer/GPU 子进程；`0x4` 只在有 capture / taskbar 规则时安装。
`hidecapture` 默认 **0（关）**，不再默认给每个被隐藏应用挂窗口 hook。
`CT_LOAD_PARAMS` 的 `Magic` 不匹配（旧调用方直接传 DLL 缓冲）时反射加载器直接返回 FALSE，不误读。

### 每窗口开销（2026-11-29 优化）

`NtUserBuildHwndList` 每次枚举都会对**每个窗口**判一次隐藏。原实现每次 `OpenProcess + GetProcessImageFileNameW`；
现在走进程名缓存（256 项、SRWLOCK 保护、按 pid 解析一次），并且名字规则为空时直接跳过比较：
100 次 `EnumWindows` 从 **36–38ms 降到 3ms**（约 12 倍）。`NtQuerySystemInformation` 的进程名判定也不再对
每个进程条目做一次堆分配（栈缓冲 + 空列表快路径）。

### ct header（含构建号与掩码）

目标主模块 `+40` 起 14 字节：`WORD signature(0x6374)`、`DWORD64 detach 指针`、`WORD 构建号`、`WORD 功能掩码`。
`WriteCTHeader` 失败即"已被注入"，`InitializeRootkit` 返回 FALSE（保留上游防重复注入语义）。

注入器先读 header：
- 构建号 = 载荷自带构建号（`CtPayloadBuild` 导出值）且掩码相同 → `AlreadyCurrent`，跳过；
- 构建号或掩码不同 → 先 detach 再注入，保证内存里跑的是当前载荷与当前功能集；
- 界面据此显示「已注入（旧版）」。

### 注入流水线：命令立即返回

写规则后注入被排到后台线程，命令立刻回包（`已隐藏 N 个进程（后台注入中）`）；完成后通过
`Bridge.StateChanged` 推一条 `{event:"state"}` 给 WebView，界面再刷新。行上显示「处理中…」，
并用本地乐观状态避免开关"弹回去"。无界面模式（`--exec` / `--state` / `--inject-pid`）会等后台收尾再退出。

### 注入三态与回滚

- 结局只有四种：`成功` / `已注入（当前版）` / `无权注入`（`OpenProcess` 报 5） / `受保护`（线程起了但 header 没出现）；
  进程消失记为跳过，不算失败。
- 一次操作注入多个 pid（同名多进程分组）时，任一失败就 **detach 本次已成功的部分并撤销本次新写的规则**，
  避免"一半隐藏一半没隐藏"。
- 热键「全部隐藏」是批量操作，不做整体回滚：成功的保留、失败的跳过并如实报告；
  同时跳过外壳与系统宿主（explorer / 开始菜单 / 输入法 / 终端 / 本工具 / Agent 宿主）。

## 控制台

WPF + WebView2 承载 `wwwroot/` 下的静态前端：`index.html`（结构）+ `app.css`（token → 组件 → 工具类 → 媒体查询）+
`app.js`（渲染与桥），带 CSP `default-src 'none'; style-src 'self'; script-src 'self'`，`postMessage` 桥，
只有注册表读写与只读查询两条路径，不新增命名管道、不建监听端口。

### 观察者与提权（2026-12-05）

隐藏改的是「查询结果」，所以**看结果的那个进程自己必须被注入**：`explorer`（任务栏/Alt-Tab）与
`Taskmgr`（任务管理器）。原来只在"规则变更那一刻"同步一次，任务管理器往往之后才打开 → 它看到的是
未过滤的原始列表，"隐藏了却还看得见"。现在控制台启动时拉起**观察者看门狗**（2.5 秒一轮，只在有
隐藏/对象规则时干活），后开的 Taskmgr、重启的 explorer 都会在 2 秒内补注入；「脱离注入」会把看门狗
暂停（直到下一次规则变更），不会刚卸掉又被注回去。

**任务管理器是 High IL 进程**：非提权的控制台 `OpenProcess` 直接返回 5，注入不进去。双击启动会先
`runas` 自我提权；如果 UAC 被取消/被策略拒绝，进程页顶部会显示横幅并提供「以管理员身份重启」按钮。
命令行诊断：`CurtainConsole.exe --observers` 直接报出 explorer / Taskmgr 是否带头、当前是否提权。

### 注入范围（2026-12-05）

窗口维护位（`0x4`，采集排除 / 任务栏）**只注入拥有可见顶层窗口的那个进程**。规则是按进程名写的，
但 Chromium 的 renderer / GPU / utility 同名同规则却没有窗口、且带 ACG/DEP 加固——注进去会让反射加载器
执行失败并把整个进程带走（实测 msedge `0xc0000005` / WER `BEX64` / 出错模块 `unknown`）。
另外注入结果为「受保护」的 PID 会被记进会话黑名单，不再重试（每次重试等于再崩一次），「脱离注入」清空。

### 载荷边界（2026-12-05，构建 1930）

载荷只做 **Windows 规定必须由窗口所属进程调用**的那一件事：`SetWindowDisplayAffinity`。
任务栏（`WS_EX_TOOLWINDOW`）改由控制台 `TaskbarStyles.cs` 跨进程做——实测 notepad `0x110 → 0x190 → 0x110`，
原始样式记在 `%ProgramData%\Curtain\window-style.json` 并在还原前校验句柄/类名。
因此**任务栏规则不再注入目标进程**，任务栏规则单独存在时 `mask=0`。

注入前还会查目标的缓解措施：ACG / CIG 命中直接判「受保护」而不尝试。
规则→掩码的纯逻辑可用 `CurtainConsole.exe --selftest-rules` 自检（9 条断言，无需注入/管理员）。

页面：进程（主轴）/ 对象 / 自检 / 设置。进程页一行一个应用（同名多进程合并，展开可单实例操作），
每行三个开关：隐藏进程（写 `pid`）、任务栏（写 `taskbar`）、防截屏（写 `capture`/`nocapture`）。
行高 ≥44px，整格都是可点热区；≤560px 时每行切成卡片、每个开关带文字标签；390 宽不横向裁切。

### 刷新成本

- 注入态只查「注入台账」里的 pid（首次启动做一次全机扫描认领旧注入）：界面刷新从 ~40–65ms 降到 **12ms**。
- 规则组（pid / process_names / capture / nocapture / taskbar / 对象）一次读入，不再 per-process 重读。
- 窗口列表有 3 秒缓存，写规则不再让它失效。

### 应用规则、托盘与紧急复原

行上的「隐藏进程」写 `process_names`（按应用，进程重启后仍生效）；展开后对单个实例操作才写 `pid`。
控制台每 30 秒清一次指向已退出进程的 pid 规则，避免"部分隐藏"长期挂着。
设置页的「完全还原」= 清空全部规则（含对象类）+ 模式与暂停归零 + 把 DLL 从所有进程卸掉；
载荷在卸载前会把自己改过的任务栏样式与采集排除还原，所以别的程序不会留下"窗口莫名不在任务栏"这类残留，不用重启。
窗口关掉默认缩到托盘（`closetotray=0` 改成关掉即退出）；托盘右键有全部隐藏 / 全部恢复 / 紧急复原 / 退出。
进程页的「拾取窗口」会把控制台藏 2.5 秒，取光标下窗口并定位到对应行。

### 窗口级规则（只处理指定窗口）

`window_rules` 子键里每条值数据是 `mode|class|title`（mode = `capture` / `taskbar` / `both`）：
命中规则的窗口只按该规则处理，没命中的窗口继续走进程级/全局规则。界面上的「拾取窗口」会给出
「只排除这个窗口 / 只移除这个窗口的任务栏」两个按钮；命令行对应 `--hide-window=<hwnd>` / `--show-window=<hwnd>`。
一条都没有时行为与以前一致（按进程全部窗口处理）。

### 暂停与场景

「暂停」只翻配置键里的 `pause` 一个 DWORD：载荷的配置线程每 3 秒重读一次，暂停时拿到的是一份空规则，
所以隐藏与窗口状态会在几秒内自己退回，规则一条都不丢；恢复后同样自动生效。
「场景」把当前全部规则（pid / process_names / capture / nocapture / taskbar + 两个模式）存成一份快照，
放在 `%ProgramData%\Curtain\profiles.json`，一键应用；应用后注入状态会跟着对齐（不需要 hook 的卸掉，需要的补上）。

### 无界面模式

`--launch`、`--detach-all`、`--inject-pid=N [--mask=HEX]`、`--inject-all [--mask]`、`--selftest`、
`--bench [--mask=none|HEX] [--dir=…]`（自注入后测目录枚举 / 纯 CPU / 窗口枚举耗时）、
`--probe=名字`、`--header=pid`、`--state`（导出界面状态 JSON 并报告两次构建耗时）、
`--exec[-file]=JSON`、`--hide-all` / `--restore-all`。

## 配置键

`HKLM\SOFTWARE\$7cconfig`，DACL 授予 `Users FullControl`（启动器自动设置）。
字符串条目一律写 **REG_SZ 的值数据**（值名只是索引）；`pid` 子键写 REG_DWORD 的 pid。

子键：`pid`、`process_names`、`paths`、`registry_paths`、`service_names`、`tcp_local`、`tcp_remote`、
`udp`、`user_names`、`startup`、`capture`、`nocapture`、`taskbar`。
DWORD：`hidecapture`（0 关，默认 / 1 随隐藏进程 / 2 全部）、`hidetaskbar`（0/1）、`hotkey`（0/1）、`closetotray`（关闭窗口时缩到托盘，默认 1）、`pause`（全局暂停，0/1）。
优先级：`capture` 强制开 → `nocapture` 强制关 → 再按 `hidecapture` 模式判定。

## 实测状态（2026-11-29，全部数字来自本机，构建 1904）

| 判据 | 结果 | 数值 |
|---|---|---|
| hook 子集：只勾隐藏进程 | ✅ | 目录枚举 102–110ms 基线 → 注入后 98–106ms（≈基线） |
| hook 子集：含文件类 hook | ✅ | 同目录 204–248ms（文件 hook 的真实代价），脱钩后回到 ~100ms |
| 每窗口开销（100×EnumWindows） | ✅ | 旧构建 36–38ms → 新构建 **3ms**（约 12×） |
| 注入后诊断日志 | ✅ | `curtain-config.log` 增长 0 字节（原 66 字节/10s/进程） |
| 界面刷新（state 构建） | ✅ | 首次 81ms（全机认领）→ 之后 **12ms**（原 40–65ms 每次都慢） |
| 点击回包 | ✅ | 命令 ~7ms 返回（原 ~76ms + 注入等待），注入在后台完成后再推事件 |
| 隐藏目标掩码 | ✅ | 只装 `0x1`（原 `0x7`） |
| PID 粒度隐藏 | ✅ | 两个 ping：隐藏其一后视图 `after=[另一个]`，取消后两者都回来 |
| 版本/掩码校验 | ✅ | header mask 1 → 传 3 自动重注；旧构建自动替换 |
| 注入回滚 | ✅ | `[notepad, winlogon]` → `成功 1 / 共 2，已回滚 1 个`，header 归零 |
| 窗口防截屏 | ✅ | capture → 17；nocapture → 0；任务栏 `0x110 → 0x190 → 0x110` |
| 脱钩 | ✅ | `--detach-all` 后全机 0 个 ct 头 |
| 界面三档 | ✅ | 1440 / 1024 / 390，390 无横向裁切 |
| 按应用规则 | ✅ | 行级开关写 `process_names`；取消后 header 归零 |
| 失效 pid 清理 | ✅ | 造一条死 pid 规则，`prunePids` 清掉 1 条 |
| 紧急复原 | ✅ | 清空 5 类规则 + 脱离 4 个进程，全机 0 个 ct 头 |
| 窗口拾取 | ✅ | 光标下取到 `pid=9724 Notepad「无标题 - Notepad」` |
| 全局暂停 | ✅ | 暂停 5 秒后隐藏的 notepad 重新可见；恢复 5 秒后又隐藏；规则一条未丢 |
| 场景保存/应用 | ✅ | 保存 → 清空规则 → 应用：`process_names` 回到 `notepad.exe`，目标重新隐藏 |
| 完全还原 | ✅ | 还原前 `toolwindow=True affinity=17`，还原后 `toolwindow=False affinity=0`，规则清空、0 个 ct 头 |
| 版本串 | ✅ | `1.9.4`（此前一直停在 `1.9.0`，与 tag 脱节）；Display 中文无乱码 |
| 对象规则可删 | ✅ | 加 `paths` → 列表出现 → 删除 → 列表为空 |
| 场景含对象与 schema | ✅ | `profiles.json` `schema=1`，应用后 `paths` 规则恢复 |
| 日志轮转 | ✅ | 单文件写到 6MB 自动切成 `.log.1` |
| 更新检查 | ✅ | 读到最新 release tag（`latest=1.9.4`），失败只记结果不弹窗 |
| Edge 采集排除 | ✅ | 只注入窗口宿主（1 个进程），affinity=17；其余 15 个 msedge 子进程零注入 |
| 隐藏不再注入目标 | ✅ | 行级隐藏后目标 `header=none`，`--probe` 仍看不到它（观察者生效） |
| 桌面窗口 >512 | ✅ | `EnumerateOwnWindows` 缓冲不足时自动扩容重试（原先直接放弃，导致采集/任务栏静默失效） |
| 注入状态来自真实扫描 | ✅ | 全新控制台进程 `--state` 能读到已存在的 header（`injected=1`，行 `current`） |
| 窗口级规则 | ✅ | 两个窗口：目标 `affinity=17`，另一个 `0`；移除规则后回到 `0` |
| 窗口类只装 0x4 | ✅ | 采集窗口的宿主进程 header `mask=0x4` |
| 回归脚本 | ✅ | `tests/run-tests.ps1` 40 项全通过 |

## 已知边界

内核回调、ETW、系统日志 7045、`NtGetNextProcess`、句柄表、`GetWindowDisplayAffinity`、
`PrintWindow` 绕过、采集卡与手机拍屏，一律看得到真实状态。
未注入的进程（含未注入的任务管理器）看不到隐藏效果；受保护/反注入进程无法注入（界面显示"无权注入/受保护"）。
Win11 记事本把新实例并成标签页，同进程多窗口不是"多实例"，测多实例隐藏请用独立进程。

## 构建与验证

- C 侧：`cmd /c tools\build-core.bat`（含 `-t:Rebuild`；本机 `TrackFileAccess=false` 下增量检查不可靠，
  改过的 .c 可能不重编）。每次构建自动递增 `ctapi/ctbuild.h` 的构建号并重新生成 `BuildInfo.g.cs`。
- 控制台：`dotnet build CurtainConsole\CurtainConsole.csproj -c Release`
- 全量：`pwsh -NoProfile -File tools\build.ps1`
- 打包：`pwsh -NoProfile -File tools\package.ps1` → `release/`（self-contained，含 SHA256SUMS.txt）
- 发版：先改 `ctapi/ctbuild.h` 的 `CT_VERSION_STRING`（跟随 tag），再 `tools\build-core.bat`（递增构建号并重生成 `BuildInfo.g.cs`）
- 回归：`pwsh -NoProfile -File tests\run-tests.ps1`（只做单进程注入与自注入基准，结束时脱钩并清规则）
- 性能：`CurtainConsole.exe --bench --mask=1|2|8|none [--dir=…]`（目录 / CPU / 窗口枚举），
  `--state` 会在日志里写两次构建耗时（首次 = 全机认领，第二次 = 界面长驻成本）
- 前端门禁：`node tools/ui-audit.mjs`（Edge headless + CDP，起本地 http 后逐条断言 28 条 R1–R28；`--json` 机器可读）
- 界面截图：`pwsh -NoProfile -File tools\ui-shots.ps1`（= `node tools/ui-audit.mjs --only-shots`，出 1440/1024/390；
  走 http 而不是 `file://`，因为 CSP 'self' 会拦掉 file 源的样式与脚本）
- 改名门禁：`pwsh -NoProfile -File tools\rename-gate.ps1`（源码 + 二进制；`.md` 文档不在范围内）
- CI：`.github/workflows/build.yml`（构建 + 产 SHA256；注入类判据需要交互桌面，留在本机）
- 发布：推 `v*` tag 时 CI 自动建 Release 并挂便携版 zip + SHA256；安装包与两个 zip 的完整发布用 `tools/publish-release-assets.ps1`
