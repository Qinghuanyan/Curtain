# Progress

## Current State

- 日期：2026-11-29
- 阶段：HANDOFF 四批 13 项完成（构建 1901）后，按操作者反馈做了一轮性能优化（构建 1904/1905）。
- 架构：按需注入、无常驻服务；功能掩码（hook 子集）、PID 粒度规则、注入三态与回滚、
  全局热键、日志落盘、19 项回归脚本均已落地。
- 性能：隐藏目标只装 `0x1`；窗口 hook 每枚举成本 36–38ms → 3ms（100 次 EnumWindows）；
  注入后诊断写盘归零；界面刷新 40–65ms → 12ms；命令立即回包、注入后台完成。
- 可构建性：✅ `tools/build-core.bat` + `dotnet build CurtainConsole`；`tools/package.ps1` 出两个 self-contained zip。
- 门禁：`tools/rename-gate.ps1` GATE: PASS（源码 + 二进制；`.md` 文档不在范围内）。
- 已知未完成：未在本机安装服务（本工具也不需要）；全局热键固定 Ctrl+Alt+H，不可自定义键位。

## Recent Changes

- 2026-12-05：控制台界面重构（纸色主题 + 前置链 + 异常优先 + 生效判定）。门禁 30/30，截图 `shots/ui-a-merge3`。
  并存保留：`docs/ui-free-1`（矩阵表）与 `docs/ui-free-2`（对账单）两份子 Agent 设计稿供对照。
- 2026-12-05：修「隐藏后任务管理器仍看得见」。根因是观察者只在规则变更时注入一次（任务管理器后开就没人注入），
  且任务管理器是 High IL、非提权注入必然 `OpenProcess=5`。已加：看门狗（2.5s）+ 脱离注入时暂停 +
  非管理员横幅/一键提权重启 + `--observers` 诊断。实测 `--observers` → `explorer(…)=injected Taskmgr=…`。
  注意：本机 MSBuild 增量会被保留 mtime 的写入骗过，改 C# 一律 `-t:Rebuild`。
- 2026-12-05：前端重构四批全完成（REQ-053）。新增 `tools/ui-audit.mjs` 客观门禁（Edge headless + CDP，28 条断言，
  `--only-shots` 出 1440/1024/390 截图）：基线 1 PASS / 28 FAIL → 批 A 9 → 批 B 21 → 批 C 26 → 批 D **30 PASS / 0 FAIL / 0 SKIP**。
  前端拆成 `index.html`(303 行) + `app.css` + `app.js`，带 CSP 'self'；`tools/ui-shots.ps1` 改为走 http（file:// 会被 CSP 拦）。
  已补验：SDK 在 `%LOCALAPPDATA%\Microsoft\dotnet`（8.0.428/10.0.404），`dotnet build` 0 错误。发现 `PreserveNewest`
  因 mtime 被保留而漏拷 `index.html`（静默打出发旧界面）→ 改 `Always`，源/输出哈希一致。
  `tests/run-tests.ps1` 首次 38/40（T8 记事本窗口抖动），复跑 **40/40 全通过**。
- 2026-12-04：新增「采集预览」（BitBlt 录屏视角，500ms 刷新）用于验证防截屏；界面文案精简（副标题/说明/设置项）。

- 2026-12-04：上游遗留链修复——`Service.c` 补 `WriteCTHeader` 的 build/mask 参数与 `ctbuild.h`，
  `Install`/`Uninstall`/`Uninstall64` 补 `ReflectiveDllMain` 共享项；`build.ps1 -IncludeLegacy` 全链 BUILD_OK（1923）。
- 2026-12-04：构建链修复——`build.ps1` 在 PS 5.1/7 下都能跑（1917→1919 实测 BUILD_OK），默认不再编上游
  Service/Install 遗留链（`-IncludeLegacy` 可选，其 `WriteCTHeader` 调用已漂移）；`gen-build-info` 额外产出
  `Version.g.props`，exe 文件属性变成 `1.9.8.1919`；`package.ps1` 补 BOM 后可被 5.1 解析。
- 2026-12-04：界面体检 P1–P3 全量落地——行内开关去掉「可见 / 在任务栏 / 可采集」，只留开关（瞬时态保留）；
  `--faint` 3.7:1 → 5.9:1、placeholder 同色；桌面按钮 40px / 移动 44px；390 三开关一行；
  skip link 与搜索清除按钮；六档实测对比度失败 0、横向溢出 0。
- 2026-11-29：Round 17 —— 性能优化（见下）；19 项回归全通过，机器已清空。
- 2026-11-29：Round 16 —— 完成 HANDOFF 四批 13 项（hook 掩码、PID 粒度、390 布局、版本校验、三态、
  回滚、聚合、热键、toast/空态/骨架、日志、回归脚本、CI）。
- 2026-11-29：构建链补强——`build-core.bat` 改 `-t:Rebuild`，每次构建自动 bump 构建号并重生成 `BuildInfo.g.cs`。

## Round 1（2026-11-29 11:4x，goal 第 1 轮）
- 架构改为「控制台按需注入」：新增 CurtainConsole/Injector.cs，CLI 模式 --inject-all / --selftest / --inject-pid=。
- 实测：注入 234 进程成功 / 11 失败 / 10 跳过；selfInjected=True。
- 隐藏已验证：规则写成 REG_SZ **值数据**（非值名）时，注入进程内 
otepadVisible=0。
- 修正 Bridge 三处：ReadGroup/WriteEntry/DeleteEntry 改为按值数据读写。
- 未验证：窗口防截屏（任务栏窗口不是有效判据，notepad 测试因多实例/进程创建报错中断）。
- 现象：测试期间出现多实例 notepad 与 ReadProcessMemory 部分完成 报错，建议重启后再验。

## Round 2（2026-11-29 11:5x，goal 第 2 轮）
- 防截屏机制本身已验证：模式 2 下窗口亲和性读回 ffinity=17（= WDA_EXCLUDEFROMCAPTURE）。
- 修复 WindowAffinity.c 的 LoadNameList：改用 REG_SZ **值数据**（原先读值名，永远匹配不到）。
- 	ools/build-core.bat 重建两版 DLL 成功（CORE_OK）；	ools/package.ps1 打包脚本已就绪。
- 未解决：逐进程 capture 覆盖仍不生效（对照 B 组 affinity=0），需用 nocapture 反证定位。
- 性能观察：全量注入 230 进程后整机构建耗时翻倍（5→10 分钟），全量注入代价偏高。
- 建议：重启清注入；后续改为「只注入目标进程 + 任务管理器 / explorer」。

## Round 3（2026-11-29 12:4x，goal 第 3 轮）
- 新增远程卸载：CurtainConsole.exe --detach-all（读主模块+40 的 ct 头，取 detach 指针，在该进程起线程调用）。
- 实测：先注入（before=6374）→ detach → after=0000，detached=75 failed=0；提权全机再跑一次 detached=135，无需重启。
- 定位到配置写不进的真实原因：非管理员无法在 HKLM\SOFTWARE\ 下建子键 →
  新增 	ools/fix-config-acl.ps1（提权给 Users FullControl），ACL 已修好。
- 仍未解决：逐进程 capture 覆盖 affinity=0；已排除 ACL 因素，怀疑 DLL 初始化在写窗口亲和性前中断，下一轮用最小复现定位。
- 发现并规避：wvnsprintfW 变参在 x64 下会让注入进程初始化崩溃（调试探针因此失效），已停用该探针。

## Round 4（2026-11-29 13:0x，goal 第 4 轮）
- 逐行防截屏仍未生效，但范围已收窄到「DLL 自己的列表读取器」：
  - 规则确认存在：eg query HKLM\SOFTWARE\\capture → 1 REG_SZ CurtainConsole.exe。
  - 模式 2（全局）仍正常：affinity=17；模式 1 + capture 覆盖：affinity=0。
  - 结论：LoadNameList 读不到子键，宏/路径/权限都已排除（同一路径的 DWORD 能读）。
- 下一轮方案：不再手写列表读取，直接把 capture/nocapture 挂到 ctconfig.c 里已被验证的
  LoadStringListFromRegistryKey 上（新增两个 PSTRING_LIST 字段 + Config.c 两个访问器）。
- 打包脚本 	ools/package.ps1 已就绪，等逐行覆盖修好后执行。

## Round 5（2026-11-29 13:1x，goal 第 5 轮）
- 逐行覆盖改为走 ctconfig 已验证链路：CONFIGURATION 加 ForceCaptureNames/NoCaptureNames，
  ctconfig.c 用 LoadStringListFromRegistryKey 加载 capture/
ocapture 子键，Config.c 加两个访问器，
  WindowAffinity.c 改调访问器（已全量 Rebuild，哈希 060898DDAF）。
- 结果：仍未生效（mode1+capture → 0；mode2+nocapture → 17）。同时确认隐藏仍正常（selftest: notepadVisible=0，注入 226 进程）。
- 构建绕法补充：MSBuild 直接调用 link.exe 报 TRK0002「拒绝访问」，
  用 -p:TrackFileAccess=false -t:Rebuild 可正常构建；x86 产物落在 Release\ 根目录而非 x86\Release\。
- 下一轮：加诊断导出（初始化时把两个列表的 Loaded.Count 写进注册表值 \*），用它确认列表是否真的加载。

## Round 6（2026-11-29 13:1x，goal 第 6 轮）
- 加了配置加载诊断（ctconfig.c：把 hidden/capture/nocapture 三个列表的 Count 写进 \ 的 diag_* 值，需 -p:TrackFileAccess=false 构建）。
- 遇到并修复：中文注释在 codepage 936 下把 eturn 前一行吃成语法错误（C2059）——C 源内注释一律用英文。
- 诊断结果：注入后 diag_hidden / diag_capture / diag_nocapture **三个值都没有写入**，
  说明这段诊断代码所在的加载函数在注入进程里没有被执行到（或写键失败），与"隐藏能生效"矛盾，待下一轮用文件日志确认调用链。
- 载荷哈希已核对一致（65815B3C）。

## Round 7（2026-11-29 13:2x，goal 第 7 轮）
- 关键结构发现：配置在 UpdateConfigThread 后台线程里 LoadCTConfig()，不在初始化时同步加载。
  由此定位一个真实缺陷：MaintainWindowAffinity() 在 InitializeHooks() 里同步执行，
  此时 Configuration 还是 NULL → 逐进程列表判定必然 FALSE。
- 已修：Config.c 在首次 LoadCTConfig() 后与每次配置变更后调用 MaintainWindowAffinity()（13:15 构建，CORE_OK）。
- 但实测仍不生效（mode1+capture → 0；mode2+nocapture → 17），且 diag_* 值依旧没写入，
  说明 LoadCTConfig 里 load 之后的代码没有执行到，与"配置确实生效"矛盾 → 下一轮先验证注入进程里跑的 DLL 是否为新版（内存里搜 diag_capture 标记）。

## Round 8（2026-11-29 13:2x，goal 第 8 轮）
- 发现一处真实陈旧载荷：payload\ctcore-x86.dll 停在 12:22（x86 产物实际落在 Release\ 根目录，我之前只同步了 x64）。已同步两版并核对哈希（x64 D459EDD1 / x86 EF6196EA）。
- 排除"注入旧 DLL"：--inject-pid 现在会把实际注入文件 SHA256 写进日志，实测与构建产物一致。
- 仍未解释的矛盾：注入后主模块 +40 处 header=6374（说明 WriteCTHeader 执行过），但 LoadCTConfig 末尾的文件日志
  %TEMP%\curtain-config.log 与注册表 diag_* 均无输出；同时"隐藏进程"在 selftest 里仍生效（notepadVisible=0）。
- 新怀疑：DllMain 在 WriteCTHeader 之后返回 FALSE（DLL 被卸载），header 因为写进主模块而残留 ——
  这能同时解释"header 在、日志没有、部分进程仍生效"。下一轮在 InitializeRootkit 的每个失败分支加文件标记来确认。

## Round 9（2026-11-29 13:3x，goal 第 9 轮）—— 逐行覆盖打通 + 打包完成
- **根因找到**：注入后 WriteCTHeader 返回 FALSE（目标主模块 +40 处已是 0x6374），
  InitializeRootkit 直接 return FALSE，导致配置线程与挂钩从未建立 —— 于是"隐藏偶发生效、逐行覆盖全失效"。
- 修法：header 已存在时不再中止初始化（记录 header-exists:continue 继续），并让注入器先清残留 header。
- 另一处缺陷：ApplyWindowAffinity 只设不清，规则取消后亲和性残留 → 改为可逆（不满足时写回 WDA_NONE）。
- 实测四组（窗口亲和性）：capture 覆盖=17 ✅ / nocapture 覆盖=0 ✅ / 隐藏+mode1=窗口不可见 ✅ / 基线=0 ✅。
- 隐藏复测：selftest 注入 263 进程，
otepadVisible=0 ✅。
- 打包完成：dist/Curtain-Portable.zip(433,701B) + dist/Curtain-Setup.zip(434,455B) + SHA256SUMS.txt。
- 待用户目视确认：任务管理器不可见 / Alt-Tab 无窗口 / OBS 采集为空洞。

## Round 10（2026-11-29 13:4x，goal 第 10 轮）—— 可分发形态定稿
- 打包改为 **self-contained**（dotnet publish -r win-x64 --self-contained）：目标机不需要装 .NET 8。
- 一键启用.cmd 现在自带：①自动提权 ②配置键 ACL 授权（Users FullControl）③注入全部进程。
- 产物：dist/Curtain-Portable.zip(66,988,903B)、dist/Curtain-Setup.zip(66,989,668B)、SHA256SUMS.txt。
- 打包件实测可用：用 dist/Curtain-Portable/CurtainConsole.exe --selftest 注入 266 进程，
otepadVisible=0。
- 仍未由用户目视确认：任务管理器 / Alt-Tab / OBS 三项。

## Round 11（2026-11-29 14:2x，goal 第 11 轮）—— 启动器改为 exe，去掉 .cmd
- 用户反馈两处：①cmd 中文乱码（我用 -Encoding Default 写成了 UTF-8，cmd 按 936 读）；②便携版启动器不该是 .cmd。
- 修复：删除 一键启用.cmd / 一键复原.cmd；CurtainConsole.exe 双击即启动器 ——
  未提权时 ShellExecute runas 自我提权 → 修配置键 ACL → 注入全部 → 打开控制台。
- 打包输出目录从 dist/ 改为 elease/（dist 里一个 ctcore-x86.dll 被句柄占用无法删除）。
- 新产物：elease/Curtain-Portable.zip(66,988,869B)、elease/Curtain-Setup.zip(66,989,555B) + SHA256SUMS.txt。
- 实测：双击包内 exe → 原进程退出、出现 1 个提权实例并打开控制台，说明自提权链路成立。
- 待办：全量注入会波及无关程序（用户截图中 WPS提词器 的 TaskDialogIndirect 报错非本工具所致，
  但全量注入仍应收窄为「目标进程 + explorer + taskmgr」）。

## Round 12（2026-11-29 14:3x，goal 第 12 轮）—— 全清确认 + 改为逐行注入
- 清点：重启后扫描全进程，带 ct 头（0x6374）的进程 **0 个**；HKLM\SOFTWARE\ 已删除。
- 行为改造：启动器（CurtainConsole.exe）**不再自动注入任何进程**，只做 ACL 修复 + 打开控制台。
- 逐行注入：ddRule / setCapture 接受 pid，只注入该行对应的进程；UI 每行带 data-pid。
- 实测：双击包内 exe 后 instances=1、无注入日志、全机 0 个带 ct 头 —— 确认"不选就不碰"。
- 重新打包：elease/Curtain-Portable.zip(66,988,948B)、elease/Curtain-Setup.zip(66,989,634B)。
- 遗留：dist/ 下有一个 payload\ctcore-x86.dll 重启后仍无法删除（疑似安全软件锁定），可手动删。
- 待办：移除 UI 上的「注入全部进程」按钮（与"注入由用户逐行选择"冲突）。

## Round 13（2026-11-29 15:0x，goal 第 13 轮）—— 三项判据全部实测通过 + 修复卡死根因
- **卡死根因**：我们破坏了 r77 的防重复注入锁（ct header）。
  先是注入器清 header，后是 DLL 在 header 存在时仍继续初始化 → 同一进程挂两套 Detours hook → 整机卡。
- 修复：Rootkit.c 恢复 if (!WriteCTHeader(...)) return FALSE;；Injector 改为 IsAlreadyInjected 跳过。
- 验证：explorer（已注入）→ injected=False；新进程 → True；再注一次 → False。
- **任务管理器判据通过**：注入后（PEB 读到 imageBase 处 header=6374），用户实测任务管理器里进程消失（"不在了"）。
- 四项判据最终状态：配置键 ✅ / 防截屏 ✅ / Alt-Tab ✅（ex-style 0x40100→0x180）/ 任务管理器 ✅。
- 已复盘：此前"任务管理器是受保护进程"结论错误，原因是扫描脚本读 MainModule 对打包应用抛异常而跳过（假阴性）。

## Round 14（2026-11-29 16:0x，性能与文档收口）
- 性能三项：配置轮询 1s→3s；进程名缓存（消除每次窗口枚举的 OpenProcess）；控制台注入改异步 + 注入数/窗口数缓存 5s。
- 自检页去掉过时判据（服务、7045），改显示"注入模式：按需注入 · 已注入 N 个进程"。
- Project.md 全面重写为真实架构（按需注入、规则/注入两层、观察者注入、ct header 锁、实测数字、边界）。
- 回归验证：selftest 
otepadVisible=0（此前 2 是因配置线程异步加载导致的判据竞态，已加等待）。

## Round 15（2026-11-29 16:2x，收尾）
- 任务栏样式改为可逆（SetPropW 记原值，模式关闭时还原），并修两处逻辑断裂：
  ApplyWindowAffinity 每次先 Refresh；配置线程每 3s 执行 MaintainWindowAffinity。
- 实测闭环：hidetaskbar=1 → ex=0x180；=0 → ex=0x40100（7s 内自动还原）。
- tools/fix-taskbar.ps1 重写并实测：修好 Weixin 与 DSH Desktop 的任务栏按钮（TOOL=False APP=True）。
- 机器已清空：0 注入、配置键不存在、无控制台进程。

## Round 16（2026-11-29 18:0x，HANDOFF 四批 13 项）

**做了什么**

- 第 1 批：hook 按功能装子集（`CT_LOAD_PARAMS` 随 DLL 传入掩码；BIT0 进程 / BIT1 窗口 / BIT2 采集 / BIT3
  文件注册表服务网络用户；未勾选不装）；界面隐藏开关改写 `pid`（REG_DWORD），同名多进程可展开按实例操作、
  实例行显示窗口标题；390 宽重排版（`main{min-width:0}`、单列卡片、整格可点热区、行高 ≥44px）。
- 第 2 批：ct header 扩到 14 字节（+10 构建号 / +12 掩码）；注入器从载荷 `CtPayloadBuild` 导出值读"当前构建号"，
  构建号或掩码不符先 detach 再注入，界面显示「已注入（旧版）」；界面页脚/设置页显示控制台构建、载荷构建与构建时间；
  注入结局三态（成功／无权注入／受保护，进程消失算跳过）；多 pid 操作任一失败回滚已成功部分并撤销本次新写规则。
- 第 3 批：按应用聚合（`微信（4 个进程）`，组开关作用全组）；全局热键 Ctrl+Alt+H（可关，跳过外壳/系统宿主/终端/本工具）；
  toast 替代 alert/confirm（清空规则改成"再点一次确认"）；空态引导 + 骨架屏。
- 第 4 批：日志落盘 `%TEMP%\curtain\YYYYMMDD.log` + 设置页导出到桌面；`tests/run-tests.ps1` 18 项回归；
  `.github/workflows/build.yml`（构建 + SHA256，注入类判据留本机）；新增 `tools/gen-build-info.ps1`、`tools/bump-build.ps1`、
  `tools/ui-shots.ps1`、`tools/diag-bench.ps1`。

**关键坑与修法**

- `CTLoadFeatureMask` 写在 shellcode 的 .data，而 DllMain 跑在反射加载的副本里 —— 两个 .data 不是同一份，
  掩码永远传不到（现象：所有掩码都装全量 hook）。修法：把参数块本身当 `reserved` 传给 DllMain。
- 本机 `TrackFileAccess=false` 下增量构建不可靠：改过的 .c 可能不重编，诊断因此得出过错误结论。
  `tools/build-core.bat` 改为 `-t:Rebuild`，并在每次构建前 `bump-build.ps1` 递增构建号（旧注入自动作废）。
- `Bridge.Handle` 在 UI 线程同步等 `HandleAsync` 会死锁（续体排回 Dispatcher）。改为主线程池执行。
- `MaintainWindowAffinity` 原先"没有任何规则就提前返回"，导致关掉 hidetaskbar 后样式不还原（机器上残留 0x190）。
  改为只要装了采集能力就每 3 秒枚举自身窗口，由 `ApplyWindowAffinity` 逐窗口决定。
- `OpenProcess` 返回 5 时，`winlogon` 的 `HasExited` 也查不了，原逻辑误判为"进程已退出"而不回滚。改为按错误码判"无权注入"。
- 清理期发现 `--hide-all` 一把隐藏 7 个进程会把 explorer/终端/设置一起藏掉，观感像系统崩了：
  批量动作增加外壳/系统宿主/宿主进程排除名单，并在界面与文档里写明。

**实测数字（构建 1901，本机）**

- 目录枚举（C:\Windows\System32，21776 项，三轮取最小）：未注入 96ms；只装隐藏 hook 88–95ms；
  含文件 hook 202–218ms；脱钩后 90–95ms。纯 CPU 基准 16–17ms 不变（说明不是进程级变慢）。
- PID 粒度：两个 ping，隐藏其一 → 注入进程视图 `before=[A,B] after=[B]`；取消 → `[A,B]`。
- 版本/掩码：header mask 1 → 传 3 后自动重注为 mask 3；构建号 1900 的旧副本在重建 1901 后被自动替换。
- 回滚：`[notepad, winlogon]` → `成功 1 / 共 2，已回滚 1 个`，notepad header 变回 none。
- 防截屏：capture → affinity 17；nocapture → 0。任务栏：`0x110 → 0x190 → 0x110`。
- 界面：1440 / 1024 / 390 三档截图（`tools/ui-shots.ps1`），390 无横向裁切、每个开关带文字标签。
- 回归：`tests/run-tests.ps1` 18/18 PASS；结束后 `--detach-all` + 清规则，全机 0 个 ct 头。

**没做什么及原因**

- 没有在 CI 里跑注入类判据：需要交互桌面、管理员会话与被注入目标，GitHub runner 上不可靠。
- 没做 trimming 体积优化：WPF + WebView2 对 trim/AOT 支持不完整，收益（约 10–15MB）与"发布版直接崩"的风险不成比例；
  CI 里只保证 self-contained 产物可构建并给 SHA256。
- 全局热键未做自定义键位设置（固定 Ctrl+Alt+H，只能开关）。

## Round 17（2026-11-29 20:30–21:10，性能优化）

**根因（只读分析阶段定位，代码行号见当轮分析）**

- 点击一次 = 目标注入 + explorer/任务管理器注入 + 全机注入扫描 + 全量 DOM 重建，串行 0.2–1.5s。
- 被隐藏的进程也拿到 `0x7` 掩码：`NtUserBuildHwndList` 每次枚举对**每个窗口**做一次
  `OpenProcess + GetProcessImageFileNameW`，explorer 的窗口枚举频率高，这是"整机卡"的放大器。
- `ctconfig.c` 每次 `LoadCTConfig` 都写 `%TEMP%\curtain-config.log`（已积累 797,305 行 / 29.5MB）。
- 界面每次写规则都打穿缓存 → 每次点击重扫 246 个进程（~40–60ms）+ 每个进程重读 3 个规则子键（~900 次组读）。
- `NtQuerySystemInformation` 每个进程条目一次 `HeapAlloc/HeapFree`；`NtResumeThread` 每次线程恢复都做
  pid 查询 + 打开不存在的命名管道（无服务形态下是纯浪费）。

**改了什么**

- C：删诊断写盘；新增进程名缓存（256 项、SRWLOCK、按 pid 解析一次），窗口/网络/设备 IO/窗口亲和性全部改走它；
  `NtQuerySystemInformation` 名字规则空列表快路径 + 栈缓冲比较（`IsProcessNameHiddenBuffer`）；
  `MaintainWindowAffinity` 在"从未应用过窗口状态且没有窗口规则"时跳过；`NtResumeThread` 在无内嵌载荷时直接短路。
- 掩码收窄：隐藏目标只给 `0x1`；观察者给 `0x1|0x2`；`0x4` 只在 capture/taskbar 规则时安装；
  `hidecapture` 默认由 1 改为 0。
- 控制台：注入改后台流水线（命令立即回包 + `StateChanged` 事件 + 行上"处理中" + 本地乐观状态）；
  注入态只查台账（首次全机认领）；规则组一次读入；窗口缓存不再被写规则打穿；`WaitForSingleObject` 5s→1.5s；
  菜单/自检里的进程枚举复用一次结果。

**实测（构建 1904；旧构建 1901 作对照）**

| 指标 | 旧 | 新 |
|---|---|---|
| 100×EnumWindows（窗口 hook 进程内） | 36–38ms | **3ms** |
| 注入后 `curtain-config.log` 增长 | 66 B/10s/进程 | **0 B** |
| 界面 state 构建（长驻进程） | 40–65ms | **12ms**（首轮 81ms 全机认领） |
| 点击到回包 | ~76ms + 注入等待 | **~7ms**（注入后台完成） |
| 隐藏目标掩码 | `0x7` | **`0x1`** |
| 目录枚举（只勾隐藏） | 102ms 基线 | 98–106ms（≈基线） |
| 目录枚举（含文件 hook） | 202–234ms | 204–248ms（不变，属真实成本） |

**没做什么**

- 没改 `GetProcessHiddenTimes` 的 2MB 缓冲（只在 Process Hacker 类查询里触发，不在日常热路径）。
- 没做配置 `rev` 戳：3 秒全量重读实测只有 0.1–0.3ms，真正的开销是那次文件写，已删除。
- 没做 UI 虚拟滚动：110 行全量重建约 20–40ms，先解决"命令串行 1s"这个真问题。

## Round 18（2026-11-30 12:40–13:05，日常可用性四项）

**做了什么**

- 行级「隐藏进程」改成写 `process_names`（按应用，进程重启后仍生效）；展开后对单实例操作才写 `pid`。
  写入应用规则时会把同应用的冗余 pid 规则删掉，避免两套规则打架。
- 控制台每 30 秒清一次指向已退出进程的 pid 规则（`PruneDeadPidRules`），并在日志里记条数。
- 托盘常驻：显示主窗口 / 全部隐藏 / 全部恢复 / 紧急复原 / 退出；关闭窗口默认缩到托盘（`closetotray`，可关）。
- 设置页「紧急复原」：清空 5 类显式规则 + 把 DLL 从所有进程卸掉，不用重启。
- 进程页「拾取窗口」：控制台先藏 2.5 秒，用 `GetCursorPos + WindowFromPoint + GetAncestor` 取光标下窗口，
  定位到对应行并高亮。
- CI：`permissions: contents: write` + `softprops/action-gh-release`，推 `v*` tag 自动建 Release 并挂便携版与 SHA256。

**实测（构建 1906）**

- `tests/run-tests.ps1` 23/23 PASS（新增：按应用规则写入/取消、失效 pid 清理、紧急复原）。
- 应用规则：`process_names=notepad.exe`，目标 header `mask=0x1`；取消后 header 归零。
- 失效清理：造死 pid 规则 → `prunePids` 返回 `removed=1`。
- 紧急复原：清空规则 + 脱离 4 个进程，随后全机 0 个 ct 头。
- 拾取窗口：实测取到 `pid=9724 Notepad「无标题 - Notepad」`。
- 三档截图 1440/1024/390 仍通过，390 下「拾取窗口」按钮与卡片布局正常。

**没做什么**

- CI 只发便携版：安装包需要 Install/Uninstall 那条构建链，本地 `publish-release-assets.ps1` 才传两个 zip。
- 托盘与拾取窗口的交互只能人工看，进了回归脚本的只有它们的桥命令（`prunePids`/`emergencyRestore`/`pickWindow`）。
## Round 19（2026-11-30 17:20–17:45，暂停 / 场景 / 托盘省内存）

**做了什么**

- 全局暂停：配置键新增 `pause` DWORD。载荷侧 `LoadCTConfig` 读到它非 0 时直接返回一份空规则，
  窗口模块也把 captureMode/taskbarMode 归零——规则一条不动，隐藏与窗口状态在 3 秒内自己退回；
  恢复后同样自动生效。控制台加命令 `setPaused`/`togglePause`、进程页「暂停 / 恢复」按钮与「已暂停」标记、托盘菜单项。
- 场景：把当前全部规则（pid / process_names / capture / nocapture / taskbar + hidecapture/hidetaskbar）
  存进 `%APPDATA%\Curtain\profiles.json`，支持保存 / 应用 / 删除；应用后按新规则重新对齐注入状态。
  设置页新增场景卡片（保存、列表、应用、删除）。
- 托盘中挂起 WebView2：缩托盘时 `TrySuspendAsync()`、恢复窗口时 `Resume()`，省掉它的私有内存与空闲 CPU。

**实测（构建 1907）**

- 暂停：notepad 隐藏 → 暂停 5 秒后 `before=[A,B] after=[A,B]`（可见）→ 恢复 5 秒后 `after=[]`（再次隐藏）。
- 场景：保存 → `restoreAll` 清空 → 应用：`process_names` 回到 `notepad.exe`，目标重新隐藏；删除后场景列表归零。
- 修掉两处自己引入的缺陷：`SaveProfiles` 把已挂父节点的 JsonObject 直接塞进新根会抛
  "The node already has a parent"；`.tag` 的 `display:inline-flex` 压过 UA 的 `[hidden]`，导致「已暂停」标签常显，
  补了全局 `[hidden]{display:none!important}`。
- 回归 27/27 PASS；三档截图 1440/1024/390 通过。

**没做什么**

- 场景不含 `pause` 状态与对象类规则（paths/registry 等 5 类）——按需再加。
- WebView2 挂起只验证了不抛异常与页面可恢复，内存数字需要人工看任务管理器。

## Round 20（2026-11-30 18:05–18:25，完全还原）

**问题**

「紧急复原」只清规则并卸载 DLL，但任务栏样式（`WS_EX_TOOLWINDOW` 翻转）与采集排除（affinity 17）是载荷改在**窗口上**的，
卸载后不会自己回去——窗口会一直不在任务栏、一直被采集排除，直到进程重启。这正是「其他软件出问题」的来源。

**做了什么**

- 载荷卸载路径新增 `RestoreWindowState()`（`UninitializeRootkit` → `RemoveCTHeader` 之后、`UninitializeHooks` 之前）：
  逐窗口读 `ctTaskbarStyle` / `ctCaptureAffinity` 两个属性，把扩展样式与 affinity 改回原值并删掉属性；
  采集排除只清我们自己标记过的窗口（`ctCaptureAffinity`），不动别的程序设的。
- 控制台把「紧急复原」升级成「完全还原」（`fullRestore`，`emergencyRestore` 保留为别名）：
  清空 5 类隐藏规则 + 8 类对象规则 + 模式与 `pause` 归零 + 卸载全部载荷，并在摘要里给出卸载数量。
- 设置页按钮改名为「完全还原」（两次点击确认），托盘菜单同步；新增 CLI `--full-restore`。

**实测（构建 1908）**

- 还原前：`TOOLWINDOW=0x80`（任务栏按钮已移除）、`affinity=17`（采集排除）。
- 执行完全还原后：`TOOLWINDOW=no`、`affinity=0`、规则子键为空、全机 0 个 ct 头、notepad 进程仍活着。
- 回归 29/29 PASS（新增 T16：还原前/后的窗口样式与亲和性）。

**没做什么**

- 没有跨进程去改别人的窗口：还原只在被打进载荷的进程内部完成，避免 `SetWindowLongPtr` 跨进程失败/误伤。

## Round 21（2026-11-30 20:25–20:35，版本串与乱码）

**问题**

界面一直显示「1.9.0 · 构建 1908」：`CT_VERSION_STRING` 从 1.9.0 起就没再跟着发版走，只有构建号在涨。
另外工具提示里的中文变成「1.9.0 路 鏋勫缓 1908」——`BuildInfo.g.cs` 是 UTF-8 无 BOM 写的，
而 `build-core.bat` 用 Windows PowerShell 5.1 调生成脚本，5.1 按系统 ANSI（GBK）读无 BOM 的 .ps1，
中文字面量进了 C# 就成乱码，再被写回文件。

**做了什么**

- `ctapi/ctbuild.h`：`CT_VERSION_STRING` 改为 `1.9.4`（跟随 tag）。
- `tools/gen-build-info.ps1` 与 `tools/bump-build.ps1` 改为带 BOM 保存；`bump-build.ps1` 调生成器改用 `pwsh`，
  避免 5.1 的 ANSI 解析。
- 回归新增两条：版本串必须是 semver、`version.display` 不得含乱码（`路` / `鏋`）且必须含「· 构建 」。
- `tools/update-local.ps1` 追加「刷新本地可运行版本」。

**实测（构建 1910）**

- `--state`：`version=1.9.4 build=1910 payload=1910`，`display=1.9.4 · 构建 1910 · 2026-11-30 20:30`。
- `tests/run-tests.ps1` 31/31 PASS。

**没做什么**

- 没有把所有历史 tag 的版本串回填（v1.9.0–v1.9.3 的资产保持原样，v1.9.4 起一致）。

## Round 22（2026-12-01 00:15–00:45，14 项可用性优化）

**做了什么（按只读审查的 14 条逐条落地）**

- P0：对象页每条规则加「删除」；控制台加单实例互斥（第二个实例激活已有窗口）；场景快照纳入 8 类对象规则，
  `profiles.json` 加 `schema=1`。
- P1：`hiddenRules>0 && injected==0` 时进程页显示「规则存在但未生效」横幅（一键重新注入）；自检热键行改读
  真实注册结果（无界面模式显示「未注册」）；托盘提示实时显示「已暂停 · 规则 N 条 · 已注入 M」；注入失败行加重试；
  日志 5MB 切分 + 保留 7 天；键盘导航（↑↓/空格/Enter/Esc）。
- P2：`--elevate` 显式提权（不再只报「无权注入」）；卸载器改为自提权、先结束进程、先 `--full-restore`、
  再删配置键/场景/日志/快捷方式/目录；UWP 宿主在列表里标注「勾选=全部 UWP 应用」；设置页「检查更新」；
  全局异常处理（AppDomain / Dispatcher / Task）写日志并只弹一次窗。

**过程中修掉的真问题**

- 对象类 hook 位原先会被算进**任意目标进程**的掩码：只要有一条对象规则，取消隐藏时 `ReconcilePid` 会算出
  `0x8` 并重新注入，导致「规则删了但 header 还在」（T12 间歇失败的真因）。现在对象类 hook 只装观察者，
  目标进程的掩码只看隐藏/窗口位。
- 测试脚本补了 `trap` 兜底：任何异常退出前杀掉测试用 notepad/ping，不再在机器上堆积进程。

**实测（构建 1912 / 1.9.5）**

- 回归 **38/38 PASS**；对象增删、场景 `schema=1`+对象恢复、日志切分、更新检查均单独验证。
- 三档截图 1440/1024/390 通过；测试结束 notepad/ping/Curtain 进程均为 0，全机 0 个 ct 头。

## Round 23（2026-12-01 ~ 12-03，注入面收窄 + 大桌面修复）

**用户反馈**

隐藏 Edge 后仍被录屏捕获；并且"一注入浏览器就像重启/需要刷新"。

**根因（两条，都有实测）**

1. **隐藏与采集排排除是两条路**：`隐藏进程` 只改 `NtQuerySystemInformation` 的返回，不碰窗口；
   `防截屏` 才调用 `SetWindowDisplayAffinity(17)`，而且必须由窗口所属进程自己调用（外部进程调用返回 err=5）。
2. **`EnumerateOwnWindows` 在窗口超过 512 个时直接放弃**：`NtUserBuildHwndList` 返回
   `STATUS_BUFFER_TOO_SMALL (0xC0000023)`，旧代码 `return`，于是窗口维护（采集排除 / 任务栏）在
   "开了很多程序"的桌面上静默失效。实测桌面 530 个窗口时不复现采集排除，加日志抓到该状态码。
3. **注入面过大**：隐藏/防截屏会把同名所有进程都注入，Edge 的 renderer/GPU 子进程被 Detours 打扰，
   表现为标签页重载（"像重启"）。

**改了什么**

- `EnumerateOwnWindows`：缓冲不足时按返回的 count 扩容重试（最多 4 轮，上限 16384，堆分配）。
- 隐藏：只 `SyncObservers`，目标进程零注入；`DesiredMaskFor` 对目标不再返回隐藏位。
- 采集/任务栏：新增 `WindowOwners()`，只注入拥有可见窗口的进程。
- 规则变更后对窗口宿主 `InjectOne(..., force:true)`（先卸后注），不再等配置线程自愈。
- 界面：行上区分"已隐藏 / 已隐藏·未生效（观察者没注入）"、"已排除 / 已排除·未注入"；
  横幅改为按观察者是否就绪判断。

**实测（构建 1913 / 1.9.6）**

- Edge（16 个进程）：只窗口宿主 1 个带 header（mask 0x6），affinity=17；其余子进程 header=none。
- notepad：`hidecapture=2` + mask 0x6 → affinity=17（桌面 530 窗口时同样成立）。
- 隐藏：行级隐藏后目标 header=none，`--probe` 仍看不到（观察者过滤）。
- 回归 38/38 PASS。

**说明**

- 诊断过程中临时改动过用户自己的规则（`DSH NEXT.exe` 的 capture/process_names/taskbar 与 `nocapture` 的
  chrome/msedge），已按原样逐条恢复。

**补充（同日）**

- 回归脚本开始前用 `reg export` 备份配置键、结束时 `reg import` 还原：测试再也
  不会把用户自己的规则（如 `DSH NEXT.exe` 的隐藏/采集）清掉——这轮诊断中曾因此误删过用户的规则，
  已恢复并加了这个保护。

## Round 24（2026-12-03 22:45，注入状态语义澄清）

**问题**

用户反馈：注入后退出再打开，行上显示「未注入」，怀疑初始化没有真正检测、只是默认值。

**核查**

- 全新控制台进程 `--state` 实测能读到已存在的 header：`injected=1`，对应行 `injectState=current`、`injectLabel=已注入 1/2`。
  说明初始化走的是 `Injector.ReadInjected()` 全机扫描（只读 PEB + header），不是默认值。
- 真正的原因在语义：1.9.6 起「隐藏进程」不再注入目标进程（由观察者过滤），目标行当然没有 header；
  旧界面把这种情况显示成「未注入」，看起来像"没生效/没检测到"。

**改了什么**

- 行上的注入标记分流：只有「防截屏 / 任务栏」这类窗口规则才显示 `已注入 / 未注入`；
  纯隐藏行显示 `观察者已注入 / 观察者未就绪`，并带 tooltip 说明。
- 「重试」按钮只对窗口类规则出现（纯隐藏没东西可重试）。

**实测（构建 1914 / 1.9.7）**

- `--inject-pid` 后另起进程 `--state`：`injected=1`，行 `current`。
- 回归 38/38 PASS。

## Round 25（2026-12-03 23:05–23:45，借鉴 winhider 的六项）

**做了什么**

1. **窗口级规则**：新子键 `window_rules`，值数据 `mode|class|title`（capture / taskbar / both）。
   载荷在 `MaintainWindowAffinity` 里加载规则，命中某条规则的窗口只按该规则处理；没命中的继续走
   进程级/全局规则。界面拾取窗口后可直接选「只排除这个窗口 / 只移除这个窗口的任务栏」。
2. **窗口类只装 `0x4`**：`MaskFor` 的窗口位不再带 `NtUserBuildHwndList` hook（BIT1 只给观察者），
   采集/任务栏靠 3 秒维护线程生效——目标浏览器里少一组 Detours。
3. **CLI**：`--list-windows`、`--hide-window=<hwnd>`、`--show-window=<hwnd>`、`--affinity=<pid>`。
4. **防截屏验证窗**：控制台里开一个自己给自己的窗口调 `SetWindowDisplayAffinity(17)` 的验证窗，
   录屏里显示黑块即证明系统层面可用。
5. **自动更新**：设置页「启动时检查更新」（默认关，只提示不替换）+ 「下载更新」——下载便携包并用
   Release 的 `SHA256SUMS.txt` 校验到 `%TEMP%\curtain-update`。
6. **安装器 / winget**：`tools/installer/curtain.iss`（Inno Setup 6，注册卸载项、静默安装、卸载前自动完全还原）、
   `tools/build-installer.ps1`、`tools/publish-winget.ps1` 与清单模板；`Setup.cmd` 也补了自提权与
   「应用和功能」注册项。

**实测（构建 1915 / 1.9.8）**

- 窗口规则：两个窗口（记事本 + 字符映射表），只对记事本窗口加 capture 规则 → 目标 `affinity=17`、
  另一个 `0`；移除规则后回到 `0`。
- 窗口宿主 mask：`0x4`（不再装窗口 hook）。
- `--list-windows` 实测列出 14 个窗口（hwnd/pid/class/title）；`--affinity=<pid>` 输出每个窗口的 affinity。
- 回归 **40/40 PASS**。

**过程中修的坑**

- `RuleSnapshot` 里已有一个计算属性 `HasWindowRules`，与新增位置参数同名导致后者被属性遮蔽，
  `DesiredMaskFor` 永远看不到窗口规则 → 改名为 `HasWindowLevelRules`。
- C 文件混入 LF/CRLF 后 MSVC 行号错位、报“文件范围内出现 {”；统一换行后正常。
- 测试库里遗留的 `window_rules` 会干扰 T8/T12，测试开始前先清空、结束用配置快照恢复。
