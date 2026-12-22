# 代码签名

> 文档导航：[README](../README.md) · [安装](INSTALL.md) · [发布](RELEASING.md)

Launcher Hub 的安装包默认**没有 Authenticode 签名**。这不影响功能，但 Windows 会在首次运行时显示「未知发布者」，SmartScreen 也可能拦截下载来的 exe。本文说明现状、可选方案，以及如何让构建和 CI 自动签名。

## 当前状态

- `dist\launcher-hub-<版本>-setup.exe`：未签名（除非构建时传入 `-Sign` 或 CI 配置了证书）。
- `bin\hub.exe`、`bin\hub-cli.exe`、`bin\uninstall.exe`：未签名。
- 便携包里的 exe 与安装包内的 payload 同样未签名。
- 发布说明会明确写出 `The installer is not Authenticode-signed.`，不会把未签名说成已签名。

验证任意文件：

```powershell
Get-AuthenticodeSignature .\dist\launcher-hub-0.15.0-setup.exe |
    Format-List Status, StatusMessage, SignerCertificate
```

`Status` 为 `NotSigned` 表示没有签名；自签名证书通常显示 `UnknownError`，这是证书链不受信任，不是文件损坏。

## 可选方案

| 方案 | 大致成本 | SmartScreen | 适合 |
|---|---|---|---|
| 不签名 | 0 | 首次运行提示「未知发布者」 | 自用、内网、源码分发 |
| 自签名证书 | 0 | 仍然提示，且其他机器默认不信任 | 内部测试签名流程 |
| OV 代码签名证书 | 约 $200–400/年 | 需要下载/安装量积累声誉，初期仍可能提示 | 个人/小团队公开发布 |
| EV 代码签名证书 | 约 $300–600/年 | 通常立即获得较高信誉 | 希望减少拦截的商业发布 |
| Azure Trusted Signing | 约 $9.99/月起 | 取决于证书与声誉 | 已在 Azure 生态、希望托管密钥 |

注意：

- 2018 年后签发的代码签名证书私钥必须存放在硬件令牌或云 HSM 中，不能导出成普通 PFX。购买前确认 CI 如何使用密钥。
- 自签名证书只适合验证流水线，**不要**拿它给公开下载的安装包签名，否则用户看到的仍是不可信发布者。
- 签名不能替代校验和。Release 同时提供 `SHA256SUMS.txt`，下载后仍应校验。

## 在 CI 中启用签名

仓库 Secrets 中配置以下任意一组：

| Secret | 说明 |
|---|---|
| `SIGN_PFX_BASE64` | PFX 文件的 Base64 文本（单行） |
| `SIGN_PFX_PASSWORD` | PFX 密码 |
| `SIGN_PFX_THUMBPRINT` | 可选；证书指纹，用于在证书存储中选证书 |

也接受 Hiddify 风格的别名：

- `WINDOWS_SIGNING_KEY` → `SIGN_PFX_BASE64`
- `WINDOWS_SIGNING_PASSWORD` → `SIGN_PFX_PASSWORD`

工作流检测到证书后：

1. `build.ps1 -Target setup -Sign` 先做证书预检，失败即中止；
2. 先签 `bin\hub.exe`、`bin\hub-cli.exe`、`bin\uninstall.exe`，再打进安装包 payload；
3. 编译 `setup.exe` 后再签外层安装包；
4. `tools\sign.ps1 -VerifyOnly -RequireSigned` 复核安装包与两个主程序；
5. 发布说明写入签名者主题与状态。

没有配置证书时，工作流打印明确警告并以未签名方式发布，不会静默假装已签名。

### 生成 Base64

在持有 PFX 的机器上：

```powershell
$bytes = [IO.File]::ReadAllBytes('C:\keys\launcher-hub.pfx')
[Convert]::ToBase64String($bytes) | Set-Clipboard
```

把剪贴板内容存进 `SIGN_PFX_BASE64`，密码存进 `SIGN_PFX_PASSWORD`。不要把 PFX、密码或 Base64 文本提交进仓库。

## 本地签名

```powershell
# 用 PFX 构建并签名安装包（setup 的 payload 内的 exe 也会先签）
.\build.ps1 -Target setup -Sign -SignPfx C:\keys\launcher-hub.pfx -SignPassword '***'

# 构建并签便携包：-Sign 会构建程序，然后把 zip 内的 exe/dll 签好再重新打包
.\tools\make-portable.ps1 -Sign -SignPfx C:\keys\launcher-hub.pfx -SignPassword '***'

# 只签名已有文件
.\tools\sign.ps1 -Path .\dist\launcher-hub-0.15.0-setup.exe `
    -PfxPath C:\keys\launcher-hub.pfx -Password '***'

# 用证书存储里的指纹
.\tools\sign.ps1 -Path .\bin\hub.exe -Thumbprint ABC123...

# 只验证，不签名
.\tools\sign.ps1 -Path .\dist\launcher-hub-0.15.0-setup.exe -VerifyOnly -RequireSigned
```

`sign.ps1` 也读取环境变量：

```powershell
$env:LAUNCHER_HUB_SIGN_PFX = 'C:\keys\launcher-hub.pfx'
$env:LAUNCHER_HUB_SIGN_PASSWORD = '***'
$env:LAUNCHER_HUB_SIGN_THUMBPRINT = 'ABC123...'
```

设置了 `LAUNCHER_HUB_SIGN_PFX` 或 `LAUNCHER_HUB_SIGN_PFX_BASE64` 后，`release.ps1` 会自动给安装包签名。

## 签名细节

- 默认使用 `signtool.exe sign /fd SHA256 /td SHA256 /tr http://timestamp.digicert.com`，带时间戳，证书过期后签名仍然有效。
- `-NoTimestamp` 只用于离线测试；没有时间戳的签名在证书过期后失效。
- 目录或 zip 会递归处理内部文件；便携包会先解包、签 exe/dll、再重新打包。
- 已经签过的文件默认跳过；`-Force` 强制重签。
- 找不到 `signtool.exe` 或证书无效时默认失败，`-AllowUnsigned` 才允许继续（仅供明确接受未签名的场景）。
- 签名失败会以非零退出码结束构建，不会产出「一半签名」的安装包。

## 常见问题

**`No certificates were found`**
证书指纹不对，或证书不在当前用户的 `Cert:\CurrentUser\My`。用 `Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert` 查看。

**`The specified PFX password is not correct`**
`SIGN_PFX_PASSWORD` 与导出 PFX 时设置的密码不一致。重新导出，或更新 Secret。

**时间戳服务器超时**
CI 访问 `timestamp.digicert.com` 失败。重试，或把 `-TimestampUrl` 指向可达的 RFC 3161 服务；不要在正式发布中省略时间戳。

**签名后 SmartScreen 仍然拦截**
新证书没有声誉，或者下载量太少。EV 证书、持续使用同一证书发布、提供校验和与源码，都能逐步改善。签名不是「绕过 SmartScreen」的保证。

**Azure Trusted Signing**
当前脚本走 `signtool` + PFX/证书存储。Azure Trusted Signing 使用 `signtool` 的 `/dlib` 与元数据文件，或 Azure 的签名客户端，需要在 `sign.ps1` 中增加一条签名路径；在接入前不要把 Trusted Signing 的证书当成 PFX 配置。
