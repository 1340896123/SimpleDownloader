param(
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,
    [string]$InstallerPath,
    [string]$BaseUrl = 'https://sdown.123756.xyz',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin\website'),
    [string[]]$ReleaseNotes = @('新增任务右键菜单，可打开文件或目录、继续或重试、暂停、复制链接或路径及移除记录；任务详情支持一键复制下载链接，列表支持 Ctrl+C。', '支持双击已完成任务或按 Enter 打开文件，打开目录时在资源管理器中定位文件。', '新建、重试或全部继续时遇到同名下载目标，可选择别名下载、重新下载或取消，避免意外覆盖已有文件。')
)

$ErrorActionPreference = 'Stop'
if (!$Version) { $Version = ([xml](Get-Content -Raw (Join-Path $PSScriptRoot 'SimpleDownloader.csproj'))).Project.PropertyGroup.Version }
if (!$InstallerPath) {
    $InstallerPath = Join-Path $PSScriptRoot "bin\installer\SimpleDownloader-Setup-$Version-win-x64.exe"
}
$InstallerPath = (Resolve-Path -LiteralPath $InstallerPath).Path
$baseUri = [Uri]$BaseUrl
if (!$baseUri.IsAbsoluteUri -or $baseUri.Scheme -ne 'https' -or $baseUri.Query -or $baseUri.Fragment -or $baseUri.AbsolutePath -ne '/') {
    throw 'BaseUrl 必须为不含路径、查询或片段的 HTTPS 站点根地址。'
}
$packageVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($InstallerPath).ProductVersion
if ($packageVersion -notmatch ('^' + [Regex]::Escape($Version) + '(\.0)?$')) {
    throw "安装包内部版本 $packageVersion 与发布版本 $Version 不一致，请先构建正确版本的安装包。"
}

$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$assetsDirectory = Join-Path $OutputDirectory 'assets'
$downloadsDirectory = Join-Path $OutputDirectory 'downloads'
New-Item -ItemType Directory -Force -Path $OutputDirectory, $assetsDirectory, $downloadsDirectory | Out-Null
$fileName = "SimpleDownloader-Setup-$Version-win-x64.exe"
$downloadPath = "downloads/$fileName"
$package = Get-Item -LiteralPath $InstallerPath
$hash = (Get-FileHash -LiteralPath $InstallerPath -Algorithm SHA256).Hash.ToLowerInvariant()
$date = $package.LastWriteTime.ToString('yyyy-MM-dd')
$size = [Math]::Round($package.Length / 1MB, 1).ToString('0.0', [Globalization.CultureInfo]::InvariantCulture) + ' MiB'
$utf8 = [Text.UTF8Encoding]::new($false)

Copy-Item -LiteralPath $InstallerPath -Destination (Join-Path $downloadsDirectory $fileName) -Force
[IO.File]::WriteAllText((Join-Path $downloadsDirectory "$fileName.sha256"), "$hash  $fileName`n", $utf8)
foreach ($asset in @('mark.svg', 'app-preview.webp')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "website\assets\$asset") -Destination $assetsDirectory -Force
}
foreach ($asset in @('styles.css', 'site.js', 'robots.txt')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "website\$asset") -Destination $OutputDirectory -Force
}
$html = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'website\index.html'))
$substitutions = @{
    '{{VERSION}}' = $Version
    '{{SIZE}}' = $size
    '{{DOWNLOAD_PATH}}' = $downloadPath
    '{{SHA256}}' = $hash
    '{{PUBLISHED_DATE}}' = $date
}
foreach ($item in $substitutions.GetEnumerator()) { $html = $html.Replace($item.Key, $item.Value) }
if ($html -match '\{\{[A-Z_]+\}\}') { throw '发布页仍有未填充的元数据。' }
[IO.File]::WriteAllText((Join-Path $OutputDirectory 'index.html'), $html, $utf8)

# Conventional JSON over HTTPS, shared by the page release and update consumers.
$release = [ordered]@{
    version = $Version
    releaseDate = $date
    releaseNotes = $ReleaseNotes
    downloadUrl = $BaseUrl.TrimEnd('/') + '/' + $downloadPath
    sha256 = $hash
    sizeBytes = $package.Length
    architecture = 'x64'
    minimumWindowsVersion = '10'
}
[IO.File]::WriteAllText((Join-Path $OutputDirectory 'latest.json'), ($release | ConvertTo-Json -Depth 5) + "`n", $utf8)
Write-Output "发布页：$OutputDirectory"
Write-Output "版本：$Version / $size / Windows x64"
Write-Output "下载：$($release.downloadUrl)"
Write-Output '可将该目录直接交给静态 HTTP 服务器；latest.json 应使用 no-cache，版本化安装包可使用长期缓存。'
