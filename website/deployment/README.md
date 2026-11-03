# sdown.123756.xyz 源站部署

目标为 `ssh fwd`（120.24.235.17），沿用已安装的 Caddy 2.11.4，不使用容器，不改动既有站点。

已于 **2026-11-03 19:14（北京时间）**完成首次上线及公网验收：[https://sdown.123756.xyz/](https://sdown.123756.xyz/)。**19:32 已发布 v1.0.1**，含客户端检查更新。

当前部署：

- `/var/www/simpledownloader/releases/20261103T113206Z-1.0.1`：当前完整静态发布目录；`releases/20261103-1.0.0` 保留用于回滚。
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

## 发布 v1.0.1 与后续版本

v1.0.1 已使用本目录 `publish.sh` 验证版本、包大小/SHA-256 和历史文件不可变性后原子发布，没有 reload Caddy。公网页面、FAQ 与 latest.json 均为 v1.0.1；完整公网包为 **52,832,428 字节**，SHA-256 为 `4438dab5c836780c1b8d5c4690c62f382c23cc9ce09498ffc04d361d6ae485c5`。公网 Range 206/1024 字节、缺失包 404、旧 v1.0.0 URL 200 均通过；真实客户端检查 v1.0.1 返回已最新，模拟旧客户端 v1.0.0 返回存在新版本。安装包用 7-Zip 隔离提取核验应用 FileVersion 为 1.0.1.0，包含迅雷引擎与自包含运行时；未运行安装程序或覆盖用户安装。

后续版本可上传归档和脚本后执行 `bash /tmp/simpledownloader-publish.sh <版本> <归档路径>`。脚本自动生成唯一 release 目录、保留历史下载、原子切换 current，并输出旧路径用于回滚。新版本必须使用新的文件名；禁止覆盖已发布安装包。

本地先生成正确版本安装包，再运行 `build-website.ps1 -Version 1.0.1`。该脚本校验安装包内部版本，生成匹配的 HTML 和 latest.json，并保留输出目录里的旧版本下载。仅部署 `bin/website` 的公开内容，勿上传项目配置或用户数据。

```powershell
.\build-installer.ps1 -Version 1.0.1
.\build-website.ps1 -Version 1.0.1
tar.exe -czf "$env:TEMP\simpledownloader-website-1.0.1.tar.gz" -C bin/website index.html styles.css site.js robots.txt latest.json assets downloads
scp "$env:TEMP\simpledownloader-website-1.0.1.tar.gz" fwd:/tmp/simpledownloader-website-1.0.1.tar.gz
```

在 `ssh fwd` 中执行以下原子切换步骤；之后版本替换版本号和目录名，目录须是新的唯一目录：

```bash
set -euo pipefail
root=/var/www/simpledownloader
release="$root/releases/20261103-1.0.1"
test ! -e "$release"
install -d -m 755 "$release"
tar -xzf /tmp/simpledownloader-website-1.0.1.tar.gz -C "$release"
# 即使本地从干净输出目录构建，也保留线上全部历史版本下载链接。
cp -an "$root/current/downloads/." "$release/downloads/"
find "$release" -type d -exec chmod 755 {} +
find "$release" -type f -exec chmod 644 {} +
(cd "$release/downloads" && sha256sum --check SimpleDownloader-Setup-1.0.1-win-x64.exe.sha256)
ln -s "$release" "$root/current.next"
mv -Tf "$root/current.next" "$root/current"
```

只切换符号链接，不重载 Caddy。保留旧 release，可用相同 `ln -s` + `mv -Tf` 步骤将 current 指回旧目录回滚。发布后从公网核对 latest.json 的版本、下载地址、大小和 SHA-256，再检查旧 v1.0.0 下载地址仍能访问；不要覆盖相同版本文件名的既有安装包。

参考 [Caddy 官方 file_server 实现](https://github.com/caddyserver/caddy/blob/master/modules/caddyhttp/fileserver/staticfiles.go) 的标准 Range、ETag、条件请求和 404 处理，没有增加自定义下载协议。
