# 来源与许可证（PROVENANCE）

本项目是两个公开项目的合并重构。本文件是唯一保留旧标识的地方，改名门禁（`tools/rename-gate.ps1`）对它放行。

## 1. 骨架：枚举级隐藏

- 上游：`bytecode77/r77-rootkit`，版本 1.8.2，提交 `cea145c`
- 许可证：MIT（见 `LICENSE.md`）
- 使用方式：整体保留为骨架，改名后在其上做功能合并与覆盖面补齐
- 保留义务：MIT 要求保留版权声明与许可文本 —— `LICENSE.md` 未改动

## 2. 并入的能力：窗口防截屏

- 上游：`aamitn/winhider`，版本 0.8.x
- 许可证：GPL-3.0
- 使用方式：**未复制任何代码**。只吸收两条公开 API 的语义：
  - `SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)`
  - 扩展样式翻转（去 `WS_EX_APPWINDOW`、加 `WS_EX_TOOLWINDOW`）
- 实现见 `ctcore/WindowAffinity.c`，按官方文档与本项目风格重写，因此不构成 GPL 衍生作品

## 3. 未并的部分

独立注入器、GUI/CLI、AHK 热键、自动更新、winget / Microsoft Store / Inno 分发清单、
签名证书副本、上游文档与截图，全部未进入本仓库。
