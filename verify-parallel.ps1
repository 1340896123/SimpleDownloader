$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
$config = Get-Content -Raw (Join-Path $env:LOCALAPPDATA 'SimpleDownloader\proxy.json') | ConvertFrom-Json
$token = [Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($config.token), $null, [Security.Cryptography.DataProtectionScope]::CurrentUser))
$target = 'https://github.com/NanmiCoder/cc-haha/releases/download/v0.4.4/Claude-Code-Haha-0.4.4-win-x64.exe'
$url = $config.url + '/download?url=' + [uri]::EscapeDataString($target)
$dll = Join-Path $PSScriptRoot 'bin\Release\net8.0-windows\win-x64\SimpleDownloader.dll'
$assembly = [Reflection.Assembly]::LoadFrom($dll)
$type = $assembly.GetType('SimpleDownloader.DownloadForm', $true)
$flags = [Reflection.BindingFlags]::NonPublic -bor [Reflection.BindingFlags]::Static
$probe = $type.GetMethod('SupportsParallelDownloadAsync', $flags)
$supported = $probe.Invoke($null, @($url, $token, [Threading.CancellationToken]::None)).GetAwaiter().GetResult()
if (!$supported) { throw 'The app did not detect parallel download support.' }
$directory = Join-Path $env:TEMP ('simple-downloader-parallel-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $directory | Out-Null
$info = [Diagnostics.ProcessStartInfo]::new((Join-Path $PSScriptRoot 'engine\aria2c.exe'))
$info.UseShellExecute = $false
$info.RedirectStandardInput = $true
$info.RedirectStandardOutput = $true
$info.RedirectStandardError = $true
$info.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
foreach ($argument in @('--no-conf', "--dir=$directory", '--continue=true', '--auto-file-renaming=false', '--allow-overwrite=false', '--summary-interval=1', '--console-log-level=notice', '--enable-color=false', '--split=4', '--max-connection-per-server=4', '--min-split-size=8M', '--input-file=-')) { $info.ArgumentList.Add($argument) }
$child = [Diagnostics.Process]::Start($info)
$child.StandardInput.WriteLine($url)
$child.StandardInput.WriteLine(' header=Authorization: Bearer ' + $token)
$child.StandardInput.WriteLine(' out=Claude-Code-Haha-0.4.4-win-x64.exe')
$child.StandardInput.Close()
$stdout = $child.StandardOutput.ReadToEndAsync()
$stderr = $child.StandardError.ReadToEndAsync()
if (!$child.WaitForExit(180000)) { $child.Kill($true); throw 'Download timed out.' }
$output = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
$path = Join-Path $directory 'Claude-Code-Haha-0.4.4-win-x64.exe'
if ($child.ExitCode -ne 0 -or !(Test-Path $path)) { throw "Download failed with exit code $($child.ExitCode)." }
$hash = (Get-FileHash -Algorithm SHA256 $path).Hash.ToLowerInvariant()
$peak = [regex]::Matches($output, 'CN:(\d+)') | ForEach-Object { [int]$_.Groups[1].Value } | Measure-Object -Maximum | Select-Object -ExpandProperty Maximum
'Probe: supported'
"Maximum observed connections: $peak"
"SHA256: $hash"
"File: $path"
if ($peak -lt 2) { throw 'Parallel connections were not observed.' }
if ($hash -ne 'caf596d0d9d2f0d438f0a3988b77f6b09c07d5e47dc91631ff1e738a730d942d') { throw 'SHA-256 mismatch.' }
'Verified'
