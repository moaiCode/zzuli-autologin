# ZzuliAutoLogin v2.4.2 · Windows 安装版

郑州轻工业大学校园网自动登录工具。基于既有 C# / WinForms / .NET Framework 4.x 工程，不引入第三方运行时或 NuGet 依赖，保留校徽、门户协议、导航页面、主题、托盘、单实例、配置热加载、自动重连、网络诊断与看门狗。

v2.4.2 使用标准 Windows 安装程序交付，并内置版本检查与自动更新。

## 安装与升级

- 下载 `ZzuliAutoLogin-v2.4.2-Setup-x64.exe`，双击按中文向导安装；默认安装到当前用户目录 `%LOCALAPPDATA%\Programs\ZzuliAutoLogin`，无需管理员权限。
- 支持 Windows 10/11 x64；首次安装、覆盖升级、重新安装与通过“设置 → 应用”卸载。
- 安装向导“附加快捷方式”默认勾选创建桌面快捷方式（静默安装/自动更新也会创建）；开始菜单与桌面快捷方式在卸载时一并删除。
- 用户数据保留在 `%APPDATA%\ZzuliAutoLogin`，与安装目录分离；升级、重装和卸载默认保留配置、DPAPI 加密凭据、日志及偏好。
- 安装和卸载会协调退出主程序、清除看门狗计划任务与旧自启项，再写入新的自启路径。
- 原便携版用户：先退出正在运行的旧版，直接运行安装程序即可。安装程序会结束旧便携进程，将原 `HKCU\Run` 自启项和看门狗任务改到安装目录；配置仍位于 `%APPDATA%\ZzuliAutoLogin`，无需重新录入账号。安装完成后可自行删除旧便携目录，避免误启动。
- 需要回退旧便携版时，请先退出新版并重新安装旧版；旧版不识别加密密码字段，可能需要重新录入账号。

## 自动更新

“高级设置 → 版本更新”显示当前版本，提供“检查更新”以及两个持久化开关：

- **自动检查更新**（默认开启）：启动后后台检查 GitHub 最新正式 Release；GitHub API 限流或不可用时自动回退到 Release Atom 源（直连及国内镜像）。安装包下载前会对 GitHub 直连和 `gh-proxy.org`、`ghfile.geekertao.top`、`github-proxy.lixxing.top`、`ghm.078465.xyz`、`tvv.tw`、`gh-proxy.com` 并行测速并优先选择最快可用源，慢源自动切换；SHA256 优先以 GitHub 官方校验文件为准。
- **自动安装更新**（默认关闭）：发现新版本后自动下载、校验并静默安装。

账号与网络页已保存的密码默认以小黑点显示且“显示”按钮禁用；点击密码输入框后清空并启用“显示”按钮，输入新密码后才可切换显示/隐藏；未输入内容就离开焦点时恢复原保存的小黑点并再次禁用按钮，保存新密码后同样重新锁定；点击“放弃”会重置未保存的密码草稿。

更新流程：比较语义化版本（忽略预发布版本和草稿）→ 下载官方 `ZzuliAutoLogin-vX.Y.Z-Setup-x64.exe` → 校验 SHA256、安装包版本戳与文件头 → 启动临时目录中的轻量更新程序 `ZzuliUpdater.exe` → 通过 `update.lock` 协调结束主程序、守护线程与看门狗 → 等待旧进程退出 → 静默安装 → 校验安装版本并启动新版 → 清理临时文件。安装失败或新版启动失败时恢复备份的旧主程序并重新启动旧版。更新程序仅在更新时运行，不常驻后台。

SHA256 用于完整性校验，不能替代可信数字签名。当前版本未使用代码签名证书，Windows 可能显示未知发布者提示；程序不会绕过系统安全机制。

## 开发、构建与测试

在 Windows 上使用仓库根目录脚本（PowerShell 7 或 Windows PowerShell 5.1 均可）：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\test.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build-installer.ps1
```

- `VERSION` 是唯一版本号来源；`build.ps1` 生成临时版本信息并编译 `ZzuliAutoLogin.exe` 与更新器 `ZzuliUpdater.exe`，使用 `/warn:4 /warnaserror+ /platform:x64`，先编译到临时文件并校验版本戳后原子替换。
- `build-installer.ps1` 调用 Inno Setup 6 的 `ISCC.exe` 生成 `dist\ZzuliAutoLogin-v{version}-Setup-x64.exe` 与 `dist\SHA256SUMS.txt`；可用环境变量 `ISCC` 指定编译器路径，未指定时自动查找常见安装位置。
- `test.ps1` 编译并运行离线自测（`tests/SmokeTests.cs`）以及独立更新器集成测试（`tests/UpdateFlowTests.ps1`）。
- Windows 安装/升级/迁移/卸载/真实更新器端到端测试见 `tests/InstallerTests.ps1`；测试会备份并恢复真实 `%APPDATA%\ZzuliAutoLogin`、自启项和计划任务，运行前请关闭正在使用的主程序。
- 真实校园网认证、有线无线切换依赖校园网络环境，不在自动化测试范围内。

## 目录结构

- `src/`：主程序核心源码（配置、认证、守护、UI、更新客户端），`UpdaterProgram.cs` 为独立更新器入口，`UpdateLock.cs` 由主程序与更新器共享
- `installer/setup.iss`、`installer/ChineseSimplified.isl`：Inno Setup 安装脚本与简体中文语言文件
- `assets/`：校徽源资源
- `tests/`：离线自测、更新器集成测试、安装器实测脚本与配置测试夹具
- `.github/workflows/ci.yml`：分支与 PR 的编译、自测、安装包构建校验（不发布）
- `.github/workflows/release.yml`：仅 `vX.Y.Z` 正式标签触发，严格校验版本、测试、构建、校验资产并创建 Release；不覆盖已有 Release
- `README.md`、`CHANGELOG.md`、`TEST-REPORT.md`、`UI-DESIGN.md`：使用、变更、实测记录与界面约定

## 发布（维护者）

1. 更新 `VERSION` 与 `CHANGELOG.md` 顶部 `# vX.Y.Z` 小节并提交。
2. 推送与 `VERSION` 一致的正式标签，例如 `v2.4.2`；工作流会运行自测、编译两个 exe、校验版本戳、构建安装包与 `SHA256SUMS.txt`，并创建 Release。
3. 若同版本 Release 已存在，工作流会失败而不是覆盖附件；需要修改时请提升版本号并推送新标签。

配置、DPAPI 失败处理与诊断说明：

- 配置与日志目录为 `%APPDATA%\ZzuliAutoLogin`。密码使用 Windows DPAPI CurrentUser 加密保存为 `passwordProtected`，新配置不写明文 `password`。
- 主配置无法读取/解密时尝试 `.bak`，并在重写前将不可读原文件保留为 `config.json.unreadable`；两份均不可解密时记录日志并进入空白配置，不回退旧明文字段。
- 进入网络诊断页时，首次进入、无结果或距上次测试超过 180 秒会自动执行完整诊断；180 秒内直接显示已有结果。网络从非在线恢复为在线时后台自动诊断一次；页面底部“上次测试”每 2 秒刷新。
