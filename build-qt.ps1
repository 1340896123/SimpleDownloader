param(
    [string]$QtDirectory = $env:QT_ROOT_DIR,
    # 默认使用仓库内保存的迅雷运行库。
    [string]$ThunderSdkDirectory = (Join-Path $PSScriptRoot 'dependencies\thunder-sdk'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin\qt'),
    [string]$Version,
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
if (!$Version) { $Version = ([xml](Get-Content -Raw (Join-Path $PSScriptRoot 'SimpleDownloader.csproj'))).Project.PropertyGroup.Version }
if (!$QtDirectory) { $QtDirectory = Join-Path $PSScriptRoot 'obj\qt-sdk\6.8.3\msvc2022_64' }
$QtDirectory = (Resolve-Path -LiteralPath $QtDirectory).Path
if (!(Test-Path -LiteralPath (Join-Path $QtDirectory 'lib\cmake\Qt6\Qt6Config.cmake'))) { throw '找不到 Qt 6 MSVC x64 SDK。请运行 setup-qt.ps1 或传入 -QtDirectory。' }
if (!(Get-Command cl.exe -ErrorAction SilentlyContinue)) {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (!(Test-Path -LiteralPath $vswhere)) { throw '请安装 Visual Studio C++ 桌面开发工具。' }
    $vsPath = & $vswhere -latest -prerelease -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (!$vsPath) { throw '未找到 MSVC x64 编译器。' }
    $vcvars = Join-Path $vsPath 'VC\Auxiliary\Build\vcvars64.bat'
    # Import the compiler environment into this process; no visible helper window.
    & $env:ComSpec /d /c "`"$vcvars`" >nul && set" | ForEach-Object {
        if ($_ -match '^([^=]+)=(.*)$') { [Environment]::SetEnvironmentVariable($matches[1], $matches[2], 'Process') }
    }
    if ($LASTEXITCODE -ne 0) { throw '初始化 MSVC 环境失败。' }
}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path
$build = Join-Path $PSScriptRoot 'obj\qt-build'
& cmake -S $PSScriptRoot -B $build -G Ninja -DCMAKE_BUILD_TYPE=Release "-DCMAKE_PREFIX_PATH=$QtDirectory" "-DSD_VERSION=$Version" "-DBUILD_TESTING=$(if ($SkipTests) { 'OFF' } else { 'ON' })"
if ($LASTEXITCODE -ne 0) { throw '配置 Qt 工程失败。' }
& cmake --build $build --parallel
if ($LASTEXITCODE -ne 0) { throw '构建 Qt 界面失败。' }
& dotnet publish (Join-Path $PSScriptRoot 'SimpleDownloader.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false "-p:Version=$Version" "-p:ThunderSdkDirectory=$ThunderSdkDirectory" -o $OutputDirectory
if ($LASTEXITCODE -ne 0) { throw '.NET 后端发布失败。' }
Copy-Item -LiteralPath (Join-Path $build 'qt\SimpleDownloader.exe') -Destination $OutputDirectory -Force
& (Join-Path $QtDirectory 'bin\windeployqt.exe') --release --no-translations --no-opengl-sw --no-system-d3d-compiler --dir $OutputDirectory (Join-Path $OutputDirectory 'SimpleDownloader.exe')
if ($LASTEXITCODE -ne 0) { throw '部署 Qt 运行时失败。' }
# App-local MSVC CRT lets the per-user installer run without an administrator or a global redistributable install.
if ($env:VCToolsRedistDir) {
    $crt = Get-ChildItem -LiteralPath (Join-Path $env:VCToolsRedistDir 'x64') -Directory -Filter 'Microsoft.VC*.CRT' | Select-Object -First 1
    if ($crt) { Get-ChildItem -LiteralPath $crt.FullName -Filter '*.dll' | Copy-Item -Destination $OutputDirectory -Force }
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.md') -Destination $OutputDirectory -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'licenses') -Destination $OutputDirectory -Recurse -Force
if (!$SkipTests) {
    $env:SD_TEST_BACKEND = Join-Path $OutputDirectory 'SimpleDownloader.Backend.exe'
    $env:SD_TEST_SCREENSHOTS = Join-Path $PSScriptRoot 'obj\ui-review-1080p'
    $previousPath = $env:PATH
    try {
        $env:PATH = "$QtDirectory\bin;$OutputDirectory;$previousPath"
        & ctest --test-dir $build --output-on-failure
        if ($LASTEXITCODE -ne 0) { throw '1080P Qt 界面检查失败。' }
    } finally { $env:PATH = $previousPath }
}
Write-Output "Qt + .NET 程序：$OutputDirectory\SimpleDownloader.exe"
