# Changelog

## v2026.11.29-1 — 合并重构

- 以枚举级隐藏项目为骨架，并入窗口防截屏能力（`WDA_EXCLUDEFROMCAPTURE` 与可选 `WS_EX_TOOLWINDOW`）。
- 全量改名：产品 `Curtain`、前缀 `$7c`、配置根 `HKLM\SOFTWARE\$7c\config`、服务 `ctsvc`、管道 `\\.\pipe\ct`。
- 删除上游的独立注入器、GUI/CLI、热键、自动更新、winget/Microsoft Store/Inno 分发清单与签名证书副本。
- 新增配置项 `hideFromCapture`、`hideFromTaskbar`。
- 补齐同一 hook 的遗漏枚举分支：`SystemExtendedProcessInformation`(57)、`SystemFullProcessInformation`(148)。
- 文件类 `FileIdExtdDirectoryInformation`(19)、`FileIdExtdBothDirectoryInformation`(37) 暂缓：
  需先验证 `FILE_ID_EXTD_*` 结构布局，避免按错误偏移读 `FileName`（见 REQUIREMENTS REQ-007）。
- 新增 `tools/rename-gate.ps1` 改名门禁，源码与二进制双路检查，当前 GATE: PASS。

## v2026.11.29-1
- 逐行「窗口防截屏」开关打通（capture / nocapture 覆盖，reversible）。
- 修复注入初始化在 header 已存在时误判中止的问题。
- 新增 --inject-all / --detach-all / --inject-pid= / --selftest 四种无界面模式。
- 产出便携版与安装包两个 zip 及 SHA256 校验和。

## v2026.11.29-2
- 修复重复注入导致整机卡死：恢复 ct header 作为注入锁，注入器对已注入进程跳过。
- 勾选隐藏时连带注入观察者（explorer / 任务管理器），隐藏效果在任务管理器与 Alt-Tab 均生效。
- 移除 .cmd 启动器，改为 exe 自提权；打包改为 self-contained。

## v2026.11.29-3 — HANDOFF 四批 13 项

- 载荷按功能装 hook 子集：`CT_LOAD_PARAMS{ Magic, DllBase, FeatureMask }` 随 DLL 写入目标内存，
  反射加载器把参数块作为 `reserved` 传给 DllMain；BIT0 进程 / BIT1 窗口 / BIT2 采集 / BIT3 对象类。
  只勾隐藏时目录枚举耗时回到基线（102ms → 88–95ms），含文件 hook 时 202–218ms。
- 隐藏改为 PID 粒度：界面写 `pid`（REG_DWORD），同名多进程合并成一行、可展开按实例操作并显示窗口标题。
- ct header 扩为 14 字节：`+10` 构建号、`+12` 掩码；载荷导出 `CtPayloadBuild` 作为"当前构建号"，
  版本或掩码不符先 detach 再注入，界面显示「已注入（旧版）」。
- 注入结局三态（成功 / 无权注入 / 受保护）与多 pid 回滚（失败则 detach 已成功部分并撤销新写规则）。
- 控制台：按应用聚合、全局热键 Ctrl+Alt+H（可关，跳过外壳与系统宿主）、toast 替代 alert/confirm、
  空态引导与骨架屏、390 宽单列卡片（行高 ≥44px、整格热键区）、设置页（热键 / 日志导出 / 版本）。
- 日志落盘 `%TEMP%\curtain\YYYYMMDD.log`。
- 新增 `tests/run-tests.ps1`（18 项回归，单进程注入 + 自注入基准，结束时脱钩清规则）、
  `tools/ui-shots.ps1`（三档截图）、`tools/gen-build-info.ps1`、`tools/bump-build.ps1`、
  `.github/workflows/build.yml`（构建 + SHA256）。
- `tools/build-core.bat` 改为 `-t:Rebuild` 并在构建前自动递增构建号（本机增量检查不可靠）。
- 修复：`MaintainWindowAffinity` 在无规则时提前返回导致任务栏样式不还原；`OpenProcess` 报 5 时误判为"进程已退出"。
- 改名门禁范围收口为产品代码 + 二进制，`.md` 文档不再参与判定。

## v2026.11.29-4 — 性能优化

- 隐藏目标只装 `0x1`（进程隐藏）；观察者 `0x1|0x2`；`0x4` 仅在 capture/taskbar 规则时安装；
  `hidecapture` 默认改为 0。界面行注入后的稳态开销因此大幅下降。
- 新增进程名缓存（256 项、SRWLOCK）供 `NtUserBuildHwndList`、网络、设备 IO、窗口亲和性复用：
  100×EnumWindows 从 36–38ms 降到 3ms。
- `NtQuerySystemInformation` 进程名判定改为空列表快路径 + 栈缓冲（去掉每进程一次堆分配）。
- 删除 `ctconfig.c` 的诊断写盘（每注入进程每 3 秒一次，历史累计 797,305 行 / 29.5MB）。
- `MaintainWindowAffinity` 在"从未应用过窗口状态且无窗口规则"时跳过；`NtResumeThread` 在无内嵌载荷时短路。
- 控制台：注入改后台流水线（命令立即回包 + `StateChanged` 事件 + 行上"处理中" + 乐观状态）；
  注入态只查台账（首次全机认领）；规则组一次读入；窗口缓存不再被写规则打穿；注入等待 5s→1.5s。
- 界面刷新 40–65ms → 12ms；`--state` 现在报告两次构建耗时；`--bench` 增加窗口枚举指标。
- 回归脚本扩到 19 项（新增"注入进程不再写诊断日志"）。

## v2026.11.30-1 — 日常可用性

- 行级「隐藏进程」改为按应用写 `process_names`（重启后仍生效）；单实例操作仍写 `pid`；自动清理失效 pid 规则。
- 托盘常驻（显示 / 全部隐藏 / 全部恢复 / 紧急复原 / 退出）+ 关闭窗口缩到托盘（`closetotray`）。
- 设置页新增「紧急复原」：清空全部显式规则并卸载所有进程里的 DLL。
- 新增「拾取窗口」：控制台临时隐藏，取光标下窗口并定位到对应行。
- 界面：行上显示「应用规则」标记；390 宽工具栏容纳新按钮。
- CI：推 `v*` tag 自动建 Release 并挂便携版 + SHA256（安装包仍走本地发布脚本）。
- 回归脚本扩到 23 项。

## v2026.11.30-2 — 暂停、场景、托盘省内存

- 新增全局暂停（`pause`）：规则保留、几秒内退回，恢复后自动生效；进程页与托盘各有入口。
- 新增场景快照：保存 / 应用 / 删除整组规则，存于 `%APPDATA%\Curtain\profiles.json`。
- 缩到托盘时挂起 WebView2，重新打开时恢复。
- 修复：场景第二次保存抛 "node already has a parent"；`[hidden]` 被 `.tag` 样式压过导致「已暂停」常显。
- 回归脚本扩到 27 项。

## v2026.11.30-3 — 完全还原

- 载荷卸载前新增 `RestoreWindowState()`：把任务栏样式与采集排除还原，卸载后不再留下"窗口不在任务栏/一直被排除"的残留。
- 「紧急复原」升级为「完全还原」：清空全部规则（含对象类）、模式与暂停归零、卸载全部载荷；新增 `--full-restore`。
- 回归扩到 29 项。

## v2026.11.30-4 — 版本串与乱码修复

- 版本串从 1.9.0 更新到 1.9.4（此前只有构建号在涨，界面与 tag 脱节）。
- 修复 `BuildInfo.g.cs` 无 BOM 导致的中文乱码（工具提示「· 构建 ·」显示成「路 鏋勫缓」）：
  生成器与 bump 脚本改为带 BOM 保存，bump 改用 `pwsh` 调用生成器。
- 回归新增「版本串是 semver」「版本行中文未乱码」两条判据，共 31 项。

## v2026.12.01-1 — 可用性 14 项

- 对象页规则可删除；场景快照纳入对象规则并带 `schema` 版本。
- 控制台单实例；托盘提示显示暂停 / 规则数 / 已注入数。
- 「规则存在但未生效」横幅 + 一键重新注入；自检热键显示真实注册结果；失败行可重试。
- 日志 5MB 切分、保留 7 天；进程页键盘操作（↑↓/空格/Enter/Esc）。
- `--elevate` 显式提权；卸载器自提权、先结束进程、先完全还原，再清理配置/场景/日志/安装目录。
- UWP 宿主在列表内标注；设置页检查更新；全局异常写入日志。
- 修复：对象类 hook 位曾被算进任意目标进程掩码，导致取消隐藏后 header 残留（T12 间歇失败根因）。
- 回归扩到 38 项。

## v2026.12.03-1 — 注入面收窄与大桌面修复

- 修复：桌面窗口数超过 512 时 `NtUserBuildHwndList` 返回 `STATUS_BUFFER_TOO_SMALL`，
  旧代码直接放弃 → 采集排除 / 任务栏在多窗口桌面上静默失效。现在自动扩容重试。
- 隐藏进程改为只注入观察者（explorer / 任务管理器），目标进程零注入；
  修复 Chromium 应用"一注入就重载/像重启"的问题。
- 采集排除 / 任务栏只注入拥有窗口的进程，不再打 renderer/GPU 子进程；规则变更后强制重注一次。
- 界面：行上区分"已隐藏·未生效"与"已排除·未注入"；横幅按观察者是否就绪判断。
- 回归 38 项全通过。

## v2026.12.03-2 — 注入状态语义

- 纯隐藏行不再显示「未注入」：改为「观察者已注入 / 观察者未就绪」（隐藏由 explorer / 任务管理器过滤）。
- 窗口类规则（防截屏 / 任务栏）仍显示目标的注入状态，重试按钮只在此时出现。
- 澄清：控制台启动时的注入状态来自真实扫描（另起进程 `--state` 实测 `injected=1`），不是默认值。

## v2026.12.03-3 — 窗口级规则与分发

- 新增窗口级规则（`window_rules` = `mode|class|title`）：只对指定窗口排除采集 / 移除任务栏。
- 采集/任务栏改只装 `0x4` 维护位，不再给目标装窗口列表 hook（少一组 Detours）。
- 命令行新增 `--list-windows`、`--hide-window=<hwnd>`、`--show-window=<hwnd>`、`--affinity=<pid>`。
- 设置页新增防截屏验证窗、「启动时检查更新」与「下载更新 + SHA256 校验」。
- 新增 Inno Setup 安装器脚本与 winget 清单生成；`Setup.cmd` 自提权并注册卸载项。
- 修复 RuleSnapshot 属性遮蔽导致窗口规则不生效。
- 回归扩到 40 项。

## v2026.12.05-1 — 前端重构（REQ-053）

- 新增 `tools/ui-audit.mjs`：Edge headless + CDP 的客观门禁，28 条断言（WCAG 2.2 AA / ARIA APG / Fluent / CSP / CSS 架构），
  支持 `--json` 与 `--only-shots`；基线 1 PASS / 28 FAIL。
- 控制台前端拆成 `wwwroot/index.html` + `app.css` + `app.js`，加 CSP（`default-src 'none'`，只允许同源样式与脚本），
  `csproj` 复制规则改为 `wwwroot\**\*`。
- 修：5 秒轮询重渲打飞键盘焦点、忙碌态静默丢弃点击、互斥锁无 finally、两个破坏性按钮共用计时器且 4 秒自动过期、
  空态按钮被永久改写、tabs 缺 tabpanel/aria-controls/roving tabindex、开关三态对比度 1.37:1、列头对读屏隐藏、
  桥调用无超时无拒绝路径、键盘快捷键未披露、状态只靠颜色、控件高度四套、`overflow-x:hidden` 掩盖回流、
  搜索框无可见焦点环、JS 平滑滚动无视 reduced-motion；20 个裸色值收进 token、30 处内联样式改工具类、字号收敛 5 档。
- `tools/ui-shots.ps1` 改为 `ui-audit.mjs --frames`（file:// 在 CSP 'self' 下会被拦），仍产出 `shots\shot-<宽>.png`
  且图宽 = 内容宽 + 40（T10 契约）；截图前先删旧图，避免工具坏掉时用旧文件冒充通过。
- `csproj` 的 wwwroot 拷贝改 `CopyToOutputDirectory=Always`：`PreserveNewest` 在 mtime 被保留的写入下会漏拷。
- 回归 `tests/run-tests.ps1`：**40/40 通过**。

## v2026.12.05-2 — 进程隐藏：观察者看门狗与提权

- 修：隐藏某应用后，**之后才打开的任务管理器**仍能看到进程。原因是观察者（explorer / Taskmgr）只在
  规则变更那一刻注入一次；任务管理器没开着就永远没人注入它。新增 2.5 秒观察者看门狗，后开的 Taskmgr、
  重启的 explorer 会自动补注入；日志按"观察者+PID+结局"去重，不会刷屏。
- 「脱离注入」后看门狗暂停，避免刚卸掉的钩子 2.5 秒后被注回去（直到下一次规则变更）。
- 非管理员权限时：进程页顶部横幅 + 「以管理员身份重启」按钮；提权失败写日志（原来是静默 catch）。
  原因：任务管理器是 High IL 进程，非提权控制台 `OpenProcess` 返回 5。
- 新增诊断 `CurtainConsole.exe --observers`：一行报出 elevated / hideRules / watchPaused /
  explorer 与 Taskmgr 是否带头 —— 排查"隐藏了但任务管理器还看得见"直接用这条。
- 修构建陷阱：本机 MSBuild 增量判断会被"保留 mtime 的写入"骗过，改 C# 后必须 `-t:Rebuild`。

## v2026.12.05-3 — 注入浏览器导致进程崩溃（BEX64）

- 现象：给 Edge 勾「防截屏 / 任务栏」后，浏览器标签页崩成 `此页存在问题 / STATUS_ACCESS_VIOLATION`；
  事件日志 `msedge.exe 0xc0000005`，WER 事件名 `BEX64`（DEP/ACG 拦下动态代码），出错模块 `unknown`。
- 根因：采集/任务栏规则是按**进程名**写的，`DesiredMaskFor` 据此给所有同名进程都算了窗口维护位（`0x4`）。
  于是 Chromium 的 renderer / GPU / utility 全被注入；这些进程没有顶层窗口、又带 ACG/DEP 加固，
  反射加载器在远程线程里执行失败，失败方式不是返回 FALSE，而是直接把宿主进程带走。
  日志里"受保护"的那几个 PID（19820 / 34284 / 37108 / 42576 / 43308 …）正是随后崩溃的进程。
- 修复：①窗口维护位改为「规则需要 **且** 该 PID 拥有 ≥1 个可见顶层窗口」才给，只注入窗口宿主；
  ②注入结果为「受保护」的 PID 记入黑名单，本会话不再重试（重试会再崩一次），「脱离注入」时清空。
## v2026.12.05-4 — 注入链路三步加固（构建 1930）

- **注入前缓解措施预检**：`GetProcessMitigationPolicy` 查 ACG(`ProcessDynamicCodePolicy`) / CIG(`ProcessSignaturePolicy`)，
  命中就直接返回「受保护（ACG/CIG 已跳过）」，**一次都不试**。实测：往 msedge renderer 注 → `detail=CIG=1（已跳过）`，
  Edge 14→14 未崩。
- **载荷只保留 WDA**（对齐 injector2 的分界线）：`WindowAffinity.c` 里的 `WS_EX_TOOLWINDOW` 应用/还原整段关掉
  （`wantTaskbarHide = FALSE`），任务栏改由控制台 `TaskbarStyles.cs` 跨进程 `SetWindowLongPtrW` 完成。
  因此**任务栏规则不再需要注入目标**：`DesiredMaskPure` 只为"采集排除"返回 `0x4`。
  实测：notepad exstyle `0x110 → 0x190 → 0x110`，跨进程可应用可还原。
- **原始样式落盘**：`%APPDATA%\Curtain\window-style.json` 记录 `hwnd → {pid, class, style}`；
  还原前校验窗口还活着且类名一致，句柄被复用就丢弃记录，绝不盲改别人的窗口。
- **规则逻辑纯函数化 + 自检**：`DesiredMaskPure(name, rules, hide, hasVisibleWindow)` 无 I/O；
  新增 `CurtainConsole.exe --selftest-rules`（9 条断言，秒级、无需注入/管理员，可进 CI），
  其中一条专门钉死"全局采集 + 无窗口 → mask=0"这个崩溃回归点。
- **新增诊断** `--maintain-taskbar`：手动跑一次任务栏维护并返回 `applied/reverted/tracked`。

- 验证：修复前 10 个 msedge 进程被注入、6 个崩溃；修复后同一台机器同样操作只有 1 个（窗口宿主 39604）

## v2026.12.05-6 — 安装器与配置位置（升权限模式）

- 出真正的安装器：`tools/build-installer.ps1` 复用本机 Inno Setup 7.1.0（已复制到
  `%LOCALAPPDATA%\Programs\InnoSetup-7.1.0` 并加入用户 PATH），产出 `release\Curtain-Setup-<版本>.exe`。
- 配置与状态从 `%APPDATA%` 迁到 **`%ProgramData%`**：安装器是 `PrivilegesRequired=admin`，
  per-user 目录在管理员安装模式下会落到管理员账户，普通用户反而读不到自己的配置。改后全机共用一份
  （`profiles.json` 场景快照、`window-style.json` 窗口样式备份），与"单机单用户工具"的模型一致。
  同步改了卸载脚本、回归脚本与文档。

## v2026.12.05-5 — 控制台界面重构（纸色主题 + 前置链）

- 主题换成**纸色日间**（底 `#f4f3ee` / 画布 `#fbfaf6` / 墨 `#191b17` / 苔绿 `#2b4a3e`），全部走 token 层，
  33 组 token 替换、组件一处未改；门禁 R7 对比度一次通过。
- 进程页加**前置链**：控制台是否提权 → 观察者已处理几个 → 还有几个应用待生效，缺口时直接给「处理观察者」；
  把"隐藏依赖观察者"这个最反直觉的前提放到列表之上。
- **异常优先排序**：做不到 → 待生效 → 部分生效 → 已生效 → 无规则（人来这里是处理异常的）。
- **五段状态计数**：全部 / 有规则 / 生效中 / 待生效 / 做不到，替掉原来的「已注入 N」。
- **行内状态词统一**成四类：无规则 / 已生效 / 待生效 / 做不到（另加处理中、待更新），与顶部计数同一套词。
- 展开区加**生效判定三行**：规则（是否配置、按名还是按 PID）/ 执行（注入到哪一步 / 隐藏由观察者过滤）/ 边界（受保护原因）。
- **自检页表格化**：判据 / 预期 / 实测 / 结论四列 + 表头；**空态**从居中大块改成左对齐一行。
- **对象页**：「直接添加」并入列表卡，不再两张卡分离。
- **设置页**：6 张卡重排成 5 组单一层级——行为（热键/托盘/自动检查）· 维护（日志与两个验证入口）· 场景 · 更新与版本 · 危险操作，每组一行一项。
- 页头只留一个主操作（清空规则），刷新/拾取/暂停/卸载 DLL 收进「更多」下拉；底部说明折叠。
- 期间门禁抓到我自己的三处回归：统计块引用后声明的 `summary`（TDZ）、新增两处 `innerHTML`（R26）、
  `12.5px` 字号与重复 `.empty b`（R23/R22）——全部按门禁修回，保持 30/30。
  被注入，Edge 13 个进程一个没崩，事件日志无新增 Application Error。
