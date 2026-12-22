# 脚本合规矩阵（示例）

> 文档导航：[README](../README.md) · [脚本契约](SCRIPT-SPEC.md) · [接入指南](ONBOARDING.md)

> 本文是仓库自带夹具 `tests\fixture\apps` 的报告，用来展示 lint 的输出格式与规则目录，不代表任何实际项目。
> 重新生成：运行 `hub-cli --apps tests\fixture\apps lint --md`，把输出以 UTF-8 编码保存为本文件。

> 由 `hub-cli lint --md` 生成，规则见 [SCRIPT-SPEC.md](SCRIPT-SPEC.md)。
> 生成时间: 2026-12-15 · 运行期检查: 否

| 项目 | error | warn | info | 结论 |
|---|---:|---:|---:|---|
| demo-app | 0 | 0 | 1 | 通过 |
| demo-service | 0 | 0 | 1 | 通过 |

## 明细

| 规则 | 级别 | 项目 | 位置 | 问题 |
|---|---|---|---|---|
| LSC-064 | info | demo-app | apps\demo-app.json | 未配置 run.restart |
| LSC-064 | info | demo-service | apps\demo-service.json | 未配置 run.restart |

## 规则表

| 规则 | 要求 |
|---|---|
| LSC-001 | manifest 必须通过 validate |
| LSC-002 | 引用的脚本必须存在 |
| LSC-012 | status 退出码必须与 state 一致（running=0，其余非 0） |
| LSC-013 | status -Json 只能输出一个 JSON 对象 |
| LSC-014 | status JSON 应含 schema/id/state，id 应与 manifest 一致 |
| LSC-015 | status 应在 10 秒内返回（超过 5 秒告警） |
| LSC-016 | status 正常路径不应向 stderr 写内容 |
| LSC-017 | 脚本引用同目录文件时应用自身目录定位（启发式） |
| LSC-020 | 被调用的脚本不得等待输入或做固定等待 |
| LSC-021 | 脚本不得自行提权（用 manifest 的 elevated） |
| LSC-030 | .ps1 必须是 UTF-8 with BOM |
| LSC-031 | .cmd/.bat 必须是纯 ASCII |
| LSC-032 | .cmd/.bat 必须是 CRLF 且无 BOM |
| LSC-040 | 启动脚本每次清空日志（.ps1 启发式告警） |
| LSC-050 | 命令里不要硬编码用户绝对路径 |
| LSC-051 | 命令里不要用 shell 条件连接符（&& / ||） |
| LSC-060 | timeoutSeconds 建议在 10..900 秒之间 |
| LSC-061 | 声明了 ports 就必须声明 health |
| LSC-062 | 端口不能被多个项目同时声明 |
| LSC-063 | statusJson 必须对应脚本里的 -Json 开关 |
| LSC-064 | 缺少 restart 时 restart 会退化为 stop+start |
| LSC-065 | run.log 目前读不到日志（目录存在为提示，路径不存在为告警） |
| LSC-070 | service 项目必须有 run.status |
| LSC-071 | 非 service 项目声明了 run.stop / run.status（告警） |
| LSC-072 | process 项目必须有 expectProcess |
