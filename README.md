# 简易下载器

Windows 10 / 11 x64 发布页与安装包：[https://sdown.123756.xyz/](https://sdown.123756.xyz/)。当前版本 **1.0.3**。

当前版本使用 **Qt 6 Widgets（C++17）界面 + .NET 8 后端**。`SimpleDownloader.exe` 是原生 Qt 桌面程序，使用 `QProcess` 启动同目录的 `SimpleDownloader.Backend.exe`。两者通过匿名标准输入 / 输出管道使用 **JSON-RPC 2.0** 通信，服务端采用 [Microsoft StreamJsonRpc](https://github.com/microsoft/vs-streamjsonrpc)，不监听网络端口。Qt 使用模型、筛选器和视图管理任务列表，参考 [qBittorrent](https://github.com/qbittorrent/qBittorrent/tree/master/src/gui) 的结构；下载协议和迅雷 SDK 保持原有实现。

`qt/` 包含窗口、对话框、列表模型及 Qt Test；`backend/` 包含 RPC 服务和单线程调度上下文。旧 WinForms 窗口、旧表单测试及旧界面自动化脚本归档在 `legacy/winforms/`，不参与构建或测试。运行时与后端检查均不再依赖 WinForms。

主界面侧栏点击「检查更新」，可查看官网最新版本与更新说明；发现新版后点击「在浏览器中下载」，下载完成后关闭程序，再运行安装包。检查异步执行，可关闭取消，失败可重试，不影响现有下载。不会自动下载、安装或关闭应用。v1.0.0 没有更新入口，需先从发布页手动安装一次 v1.0.1 或更新版本。

所有下载统一使用本机迅雷原生 DownloadSDK，无需迅雷账号、App ID 或登录 token。支持 HTTP、HTTPS、FTP、magnet、`.torrent` 及 thunder 专用链接。HTTP/HTTPS/FTP 使用 P2SP 任务，磁力解析后自动创建 BT 任务；thunder 链接解码后按原始来源处理。文件扩展名不影响 HTTP/HTTPS/FTP 下载。

运行发布目录内的 `SimpleDownloader.exe`，点击「新建下载」，填写来源和保存位置。可粘贴多行链接，也可一次选择多个种子文件；每次最多添加 200 个任务。磁力和种子下载其中全部文件，名称由种子决定。单个普通链接可自定义文件名，批量任务自动提取文件名。

下载管理界面提供全部任务、正在下载、等待 / 暂停、已完成和下载失败分类，以及文件名 / 来源搜索。顶部紧凑概况显示全部任务的速度、运行、完成和失败数量；搜索与全局队列控制分行显示，全部暂停 / 继续和清理已完成不受当前分类或搜索条件影响。列表显示状态、进度、速度和大小，选中后优先展示可复制的文件名、保存位置、来源和失败原因，连接与 P2P 流量可展开查看。支持独立暂停、继续、重试、打开目录和移除记录；移除时仅在存在本地下载文件或续传文件的情况下询问是否一并删除，可选择仅移除记录或取消，默认保留文件；清理已完成仍保留本地文件。`Ctrl+N` 新建任务，`Ctrl+F` 搜索，列表获得焦点时可用 `Delete` 移除非运行任务。

双击已完成任务，或选中后按 `Enter`，使用系统默认程序打开下载文件。BT 多文件任务无法定位单个文件时打开保存目录。未完成的任务不会打开临时文件；文件已移动或删除时会提示，可通过「打开目录」查找。

右键任务可打开文件 / 目录、继续 / 重试、暂停、复制下载链接 / 文件名 / 保存路径或移除记录，操作随任务状态启用。列表获得焦点时，`Shift+F10` 或菜单键打开同一菜单，`Esc` 关闭，`Ctrl+C` 复制所选任务的完整原始下载链接；任务详情也提供「复制下载链接」按钮。本地种子任务显示「复制种子路径」。搜索框和详情字段继续复制各自选中的文本，下载服务离线时仍可复制已有任务信息。

选中任务后点击「打开目录」，会在 Windows 资源管理器中打开所在目录并选中对应文件。文件尚未生成、已移动或删除，或 BT 多文件任务无法定位单个文件时，直接打开保存目录。

首次没有任务、当前分类为空和搜索无结果分别显示对应提示及新建 / 清空搜索 / 查看全部入口。服务不可用时取消就绪提示并禁用任务操作，已有列表标记为最后记录。新建窗口默认展示基本下载项，Cloudflare 代理可按需展开；已有启用配置保持可见，收起不会关闭代理或清空配置。提交时冻结输入并阻止重复点击，校验失败保留已填内容。产品规划及本次验收见 [界面方案](docs/product-ui-plan.md) 和 [验收记录](docs/ui-acceptance.md)。

默认同时下载 **3** 个任务，可在主界面调整为 **1–8** 个，超出上限按添加顺序排队。提高上限立即启动排队任务；降低上限会让已有下载继续，新任务等待空位。暂停中的任务释放引擎后才交还名额。重复保存目标会被拦截；独立进程还会检查普通文件和 BT 文件路径，避免并行写入相同文件。

普通 HTTP / HTTPS / FTP / thunder 文件在新建、重试或全部继续时遇到同名目标，会先弹出选择框：**别名下载**可编辑建议名称并保留原文件；**重新下载**覆盖原文件、清除该文件的续传进度并从头下载；**取消下载**取消本次操作并保留已填写内容。批量任务逐项解决冲突后才统一提交；目标正被列表内其他未完成任务占用，或存在同名目录时，禁用重新下载。磁力和种子仍使用资源本身的命名。

下载列表和并行数保存在 `%LOCALAPPDATA%\SimpleDownloader\downloads.json`。重新打开应用时，之前运行和排队的任务恢复为暂停状态，点击继续即可续传。每个任务保留创建时的代理配置快照，其中口令仍由当前 Windows 账户加密。移除记录时可选择一并删除该任务的物理文件；仅移除记录和清理已完成会保留已下载文件及续传文件。

迅雷引擎自动寻找 P2P 资源。界面显示下载进度、速度、连接数，以及**本次 P2P 接收字节、P2P 速度和其他来源接收字节**。只有 P2P 接收大于 0 才表示实际收到了节点数据；HTTP 链接能否获得 P2P 数据取决于资源共享情况和在线节点，0 字节时可继续从源站下载。连接数包含源站连接，不等同于 P2P 节点数。统计来自 SDK 的流量接口，不将普通 HTTP 流量计为 P2P。没有会员加速功能。

下载速度和 P2P 速度使用 3 秒滑动窗口统计，避免引擎分批更新累计字节时反复闪为 0。持续停止传输后速度会归零，暂停和完成立即归零。

暂停下载会保留 SDK 临时文件，使用原任务继续即可续传，请勿删除 `.td`、`.bt.xltd` 等文件。每次重新启动任务时，“本次”流量从新任务开始统计，已有文件的进度由引擎检查恢复。完整的目标文件已存在时，普通文件任务会提示更换名称或目录，避免覆盖。

Cloudflare 代理选项保留，仅用于 HTTP/HTTPS 源站访问。下载仍由迅雷 SDK 执行，原始 URL 用作 P2SP 资源索引。输入 Worker 的 HTTPS 根地址和访问口令；代理地址和口令保存到 EXE 同目录的 `proxy.json`，口令使用当前 Windows 账户加密，旧版配置兼容。程序目录需可写。代理不支持内网地址、需要用户名密码或登录态的源文件；Worker 的请求及资源限制以 Cloudflare 控制台为准。连接调度由迅雷 SDK 管理，已移除 aria2 专用的代理连接数设置。

「新建下载」窗口的 Cloudflare 选项右侧提供 **一键获取**：已有可用配置时直接复用；首次使用会准备连接组件，在默认浏览器打开 Cloudflare 官方 OAuth 授权，然后自动部署专用 Worker、生成访问口令、验证连接，并回填和保存两个输入框。无需手动复制 API Token。多个账户时可选择部署账户；新 Cloudflare 账户若尚未初始化 Workers，可通过连接窗口的控制台入口完成后重试。首次登录仍需用户在 Cloudflare 页面完成授权。

自动部署使用 [Cloudflare 官方 workers-sdk / Wrangler](https://github.com/cloudflare/workers-sdk) 4.156.1，沿用其 OAuth PKCE、命名登录配置及部署接口，仅将该登录配置绑定到应用的数据目录。连接组件、部署记录及加密后的代理配置位于 `%LOCALAPPDATA%\SimpleDownloader\Cloudflare`。优先使用已安装的 Node.js（22.12 或更新版本）；缺少时自动下载 Node.js 24.16.0 官方 x64 发行包并核对 SHA-256，无需系统级安装。首次准备需要联网，过程中可以取消。

每个账户创建一个独立命名的 Worker；部署失败或取消后重试会沿用原名称和口令。口令通过 Wrangler 的 secret 配置上传，临时 secret 文件会在正常完成、失败或取消时删除。代理验证使用带认证的 `/health`，兼容旧模板的认证检查。若已获得地址但当前网络无法访问 `workers.dev`，界面会保留地址与口令并提示检查网络 / 绑定自定义域名，暂不自动启用代理。

**必须保留 EXE 旁的 `engine\thunder` 目录。** 运行库来自项目旁的 `..\SDK`，当前适配 2026-01-25 的 Windows x64 版本，并校验 DLL 哈希。每个任务的 SDK 在独立工作进程中运行，配置和种子缓存按稳定的任务标识隔离在 `%LOCALAPPDATA%\SimpleDownloader\ThunderBt` 下，避免多个引擎争用配置。关闭主窗口会暂停全部任务并等待工作进程退出，再保存列表；取消操作有 10 秒退出上限。

构建需要 Windows x64、.NET 8 或更新 SDK、Visual Studio C++ 桌面开发工具、CMake、Ninja 与 Qt 6.8+ MSVC x64 SDK。首次可以使用 Python 和 [aqtinstall](https://github.com/miurahr/aqtinstall) 在 `obj` 内准备 Qt，不修改系统 Qt 安装：

```powershell
.\setup-qt.ps1
.\build-qt.ps1
.\bin\qt\SimpleDownloader.exe
```

已有 Qt SDK 时使用 `-QtDirectory 'C:\Qt\6.8.3\msvc2022_64'` 或环境变量 `QT_ROOT_DIR`。可用 `-ThunderSdkDirectory 'SDK 完整目录'` 指定迅雷运行库，`-OutputDirectory` 指定发布目录。构建脚本默认执行 **1920×1080、100% 缩放**的 Qt Test，并生成包含 Qt DLL、平台插件、应用本地 MSVC CRT、独立 .NET 后端及迅雷引擎的 `bin\qt`；须保留整个目录。`-SkipTests` 可只构建。单独 `dotnet publish` 仅生成后端，不生成桌面界面。种子仍使用 [BencodeNET](https://github.com/Krusen/BencodeNET) 4.0.0 解析。

生成 Windows 10/11 x64 中文安装包（需要 .NET 8 或更新的 SDK，以及 [NSIS 3](https://github.com/NSIS-Dev/nsis)）：

```powershell
.\build-installer.ps1
```

产物为 `bin\installer\SimpleDownloader-Setup-1.0.3-win-x64.exe`，旁边附带 SHA-256 校验文件。安装包包含 Qt 界面和运行库、.NET 运行时和迅雷引擎，默认安装到 `%LOCALAPPDATA%\Programs\SimpleDownloader`，无需管理员权限，提供开始菜单、可选桌面快捷方式和系统卸载入口。卸载只删除随包安装的文件，保留代理配置、下载文件及引擎缓存。可用 `-QtDirectory`、`-Version 1.0.3`、`-ThunderSdkDirectory "SDK 目录"`、`-Makensis "makensis.exe 路径"` 自定义构建。使用 `-PublishedDirectory bin\qt` 可打包已验证的 Qt + .NET 发布目录；会核对前后端版本并排除 `proxy.json` 等用户配置。

集成验证：

```powershell
dotnet run --project checks\SimpleDownloader.Checks.csproj -c Release -- .
python checks\rpc_checks.py bin\qt\SimpleDownloader.Backend.exe
python checks\speed_checks.py bin\qt\SimpleDownloader.Backend.exe
python verify-thunder-http.py bin\qt\SimpleDownloader.Backend.exe
python verify-thunder-bt.py bin\qt\SimpleDownloader.Backend.exe
python verify-thunder-ftp.py bin\qt\SimpleDownloader.Backend.exe
.\verify-thunder-ui.ps1
```

HTTP 测试检查重定向、自定义名称、停止续传、thunder 链接和 HTTPS；BT 测试用本机标准 tracker 与 aria2 做种，检查真实 P2P 字节、停止续传和最终 SHA-256。`engine\aria2c.exe` 仅为测试提供独立做种端，不参与应用下载，也不嵌入或发布到运行包。FTP 测试使用 pyftpdlib，依赖安装方式见测试脚本。`verify-thunder-proxy.ps1` 可使用已有的加密配置验证真实 Worker 代理；脚本不输出口令。SDK 的接口布局和验证依据见 `ThunderBtSdk.md`。

`checks` 无额外 .NET 测试框架依赖，使用后端同步上下文验证调度、并行数调整、暂停 / 继续 / 重试、旧进度回调隔离、列表和加密代理快照恢复，并通过本机 HTTP Range 服务运行 3 个真实 SDK 任务，核对文件互斥、独立暂停、自动补位、续传和 SHA-256。`--no-downloads` 跳过真实 SDK 任务。`checks/rpc_checks.py` 从发布后的独立后端验证 JSON-RPC、批量校验、真实并行下载、断开管道后的关闭保存与暂停恢复。

Qt Test 使用 **1920×1080、100% 缩放**的虚拟桌面，加载系统微软雅黑字体，并启动真实 .NET 后端。除最大化界面外，验证 **1100×760 主窗口**（失败详情和展开传输信息）及 **660×600 新建窗口**（代理展开后滚动到底）的实际尺寸、字段高度及操作可见性；没有覆盖其他桌面分辨率或 DPI。场景包括分类 / 搜索及空态恢复、真实新建提交、输入保留与重复提交防护、批量 / 磁力命名、代理折叠和加密配置恢复、快捷键、轮询时详情选择保持、全局清理范围、移除保留文件、重启后并行数恢复，以及服务缺失 / 运行后断开的状态。测试只终止其自身启动的后端来验证失联，不影响其他应用实例。截图位于 `obj\ui-review-1080p`，文字结果位于 `obj\qt-build\qt\ui-1080p-results.txt`；精选截图随 [验收记录](docs/ui-acceptance.md) 保存。测试使用隔离临时目录。`verify-thunder-ui.ps1 -IncludeDownloads` 或 `smoke-test.ps1` 可执行包含真实本机下载与 SHA-256 校验的完整验证。

Cloudflare 后端检查覆盖账户选择、模拟授权与部署、失败重试、取消清理、已有代理复用和加密存储。`--cloudflare-tools` 准备真实官方 CLI 并对内嵌 Worker 执行 `deploy --dry-run`，检查实际 CLI 兼容性，不创建云端资源。Worker 请求与健康检查可用 `node --test cloudflare-worker\worker.test.mjs` 验证。实际浏览器授权与云端部署须由用户在应用中连接账户后执行。

Qt 界面保留分类列表与按任务状态启用操作的行为；Cloudflare 进度通过 JSON-RPC 通知更新，多账户选择使用标准双向 RPC 请求，取消使用 StreamJsonRpc 支持的 `$/cancelRequest`。关闭主窗口时先关闭输入管道，后端取消连接流程、暂停下载并保存历史，然后退出。

检查更新使用官网 `https://sdown.123756.xyz/latest.json`，校验稳定版本、平台、版本化官方下载地址及元数据；使用默认 TLS 验证，禁止跳转，响应上限 64 KiB，20 秒超时。版本来自程序集，安装包与站点构建默认从 csproj 读取，并核对实际应用/安装包的内部版本。设计参考 [Velopack SimpleWebSource](https://github.com/velopack/velopack/blob/develop/src/lib-csharp/Sources/SimpleWebSource.cs) 与 [UpdateManager](https://github.com/velopack/velopack/blob/develop/src/lib-csharp/UpdateManager.cs) 对检查、下载和安装的分离；保留现有 NSIS 安装流程，不增加更新协议或运行时依赖。

后端默认检查涵盖更新版本比较、错误数据与站外链接拦截、超时和取消；仅验证真实官网更新信息使用 `--updates-live`。Qt 更新对话框通过 RPC 调用同一个 UpdateClient；关闭窗口会取消正在进行的检查。第三方组件和 Qt 动态链接许可说明见 `THIRD-PARTY-NOTICES.md` 与 `licenses/`。
