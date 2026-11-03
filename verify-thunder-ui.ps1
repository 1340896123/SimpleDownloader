param([switch]$IncludeDownloads, [string]$QtDirectory = $env:QT_ROOT_DIR)
$ErrorActionPreference = 'Stop'

# Qt Test drives the real Qt widgets through the real .NET JSON-RPC backend.
# UI validation uses a 1920 x 1080 desktop, including 1100 x 760 and 660 x 600 windows; history is isolated.
& (Join-Path $PSScriptRoot 'build-qt.ps1') -QtDirectory $QtDirectory
$project = Join-Path $PSScriptRoot 'checks\SimpleDownloader.Checks.csproj'
$checkArguments = @('run', '--project', $project, '-c', 'Release', '--', $PSScriptRoot)
if (!$IncludeDownloads) { $checkArguments += '--no-downloads' }
& dotnet @checkArguments
if ($LASTEXITCODE -ne 0) { throw 'Desktop verification failed.' }
if ($IncludeDownloads) {
    & python (Join-Path $PSScriptRoot 'checks\rpc_checks.py') (Join-Path $PSScriptRoot 'bin\qt\SimpleDownloader.Backend.exe')
    if ($LASTEXITCODE -ne 0) { throw 'JSON-RPC integration verification failed.' }
}
