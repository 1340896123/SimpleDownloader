# Third-party components

The desktop application dynamically links the unmodified Qt 6 Widgets/Core/Gui libraries. Qt is available under LGPL v3 or a commercial license. Qt DLLs and platform plugins remain separate and replaceable; deployment must retain the applicable Qt license texts. Source and license information: https://code.qt.io/cgit/qt/qtbase.git/?h=6.8.3 and https://www.qt.io/licensing/open-source-lgpl-obligations.

The .NET backend uses Microsoft StreamJsonRpc (MIT), BencodeNET (MIT), Microsoft .NET (MIT) and Windows DPAPI. Cloudflare integration uses the official workers-sdk / Wrangler (MIT/Apache-2.0). The native Thunder DownloadSDK is supplied separately by the SDK owner; its distribution terms continue to apply.

Architecture and interaction references (no source copied):

- qBittorrent's Qt transfer model/filter/view: https://github.com/qbittorrent/qBittorrent/tree/master/src/gui
- Microsoft StreamJsonRpc's newline-delimited standard JSON-RPC 2.0 transport: https://github.com/microsoft/vs-streamjsonrpc
- JSON-RPC 2.0: https://www.jsonrpc.org/specification
- Cloudflare workers-sdk: https://github.com/cloudflare/workers-sdk
