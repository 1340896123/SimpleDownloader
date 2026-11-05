param([ValidateSet('Snapshot', 'Wait', 'Cleanup')][string]$Mode)
$ErrorActionPreference = 'Stop'
$shell = New-Object -ComObject Shell.Application
$folderPath = $env:SD_REVEAL_FOLDER
$expectedPath = $env:SD_REVEAL_FILE
$originalHandles = @($env:SD_REVEAL_HANDLES | ConvertFrom-Json)
$result = @{}
try {
    if ($Mode -eq 'Snapshot') {
        $result = @{ handles = @($shell.Windows() | ForEach-Object { [string]$_.HWND }) }
    } else {
        $deadline = [DateTime]::UtcNow.AddSeconds(12)
        $result = @{ selected = $false; paths = @() }
        do {
            foreach ($window in @($shell.Windows())) {
                try {
                    # Never report paths from, or close, unrelated user windows.
                    if (![string]::Equals($window.Document.Folder.Self.Path, $folderPath,
                        [StringComparison]::OrdinalIgnoreCase)) { continue }
                    if ($Mode -eq 'Cleanup') {
                        if ([string]$window.HWND -notin $originalHandles) { $window.Quit() }
                        continue
                    }
                    $paths = @($window.Document.SelectedItems() | ForEach-Object { $_.Path })
                    $result = @{ selected = ($paths.Count -eq 1 -and
                        [string]::Equals($paths[0], $expectedPath, [StringComparison]::OrdinalIgnoreCase)); paths = $paths }
                    if ($result.selected) { break }
                } catch { }
            }
            if ($Mode -eq 'Cleanup' -or $result.selected) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
    }
} finally {
    [Runtime.InteropServices.Marshal]::ReleaseComObject($shell) | Out-Null
}
# ASCII transport also works with Windows PowerShell's legacy output encoding.
[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($result | ConvertTo-Json -Compress -Depth 4)))
