# Curtain 下一阶段开发提示词

把下面这段**整段复制**给新会话即可。

---

```
你在 D:\Github\Curtain 这个仓库上继续开发一个叫 Curtain（幕）的 Windows 工具。
先读这几份文件建立上下文：Project.md、Progress.md、REQUIREMENTS.md、CHANGELOG.md，然后按本文末的批次清单干活。

## 项目是什么

两个开源项目合并重构的产物：
- 进程级隐藏（r77-rootkit 的 ring 3 hook 机制，MIT 骨架）
- 窗口级隐藏（窗口从任务栏 / Alt-Tab / 录屏里消失）

两个能力互相独立。当前形态是**按需注入，没有常驻服务**（上游的假服务已移除，原因见 Project.md）。

## 当前真实架构（不要按旧文档理解）

1. 控制台 `CurtainConsole.exe`（C# WPF + WebView2 单文件 HTML）：双击自我提权 → 修配置键 DACL → 打开界面。
2. 进程页每行三个独立开关：
   - 隐藏进程 → 写 `process_names`，注入目标 + 观察者（explorer / 任务管理器）
   - 任务栏 → 写 `taskbar`，翻转 `WS_EX_TOOLWINDOW`（去 APPWINDOW）
   - 防截屏 → 写 `capture` / `nocapture`，`SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`
3. 配置键 `HKLM\SOFTWARE\$7cconfig`，条目一律是 REG_SZ 的**值数据**（值名只是索引）。
4. 注入锁：目标主模块 +40 写 16 位签名 0x6374 + 8 字节 detach 指针。header 已存在即视为已注入，
   `InitializeRootkit` 返回 FALSE。注入器对已注入进程先 `DetachOne` 再注入。
5. 无界面模式：`--launch` / `--inject-all` / `--selftest` / `--inject-pid=N` / `--detach-all`。
6. 还原：任务栏样式用 `SetPropW(hwnd, L"ctTaskbarStyle", 原值)` 记录，模式关闭时还原；
   配置线程每 3 秒 `MaintainWindowAffinity()`。

## 已知坑（务必遵守，否则会重复踩）

- **C 源文件禁止出现任何非 ASCII 字符**（含中文注释）。本机 MSVC 按 CP936 编译，中文注释会把
  下一行吃掉，报 `C2059: 语法错误:"return"` 或 `C4819`。注释一律英文。
- MSBuild 直接调用 `link.exe` 会报 `TRK0002 拒绝访问`：必须加 `-p:TrackFileAccess=false`。
  现有脚本 `tools/build-core.bat` 已包含这个参数，直接用。
- 环境里有大小写重复的代理变量（`HTTPS_PROXY/https_proxy`），会触发 `MSB6001`；
  `tools/build-core.bat` 已清空这些变量，不要绕开它手写 msbuild 命令。
- 配置子键写入需要 DACL 授权，非管理员写不进；`CurtainConsole` 启动时已自动设置
  （`Users` FullControl）。若手工测试，跑 `tools/fix-config-acl.ps1`（需提权）。
- 打包必须 self-contained：`tools/package.ps1`（输出到 `release/`，含 SHA256SUMS.txt）。
- 图标：`tools/make-icon.ps1` 生成 `CurtainConsole/Assets/curtain.ico`（已配 ApplicationIcon + Window Icon）。

## 测试纪律（硬要求）

- 验证只做**单进程注入**，禁止为了测试跑 `--inject-all`/`--selftest` 全机注入。
- 每次测完必须 `CurtainConsole.exe --detach-all` 并确认全机 0 个 ct 头，再删掉测试规则。
- 判据用**可核对的数字**，不接受"应该能行"：
  - 隐藏：注入进程内 `Process.GetProcesses()` 里目标消失
  - 任务栏：目标窗口 `GetWindowLongW(GWL_EXSTYLE)` 前后对比（`0x40100` ⇄ `0x180`）
  - 防截屏：`GetWindowDisplayAffinity` 返回 17 / 0
  - 性能：`Measure-Command { Get-ChildItem C:\Windows\System32 -Recurse }` 毫秒数对比
- 涉及界面改动的，必须用 Edge headless 渲染截图（1440 / 1024 / 390 三档）自我核对，不要让人替你确认"有没有这一列"。

## 本批要做的全部内容

### 第 1 批：性能与粒度
1. **hook 按功能装子集**：把 `ctcore/Hooks.c` 的 21 处 `InstallHook` 按能力分组，
   注入时传掩码：BIT0 = 进程隐藏（只装 `NtQuerySystemInformation`）、
   BIT1 = 窗口类（`NtUserBuildHwndList` 等）、BIT2 = 采集排除。
   未勾选的能力**不得安装**对应 hook。验收：只勾隐藏进程时，`Get-ChildItem -Recurse`
   耗时回到接近未注入水平（给出前后毫秒数）。
2. **PID 粒度隐藏**：C 侧 `pid` 子键已支持；界面把隐藏开关改为写 `pid`，
   并在同名多实例时显示窗口标题以便区分。验收：开两个 notepad，只勾其一，另一个仍在。
3. **390 宽裁切 + 开关热区**：`main { min-width: 0 }`；整行 `<label>` 可点，行高 ≥44px。
   验收：三档截图 + 点击文字区域能切换。

### 第 2 批：健壮性
4. **DLL 版本校验**：ct header 里加构建号（例如 `+10` 处 2 字节），
   注入前若目标 header 版本与当前 DLL 不符 → 先 detach 再注入；界面显示"已注入（旧版）"。
5. **界面显示版本**：标题栏或页脚显示 `版本 + 构建时间`（编译期常量）。
6. **失败原因可见**：注入失败时行上显示三态之一：`无权注入 / 受保护 / 成功`。
   归类依据：`OpenProcess` 失败=无权；`NtCreateThreadEx` 成功但 header 未出现=受保护。
7. **注入回滚**：一次操作注入多个 pid 时，任一失败要 detach 已成功的部分。

### 第 3 批：体验
8. **按应用聚合**：同名多进程合成一行"微信（4 个进程）"，勾一次作用全组。
9. **热键**：`Ctrl+Alt+H` 全部隐藏 / 全部恢复（注册全局热键，可关）。
10. **toast 替代 alert**、空态引导、加载骨架屏。

### 第 4 批：工程
11. 日志落盘：`%TEMP%\curtain\YYYYMMDD.log`，界面可导出。
12. `tests/run-tests.ps1`：把 `tools/verify-*.ps1`、`scan-injected.ps1`、`fix-taskbar.ps1`
    整理成可重复的回归脚本。
13. 可选：GitHub Actions 构建 + 产 SHA256；体积优化（trimming 或另出 framework-dependent 包）。

## 收尾要求

每批完成后：
1. 重新构建 C 与 C#，`tools/package.ps1` 出两个 zip；
2. 更新 `Progress.md`（追加本轮）、`REQUIREMENTS.md`（新条目）、`CHANGELOG.md`（版本块）；
3. 汇报格式：**做了什么 / 实测数字 / 没做什么及原因**，不要形容词堆砌。
4. 机器收尾必须干净：0 注入、规则可留但要说明、控制台进程关闭。

## 交付物

- `release/Curtain-Portable.zip`、`release/Curtain-Setup.zip`、`release/SHA256SUMS.txt`
- 更新后的四份项目文档
- 本轮新增/修改的判据脚本
```

---

## 附：环境速查（新会话可能需要）

| 项 | 值 |
|---|---|
| 仓库 | `D:\Github\Curtain` |
| MSVC | `D:\Microsoft Visual Studio\18\BuildTools`，PlatformToolset v145 |
| dotnet | `C:\Users\Lenovo\AppData\Local\Microsoft\dotnet\dotnet.exe`（SDK 8.0.428 / 10.0.404） |
| 构建 C | `tools\build-core.bat`（已含 `TrackFileAccess=false` + 代理变量清理） |
| 构建 C# | `dotnet build CurtainConsole\CurtainConsole.csproj -c Release` |
| 打包 | `powershell -File tools\package.ps1` |
| 图标 | `powershell -File tools\make-icon.ps1` |
| 注入状态扫描 | `powershell -File tools\scan-injected.ps1` |
| 脱钩 | `CurtainConsole.exe --detach-all`（需提权） |
| 修历史任务栏样式 | `powershell -File tools\fix-taskbar.ps1 -ProcessName <名字>` |
