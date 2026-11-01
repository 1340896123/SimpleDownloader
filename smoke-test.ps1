Add-Type -AssemblyName UIAutomationClient
$output = Join-Path $env:TEMP ('simple-downloader-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $output | Out-Null
$exe = Join-Path $PSScriptRoot 'bin\standalone\SimpleDownloader.exe'
$app = Start-Process -FilePath $exe -PassThru
try {
    Start-Sleep -Seconds 2
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $app.Id)
    $window = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
    if (!$window) { throw 'Window not found' }
    $elements = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    $edits = @($elements | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Edit' })
    $edits[0].GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('http://127.0.0.1:18765/test.txt')
    $edits[1].GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($output)
    $button = $elements | Where-Object { $_.Current.Name -eq '开始下载' }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Seconds 6
    $path = Join-Path $output 'test.txt'
    if (!(Test-Path $path) -or (Get-Content -Raw $path) -ne 'simple downloader verification') {
        $log = $edits[-1].GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
        throw "Download failed: $log"
    }
    Write-Output 'HTTP download verified'
} finally {
    if (!$app.HasExited) { $app.CloseMainWindow() | Out-Null }
}
