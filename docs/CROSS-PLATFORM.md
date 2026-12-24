# 跨平台 Avalonia 版

> 文档导航：[README](../README.md) · [接入手册](ONBOARDING.md) · [设计](DESIGN.md) · [自动化](AUTOMATION.md)

Launcher Hub 正在从 Windows 专用的 .NET Framework 4.8 WinForms 界面，迁移到一套共享核心 + Avalonia 跨平台界面的结构。原有 Windows 版（`build.ps1` 生成的 `bin\hub.exe`、`bin\hub-cli.exe` 和安装包）继续保留，迁移期间两套实现并存。

## 当前定位

- 共享核心：`src\LauncherHub.Core`（纯 .NET 10，不依赖任何界面或平台 API）。
- 平台抽象：`src\LauncherHub.Platform`（接口）与 `src\LauncherHub.Platform.Desktop`（Windows / Linux / macOS 实现）。
- 跨平台界面：`src\LauncherHub.App`（Avalonia 12 + FluentAvaloniaUI + CommunityToolkit.Mvvm）。
- 跨平台命令行：`src\LauncherHub.Cli`。
- 回归测试：`tests\LauncherHub.Core.Tests`、`tests\LauncherHub.App.Tests`。

这是增量迁移：旧版 `src\Core`、`src\App`、`src\Cli` 保留为经典版回退。Windows 安装包由现有发布流水线同时内嵌经典 payload 与自包含 Avalonia payload，默认启动 Avalonia 界面，并在开始菜单保留经典版入口。

## 已实现的能力

| 模块 | 状态 |
| --- | --- |
| 应用清单读取/校验/编辑/保存（保留未知字段） | 共享核心支持 |
| 应用搜索、筛选、分组、详情与实时日志（含拖选/一键复制） | Avalonia 界面支持 |
| 启动、停止、重启、批量启停（依赖顺序） | Avalonia 界面与 CLI 支持 |
| 快速状态探针（HTTP / TCP / 端口 / 进程身份） | 共享核心支持，界面自动刷新 |
| 自动化规则/场景/引擎 | 共享核心支持；界面可启用、暂停、运行、增删改规则与场景，内置引擎按 5 秒评估 |
| 开机自启（Windows Run 键 / Linux XDG autostart / macOS LaunchAgent） | 平台层支持，设置页可开关 |
| 托盘图标、关闭到托盘 | Avalonia 界面支持；退出时保存设置 |
| 版本更新检查 | 共享核心 + 设置页/托盘/侧栏提示；支持本地或远程 feed、缓存与间隔限制 |
| 一键自更新 | 设置页「立即更新并重启」：按当前平台下载发布包，校验 `SHA256SUMS.txt` / 文件摘要与 SHA-256，安全解压后替换 `app/` 与 `cli/`；失败回滚 |
| 应用运行日志 | `<data>\logs\launcher.log`，UTF-8、1MB 轮转；记录启动/退出、未处理异常、操作与保存失败，设置页可打开日志目录 |
| 启动参数 | `--autostart`、`--delay <秒>`、`--no-update`、`--page <页面>` |
| 拖拽/文件导入 | 主窗口支持把文件夹、`.lnk`、脚本、`.exe`、`.json` 拖入；`LauncherHub.Core.Registration` 推断清单，先弹出预览确认（可勾选/覆盖）再写入；应用页「导入」按钮提供文件选择；CLI `register` / `import` 支持 `--dry-run`、`--overwrite` |
| 异常防护 | 界面线程未处理异常、启动/托盘/对话框异步操作失败写入 `<data>\logs\launcher.log`，避免静默退出 |
| CLI | `version`、`list`、`validate`、`status`、`start`、`stop`、`restart`、`register`、`automation ...`、`update check|status` |

当前版本尚未提供：独立后台守护进程（自动化引擎目前运行在界面应用内）、macOS 应用包与 Linux 安装包（Windows 安装器已内嵌自包含 Avalonia）、自动桌面/目录扫描与脚手架、脚本规范检查（lint）、依赖编排的完整图形化编辑。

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

## 一键自更新

应用从发布包运行时，界面位于 `<install>\app`，命令行位于 `<install>\cli`。启动检查或每 6 小时后台检查发现新版本时，默认会自动走完整更新流程（可在设置页关闭「发现新版本后静默下载并自动安装」，或手动点击「立即更新并重启」）：

1. 更新核心只接受当前平台对应的发布资产：`launcher-hub-<版本>-avalonia-<RID>.zip`（例如 `win-x64`），并从同一 Release 的 `SHA256SUMS.txt`（或资产摘要）取得期望值。
2. 下载到 `<install>\.launcher-hub-update\staging\<版本>-<id>`，校验 SHA-256；SHA 或大小不匹配会删除暂存并中止。校验通过后安全解压（拒绝目录穿越、符号链接、超量条目与体积），并确认 `app/` 与 `cli/` 及平台入口文件齐全。
3. 界面收到「开始更新」后启动更新助手并退出。助手等待当前进程结束（最多 90 秒），先停止安装目录内残留进程，再把旧的 `app/`、`cli/` 移到同目录的备份，带重试地换入新目录，最后重新启动应用；任一步失败都会回滚备份并用旧版本重启。安装目录里旧的 `app.bak-*`、`cli.bak-*` 和更早助手遗留的备份目录会在应用启动时清理。
4. 更新过程写入 `<data>\logs\update.log`，应用操作本身仍记录在 `launcher.log`。
5. 更新源或更新包下载遇到网络限制时，可在设置页填写「更新代理」，或设置环境变量 `LAUNCHERHUB_UPDATE_PROXY`（优先于设置项）。支持 `http://`、`https://`、`socks5://` 地址及带用户名的代理地址；留空则跟随系统代理，loopback 本地更新源始终直连。
6. 除 HTTP/SOCKS 代理外，还支持「下载加速镜像」（gh-proxy.com 这类前缀代理），与更新代理相互独立、可同时启用。默认顺序为 `https://gh-proxy.com/`（主）→ `https://ghfast.top/`（备）→ 直连兜底：每次请求按顺序尝试，前一个失败（网络错误或非成功状态码）自动回退下一个，错误信息会列出已尝试的入口。镜像只改写 GitHub 域名（`github.com`、`www.github.com`、`raw.githubusercontent.com`、`gist.githubusercontent.com`、`codeload.github.com`），同域不回环，loopback 与 API 地址直连；`LAUNCHERHUB_UPDATE_TOKEN` 等令牌只发送给直连请求，不会经过镜像。可在设置页开关并多行编辑镜像列表（`name=url` 或 `{url}` 模板，`#` 注释，默认留空回退内置链），或用环境变量 `LAUNCHERHUB_UPDATE_MIRRORS` 覆盖（设为 `off`/`none`/`0` 关闭）；命令行对应 `hub-cli update check --mirror <地址>`（可多次）与 `--no-mirror`。

注意：

- 不要在开发目录、单目录便携运行或解压不完整的目录里点击自更新；这些布局会显示原因并禁用按钮，请手动用发布包覆盖。
- 当前平台尚无对应发布包、或发布缺少 `SHA256SUMS.txt`/资产摘要时，更新会拒绝安装并给出原因。
- token 仍通过 `LAUNCHERHUB_UPDATE_TOKEN` 提供。

## 迁移边界与后续方向

- Windows 安装器现在默认安装并启动 Avalonia 界面，同时保留经典版 `bin\hub.exe` 与 `(经典版)` 快捷方式作为回退；注册/拖拽导入已迁入 `LauncherHub.Core`，自动扫描/脚手架/lint 等部分经典版工具链功能尚未迁移到 Avalonia 界面，仍可通过经典版使用。
- 独立守护进程、跨平台打包（Windows 安装器/macOS 应用包/Linux 包）、完整 lint 与自动扫描将在后续迭代中补齐。
- 任何跨平台代码都应保持 `Core` 不引用界面库或 `System.Windows.Forms` 等 Windows 专用 API；平台差异放在 `LauncherHub.Platform.Desktop`。
