# 安装、升级与卸载

> 文档导航：[README](../README.md) · [接入指南](ONBOARDING.md) · [自动化](AUTOMATION.md) · [发布](RELEASING.md)

Launcher Hub 有两种交付方式，功能完全一样：

| 方式 | 适合 | 怎么来 |
|---|---|---|
| 安装版 | 平时就用它、想要桌面/开始菜单入口和「设置 → 应用」里的卸载项 | 运行发布页下载的 `launcher-hub-<版本>-setup.exe` |
| 便携版 | 放在 U 盘、临时试用、不想留注册表 | 解压 `launcher-hub-<版本>-portable.zip`，双击 `bin\hub.exe` |

两种方式都**不需要管理员权限**：程序装在当前用户目录，只写 `HKCU`，不碰 `Program Files`、不装服务、不写计划任务。

## 图形安装

双击 `launcher-hub-<版本>-setup.exe`，三步：

1. **安装位置**：默认 `%LOCALAPPDATA%\Programs\LauncherHub`。如果检测到已有安装，会提示「将升级已有安装」；装在别处时也会提示旧位置的数据可以迁过来。
2. **安装选项**：桌面快捷方式、开始菜单快捷方式、开机自启（默认关）、安装完成后启动。旧位置有数据时多一个「迁移旧版本数据」。
3. **写入文件**：逐项显示进度与实时日志，完成后可直接打开安装目录。

![安装选项](shots/install-options.png)

安装内容：

```
<安装目录>\
  bin\hub.exe            主程序
  bin\hub-cli.exe        命令行
  bin\uninstall.exe      卸载程序
  bin\hub.ico            图标
  apps\                  你的项目清单（_template.json 是模板）
  state\                 设置、自动化规则、运行状态（运行后生成）
  docs\  schema\  src\  tests\  tools\
  install.json           安装记录（版本、目录、选项）
  install.log            最近一次安装/卸载的日志
```

## 静默安装与部署

适合脚本、批处理或重装系统后恢复：

```bat
launcher-hub-<版本>-setup.exe /S /D="%LOCALAPPDATA%\Programs\LauncherHub" ^
    /DESKTOP=1 /STARTMENU=1 /AUTOSTART=0 /LAUNCH=1
```

| 参数 | 含义 |
|---|---|
| `/S` | 静默模式，不显示界面；结果写日志，退出码见下 |
| `/D=<目录>` | 安装目录；默认 `%LOCALAPPDATA%\Programs\LauncherHub` |
| `/DESKTOP=0\|1` | 是否创建桌面快捷方式（默认 1） |
| `/STARTMENU=0\|1` | 是否创建开始菜单文件夹（默认 1） |
| `/AUTOSTART=0\|1` | 是否写开机自启（默认 0；**升级时未显式指定则保留当前设置**） |
| `/LAUNCH=0\|1` | 安装完成后是否启动 hub（图形默认 1；`/S` 下默认 0，显式给 1 时也会启动） |
| `/MIGRATE=0\|1` | 是否迁移旧位置的数据（默认 1） |
| `/FORCE` | 目标目录非空且不像已有安装时仍然写入 |
| `/APPID=<id>` | 覆盖应用标识（默认 `LauncherHub`，测试用 `LauncherHub.Test`） |
| `/PURGE` | 仅卸载时有效：连同 `apps` 与 `state` 一起删除 |

静默安装的退出码：`0` 成功，`2` 安装位置无效或找不到安装记录（卸载时），`3` 文件/注册表/快捷方式操作失败，`4` 目标目录非空且未加 `/FORCE`。

日志位置：

- 每次运行的完整日志：`%TEMP%\launcher-hub-setup-<时间戳>.log`
- 追加一份到安装目录的 `install.log`
- 静默模式最后一行是 `RESULT ok dir=...` 或 `RESULT fail code=... <原因>`

## 升级

直接运行新版本的 setup.exe，装到同一目录即可：

- 程序文件、文档、脚本被替换；
- `apps\*.json` 与 `state\` 原样保留（包括设置、自动化规则、场景）；
- 已有的桌面/开始菜单快捷方式被覆盖为当前路径；
- 开机自启保持原样（`Run` 键里有就继续有）；只有显式传 `/AUTOSTART=0|1` 才会改；
- 旧版本安装在别的目录时，会把 `apps` 与 `state` 复制到新位置（旧目录不删除，确认无误后可手动清理）。

升级前不需要手动卸载；`hub.exe`、`hub-cli.exe` 正在运行会被先关闭。

## 卸载

三种入口，效果一样：

- Windows「设置 → 应用 → 已安装的应用 → Launcher Hub → 卸载」；
- 开始菜单 `Launcher Hub\卸载 Launcher Hub`；
- 安装目录 `bin\uninstall.exe`。

默认**保留** `apps` 与 `state`，方便重装后继续用；想彻底清掉就在卸载页勾选「同时删除应用配置与自动化数据」，或静默执行：

```bat
"%LOCALAPPDATA%\Programs\LauncherHub\bin\uninstall.exe" /S /PURGE
```

卸载会删除程序文件、快捷方式与 `HKCU` 里的卸载项/开机自启项；卸载程序自身在窗口关闭后由系统延迟删除，安装目录里只剩数据（或全空）。

## 排错

| 现象 | 处理 |
|---|---|
| 双击 setup 没反应 | 看 `%TEMP%\launcher-hub-setup-*.log`，最后一行通常有原因 |
| 提示「目标目录不是空的」 | 换目录，或确认要覆盖后加 `/FORCE` |
| 装完启动报缺少文件 | 安装目录被安全软件拦了部分文件；关掉拦截后重装 |
| 快捷方式指向旧路径 | 重跑 setup（会覆盖快捷方式），或删掉快捷方式后重新创建 |
| 卸载后目录还在 | 默认保留数据；用 `/PURGE` 或手动删目录 |
| 想确认装的是哪一版 | `bin\hub-cli.exe --version`，或看 `install.json` 的 `version` |

## 自己构建安装包

```powershell
.\build.ps1 -Target setup
```

产物：`dist\launcher-hub-<版本>-setup.exe`（单文件，内嵌 zip payload）与 `bin\uninstall.exe`。版本号唯一来源是 `src\Core\HubInfo.cs`。回归：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tests\installer.ps1
```

脚本用 `LauncherHub.Test` 这个独立 app id 在临时目录里跑完整流程（安装 → 升级 → 保留卸载 → 清除卸载 → 非空目录守卫），不会碰真实安装和真实卸载项。
