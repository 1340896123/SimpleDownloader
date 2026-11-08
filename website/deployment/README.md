# sdown.123756.xyz 源站部署

目标为 `ssh fwd`（120.24.235.17），沿用已安装的 Caddy 2.11.4，不使用容器，不改动既有站点。

已于 **2026-11-03 19:14（北京时间）**完成首次上线及公网验收：[https://sdown.123756.xyz/](https://sdown.123756.xyz/)。当天 **19:32 发布 v1.0.1**，含客户端检查更新；**2026-11-05 20:14 发布 v1.0.2**，更新 Qt 界面并修复下载速度闪零；**2026-11-08 17:47 发布 v1.0.3**，新增右键菜单与复制入口，并发布文件打开和同名下载处理。

当前部署：

- `/var/www/simpledownloader/releases/20261108T094755Z-1.0.3`：当前完整静态发布目录。
- `/var/www/simpledownloader/releases/20261105T121421Z-1.0.2`：本次切换前的目录，保留用于回滚；v1.0.0 和 v1.0.1 的 release 及下载同样保留。
- `/var/www/simpledownloader/current`：指向该版本的符号链接；后续发布切换此链接，保留旧版本安装包链接。
- `/etc/caddy/simpledownloader.Caddyfile`：已激活的本站配置，与本目录 `sdown.Caddyfile` 相同。
- `/etc/caddy/Caddyfile`：已追加本站独立 import，通过验证并成功 reload。
- `/etc/caddy/Caddyfile.before-simpledownloader-20261103T111257Z`：激活前主配置备份。

用户自行在 Cloudflare 添加 DNS，权威查询已确认 `sdown.123756.xyz A 120.24.235.17`，TTL 300 秒，当前为 DNS only。本次没有操作 Cloudflare 登录、Token 或 DNS。后续用户可自行启用 Proxied，无需改动源站配置。

Caddy 已通过标准 ACME 自动取得受信任的 Let's Encrypt YE2 证书，SAN 为 `sdown.123756.xyz`，有效期至 **2027-02-01 18:14（北京时间）**，由 Caddy 自动续期。公网 TLS 1.3 验证通过，没有跳过证书校验。不要为本站降低 Cloudflare 的 TLS 验证等级。

首次激活已执行的命令（后续仅发布静态文件无需再次激活）：

```powershell
scp website/deployment/activate.sh fwd:/tmp/simpledownloader-activate.sh
ssh fwd 'bash /tmp/simpledownloader-activate.sh'
```

激活脚本重新合并当前配置，先验证，再备份并 reload；失败则还原。不要直接把历史候选配置覆盖到主 Caddyfile，以免覆盖其他站点期间新增的配置。

服务器和公网均已验证：HTML 200/no-cache，更新 JSON 200/no-store，安装包 Range 206、正确 Content-Range、ETag 条件请求 304、完整响应 SHA-256/字节数与 manifest 一致，缺失路径及缺失安装包真实 404/no-store。公网重新下载的 v1.0.0 安装包为 52,807,521 字节，SHA-256 为 `eca20fa447f1b737cb783b44036d25d40082b213ff55baa86bda2645206a451c`。既有站点 HTTPS 仍为 200，Caddy 服务正常。临时回环测试服务已关闭。

## 发布 v1.0.3

**2026-11-08 17:47:55（北京时间）**使用 `publish.sh` 核验版本、安装包大小 / SHA-256 及历史文件不可变性后，将 `current` 原子切换到 `releases/20261108T094755Z-1.0.3`，没有重载 Caddy。源码 `master` 与注释标签 `v1.0.3` 已推送；标签指向发布准备提交 `c408edf`。[GitHub Release](https://github.com/1340896123/SimpleDownloader/releases/tag/v1.0.3) 已正式发布同一安装包及校验文件，并设为 Latest。

安装包为 **42,715,823 字节**，SHA-256 为 `980355212c88b8dcf71c6cc2d8dd475b3f8de04c66f8c6a4a9c9ea79e592cd87`。本次包含任务右键菜单、详情复制下载链接和列表 `Ctrl+C`；已完成任务支持双击 / Enter 打开，打开目录可定位已有文件；同名目标可选择别名下载、重新下载或取消。

构建和包验证通过：Qt 相关回归报告 **13 passed / 0 failed**（含初始化及清理）；.NET 后端 `--no-downloads` 检查通过；7-Zip 完整性与隔离解包通过，55 个运行时文件逐一 SHA-256 与发布目录一致，前后端 FileVersion 为 **1.0.3.0**、安装程序 ProductVersion 为 **1.0.3**，包中没有代理配置、下载历史或其他用户配置。既有 `revealDownloadedFile` 资源管理器实选测试返回 `paths=[]` 并在退出时出现 `0xc0000374`，独立构建的未修改版本同样失败，未计入本轮通过项；本轮未重新执行真实下载集成测试。

公网验收通过：HTML 为 v1.0.3 且哈希正确，200/no-cache；`latest.json` 与本地构建 manifest 一致，200/no-store；完整公网下载的包大小和 SHA-256 与本地及 GitHub asset digest 一致；Range 为 206、1024 字节，Content-Range 正确；缺失安装包为 404/no-store。历史 v1.0.0、v1.0.1、v1.0.2 安装包 URL 均为 200、原大小保持不变，旧 release 保留，Caddy 为 active。

**17:49（北京时间）本机更新完成**：先在本地备份正式安装目录、下载历史和现有配置，再正常关闭旧实例使其保存退出；静默更新 `%LOCALAPPDATA%\Programs\SimpleDownloader` 的安装程序退出码为 0，前后端版本和 SHA-256 与已发布的 v1.0.3 产物一致。安装目录代理配置哈希不变，`%LOCALAPPDATA%\SimpleDownloader` 中的 4 条任务标识和并行数保留。已从正式安装目录启动新版主窗口及其 .NET 后端，窗口可见且响应正常；桌面和开始菜单继续使用该正式安装入口。旧便携目录和其中的配置保留，未迁移或覆盖不同目录的代理设置。

### 历史发布 v1.0.2

**2026-11-05 20:14（北京时间）**使用本目录 `publish.sh` 验证版本、包大小/SHA-256 和历史文件不可变性后原子切换 `current`，没有 reload Caddy。安装包为 **42,688,866 字节**，SHA-256 为 `4a4e319fb4412e405abf9e2dcac7c09e31cc4b5560c589b3fa6b817ca66b6cbb`。本次发布包含 Qt 6 Widgets 界面和 .NET 8 后端，以及下载速度/P2P 速度的 3 秒滑动窗口统计；持续停止传输后速度归零，暂停和完成立即归零。

本地构建的 7 项 Qt 检查通过。安装包通过 7-Zip 完整性检查和隔离提取验证，安装程序 ProductVersion 为 1.0.2，前后端 FileVersion 均为 1.0.2.0，提取后的前后端与构建产物哈希一致，Qt、应用本地 MSVC CRT、自包含 .NET 后端和迅雷引擎完整，未混入代理口令或用户配置。从包内提取的后端执行速度及 RPC 集成检查，覆盖真实 SDK 分批计数不闪零、源站停流归零及恢复、暂停/重启/续传/完成清零、并发队列、EOF 保存恢复和文件 SHA-256，全部通过；未运行安装程序或覆盖用户安装。

**20:15:13 公网验收通过**：HTML 为 v1.0.2 且校验值正确，200/no-cache；`latest.json` 与构建 manifest 一致，200/no-store；完整下载的新包大小及 SHA-256 与本地一致；安装包 HEAD 200、Range 206/1024 字节及 Content-Range 正确、ETag 条件请求 304；缺失安装包返回真实 404/no-store。旧 v1.0.0 和 v1.0.1 URL 仍为 200，原始大小及 SHA-256 保持不变。真实客户端检查 v1.0.2 返回已最新，模拟 v1.0.0 返回存在新版；Caddy 服务保持 active。

### 历史发布 v1.0.1

v1.0.1 已使用本目录 `publish.sh` 验证版本、包大小/SHA-256 和历史文件不可变性后原子发布，没有 reload Caddy。公网页面、FAQ 与 latest.json 均为 v1.0.1；完整公网包为 **52,832,428 字节**，SHA-256 为 `4438dab5c836780c1b8d5c4690c62f382c23cc9ce09498ffc04d361d6ae485c5`。公网 Range 206/1024 字节、缺失包 404、旧 v1.0.0 URL 200 均通过；真实客户端检查 v1.0.1 返回已最新，模拟旧客户端 v1.0.0 返回存在新版本。安装包用 7-Zip 隔离提取核验应用 FileVersion 为 1.0.1.0，包含迅雷引擎与自包含运行时；未运行安装程序或覆盖用户安装。

## 后续发布

后续版本可上传归档和脚本后执行 `bash /tmp/simpledownloader-publish.sh <版本> <归档路径>`。脚本自动生成唯一 release 目录、保留历史下载、原子切换 current，并输出旧路径用于回滚。新版本必须使用新的文件名；禁止覆盖已发布安装包。

本地先生成正确版本安装包，再运行 `build-website.ps1 -Version 1.0.3 -OutputDirectory bin/website-1.0.3`。该脚本校验安装包内部版本，生成匹配的 HTML 和 latest.json；使用独立输出目录避免本地旧包混入，发布脚本从线上保留历史下载。仅部署该目录的公开内容，勿上传项目配置或用户数据。下例记录本次版本，后续发布时替换版本号。

```powershell
.\build-qt.ps1
.\build-installer.ps1 -Version 1.0.3 -PublishedDirectory bin\qt
.\build-website.ps1 -Version 1.0.3 -OutputDirectory bin\website-1.0.3
tar.exe -czf "$env:TEMP\simpledownloader-website-1.0.3.tar.gz" -C bin/website-1.0.3 index.html styles.css site.js robots.txt latest.json assets downloads
scp "$env:TEMP\simpledownloader-website-1.0.3.tar.gz" fwd:/tmp/simpledownloader-website-1.0.3.tar.gz
```

在 `ssh fwd` 中执行以下原子切换步骤；之后版本替换版本号和目录名，目录须是新的唯一目录：

```bash
set -euo pipefail
root=/var/www/simpledownloader
release="$root/releases/$(date -u +%Y%m%dT%H%M%SZ)-1.0.3"
test ! -e "$release"
install -d -m 755 "$release"
tar -xzf /tmp/simpledownloader-website-1.0.3.tar.gz -C "$release"
# 即使本地从干净输出目录构建，也保留线上全部历史版本下载链接。
cp -an "$root/current/downloads/." "$release/downloads/"
find "$release" -type d -exec chmod 755 {} +
find "$release" -type f -exec chmod 644 {} +
(cd "$release/downloads" && sha256sum --check SimpleDownloader-Setup-1.0.3-win-x64.exe.sha256)
ln -s "$release" "$root/current.next"
mv -Tf "$root/current.next" "$root/current"
```

只切换符号链接，不重载 Caddy。保留旧 release，可用相同 `ln -s` + `mv -Tf` 步骤将 current 指回旧目录回滚。发布后从公网核对 latest.json 的版本、下载地址、大小和 SHA-256，再检查旧 v1.0.0、v1.0.1、v1.0.2 下载地址仍能访问；不要覆盖相同版本文件名的既有安装包。

参考 [Caddy 官方 file_server 实现](https://github.com/caddyserver/caddy/blob/master/modules/caddyhttp/fileserver/staticfiles.go) 的标准 Range、ETag、条件请求和 404 处理，没有增加自定义下载协议。
