Add-Type -AssemblyName UIAutomationClient
$outDir = Join-Path $env:TEMP ('simple-downloader-github-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $outDir | Out-Null
$exe = Join-Path $PSScriptRoot 'bin\standalone\SimpleDownloader.exe'
$app = Start-Process -FilePath $exe -PassThru
try {
    Start-Sleep -Seconds 3
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $app.Id)
    $window = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
    if (!$window) { throw 'Window not found' }
    $elements = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    $edits = @($elements | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Edit' })
    $edits[0].GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('https://github.com/NanmiCoder/cc-haha/releases/download/v0.4.4/Claude-Code-Haha-0.4.4-win-x64.exe')
    $edits[1].GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($outDir)
    $button = $elements | Where-Object { $_.Current.Name -eq '开始下载' }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $deadline = (Get-Date).AddMinutes(10)
    do {
        Start-Sleep -Seconds 3
        $elements = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        $button = $elements | Where-Object { $_.Current.Name -eq '开始下载' }
    } while (!$button.Current.IsEnabled -and (Get-Date) -lt $deadline)
    $log = $edits[-1].GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
    $texts = @($elements | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Text' } | ForEach-Object { $_.Current.Name })
    Write-Output "STATUS: $($texts -join ' | ')"
    Write-Output "LOG: $log"
    $path = Join-Path $outDir 'Claude-Code-Haha-0.4.4-win-x64.exe'
    if (Test-Path $path) {
        $file = Get-Item $path
        $hash = (Get-FileHash -Algorithm SHA256 $path).Hash.ToLowerInvariant()
        Write-Output "PATH: $path"
        Write-Output "SIZE: $($file.Length)"
        Write-Output "SHA256: $hash"
        if ($file.Length -eq 172731971 -and $hash -eq 'caf596d0d9d2f0d438f0a3988b77f6b09c07d5e47dc91631ff1e738a730d942d') { Write-Output 'VERIFIED' }
        else { Write-Output 'NOT VERIFIED' }
    } else { Write-Output 'FILE NOT FOUND' }
} finally {
    if (!$app.HasExited) { $app.CloseMainWindow() | Out-Null }
}
