# GitHub 自动发布

工作流：`.github/workflows/net48-release.yml`

## 触发

- 推送版本标签 `v0.3.48.9` 之类的标签。
- 手动 `workflow_dispatch`，填写版本号，可选择是否发布服务端。
- 创建 `release/net48/<四段版本号>` 分支也可请求发布：`net48-publish.yml` 校验分支版本与项目版本一致后，调用同一个 `net48-release.yml`，启用服务端签名更新发布。该入口只调用 Actions，不接触私有发布凭据。

## 行为

- **GitHub Release**：只上传无 Key 的公开客户端 ZIP 和 `release-info.json`。
- **服务端 net48 feed**：仅当仓库 Secrets 配置完整时执行：
  - 使用 `CURSEFORGE_PROJECT_KEY` 构建带 Key 的客户端；
  - 使用 `UPDATE_SIGNING_KEY_PEM` 生成签名 feed；
  - 通过 SSH 将 ZIP 和签名清单发布到站点的 net48 更新目录。
  - 带 Key ZIP 不会进入 GitHub Release。
- 服务端部署脚本会拒绝降级、校验 ZIP/feed 哈希、保留旧 feed 备份，并支持重复执行同一 feed。
- 部署后的公网验签作业只读，遇到短暂的下载故障可单独重跑。也可在对应源码提交上创建 `verify/net48/<四段版本号>` 分支，仅验证当前线上清单、客户端 ZIP 和签名，不会重新签名或上传。验签和版本不符会直接失败。

## Secrets

| Secret | 说明 |
| --- | --- |
| `CURSEFORGE_PROJECT_KEY` | CurseForge 项目 Key，仅注入带 Key 构建；不能打印或写入源码 |
| `UPDATE_SIGNING_KEY_PEM` | 更新签名私钥（ECDSA P-256 PKCS#8 PEM），由 `sign-update-feed.ps1` 校验指纹后使用 |
| `DEPLOY_SSH_KEY` | 允许写入 feed 目录的 SSH 私钥 |
| `DEPLOY_KNOWN_HOSTS` | 固定 SSH 主机密钥行，避免首次连接信任 |
| `DEPLOY_HOST` | SSH 主机名或地址 |
| `DEPLOY_USER` | 有发布权限的 SSH 账号 |
| `DEPLOY_ROOT` | 站点根目录，包含 `wwwroot` 和 `backups`，例如 `/srv/launcher` |

### 从旧版工作流迁移

首次使用新版服务器发布、安装包补发或预览组件发布前，请在仓库的 Actions Secrets 中显式设置 `DEPLOY_HOST`、`DEPLOY_USER` 和 `DEPLOY_ROOT`。沿用现有服务的配置，无需迁移服务器文件。根目录使用绝对路径，不加末尾斜杠。每级目录以英文字母、数字或下划线开头，其余字符可包含点和连字符。远端脚本的最后一个参数是这个根目录。

公开包的构建和发布不依赖这三项设置。主发布流程缺少服务器配置时会跳过服务器发布。预览组件发布前会先检查配置和主机密钥。

## 原理图预览扩展

推送 `net48` 只运行客户端构建与测试。客户端和预览扩展独立发布。更新启动器不会自动安装或更新可选扩展。

1. 在仓库 Actions Secrets 中配置 `SCHEMATIC_PREVIEW_SIGNING_KEY_PEM`。使用与 `CMUmcl/Content/SchematicPreviewPublicKey.pem` 匹配的原始 ECDSA P-256 PKCS#8 PEM 私钥。部署沿用上表的五项 `DEPLOY_*` 配置。请勿使用启动器签名密钥，也不要将私钥写入仓库、构建产物或日志。
2. 在已合入 `net48` 的提交上创建 `release/schematic-preview/<三段版本号>` 分支，版本须与 `components/schematic-preview/Cargo.toml` 一致。创建分支即请求发布。工作流在独立作业中测试、构建、签名并验证插件，将 ZIP 和清单上传至 `schematic-preview-<版本号>` Release，再调用部署工作流。已有的同版本 Release 会直接进入验证与部署流程。
3. 部署先上传包，再切换清单。工作流回读公开文件，核对版本、字节和两个签名。完成后，在启动器的“原理图 → 预览扩展”中检查更新并确认安装。

缺少配置时补齐后可重跑失败的作业。如已有签名 Release，也可手动运行 `schematic preview channel` 并指定 `release_tag`。不填写标签或推送 `codex/schematic-preview-channel` 只检查部署连接。

如已从本地签名并部署到服务器，请保留原始 `release/schematic-preview/<版本>` 分支。在同一版源码上创建 `sync/schematic-preview/<版本>` 分支可校验仓库签名密钥、下载并验证线上文件，再将同一份 ZIP 和签名清单同步到 GitHub Release。同步不会重新签发清单或写入服务器，已有的 Release 只做内容比对。

## 本地脚本

- `scripts/package-net48-release.ps1`：按已构建输出生成 ZIP，并检查是否携带 Key 资源。
- `scripts/sign-update-feed.ps1`：生成与客户端 `UpdateProtocol` 一致的签名信封；会拒绝不匹配客户端固定公钥的私钥。
- `scripts/deploy-net48-feed.sh`：在服务器上原子替换 feed、校验哈希、拒绝降级。

不要把带 Key 的 ZIP、私钥、`CURSEFORGE_PROJECT_KEY` 或 SSH 私钥提交到仓库或上传到 GitHub Release。

## Installer

- GitHub Release: no-key ZIP plus `CMUmcl-<version>-setup.exe`. The wizard allows a custom install directory, creates Start Menu and optional desktop shortcuts, and keeps `sandbox-data` on uninstall.
- Server downloads: keyed `CMUmcl-<version>-setup-full.exe` under `https://csumcl.mcapcs.cn/downloads/`.
- Build scripts: `scripts/build-net48-installer.ps1` and `installer/CMUmcl.iss`.
- Installers are unsigned; Windows SmartScreen may warn until a trusted signing certificate is configured.
