param(
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,
    # 默认使用仓库内保存的迅雷运行库。
    [string]$ThunderSdkDirectory = (Join-Path $PSScriptRoot 'dependencies\thunder-sdk'),
    [string]$PublishedDirectory,
    [string]$Makensis,
    [string]$QtDirectory = $env:QT_ROOT_DIR
)

$ErrorActionPreference = 'Stop'
if (!$Version) { $Version = ([xml](Get-Content -Raw (Join-Path $PSScriptRoot 'SimpleDownloader.csproj'))).Project.PropertyGroup.Version }
if (!$Makensis) {
    $compiler = Get-Command makensis.exe -ErrorAction SilentlyContinue
    if ($compiler) { $Makensis = $compiler.Source }
    else {
        $Makensis = @(
            "${env:ProgramFiles(x86)}\NSIS\makensis.exe",
            "$env:ProgramFiles\NSIS\makensis.exe",
            'C:\nsis\makensis.exe'
        ) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    }
}
if (!$Makensis -or !(Test-Path -LiteralPath $Makensis)) {
    throw '请安装 NSIS 3，或通过 -Makensis 指定 makensis.exe。'
}
if (!$PublishedDirectory) {
    $ThunderSdkDirectory = (Resolve-Path -LiteralPath $ThunderSdkDirectory).Path
}
$outputDirectory = Join-Path $PSScriptRoot 'bin\installer'
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
# Always publish into a fresh directory so local proxy settings cannot be bundled.
$stagingDirectory = Join-Path $outputDirectory ('staging-' + [guid]::NewGuid().ToString('N'))
$publishDirectory = Join-Path $stagingDirectory 'app'
$installer = Join-Path $outputDirectory "SimpleDownloader-Setup-$Version-win-x64.exe"

function Escape-Nsis([string]$value) {
    $value.Replace('$', '$$').Replace('"', '$\"')
}

try {
    if ($PublishedDirectory) {
        $PublishedDirectory = (Resolve-Path -LiteralPath $PublishedDirectory).Path
        New-Item -ItemType Directory -Path $publishDirectory -Force | Out-Null
        # Copy the Qt + self-contained .NET payload, excluding local user configuration.
        foreach ($name in @('SimpleDownloader.exe', 'SimpleDownloader.Backend.exe', 'README.md', 'DEPENDENCIES.md', 'THIRD-PARTY-NOTICES.md')) {
            Copy-Item -LiteralPath (Join-Path $PublishedDirectory $name) -Destination $publishDirectory
        }
        Get-ChildItem -LiteralPath $PublishedDirectory -Filter '*.dll' | Copy-Item -Destination $publishDirectory
        foreach ($name in @('platforms', 'styles', 'imageformats', 'iconengines', 'generic', 'networkinformation', 'tls', 'licenses')) {
            $runtimeDirectory = Join-Path $PublishedDirectory $name
            if (Test-Path -LiteralPath $runtimeDirectory) { Copy-Item -LiteralPath $runtimeDirectory -Destination $publishDirectory -Recurse }
        }
        $engineDirectory = Join-Path $publishDirectory 'engine'
        New-Item -ItemType Directory -Path $engineDirectory | Out-Null
        Copy-Item -LiteralPath (Join-Path $PublishedDirectory 'engine\thunder') -Destination $engineDirectory -Recurse
    } else {
        & (Join-Path $PSScriptRoot 'build-qt.ps1') -QtDirectory $QtDirectory -Version $Version `
            -ThunderSdkDirectory $ThunderSdkDirectory -OutputDirectory $publishDirectory -SkipTests
    }

    foreach ($requiredFile in @('Qt6Core.dll', 'Qt6Gui.dll', 'Qt6Widgets.dll', 'platforms\qwindows.dll', 'engine\thunder\DownloadSDK.dll')) {
        if (!(Test-Path -LiteralPath (Join-Path $publishDirectory $requiredFile))) { throw "发布目录缺少 Qt + .NET 运行文件：$requiredFile" }
    }
    # A reused publish folder must contain this exact app version, not just a
    # newly labelled installer. FileVersion has no informational +git suffix.
    $payloadVersionText = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $publishDirectory 'SimpleDownloader.exe')).FileVersion
    $payloadVersion = $null
    $requestedVersion = [Version]::Parse($Version)
    if (![Version]::TryParse($payloadVersionText, [ref]$payloadVersion) -or
        $payloadVersion.Major -ne $requestedVersion.Major -or $payloadVersion.Minor -ne $requestedVersion.Minor -or
        $payloadVersion.Build -ne $requestedVersion.Build -or $payloadVersion.Revision -gt 0) {
        throw "发布目录内应用版本 $payloadVersionText 与安装包版本 $Version 不一致，请重新 publish 后打包。"
    }
    $backendVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $publishDirectory 'SimpleDownloader.Backend.exe')).FileVersion
    if ([Version]::Parse($backendVersion) -ne $payloadVersion) { throw 'Qt 界面与 .NET 后端版本不一致。' }

    $files = @(Get-ChildItem -LiteralPath $publishDirectory -Recurse -File)
    $commands = @(
        foreach ($file in $files) {
            $relative = $file.FullName.Substring($publishDirectory.Length + 1)
            'Delete "$INSTDIR\' + (Escape-Nsis $relative) + '"'
        }
        foreach ($directory in (Get-ChildItem -LiteralPath $publishDirectory -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending)) {
            $relative = $directory.FullName.Substring($publishDirectory.Length + 1)
            'RMDir "$INSTDIR\' + (Escape-Nsis $relative) + '"'
        }
    )
    $manifest = Join-Path $stagingDirectory 'uninstall-files.nsh'
    [IO.File]::WriteAllLines($manifest, $commands, [Text.UTF8Encoding]::new($true))
    & $Makensis /V3 /INPUTCHARSET UTF8 "-DAPP_VERSION=$Version" `
        "-DAPP_SOURCE=$publishDirectory" "-DOUTPUT_FILE=$installer" `
        "-DUNINSTALL_MANIFEST=$manifest" (Join-Path $PSScriptRoot 'installer\SimpleDownloader.nsi')
    if ($LASTEXITCODE -ne 0) { throw "NSIS 打包失败：$LASTEXITCODE" }

    $hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash
    [IO.File]::WriteAllText("$installer.sha256", "$hash  $([IO.Path]::GetFileName($installer))`r`n", [Text.UTF8Encoding]::new($false))
    Write-Output "安装包：$installer"
    Write-Output "SHA-256：$hash"
} finally {
    # The only recursive removal is our new, uniquely named staging folder.
    $resolvedStaging = [IO.Path]::GetFullPath($stagingDirectory)
    $stagingPrefix = [IO.Path]::GetFullPath($outputDirectory).TrimEnd('\') + '\staging-'
    if (!$resolvedStaging.StartsWith($stagingPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw '暂存目录超出安装包输出目录，已停止清理。'
    }
    if (Test-Path -LiteralPath $resolvedStaging) {
        Remove-Item -LiteralPath $resolvedStaging -Recurse -Force
    }
}
