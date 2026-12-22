# HOYORedirectX 工程质量规范与平台兼容性矩阵

> 本项目遵循统一软件工程护栏（B 级公开桌面项目 + C 级高风险触发：注册表钩子、国内镜像自更新、系统开机自启生命周期）。

## 1. 平台兼容性矩阵

| 维度 | 要求 / 说明 |
| :--- | :--- |
| **最低支持系统** | Windows 10 1903 (x64) |
| **主测系统** | Windows 11 23H2 / 24H2 (x64, 100%–200% DPI 缩放) |
| **运行时** | 框架依赖版需 `.NET 10 Desktop Runtime (x64)`；`stubw.exe` 为 NativeAOT 独立原生程序，零运行时依赖 |
| **权限模型** | 主程序与安装/卸载程序需要管理员权限（写 HKLM IFEO 与 Task Scheduler）；`stubw.exe` 继承调用方权限并自动适配 |
| **不支持环境** | ARM64 / Windows 7 / 8.1 / x86（32 位） |

## 2. 四把质量锁

1. **本地卫生锁**：`python scripts/check_hygiene.py`（通过 `python scripts/install_hooks.py` 绑定到 Git `pre-commit`），拦截密钥/本机路径、`Directory.Build.props` ↔ `AppInfo.cs` 版本漂移、单文件行数膨胀与产物超预算。
2. **静态与编译锁**：`Directory.Build.props` 全局开启 `TreatWarningsAsErrors=true` 与 `AnalysisLevel=latest-recommended`；`HOYORedirectX.Core` 开启 `IsAotCompatible=true`。
3. **云端 CI 锁**：`.github/workflows/ci.yml` 按「卫生门禁 → 构建/xUnit v3/打包/体积预算 → 沙盒 E2E」三阶段执行，任一阶段失败即阻断。
4. **人类视觉与发版验收锁**：UI 改动须逐张读图核验浅/深双主题渲染结果；发版须附 64 位小写 `SHA256SUMS.txt` 与实测证据。

## 3. 常用本地门禁命令

```powershell
# 1. 仓库卫生与产物预算检查
python scripts/check_hygiene.py --check-artifacts

# 2. 全量编译 + xUnit v3 单元测试 + NativeAOT/Setup 打包
powershell -NoProfile -ExecutionPolicy Bypass -File tools/build-all.ps1

# 3. 沙盒端到端回归（不修改系统注册表）
powershell -NoProfile -ExecutionPolicy Bypass -File tools/e2e-stub.ps1
```
