# 随仓库保存的依赖

| 目录或文件 | 内容 |
| --- | --- |
| `dependencies/thunder-sdk` | 迅雷 x64 下载引擎及配套 DLL、进程和 `xar/DownloadDispatcher.xta` |
| `dependencies/qt/qtbase-6.8.3-msvc2022_64.tar.xz` | Qt 6.8.3 的 MSVC 2022 x64 QtBase SDK，包含编译所需头文件、库、工具、运行库及插件 |
| `dependencies/nuget` | 后端和检查程序所需的原始 NuGet 包，包括间接依赖和 Windows x64 的 .NET 发布运行包 |
| `assets/Thunder.ico` | 主程序和安装程序共用的图标 |
| `licenses` | Qt、BencodeNET 和 StreamJsonRpc 的许可证原文 |

Qt SDK 来自 Qt 官方仓库，通过 aqtinstall 3.3.0 安装 Qt 6.8.3 的 `qtbase` 组件后打包。`setup-qt.ps1` 先核对压缩包 SHA-256，再解压到被 Git 忽略的 `obj/qt-sdk`。

迅雷 SDK 为原项目使用的本机 SDK 副本，文件未修改。`DownloadSDK.dll` 的 SHA-256 为 `B75A3636565CA1846025408BB7C85FCCE208074C7C4D99D29779D36D773DF981`，后端加载时会检查此值。

NuGet 包来自 `https://api.nuget.org/v3/index.json`。直接依赖为 BencodeNET 4.0.0、StreamJsonRpc 2.26.150、System.Security.Cryptography.ProtectedData 8.0.0；完整版本保存在两个项目各自的 `packages.lock.json` 中。`NuGet.Config` 默认只使用仓库内的包目录。

`dependencies/SHA256SUMS` 记录所有依赖文件的 SHA-256，路径相对于项目根目录。单个文件可使用 `Get-FileHash -Algorithm SHA256 <文件路径>` 核对。

## 仍需安装的开发工具

.NET SDK 8.0.428、MSVC 2022、Windows SDK、CMake 和 Ninja 属于编译环境，不放入 Git。制作安装包需要 NSIS 3，执行检查需要 Python 3 和 Node.js。

Cloudflare 一键连接会按代码指定的版本下载官方 Node.js 和 Wrangler，并要求用户登录 Cloudflare。它属于可选的联网部署功能，登录信息和代理密钥不放入仓库。

## 更新依赖

更新 NuGet 包时，显式使用官方源还原，例如：

```powershell
dotnet restore checks/SimpleDownloader.Checks.csproj -r win-x64 --source https://api.nuget.org/v3/index.json --packages obj/nuget-update
```

将该目录中的原始 `.nupkg` 文件更新到 `dependencies/nuget`，同时提交更新后的锁文件和 SHA-256 清单。更新 Qt 时同步修改 SDK 压缩包、校验文件和构建脚本默认版本。
