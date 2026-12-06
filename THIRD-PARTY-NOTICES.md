# 第三方组件

桌面程序动态链接未修改的 Qt 6.8.3 Widgets、Core 和 Gui 库。Qt DLL 与平台插件单独部署，可以替换；许可证原文保存在 `licenses`，部署时一并保留。

Qt 源码：https://code.qt.io/cgit/qt/qtbase.git/?h=6.8.3 。授权说明：https://www.qt.io/licensing/open-source-lgpl-obligations 。

.NET 后端使用 StreamJsonRpc、BencodeNET、Microsoft .NET 和 Windows DPAPI。NuGet 原始包随仓库保存，包内附带各自的许可证。Cloudflare 部署使用官方 workers-sdk / Wrangler。

迅雷 DownloadSDK 及配套运行文件保存在私有仓库的 `dependencies/thunder-sdk` 中，仍适用原 SDK 的授权条款。依赖版本、来源与校验方式见 `DEPENDENCIES.md`。

项目设计参考：

- qBittorrent 的 Qt 下载列表：https://github.com/qbittorrent/qBittorrent/tree/master/src/gui
- StreamJsonRpc：https://github.com/microsoft/vs-streamjsonrpc
- JSON-RPC 2.0：https://www.jsonrpc.org/specification
- Cloudflare workers-sdk：https://github.com/cloudflare/workers-sdk
