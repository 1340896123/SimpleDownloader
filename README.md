# 简易下载器

Windows 下载器，使用 Qt 6 界面、.NET 8 后端和迅雷下载引擎，支持 HTTP、FTP、磁力链接和种子下载。

## 构建

在 Windows x64 上安装 .NET SDK 8.0.428、Visual Studio 2022 C++ 桌面开发工具（含 Windows SDK）、CMake 3.24 或更新版本，以及 Ninja。运行测试还需要 Python 3 和 Node.js。

在项目根目录使用 PowerShell 7：

```powershell
pwsh -File setup-qt.ps1
pwsh -File build-qt.ps1
```

Qt SDK、迅雷 SDK 和 .NET NuGet 包均保存在 `dependencies` 中。默认构建从仓库还原依赖，不需要上一级目录中的 SDK，也不需要另外下载 Qt 或 NuGet 包。

程序输出到 `bin/qt`。构建脚本默认执行界面检查；只构建程序可加 `-SkipTests`。

## 安装包

安装 NSIS 3 后运行：

```powershell
pwsh -File build-installer.ps1 -PublishedDirectory bin/qt
```

安装包输出到 `bin/installer`。网站发布脚本为 `build-website.ps1`。

## 检查

```powershell
dotnet run --project checks/SimpleDownloader.Checks.csproj -c Release -- .
node --test cloudflare-worker/worker.test.mjs
python checks/rpc_checks.py bin/qt/SimpleDownloader.Backend.exe
```

依赖版本、来源和文件校验方式见 [DEPENDENCIES.md](DEPENDENCIES.md)。
