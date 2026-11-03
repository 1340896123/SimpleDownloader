$ErrorActionPreference = 'Stop'
# Isolated queue, real native downloads, and desktop UI regression checks.
& (Join-Path $PSScriptRoot 'verify-thunder-ui.ps1') -IncludeDownloads
if ($LASTEXITCODE -ne 0) { throw 'Queue / desktop smoke test failed.' }
