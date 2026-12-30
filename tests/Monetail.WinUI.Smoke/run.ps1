param(
    [Parameter(Mandatory)][string]$AppPath,
    [Parameter(Mandatory)][string]$SmokePath,
    [Parameter(Mandatory)][string]$OutputPath,
    [switch]$Capture,
    [switch]$RepeatParticipantRecovery,
    [string]$Scenario,
    [switch]$ListScenarios
)
$ErrorActionPreference = 'Stop'
if ($PSBoundParameters.ContainsKey('Scenario') -and [string]::IsNullOrWhiteSpace($Scenario)) { throw 'シナリオ名を指定してください。' }
New-Item -ItemType Directory -Force -Path $OutputPath | Out-Null

if ($ListScenarios) {
    if ($Scenario) { throw '-ListScenariosと-Scenarioは併用できません。' }
    $listPath = Join-Path $OutputPath 'scenario-list.json'
    Remove-Item $listPath -ErrorAction SilentlyContinue
    $list = Start-Process -FilePath $SmokePath -ArgumentList @('--output', ('"' + $OutputPath + '"'), '--list-scenarios') -PassThru -RedirectStandardError "$OutputPath/runtime-error.txt"
    if (-not $list.WaitForExit(120000)) { $list.Kill(); throw 'シナリオ一覧の取得が完了しませんでした。' }
    if ($list.ExitCode -ne 0) { throw "シナリオ一覧を取得できませんでした: $($list.ExitCode)" }
    Get-Content $listPath -Raw | ConvertFrom-Json | Format-Table name, suite
    return
}

# PR内の一時診断。新しい入力欄から始まるシナリオを各々のプロセスで検査し、最初の失敗で後続の診断を隠さない。
if (-not $Scenario) {
    $failedScenarios = @()
    foreach ($candidate in @('receipt-history-input', 'receipt-history-recovery', 'receipt-master-candidates', 'receipt-parent-selection', 'receipt-editor-operations', 'receipt-editor-loading', 'receipt-details', 'receipt-stored-details', 'receipt-memos', 'receipt-tax-calculation', 'receipt-tax-loading')) {
        try {
            & $PSCommandPath -AppPath $AppPath -SmokePath $SmokePath -OutputPath (Join-Path $OutputPath "diagnostics/$candidate") -Scenario $candidate
        } catch {
            Write-Host "Diagnostic failure: $candidate - $_"
            $failedScenarios += $candidate
        }
    }
    if ($failedScenarios.Count -gt 0) { throw "個別診断の失敗: $($failedScenarios -join ', ')" }
}

# 製品のエントリーポイントと自己完結した配置で起動することも確認する。
$app = Start-Process -FilePath $AppPath -PassThru -RedirectStandardError "$OutputPath/app-error.txt"
try {
    $until = [DateTime]::UtcNow.AddSeconds(30)
    do {
        Start-Sleep -Milliseconds 100
        $app.Refresh()
        if ($app.HasExited) { throw "製品アプリが起動直後に終了しました: $($app.ExitCode)" }
    } until ($app.MainWindowHandle -ne 0 -or [DateTime]::UtcNow -gt $until)
    if ($app.MainWindowHandle -eq 0) { throw '製品のウィンドウを確認できませんでした。' }
    Write-Host "Product startup OK: $($app.MainWindowTitle)"
} finally {
    if (-not $app.HasExited) {
        $app.CloseMainWindow() | Out-Null
        if (-not $app.WaitForExit(5000)) { $app.Kill() }
    }
}

# カタログ順にプロセスを分け、各120秒の上限と全確認を維持する。
$suites = if ($Scenario) { @('selected') } else { @('transfer-editor', 'connection-flow', 'existing', 'record-lists', 'receipt-editor', 'receipt-history') }
foreach ($suite in $suites) {
    $suiteOutput = if ($suite -eq 'existing') { $OutputPath } else { Join-Path $OutputPath $suite }
    New-Item -ItemType Directory -Force -Path $suiteOutput | Out-Null
    $arguments = @('--output', ('"' + $suiteOutput + '"'))
    if ($Scenario) { $arguments += @('--scenario', $Scenario) }
    elseif ($suite -eq 'connection-flow') { $arguments += @('--scenario', 'connection-flow') }
    else { $arguments += "--${suite}-only" }
    if ($Capture) { $arguments += '--capture' }
    if ($RepeatParticipantRecovery -and $suite -in @('selected', 'existing')) { $arguments += '--repeat-participant-recovery' }
    $resultPath = Join-Path $suiteOutput 'smoke-result.json'
    Remove-Item $resultPath, "$suiteOutput/smoke-error.txt" -ErrorAction SilentlyContinue
    $smoke = Start-Process -FilePath $SmokePath -ArgumentList $arguments -PassThru -RedirectStandardError "$suiteOutput/runtime-error.txt"
    if (-not $smoke.WaitForExit(120000)) {
        $smoke.Kill()
        throw "WinUIスモークテストが完了しませんでした: $suite"
    }
    $result = if (Test-Path $resultPath) { Get-Content $resultPath -Raw | ConvertFrom-Json } else { $null }
    if ($result) {
        foreach ($timing in $result.scenarios) {
            $status = if ($timing.passed) { 'PASS' } else { 'FAIL' }
            Write-Host ("Scenario {0}: {1}, {2:F3} ms, {3} checks" -f $timing.name, $status, $timing.elapsedMilliseconds, $timing.checks)
        }
    }
    if ($smoke.ExitCode -ne 0) {
        if (Test-Path "$suiteOutput/smoke-error.txt") { Get-Content "$suiteOutput/smoke-error.txt" }
        if (Test-Path "$suiteOutput/runtime-error.txt") { Get-Content "$suiteOutput/runtime-error.txt" }
        throw "WinUIスモークテストに失敗しました: $suite / $($smoke.ExitCode)"
    }
    if (-not $result -or -not $result.passed) { throw "WinUIスモークテストの成功結果がありません: $suite" }
    Write-Host "WinUI suite OK: $suite"
    $result.checks | ForEach-Object { Write-Host "OK: $_" }
}
