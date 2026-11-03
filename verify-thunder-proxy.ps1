param([string]$Exe = (Join-Path $PSScriptRoot 'bin\qt\SimpleDownloader.Backend.exe'))
$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot 'bin\Release\net8.0\SimpleDownloader.Backend.dll'))
$store = $assembly.GetType('SimpleDownloader.ProxySettingsStore', $true)
$config = Join-Path $PSScriptRoot 'bin\qt\proxy.json'
if (!(Test-Path $config)) { $config = Join-Path $env:LOCALAPPDATA 'SimpleDownloader\proxy.json' }
$settings = $store.GetMethod('Load').Invoke($null, [object[]]@([string]$config))
$target = 'https://raw.githubusercontent.com/Krusen/BencodeNET/master/LICENSE.md'
$directory = Join-Path $env:TEMP ('thunder-proxy-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $directory | Out-Null
$eventName = 'Local\SimpleDownloader-Test-' + [guid]::NewGuid().ToString('N')
$event = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset, $eventName)
$info = [Diagnostics.ProcessStartInfo]::new($Exe)
$info.UseShellExecute = $false
$info.CreateNoWindow = $true
$info.RedirectStandardInput = $info.RedirectStandardOutput = $info.RedirectStandardError = $true
$info.ArgumentList.Add('--thunder-worker')
$child = [Diagnostics.Process]::Start($info)
try {
    $request = @{ Source=$target; Directory=$directory; CancelEvent=$eventName; ParentProcessId=$PID; FileName='license.txt'; ProxyUrl=$settings.Item1; ProxyToken=$settings.Item2 }
    $child.StandardInput.WriteLine(($request | ConvertTo-Json -Compress))
    $child.StandardInput.Close()
    $output = $child.StandardOutput.ReadToEndAsync()
    $errorText = $child.StandardError.ReadToEndAsync()
    if (!$child.WaitForExit(45000)) { $event.Set() | Out-Null; throw 'Proxy SDK download timed out' }
    if ($child.ExitCode -ne 0) { throw $errorText.GetAwaiter().GetResult() }
    $reference = (Invoke-WebRequest $target).Content
    if ($reference -is [string]) { $reference = [Text.Encoding]::UTF8.GetBytes($reference) }
    $actual = [IO.File]::ReadAllBytes((Join-Path $directory 'license.txt'))
    if (![Security.Cryptography.CryptographicOperations]::FixedTimeEquals([Security.Cryptography.SHA256]::HashData($actual), [Security.Cryptography.SHA256]::HashData($reference))) { throw 'Proxy download checksum mismatch' }
    'PASS: native SDK through the configured Cloudflare Worker, authenticated request, and SHA-256'
} finally {
    if (!$child.HasExited) { $event.Set() | Out-Null; if (!$child.WaitForExit(10000)) { $child.Kill($true) } }
    $child.Dispose(); $event.Dispose()
}
