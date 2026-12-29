# MegaModern

[![CI](https://github.com/Ice-wilderness/MegaModern/actions/workflows/ci.yml/badge.svg)](https://github.com/Ice-wilderness/MegaModern/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Ice-wilderness/MegaModern)](https://github.com/Ice-wilderness/MegaModern/releases)
![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6)
![.NET 10](https://img.shields.io/badge/.NET-10%20WPF-512BD4)
[![License: MITNC-1.1](https://img.shields.io/badge/License-MITNC--1.1-red.svg)](https://github.com/the-shop/mitnc/blob/v1.1/LICENSE)

面向 Windows 的现代中文 MEGA 公开分享下载管理器，基于 C# / .NET 10 / WPF 实现。

| 下载队列 | 媒体选片与视频预览 |
| :---: | :---: |
| ![下载队列](docs/screenshots/queue-dark.png) | ![媒体选片台](docs/screenshots/import-studio-dark.png) |

## 主要特性

- **现代桌面界面与流畅动效**：Windows 11 原生 Fluent / Mica 外观（低版本自动降级）与低开销合成层动效（自动遵循系统减少动画设置），支持深浅主题切换、60 秒平滑速度曲线、双层语义文件徽标、双击/全键盘快捷流、拖拽排序、右侧任务检查器与托盘后台运行。
- **批量导入与远程选片**：支持公开文件/文件夹链接、剪贴板感知与全窗口拖拽导入；内置三态目录树与条件筛选，支持通过本地 FFmpeg 低流量提取 6 帧视频截图（单视频上限 48 MiB）、胶片条悬停扫帧、16:9 分屏选片台与页内缩放灯箱。
- **高速传输与断点续传**：原生 AES-CTR 流式解密、多线程分块下载与全局限速，支持重启后无损续传。
- **完整性校验与自动修复**：支持分块 SHA-256 与 MEGA Meta-MAC 校验，校验失败时自动定位并从远端复核替换差异块。
- **配额感知与本地安全**：自动识别匿名限额并倒计时复查；队列分享密钥经 Windows DPAPI 加密存储，支持自动备份。
- **内置在线更新**：自动检测 GitHub Releases 新版本，下载后校验双重 SHA-256 并安全完成原地热替换与重启（失败自动回滚），无需手动覆盖文件。

## 下载使用

前往 [Releases](https://github.com/Ice-wilderness/MegaModern/releases) 下载 `MegaModern-<version>-win-x64.zip`，完整解压后运行 `MegaModern.exe` 即可（免安装、无需额外配置 .NET 运行时）。

详细功能与快捷键说明见 [使用说明.md](使用说明.md)。

## 从源码构建

环境要求：Windows x64、[.NET 10 SDK](https://dotnet.microsoft.com/)、[Node.js 22+](https://nodejs.org/)、已核实的 [Gyan FFmpeg 8.1 full build](third-party/FFmpeg.md)（打包 ZIP 另需 [7-Zip](https://www.7-zip.org/)）。

```powershell
# 构建 Release
.\build.ps1 -Target Build

# 构建并运行全部内核测试与桌面端 UI 回归验证
.\build.ps1 -Target Verify

# 打包 Windows x64 便携版与 SHA-256 校验文件
.\build.ps1 -Target Publish
```

> 可通过 `-FFmpegPath <path>` 手动指定 `ffmpeg.exe` 路径；FFmpeg 组件校验规则与许可说明见 [third-party/FFmpeg.md](third-party/FFmpeg.md)。

## 开源协议

本项目自编源码采用 [MIT + No Capture License (`MITNC-1.1`)](LICENSE)（上游：[the-shop/mitnc](https://github.com/the-shop/mitnc)）。其中的 `NC` 指 **No Capture** 而非非商业限制，普通个人与商业使用均完全自由。

随发布包分发的外部组件 `FFmpeg` 遵循 **GPL v3**，未纳入本仓库源码，详见 [third-party/FFmpeg.md](third-party/FFmpeg.md)。
