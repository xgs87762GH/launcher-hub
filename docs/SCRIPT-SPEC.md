# 启动脚本契约（LSC v1.3）

> 文档导航：[README](../README.md) · [接入指南](ONBOARDING.md) · [设计](DESIGN.md) · [自动化](AUTOMATION.md) · [合规矩阵](COMPLIANCE.md)

Launcher Hub 不重写项目脚本。它通过 `apps\<id>.json` 声明「怎么启动、怎么停止、怎么判断状态」，然后调用项目自己的 `start` / `stop` / `restart` / `status`。

本规范定义这些命令必须满足的最小契约，面向所有为 Launcher Hub 编写或适配启动脚本的人。规则编号 `LSC-xxx` 与 `hub-cli lint` 的输出一一对应。

| 项目 | 值 |
| --- | --- |
| 契约版本 | LSC v1.3（清单 `launcher-hub/v1`，状态 `launcher-status/v1`） |
| 适用文件 | `apps\*.json` 及清单引用的 `.ps1` / `.cmd` / `.bat` |
| 静态检查 | `hub-cli lint [<id>]` |
| 运行期检查 | `hub-cli lint [<id>] --run`（执行状态命令并校验 JSON 与退出码） |
| 机械修复 | `hub-cli lint [<id>] --fix`（补 BOM / 统一换行，保留 `.lh-bak`） |
| 操作手册 | [ONBOARDING.md](ONBOARDING.md) |

> 本文使用「必须 / 应当 / 可以」描述契约：
> **必须**对应 Error 级检查或运行时硬约束；**应当**对应 Warn 级建议；**可以**是可选能力。规则目录见第 9 节。

---

## 1. 适用范围与术语

| 术语 | 含义 |
| --- | --- |
| 应用 / 项目 | `apps\` 下的一份清单及其指向的脚本或程序 |
| 清单 / manifest | `apps\<id>.json`，schema 为 `launcher-hub/v1` |
| 命令 | 清单 `run` 对象里的 `start` / `stop` / `restart` / `status`；每个值都是一条命令行 |
| 快速探针 | Hub 按 `health`、`ports`、`expectProcess` 直接检查 HTTP / TCP / 端口 / 进程，不执行脚本 |
| 深度状态 | 执行 `run.status` 得到的状态，可作为诊断和校验依据 |
| profile | `service` / `process` / `action`，决定一个项目需要哪些命令 |
| 状态对象 | `status -Json` 写入 stdout 的单个 JSON 对象 |

本规范**不**规定服务如何实现、用什么语言，也不替代 [清单 schema](../schema/app-manifest.schema.json)。它只规定 Hub 与脚本之间的接口。

---

## 2. 执行模型

### 2.1 快速探针只读状态，深度状态按需执行

这是接入前最需要理解的一点：

- 界面的日常刷新、自动化规则的触发判断，使用**快速探针**：HTTP 健康检查、TCP 连接、端口监听表和进程身份。它不会在每次刷新时执行项目脚本。
- `run.status` 是**深度状态**。它只在以下场合执行：
  - `hub-cli status <id> --deep`；
  - `hub-cli lint --run`（验证协议）；
  - 界面详情页的「状态」按钮。
- 因此，`status` 即使返回了 `running`，也不会让主界面状态灯自动切换；主状态始终来自探针。反之，`status` 是排查、协议校验和人工确认时的补充证据。

Hub 依据以下字段判断状态：

| 字段 | 判定方式 |
| --- | --- |
| `health.kind = http` | 请求 `health.url`；默认接受 2xx/3xx、401、403，`expectStatus` 可指定精确状态码 |
| `health.kind = tcp` | 连接 `health.host:health.port`（适用于虚拟机或远端服务） |
| `health.kind = port` 或声明了 `ports` | 检查本地端口是否在监听 |
| `expectProcess` | 按进程名匹配；可再用 `expectCommandLine` 子串或 `expectPath` 区分同名进程 |
| 以上都没有 | 状态为「未知」，不会用启动脚本的退出码猜测 |

端口已监听但 HTTP 检查失败时显示为「降级」，而不是简单的「运行中」或「已停止」。

### 2.2 Hub 如何执行 start / stop

`start` 的执行方式取决于 profile：

| profile | Hub 的行为 |
| --- | --- |
| `service` | 先把启动命令以脱离方式启动（不会把服务进程挂在 Hub 进程树里），再用快速探针等待就绪；默认最多等待 `min(timeoutSeconds, 30)` 秒。若启动命令在就绪前以非 0 退出，立即判失败；若启动命令以 0 退出但探针暂未看到服务，返回「已触发，稍后刷新」而不是杀掉进程 |
| `process` / `action` | 直接启动命令，创建进程后立即返回 0；不等待脚本或程序结束 |

`stop` 总是同步执行并及时返回：

- `stop` 命令运行结束后如果退出码为 0，Hub 还会用快速探针最多验证 20 秒。目标仍处于运行/降级状态时，这次停止判为失败，并显示「停止脚本已返回（exit 0），但服务仍在运行」。
- 如果项目没有 `run.stop`，且声明了 `expectProcess`，Hub 会按进程身份终止匹配到的进程树。只终止映像位于 `workingDirectory` 下的进程，并尽量用 `expectCommandLine` / `expectPath` 排除同名程序。
- `action` 没有停止命令时不做进程回退；它本来就是一次性动作。

`restart`：

- 清单声明了 `run.restart` 时，Hub 直接运行这条命令，**不再**自动先 stop 再 start；
- 没有声明时，Hub 按当前 profile 执行 stop + start（stop 失败则不继续启动）。

### 2.3 执行环境

- **工作目录**：命令的工作目录是清单的有效工作目录：显式 `workingDirectory`，不存在时回退为清单文件所在目录。脚本仍然应当用自身路径定位同目录文件（LSC-017）。
- **Shell**：
  - `shell: "powershell"`（默认）用系统自带的 `powershell.exe`（Windows PowerShell 5.1）执行，参数包含 `-NoProfile -NonInteractive -ExecutionPolicy Bypass`；
  - `shell: "cmd"` 用 `cmd.exe /d /s /c` 执行，Hub 会在命令前设置 UTF-8 代码页；
  - `shell: "direct"` 把命令行视为程序路径和参数，不经过 Shell；不会解释管道、`&&` 或重定向。
- **控制台**：Hub 启动的同步命令没有可见控制台（`CreateNoWindow`），stdout/stderr 会被捕获。不要依赖彩色输出、光标定位或交互提示。
- **环境变量**：Hub 会设置 `LAUNCHERHUB_NONINTERACTIVE=1`，用于让同一份脚本在双击和 Hub 调用时都安全。`run.env` 可以追加或覆盖环境变量。脱离启动且 `shell: "direct"` 时，ShellExecute 无法附加环境变量；这类服务请在命令里自行设置环境，或改用 cmd / PowerShell 启动脚本。
- **提权**：把 `elevated` 设为 `true` 时，Hub 通过 UAC（`runas`）执行命令。提权路径不能捕获 stdout/stderr，所以 **elevated 项目不能依赖 `status -Json` 的输出，`lint --run` 也不适用于它**；请让这类项目通过 `health` / `ports` / `expectProcess` 判活。脚本自身不要再提权（LSC-021）。
- **PowerShell 版本**：目标是 Windows PowerShell 5.1。不要依赖只在 PowerShell 7 中可用的语法或模块。

---

## 3. profile 契约

`profile` 可以省略，Hub 会按清单结构推断。显式声明更清晰，也更不容易误判。

| profile | 典型对象 | 必须 | 不要求 | 推断条件（省略 profile 时） |
| --- | --- | --- | --- | --- |
| `service` | 常驻服务、Web 页面、数据库、虚拟机 | `run.status`（LSC-070） | — | 有 `run.status`，或声明了端口 / `health.kind = http` / `tcp` |
| `process` | GUI、托盘程序、桌面客户端 | `expectProcess`（LSC-072） | 自定义 stop/status | 否则有 `expectProcess` |
| `action` | 打开页面、打开菜单、双开程序 | `run.start` | 状态、端口、stop、日志配置 | 其余情况 |

几点说明：

- **`process` 可以有自定义 `run.stop`**。Hub 会优先执行它来做优雅关闭（例如通知程序退出），没有时才按进程身份终止。不过 lint 会把非 `service` 声明 stop/status 的情况标记为 LSC-071 警告（不阻断）。这是有意的取舍提示，不是运行限制。
- **`action` 也能声明 stop**，Hub 同样会调用，但通常不需要；要让 action 可停止，最好改用 `service` 并提供 `status`。
- 服务声明了 `run.stop` 是推荐做法，但不是 LSC-070 的硬性要求。没有 stop 时，Hub 只能依赖 `expectProcess` 的进程回退；没有准确的进程身份就无法可靠停止它。
- 服务启动前，Hub 会结合 `singleton`（默认开启）和当前探针跳过已运行的项目。脚本自身仍然必须幂等；竞态、手工重启和自动化都可能绕过预检查。

---

## 4. 命令语义

### 4.1 start

**必须**：

1. 让目标进入运行状态。已经处于目标状态时直接返回 0（幂等）。
2. 不使用交互输入，不等待用户确认。
3. 在合理时间内完成。同步执行的 `start` 受 `run.timeoutSeconds` 约束（默认 120 秒），超时后 Hub 会终止这条命令的进程树。
4. 执行失败时返回非 0，并把错误写到 stderr。

**service 的特殊规则**：

- Hub 以脱离方式启动 `start`，再通过探针等待就绪。脚本可以自己成为常驻进程（前台宿主），也可以拉起真正的服务后退出。
- 启动命令在探针看到服务之前以非 0 退出，是明确的启动失败。
- 脱离运行后，启动脚本的 stdout 不会实时出现在界面里。需要留存启动信息时写入项目日志文件。
- 服务启动的等待窗口是 `min(timeoutSeconds, 30)` 秒；等待窗口结束但服务仍未就绪时，Hub 不会终止已经脱离的服务，而是返回 0 并提示稍后刷新。因此「返回 0」对 service 表示命令已成功执行或已触发就绪，不等于此刻一定健康；**状态始终由探针决定**。

**process / action 的特殊规则**：

- Hub 创建进程后立即返回 0，不等待它结束，也不读取它稍后的退出码。因此启动命令本身必须在进程创建阶段就要么成功、要么失败，不能把真正的错误留到之后的异步执行里。
- 对 GUI 程序直接启动 `.exe` 即可；对 `action` 不要写任何阻塞等待。

### 4.2 stop

**必须**：

1. 让目标停止。已经停止时直接返回 0（幂等）。
2. 只有在目标确实已经停止（或已进入无需人工介入、即将结束的停止流程）时才返回 0；无法判断状态时必须返回非 0，不能把「探测失败」当成「已经停止」。
3. 不使用交互输入。

**应当**：

- 对长停止（虚拟机关机、数据库 flush、长队列排空）边执行边向 stdout 打印进度。同步执行的 `stop` 输出会被 Hub 实时显示，超时后按 `run.timeoutSeconds` 终止命令。
- 如果停止失败，把具体原因写到 stderr；Hub 会把它记入自身日志。
- 在返回 0 之前尽量等待目标停止。Hub 会在退出后用快速探针再验证最多 20 秒，仍在运行则判失败。

**没有 `run.stop` 时**：如果声明了 `expectProcess`，Hub 会按进程身份终止（见 2.2）。没有匹配进程的 process 项目不能被可靠停止，请提供 stop 或至少有准确的进程身份。

### 4.3 status

**必须**：

1. 只做探测，不启动、不停止、不修复、不改文件、不清日志、不写业务日志。
2. 在 10 秒内返回；推荐 5 秒内完成。
3. 退出码与报告的状态一致（退出码映射见第 5 节）。
4. 不使用交互输入；不要用 `sleep` / `timeout /t` 等待状态变化来代替探测。

**推荐**：

- 只访问本机端口或本机 HTTP 健康地址，最多做一次短超时请求；不要在一次状态查询里登录 SSH、调用重型 CLI 或扫描整个磁盘。
- 状态正常时不要向 stderr 写内容（LSC-016 为提示级）。
- 状态脚本应支持 `-Json` 开关；清单还要设置 `run.statusJson: true`，Hub 才会在深度调用时追加 `-Json`。不设置时，`lint --run` 仍然按状态 JSON 契约校验输出；如果状态脚本不能输出 JSON，请只用静态检查，或补上 JSON 支持。

**执行时机**：只用于深度检查和 `lint --run`，不会在每次界面刷新时执行。具体见 2.1。

### 4.4 restart

- 声明了 `run.restart` 时，它必须完成一次完整的重启（内部可先停止再启动，也可以调用宿主自带的重启），并且同样受 `run.timeoutSeconds` 限制。
- 没有声明时，Hub 退化为先 `stop` 再 `start`。这会多一次命令开销，但语义一致。
- restart 之后是否真的在运行，仍以快速探针为准。
- 提示级规则 LSC-064 会提醒缺少 `run.restart`，这不是错误。

---

## 5. 退出码与状态 JSON

### 5.1 退出码（LSC-012）

`status` 的退出码必须与 `state` 一致。推荐映射：

| state | 含义 | 推荐退出码 |
| --- | --- | --- |
| `running` | 完全就绪 | **0** |
| `degraded` | 进程在，但某个依赖没就绪 | 2 |
| `stopped` | 没有运行 | 5 |
| `unknown` | 无法判断 | 7 |
| `error` | 探测本身失败 | 8 |

硬性约束只有一条：**`state = running` 当且仅当退出码为 0**。其他状态必须是非 0。`lint --run` 会核对这一点；建议使用上表的固定值，便于人工和日志判断。

`start` / `stop` / `restart`：0 表示成功（包括「已经是目标状态」），非 0 表示失败。

> `state = degraded` 却返回 0 是最常见的错误：会让调用方误以为一切正常。

### 5.2 状态 JSON（LSC-013 / LSC-014）

`status -Json` **只能**向 stdout 写一个 JSON 对象：

- 不能有人读文本、进度条、ANSI 颜色、Banner 或额外的调试输出；
- 对象必须是 stdout 的全部有效内容；不要在同一行前后拼接文字；
- 不要在 JSON 模式下创建欢迎信息或写管道到 stdout；
- 人读输出放到另一个分支，并用同一个 `exit $code`；
- 退出码必须仍与 `state` 一致。

对象结构：

```json
{
  "schema": "launcher-status/v1",
  "id": "my-app",
  "state": "running",
  "detail": "port 9000 listening",
  "pid": 28716,
  "ports": [9000],
  "url": "http://127.0.0.1:9000/",
  "checkedAt": "2026-12-15T09:00:00+08:00"
}
```

| 字段 | 约束 | 说明 |
| --- | --- | --- |
| `schema` | 固定字符串 `launcher-status/v1` | 缺少时 lint 只给提示（Info） |
| `id` | 字符串 | 应与清单 `id` 一致；不一致时 lint 给警告 |
| `state` | **必须**，取值 `running` / `degraded` / `stopped` / `unknown` / `error` | 缺失或非法会导致 JSON 解析失败 |
| `detail` | 可选字符串 | 一行说明，供界面和日志读取 |
| `pid` | 可选整数 | 运行进程 pid |
| `ports` | 可选整数数组 | 实际在监听的端口，用于交叉核对 |
| `url` | 可选字符串 | 服务入口 |
| `checkedAt` | 可选 ISO 8601 字符串 | 状态采样时间 |

当前解析行为：

- 缺少 `state` 或 `state` 非法，按 LSC-013 处理为 JSON 不合规；
- 缺少 `schema`、`id` 不一致、清单声明了端口但 JSON 未返回 `ports`，分别给出提示或警告（LSC-014）；
- 退出码与 `state` 不一致，给出 LSC-012 错误；
- 正常输出以外的人读文本会让整个对象无法解析。

一个只做探测的最小 PowerShell 实现（示例，端口需按实际修改）：

```powershell
[CmdletBinding()]
param([switch]$Json)

$port = 9000
$open = $false
$client = $null
try {
    $client = New-Object System.Net.Sockets.TcpClient
    $async = $client.BeginConnect('127.0.0.1', $port, $null, $null)
    if ($async.AsyncWaitHandle.WaitOne(500)) {
        $client.EndConnect($async)
        $open = $true
    }
} catch {
    $open = $false
} finally {
    if ($client) { $client.Close() }
}

$state = if ($open) { 'running' } else { 'stopped' }
$code  = if ($open) { 0 } else { 5 }

if ($Json) {
    [ordered]@{
        schema = 'launcher-status/v1'
        id     = 'my-app'
        state  = $state
        detail = "port $port checked"
        ports  = @($port)
    } | ConvertTo-Json -Compress
} else {
    Write-Host ("my-app: " + $state)
}

exit $code
```

注意：

- `ConvertTo-Json -Compress` 会输出一行紧凑 JSON；不要给对象再套一层数组，也不要在它后面再输出任何内容。
- 该示例不做任何启动或写入；真实项目应只在 `status` 里复用只读检测逻辑，不要为了复用而启动服务。
- 在 `-Json` 分支中不要调用会写 stdout 的公共函数。必要时用空实现覆盖它，但更推荐把「探测」和「输出」分开。

### 5.3 解析失败时

状态 JSON 无法解析时，Hub 不会崩溃。`lint --run` 会报告错误（通常是 LSC-013）；界面和 CLI 会保留原始输出和错误信息。

### 5.4 elevated 项目

`elevated: true` 使用 UAC/runas，stdout 和 stderr 无法重定向；因此状态 JSON 不可用，`lint --run` 也不适用。请改用快速探针判断状态。这是平台限制，不是脚本写法问题。

---

## 6. 编码与文件格式（LSC-030 / LSC-031 / LSC-032）

| 文件 | 要求 | 原因 |
| --- | --- | --- |
| `.ps1` | **UTF-8 with BOM** | Windows PowerShell 5.1 会把无 BOM 的 UTF-8 当作系统 ANSI（中文系统上的 GBK）读取，中文注释可能直接变成语法错误 |
| `.cmd` / `.bat` | **纯 ASCII**、**CRLF**、**无 BOM** | cmd.exe 按 OEM 代码页解释，非 ASCII 会乱码或报错；LF-only 可能吞掉行尾，BOM 会破坏第一行 |

- Hub 调用 `cmd` 时会设置 UTF-8 代码页，但 `.cmd` 本身仍然必须是 ASCII；不要依赖 `chcp 65001` 来在 cmd 文件里写中文。
- 把提示文字改成英文，或把逻辑和中文文案移到 `.ps1`。
- `hub-cli lint --fix` 可以修复缺 BOM、错误的 UTF-8 BOM、CRLF/LF 问题，并在原文件旁保留 `.lh-bak`；它不能把非 ASCII 的 `.cmd` 变成合规文件。
- `.bat` 与 `.cmd` 适用同一组规则。

---

## 7. 非交互与控制台行为（LSC-020）

Hub 启动的同步命令没有可见控制台。任何等待用户输入的写法都会挂起，直到超时并被判定失败。

**不要**在被 manifest 引用的命令中使用：

- `pause`、`set /p`、`choice /c`、`cmd /k`；
- `Read-Host`、`[Console]::ReadKey`；
- 任何会弹出确认框或等待按键的逻辑。

`timeout /t` 和 `Start-Sleep` 这样的固定等待不能代替就绪探测。`status` 中一律不要等待（LSC-020 为 Error）；`start` 中确有需要时应当有界；`timeout /t` 这类交互式命令还需用环境变量守卫，否则 lint 会给 LSC-020 警告。需要等待就绪时，用循环探测并设置超时。

双击脚本仍然需要「按任意键退出」时，用环境变量守卫：

```bat
if not defined LAUNCHERHUB_NONINTERACTIVE pause
```

Hub 会设置 `LAUNCHERHUB_NONINTERACTIVE=1` 供被托管命令使用；同一个脚本双击时没有该变量，行为保持原样。不要把交互逻辑留进 manifest 指向的命令；把菜单和确认流程放在单独的入口脚本里。

`start` 中可以出现有界的启动等待，但更推荐直接拉起服务、由 Hub 的探针等待就绪。`status` 中不要用任何固定等待代替探测。

---

## 8. 路径、超时、日志与权限

### 8.1 路径（LSC-017 / LSC-050）

- 脚本不能假设调用者当前目录是项目目录。`.cmd` 开头使用 `cd /d "%~dp0"`，`.ps1` 使用 `$PSScriptRoot` 定位同目录资源（LSC-017）。
- 清单里的命令应尽量使用相对 `workingDirectory` 的路径；不要硬编码 `C:\Users\<用户名>` 之类的用户绝对路径（LSC-050）。
- 清单中的相对路径按 `workingDirectory` 解析，而不是按 Hub 进程的当前目录。环境变量可以在命令中出现（`shell: "direct"` 由 Hub 展开；其他 Shell 由它们自己展开）。
- `.cmd` 内用 `set "REPO=%~dp0"` 定义局部变量、再用 `%REPO%\scripts\x.ps1` 调用子脚本是常见写法；`lint` 会读取该 `.cmd` 里的 `set` 赋值来解析引用。仍无法静态解析的运行时变量会被跳过，不会误报 LSC-002。
- 清单命令不要依赖 Shell 的 `&&` / `||` 或管道组合多条动作；条件分支和管道留在脚本内部，命令字段只写一条可执行命令（LSC-051）。

### 8.2 超时（LSC-060 / LSC-015）

- `run.timeoutSeconds` 默认 120 秒，建议留在 10..900 的范围内（LSC-060 给出警告）；也建议放在 60..300 秒。
- 同步执行的 `start` / `stop` / `restart` 到时会终止本次进程树。`service` 的 `start` 是例外：它脱离运行，等待窗口结束不会杀掉服务（见 2.2 和 4.1）。
- `status` 必须在 10 秒内返回；`lint --run` 会实测耗时（> 5 秒警告，> 10 秒错误）。

### 8.3 日志（LSC-040 / LSC-065）

- `run.log` 指向日志文件或目录；目录时 Hub 跟踪其中最新的 `.log`。目录存在但还没有日志是正常情况；路径本身无法解析会给出警告。
- Hub **只读**日志，不负责写入或轮转。日志由项目自己写、自己按需轮转；Hub 不会删除或截断项目日志。
- 启动时不要用 `Set-Content` / 清空文件的方式覆盖旧日志；先把旧日志改名为 `.1` / `.prev` 再写新文件。这样进程失败时还能查到原因（LSC-040 为启发式警告）。
- 同步执行的 `start` / `stop` 的输出被 Hub 捕获；失败时的 stderr 会进入 Hub 自身的运行日志。脱离运行的 service 启动脚本 stdout 不会出现在主界面，需自行写日志文件。

### 8.4 权限（LSC-021）

- 脚本内部不要自己调用提权（`Start-Process -Verb RunAs`、`runas` 等）。需要管理员权限时，在清单写 `"elevated": true`，由 Hub 统一弹 UAC。
- `elevated` 的 stdout 捕获限制见第 5.4 节；需要 JSON 状态的项目不应使用 elevated。

### 8.5 日志中的错误文本

`start` / `stop` 失败时，把可读错误写到 stderr。Hub 会记录 stderr 的尾部，便于在问题和失败提示中定位。正常状态的 stderr 应尽量为空。

---

## 9. LSC 规则目录

下表是 `hub-cli lint` 的全部静态或运行期规则。级别是 lint 报告中的主要级别；同一条规则可能因场景给 Error 或 Warn。

| 规则 | 级别 | 检查内容 | 详见 |
| --- | --- | --- | --- |
| LSC-001 | Error / Warn | 清单必须通过 `validate`（致命问题 Error，一般问题 Warn） | 第 1 节 |
| LSC-002 | Error | 清单引用的脚本文件必须存在 | 8.1 |
| LSC-012 | Error | 运行期：`status` 退出码必须与 `state` 一致（`running` = 0，其余非 0） | 5.1 |
| LSC-013 | Error | 运行期：`status -Json` 必须输出单个 JSON 对象 | 5.2 |
| LSC-014 | Warn / Info | JSON 应包含 `schema` / `id` / `state`；`id` 不一致给 Warn，缺 `schema` 或未返回 `ports` 给 Info | 5.2 |
| LSC-015 | Error / Warn | `status` 必须在 10 秒内返回；> 10 秒 Error，> 5 秒 Warn；运行期超时 Error | 4.3、8.2 |
| LSC-016 | Info | `status` 正常路径不应向 stderr 写内容 | 4.3 |
| LSC-017 | Warn | 引用同目录文件时必须用 `$PSScriptRoot` / `%~dp0` 定位，不能依赖当前目录 | 8.1 |
| LSC-020 | Error / Warn | 不得等待输入；`status` 中的固定等待是 Error，其他脚本是 Warn | 7 |
| LSC-021 | Error | 不得在脚本内部提权；改用清单的 `elevated` | 8.4 |
| LSC-030 | Error | `.ps1` 必须是合法 UTF-8 且带 BOM（可自动修复） | 6 |
| LSC-031 | Error | `.cmd` / `.bat` 必须是纯 ASCII | 6 |
| LSC-032 | Error / Warn | `.cmd` / `.bat` 必须 CRLF 且无 BOM；混合换行为 Warn（可自动修复 BOM / 换行） | 6 |
| LSC-040 | Warn | 启动脚本不要清空上一次的日志（PowerShell 启发式检查） | 8.3 |
| LSC-050 | Warn | 清单命令不要硬编码用户绝对路径 | 8.1 |
| LSC-051 | Warn | 清单命令不要用条件连接符（`&&` / `||`） | 8.1 |
| LSC-060 | Warn | `timeoutSeconds` 应在 10..900 秒之间 | 8.2 |
| LSC-061 | Warn | 声明了端口就要声明有效的 `health` | 2.1 |
| LSC-062 | Warn | 同一端口不能被多个项目同时声明 | 2.1 |
| LSC-063 | Error | `statusJson: true` 必须对应状态脚本里的 `-Json` 开关 | 4.3 |
| LSC-064 | Info | 缺少 `run.restart` 时 Hub 退化为 stop + start | 4.4 |
| LSC-065 | Info / Warn | `run.log` 应能解析到日志；目录已存在但为空给 Info，路径不存在给 Warn | 8.3 |
| LSC-070 | Error | `profile = service` 必须有 `run.status` | 3 |
| LSC-071 | Warn | profile 与声明的命令不一致：非 service 声明了 stop/status | 3 |
| LSC-072 | Error | `profile = process` 必须有 `expectProcess` | 3 |

`lint` 的退出码：`0` = 没有 Error，`1` = 至少一个 Error，`2` = 用法错误。Warn 和 Info 会展示但不阻断。

### 9.1 机械修复

`lint --fix` 只改能确定且可回退的问题：

- 给缺 BOM 的 `.ps1` 补 BOM；
- 给 `.cmd` / `.bat` 去 BOM、把纯 LF 改成 CRLF、修正混合换行；
- 改写前把原文件保存为 `<文件名>.lh-bak`（只保留首次备份）。

非 ASCII 的 `.cmd`、脚本逻辑、清单字段不会自动修复。

---

## 10. 适配旧脚本

旧脚本是菜单式、会 `pause`、在控制台打印表格时，**不要改业务逻辑**。在单独目录里加一层薄适配器：

```text
legacy-project\
├─ start.cmd     调用旧脚本的具体启动分支，不打开菜单
├─ stop.cmd      调用具体的停止分支，或按端口/进程身份停止
├─ status.cmd    调用只读探测，支持 -Json
├─ status.ps1    真正的状态检测实现
└─ logs\
```

`status.cmd` 示例（ASCII + CRLF）：

```bat
@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0status.ps1" %*
exit /b %ERRORLEVEL%
```

要点：

- 菜单留给双击的人；manifest 使用不带交互的入口，两边互不影响。
- 原脚本一行不改也能接入；回滚只需删除 `apps\<id>.json` 和适配器目录。
- 适配器的 `start` / `stop` 可以直接复用原脚本的单个功能分支；`status` 必须是只读的。
- `hub-cli new <id> --dir <目录> --port <端口>` 会生成一套合规的 start/stop/status 骨架和 `launcher.json`，并默认注册（`--no-register` 可关闭）。没有传 `--start` 时，先在 `launcher.json` 填好真正的 `startCommand`。
- 以 `_` 开头的配置文件（例如 `_template.json`）不会被加载，可用来放示例。

---

## 11. 自查闭环

推荐顺序：

```powershell
hub-cli validate
hub-cli lint <id>
hub-cli lint <id> --run
hub-cli status <id> --deep
```

- `validate`：清单语法与字段约束。先过它，再谈脚本。
- `lint <id>`：静态检查清单、编码、命令和脚本文本。
- `lint <id> --run`：执行状态命令（`statusJson: true` 时自动追加 `-Json`），验证 JSON、退出码与耗时。**不能输出 JSON 的状态脚本无法通过该项**；如果项目暂时只提供人读状态，先只用静态 lint。
- `status <id> --deep`：在真实环境下跑一次状态命令，查看原始输出。它仍不会替代快速探针的主状态。
- `lint --fix`：只做 BOM / 换行修复，带 `.lh-bak` 备份。
- `lint --json`：机器可读输出，适合脚本或 CI；`lint --md` 可生成合规清单。

`lint --run` 会真实执行项目状态脚本。运行前确认该脚本没有任何写操作；如果它需要管理员权限（`elevated`），它不适用这项检查。

---

## 12. 规范版本记录

| 版本 | 变化 |
| --- | --- |
| v1 | 初版：退出码、`-Json`、编码、无交互、日志、幂等、超时、提权、manifest 一致性 |
| v1.1 | 新增 `profile`（service / process / action）与 LSC-070..072；补适配器模式；新增 [ONBOARDING.md](ONBOARDING.md) |
| v1.2 | 长停止的进度输出约定（0.9.6）；`expectPath` 作为 WMI 不可用时的身份兜底 |
| v1.3 | 文档重构与澄清：快速探针与深度状态的边界、service 启动的脱离与就绪等待、process 自定义 stop 与 LSC-071 的定位、elevated 无法捕获 stdout/状态 JSON、执行环境与 Shell 语义；规则 ID 与可执行判定未增删 |
