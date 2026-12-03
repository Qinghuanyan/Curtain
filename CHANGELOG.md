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
