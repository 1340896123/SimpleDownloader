# Windows 产品发布页

纯 HTML / CSS / JavaScript 静态站，不依赖第三方脚本、字体、追踪服务或前端构建工具。只发布 Windows 10 / 11 x64 安装包。源文件中的 `{{...}}` 由构建脚本填充，不直接部署源目录。

```powershell
.\build-installer.ps1
.\build-website.ps1 -BaseUrl https://sdown.123756.xyz
python -m http.server 4173 --bind 127.0.0.1 --directory bin\website
```

部署 `bin\website` 中的内容。两个脚本默认使用 `SimpleDownloader.csproj` 的版本（当前 1.0.1）；也可传入 `-Version`。安装包构建会校验实际应用的 FileVersion，站点构建会校验安装程序内部 ProductVersion，复制真实安装包，并生成 SHA-256 文件和 `latest.json`。可用 `-InstallerPath` 指定安装包，`-OutputDirectory` 指定输出目录。再次构建保留目录内旧版本下载，便于已有链接继续有效。

目录与服务约定：

- `/`：产品页；`assets/`：站点图标与实际应用截图。
- `/downloads/SimpleDownloader-Setup-<版本>-win-x64.exe`：版本化安装包。
- `/downloads/SimpleDownloader-Setup-<版本>-win-x64.exe.sha256`：公开校验文件。
- `/latest.json`：普通 HTTPS JSON，包含 `version`、`releaseDate`、`releaseNotes`（字符串数组）、`downloadUrl`、`sha256`、`sizeBytes`、`architecture`、`minimumWindowsVersion`。v1.0.1 起客户端侧栏「检查更新」读取此地址；只在用户点击下载时打开浏览器，不自动下载或安装。版本使用稳定的三段数字，下载地址必须与版本匹配，客户端拒绝跳转或站外地址。
- 建议 `/latest.json` 使用 `Cache-Control: no-cache`；安装包使用 `application/octet-stream` 并支持 HTTP Range，版本化安装包可长期缓存。HTML 与非版本化 CSS / JS 应重新验证缓存。
- 服务器返回真实 404，不将缺失下载链接回退成 HTML。

界面预览取自 `obj/ui-review/downloads.png` 的真实应用测试截图，裁去下方任务详情与本机路径，并标记“示例任务”。功能卡片的进度列表为静态示意，不代表实测速度。

设计依据：已实际阅读 [Motrix README](https://github.com/agalwood/Motrix/blob/master/README.md)，参考其“下载类型 + 清晰界面 + 平台安装包”的产品表达；阅读 [LocalSend 下载页源码](https://github.com/localsend/website/blob/main/app/pages/download.vue)，参考其明确安装包类型、平台和版本的下载路径。本站仅保留 Windows，视觉沿用当前桌面程序的青绿色，并采用 ui-ux-pro-max 查询出的精简布局、清晰层级及可见键盘焦点原则。
