param([string]$QtVersion = '6.8.3')
$ErrorActionPreference = 'Stop'
$tools = Join-Path $PSScriptRoot 'obj\build-tools'
$qtRoot = Join-Path $PSScriptRoot 'obj\qt-sdk'
& python -m pip install --target $tools aqtinstall==3.3.0
if ($LASTEXITCODE -ne 0) { throw '安装 aqtinstall 失败。' }
$previous = $env:PYTHONPATH
try {
    $env:PYTHONPATH = $tools
    & python -m aqt install-qt windows desktop $QtVersion win64_msvc2022_64 --archives qtbase -O $qtRoot
    if ($LASTEXITCODE -ne 0) { throw '下载 Qt SDK 失败。' }
} finally { $env:PYTHONPATH = $previous }
Write-Output "Qt SDK: $qtRoot\$QtVersion\msvc2022_64"
