# Launcher Hub · 设计

> 文档导航：[README](../README.md) · [接入指南](ONBOARDING.md) · [脚本契约](SCRIPT-SPEC.md) · [自动化](AUTOMATION.md) · [需求](REQUIREMENTS.md) · [验证](VERIFICATION.md)

本文说明当前实现的结构、关键决策与取舍。历史版本细节按主题合并在这里，不按版本逐条追加。

## 1. 定位

Launcher Hub 是 Windows 桌面上的一组“启动器 + 状态面板”：把本地服务、脚本、桌面程序登记成项目，提供统一的一键启动/停止、状态探测、日志查看、开机自启和自动化规则。

边界：

- 不安装依赖、不修改项目源码、不托管服务进程。
- 不替代 Windows 服务管理器、Docker Desktop 或进程守护器。
- 不提供远程控制、Web 面板或云同步。

## 2. 技术栈与构建

- .NET Framework 4.8（系统自带运行时）+ WinForms 全自绘界面。
- 没有 NuGet 依赖，没有 `.csproj`；`build.ps1` 定位 Roslyn `csc.exe` 直接编译。
- 产物：
  - `bin\hub.exe`：GUI；同时提供隐藏的 `--automation-daemon` 入口。
  - `bin\hub-cli.exe`：命令行。
  - `bin\uninstall.exe` 与 `dist\launcher-hub-<版本>-setup.exe`：安装与卸载。
  - `dist\launcher-hub-<版本>-portable.zip`：便携包。
- 版本号唯一来源是 `src\Core\HubInfo.cs`，由构建脚本读取。

## 3. 分层与依赖方向

```text
src\Core    无界面依赖：清单、设置、探测、进程、日志、自动化、更新、安装契约
src\Cli     命令行入口，只调用 Core
src\App     WinForms 界面，只调用 Core
src\Setup   安装器独立 UI，引用 Core 的 HubInfo 等少量类型
```

Core 不引用 WinForms；CLI 与 GUI 共用同一套清单解析、状态探测、命令执行、自动化引擎和更新检查逻辑。安装器为了保持自包含，拥有自己的主题与控件层，不与 App 共享整套 UI 代码；这是刻意重复，避免安装器把主程序界面依赖一起带进去。

| 目录 | 职责 |
|---|---|
| `src\Core\Automation` | 规则模型、存储、调度引擎、守护进程运行时、CLI、自检 |
| `src\Core\ProcessRunner.cs` | 启动、停止、重启、状态命令，超时与输出采集 |
| `src\Core\StatusProbe.cs` | 快速探针与深度状态命令 |
| `src\Core\Manifest*.cs` | 清单读取、校验、保存、推断 |
| `src\Core\LogTailer.cs`、`HubLog.cs` | 增量日志、全局执行日志 |
| `src\Core\UpdateChecker.cs` | 更新源、版本比较、缓存与令牌 |
| `src\Core\AtomicFile.cs` | 统一原子写入文本文件 |
| `src\App` | 主窗体、仪表盘、应用页、自动化页、设置、对话框 |
| `src\Setup` | 安装/卸载向导、引擎、注册表与快捷方式 |

## 4. 清单与项目模型

每个项目对应一个 `apps\<id>.json`：

- 标识：`id`、`name`、`group`、`order`、描述、图标、主页。
- 运行：`profile`、`run.start/stop/restart/status/log/statusJson`、超时与工作目录。
- 状态：`health`（HTTP/TCP）、`ports`、`expectProcess`、`expectCommandLine`、`expectPath`。
- 策略：`singleton`、`elevated`、`automation.allowAutoStart/allowAutoStop/graceSeconds`。
- 依赖：`dependsOn`，用于启动/停止排序与循环依赖检查。

`profile` 决定规范合同与执行方式；`service` 需要 `run.status`，`process` 需要 `expectProcess`，`action` 只要求启动命令。清单严格校验：未知字段会报错，避免拼写错误被静默忽略。

## 5. 状态探测

快速探针的结果直接驱动界面状态，顺序是 HTTP → TCP → ports → expectProcess → 未知。HTTP 2xx/3xx/401/403 都说明服务在响应；需要匹配特定状态码时使用 `expectStatus`。

- 探针不读取系统代理；连接本机服务不会被代理拦截。
- 进程匹配优先按名称，可叠加命令行子串和可执行文件路径，降低同名进程与 PID 复用误判。
- `run.status` 不参与每次列表刷新，只用于深度检查，最长 60 秒。
- 端口可连接不等于业务可用；需要业务级判断时使用 HTTP 探针。

## 6. 命令执行

`ProcessRunner` 是命令执行的唯一入口：

- `service` 启动时先检查 `singleton`，再脱离启动，不因为等待超时而结束服务。
- `process` / `action` 启动后立即返回，不预先判断是否已运行。
- 停止脚本返回 0 不代表成功：对服务继续轮询探针，最长 20 秒，仍在运行则判失败。
- 超时会结束命令进程树；停止日志实时回传，失败原因写入结果和全局日志。
- 标准输出与错误输出单流上限 1 MB，只保留尾部，避免长时间运行的脚本耗尽内存。
- 所有命令必须有界返回；无界输出、无界等待的脚本属于不合规脚本。

## 7. 状态、设置与持久化

| 位置 | 内容 |
|---|---|
| `state\settings.json` | 界面、监控、启动、更新等设置 |
| `state\automation.json` | 自动化规则、场景、总开关、暂停时间 |
| `state\automation\status.json` | 守护进程快照，供界面与命令行读取 |
| `state\automation\daemon.pid` | 当前守护进程 PID |
| `state\automation\request.json`、`cancel.txt` | 命令与取消信令 |
| `state\automation.log` | 自动化事件 |
| `state\hub.log` | 执行记录，带轮转 |
| `state\update.json` | 最近一次更新检查结果与提醒记录 |
| `apps\<id>.json` | 项目清单 |

所有关键 JSON 通过 `AtomicFile` 写入：同目录唯一临时文件、落盘刷新、替换，失败时清理临时文件。这样界面、命令行、守护进程并发写入时不会看到半截文件。

内存边界：

- 进程输出、日志尾读都有上限，只保留需要展示的尾部。
- 图标与字母磁贴缓存有容量上限，超出后清空，避免长时间运行累积 GDI 对象。
- 主题切换时复用同尺寸字体；尺寸变化才重建，并释放旧字体。
- 窗口关闭时停止并释放计时器、退订系统事件。
- 自动化引擎在配置变更时清理已删除规则和目标的内部状态。

## 8. 界面

- 侧栏固定四个页面：仪表盘、应用、自动化、设置；支持窄窗口下的按钮换行与列表/详情宽度分配。
- 窗口初始尺寸会被限制在当前屏幕工作区内；对话框同样按工作区收缩，内容过长时滚动，而不是越出屏幕。
- 启动时读取 Windows 深色/浅色偏好，也可以手动跟随；主题、强调色、列表密度与字号即时生效。
- 应用页使用“列表 + 详情”；仪表盘提供概览与最近动态。
- 字体优先使用已安装的 Noto Sans SC，回退到微软雅黑、Segoe UI 等系统字体；不打包字体文件。
- 自定义控件全部自绘，不依赖 WebView 或第三方 UI 库。

## 9. 自动化

自动化采用“期望状态 + 触发器 + 收敛引擎”：

- 规则描述何时（窗口、时刻、进程出现/消失、空闲、开机首启、手动）对哪些目标施加什么状态（运行/停止）或动作。
- 守护进程独立于界面运行，单实例互斥体保证唯一；界面和 CLI 只负责配置、发送请求、读取状态快照。
- 5 秒评估一次；状态快照在动作时立即写入，无变化时按 10 秒心跳写入；界面默认接受 15 秒内的快照，仪表盘接受 30 秒。
- 冲突时优先级高者胜；同优先级停止优先；再按规则 id 排序。
- 自动启动/停止受清单权限约束；自动停止默认关闭。手动操作与手动场景不受自动权限限制。
- 失败按退避重试，连续失败达到上限暂停规则；这些计数保存在守护进程内存中，重启后重新计数。
- 部署边界：后台守护进程不执行交互式确认倒计时；需要人工确认的倒计时属于预留能力。

配置损坏时，存储层会报告问题并使用默认配置恢复；当前没有自动备份文件。需要保留历史配置时请自行版本管理 `state\automation.json`。详细字段见 [AUTOMATION.md](AUTOMATION.md)。

## 10. 依赖与批量操作

`DependencyPlanner` 根据 `dependsOn` 生成启动顺序与停止顺序；检测缺失依赖和循环依赖。无依赖的项目回到 `order` 排序。应用页的全部启动、分组操作和开机启动清单都使用同一规划器，保证顺序一致。

## 11. 安装、更新与发布

- 安装器是单文件 WinForms 程序，内部携带 payload；支持静默安装/卸载、自定义目录、保留数据与彻底卸载。
- 安装记录写入 `install.json` 与 HKCU 卸载项；升级保留 `apps` 与 `state`。
- 更新检查默认每 12 小时一次、缓存结果，不自动下载或安装。更新源可配置，支持 GitHub Release 与自定义 JSON；需要认证的私有源可使用环境变量或 DPAPI 加密保存的令牌。
- 发布通过 Git 标签触发 GitHub Actions：构建、全量回归、生成安装包与便携包、校验和，并创建 Release。发布流程不要求代码签名；是否签名由发布者决定。

## 12. 测试策略

| 层次 | 手段 |
|---|---|
| Core 逻辑 | 自动化自检、Core 探针程序、CLI 端到端 |
| CLI/脚本契约 | `tests\smoke.ps1` |
| 界面几何与控件 | `tests\dashboard.ps1`、`tests\ui.ps1` |
| 更新检查 | `tests\update.ps1`（本地 HTTP 源） |
| 安装器 | `tests\installer.ps1`（静默安装、升级、卸载） |
| 发布脚本 | `tests\release.ps1` |

测试使用夹具项目和临时目录，不依赖个人应用清单；界面截图由脚本生成，用于核对布局，不替代功能断言。

## 13. 已知取舍

- `MainForm.cs`、`AutomationEngine.cs`、`InstallerCore.cs` 仍然较大，后续可以按页面、评估阶段、安装步骤继续拆分。当前优先保持行为稳定，避免为拆文件引入跨类状态耦合。
- App 与 Setup 的 UI 层有相似代码；合并会破坏安装器自包含，因此保留。
- 界面自绘带来较高的样式自由度，也意味着需要自行处理 DPI、文本测量和可访问性；当前重点保证常用缩放与窄窗口下不截断文字。
- 自动化守护进程是单用户桌面级单实例，不面向多用户同时登录的服务端场景。
- 状态判定依赖探针和清单准确性；不承诺识别“端口在监听但业务已损坏”的情况，需要 HTTP/健康检查配合。

## 14. 扩展指引

- 新增状态类型：先改 `StatusProbe` 与清单校验，再补 schema、界面标签和测试。
- 新增设置项：改 `Settings` 的模型、规范化、读写键，再在设置页绑定；不要新建第二份同义配置。
- 新增自动化能力：模型、校验、引擎、CLI、界面、自检五处同步，并补 [AUTOMATION.md](AUTOMATION.md) 的限制说明。
- 新增脚本规范：改 `ScriptLint` 的规则目录与提示，同步 [SCRIPT-SPEC.md](SCRIPT-SPEC.md) 和测试。
