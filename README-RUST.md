# 豫见校园网 · Rust 实验版（v3.0.0，已归档）

这是 ZzuliAutoLogin 的 Rust 重写实验版本，代码保留在 `rust-v3` 分支的 `rust/` 目录，供参考与存档。

> 结论：Rust 版功能与 C# 版对齐，但内存占用明显更高（实测工作集约 170 MB、私有内存约 90 MB；C# 版约 30–55 MB），目前没有体现出足够优势，因此官方继续使用 C# 版（v2.1.0）。

## 已实现
- 登录向导、概览、账号与网络、通知、网络诊断、高级设置
- 有线 / WiFi / 自动（优先有线）认证，夜间禁网 15 分钟重试，时段恢复自动重连
- 托盘图标与状态通知、状态变化才提醒、通知冷却
- 开机自启 + 计划任务看门狗、单实例、关闭到托盘、退出并停止所有服务
- 明暗 / 跟随系统主题，配置热加载

## 构建

Windows 上安装 Rust stable 后：

```powershell
cd rust
cargo build --release
```

产物：`rust/target/release/ZzuliAutoLogin.exe`。

## 运行数据
- 配置、日志、状态文件位于 `%APPDATA%\ZzuliAutoLogin`，与 C# 版配置兼容。
- 本版仅作归档，不建议日常使用；请使用 C# v2.1.0 正式版。