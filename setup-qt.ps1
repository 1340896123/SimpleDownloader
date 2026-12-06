param([string]$QtVersion = '6.8.3')
$ErrorActionPreference = 'Stop'
$tools = Join-Path $PSScriptRoot 'obj\build-tools'
$qtRoot = Join-Path $PSScriptRoot 'obj\qt-sdk'
# 当前版本的 Qt SDK 随仓库保存，校验后直接解压，不需要联网下载。
$archive = Join-Path $PSScriptRoot "dependencies\qt\qtbase-$QtVersion-msvc2022_64.tar.xz"
if (Test-Path -LiteralPath $archive) {
    $hashPath = "$archive.sha256"
    if (!(Test-Path -LiteralPath $hashPath)) { throw "缺少 Qt SDK 校验文件：$hashPath" }
    $expectedHash = (Get-Content -LiteralPath $hashPath -Raw).Trim().Split(' ')[0]
    $actualHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
    if ($actualHash -ne $expectedHash) { throw "Qt SDK 压缩包校验失败：$archive，期望 $expectedHash，实际 $actualHash。" }
    New-Item -ItemType Directory -Path $qtRoot -Force | Out-Null
    Push-Location $qtRoot
    try {
        & cmake -E tar xJf $archive
        if ($LASTEXITCODE -ne 0) { throw "解压 Qt SDK 失败，CMake 返回 $LASTEXITCODE，压缩包：$archive" }
    } finally { Pop-Location }
    Write-Output "Qt SDK 已从仓库解压：$qtRoot\$QtVersion\msvc2022_64"
    return
}
# 仓库没有对应版本的压缩包时，仍可使用原有下载方式。
& python -m pip install --target $tools aqtinstall==3.3.0
if ($LASTEXITCODE -ne 0) { throw '安装 aqtinstall 失败。' }
$previous = $env:PYTHONPATH
try {
    $env:PYTHONPATH = $tools
    & python -m aqt install-qt windows desktop $QtVersion win64_msvc2022_64 --archives qtbase -O $qtRoot
    if ($LASTEXITCODE -ne 0) { throw '下载 Qt SDK 失败。' }
} finally { $env:PYTHONPATH = $previous }
Write-Output "Qt SDK: $qtRoot\$QtVersion\msvc2022_64"
