$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot 'bin\Release\net8.0-windows\win-x64\SimpleDownloader.dll'))
$store = $assembly.GetType('SimpleDownloader.ProxySettingsStore', $true)
$save = $store.GetMethod('Save')
$load = $store.GetMethod('Load')
$directory = Join-Path $env:TEMP ('simple-downloader-settings-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $directory | Out-Null
$path = Join-Path $directory 'proxy.json'
$exampleToken = 'test-proxy-token-123'
$null = $save.Invoke($null, [object[]]@([string]$path, 'https://proxy.example', [string]$exampleToken))
$raw = Get-Content -LiteralPath $path -Raw
if ($raw.Contains($exampleToken)) { throw 'Token was stored as plaintext.' }
$result = $load.Invoke($null, [object[]]@([string]$path))
if ($result.Item1 -ne 'https://proxy.example' -or $result.Item2 -ne $exampleToken) { throw 'Saved settings did not round-trip.' }
$null = $save.Invoke($null, [object[]]@([string]$path, 'https://new.example', ''))
$result = $load.Invoke($null, [object[]]@([string]$path))
if ($result.Item1 -ne 'https://new.example' -or $result.Item2 -ne '') { throw 'Updated settings did not round-trip.' }
$legacy = Join-Path $env:LOCALAPPDATA 'SimpleDownloader\proxy.json'
if (Test-Path $legacy) { $null = $load.Invoke($null, [object[]]@([string]$legacy)); Write-Output 'Existing encrypted settings are readable.' }
Write-Output 'Encrypted settings save and reload verified.'
