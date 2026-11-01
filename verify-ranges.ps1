$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
$config = Get-Content -Raw (Join-Path $env:LOCALAPPDATA 'SimpleDownloader\proxy.json') | ConvertFrom-Json
$token = [Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($config.token), $null, [Security.Cryptography.DataProtectionScope]::CurrentUser))
$target = 'https://github.com/NanmiCoder/cc-haha/releases/download/v0.4.4/Claude-Code-Haha-0.4.4-win-x64.exe'
$url = $config.url + '/download?url=' + [uri]::EscapeDataString($target)
$original = Join-Path $env:TEMP 'simple-downloader-github-b4b88c7f248341a7a5a617dfa050bee9\Claude-Code-Haha-0.4.4-win-x64.exe'
if (!(Test-Path $original)) { throw 'Verified reference file is unavailable.' }
$client = [Net.Http.HttpClient]::new()
$client.Timeout = [TimeSpan]::FromSeconds(45)
$offsets = @(0L, 33554432L, 67108864L, 134217728L)
$requests = @()
try {
    foreach ($offset in $offsets) {
        $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, $url)
        $request.Headers.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $token)
        $request.Headers.Range = [Net.Http.Headers.RangeHeaderValue]::new($offset, $offset + 1048575)
        $requests += $client.SendAsync($request)
    }
    [Threading.Tasks.Task]::WhenAll([Threading.Tasks.Task[]]$requests).GetAwaiter().GetResult()
    $file = [IO.File]::OpenRead($original)
    try {
        for ($i = 0; $i -lt $offsets.Count; $i++) {
            $response = $requests[$i].GetAwaiter().GetResult()
            $actual = $response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
            $expected = [byte[]]::new(1048576)
            $file.Position = $offsets[$i]
            $count = $file.Read($expected, 0, $expected.Length)
            if ([int]$response.StatusCode -ne 206 -or $actual.Length -ne $count -or ![Security.Cryptography.CryptographicOperations]::FixedTimeEquals($actual, $expected)) { throw "Range $i did not match." }
        }
    } finally { $file.Dispose() }
    'Four simultaneous 1 MiB ranges match the verified file.'
} finally { $client.Dispose() }
