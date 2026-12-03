# HOYORedirectX

> 非官方工具，与任何游戏官方或第三方辅助工具项目均无隶属或授权关系。

在官方启动器里点「开始游戏」时，按你设好的顺序自动打开配套工具再进入游戏，也可以在主界面直接跳过启动器一键启动。

内置支持 **原神**、**崩坏：星穹铁道**、**绝区零**，也支持自行添加其他 PC 游戏。开关打开一次即长期有效，平时不需要一直开着主窗口。

> 不修改游戏文件，不注入进程，不读写游戏内存，不代理账号登录。

## 主要功能

- **多游戏与自定义游戏**：内置三款常用游戏并支持添加任意本地 `.exe` 游戏；每个游戏单独保存路径、接管状态和多套情景预设。
- **情景预设**：同一款游戏可保存多套启动方案（支持新建、重命名、复制、删除），随时下拉切换。
- **启动工具列表**：支持按「游戏前 / 游戏后」顺序运行多个本地程序、脚本（`.exe` / `.bat` / `.cmd` / `.lnk` / `.ps1`）或协议 URI；支持按住卡片上下拖动改顺序、单行开关、延迟启动、窗口方式（默认 / 最小化 / 隐藏）、游戏退出后自动关闭工具、行内试运行、打开所在目录以及文件缺失提示。
- **一键识别与免注册表模式**：按当前选中游戏扫描常见工具（支持在 `config.json` 中通过 `CustomToolRules` 扩展）；支持直接「立即启动」或生成桌面免注册表快捷方式（`stubw.exe --shortcut`）。
- **状态与安全机制**：支持顶部「暂停/恢复全部接管」、系统托盘右键快速切换游戏/预设/接管状态、关闭按钮行为选择（每次询问 / 最小化到托盘 / 直接退出）、10 分钟外源启动自动让路、启动历史记录、系统自检与脱敏诊断导出、带 `SHA256SUMS.txt` 校验的更新检查。
- **轻量原生外壳 (`stubw.exe`)**：基于 `.NET 10 NativeAOT` 编译为独立原生程序，带跨进程注册表互斥锁、防递归保护和异常崩溃自动恢复。

## 命令行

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

## 本地构建与测试

需要 Windows x64、[.NET 10 SDK](https://dotnet.microsoft.com/) 及 Visual Studio C++ 生成工具（用于 NativeAOT 编译 `stubw.exe`）：

```powershell
# 全量编译、运行 xUnit v3 单元测试并打包 dist/
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-all.ps1

# 如需打包独立版（不依赖目标机安装 .NET 10 Desktop Runtime）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-all.ps1 -SelfContained

# 沙盒端到端测试（不修改系统注册表）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\e2e-stub.ps1
```

## 发版流程

推送形如 `v2.1.0` 的 Git Tag 后，`.github/workflows/release.yml` 会自动执行全量构建、单元测试、沙盒 E2E 测试，并创建 GitHub Release 上传 `HOYORedirectX-Setup.exe`、`Uninstall.exe`、`payload.zip` 与 `SHA256SUMS.txt`。

## 许可

代码采用 [MIT](LICENSE) 许可。
