# winget 清单（模板）

前提：已经用 `tools\build-installer.ps1` 生成了 `release\Curtain-Setup-<version>.exe`，
并且该安装器支持 `/VERYSILENT /CURRENTUSER`（Inno Setup 默认支持）。

生成清单：

```powershell
pwsh -NoProfile -File tools\publish-winget.ps1 -Version 1.9.8
```

它会在 `tools\winget\manifests\q\Qinghuanyan\Curtain\<version>\` 写出三份 yaml：

- `Qinghuanyan.Curtain.yaml`（版本与安装器信息）
- `Qinghuanyan.Curtain.installer.yaml`（InstallerUrl / Sha256 / 静默参数）
- `Qinghuanyan.Curtain.locale.zh-CN.yaml`（名称与描述）

提交方式：把生成目录复制到 `microsoft/winget-pkgs` 的对应路径，开 PR。
（`wingetcreate submit` 也可以，本仓库不绑定具体工具。）

说明：
- 安装器未签名时 winget 会提示未知发布者，这是预期行为；签名见后续计划。
- 清单里的 `InstallerUrl` 指向 GitHub Release 的最新下载地址，发版后需要重新生成。
