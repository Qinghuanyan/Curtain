# REQUIREMENTS

## REQ-001 — 两个项目合并为单一工程

- id: REQ-001
- 时间: 2026-11-29T01:20+08:00
- 描述: 以枚举级隐藏项目（curtain）为骨架，把窗口防截屏项目的两项操作（`SetWindowDisplayAffinity`、
  `WS_EX_TOOLWINDOW` 样式翻转）并入其注入载荷；删除对方的独立注入器、GUI、CLI、热键、自动更新与分发清单。
- 状态: done

## REQ-002 — 全量改名（最大程度重构）

- id: REQ-002
- 时间: 2026-11-29T01:20+08:00
- 描述: 产品名 `Curtain`；工程名 `curtain`；二进制前缀 `ct`；隐藏前缀 `$7c`→`$7c`；配置根
  `HKLM\SOFTWARE\$7c`→`HKLM\SOFTWARE\$7c\config`；服务/管道/DLL/源码文件名/命名空间/
  宏前缀/作者名/链接一并替换；源码与二进制两道门禁要求旧标识残留为 0。
- 状态: done

## REQ-003 — 只复用已有隐藏能力，不新增隐藏类型

- id: REQ-003
- 时间: 2026-11-29T01:20+08:00
- 描述: 不新增内核驱动、不 patch ETW、不做访问拒绝、不新增隐藏对象类别。允许的改动限于
  同一 hook 内补齐遗漏分支（进程类 57/148、文件类 19/37）与同一语义的覆盖面收拢。
- 状态: done

## REQ-004 — 少一次注入、少落盘

- id: REQ-004
- 时间: 2026-11-29T01:20+08:00
- 描述: 窗口防截屏不得引入第二个注入器或第二个常驻进程；不得新增命名管道；不新增监听端口。
- 状态: done

## REQ-005 — 更易懂的前端

- id: REQ-005
- 时间: 2026-11-29T01:20+08:00
- 描述: 控制台改为 WebView2 + 单文件 HTML；信息架构改为「一张进程列表就是主轴」：
  勾选进程即隐藏，其余功能降为对象 / 自检 / 设置三页；对象页可补非进程规则；自检页出红绿结论并写明 ring 3 边界。
- 状态: done

## REQ-006 — 改名门禁可执行

- id: REQ-006
- 时间: 2026-11-29T01:20+08:00
- 描述: 提供 `tools/rename-gate.ps1`：源码 grep 与二进制 strings 两路检查，任一命中即失败。
- 状态: done

## REQ-007 — 文件类 19／37 暂缓，需先验证结构布局

- id: REQ-007
- 时间: 2026-11-29T01:40+08:00
- 描述: `FileIdExtdDirectoryInformation`(19) 与 `FileIdExtdBothDirectoryInformation`(37) 的
  `FileName` 偏移依赖 `FILE_ID_EXTD_*` 结构布局；未验证前不写入过滤分支，避免按错误偏移读名
  导致误判或崩溃。补齐条件：用 `_Static_assert` 对齐官方结构定义，或在目标机上用
  `GetFileInformationByHandleEx(FileIdExtdDirectoryInfo)` 实测偏移。
- 状态: open

## REQ-008 — 载荷层语言定型

- id: REQ-008
- 时间: 2026-11-29T01:45+08:00
- 描述: 注入载荷、服务、安装器保持 C（C11 / MSVC）；反射加载、Detours、32／64 双位与
  FASM stage 均依赖既有 C 实现，换语言不消除主要风险面而增加未验证面积。控制台用 C#，
  工具用 PowerShell。
- 状态: done

## REQ-009 — 任务栏/Alt-Tab 样式必须可逆
- 时间：2026-11-29 16:20
- 描述：设置 WS_EX_TOOLWINDOW 隐藏任务栏按钮后，关闭模式或脱离注入必须还原原始样式，不得要求重启程序。
- 状态：implemented（实测 0x180 ⇄ 0x40100）

## REQ-010 — 逐行注入，禁止自动全量注入
- 时间：2026-11-29 14:30
- 描述：只有用户勾选的行才注入；勾选隐藏时连带注入观察者（explorer / 任务管理器）。
- 状态：implemented（启动不注入任何进程，实测 0 头）

## REQ-011 — 常驻开销限制
- 时间：2026-11-29 16:00
- 描述：配置轮询 ≤1 次/3s；窗口相关查询不得每次枚举都 OpenProcess；界面刷新不得遍历全机。
- 状态：implemented（轮询 3s、进程名缓存、注入数/窗口数缓存 5s、注入走后台线程）

## REQ-012 — hook 按功能装子集
- 时间：2026-11-29 18:00
- 描述：21 处 InstallHook 按能力分组，注入时随 `CT_LOAD_PARAMS` 传掩码：
  BIT0 进程隐藏（`NtQuerySystemInformation` 等）、BIT1 窗口类（`NtUserBuildHwndList`）、
  BIT2 采集排除/任务栏（不装 hook，启用窗口维护）、BIT3 文件/注册表/服务/网络/用户。
  未勾选的能力不得安装对应 hook。
- 状态：done（只勾隐藏时目录枚举 102ms 基线 → 88–95ms；含文件 hook 202–218ms）

## REQ-013 — PID 粒度隐藏
- 时间：2026-11-29 18:00
- 描述：界面隐藏开关写 `pid`（REG_DWORD），同进程名多实例时按实例区分并显示窗口标题；
  C 侧沿用已验证的 `pid` 子键。
- 状态：done（两个 ping 只隐藏其一，另一个仍可见）

## REQ-014 — 390 宽不裁切、开关热区够大
- 时间：2026-11-29 18:00
- 描述：`main { min-width:0 }`；行高 ≥44px；开关所在整格可点；窄屏切成单列卡片并给每个开关加文字标签。
- 状态：done（1440/1024/390 三档截图，390 无横向裁切）

## REQ-015 — 载荷版本校验
- 时间：2026-11-29 18:00
- 描述：ct header `+10` 写 2 字节构建号、`+12` 写掩码；注入前若与当前载荷不一致则先 detach 再注入；
  界面显示「已注入（旧版）」。构建号由载荷 `CtPayloadBuild` 导出值提供，避免控制台与载荷版本漂移。
- 状态：done（mask 1 → 3 自动重注；旧构建 1900 被 1901 自动替换）

## REQ-016 — 界面显示版本与构建时间
- 时间：2026-11-29 18:00
- 描述：版本/构建时间以 `ctapi/ctbuild.h` 为单一真源，`tools/gen-build-info.ps1` 生成 `BuildInfo.g.cs`；
  界面显示控制台构建、载荷构建与构建时间。
- 状态：done（页脚 + 设置页 + 自检页）

## REQ-017 — 注入失败原因可见
- 时间：2026-11-29 18:00
- 描述：注入结局三态：`成功` / `无权注入`（OpenProcess 报 5）/ `受保护`（线程起了但 header 未出现）；
  进程已退出算跳过，不算失败。行上与 toast、日志都要能看到原因。
- 状态：done（winlogon → 无权注入；行 tag、toast、日志三处一致）

## REQ-018 — 多 pid 注入回滚
- 时间：2026-11-29 18:00
- 描述：一次操作注入多个 pid，任一失败要 detach 本次已成功的部分，并撤销本次新写的规则，
  避免"界面显示已隐藏、实际没生效"。
- 状态：done（`[notepad, winlogon]` → `成功 1 / 共 2，已回滚 1 个`）

## REQ-019 — 按应用聚合
- 时间：2026-11-29 18:00
- 描述：同名多进程合成一行（如「微信（4 个进程）」），组开关作用全组；展开可对单实例操作。
- 状态：done

## REQ-020 — 全局热键与提示
- 时间：2026-11-29 18:00
- 描述：`Ctrl+Alt+H` 全部隐藏 / 全部恢复，注册为全局热键且可关；批量动作跳过外壳与系统宿主进程。
  界面用 toast 替代 alert/confirm（清空规则改为连点两次确认），并提供空态引导与骨架屏。
- 状态：done（热键注册失败会写日志；批量跳过 explorer/开始菜单/输入法/终端/本工具）

## REQ-021 — 日志与回归脚本
- 时间：2026-11-29 18:00
- 描述：操作日志落盘 `%TEMP%\curtain\YYYYMMDD.log`，界面可导出到桌面；
  `tests/run-tests.ps1` 把原有 verify 脚本整理成可重复回归，且只做单进程注入与自注入基准，
  结束时 `--detach-all` 并清规则。
- 状态：done（18 项全通过；结束时全机 0 个 ct 头）

## REQ-022 — 构建与 CI 边界
- 时间：2026-11-29 18:00
- 描述：每次构建自动递增构建号并重生成 BuildInfo；本机必须 `-t:Rebuild`（增量检查不可靠）。
  CI 只做构建 + SHA256，注入类判据留在本机（需要交互桌面与管理员会话）。
  体积优化（trimming/AOT）不做，原因是 WPF + WebView2 支持不完整。
- 状态：done（`.github/workflows/build.yml`）

## REQ-023 — 隐藏目标只装进程隐藏 hook
- 时间：2026-11-29 20:30
- 描述：勾"隐藏进程"时目标进程只装 `0x1`（`NtQuerySystemInformation` 等）；窗口类 hook 只给观察者
  （explorer / 任务管理器，`0x1|0x2`）；采集维护能力（`0x4`）只在有 capture / taskbar 规则时安装。
  `hidecapture` 默认改为 0（关），不再默认给每个被隐藏应用挂窗口 hook。
- 状态：done（隐藏目标 header mask 实测 0x1）

## REQ-024 — 每窗口开销不得随枚举次数放大
- 时间：2026-11-29 20:30
- 描述：`NtUserBuildHwndList` / 网络 / 设备 IO 里解析进程名必须走缓存，不得每个窗口一次 OpenProcess；
  `NtQuerySystemInformation` 的名字判定不得每个条目一次堆分配；名字规则为空时直接跳过。
- 状态：done（100×EnumWindows 36–38ms → 3ms）

## REQ-025 — 注入不得写诊断日志
- 时间：2026-11-29 20:30
- 描述：`LoadCTConfig` 里每 3 秒一次的文件追加必须删除；发布版不得产生 `%TEMP%\curtain-config.log` 增长。
- 状态：done（增长 0 字节）

## REQ-026 — 界面点击不得同步等注入
- 时间：2026-11-29 20:30
- 描述：写规则后注入排到后台，命令立即回包并推送状态事件；行上显示"处理中"且开关不弹回；
  界面刷新只查注入台账（首次全机认领），规则组一次读入，窗口缓存不被写规则打穿。
- 状态：done（点击回包 ~7ms；state 构建 12ms）

## REQ-027 — 按应用规则与失效 pid 清理
- 时间：2026-11-30 12:40
- 描述：行级开关写 `process_names`（按应用，重启后仍生效），单实例开关写 `pid`；写应用规则时删同应用冗余 pid 规则。
  控制台每 30 秒清理指向已退出进程的 pid 规则，避免"部分隐藏"长期挂着。
- 状态：done（23 项回归含两项新判据）

## REQ-028 — 托盘常驻与紧急复原
- 时间：2026-11-30 12:40
- 描述：托盘菜单提供显示窗口 / 全部隐藏 / 全部恢复 / 紧急复原 / 退出；关闭窗口默认缩到托盘（`closetotray` 可关）。
  紧急复原清空全部显式规则并卸载所有进程里的 DLL。
- 状态：done（`emergencyRestore` 实测清规则 + 脱离 4 个进程）

## REQ-029 — 窗口拾取器
- 时间：2026-11-30 12:40
- 描述：点击「拾取窗口」后控制台隐藏 2.5 秒，取光标下顶层窗口的 pid，在列表里展开并高亮对应行。
- 状态：done（实测取到 Notepad 的 pid 与标题）

## REQ-030 — CI 自动发布
- 时间：2026-11-30 12:40
- 描述：推 `v*` tag 时 CI 自动创建 Release 并上传便携版 zip + SHA256；安装包仍走本地 `publish-release-assets.ps1`。
- 状态：done（`permissions: contents: write` + `softprops/action-gh-release`）

## REQ-031 — 全局暂停
- 时间：2026-11-30 17:20
- 描述：新增 `pause` DWORD；载荷读到后返回空规则、窗口模块归零，规则保留但不生效，恢复后自动重新生效。
  界面提供按钮与标记，托盘提供菜单项。
- 状态：done（暂停 5 秒后目标重新可见，恢复 5 秒后再次隐藏；回归 27 项含该判据）

## REQ-032 — 场景快照
- 时间：2026-11-30 17:20
- 描述：把当前全部规则存成命名快照（`%APPDATA%\Curtain\profiles.json`），支持保存 / 应用 / 删除；
  应用后注入状态按新规则重新对齐。
- 状态：done（保存 → 清空 → 应用：`process_names` 复原、目标重新隐藏；删除后列表归零）

## REQ-033 — 托盘挂起 WebView2
- 时间：2026-11-30 17:20
- 描述：缩到托盘时 `TrySuspendAsync()` 挂起 WebView2，重新显示时 `Resume()`，降低常驻内存与空闲 CPU。
- 状态：done（编译与恢复路径实测；具体内存数字未自动采集）

## REQ-034 — 完全还原（含窗口状态）
- 时间：2026-11-30 18:05
- 描述：一键回到注入前状态：清空全部规则（5 类隐藏 + 8 类对象）、`hidecapture`/`hidetaskbar`/`pause` 归零、
  卸载所有进程里的载荷；载荷卸载前把自己改过的任务栏样式与采集排除还原（只清自己标记过的窗口）。
- 状态：done（还原后 `toolwindow=False affinity=0`、规则为空、全机 0 个 ct 头）

## REQ-035 — 版本串随发版更新且不得乱码
- 时间：2026-11-30 20:25
- 描述：`CT_VERSION_STRING` 必须跟随发布 tag（此前停在 1.9.0）；`BuildInfo.g.cs` 必须以带 BOM 的 UTF-8 写入
  （Windows PowerShell 5.1 无 BOM 时按 GBK 解析，会把「· 构建 ·」写成「路 鏋勫缓」）。
- 状态：done（1.9.4 / 1910，display 正确；回归新增 semver 与乱码两条判据）

## REQ-036 — 对象页可删除规则
- 时间：2026-12-01 00:15
- 描述：对象页每条规则提供删除按钮，删除后立即从 `--state` 的 `objects` 中消失。
- 状态：done（新增 T17）

## REQ-037 — 单实例与托盘状态
- 时间：2026-12-01 00:15
- 描述：控制台单实例，第二个实例激活已有窗口而不是抢热键；托盘提示实时显示暂停 / 规则数 / 已注入数。
- 状态：done（Mutex + 激活逻辑；托盘文案来自 `Bridge.SnapshotHint`）

## REQ-038 — 场景完整性与版本
- 时间：2026-12-01 00:15
- 描述：场景快照包含 8 类对象规则，`profiles.json` 带 `schema` 版本；应用场景后对象规则一并恢复。
- 状态：done（T18：`schema=1`、`paths` 恢复）

## REQ-039 — 状态真实性（未注入提示 / 热键 / 重试）
- 时间：2026-12-01 00:15
- 描述：有规则但 0 注入时给出横幅并可一键重新注入；自检热键行以真实注册结果为准；失败行可重试。
- 状态：done（横幅 + `reinjectAll` + 自检文案 + 行内重试）

## REQ-040 — 日志轮转与键盘操作
- 时间：2026-12-01 00:15
- 描述：单个日志超过 5MB 自动切分并保留 7 天；进程页支持 ↑↓ 选行、空格切换、Enter 展开、Esc 清筛选。
- 状态：done（T20 + 键盘事件）

## REQ-041 — 分发与健壮性
- 时间：2026-12-01 00:15
- 描述：`--elevate` 显式提权；卸载器自提权并清理配置/场景/日志/快捷方式/安装目录且先做完全还原；
  UWP 宿主标注；设置页检查更新；全局异常写日志。
- 状态：done（脚本与代码已改；提权/卸载交互需人工验）

## REQ-042 — 隐藏只注入观察者
- 时间：2026-12-03 16:30
- 描述：进程隐藏由查询者进程（explorer / 任务管理器）的 hook 过滤，目标进程不再注入；
  避免 Chromium/Electron 多进程应用被 Detours 打扰（标签页重载）。
- 状态：done（目标 header=none，`--probe` 仍隐藏；38 项回归通过）

## REQ-043 — 窗口相关只注入窗口宿主 + 大桌面扩容
- 时间：2026-12-03 16:30
- 描述：采集排除与任务栏只注入拥有可见窗口的进程；`EnumerateOwnWindows` 在
  `STATUS_BUFFER_TOO_SMALL` 时按需扩容重试，不得静默放弃。
- 状态：done（桌面 530 窗口下 affinity=17；Edge 16 进程只注入 1 个）

## REQ-044 — 注入状态的真实性与语义
- 时间：2026-12-03 22:45
- 描述：控制台启动时必须真实扫描已存在的 header（不得用默认值）；纯隐藏行不显示「未注入」，
  改为显示观察者是否就绪；窗口类规则才显示目标的注入状态与重试。
- 状态：done（全新进程 `--state` 读到 `injected=1`；界面标记已分流）

## REQ-045 — 窗口级规则
- 时间：2026-12-03 23:05
- 描述：新增 `window_rules`（`mode|class|title`），只对命中的窗口应用采集排除/任务栏；
  界面拾取后可直接对单窗口生效，命令行有 `--hide-window` / `--show-window`。
- 状态：done（目标 affinity=17、同进程其它窗口=0）

## REQ-046 — 窗口类需求只装维护位
- 时间：2026-12-03 23:05
- 描述：采集/任务栏只需 `0x4`（维护线程），`NtUserBuildHwndList` hook 只给观察者。
- 状态：done（窗口宿主 header `mask=0x4`）

## REQ-047 — 自检与更新
- 时间：2026-12-03 23:05
- 描述：内置防截屏验证窗；启动时可选检查更新；下载更新并用 Release 的 SHA256 校验。
- 状态：done（验证窗与下载校验已实现；启动检查默认关）

## REQ-048 — 安装器与 winget
- 时间：2026-12-03 23:05
- 描述：提供 Inno Setup 安装器脚本（注册卸载项、静默安装、卸载前完全还原）、winget 清单生成脚本；
  `Setup.cmd` 自提权并注册「应用和功能」条目。
- 状态：done（脚本已落地；本机未装 Inno Setup，未产出 exe）

## REQ-049 — 行内开关去文字与界面体检（可读性 / 热区 / 窄屏）
- 时间：2026-12-04 00:10
- 描述：进程行三个开关去掉常驻状态字（可见 / 在任务栏 / 可采集 / 已排除），只留开关本体，
  瞬时态（处理中… / 部分 n/m）保留；`--faint` 由 `#6b7480` 提到 `#8b93a1` 并补齐 placeholder 颜色；
  点击目标桌面 40px、≤560 宽 44px；390 宽三开关并排一行；新增跳到主内容 skip link 与搜索清除按钮；
  列宽 132/124/124 → 104/100/100（≤1000 断点 96/92/92）。
- 状态：done（1440/1180/1024/820/768/390 实测：对比度失败 0、横向溢出 0）

## REQ-050 — 构建脚本可移植与文件属性版本同步
- 时间：2026-12-04 01:50
- 描述：`tools/build.ps1` 改为 PS 5.1 / 7 通用（去掉 here-string 依赖，直接捕获 cmd 输出与退出码，
  日志缺失不再抛解析错）；默认只构建载荷 + Stager + 控制台，上游 Service / Install / Uninstall 链改为
  `-IncludeLegacy` 可选（`Service.c:47` 与 ctapi `WriteCTHeader` 签名已漂移，编译报 C2198）；
  vcvars 导出的 `Platform=x64` 在 dotnet 前清空，控制台产物回到 `bin\Release`；
  `tools/gen-build-info.ps1` 另生成 `CurtainConsole/Version.g.props`，exe/dll 文件属性与界面版本一致；
  `tools/package.ps1` 加 UTF-8 BOM 以在 PS 5.1 下正确解码，并去掉对可能过期的 console bin 的预检查。
- 状态：done（PS 5.1 下 BUILD_OK，构建号 1917→1919；`FileVersion 1.9.8.1919`、`ProductVersion 1.9.8+1919.<sha>`）

## REQ-051 — 上游遗留链（Service / Install / Uninstall）修复
- 时间：2026-12-04 02:05
- 描述：`Service\Service.c` 的 `WriteCTHeader` 调用补齐 `buildNumber` / `featureMask`（服务不是功能载荷，掩码传 0，
  只写构建号用于旧副本识别），并显式 `#include "ctbuild.h"`；`Install` / `Uninstall` / `Uninstall64` 补
  `ReflectiveDllMain` 共享项——它们共享的 `ctapi\ctprocess.c` 依赖 `ReflectiveDllMain.h`（Service 早已导入，安装器漏了）。
  因此 `build.ps1 -IncludeLegacy` 全链可编译。取代 REQ-050 中「上游链与 ctapi 签名漂移、默认不构建」的表述：
  链已修复，但仍保持默认不构建（当前形态不需要）。
- 状态：done（构建号 1923，BUILD_OK：Service64 / Service32 / Install / Uninstall64 / Uninstall 全部产出）

## REQ-052 — 采集预览窗口 + 界面文案精简
- 时间：2026-12-04 11:35
- 描述：新增「采集预览」窗口：用 GDI BitBlt 抓当前虚拟屏幕并每 500ms 刷新，等价于录屏软件看到的画面；
  被 `WDA_EXCLUDEFROMCAPTURE` 排除的窗口在其中显示为桌面底色，不必再另开录屏工具验证。
  实测依据：同一窗口 WDA=0 时采样 (255,0,0)，WDA=17 时同一坐标变为 (230,230,232)。
  同时精简界面文案：进程页副标题 80→34 字、三开关说明 3 行→2 行、设置页热键/托盘/还原/场景说明各压到一行。
- 状态：done（构建号 1925；自检页与设置页均有「采集预览」入口）

## REQ-053 — 前端重构：以可测标准逐批改造控制台 UI
- 时间：2026-12-05 02:00
- 描述：控制台前端（`CurtainConsole/wwwroot/index.html`，1370 行 / 61KB 单文件）按行业公认的可测标准重构，
  不按主观审美。标准来源：WCAG 2.2 AA、WAI-ARIA APG、Windows 11 Fluent 基线、Nielsen 启发式、
  OWASP/CSP、CSS 架构可测判据。共 28 条（R1–R28），分四批：A 正确性 / B 无障碍硬判据 / C 系统化一致性 / D 工程结构与门禁。
  约束（操作者定）：允许改 csproj；不引入构建工具（原生 ES module + 手写 CSS）；只做暗色主题（token 结构留亮色扩展位）；
  范围不含 WPF 自绘窗（`CapturePreviewWindow`）。桥协议与后端一行不改。
- 新增门禁：`tools/ui-audit.mjs`（本机 Edge headless + CDP，起 127.0.0.1 临时静态服务，逐条断言 R1–R28，
  支持 `--json` 与 `--shots=<dir>` 出 1440/1024/390 截图）。基线实测 **1 PASS / 28 FAIL**，批 A 后 **9 PASS / 20 FAIL**。
- 验收：每批必须让对应 R 由 FAIL 转 PASS，且 `tools/ui-shots.ps1` 三档截图无回归；后端 `tests/run-tests.ps1` 不受影响。
- 结果：**28 条全 PASS**（`node tools/ui-audit.mjs` → PASS 30 / FAIL 0 / SKIP 0，含 R14b 与 R17b 两个子项）。基线 1 PASS / 28 FAIL。
- 批 A（正确性）：R1 轮询不再打飞焦点（`data-fk` 标识 + 还原）、R2 忙碌态置灰 + `aria-busy`、R3 互斥锁 `finally`、
  R4 待确认态按控件独立、R5 空态按钮幂等、R6 一 tab 一 panel + roving tabindex + ←→/Home/End。
- 批 B（无障碍）：R7 开关三态对比度 1.37:1 → ≥3:1（新增 `--sw-*` token）、R8 列头不再对 AT 隐藏且每个开关自带列名、
  R9 实例子行并入 `.rowgroup`、R10 桥调用加超时 + 拒绝路径、R11 快捷键披露（`aria-keyshortcuts` + 可见提示）、
  R12 行为说明从 `title` 移到可见 `.note`、R13 chip/导航项加字重与边框宽线索、R14 控件高度统一 40/44（`--ctl`）、
  R15 去掉 `overflow-x:hidden` 并修真实回流、R16 搜索框焦点环 2px、R18 JS 平滑滚动看 `prefers-reduced-motion`。
- 批 C（系统化）：R19 20 个裸色值收进 token（`--sel-bg`/`--btn-*`/`--tag-*` 等）、R20 30 处内联 style → 工具类、
  R21 网格列宽改 `--c-*` token（媒体查询只改值）、R22 去掉重复 `.row` 声明、R23 字号阶梯收敛到 5 档整数（11/12/13/14/17）、
  R24 输入 120ms 防抖 + 渲染签名跳过无变化重建。
- 批 D（工程结构）：R25 拆成 `index.html` + `app.css` + `app.js`（`csproj` 改 `wwwroot\**\*`）、
  R26 全部 HTML 注入收口到 `setHtml()`，`esc()` 补齐单引号、R27 加 CSP `default-src 'none'; style-src 'self'; script-src 'self'`、
  R28 门禁脚本 `tools/ui-audit.mjs` 进仓库。
- 构建已验证：SDK 在 `%LOCALAPPDATA%\Microsoft\dotnet`（8.0.428 / 10.0.404），`dotnet build` **0 错误**；
  并修掉一个静默故障：`PreserveNewest` 因写入保留了 mtime（源与输出同为旧时间戳）而跳过拷贝 `index.html`，
  会打出一个引用新 css/js 却仍是旧单文件的界面 → 改 `CopyToOutputDirectory=Always`，改后源/输出三份哈希一致。
- 后端回归 `tests/run-tests.ps1`：首次 38/40（T8 两条 affinity=no-window），复跑 **40/40 全通过**；
  T8 属 Win11 记事本窗口枚举抖动（T16/T21 同类亲和性判据两次都过），与前端改动无关。
- 门禁自检：故意注入 4 处违规（删 aria-controls、内联 style、删 CSP、关焦点还原）→ R6/R25/R27 立即 FAIL；
  再把渲染签名跳过也拆掉后 R1 也 FAIL（诊断含期望 token）。还原后哈希回到原值、30/30。
- 状态：done
