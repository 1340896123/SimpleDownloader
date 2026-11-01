# 简易下载器

运行发布目录中的 `SimpleDownloader.exe`，输入 HTTP/HTTPS 或 magnet 链接，或者选择 `.torrent` 文件，再选择保存位置并开始下载。

本程序使用 aria2 1.37.0，不使用迅雷下载引擎或会员加速。停止下载会保留下载文件及 aria2 控制文件；再次使用相同来源和保存位置可尝试续传。BT 资源的可用性取决于种子、节点和网络。完成后不继续做种。

程序首次运行会将内嵌的 aria2 解压到当前用户的 LocalAppData 目录。`engine` 目录中的 COPYING 和 LICENSE.OpenSSL 是下载引擎的许可证；aria2 源码及发布版可从 https://github.com/aria2/aria2 获取。

Cloudflare 代理用于公网 HTTP/HTTPS 文件链接。勾选代理后输入 Worker 的 HTTPS 根地址和访问口令，磁力链接和种子请取消勾选。文件名默认使用链接最后一段，链接无法体现文件名时可手动填写。代理不支持内网或本机地址、IPv6 字面地址及需要登录态的文件。代理地址和口令会自动保存到 EXE 同目录的 `proxy.json`，口令由当前 Windows 账户加密，换账户或电脑时需要重新填写；程序目录必须可写。旧版的用户目录配置会在首次启动时迁移。Cloudflare Workers 的免费套餐有请求及资源限制，使用情况以 Cloudflare 控制台为准。

代理连接数可设置为 1 至 8，默认 4。程序会先检测文件大小和分段响应，只有至少 16 MiB 且确认支持分段时才启用并行连接，否则使用单连接。实际连接数、速度与源站、网络和 Cloudflare 限制有关；更多连接会产生更多 Worker 请求。

选择“迅雷开放 SDK”可使用官方 HTTP/HTTPS P2SP 引擎。需要提供自己应用的 App ID 和短期登录 token；token 应由自己的安全服务使用 API Key 向迅雷签发，不能把 API Key 写入客户端。登录信息不会保存。此模式使用原始链接，不经过 Cloudflare 代理，不支持磁力和种子，不覆盖已存在的目标文件。窗口显示官方任务流量中的 P2P 接收字节数，只有该值大于零才能确认实际收到 P2P 数据。SDK 接入和 P2P 能力尚未使用真实凭据验证。

官方接入流程：https://open.xunlei.com/doc/download/guide/access-flow 。API Key 安全说明：https://open.xunlei.com/doc/download/best-practices/api-key-security 。

Worker 源码和配置在 `cloudflare-worker` 目录。部署后通过 `wrangler secret put PROXY_TOKEN` 设置访问口令；源服务器必须允许 Cloudflare 访问，且需支持 Range 才能续传。文本、JSON、XML、JavaScript 和 SVG 类型不支持代理续传，以避免源站压缩导致的分段错误；可重新下载完整文件。

构建：`dotnet publish SimpleDownloader.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true`
