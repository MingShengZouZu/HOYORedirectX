<div align="center">

<img src="docs/assets/logo.svg" alt="HOYORedirectX" width="84" height="84" />

# HOYORedirectX

**Windows 游戏启动重定向与配套工具顺序启动器**

[![Release](https://img.shields.io/github/v/release/MingShengZouZu/HOYORedirectX?style=flat-square&color=4F8EF7&label=Release)](https://github.com/MingShengZouZu/HOYORedirectX/releases)
[![CI](https://img.shields.io/github/actions/workflow/status/MingShengZouZu/HOYORedirectX/ci.yml?style=flat-square&label=CI)](https://github.com/MingShengZouZu/HOYORedirectX/actions/workflows/ci.yml)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-5B9AE8?style=flat-square)](https://github.com/MingShengZouZu/HOYORedirectX/releases)
[![.NET](https://img.shields.io/badge/.NET-10%20%2B%20NativeAOT-8B6CE8?style=flat-square)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/github/license/MingShengZouZu/HOYORedirectX?style=flat-square&color=3AA76D)](LICENSE)

[下载安装](#1-下载与安装) · [界面预览](#2-界面预览) · [主要功能](#3-主要功能) · [命令行](#4-命令行) · [本地构建](#5-本地构建与测试)

</div>

---

> **声明**：本项目为非官方工具，与任何游戏官方或第三方辅助项目均无隶属或授权关系。  
> 不修改游戏文件、不注入进程、不读写游戏内存、不代理账号登录。

在官方启动器里点「开始游戏」时，按你设好的顺序自动打开配套工具再进入游戏，也可以直接在主界面跳过启动器一键启动。内置支持 **原神**、**崩坏：星穹铁道**、**绝区零**，也支持自行添加其他 PC 游戏；开关打开一次即长期有效，平时不需要一直开着主窗口。

---

## 1. 下载与安装

前往 [**Releases 页面**](https://github.com/MingShengZouZu/HOYORedirectX/releases/latest) 下载：

- **`HOYORedirectX-Setup.exe`**：单文件安装包，安装后自动生成桌面/开始菜单快捷方式与卸载入口。
- **`payload.zip`**：绿色免安装压缩包，解压后直接运行 `HOYORedirectX.exe`。
- **`SHA256SUMS.txt`**：发行包 SHA-256 校验文件，软件内更新检查会自动核对。

> 运行依赖：Windows 10 / 11 (x64) 及 [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)（安装程序在缺少运行库时会自动提示）。

---

## 2. 界面预览

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/workspace-dark.png" alt="深色主题主界面" />
      <br /><sub>深色主题 · 主工作区与工具列表</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/workspace-light.png" alt="浅色主题主界面" />
      <br /><sub>浅色主题 · 多游戏切换与状态检测</sub>
    </td>
  </tr>
</table>

---

## 3. 主要功能

| 模块 | 说明 |
| --- | --- |
| **多游戏与自定义游戏** | 内置三款常用游戏，支持自行添加任意本地 `.exe` 游戏；每个游戏独立保存路径、接管状态和情景预设。 |
| **情景预设** | 同一款游戏可保存多套启动方案（支持新建、重命名、复制、删除），随时下拉切换。 |
| **启动工具列表** | 按「游戏前 / 游戏后」顺序运行多个本地程序、脚本（`.exe` / `.bat` / `.cmd` / `.lnk` / `.ps1`）或协议 URI；支持按住卡片上下拖动改顺序、单行启停、延迟启动、窗口方式（默认 / 最小化 / 隐藏）、游戏退出后自动关闭工具、行内试运行、打开所在目录及文件缺失提示。 |
| **一键识别与免注册表模式** | 按当前选中游戏扫描常见工具（可在 `config.json` 的 `CustomToolRules` 中扩展）；支持主界面「立即启动」或生成桌面免注册表快捷方式（`stubw.exe --shortcut`）。 |
| **托盘、安全与排障** | 支持顶部「暂停/恢复全部接管」、Fluent 风格系统托盘右键菜单、关闭按钮行为选择（每次询问 / 最小化到托盘 / 直接退出）、10 分钟外源启动自动让路、启动历史记录、系统自检与脱敏诊断导出。 |
| **原生外壳 (`stubw.exe`)** | 基于 `.NET 10 NativeAOT` 编译为独立原生程序，带跨进程注册表互斥锁、防递归保护与崩溃残留自愈。 |

---

## 4. 命令行

```bat
HOYORedirectX.exe --status
HOYORedirectX.exe --enable  [--game <id>]
HOYORedirectX.exe --disable [--game <id>]
HOYORedirectX.exe --profile <名称或ID> [--game <id>]
HOYORedirectX.exe --launch  [<id>] [--profile <名称或ID>]
HOYORedirectX.exe --set-target <id> <path> [--after] [--args <str>] [--mode auto|self|target]
HOYORedirectX.exe --export <file>
HOYORedirectX.exe --import <file>
HOYORedirectX.exe --version
```

内置游戏 ID：`hk4e_cn`（原神）、`hkrpg_cn`（崩坏：星穹铁道）、`nap_cn`（绝区零）。

---

## 5. 本地构建与测试

需要 Windows x64、[.NET 10 SDK](https://dotnet.microsoft.com/) 及 Visual Studio C++ 生成工具（用于 NativeAOT 编译 `stubw.exe`）：

```powershell
# 全量编译、运行 xUnit v3 单元测试并打包 dist/
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-all.ps1

# 打包独立运行版（无需目标机安装 .NET 10 Desktop Runtime）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-all.ps1 -SelfContained

# 沙盒端到端测试（不修改系统注册表）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\e2e-stub.ps1
```

---

## 6. 开源许可

本项目代码基于 [MIT License](LICENSE) 开源。
