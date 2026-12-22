# 跨平台 Avalonia 版

> 文档导航：[README](../README.md) · [接入手册](ONBOARDING.md) · [设计](DESIGN.md) · [自动化](AUTOMATION.md)

Launcher Hub 正在从 Windows 专用的 .NET Framework 4.8 WinForms 界面，迁移到一套共享核心 + Avalonia 跨平台界面的结构。原有 Windows 版（`build.ps1` 生成的 `bin\hub.exe`、`bin\hub-cli.exe` 和安装包）继续保留，迁移期间两套实现并存。

## 当前定位

- 共享核心：`src\LauncherHub.Core`（纯 .NET 10，不依赖任何界面或平台 API）。
- 平台抽象：`src\LauncherHub.Platform`（接口）与 `src\LauncherHub.Platform.Desktop`（Windows / Linux / macOS 实现）。
- 跨平台界面：`src\LauncherHub.App`（Avalonia 12 + FluentAvaloniaUI + CommunityToolkit.Mvvm）。
- 跨平台命令行：`src\LauncherHub.Cli`。
- 回归测试：`tests\LauncherHub.Core.Tests`、`tests\LauncherHub.App.Tests`。

这是增量迁移：旧版 `src\Core`、`src\App`、`src\Cli`、`src\Setup` 不受影响，Windows 安装包仍由 `build.ps1` 与现有发布流水线生成。

## 已实现的能力

| 模块 | 状态 |
| --- | --- |
| 应用清单读取/校验/编辑/保存（保留未知字段） | 共享核心支持 |
| 应用搜索、筛选、分组、详情与实时日志 | Avalonia 界面支持 |
| 启动、停止、重启、批量启停（依赖顺序） | Avalonia 界面与 CLI 支持 |
| 快速状态探针（HTTP / TCP / 端口 / 进程身份） | 共享核心支持，界面自动刷新 |
| 自动化规则/场景/引擎 | 共享核心支持；界面可启用、暂停、运行、增删改规则与场景，内置引擎按 5 秒评估 |
| 开机自启（Windows Run 键 / Linux XDG autostart / macOS LaunchAgent） | 平台层支持，设置页可开关 |
| 托盘图标、关闭到托盘 | Avalonia 界面支持；退出时保存设置 |
| 版本更新检查 | 共享核心 + 设置页/托盘/侧栏提示；支持本地或远程 feed、缓存与间隔限制 |
| 应用运行日志 | `<data>\logs\launcher.log`，UTF-8、1MB 轮转；记录启动/退出、未处理异常、操作与保存失败，设置页可打开日志目录 |
| 启动参数 | `--autostart`、`--delay <秒>`、`--no-update`、`--page <页面>` |
| CLI | `version`、`list`、`validate`、`status`、`start`、`stop`、`restart`、`automation ...`、`update check|status` |

当前版本尚未提供：独立后台守护进程（自动化引擎目前运行在界面应用内）、跨平台安装包与自动更新安装、应用扫描/注册/脚手架、脚本规范检查（lint）、依赖编排的完整图形化编辑。

## 环境要求

- .NET 10 SDK（推荐 10.0.100 或更高）。
- NuGet 可访问 `nuget.org`，或使用 `NuGet.Config` 中的镜像。若网络受限可先手动还原：

```powershell
dotnet restore LauncherHub.slnx --source https://mirrors.huaweicloud.com/repository/nuget/v3/index.json
```

## 构建与运行

```powershell
# 还原（网络可访问 nuget.org 时可直接 dotnet restore）
dotnet restore LauncherHub.slnx

# 构建并测试
dotnet build LauncherHub.slnx -c Release --no-restore
dotnet test tests\LauncherHub.Core.Tests\LauncherHub.Core.Tests.csproj -c Release --no-restore
dotnet test tests\LauncherHub.App.Tests\LauncherHub.App.Tests.csproj -c Release --no-restore

# 运行界面（可指定数据目录）
$env:LAUNCHERHUB_APPS = 'D:\demo\apps'
$env:LAUNCHERHUB_STATE = 'D:\demo\state'
dotnet run --project src\LauncherHub.App\LauncherHub.App.csproj -c Release --no-restore

# 运行命令行
dotnet run --project src\LauncherHub.Cli\LauncherHub.Cli.csproj -c Release --no-restore -- list
```

数据目录解析顺序：

- `LAUNCHERHUB_APPS` / `LAUNCHERHUB_STATE` 环境变量；
- 否则使用当前系统用户的数据目录（Windows `%LOCALAPPDATA%\LauncherHub`，Linux `$XDG_DATA_HOME/launcher-hub` 或 `~/.local/share/launcher-hub`，macOS `~/Library/Application Support/LauncherHub`）。
- 兼容已有环境时也可以设置 `LAUNCHERHUB_HOME` 指向包含 `apps` 与 `state` 的目录。
- 应用运行日志位于 `<data>\logs\launcher.log`（`LAUNCHERHUB_HOME` 指向的目录或上述平台数据目录）；日志写入串行、静默失败，不会因日志权限或磁盘错误影响启动与操作。

## 发布

使用 `tools\publish-avalonia.ps1` 发布框架依赖产物（目标机器需安装 .NET 10 运行时）：

```powershell
.\tools\publish-avalonia.ps1 -Runtime win-x64
.\tools\publish-avalonia.ps1 -Runtime linux-x64
.\tools\publish-avalonia.ps1 -Runtime osx-arm64
# 自包含（体积更大，不依赖目标机运行时）
.\tools\publish-avalonia.ps1 -Runtime linux-x64 -SelfContained
```

产物位于 `dist\launcher-hub-<版本>-avalonia-<RID>\`，界面在 `app\`，CLI 在 `cli\`。发布流水线会把 `win-x64`、`linux-x64` 与 `osx-arm64` 的框架依赖产物打成 `launcher-hub-<版本>-avalonia-<RID>.zip` 并随 GitHub Release 一起发布；解压后运行 `app\LauncherHub.exe`（Windows）或 `app/LauncherHub`（Linux/macOS），命令行在 `cli\launcher-hub.exe` / `cli/launcher-hub`。

## 迁移边界与后续方向

- 旧版 Windows 界面与安装器仍是当前正式交付路径；Avalonia 版在功能对齐前不会替换它们。
- 独立守护进程、跨平台打包（Windows 安装器/macOS 应用包/Linux 包）、更新包下载与静默更新、完整 lint 与注册推断将在后续迭代中补齐。
- 任何跨平台代码都应保持 `Core` 不引用界面库或 `System.Windows.Forms` 等 Windows 专用 API；平台差异放在 `LauncherHub.Platform.Desktop`。
