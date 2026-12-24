# 发布流程

> 文档导航：[README](../README.md) · [安装](INSTALL.md) · [签名](SIGNING.md) · [变更记录](CHANGELOG.md) · [验证](VERIFICATION.md)

发布由脚本和 GitHub Actions 共同完成：本地一条命令完成版本号、构建、全量测试、标签与推送；CI 在 `windows-latest` 上重新构建、重新测试、生成校验和与发布说明，然后创建或刷新 Release。

## 一条命令发版

```powershell
# 从干净的工作区发一个补丁版本
.\tools\release.ps1 -Bump patch

# 指定版本（必须大于当前版本）
.\tools\release.ps1 -Version 0.15.1

# 只构建、测试、打标签，不推送
.\tools\release.ps1 -Bump patch -NoPush
```

脚本按顺序做这些事：

1. 检查工作区是否干净（`-Force` 才允许带未提交改动）；
2. 计算新版本，写入 `src\Core\HubInfo.cs`、`src\App\AssemblyInfo.cs`、`src\Cli\AssemblyInfo.cs` 与 `Directory.Build.props`；
3. 先发布自包含 Avalonia 安装负载，再用 `build.ps1 -Target setup -AvaloniaZip ...` 产出安装包；配置了证书时自动 `-Sign`；
4. `tools\make-portable.ps1 -SkipBuild` 产出便携包；
5. 跑 `tests\smoke.ps1`、`dashboard.ps1`、`ui.ps1`、`installer.ps1`、`release.ps1`；
6. 写 `dist\SHA256SUMS.txt` 与 `dist\release-notes.md`；
7. `git add -A`、提交 `release: Launcher Hub <版本>`、创建 annotated tag `v<版本>`；
8. 推送分支和标签（`-NoPush` 可跳过）。

推送标签后，[.github/workflows/release.yml](../.github/workflows/release.yml) 自动发布。发布脚本本身不调用 GitHub API，因此没有 `gh` 也能用。

## CI 做什么

| 触发 | 构建 | 测试 | 发布 |
|---|---|---|---|
| push `main` | 安装包 + 便携包 | 全部 | 刷新移动标签 `draft` 的预发布 |
| push `v*` | 安装包 + 便携包 | 全部 | 创建/刷新正式 Release |
| pull request | 安装包 + 便携包 | 全部 | 不发布 |
| 手动 dispatch | 安装包 + 便携包 | 全部 | 不发布 |

标签和源码版本必须一致：tag `v0.15.0` 要求 `HubInfo.Version == "0.15.0"`，否则 CI 在第一步就失败。

### 正式 Release

标签构建成功后：

- `dist\launcher-hub-<版本>-setup.exe`
- `dist\launcher-hub-<版本>-portable.zip`
- `dist\launcher-hub-<版本>-avalonia-win-x64.zip` / `linux-x64` / `osx-arm64`（跨平台预览版）
- `dist\SHA256SUMS.txt`
- 发布说明 `release-notes.md`

如果同名 Release 已存在，CI 用 `gh release upload --clobber` 替换附件，并更新说明，不会产生重复 Release。

### draft 通道

每次 push `main`，CI 删除旧的 `draft` Release 和标签，再以当前提交为目标创建新的 `draft` 预发布。它用于「最新构建马上能下载」，不占用版本号。正式发版不受影响。

## 发布说明

`tools\release-notes.ps1` 生成 Markdown：

- 从 `HubInfo.cs` 读版本；
- 只列出 `dist\` 中实际存在的资产；缺 portable 时跳过并 warning，不生成坏链接；
- 每个资产带大小与 SHA-256；
- 检测安装包与 `bin\hub.exe` 的 Authenticode 状态；
- 用上一个 tag 到当前提交的提交标题生成变更列表，并给出 compare 链接；
- 模板在 `docs\RELEASE_NOTES.md`，中文文案在 `docs\release-notes.strings.json`。

本地预览：

```powershell
.\tools\release-notes.ps1 -Version 0.15.0 -Tag v0.15.0 -Output dist\release-notes.md
Get-Content dist\release-notes.md -Encoding UTF8
```

## 手动发布

不跑 `release.ps1` 时：

```powershell
# 1. 四处版本号改为同一版本
#    src\Core\HubInfo.cs
#    src\App\AssemblyInfo.cs
#    src\Cli\AssemblyInfo.cs
#    Directory.Build.props

# 2. 构建与测试（先把自包含 Avalonia 负载嵌入安装包）
.\tools\publish-avalonia.ps1 -Runtime win-x64 -SelfContained -Output build\avalonia-installer-payload
Compress-Archive -Path build\avalonia-installer-payload\* -DestinationPath build\avalonia-installer.zip -Force
.\build.ps1 -Target setup -AvaloniaZip build\avalonia-installer.zip
.\tools\make-portable.ps1 -SkipBuild
.\tests\smoke.ps1
.\tests\dashboard.ps1
.\tests\ui.ps1
.\tests\installer.ps1
.\tests\release.ps1

# 3. 提交、打标签、推送
git add -A
git commit -m "release: Launcher Hub 0.15.0"
git tag -a v0.15.0 -m "Launcher Hub 0.15.0"
git push origin HEAD
git push origin v0.15.0
```

## 签名

签名是可选步骤，配置方式见 [SIGNING.md](SIGNING.md)。没有证书时构建和发布都正常，只是安装包未签名，发布说明会明确标注。

## 校验下载

```powershell
# Windows
Get-FileHash .\launcher-hub-0.15.0-setup.exe -Algorithm SHA256
Get-Content .\SHA256SUMS.txt
```

两个值应完全一致（不区分大小写）。

## 回滚

GitHub Release 可以编辑为 draft 或删除：

```powershell
gh release edit v0.15.0 --draft
gh release delete v0.15.0 --yes --cleanup-tag
```

标签删除后，本地用 `git tag -d v0.15.0` 清理。已经下载的安装包不会消失，必要时发布一个修复版本，而不是重用同一个版本号。

## 排错

**`tag vX does not match vY`**
`HubInfo.cs` 没改，或 tag 打错。改源码后重新提交并移动标签（`git tag -f`），或删掉错误标签重打。

**推送失败**
本机到 `github.com:443` 的 HTTPS 可能被代理挡住。可以临时改用 SSH：

```powershell
git remote set-url origin ssh://git@github.com/xgs87762GH/launcher-hub.git
git push origin HEAD --tags
```

CI 本身在 GitHub 内部网络，不受本机代理影响。

**CI 在 installer 测试失败**
先看失败断言与 `install.log`；本地用同一 `dist\...-setup.exe` 跑 `tests\installer.ps1` 复现。安装器测试使用独立的 `LauncherHub.Test` 应用 id 和临时目录，不会碰真实安装。

**Release 已存在但附件不更新**
确认 workflow 有 `contents: write` 权限，且 `GH_TOKEN` 是默认 `github.token`。组织仓库可能需要在 Settings → Actions 中允许创建 Release。

**draft 标签冲突**
CI 会先删 `draft` Release 和标签再创建；如果删除失败，手动执行 `gh release delete draft --yes --cleanup-tag` 后重跑。

## 相关文件

| 文件 | 作用 |
|---|---|
| `tools\release.ps1` | 本地一键发版 |
| `tools\release-notes.ps1` | 生成 Release 说明 |
| `tools\sign.ps1` | 签名 / 验证 |
| `build.ps1` | 构建安装包，`-Sign` 可选签名 |
| `tools\make-portable.ps1` | 便携包 |
| `tests\release.ps1` | 发布工具链回归 |
| `.github\workflows\release.yml` | CI 构建、测试、发布 |
| `docs\RELEASE_NOTES.md` | 发布说明模板 |
