# 接入指南：把项目交给 Launcher Hub

> 文档导航：[README](../README.md) · [脚本契约](SCRIPT-SPEC.md) · [自动化](AUTOMATION.md) · [安装与卸载](INSTALL.md) · [设计](DESIGN.md)

你有一个项目或一段启动脚本，希望它出现在 Launcher Hub 的列表里，能一键启动、停止并看到状态。这份指南给出最短路径和判断依据。

## 1. 先选一条路径

| 你的项目 | 推荐路径 | 预计时间 |
|---|---|---|
| 已有 `.cmd` / `.ps1` 启动脚本 | [包装现有脚本](#31-包装现有脚本) | 5 分钟 |
| 只有一个 exe、桌面快捷方式或托盘程序 | [进程型项目](#32-进程型项目) | 2 分钟 |
| 要新建一个 Web / API / 后台服务 | [生成新项目](#33-生成新项目) | 5 分钟 |
| 脚本会等待按键、显示菜单、状态靠人判断 | [适配旧脚本](#34-适配旧脚本) | 15 分钟 |

先记住三条规则：

1. **Hub 不托管进程。** 它只负责发送命令、探测状态、展示结果。服务如何常驻由你的脚本负责。
2. **列表状态以快速探针为准。** 脚本报告“运行中”但端口没有监听时，界面会显示“已停止”或“异常”；`run.status` 只用于深度检查。
3. **命令必须有界返回。** 启动、停止、状态检查都不能无限等待，也不要依赖人工按键。

## 2. 三种 profil

`profile` 决定脚本契约和规范检查的侧重；界面状态主要由探针决定。

| profile | 适用项目 | 如何判断状态 | 必须提供 |
|---|---|---|---|
| `service` | Web、API、容器、虚拟机等长驻服务 | HTTP / TCP / ports 快速探针；`run.status` 用于深度检查 | `run.status` |
| `process` | GUI、托盘程序等长驻进程 | `expectProcess`，可配合 `expectCommandLine` / `expectPath` | `expectProcess` |
| `action` | 打开菜单、批处理等一次性动作 | 不持续追踪；有探针时按探针显示，否则为未知 | `run.start` |

不写 `profile` 时按结构推断：有 `run.status`、端口或健康探针 → `service`；有 `expectProcess` → `process`；其余 → `action`。建议显式声明，避免以后改脚本时类型悄悄变化。

### 状态怎么判

快速探针按以下顺序判断，命中即停止：

1. 声明了 `health` → HTTP / TCP 探针。
2. 声明了 `ports` → 任一端口监听即认为运行。
3. 声明了 `expectProcess` → 按进程名匹配。
4. 都没有 → 未知。

注意：

- HTTP 返回 2xx/3xx/401/403 通常视为服务已响应；可以用 `health.expectStatus` 指定预期状态码。
- HTTP 探针不读取系统代理设置，适合检查本机服务。
- 虚拟机或远程服务通常应使用 TCP 探针，而不是本机进程名。
- 端口被别的进程占用、或 PID 被复用时，探针可能误判。需要精确判断时补充 `health` 或 `expectCommandLine`。
- 深度检查 `hub-cli status <id> --deep` 会执行 `run.status`，最长 60 秒，不影响列表的常规刷新。

## 3. 常用接入方式

### 3.1 包装现有脚本

把 `.cmd`、`.ps1`、`.lnk` 或项目文件夹拖进主窗口，或运行：

```powershell
hub-cli register "C:\Program Files\MyApp\MyApp.lnk"
hub-cli register D:\apps\my-project\start.cmd --group "开发工具"
hub-cli register D:\apps\my-project --dry-run   # 只查看推断结果，不写文件
```

注册会生成 `apps\<id>.json`。检查推断出的名称、分组和 profile，再补上停止与状态命令。

最小服务清单示例：

```json
{
  "schema": "launcher-hub/app/v1",
  "id": "my-api",
  "name": "示例 API",
  "group": "Web 服务",
  "profile": "service",
  "ports": [19000],
  "health": { "kind": "http", "url": "http://127.0.0.1:19000/health", "timeoutMs": 1500 },
  "workingDirectory": "D:\\services\\my-api",
  "run": {
    "start": "scripts\\start.cmd",
    "stop": "scripts\\stop.cmd",
    "status": "scripts\\status.cmd",
    "log": "logs\\app.log",
    "timeoutSeconds": 30
  }
}
```

要求：

- `workingDirectory` 建议显式填写；省略时使用清单所在目录并产生告警。填写了不存在的目录会加载失败。
- `start`、`stop`、`status` 都要有界返回。`status` 建议在 5 秒内完成，慢于 10 秒会被规范检查标为严重问题。
- 没有 `run.stop` 时，如果声明了 `expectProcess`，Hub 可以停止工作目录下匹配的进程；进程若会重新拉起或运行在别的目录（例如启动后进入系统目录），请提供明确的 `stop` 命令。

### 3.2 进程型项目

GUI 或托盘程序通常只需要声明进程特征：

```json
{
  "schema": "launcher-hub/app/v1",
  "id": "note-app",
  "name": "笔记程序",
  "group": "桌面工具",
  "profile": "process",
  "expectProcess": ["NoteApp.exe"],
  "expectCommandLine": "NoteApp",
  "workingDirectory": "D:\\apps\\note-app",
  "run": {
    "start": "NoteApp.exe",
    "stop": "scripts\\stop.cmd",
    "restart": "scripts\\restart.cmd",
    "timeoutSeconds": 15
  }
}
```

`expectProcess` 支持进程名；`expectCommandLine` 和 `expectPath` 用于缩小匹配范围，降低同名进程或 PID 复用造成的误判。

### 3.3 生成新项目

```powershell
hub-cli new my-service --dir D:\services\my-service --name "示例服务" --port 19000 --url http://127.0.0.1:19000/health --start "scripts\start.cmd" --process my-service.exe
```

生成并注册的大部分文件包括：

```text
my-service/
├─ launcher.json          # 生成时使用的项目信息，可再次导入
├─ LAUNCHER.md
├─ start.cmd / stop.cmd / status.cmd / tail-log.cmd
├─ scripts/
│  ├─ lh-common.ps1
│  ├─ lh-start.ps1
│  ├─ lh-stop.ps1
│  └─ lh-status.ps1
└─ logs/.gitkeep
```

随后在 `apps\my-service.json` 中把 `run.start` / `run.stop` / `run.status` 指向真实命令。CLI 选项见 `hub-cli new --help`。

### 3.4 适配旧脚本

旧脚本常见的阻塞点与处理方式：

| 旧行为 | 处理方式 |
|---|---|
| `pause` 或等待回车 | 检测 `LAUNCHERHUB_NONINTERACTIVE=1` 时跳过交互；或把交互提示移到独立菜单 |
| 菜单循环、需要人工选择 | 拆出独立的 `start` / `stop` / `status` 入口，交互菜单保留给人工使用 |
| `status` 打印日志后不退出 | 改成查询状态后立即退出；日志由 `run.log` 指向文件，交给界面读取 |
| 依赖当前目录 | 在脚本开头切换到自身目录，例如 PowerShell 的 `Set-Location -LiteralPath $PSScriptRoot` |
| 依赖相对路径写日志 | 使用绝对路径或基于脚本目录的路径 |
| 启动后立刻退出但实际没有常驻 | 让启动命令真正脱离启动并运行，再用探针验证 |

适配后用 `hub-cli lint <id> --run` 做一次完整检查。规范条目见 [SCRIPT-SPEC.md](SCRIPT-SPEC.md)。

## 4. 自动化权限

如果希望规则自动启动或停止这个项目，可在清单里声明：

```json
"automation": {
  "allowAutoStart": true,
  "allowAutoStop": false,
  "graceSeconds": 0
}
```

- `allowAutoStart` 默认 `true`。
- `allowAutoStop` 默认 `false`。自动停止进程有风险，需要项目作者显式开启。
- 手动点击、手动场景不受这两个开关限制。
- 规则语法、触发器和守护进程说明见 [AUTOMATION.md](AUTOMATION.md)。

## 5. 提交前检查

```powershell
hub-cli lint my-api                 # 静态检查
hub-cli lint my-api --run           # 同时执行 status 深度检查
hub-cli status my-api               # 核对探针结果
hub-cli start my-api                # 启动一次
hub-cli stop my-api                 # 再停止，确认可恢复
```

能通过检查但不代表真实流程一定正确，至少手动验证一次启动 → 状态 → 停止。

## 6. 常见问题

| 现象 | 常见原因 | 处理 |
|---|---|---|
| 列表一直显示未知 | 没有可探测信号 | 补 `ports`、`health` 或 `expectProcess` |
| 端口已开但状态不对 | 端口探针只能证明有监听 | 改用 `health.kind = "http"` 并指定 URL |
| 启动命令很快返回，但服务没起来 | 启动脚本没有真正常驻 | 修正脚本，确认脱离启动并监听端口 |
| 停止后仍显示运行中 | 停止脚本返回了但进程或服务仍在 | 等验证超时，检查停止是否真的结束进程或服务 |
| 自动停止被拒绝 | 默认 `allowAutoStop=false`，或要求只停 Hub 启动的实例 | 修改清单权限；手动停止不受限 |
| `lint` 提示缺少 status | `service` 必须有 status | 补有界 status 命令，或改为 `process` / `action` |
| 进程型项目启动后匹配不到 | 启动后换名、换目录或通过启动器拉起 | 补充 `expectCommandLine` / `expectPath`，或提供 stop/status 脚本 |

## 相关文档

- [脚本契约](SCRIPT-SPEC.md)：命令语义、退出码、状态 JSON 与 LSC 规则。
- [自动化](AUTOMATION.md)：时间窗口、进程、空闲触发器与场景。
- [设计](DESIGN.md)：整体结构与关键取舍。
- [脚本规范检查的样例报告](COMPLIANCE.md)。
