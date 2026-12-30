#requires -Version 7.0

<#
.SYNOPSIS
PlanetMiner의 연결된 Unity Editor에서 재컴파일과 선택한 EditMode 테스트를 실행하고 결과를 요약한다.
.DESCRIPTION
입력은 프로젝트/CLI 경로와 CheckOnly, CompileOnly, TestFilter, 명시적인 AllEditModeTests 중 하나다.
CLI 접수 성공을 완료로 간주하지 않고 Editor 준비, 컴파일 종료, 어셈블리 시각과 실제 테스트 건수를 확인한다.
실패/경고는 요약 결과에도 남긴다. Play Mode·입력·렌더·성능의 동작 증거는 제공하지 않는다.
외부 프로세스·poll timeout·선택 테스트 결과는 이 실행 범위가 소유하며 게임 소스/장면/설정은 수정하지 않는다.
#>

[CmdletBinding()]
param(
    [string[]]$TestFilter,
    [switch]$CompileOnly,
    [switch]$AllEditModeTests,
    [switch]$CheckOnly,
    [string]$ProjectPath = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)),
    [string]$UnityCliPath = 'C:\Users\cyc07\AppData\Local\Unity\bin\unity.exe',
    [ValidateRange(1, 30)]
    [int]$InitialPollSeconds = 2,
    [ValidateRange(1, 60)]
    [int]$MaximumPollSeconds = 10,
    [ValidateRange(10, 1800)]
    [int]$TimeoutSeconds = 300,
    [ValidateRange(1, 120)]
    [int]$CommandTimeoutSeconds = 30,
    [ValidateRange(10, 3600)]
    [int]$TestWaitSeconds = 600,
    [string]$ResultPath,
    [string[]]$UnityCliPrefixArguments = @(),
    [ValidateRange(1, 100)]
    [int]$MaximumFailureStackLines = 12,
    [ValidateSet('Text', 'Json')]
    [string]$OutputFormat = 'Text'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:UnityWarnings = [System.Collections.Generic.List[string]]::new()
$script:Commands = @{}

function Stop-Validation {
    param([string]$Kind, [string]$Message)
    $exception = [System.InvalidOperationException]::new($Message)
    $exception.Data['ValidationKind'] = $Kind
    throw $exception
}

# CLI 프로세스만 제한한다. 응답 중단 시 Editor 작업은 계속될 수 있으므로 재제출하지 않는다.
function Invoke-UnityProcess {
    param([Parameter(Mandatory)][string[]]$Arguments, [double]$RequestTimeoutSeconds = $CommandTimeoutSeconds)
    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = $UnityCliPath
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.CreateNoWindow = $true
    foreach ($argument in @($UnityCliPrefixArguments) + $Arguments) {
        $null = $startInfo.ArgumentList.Add($argument)
    }
    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    try {
        if (-not $process.Start()) { Stop-Validation 'ConnectionError' 'Unity CLI 프로세스를 시작하지 못했습니다.' }
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit([int][Math]::Floor($RequestTimeoutSeconds * 1000))) {
            $process.Kill($true)
            $process.WaitForExit()
            Stop-Validation 'ConnectionError' "CLI 응답 제한 ${RequestTimeoutSeconds}초를 넘었습니다. Editor 작업의 상태는 미확인입니다."
        }
        return [pscustomobject]@{
            Stdout = $stdoutTask.GetAwaiter().GetResult()
            Stderr = $stderrTask.GetAwaiter().GetResult()
            ExitCode = $process.ExitCode
        }
    }
    finally { $process.Dispose() }
}

# 오류 항목을 제한된 개수로 요약하되 오류 코드/메시지를 남겨 성공 출력으로 오해하지 않게 한다.
function Get-CompactErrorText {
    param([object[]]$Errors)

    $messages = foreach ($errorItem in @($Errors) | Select-Object -First 3) {
        if ($null -eq $errorItem) {
            continue
        }

        $code = if ($errorItem.PSObject.Properties['code']) { [string]$errorItem.code } else { '' }
        $message = if ($errorItem.PSObject.Properties['message']) { [string]$errorItem.message } else { [string]$errorItem }
        if ($code) { "$code`: $message" } else { $message }
    }

    return ($messages -join '; ')
}

# stdout/stderr를 따로 모으되 JSON/CLI 종료 오류를 함께 판정한다. 접수 성공과 Editor 작업 완료를 구분한다.
function Invoke-UnityJson {
    param([Parameter(Mandatory)][string[]]$Arguments, [double]$RequestTimeoutSeconds = $CommandTimeoutSeconds,
        [ValidateSet('Envelope', 'Catalog', 'EditorCommand')][string]$ResponseKind = 'Envelope', [string]$EditorCommand = '')

    $invocation = Invoke-UnityProcess -Arguments ($Arguments + @('--format', 'json', '--no-banner', '--no-pager', '--non-interactive')) -RequestTimeoutSeconds $RequestTimeoutSeconds
    $stdout = $invocation.Stdout
    $stderr = $invocation.Stderr
    $exitCode = $invocation.ExitCode

    if ([string]::IsNullOrWhiteSpace($stdout)) {
        $detail = if ($stderr) { $stderr.Trim() } else { 'stdout이 비어 있습니다.' }
        Stop-Validation 'ConnectionError' "Unity CLI가 JSON 응답을 반환하지 않았습니다(exit $exitCode): $detail"
    }

    try {
        $response = $stdout | ConvertFrom-Json -Depth 100 -NoEnumerate
    }
    catch {
        Stop-Validation 'ConnectionError' "Unity CLI JSON을 파싱하지 못했습니다(exit $exitCode)."
    }

    # CLI의 root payload는 요청 종류를 확인한 뒤에만 기존 내부 응답 형태로 옮긴다.
    # data가 있는 envelope의 실패/누락을 다른 형식의 성공으로 재해석하지 않는다.
    # test status는 직전 실행의 종료 코드를 반복한다. 상태 조회는 허용하고 실행 결과는 소비자가 판정한다.
    if ($exitCode -ne 0 -and $EditorCommand -eq 'TestStatus' -and $null -ne $response -and
        $response.PSObject.Properties['status'] -and -not $response.PSObject.Properties['data'] -and
        -not $response.PSObject.Properties['command']) {
        switch ($response.status) {
            'completed' {
                if ($response.PSObject.Properties['summary'] -and $response.summary -and
                    $response.summary.PSObject.Properties['failed'] -and $response.summary.PSObject.Properties['total']) {
                    $summary = $response.summary
                    if (($exitCode -eq 2 -and $summary.total -eq 0 -and $summary.failed -eq 0) -or
                        ($exitCode -eq 6 -and $summary.failed -gt 0 -and $summary.total -ge $summary.failed)) {
                        $exitCode = 0
                    }
                }
            }
            'error' {
                if ($exitCode -eq 6 -and $response.PSObject.Properties['message'] -and $response.message) { $exitCode = 0 }
            }
            'cancelled' {
                if ($exitCode -eq 130) { $exitCode = 0 }
            }
        }
    }
    if ($exitCode -eq 0 -and $null -ne $response -and $response -isnot [array] -and
        -not $response.PSObject.Properties['data'] -and -not $response.PSObject.Properties['command']) {
        $hasError = ($response.PSObject.Properties['error'] -and $response.error) -or
            ($response.PSObject.Properties['errors'] -and @($response.errors | Where-Object { $null -ne $_ }).Count -gt 0)
        if ($ResponseKind -eq 'Catalog' -and $response.PSObject.Properties['commands'] -and
            $response.commands -is [array] -and -not $hasError -and
            (-not $response.PSObject.Properties['success'] -or $response.success -eq $true)) {
            $response = [pscustomobject]@{ success=$true; data=$response }
        }
        elseif ($ResponseKind -eq 'EditorCommand') {
            $hasStatus = $response.PSObject.Properties['status'] -and -not [string]::IsNullOrWhiteSpace([string]$response.status)
            $knownPayload = switch ($EditorCommand) {
                'EditorStatus' { $hasStatus -and $response.PSObject.Properties['playMode'] -and $response.PSObject.Properties['compiling'] }
                'Recompile' { $hasStatus }
                'RecompileStatus' { $hasStatus }
                'TestStatus' { $hasStatus }
                'TestInventory' { $response.PSObject.Properties['testNames'] -and $response.testNames -is [array] }
                'TestRun' { $response.PSObject.Properties['success'] -and $response.PSObject.Properties['result'] }
                'Refresh' { $response.PSObject.Properties['refreshed'] -and $response.refreshed -eq $true }
                default { $false }
            }
            # 컴파일 오류 배열은 compile 완료 판정에서 failed와 함께 해석한다.
            $compileResult = $EditorCommand -eq 'RecompileStatus' -and $hasStatus
            $allowsSuccessFlag = -not $response.PSObject.Properties['success'] -or $response.success -eq $true -or $EditorCommand -eq 'TestRun'
            if ($knownPayload -and $allowsSuccessFlag -and (-not $hasError -or ($compileResult -and -not $response.PSObject.Properties['error']))) {
                $response = [pscustomobject]@{ success=$true; data=[pscustomobject]@{ result=$response } }
            }
        }
    }
    if ($null -eq $response -or $response -is [array]) {
        Stop-Validation 'SchemaError' 'Unity CLI 응답이 예상한 JSON 객체가 아닙니다.'
    }

    $warningItems = if ($response.PSObject.Properties['warnings']) { @($response.warnings) } else { @() }
    if ($response.PSObject.Properties['data'] -and $response.data -and $response.data.PSObject.Properties['warnings']) {
        $warningItems += @($response.data.warnings)
    }
    foreach ($warningItem in $warningItems) {
        if ($null -eq $warningItem) { continue }
        $warningText = if ($warningItem.PSObject.Properties['message']) {
            [string]$warningItem.message
        }
        else {
            [string]$warningItem
        }
        if ($warningText) { $script:UnityWarnings.Add($warningText.Trim()) }
    }

    $hasExpectedData = $ResponseKind -eq 'Envelope' -or
        ($response.PSObject.Properties['data'] -and $null -ne $response.data)
    $outerSuccess = $response.PSObject.Properties['success'] -and [bool]$response.success -and $hasExpectedData
    $innerSuccess = -not $response.PSObject.Properties['data'] -or
        $null -eq $response.data -or
        -not $response.data.PSObject.Properties['success'] -or
        [bool]$response.data.success

    if ($exitCode -ne 0 -or -not $outerSuccess -or -not $innerSuccess) {
        $errorItems = @()
        if ($response.PSObject.Properties['errors']) {
            $errorItems += @($response.errors)
        }
        if ($response.PSObject.Properties['error'] -and $response.error) {
            $errorItems += [pscustomobject]@{ message=[string]$response.error }
        }
        $nestedData = if ($response.PSObject.Properties['data']) { $response.data } else { $null }
        if ($null -ne $nestedData) {
            if ($nestedData.PSObject.Properties['errors']) {
                $errorItems += @($nestedData.errors)
            }
        }
        $detail = Get-CompactErrorText -Errors $errorItems
        if (-not $detail) { $detail = "Unity CLI 명령 실패(exit $exitCode)" }
        # 표시 제한과 무관하게 전체 오류를 판정하며 서로 다른 항목의 코드/메시지를 결합하지 않는다.
        $isConnectionError = $false
        foreach ($errorItem in $errorItems) {
            if ($null -eq $errorItem) { continue }
            $code = if ($errorItem.PSObject.Properties['code']) { [string]$errorItem.code } else { '' }
            $message = if ($errorItem.PSObject.Properties['message']) { [string]$errorItem.message } else { '' }
            if ($code -match 'CONNECTION|TIMEOUT|NETWORK|ECONN|NO_INSTANCE|EDITOR_NOT_FOUND|HTTP|UNREACHABLE') {
                $isConnectionError = $true
                break
            }
            if ($code -eq 'COMMAND_FAILED' -and $message -match 'Network error:|socket hang up|ECONNRESET|ECONNREFUSED|ETIMEDOUT') {
                $isConnectionError = $true
                break
            }
        }
        $kind = if ($isConnectionError) { 'ConnectionError' } else { 'CommandError' }
        Stop-Validation $kind $detail
    }

    return $response
}

function Invoke-EditorCommand {
    param([Parameter(Mandatory)][string]$Name, [string[]]$Arguments = @(), [int]$RequestTimeoutSeconds = $CommandTimeoutSeconds)
    $tokens = @('command') + $script:Commands[$Name] + $Arguments + @(
        '--caller', 'plugin', '--skill', 'unity-cli', '--project-path', $ProjectPath)
    return Invoke-UnityJson -Arguments $tokens -RequestTimeoutSeconds $RequestTimeoutSeconds -ResponseKind EditorCommand -EditorCommand $Name
}

# 사전 확인의 읽기 명령만 짧은 연결 중단에서 복구한다. 변경 작업은 이 경로에 넣지 않는다.
function Invoke-EditorRead {
    param([Parameter(Mandatory)][ValidateSet('EditorStatus', 'RecompileStatus', 'TestStatus')][string]$Name)
    for ($attempt = 0; $attempt -lt 3; $attempt++) {
        try { return Invoke-EditorCommand -Name $Name }
        catch {
            if ($_.Exception.Data['ValidationKind'] -ne 'ConnectionError') { throw }
            if ($attempt -eq 2) { throw }
            Start-Sleep -Seconds ($attempt + 1)
        }
    }
}

# 현재 목록에 게시된 이름만 선택하며, 변경 명령의 실패 뒤 다른 이름으로 재제출하지 않는다.
function Resolve-UnityCommands {
    $response = Invoke-UnityJson -Arguments @('command', 'pipeline', 'list_commands', '--group-by', 'flat', '--detail', 'compact', '--caller', 'plugin', '--skill', 'unity-cli', '--project-path', $ProjectPath) -ResponseKind Catalog
    if (-not $response.data.PSObject.Properties['commands']) { Stop-Validation 'SchemaError' 'CLI 명령 목록에 commands가 없습니다.' }
    $available = @($response.data.commands | ForEach-Object { [string]$_.command })
    $required = [ordered]@{
        Recompile = 'script recompile'
        RecompileStatus = 'script recompile_status'
        TestRun = 'test run'
        TestStatus = 'test status'
        TestInventory = 'script eval'
        EditorStatus = 'editor status'
        Refresh = 'script eval'
    }
    foreach ($name in $required.Keys) {
        $command = $required[$name]
        if ($available -notcontains $command) { Stop-Validation 'SchemaError' "필요한 Unity 명령이 없습니다: $command" }
        $script:Commands[$name] = [string[]]($command -split ' ')
    }
}

function Save-ValidationProgress {
    if (-not $ResultPath) { return }
    $parent = Split-Path -Parent $ResultPath
    $null = [System.IO.Directory]::CreateDirectory($parent)
    $temporaryPath = "$ResultPath.$PID.tmp"
    [System.IO.File]::WriteAllText($temporaryPath, ($validationResult | ConvertTo-Json -Depth 12), [System.Text.UTF8Encoding]::new($false))
    [System.IO.File]::Move($temporaryPath, $ResultPath, $true)
}

# Pipeline이 돌려준 명령을 실행하지 않고, 요청한 작업의 상태 명령과 실행 ID가 일치하는지 확인한다.
function Get-PipelineOperationId {
    param($Operation, [string]$StatusCommand)
    if (-not $Operation -or -not $Operation.PSObject.Properties['id'] -or
        $Operation.id -isnot [string] -or [string]::IsNullOrWhiteSpace($Operation.id) -or
        -not $Operation.PSObject.Properties['status'] -or -not $Operation.status) {
        Stop-Validation 'SchemaError' 'Pipeline 실행 ID 또는 상태 조회 정보가 없습니다.'
    }
    $poll = $Operation.status
    if (-not $poll.PSObject.Properties['command'] -or $poll.command -isnot [string] -or
        -not $poll.PSObject.Properties['args'] -or -not $poll.args -or
        -not $poll.args.PSObject.Properties['id'] -or $poll.args.id -isnot [string]) {
        Stop-Validation 'SchemaError' 'Pipeline 상태 조회 명령 또는 ID가 잘못되었습니다.'
    }
    if ($poll.command -cne $StatusCommand -or $poll.args.id -cne $Operation.id) {
        Stop-Validation 'MismatchedReceipt' "접수된 작업의 상태 조회 명령 또는 ID가 다릅니다: $StatusCommand"
    }
    return $Operation.id
}

function Submit-EditorOperation {
    param([string]$Name, [string[]]$Arguments = @(), [string]$Filter = '')
    Assert-EditorValidationState
    $validationResult.operation = [ordered]@{ kind=$Name; filter=$Filter; submittedAt=[DateTime]::UtcNow.ToString('o'); status='submitting' }
    Save-ValidationProgress
    if ($Name -eq 'TestRun') {
        # 현재 CLI의 비동기 테스트는 빈 본문으로 접수될 수 있다. 제출한 명령의 작업 ID로 접수 완료를 확인한다.
        $submissionTimer = [Diagnostics.Stopwatch]::StartNew()
        $submission = Invoke-EditorCommand -Name $Name -Arguments ($Arguments + '--detach')
        $ticket = $submission.data
        if (-not $ticket -or -not $ticket.PSObject.Properties['jobId'] -or -not $ticket.jobId -or
            -not $ticket.PSObject.Properties['command'] -or $ticket.command -ne 'test run') {
            Stop-Validation 'SchemaError' '테스트 접수 작업 ID를 확인할 수 없습니다.'
        }
        $validationResult.operation['jobId'] = $ticket.jobId
        Save-ValidationProgress
        $connectionFailures = 0
        while (($remainingSeconds = $CommandTimeoutSeconds - $submissionTimer.Elapsed.TotalSeconds) -gt 0) {
            try {
                $job = (Invoke-UnityJson -Arguments @('job', 'status', $ticket.jobId, '--project-path', $ProjectPath) -RequestTimeoutSeconds $remainingSeconds).data
                $connectionFailures = 0
                if (-not $job -or $job.jobId -ne $ticket.jobId -or $job.command -ne 'test run') {
                    Stop-Validation 'MismatchedReceipt' '제출한 테스트와 다른 접수 작업입니다.'
                }
                if ($job.state -eq 'completed') { break }
                if ($job.state -notin @('queued','running')) {
                    $reason = if ($job.PSObject.Properties['errorDetails'] -and $job.errorDetails) { $job.errorDetails }
                        elseif ($job.PSObject.Properties['error'] -and $job.error) { $job.error } else { $job.state }
                    Stop-Validation 'CommandRejected' "테스트 접수 작업이 종료됐습니다: $reason"
                }
            }
            catch {
                if ($_.Exception.Data['ValidationKind'] -ne 'ConnectionError') { throw }
                $connectionFailures++
                if ($connectionFailures -gt 2 -and $submissionTimer.Elapsed.TotalSeconds -lt $CommandTimeoutSeconds) { throw }
            }
            $remainingMs = $CommandTimeoutSeconds * 1000 - $submissionTimer.ElapsedMilliseconds
            if ($remainingMs -gt 0) { Start-Sleep -Milliseconds ([int][Math]::Min(250, $remainingMs)) }
        }
        if ($submissionTimer.Elapsed.TotalSeconds -ge $CommandTimeoutSeconds) {
            Stop-Validation 'TimedOut' "테스트 접수 작업의 완료를 ${CommandTimeoutSeconds}초 안에 확인하지 못했습니다."
        }
        if ($null -eq $job.result) {
            $validationResult.operation.status = 'submitted'
            Save-ValidationProgress
            return
        }
        $receipt = $job.result
    } else {
        $receipt = Get-UnityCommandResult -Response (Invoke-EditorCommand -Name $Name -Arguments $Arguments)
    }
    if ($receipt.PSObject.Properties['success']) {
        if (-not [bool]$receipt.success) {
            $validationResult.operation.status = 'unconfirmed'
            $reason = if ($receipt.PSObject.Properties['message']) { [string]$receipt.message } else { '내부 접수 실패' }
            Stop-Validation 'CommandRejected' "$reason. 이전 완료 결과를 이번 실행에 사용하지 않습니다."
        }
    }
    if ($receipt.PSObject.Properties['operation']) {
        $statusCommand = if ($Name -eq 'TestRun') { 'test status' } else { 'script recompile_status' }
        $id = Get-PipelineOperationId -Operation $receipt.operation -StatusCommand $statusCommand
        $validationResult.operation['operationId'] = $id
        $validationResult.operation.status = 'submitted'
        Save-ValidationProgress
        return $id
    }
    if ($Name -eq 'TestRun') {
        if (-not $receipt.PSObject.Properties['success'] -or -not $receipt.PSObject.Properties['result'] -or -not $receipt.PSObject.Properties['Mode']) {
            $validationResult.operation.status = 'unconfirmed'
            Stop-Validation 'SchemaError' '테스트의 내부 접수 성공과 실행 상태를 확인할 수 없습니다.'
        }
        if ([string]$receipt.result -notin @('running', 'started') -or [string]$receipt.Mode -ne 'EditMode') {
            $validationResult.operation.status = 'unconfirmed'
            Stop-Validation 'MismatchedReceipt' '요청한 비동기 EditMode 테스트의 접수 상태/모드와 응답이 다릅니다.'
        }
        $appliedFilter = if ($receipt.PSObject.Properties['FilterApplied']) { [string]$receipt.FilterApplied } else { '' }
        $expectedFilter = if ($Filter) { "testname: $Filter" } else { '' }
        if ($appliedFilter -ne $expectedFilter) {
            $validationResult.operation.status = 'unconfirmed'
            Stop-Validation 'MismatchedReceipt' "요청한 테스트 필터와 접수 응답이 다릅니다: $appliedFilter"
        }
        $validationResult.operation['filterApplied'] = $appliedFilter
    }
    $validationResult.operation.status = 'submitted'
    foreach ($idName in @('operationId', 'jobId', 'runId', 'StatusPath')) {
        if ($receipt.PSObject.Properties[$idName]) { $validationResult.operation[$idName] = $receipt.$idName }
    }
    Save-ValidationProgress
}

# Editor가 현재 실행 상태를 명시한 경우에만 검증 작업을 시작한다.
function Assert-EditorValidationState {
    $editorState = Get-UnityCommandResult -Response (Invoke-EditorRead -Name EditorStatus)
    $status = if ($editorState.PSObject.Properties['status']) { [string]$editorState.status } else { '' }
    $playMode = if ($editorState.PSObject.Properties['playMode']) { [string]$editorState.playMode } else { '' }
    $validationResult.editorState = @{ status=$status; playMode=$playMode }
    if (-not $status -or -not $playMode -or -not $editorState.PSObject.Properties['compiling']) {
        Stop-Validation 'SchemaError' 'Editor의 실행 상태를 확인할 수 없습니다.'
    }
    $busyStates = @('playing', 'paused', 'starting', 'stopping', 'compiling')
    if ($status -in $busyStates -or $playMode -in $busyStates) {
        Stop-Validation 'EditorBusy' "Editor의 기존 상태를 유지합니다: status=$status, playMode=$playMode"
    }
    foreach ($flag in @('compiling', 'domainReloadInProgress')) {
        if (-not $editorState.PSObject.Properties[$flag]) {
            continue
        }
        if ([bool]$editorState.$flag) {
            Stop-Validation 'EditorBusy' "Editor의 기존 상태를 유지합니다: $flag=true"
        }
    }
}

# Pipeline 버전에 따라 result가 객체 또는 JSON 문자열일 수 있다. 외부 응답 포장과 실제 작업 결과를 분리해 해석한다.
function Get-UnityCommandResult {
    param([Parameter(Mandatory)]$Response)

    if (-not $Response.PSObject.Properties['data'] -or $null -eq $Response.data) {
        Stop-Validation 'SchemaError' 'Unity CLI 응답에 data가 없습니다.'
    }

    $result = $Response.data.result
    if ($result -is [string]) {
        try {
            return $result | ConvertFrom-Json -Depth 100
        }
        catch {
            Stop-Validation 'SchemaError' 'Unity command result JSON을 파싱하지 못했습니다.'
        }
    }

    if ($null -eq $result) {
        Stop-Validation 'SchemaError' 'Unity CLI 응답에 command result가 없습니다.'
    }

    return $result
}

# 비동기 작업은 다시 제출하지 않고 상태만 조회한다. poll 간격을 늘리되 timeout/실패를 성공으로 승격하지 않는다.
function Wait-UnityOperation {
    param(
        [Parameter(Mandatory)][ValidateSet('RecompileStatus', 'TestStatus')][string]$StatusCommand,
        [Parameter(Mandatory)][string[]]$CompletedStatuses,
        [string]$OperationId,
        [int]$WaitSeconds = $TimeoutSeconds
    )

    $deadline = [DateTime]::UtcNow.AddSeconds($WaitSeconds)
    $pollSeconds = $InitialPollSeconds
    $lastStatus = $null
    $connectionFailures = 0
    $readArguments = @()
    if ($StatusCommand -eq 'TestStatus') { $readArguments += @('--detail', 'full') }
    if ($OperationId) { $readArguments += @('--id', $OperationId) }

    while ([DateTime]::UtcNow -lt $deadline) {
        $remainingSeconds = ($deadline - [DateTime]::UtcNow).TotalSeconds
        if ($remainingSeconds -le 0) { break }
        $requestLimit = [int][Math]::Ceiling([Math]::Min($CommandTimeoutSeconds, $remainingSeconds))
        try {
            $response = Invoke-EditorCommand -Name $StatusCommand -Arguments $readArguments -RequestTimeoutSeconds $requestLimit
        }
        catch {
            if ($_.Exception.Data['ValidationKind'] -ne 'ConnectionError') { throw }
            $connectionFailures++
            if ($connectionFailures -gt 2) { throw }
            $remainingMilliseconds = [Math]::Max(0, ($deadline - [DateTime]::UtcNow).TotalMilliseconds)
            Start-Sleep -Milliseconds ([int][Math]::Min($pollSeconds * 1000, $remainingMilliseconds))
            continue
        }
        $connectionFailures = 0
        $result = Get-UnityCommandResult -Response $response
        $status = [string]$result.status
        if ($status -eq 'superseded') {
            Stop-Validation 'MismatchedReceipt' "$StatusCommand 실행이 다른 작업으로 대체되었습니다: $OperationId"
        }
        if ($OperationId -and (-not $result.PSObject.Properties['id'] -or
            $result.id -isnot [string] -or $result.id -cne $OperationId)) {
            Stop-Validation 'MismatchedReceipt' "$StatusCommand 응답에서 요청한 실행 ID를 확인할 수 없습니다: $OperationId"
        }
        if ($StatusCommand -eq 'RecompileStatus') {
            $validationResult.compile.status = $status
        }

        if ($status -ne $lastStatus) {
            Write-Verbose "$StatusCommand 상태: $status"
            $lastStatus = $status
        }

        if ($CompletedStatuses -contains $status) {
            $validationResult.operation.status = $status
            Save-ValidationProgress
            return $result
        }

        if ($status -in @('error', 'failed', 'cancelled', 'canceled', 'aborted', 'interrupted')) {
            $detail = if ($result.PSObject.Properties['message']) { [string]$result.message } else { '' }
            if (-not $detail -and $result.PSObject.Properties['errors']) {
                $detail = Get-CompactErrorText -Errors @($result.errors)
            }
            if (-not $detail) { $detail = "작업이 $status 상태로 종료됐습니다." }
            $validationResult.operation.status = $status
            Save-ValidationProgress
            $kind = if ($StatusCommand -eq 'TestStatus') { 'TestExecutionError' } else { 'CompileFailure' }
            Stop-Validation $kind $detail
        }

        if ($result.PSObject.Properties['failed'] -and [bool]$result.failed) {
            return $result
        }

        $remainingMilliseconds = [Math]::Max(0, ($deadline - [DateTime]::UtcNow).TotalMilliseconds)
        Start-Sleep -Milliseconds ([int][Math]::Min($pollSeconds * 1000, $remainingMilliseconds))
        $pollSeconds = [Math]::Min($MaximumPollSeconds, [Math]::Ceiling($pollSeconds * 1.5))
    }

    Stop-Validation 'TimedOut' "$StatusCommand 완료를 ${WaitSeconds}초 안에 확인하지 못했습니다. 작업을 재제출하지 말고 기록된 작업과 Editor 대화상자/연결 상태를 확인하세요."
}

# 편집기 연결이 있더라도 컴파일/도메인 재로딩이 진행 중이면 다음 검증을 시작하지 않는다.
function Wait-EditorReady {
    param([switch]$FailIfBusy)
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $pollSeconds = $InitialPollSeconds
    $lastState = $null
    $normalizedProject = [System.IO.Path]::GetFullPath($ProjectPath).TrimEnd('\', '/')

    while ([DateTime]::UtcNow -lt $deadline) {
        $remainingSeconds = ($deadline - [DateTime]::UtcNow).TotalSeconds
        if ($remainingSeconds -le 0) { break }
        $requestLimit = [int][Math]::Ceiling([Math]::Min($CommandTimeoutSeconds, $remainingSeconds))
        $response = Invoke-UnityJson -Arguments @('status', '--project-path', $ProjectPath) -RequestTimeoutSeconds $requestLimit
        $instances = @($response.data.instances)
        $instance = $instances | Where-Object {
            [System.IO.Path]::GetFullPath([string]$_.project).TrimEnd('\', '/') -eq $normalizedProject
        } | Select-Object -First 1

        if ($null -eq $instance) {
            throw "연결된 Planet Miner Editor를 찾지 못했습니다: $ProjectPath"
        }

        $state = [string]$instance.state
        if ($state -ne $lastState) {
            Write-Verbose "Editor 상태: $state"
            $lastState = $state
        }

        if ($state -eq 'ready') {
            return
        }

        if ($FailIfBusy) { Stop-Validation 'EditorBusy' "Editor가 준비 상태가 아닙니다: $state" }

        $remainingMilliseconds = [Math]::Max(0, ($deadline - [DateTime]::UtcNow).TotalMilliseconds)
        Start-Sleep -Milliseconds ([int][Math]::Min($pollSeconds * 1000, $remainingMilliseconds))
        $pollSeconds = [Math]::Min($MaximumPollSeconds, [Math]::Ceiling($pollSeconds * 1.5))
    }

    throw "Editor가 ${TimeoutSeconds}초 안에 ready 상태가 되지 않았습니다."
}

# up_to_date 응답만으로 최신 소스 반영을 보장하지 않는다. 런타임/선택 테스트 어셈블리 시각을 각 소스 집합과 비교한다.
function Assert-AssemblyFreshness {
    param([switch]$IncludeEditorAssembly)

    $assetsPath = Join-Path $ProjectPath 'Assets'
    $assemblyPath = Join-Path $ProjectPath 'Library\ScriptAssemblies\Assembly-CSharp.dll'
    if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) {
        throw "컴파일 어셈블리를 찾지 못했습니다: $assemblyPath"
    }

    $runtimeSources = Get-ChildItem -LiteralPath $assetsPath -Filter '*.cs' -File -Recurse |
        Where-Object { $_.FullName -notmatch '[\\/]Editor[\\/]' }
    $latestRuntimeSource = $runtimeSources | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    $runtimeAssembly = Get-Item -LiteralPath $assemblyPath
    if ($latestRuntimeSource -and $runtimeAssembly.LastWriteTimeUtc -lt $latestRuntimeSource.LastWriteTimeUtc) {
        throw "Assembly-CSharp.dll이 최신 C# 소스보다 오래되었습니다: $($latestRuntimeSource.FullName)"
    }

    if ($IncludeEditorAssembly) {
        $editorAssemblyPath = Join-Path $ProjectPath 'Library\ScriptAssemblies\Assembly-CSharp-Editor.dll'
        if (-not (Test-Path -LiteralPath $editorAssemblyPath -PathType Leaf)) {
            throw "EditMode 테스트 어셈블리를 찾지 못했습니다: $editorAssemblyPath"
        }

        $editorSources = Get-ChildItem -LiteralPath $assetsPath -Filter '*.cs' -File -Recurse |
            Where-Object { $_.FullName -match '[\\/]Editor[\\/]' }
        $latestEditorSource = $editorSources | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
        $editorAssembly = Get-Item -LiteralPath $editorAssemblyPath
        if ($latestEditorSource -and $editorAssembly.LastWriteTimeUtc -lt $latestEditorSource.LastWriteTimeUtc) {
            throw "Assembly-CSharp-Editor.dll이 최신 Editor C# 소스보다 오래되었습니다: $($latestEditorSource.FullName)"
        }
    }
}

# 실행 순서와 관계없이 같은 이름이 탐색된 횟수만큼 완료 결과에 있어야 한다.
function Assert-TestCaseSet {
    param([string[]]$ExpectedNames, $TestResult)
    if (-not $TestResult.PSObject.Properties['results'] -or $TestResult.results -isnot [array]) {
        Stop-Validation 'SchemaError' '완료된 테스트의 개별 결과 목록이 없습니다.'
    }
    if ($TestResult.summary.total -ne $ExpectedNames.Count -or $TestResult.results.Count -ne $ExpectedNames.Count) {
        Stop-Validation 'MismatchedReceipt' "탐색한 테스트 $($ExpectedNames.Count)건과 완료 통계 $($TestResult.summary.total)건 또는 결과 $($TestResult.results.Count)건이 일치하지 않습니다."
    }
    $remaining = [Collections.Generic.Dictionary[string,int]]::new([StringComparer]::Ordinal)
    foreach ($name in $ExpectedNames) {
        $count = 0
        $null = $remaining.TryGetValue($name, [ref]$count)
        $remaining[$name] = $count + 1
    }
    foreach ($row in $TestResult.results) {
        $count = 0
        if ($null -eq $row -or -not $row.PSObject.Properties['fullName'] -or $row.fullName -isnot [string] -or
            -not $remaining.TryGetValue($row.fullName, [ref]$count) -or $count -eq 0) {
            Stop-Validation 'MismatchedReceipt' '완료된 테스트 이름 또는 중복 횟수가 실행 전 목록과 다릅니다.'
        }
        $remaining[$row.fullName] = $count - 1
    }
}

# 전체 테스트 로그 대신 실패 이름/메시지/제한된 스택만 보관한다. 실패 건수/실패 존재 자체는 숨기지 않는다.
function Get-FailedTestDetails {
    param([Parameter(Mandatory)]$TestResult)

    $failures = foreach ($test in @($TestResult.results) | Where-Object { $_.Status -eq 'Failed' }) {
        $stackLines = @()
        if ($test.StackTrace) {
            $stackLines = @([string]$test.StackTrace -split "`r?`n" | Select-Object -First $MaximumFailureStackLines)
        }

        [ordered]@{
            name = [string]$test.FullName
            message = ([string]$test.Message).Trim()
            stack = $stackLines
        }
    }

    return @($failures)
}

# 같은 검증 결과를 기계용 JSON 또는 사람용 요약으로 출력한다. 출력 형식 선택이 실행/검증 범위를 바꾸지는 않는다.
function Write-ValidationResult {
    param(
        [Parameter(Mandatory)]$Result,
        [Parameter(Mandatory)][int]$ExitCode
    )

    if ($OutputFormat -eq 'Json') {
        $Result | ConvertTo-Json -Depth 8 -Compress
        return
    }

    $overall = if ($Result.success) { 'PASS' } else { 'FAIL' }
    Write-Output "Unity validation: $overall"
    Write-Output "Compile: $($Result.compile.status) | Assembly freshness: $($Result.compile.assemblyFreshness)"
    if ($Result.compile.testAssemblyFreshness -ne 'not_checked') {
        Write-Output "Test assembly freshness: $($Result.compile.testAssemblyFreshness)"
    }

    foreach ($test in @($Result.tests)) {
        Write-Output ("Tests: {0} | Total: {1} | Passed: {2} | Failed: {3} | Skipped: {4} | Inconclusive: {5} | Duration: {6}s" -f
            $test.filter, $test.total, $test.passed, $test.failed, $test.skipped, $test.inconclusive, $test.duration)
        foreach ($failure in @($test.failures)) {
            Write-Output "Failed: $($failure.name)"
            if ($failure.message) { Write-Output "Message: $($failure.message)" }
            if ($failure.stack.Count -gt 0) { Write-Output "Stack:`n$($failure.stack -join "`n")" }
        }
    }

    if ($Result.error) {
        Write-Output "Error: $($Result.error)"
    }

    foreach ($warning in @($Result.warnings)) {
        Write-Output "Warning: $warning"
    }

    if ($ExitCode -ne 0) {
        Write-Output "Exit code: $ExitCode"
    }
}

$validationResult = [ordered]@{
    success = $false
    project = $null
    runId = [Guid]::NewGuid().ToString('N')
    cliVersion = $null
    commands = @{}
    editorState = @{}
    resultPath = $null
    operation = $null
    errorKind = $null
    compile = [ordered]@{
        status = 'not_run'
        assemblyFreshness = 'not_checked'
        testAssemblyFreshness = 'not_checked'
    }
    tests = @()
    error = $null
    warnings = @()
}
$projectMutex = $null
$ownsMutex = $false

try {
    if (-not (Test-Path -LiteralPath $UnityCliPath -PathType Leaf)) {
        throw "Unity CLI를 찾지 못했습니다: $UnityCliPath"
    }

    if (-not (Test-Path -LiteralPath $ProjectPath -PathType Container)) {
        throw "프로젝트 경로를 찾지 못했습니다: $ProjectPath"
    }

    $ProjectPath = (Resolve-Path -LiteralPath $ProjectPath).Path
    $validationResult.project = $ProjectPath

    # 바인딩 여부로 모드를 정하고 빈 필터를 거부해 null/공백이 전체 실행으로 바뀌지 않게 한다.
    $hasFilter = $PSBoundParameters.ContainsKey('TestFilter')
    $selectedModes = @(@(
            [bool]$CompileOnly,
            [bool]$AllEditModeTests,
            [bool]$CheckOnly,
            $hasFilter
        ) | Where-Object { $_ })
    if ($selectedModes.Count -ne 1) {
        Stop-Validation 'InvalidArguments' 'CheckOnly, CompileOnly, TestFilter, AllEditModeTests 중 정확히 하나를 지정하세요.'
    }
    if ($hasFilter) {
        if ($null -eq $TestFilter) { Stop-Validation 'InvalidArguments' 'TestFilter는 null일 수 없습니다.' }
        if ($TestFilter.Count -eq 0) { Stop-Validation 'InvalidArguments' 'TestFilter는 비어 있을 수 없습니다.' }
        foreach ($filter in $TestFilter) {
            if ([string]::IsNullOrWhiteSpace($filter)) { Stop-Validation 'InvalidArguments' '빈 테스트 필터는 전체 테스트로 확대하지 않습니다.' }
        }
        $TestFilter = @($TestFilter | ForEach-Object { $_.Trim() } | Select-Object -Unique)
    }

    if (-not $ResultPath) { $ResultPath = Join-Path $ProjectPath "Logs/Codex/VerifyUnity/$($validationResult.runId).json" }
    $ResultPath = [System.IO.Path]::GetFullPath($ResultPath)
    $validationResult.resultPath = $ResultPath
    $mutexKey = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData(
        [System.Text.Encoding]::UTF8.GetBytes($ProjectPath.TrimEnd('\', '/').ToUpperInvariant())))
    $projectMutex = [System.Threading.Mutex]::new($false, "PlanetMiner.UnityValidation.$mutexKey")
    try { $ownsMutex = $projectMutex.WaitOne(0) }
    catch [System.Threading.AbandonedMutexException] { $ownsMutex = $true }
    if (-not $ownsMutex) { Stop-Validation 'EditorBusy' '같은 프로젝트의 다른 검증 래퍼가 실행 중입니다.' }

    $versionResponse = Invoke-UnityProcess -Arguments @('--version')
    if ($versionResponse.ExitCode -ne 0) { Stop-Validation 'ConnectionError' 'Unity CLI 버전을 확인하지 못했습니다.' }
    $validationResult.cliVersion = $versionResponse.Stdout.Trim()
    Resolve-UnityCommands
    $validationResult.commands = $script:Commands
    Wait-EditorReady -FailIfBusy
    $existingCompile = Get-UnityCommandResult -Response (Invoke-EditorRead -Name RecompileStatus)
    $existingTests = Get-UnityCommandResult -Response (Invoke-EditorRead -Name TestStatus)
    Assert-EditorValidationState
    if ([string]$existingCompile.status -in @('queued', 'pending', 'triggered', 'compiling', 'reloading', 'running', 'in_progress') -or
        [string]$existingTests.status -in @('queued', 'pending', 'running', 'executing', 'in_progress')) {
        Stop-Validation 'EditorBusy' '기존 컴파일/테스트가 진행 중입니다. 이전 작업 상태를 확인하고 새 작업은 제출하지 않습니다.'
    }
    if ($CheckOnly) {
        $validationResult.success = $true
        $exitCode = 0
    }
    else {

        Wait-EditorReady

        $assetsNeedRefresh = $false
        try {
            Assert-AssemblyFreshness -IncludeEditorAssembly:(-not $CompileOnly)
        }
        catch {
            $assetsNeedRefresh = $true
            Write-Verbose "오래된 어셈블리를 감지해 Unity AssetDatabase를 새로고칩니다: $($_.Exception.Message)"
        }

        if ($assetsNeedRefresh) {
            $null = Invoke-EditorCommand -Name Refresh -Arguments @(
                '--code', 'UnityEditor.AssetDatabase.Refresh(UnityEditor.ImportAssetOptions.ForceUpdate); return new { refreshed = true };',
                '--timeout', [string]$CommandTimeoutSeconds
            )
            Wait-EditorReady
        }

        $compileId = Submit-EditorOperation -Name Recompile -Arguments @('--focus', 'false')
        if ($compileId) { $validationResult.compile['operationId'] = $compileId }
        $compileResult = Wait-UnityOperation -StatusCommand RecompileStatus -OperationId $compileId -CompletedStatuses @('completed', 'up_to_date')
        if (-not $compileResult.PSObject.Properties['failed'] -or -not $compileResult.PSObject.Properties['errors']) {
            Stop-Validation 'SchemaError' '컴파일 완료 응답에서 failed/errors를 확인할 수 없습니다.'
        }
        $compileErrors = @($compileResult.errors)
        if (($compileResult.PSObject.Properties['failed'] -and [bool]$compileResult.failed) -or $compileErrors.Count -gt 0) {
            $detail = Get-CompactErrorText -Errors $compileErrors
            if (-not $detail) { $detail = 'Unity 재컴파일이 실패했습니다.' }
            Stop-Validation 'CompileFailure' $detail
        }

        Wait-EditorReady
        Assert-AssemblyFreshness -IncludeEditorAssembly:(-not $CompileOnly)
        $validationResult.compile.assemblyFreshness = 'fresh'
        if (-not $CompileOnly) {
            $validationResult.compile.testAssemblyFreshness = if ($assetsNeedRefresh) {
                'asset_refresh_then_recompile'
            }
            else {
                'fresh_before_test'
            }
        }

        if (-not $CompileOnly) {
            $inventory = Get-UnityCommandResult -Response (Invoke-EditorCommand -Name TestInventory -Arguments @(
                '--file', (Join-Path $PSScriptRoot 'List-EditModeTestCases.cs'),
                '--timeout', [string]$CommandTimeoutSeconds
            ))
            if (-not $inventory.PSObject.Properties['testNames'] -or $inventory.testNames -isnot [array] -or
                @($inventory.testNames | Where-Object { $_ -isnot [string] -or [string]::IsNullOrWhiteSpace($_) }).Count -gt 0) {
                Stop-Validation 'SchemaError' '실행 전 EditMode 테스트 이름 목록을 확인할 수 없습니다.'
            }
            # 빈 문자열은 명시적 전체 모드의 내부 표식이다. 사용자가 입력한 빈 필터는 앞에서 거부한다.
            $filters = if ($AllEditModeTests) { @('') } else { @($TestFilter) }
            foreach ($filter in $filters) {
                [string[]]$expectedNames = @($inventory.testNames | Where-Object {
                    -not $filter -or $_.IndexOf($filter, [StringComparison]::OrdinalIgnoreCase) -ge 0
                })
                $testArguments = @(
                    '--mode', 'editor', '--async-tests', 'true'
                )
                if (-not $AllEditModeTests) {
                    $testArguments += @('--filter', $filter)
                }

                $testId = Submit-EditorOperation -Name TestRun -Arguments $testArguments -Filter $filter
                $testResult = Wait-UnityOperation -StatusCommand TestStatus -OperationId $testId -CompletedStatuses @('completed') -WaitSeconds $TestWaitSeconds
                if (-not $testResult.PSObject.Properties['summary'] -or $null -eq $testResult.summary) {
                    Stop-Validation 'SchemaError' '완료된 테스트 응답에 summary가 없습니다.'
                }
                $summary = $testResult.summary
                foreach ($field in @('total', 'passed', 'failed', 'skipped', 'inconclusive')) {
                    if (-not $summary.PSObject.Properties[$field] -or [int]$summary.$field -lt 0) {
                        Stop-Validation 'SchemaError' "테스트 통계 필드가 없거나 잘못되었습니다: $field"
                    }
                }

                Assert-TestCaseSet -ExpectedNames $expectedNames -TestResult $testResult
                $failures = Get-FailedTestDetails -TestResult $testResult
                $testSummary = [ordered]@{
                    filter = if ($AllEditModeTests) { '<all EditMode tests>' } else { $filter }
                    jobId = $validationResult.operation.jobId
                    operationId = $testId
                    total = [int]$summary.total
                    passed = [int]$summary.passed
                    failed = [int]$summary.failed
                    skipped = [int]$summary.skipped
                    inconclusive = [int]$summary.inconclusive
                    duration = [double]$testResult.duration
                    failures = $failures
                }
                $validationResult.tests += $testSummary
                Save-ValidationProgress
                if ($testSummary.total -le 0) { Stop-Validation 'NoTests' "필터에 해당하는 테스트가 실행되지 않았습니다: $filter" }
                if ($testSummary.failed -gt 0) { Stop-Validation 'TestFailure' "테스트 $($testSummary.failed)건이 실패했습니다: $filter" }
                if ($testSummary.skipped -gt 0 -or $testSummary.inconclusive -gt 0 -or $testSummary.passed -ne $testSummary.total) {
                    Stop-Validation 'IncompleteTests' "실행되지 않았거나 결과가 확정되지 않은 테스트가 있습니다: $filter"
                }
            }

        }

        $validationResult.success = @($validationResult.tests | Where-Object { $_.failed -gt 0 }).Count -eq 0
        $exitCode = if ($validationResult.success) { 0 } else { 1 }
    }
}
catch {
    $validationResult.error = $_.Exception.Message
    $validationResult.errorKind = if ($_.Exception.Data['ValidationKind']) { $_.Exception.Data['ValidationKind'] } else { 'ValidationError' }
    $exitCode = if ($validationResult.errorKind -in @('CompileFailure', 'TestFailure', 'TestExecutionError', 'NoTests', 'IncompleteTests')) { 1 } else { 3 }
}
finally {
    $validationResult.warnings = @($script:UnityWarnings | Select-Object -Unique)
    if (-not $validationResult.success -and $null -ne $validationResult.operation -and
        $validationResult.operation.status -in @('submitting', 'submitted')) {
        $validationResult.operation.status = 'unconfirmed'
    }
    try { Save-ValidationProgress }
    catch {
        $validationResult.success = $false
        $validationResult.errorKind = 'EvidenceWriteError'
        $validationResult.error = "검증 결과를 저장하지 못했습니다: $($_.Exception.Message)"
        $exitCode = 3
    }
    if ($ownsMutex) { $projectMutex.ReleaseMutex() }
    if ($null -ne $projectMutex) { $projectMutex.Dispose() }
}

Write-ValidationResult -Result $validationResult -ExitCode $exitCode
exit $exitCode
