# Launcher Hub

Launcher Hub 是一个通用、轻量的启动器控制台。它用一份 JSON 清单描述本机的服务、脚本和桌面程序，在一个窗口里查看真实状态、启停项目、跟踪日志，并按时间段、进程、空闲状态或手动场景自动切换。

Windows 安装包默认安装基于 Avalonia 的跨平台界面（自包含 .NET 10 运行时，无需另装运行时），同时保留 .NET Framework 4.8 + WinForms 经典版作为回退；两套界面使用相同的清单格式与核心语义。跨平台版的构建方式和当前功能边界见 [跨平台 Avalonia 版](docs/CROSS-PLATFORM.md)。

它不重写项目脚本，也不绑定语言、框架或目录结构。任何能通过命令行启动的东西，只要说明「怎么启动、怎么停止、怎么判断状态」，就可以接进来。

![Launcher Hub 仪表盘](docs/shots/dashboard.png)

## 什么时候需要它

- **本地部署的项目太多**：同时运行着多个开源项目、自写脚本、后台服务和调试入口。与其记住一堆目录、终端和端口，不如在一个窗口里看清「谁在跑、占哪个端口、日志在哪」。
- **远程控制类应用按场景启停**：无人值守时自动启动远程控制软件，办公时段自动关闭，释放内存、减少打扰。用时间段、进程出现/消失或空闲触发，再配合自动停止开关即可。
- **自写脚本散落在各处**：开机任务、同步脚本、构建服务、临时工具各有一套启动方式。Hub 负责排好启动顺序、记录输出、在失败时给出原因，而不要求改写脚本。
- **桌面程序和入口需要统一管理**：IDE、聊天客户端、网页入口、一次性动作，都可以作为项目纳入同一份清单。

它面向单机、当前用户会话。它不是集群管理器、远程运维平台或多租户控制台。

## 它能做什么

| 能力 | 说明 |
| --- | --- |
| 声明式管理 | 每个项目一份 `apps\<id>.json`；可手写、在界面添加，或扫描已有脚本自动生成 |
| 以探针为准 | 状态由 HTTP、TCP、端口或进程身份判定；停止脚本返回后还会继续验证目标是否真的停止 |
| 启停与依赖 | 启动、停止、重启、批量启停、分组启停；`dependsOn` 只影响批量顺序和失败提示 |
| 日志 | 汇聚操作日志，详情页可实时跟踪项目日志文件 |
| 自动化 | 时间段保持、定时动作、进程出现/消失、空闲触发、开机规则和手动场景，由常驻进程收敛到期望状态 |
| 界面与托盘 | 仪表盘、搜索、分组、详情与日志、托盘常驻、开机自启 |
| 规范检查 | `lint` 检查清单、编码、交互输入、超时、状态 JSON 等；可确定的问题支持 `--fix` |
| 安装与升级 | 单文件安装包、便携包和卸载程序；升级保留 `apps\` 与 `state\`，卸载默认也保留数据 |
| 版本更新提醒 | 启动后在后台检查新版本，通过侧栏、托盘和设置页提示；经典版打开 Releases，Avalonia 发布包版可在设置页一键下载、校验并重启 |

## 快速开始

### 使用发布版

从 [Releases](https://github.com/xgs87762GH/launcher-hub/releases) 下载：

- `launcher-hub-<版本>-setup.exe`：安装到当前用户目录，默认启动 Avalonia 界面（内嵌自包含运行时），带卸载项、快捷方式和可选开机自启；开始菜单保留经典版入口；
- `launcher-hub-<版本>-portable.zip`：解压即用，启动 `bin\hub.exe`（经典版）；
- `launcher-hub-<版本>-avalonia-<RID>.zip`：跨平台 Avalonia 发布包（需要 .NET 10 运行时）。

安装和静默参数见 [安装与卸载](docs/INSTALL.md)。

### 从源码构建

需要 Windows 10/11、PowerShell 5.1+，以及 Visual Studio 2022 Build Tools（或完整 Visual Studio）中的 Roslyn `csc`。不需要 .NET SDK 或 NuGet，运行时使用系统自带的 .NET Framework 4.8。

```powershell
git clone https://github.com/xgs87762GH/launcher-hub.git
cd launcher-hub
.\build.ps1
.\bin\hub.exe
```

`build.ps1` 生成 `bin\hub.exe` 和 `bin\hub-cli.exe`；`.\build.ps1 -Target setup` 还会生成安装器。需要通过安装器默认安装 Avalonia 版时，先用 `tools\publish-avalonia.ps1 -Runtime win-x64 -SelfContained` 生成发布目录并压缩为 `build\avalonia-installer.zip`，再执行 `.\build.ps1 -Target setup -AvaloniaZip build\avalonia-installer.zip`。`csc` 不在默认位置时，用 `-Csc <路径>` 指定。

### 跨平台 Avalonia 版（默认安装界面）

需要 .NET 10 SDK：

```powershell
dotnet restore LauncherHub.slnx
dotnet build LauncherHub.slnx -c Release --no-restore
dotnet run --project src\LauncherHub.App\LauncherHub.App.csproj -c Release --no-restore
```

跨平台版与 Windows 版使用相同的 `apps\` 清单格式，数据目录可通过 `LAUNCHERHUB_HOME`、`LAUNCHERHUB_APPS`、`LAUNCHERHUB_STATE` 指定。应用页支持把文件夹、快捷方式、脚本或清单拖入窗口，先预览识别结果再确认写入；也可以用应用页「导入」按钮或 CLI 的 `register` / `import` 命令。界面采用 Aurora 深空深色主题（默认深色，可切换跟随系统/浅色）：窗口宽度 ≤ 1180px 时左侧导航收起为图标轨，≤ 860px 时改为底部导航，应用页在窄屏下切换为列表⇄详情单栏。发布脚本 `tools\publish-avalonia.ps1` 可生成 Windows、Linux、macOS 产物，详见 [跨平台 Avalonia 版](docs/CROSS-PLATFORM.md)。

### 接入第一个项目

已有现成目录或脚本时，先注册，再运行 lint：

```powershell
.\bin\hub-cli.exe register D:\Projects\my-app
.\bin\hub-cli.exe lint my-app --run
```

没有现成脚本时，可以生成一个骨架项目：

```powershell
.\bin\hub-cli.exe new my-app --dir D:\Projects\my-app --port 8080 --start "python app.py"
```

`new` 会生成启动、停止、状态脚本和清单。只给目录和端口时，需要到生成目录的 `launcher.json` 里填写真正的启动命令。之后在界面点「扫描脚本」或刷新即可。完整步骤见 [接入手册](docs/ONBOARDING.md)。

## 核心概念

### 应用清单

一个项目对应 `apps\<id>.json`，由 [schema\app-manifest.schema.json](schema/app-manifest.schema.json) 约束。最小清单只需声明启动命令：

```json
{
  "schema": "launcher-hub/v1",
  "id": "my-app",
  "name": "我的项目",
  "run": { "start": "start.cmd" }
}
```

要让界面显示明确状态，清单还应声明以下任意一种：`health`（HTTP/TCP/端口）、`ports`、`expectProcess`。`action` 类型除外。没有状态输入时，Hub 会如实显示「未知」，不会用启动脚本的退出码猜测状态。

### 三种运行方式

`profile` 可以省略，Hub 会按清单结构推断；显式声明更清晰。

| profile | 典型对象 | 如何判定状态 | 脚本要求 |
| --- | --- | --- | --- |
| `service` | 常驻服务、Web 页面、数据库、虚拟机 | 启动后脱离控制台；状态由 `health`/`ports`/`expectProcess` 快速探针判定；停止后执行验证 | 必须有 `run.status`（LSC-070 检查）；建议同时提供 `run.stop` |
| `process` | IDE、聊天客户端、下载器等桌面程序 | 按进程名及路径/命令行识别；停止时优先调用 `run.stop`，缺失时终止清单目录下匹配的进程树 | 需要 `expectProcess`；`run.stop` 可选 |
| `action` | 打开页面、打开菜单、双开程序 | 只负责拉起、不追踪长期状态；有探针时仍按探针显示 | 必须有 `run.start` |

省略 `profile` 时，声明了 `run.status` 或 `ports`/`health` 按 `service`；否则有 `expectProcess` 按 `process`；其余按 `action`。

### 状态如何判定

日常刷新使用**快速探针**，不会每次刷新都执行脚本：

1. 有 HTTP `health` 时访问 URL，按 2xx/3xx（以及 401/403）判定存活；`expectStatus` 可以精确覆盖。
2. 有 TCP `health` 时检查连接；否则按 `ports` 检查本机端口。
3. 有 `expectProcess` 时核对进程名，并用 `expectPath`/`expectCommandLine` 过滤身份。
4. 端口通但页面失败等信息显示为「需要关注/降级」，不会笼统报成功。

`run.status` 是**深度检查**入口，只在 `status --deep`、`lint --run` 和界面「状态」按钮中使用。`run.statusJson` 为 `true` 时，Hub 会给状态命令追加 `-Json`，并解析状态 JSON 与退出码；它不替代快速探针。

## 日常使用

![应用页](docs/shots/apps.png)

- **启动、停止、重启**：选中项目后在详情页操作，或使用工具栏的「全部启动 / 全部停止」。列表支持分组启停。
- **编辑**：详情页「编辑」可以修改名称、分组、脚本命令、Shell、参数与环境变量、工作目录、端口/入口/健康检查及自动化权限。保存只写清单，不会重启正在运行的应用；下次启动/停止时生效。
- **搜索**：按名称、ID 或分组筛选。
- **状态与深查**：列表显示快速探针结果；详情页「状态」执行一次深度状态脚本。
- **日志**：详情页查看日志文件尾部并跟随新行，错误、警告、成功与链接按颜色区分；日志文字可直接拖选后用 `Ctrl+C` 复制，也可点「复制」一键复制当前显示的全部日志；Hub 的操作日志记录启动、停止、失败原因和耗时。
- **托盘**：关闭窗口后可以常驻托盘；托盘菜单提供显示、全部启动、全部停止、设置和退出。
- **设置**：外观、窗口与操作、监控、启动、高级、更新和关于；设置写入 `state\settings.json`。界面优先使用系统已安装的 Noto Sans SC、HarmonyOS Sans SC、MiSans 等字体，缺失时回退到 Microsoft YaHei UI / Segoe UI。

快捷键：

| 快捷键 | 动作 |
| --- | --- |
| `F5` | 刷新所有状态 |
| `F1` | 打开帮助 |
| `Ctrl+F` | 聚焦搜索框 |
| `↑` / `↓` | 在列表中移动选择 |
| `Enter` | 启动选中项目 |
| `Ctrl+Enter` | 停止选中项目 |

### 版本更新提醒

启动后 Hub 会在后台查询最新正式版，默认每 12 小时最多检查一次；启动后每 6 小时还会进行一次后台检查。发现新版本时，侧栏出现「发现新版」角标，托盘气泡提示一次，设置页「更新」区域显示版本号和发布说明摘要，点击可打开 Release 页面。Avalonia 版从 Release 发布包解压安装（`app\` 与 `cli\` 同级）时，设置页提供「立即更新并重启」，并且「发现新版本后静默下载并自动安装」默认开启：启动或后台检查发现新版本时会自动下载当前平台的 zip、校验 `SHA256SUMS.txt` 与 SHA-256、安全解压替换并重启，失败自动回滚；关闭该开关后仍可手动点击「立即更新并重启」。详见 [跨平台说明](docs/CROSS-PLATFORM.md#一键自更新)。

- 在设置页可以关闭「启动时检查更新」「发现新版本时通知」或「发现新版本后静默下载并自动安装」。
- 更新源被墙时可在设置页填写「更新代理」（`http://`、`https://`、`socks5://`），或设置环境变量 `LAUNCHERHUB_UPDATE_PROXY`（优先于设置项）。
- GitHub 下载慢时默认启用「下载加速镜像」：按设置页列表顺序依次尝试 `https://gh-proxy.com/`、`https://ghfast.top/`，全部失败后回退直连；可自定义每行一个镜像（`https://前缀/`、`name=url` 或含 `{url}` 的模板，`#` 注释），或设置 `LAUNCHERHUB_UPDATE_MIRRORS`（`off` 禁用，优先于设置项）。镜像只改写 GitHub 地址，只读令牌只发送给直连请求。
- `hub-cli update check [--proxy <地址>] [--mirror <地址>]... [--no-mirror]` 立即检查，默认使用内置镜像；`hub-cli update status [--json]` 读取缓存。
- `hub-cli update token <令牌>` 保存可选的只读 GitHub 令牌（`update token clear` 清除），也可以设置环境变量 `LAUNCHERHUB_UPDATE_TOKEN`。
- 自定义更新源可设置 `update.feed` 或 `LAUNCHERHUB_UPDATE_URL`。支持自托管 JSON：`{"version":"0.17.0","url":"https://...","notes":"..."}`，也兼容 GitHub Release API 的 `tag_name`/`html_url`/`body`。

## 自动化

自动化不是「到点执行一条命令」，而是声明**期望状态**，由独立守护进程持续收敛：窗口内保持运行、离开时按规则停止或保持；进程出现或消失、空闲达到阈值、固定时刻执行一次。多条规则同时命中同一目标时优先级高的胜出，同优先级停止优先；动作受总开关、单条启用、空闲守卫、启动来源和失败退避约束。

![自动化规则](docs/shots/automation.png)

| 触发器 | 说明 |
| --- | --- |
| `window` | 按星期和时间段保持状态；跨午夜窗口归属开始日 |
| `clock` | 在某天的某个时刻执行一次；中途启动不回放过去时刻 |
| `process` | 进程出现或消失时触发 |
| `idle` | 用户连续空闲达到 N 分钟后触发 |
| `boot` | 每次 Windows 启动后引擎首次启动时执行一次；旧启动清单首次生成配置时迁入 |
| `manual` | 不自动触发，只能从界面或命令行运行 |
| 手动场景 | 一次执行一组目标状态；与规则相互独立 |

自动停止默认是关闭的：只有清单声明 `"automation": { "allowAutoStop": true }` 的项目才允许被自动规则停止；自动规则默认只停止由自动化启动的实例。手动场景由用户直接触发，不受这两个应用侧开关限制。完整的触发器语义、字段、失败退避和守护进程行为见 [自动化调度](docs/AUTOMATION.md)。

![新建规则](docs/shots/rule-dialog.png)

## 脚本契约速览

接入前请阅读 [脚本规范](docs/SCRIPT-SPEC.md)。最重要的约定：

- **只做一件事**：`start` 启动（已运行返回 0），`stop` 停止（已停止返回 0），`status` 只探测不产生副作用，`restart` 重启。
- **status**：声明 `statusJson: true` 时，Hub 追加 `-Json`；该模式下 stdout 只输出一个 JSON 对象，退出码与 `state` 一致。
- **不等待输入**：脚本不能 `pause`、`set /p`、`Read-Host` 或等待交互确认。
- **编码**：`.ps1` 使用 UTF-8 with BOM（Hub 用系统自带的 Windows PowerShell 5.1 执行）；`.cmd` 使用 ASCII、CRLF、无 BOM。
- **时限**：同步执行的 `start`/`stop`/`restart` 受 `run.timeoutSeconds` 约束（默认 120 秒）；`service` 启动脚本脱离运行，Hub 最多等待 `min(超时, 30)` 秒用探针确认就绪，不会因等待超时杀掉服务。`status` 应在 10 秒内完成（超过 5 秒警告，超过 10 秒错误）。
- **路径**：不要假设当前目录；用脚本自身路径或清单的 `workingDirectory` 定位文件。
- **日志**：项目日志写到 `run.log` 指向的文件或目录；Hub 只读尾部，不负责轮转。
- **规范检查**：`hub-cli lint [id] [--run] [--fix] [--json]`；`--fix` 只修复能确定的编码/换行问题，改写前保留 `.lh-bak`。

## 命令行

`hub-cli` 是同一套操作的命令行入口。下文 `hub-cli` 指 `bin\hub-cli.exe`；安装目录根目录也有不进入全局 PATH 的 `hub-cli.cmd`。

```powershell
# 查看项目和状态
.\bin\hub-cli.exe list
.\bin\hub-cli.exe status my-app --deep
.\bin\hub-cli.exe validate
.\bin\hub-cli.exe lint my-app --run

# 启停与批量
.\bin\hub-cli.exe plan
.\bin\hub-cli.exe start my-app
.\bin\hub-cli.exe stop my-app
.\bin\hub-cli.exe restart my-app

# 注册与创建
.\bin\hub-cli.exe register D:\Projects\my-app --dry-run
.\bin\hub-cli.exe new my-app --dir D:\Projects\my-app --port 8080 --start "python app.py"

# 配置与诊断
.\bin\hub-cli.exe config list
.\bin\hub-cli.exe config set appearance.theme light
.\bin\hub-cli.exe doctor
.\bin\hub-cli.exe update check
```

规则和场景也可以在命令行维护：

```powershell
.\bin\hub-cli.exe rules add "工作日启动" --trigger window --days mon,tue,wed,thu,fri `
  --start 09:00 --end 19:00 --target my-app --desired running
.\bin\hub-cli.exe rules --help
.\bin\hub-cli.exe scenes add "开始工作" --target my-app=stopped --target other=running
.\bin\hub-cli.exe automation status --json
.\bin\hub-cli.exe automation pause 90
```

`rules add <名称>` 和 `scenes add <名称>` 的名称是位置参数，其余选项见 `--help`。规则默认创建为启用状态，可用 `--disabled` 先停用。`automation` 子命令管理守护进程、总开关和暂停；暂停参数必填，例如 `30m`、`90` 或 `HH:mm`。`hub-cli --help` 列出全部命令。

## 安装、数据与升级

安装器默认安装到 `%LOCALAPPDATA%\Programs\LauncherHub`，不写系统目录；会写入当前用户的卸载项、开始菜单快捷方式，以及可选的桌面快捷方式和开机自启。卸载默认保留 `apps\` 与 `state\`，只有显式 `/PURGE` 或界面勾选删除才会清除。静默参数和升级行为见 [安装与卸载](docs/INSTALL.md)。

![安装选项](docs/shots/install-options.png)

`<apps>` 默认是安装目录（或解压目录）下的 `apps\`，可用 `--apps` 或环境变量 `LAUNCHERHUB_APPS` 指定。`<state>` 默认是 `apps` 上级目录的 `state\`，也可以用 `LAUNCHERHUB_STATE` 指定。

| 内容 | 位置 |
| --- | --- |
| 应用清单 | `<apps>\<id>.json` |
| 全局设置 | `<state>\settings.json` |
| 更新缓存与令牌 | `<state>\update.json`、`<state>\update-token.dat`（DPAPI 加密，仅当前用户可解密） |
| 自动化规则与场景 | `<state>\automation.json` |
| 自动化守护进程状态 | `<state>\automation\status.json`（运行时快照） |
| 自动化日志 | `<state>\automation.log` |
| Hub 自身运行日志（经典版） | `%LOCALAPPDATA%\LauncherHub\hub.log`（轮转为 `hub.log.1`） |
| Hub 自身运行日志（Avalonia 版） | `<data>\logs\launcher.log`（轮转为 `launcher.log.1`；Windows 数据目录为 `%LOCALAPPDATA%\LauncherHub`） |
| 项目日志 | 由清单的 `run.log` 决定；Hub 不移动项目原生日志 |

除 `hub.log` 外，以上路径都随安装目录或 `--apps`/`LAUNCHERHUB_STATE` 走；Avalonia 版的 `<data>` 可由 `LAUNCHERHUB_HOME` 或平台数据目录决定，详见[跨平台 Avalonia 版](docs/CROSS-PLATFORM.md)。清单、设置和自动化配置都使用「先写临时文件、再替换」的原子写入。需要清理自动化运行时文件时，先停止守护进程，不要只删除 `daemon.pid` 或 `status.json`。

安装新版到同一个目录会替换程序文件，保留 `apps\` 和 `state\`；安装到新目录时，向导可以迁移旧目录的应用清单和状态。升级完成后先运行 `hub-cli validate` 并刷新界面确认，再删除旧目录。

## 文档

| 文档 | 适合什么时候看 |
| --- | --- |
| [接入手册](docs/ONBOARDING.md) | 第一次接入现有脚本或新项目；照着步骤做 |
| [脚本规范](docs/SCRIPT-SPEC.md) | 编写/改造脚本、排查 lint 错误；接口契约 |
| [自动化调度](docs/AUTOMATION.md) | 配置规则、场景、守护进程和触发器 |
| [安装与卸载](docs/INSTALL.md) | 图形安装、静默参数、升级、卸载与数据保留 |
| [架构设计](docs/DESIGN.md) | 了解分层、探针、进程模型、自动化和界面实现 |
| [跨平台 Avalonia 版](docs/CROSS-PLATFORM.md) | 跨平台版的构建、发布、已实现功能与当前边界 |
| [需求说明](docs/REQUIREMENTS.md) | 想确认产品边界、功能与非功能要求 |
| [测试与验证](docs/VERIFICATION.md) | 如何运行测试、覆盖范围、报告问题 |
| [脚本合规示例](docs/COMPLIANCE.md) | 查看 lint 报告格式与规则目录 |
| [变更记录](docs/CHANGELOG.md) | 每个版本的面向用户变化 |
| [发布流程](docs/RELEASING.md) / [代码签名](docs/SIGNING.md) | 维护者发版、签名与校验 |
| [发布说明模板](docs/RELEASE_NOTES.md) | Release 正文模板 |

文档分工：`SCRIPT-SPEC.md` 是脚本接口契约，`REQUIREMENTS.md` 是对外行为，`DESIGN.md` 是实现设计，`VERIFICATION.md` 说明测试方法；有冲突时以脚本契约和需求为准。

## 开发与测试

经典版不需要 `.sln` 或 NuGet：`build.ps1` 直接调用 Roslyn `csc` 编译各个 exe。跨平台 Avalonia 版使用 `LauncherHub.slnx`、.NET 10 SDK 与 NuGet（镜像与还原方式见 [跨平台 Avalonia 版](docs/CROSS-PLATFORM.md)）。

```text
src\Core    清单、设置、状态探针、进程执行、自动化和日志
src\Cli     命令行宿主：validate/lint/status/register/规则与场景
src\App     WinForms 界面、仪表盘与更新提醒
src\Setup   单文件安装器与卸载程序
src\LauncherHub.*  跨平台 Avalonia 版：Core、Platform、Platform.Desktop、App、Cli
schema\     应用清单 JSON Schema
tests\      冒烟、安装器、仪表盘、界面控件、日志、应用编辑器、更新源、发布脚本与 .NET 测试项目
tools\      构建辅助、图标、截图、签名、发布脚本与跨平台发布脚本
docs\       契约、操作、设计、跨平台说明和验证文档
```

常用测试：

```powershell
.\build.ps1
.\bin\hub-cli.exe automation selftest
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\smoke.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\dashboard.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\ui.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\log.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\editor.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\update.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\installer.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\release.ps1

# 跨平台 Avalonia 版
dotnet test tests\LauncherHub.Core.Tests\LauncherHub.Core.Tests.csproj -c Release --no-restore
dotnet test tests\LauncherHub.App.Tests\LauncherHub.App.Tests.csproj -c Release --no-restore
```

- 这些测试都可在本地运行，通过时退出码为 0；
- `tests\ui.ps1` 会启动界面与真实窗口消息；`tests\editor.ps1` 在真实窗口中验证应用编辑器、脚本路径识别与端口联动；`tests\update.ps1` 用本机临时 HTTP 服务验证版本比较、更新源格式、缓存与令牌加密，不访问外网；`tests\installer.ps1` 使用测试应用标识和临时目录，不改动真实安装；
- GitHub Actions 在 `windows-latest` 上执行构建和回归测试，标签 `v*` 触发发布流程。

详细说明见 [测试与验证](docs/VERIFICATION.md)。

## 设计约束

- **自包含**：经典版界面和安装器都是纯 WinForms 自绘，不依赖浏览器、WebView 或第三方 UI 库；安装器在单个 exe 内嵌 payload。跨平台 Avalonia 版共享纯 .NET Core 与平台抽象层，界面使用 Avalonia 12 + FluentAvaloniaUI，并按 RID 发布独立包。
- **字体随系统选择**：优先使用已安装的 Noto Sans SC、HarmonyOS Sans SC、MiSans 或阿里巴巴普惠体，缺失时回退到 Microsoft YaHei UI / Segoe UI，不打包字体文件。
- **单一事实来源**：清单在 `apps\`，设置在 `state\settings.json`，自动化的启停、规则与场景只在 `state\automation.json`。
- **不托管进程**：Hub 不把子进程句柄当作长期状态；它通过探针和进程身份判断状态，因此重启 Hub 后仍可接管已有服务。
- **文档与实现一起演进**：契约变化必须同步 [脚本规范](docs/SCRIPT-SPEC.md)，用户可见变化记录到 [变更记录](docs/CHANGELOG.md)。
