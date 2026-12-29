# ZzuliAutoLogin v2.3.3 · Windows 验收修复版

郑州轻工业大学校园网自动登录工具。基于 2026-12-29 完整交付中的现有 C# / WinForms 工程，保留原有学校标识、门户协议、五页导航、三种主题、托盘、单实例、配置热加载、自动重连与看门狗，不迁移技术栈，不添加第三方运行时或 NuGet 依赖。

**当前状态（2026-12-29）：** 已在 Windows 上完成编译、离线自测，并在本机完成浅/深主题、配置迁移、诊断与高级设置界面、看门狗注册验收；真实校园网门户认证、无线切换与高 DPI 等仍见 `TEST-REPORT.md` 待测项。到 [Releases](../../releases/latest) 可下载最新构建。

## 在 Windows 上使用

1. 将压缩包完整解压到一个可写、长期保留的目录，不要在压缩包内直接运行脚本。
2. 先双击 `一键测试.cmd`，执行离线编译及自测。测试使用虚拟凭据，不访问校园网、不改现有配置。
3. 双击 `一键编译.cmd`。脚本使用 `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe` 编译 x64 单文件 `ZzuliAutoLogin.exe`，内嵌原有校徽。
4. 若编译成功，确认显示 Build OK 和 SHA256。若任何一步失败，先保存错误信息，不要运行旧二进制。
5. 将旧程序通过托盘“退出并停止所有服务”关闭，再启动新程序。不要同时运行两个版本。若准备长期使用新版本，放在最终位置后再启动，以便开机自启和计划任务指向正确位置。
6. 核对账号、联网方式、自动保持连接及开机自启设置，再逐项执行 TEST-REPORT.md 的人工测试。

也可在解压目录打开 PowerShell：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\test.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

脚本执行策略调整只作用于本次 PowerShell 进程，无需修改系统全局策略。

## 设置与兼容性

- 配置与日志目录：`%APPDATA%\ZzuliAutoLogin`。
- 旧版明文密码配置会在成功读取时尝试迁移为 Windows DPAPI CurrentUser 密文（`passwordProtected`），同时按新版格式重写备份；保存失败会记录日志。新配置文件不再写出 `password` 字段。
- DPAPI 与当前 Windows 用户环境绑定。复制文件到其他账户/系统后可能无法解密，需要重新输入账号密码。
- 若主配置无法读取或解密，程序会先尝试 `.bak`；在任何重写之前会把原配置保留为 `config.json.unreadable`（不覆盖已有保留文件），避免重新录入账号时丢失旧密文。主配置与备份都无法解密时会记录日志并进入空白配置，不会回退读取旧的明文 `password` 字段。
- 用户主动退出：停止守护、写入主动退出标记，并尝试移除看门狗；开机自启偏好不变。仅关闭窗口且自动保持连接开启时，仍按原有设计隐藏到托盘。
- 暂停自动保持连接不会主动断开当前网络；概览所示为最近检测结果，可手动检测或尝试连接。
- 不推荐直接回退到旧版：旧版不识别加密后的密码字段。如果确需回退，应关闭新版，并在旧版按需重新录入账号；旧版明文存储有泄露风险。
- 本次压缩包不含个人配置、历史状态、日志、旧二进制及原包的调试脚本。原完整交付的部分测试材料中存在疑似真实凭据。如果这些凭据真实可用，请尽快更换密码，并自行检查、清理旧日志、历史压缩包及配置备份。本次清理不等同于删除用户电脑上以前的明文文件，也不代表安全擦除。

## 目录结构

- `src/`：13 个 C# 核心源文件
- `VERSION`：版本号单一来源（当前 `2.3.3`），由 `build.ps1` 注入 exe 版本信息
- `assets/`：原有应用校徽及预览资源
- `tests/SmokeTests.cs`：离线配置、诊断及脱敏自测
- `build.ps1`、`一键编译.cmd`：Windows 编译
- `test.ps1`、`一键测试.cmd`：Windows 自测
- `.github/workflows/release.yml`：推送 `v*` tag 时触发发布；校验 tag 与 `VERSION` 一致，从 `CHANGELOG.md` 提取说明，不覆盖既有 Release

## 发布（维护者）

1. 更新 `VERSION` 和 `CHANGELOG.md` 顶部对应版本小节，提交并推送到 `main`（推送 `main` 不会触发发布）。
2. 创建并推送匹配的 tag，例如 `git tag v2.3.2`、`git push origin v2.3.2`。
3. Release 工作流会运行测试、编译并校验版本戳、打包 `zzuli-autologin-v{version}.zip`，然后创建 Release；若同版本 Release 已存在会失败而不是覆盖附件。需要修改时请提升版本号并推送新 tag。
- `UI-DESIGN.md`：本次界面设计基线及交互约定
- `CHANGELOG.md`：改动与边界
- `TEST-REPORT.md`：实际已验证的项目与待测步骤
