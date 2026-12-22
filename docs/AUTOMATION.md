# 自动化调度

> 文档导航：[README](../README.md) · [接入指南](ONBOARDING.md) · [设计](DESIGN.md) · [脚本契约](SCRIPT-SPEC.md) · [验证](VERIFICATION.md)

本文描述规则、场景与守护进程的实际行为；示例配置位于 `state\automation.json`。

自动化不是「到点执行一条命令」。你声明**什么时候、希望哪些项目管理处于什么状态**，后台守护进程定期评估，并通过应用的启动/停止脚本与状态探针把实际状态收敛到期望状态。启动、停止、探测仍完全复用应用清单中的契约；自动化本身不保存进程句柄。

## 快速开始

1. 给需要被自动停止的应用清单加上 `"automation": { "allowAutoStop": true }`（默认不允许自动停止，见[启动与停止许可](#启动与停止许可)）。
2. 打开 Hub 的「自动化」页，确认右上角**总开关**开启；点击「新建」创建规则，或使用命令行：

```powershell
hub-cli automation enable
hub-cli rules add "工作日启动" --trigger window --days weekdays `
  --start 09:00 --end 19:00 --target my-app --desired running
hub-cli automation status
```

`automation enable` 会写总开关并确保守护进程在跑。规则保存后立即对下一次评估生效。守护进程关闭 Hub 窗口后仍继续运行；如果希望**登录 Windows 后自动开始调度**，请在设置中开启 Hub 的开机自启，并保持自动化总开关开启。

规则默认创建为**启用**状态。想先检查再启用，使用 `--disabled`，之后执行 `hub-cli rules enable <id>`。

## 概念

| 名称 | 作用 |
| --- | --- |
| **规则（rule）** | 一条声明式策略：触发条件 + 目标应用 + 期望状态。由守护进程按触发器自动执行。 |
| **场景（scene）** | 一组目标的期望状态快照，由用户手动运行；不参与自动评估。 |
| **守护进程（daemon）** | 后台进程（`hub.exe --automation-daemon`），周期评估规则、执行动作并写状态/日志。 |
| **总开关 / 暂停** | 全局控制。关闭总开关或暂停期间不执行自动规则，但配置和场景仍可编辑/手动运行。 |

规则和场景保存在 `state\automation.json`，与 `state\settings.json` 分开。它们不保存进程，也不直接运行任意命令。

## 触发方式

JSON 中的 `when.kind` 与命令行 `--trigger` 的对应关系如下（CLI 的 `boot` 等价于 JSON 的 `hub-start`）：

| 类型 | 何时触发 | 说明 |
| --- | --- | --- |
| `window` | 按星期和时间段进入/离开 | 窗口内保持期望状态；离开时由 `onExit` 决定是否停止。支持跨午夜窗口。 |
| `clock` | 每天/每周固定时刻 | 到达指定时刻时执行一次；守护进程/引擎启动时不会补跑已经过去的时间点。 |
| `process` | 进程画像出现或消失 | `when.image` 指定进程名（映像名），`appear` 指定出现（true）或消失（false）时触发。 |
| `idle` | 用户空闲达到门槛 | `when.afterMinutes` 为分钟数（1–1440），阈值来自 Windows 的空闲时间。 |
| `hub-start`（CLI：`boot`） | 每次 Windows 启动后的引擎首次启动 | 一次系统启动期间只执行一次，由 `automation.json` 中的 `bootRulesRan` / `bootMarker` 记录。 |
| `manual` | 用户显式运行 | 不参与自动评估；可在界面选「运行」或使用 CLI 运行。 |

`clock` 与 `hub-start` 在引擎启动时会建立基线，不会把启动前的时间点或触发事件回放一遍。

### window：时间段保持

- `days` 指定星期；`start`、`end` 为 `HH:mm`。`start` 晚于 `end` 表示跨午夜，窗口归属于开始那天的星期。
- 进入窗口后，每次评估都会要求目标处于 `then.desired`；已经达到期望状态的目标不会重复动作。
- 离开窗口时，`onExit: "leave"` 不做处理；`onExit: "stop"` 只会停止**由自动化启动并记录在本次守护进程内的实例**。不是自动化启动的实例不会被 `onExit` 停止。
- 如果在窗口内**手动停止**了目标，下一次评估会再次尝试把它拉回期望状态。要阻止这件事，请停用该规则、关闭总开关，或把规则改掉。当前版本没有「手动操作后冷却」的界面开关。

### clock：固定时刻

`days` + `at` 指定触发时刻。到点后按 `then.action` 执行一次；未设置 `action` 时按 `then.desired` 执行启动或停止。已经处于目标状态时通常表现为无操作。

### process：进程出现 / 消失

`when.image` 是进程映像名（可不带 `.exe`，匹配时不区分大小写）。`when.appear` 为 `true` 表示进程出现时满足条件，为 `false` 表示进程消失时满足条件。规则按边沿变化触发；守护进程启动时如果条件已经满足，会按当前状态收敛一次，而不是等待下一次变化。

进程匹配由 `ProcessTable` 提供，建议写完整的映像名（例如 `obs64.exe`、`code.exe`），避免过短的名称误匹配其它进程。规则不负责启动触发它的那个进程，只操作 `then.targets` 指定的应用。

### idle：空闲阈值

用户连续空闲达到 `when.afterMinutes` 分钟后条件成立；用户恢复活动后条件解除。`guards.onlyIfIdleMinutes` 是额外的执行前门槛：即使由其它触发器（例如窗口）触发，也要求系统已经空闲达到该分钟数才真正执行。

### hub-start：每次系统启动执行一次

适合保留「开机后启动某组应用」的需求。首次生成 `automation.json` 时，旧设置中的启动清单会被转换为 `startup-apps` / `startup-run` 规则；**已有 `automation.json` 时不会自动追加**，需要时请自行新建规则。`hub-start` 规则在一次 Windows 启动期间只执行一次，标记写入 `automation.json`；仅当 `enabled` 为 true 的规则会被执行。

### manual：仅手动运行

`manual` 规则不参与自动触发，`when.scene` 只是给规则标记所属场景，方便在界面分组显示，不会在场景运行时自动连带执行该规则。场景与手动规则是两套独立的对象。

## 规则字段

一条规则的最小结构：

```json
{
  "id": "rule-weekday-web",
  "name": "工作日启动工作台",
  "enabled": true,
  "priority": 50,
  "when": { "kind": "window", "days": "weekdays", "start": "09:00", "end": "19:00" },
  "then": { "targets": ["my-app", "my-notes"], "desired": "running" },
  "onExit": "leave",
  "guards": { "onlyIfStartedBy": "automation", "graceSeconds": 0, "onlyIfIdleMinutes": 0 },
  "limits": { "maxFailures": 3, "backoffSeconds": 30 }
}
```

| 字段 | 默认/取值 | 说明 |
| --- | --- | --- |
| `id` | 自动生成 `rule-xxxxxxxx` | 规则唯一标识；小写字母、数字、`.`、`-`、`_`，1–64 字符。CLI 按 id 或完全同名查找。 |
| `name` | 必填 | 显示名称。 |
| `enabled` | `true` | 单条启用开关。CLI `rules add` 默认启用。 |
| `priority` | `50` | 整数优先级，越大越优先；界面按 ≥80 显示「高」、≥40 显示「中」、其余「低」。 |
| `when` | 见下文 | 触发器条件。 |
| `then.targets` | 至少一个 | 目标应用 id，必须存在于 `apps\`。 |
| `then.desired` | `none` / `running` / `stopped` | 期望状态。`window` / `process` / `idle` 必须提供 `running` 或 `stopped`。 |
| `then.action` | `none` / `start` / `stop` / `restart` / `run` | 显式动作。`clock` 可用它指定一次动作；其它自动触发按 `desired` 收敛。 |
| `onExit` | `leave` / `stop` | 离开窗口/条件解除时是否停止目标（只影响自动启动的实例）。 |
| `guards.onlyIfStartedBy` | `automation` / `any` | 自动停止是否只允许操作由自动化启动的实例。对启动动作没有影响。 |
| `guards.graceSeconds` | `0`–`3600` | 自动动作开始前等待的秒数；等待期间可被停止信号中断。不改变触发判定。 |
| `guards.onlyIfIdleMinutes` | `0` | 额外的空闲门槛，0 表示不限制。 |
| `limits.maxFailures` | `3` | 同一规则对同一目标连续失败的上限；超过后暂停该规则。 |
| `limits.backoffSeconds` | `30`（读取时至少 5） | 失败退避基数，按指数增长，最高 600 秒。 |

`when` 的字段按触发器使用：`days`（`*`、`weekdays`/`workdays`、`weekend`、`mon,wed,fri`、`1,3,5`，中文星期也可解析）、`start`/`end`（`window`）、`at`（`clock`）、`afterMinutes`（`idle`）、`image` 与 `appear`（`process`）、`scene`（`manual`，仅作标记）。

`confirmSeconds` 也保存在规则中（0–600），但后台守护进程**不执行界面倒计时确认**：动作到达后直接进入执行（仍受 `graceSeconds` 与各项守卫约束）。不要把 `confirmSeconds` 当作安全门。

## 期望状态与执行

自动规则只通过应用清单中的 `run.start`、`run.stop`、`run.restart`、`run.status` 以及 `StatusProbe` 操作项目。

- 自动启动一个已经在运行的目标是无操作。
- 自动停止一个未运行的目标是无操作；停止成功后会自动清除「由自动化启动」的归属记录。
- `service` 的启动脚本会以脱离控制台的方式拉起，Hub 最多等待 `min(run.timeoutSeconds, 30)` 秒用探针确认就绪，不会因为脚本未退出而杀掉服务进程。
- `process` / `action` 的启动命令启动后即返回，状态仍由快速探针判定。
- 停止命令执行后会再次探测状态；`run.stop` 返回 0 但目标仍在运行时会被视为失败。停止后的验证窗口由 `ProcessRunner` 固定控制（约 20 秒）。
- 自动动作复用正常的启动/停止日志与结果，可在 `automation.log`、应用日志与界面中查看。

### 启动与停止许可

应用清单的 `automation` 块控制自动动作的许可：

```json
"automation": { "allowAutoStart": true, "allowAutoStop": false }
```

- 自动**启动**默认允许（`allowAutoStart` 默认为 true）；设为 `false` 后，自动规则不能启动它。
- 自动**停止**默认**禁止**（`allowAutoStop` 缺省为 false）；必须显式设为 `true`，自动规则才能停止它。`service`、`process`、`action` 都遵循同一开关。
- `guards.onlyIfStartedBy: "automation"` 进一步限制自动停止：只有由自动化（规则或场景）启动且在当前守护进程内记录过归属的实例才会被自动停止；`any` 表示不检查来源。
- **手动场景是用户直接触发的操作**，不受 `allowAutoStart`、`allowAutoStop` 和 `onlyIfStartedBy` 限制。这也是为什么场景可以停止一个由用户手工启动的应用。

### 失败与退避

失败按「规则 + 目标」计数：

1. 动作失败后记一次失败并写日志；下一次重试至少等待 `backoffSeconds`。
2. 退避时间逐次倍增，上限 600 秒。
3. 达到 `maxFailures` 后该规则进入**暂停**状态，状态文件与界面会显示原因；在修复脚本或配置并重新保存该规则（或重启守护进程）前不再执行。
4. 成功执行后计数清零；修改并保存一条已暂停的规则会解除它的暂停并清空失败计数，其它规则的计数不受影响。

失败计数、暂停标记和「由自动化启动」的归属信息都保存在守护进程内存中。**重启守护进程会清空这些记录**；重启后原本由自动化启动的实例不再被识别为自动化启动。

## 冲突与优先级

同一个目标在同一轮评估中只执行一个动作：

1. `priority` 数字大的规则优先；
2. 优先级相同时，**停止**优先于启动；
3. 仍然相同时，按规则 id 的字典序决定。

因此「停止永远优先」只在优先级相同的情况下成立；高优先级的启动规则可以压过低优先级的停止规则。界面上的「高/中/低」只是对数字区间的显示标签。

手动场景不参与这个按 tick 的冲突表，用户运行场景时会按场景中的目标立即下发请求。

## 场景

场景是一组「目标 + 期望状态」：

```json
{
  "id": "scene-focus",
  "name": "开始工作",
  "enabled": true,
  "order": 100,
  "targets": [
    { "target": "my-app", "desired": "running" },
    { "target": "my-notes", "desired": "running" }
  ]
}
```

- 场景只能在「自动化」页点击运行，或执行 `hub-cli scenes run <id>`（`automation run scene <id>` 同样可用）。
- 目标按列表顺序下发；场景没有 `onExit`、`priority` 或自动触发能力。`order` 只决定界面/列表中的显示顺序。
- 当前版本的 `scenes run` 不检查场景的 `enabled` 值；停用场景仍可通过 CLI 或直接请求运行。需要彻底避免误触时请删除场景。
- 场景停止目标时绕过清单的自动停止许可和启动来源限制，因此适合「我明确要求停这些应用」的场景。

## 守护进程与状态

守护进程是独立进程，由界面或 CLI 按需拉起：

- 在界面打开总开关、点击规则/场景的「运行」，或执行 `hub-cli automation enable` / `ensure` 时，会确保守护进程运行；Hub 以开机自启方式启动且自动化总开关开启时，也会由登录流程拉起并交给自动化引擎。
- 仅保存规则或切换单条规则开关不会自行拉起守护进程。
- 手动控制：`hub-cli automation ensure`、`hub-cli automation stop`。
- 单实例互斥体：`Local\LauncherHub.Automation.Daemon`；停止信号事件：`Local\LauncherHub.Automation.Stop`。
- 引擎评估间隔为 5 秒；状态快照在配置/动作变化时立即写，空闲时约每 10 秒心跳一次。
- 关闭 Hub 窗口不会停止守护进程；`automation stop` 让守护进程退出，之后自动规则不再执行，直到再次启动。

状态文件（都在 `state\` 下）：

```
state\
├─ settings.json              Hub 设置
├─ automation.json            规则与场景（唯一事实来源）
├─ automation.log             调度事件与错误日志（`automation events` 的数据源）
└─ automation\
   ├─ status.json             守护进程状态快照（界面/CLI 读取）
   ├─ daemon.pid              守护进程序号
   ├─ request.json            手动运行请求
   └─ cancel.txt              取消标记（内部流程）
```

`status.json` 是只读快照：包含最新评估时间、总开关、暂停时间、规则/场景数量、每条规则的下次触发、最近结果、失败/暂停状态与待处理请求。界面和 `automation status` 读取它；超过约 15 秒未更新（仪表盘使用 30 秒）会显示「未启动」。

如果 `automation.json` 无法解析，Hub 会报告配置读取错误；当前实现会使用从设置/启动清单生成的默认配置重写该文件，同时在守护进程中暂停自动规则。**遇到坏配置时先备份原文件**，当前版本没有自动 `.bak` 备份。请在修复/重建配置后重新启用总开关或重启守护进程。

## 命令行

```powershell
hub-cli automation help
hub-cli automation status [--json]
hub-cli automation ensure                 # 确保后台守护进程运行
hub-cli automation daemon                 # 在当前终端前台运行（调试用，阻塞）
hub-cli automation stop                   # 停止守护进程
hub-cli automation enable|disable         # 总开关
hub-cli automation pause 30m              # 必填：30m / 90 / HH:mm
hub-cli automation resume
hub-cli automation run rule <id>          # 立即运行一条规则
hub-cli automation run scene <id>         # 立即运行一个场景
hub-cli automation next [--json]          # 未来触发预览
hub-cli automation events [-n 20] [--json]
hub-cli automation log [-n 20]
hub-cli automation selftest               # 自动化逻辑自检
```

规则命令：

```powershell
hub-cli rules list
hub-cli rules show <id>
hub-cli rules add <名称> [选项]            # 默认启用
hub-cli rules set <id> [选项]
hub-cli rules rm <id>
hub-cli rules enable|disable <id>
hub-cli rules move <id> up|down
hub-cli rules help
```

`rules add` / `rules set` 的选项：`--trigger window|clock|process|idle|boot|manual`、`--days`、`--start`、`--end`、`--at`、`--after`（分钟）、`--image`、`--appear` / `--vanish`、`--target`（可重复，逗号分隔）、`--desired running|stopped`、`--action start|stop|restart|run`、`--exit leave|stop`、`--grace`（秒）、`--confirm`（秒）、`--only automation|any`、`--idle`（分钟）、`--failures`、`--backoff`、`--priority`、`--scene`、`--name`、`--disabled` / `--enabled`。

场景命令：

```powershell
hub-cli scenes list [--json]
hub-cli scenes show <id>
hub-cli scenes add <名称> [--target id[=running|stopped]]... [--order 100] [--disabled]
hub-cli scenes set <id> [--name 名称] [--target ...] [--order N] [--enabled|--disabled]
hub-cli scenes rm <id>
hub-cli scenes enable|disable <id>
hub-cli scenes run <id>
hub-cli scenes help
```

注意：

- `rules add` 与 `scenes add` 的名称是**位置参数**；`--target` 在每个场景中省略状态时默认为 `running`。
- CLI 编辑规则/场景只写配置文件，不会自行让守护进程常驻；请在修改前用 `automation ensure` 启动，或从界面开启自动化。
- `rules test` / `automation test` 是逻辑自检（与 `selftest` 等价），不是「预览规则会不会命中」。要查看当前状态请用 `automation status` 或 `automation next`。
- 校验失败时规则/场景不会被保存，命令以非零退出码结束。

## 界面

侧边栏的「自动化」页包含：

- 顶部总开关与「暂停 / 恢复」（界面暂停固定为 30 分钟）；
- 规则/场景两个页签，列表显示触发摘要、目标、当前状态、下次触发与最近结果；行首开关用于启停；
- 新建、编辑、删除、运行、上移/下移与刷新；
- 右侧状态卡显示守护进程是否运行、PID、引擎状态、规则/场景数量与最近事件；
- 底部提示条显示保存或执行请求的结果。

规则编辑器只显示当前触发器相关的字段。校验同时在前端字段检查和 Core 保存时执行；时间使用 `HH:mm`，窗口起止相同会被拒绝，目标至少需要一个。

## 常见操作

**每天 9 点启动、19 点以后不自动停止**

```powershell
hub-cli rules add "工作台" --trigger window --days weekdays --start 09:00 --end 19:00 `
  --target my-app --desired running --exit leave
```

**进程出现时启动服务，进程消失时不处理**

```powershell
hub-cli rules add "IDE 打开时启动后端" --trigger process --image code.exe `
  --appear --target my-api --desired running --exit leave
```

**空闲 30 分钟后停止某个服务（需要应用允许自动停止，且该实例由自动化启动）**

```powershell
# 先在 apps\<id>.json 中设置 automation.allowAutoStop=true
hub-cli rules add "空闲关闭服务" --trigger idle --after 30 `
  --target my-api --desired stopped
```

**手动运行一组场景**

```powershell
hub-cli scenes run scene-focus
```

## 排错

| 现象 | 检查 |
| --- | --- |
| 规则到点没有执行 | `hub-cli automation status` 看总开关/暂停、规则是否启用、失败/暂停原因；`automation.log` 看跳过或失败记录；确认守护进程在运行（`automation ensure`）。 |
| 启动/停止被拒绝 | 检查清单 `automation.allowAutoStart` / `allowAutoStop`、规则 `onlyIfStartedBy`，以及目标是否已经处于期望状态。 |
| 窗口内手动停止后又自动启动 | 这是状态收敛的预期行为；停用该规则、关闭总开关，或调整 `onExit`/触发方式。 |
| 自动停止没有生效 | 应用是否允许自动停止；目标是否由自动化在当前守护进程运行期间启动；`onExit` 只会处理自动化启动的实例。 |
| 界面显示「未启动」 | 运行 `automation ensure`；确认 `state\automation\status.json` 是否在更新；查看 `automation.log`。 |
| 配置报错 | 先备份 `state\automation.json`，修复 JSON 或重新创建规则；当前版本读取失败时会生成默认配置。 |
| 手动运行场景后无法再停止 | 手动场景绕过自动停止许可；用场景/停止按钮停回，或在规则中处理。 |

## 已知限制

- `guards.confirmSeconds` 会被保存和展示，但守护进程当前不会执行「N 秒倒计时 + 取消」流程；自动动作在守卫通过后直接执行。界面也没有倒计时取消按钮。
- 手动停止没有「本窗口内不再拉起」的冷却；处于 `window` / `idle` / `process` 条件内的状态型规则可能在下一次评估时重新拉起目标。
- 自动启动归属（`onlyIfStartedBy`）与失败/退避记录只在当前守护进程内存中有效，重启守护进程后重置。
- `scenes run` 不检查 `scene.enabled`；场景 `order` 仅用于显示顺序。
- `automation.json` 解析失败时会用默认/种子配置覆盖；请自行保留备份。
- 规则与场景不会跨机器同步；它们只是本机 `state\` 中的文件，需要备份时请连同 `apps\` 一起复制。

## 非目标

- 不做通用工作流编排（「A 完成后启动 B」）；这类多步逻辑请写在项目自己的启动脚本里，或用一个手动场景组合目标。
- 不做任意命令定时执行；自动化只操作 `apps\` 中已登记的项目。
- 不接管应用进程的生命周期：Hub 关闭或守护进程退出不会停止由项目脚本拉起的服务。
- 不联网、不依赖外部调度器；所有状态保存在本机文件中。
