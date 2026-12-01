# 실제 Editor에 연결하지 않는 검증 래퍼의 실패 계약 재현용 CLI다.
param([string]$CasePath)
$ErrorActionPreference = 'Stop'
$case = Get-Content -LiteralPath $CasePath -Raw | ConvertFrom-Json
$callArguments = @($args)
$call = $callArguments -join ' '
if ($call -match '^command (test run|run_tests)' -and
    ($callArguments -contains '--async_tests' -or $callArguments -notcontains '--async-tests')) {
    Write-Output 'test run requires --async-tests'
    exit 2
}
Add-Content -LiteralPath "$CasePath.calls" -Value ($callArguments | ConvertTo-Json -Compress -AsArray)
$state = if (Test-Path -LiteralPath "$CasePath.state") {
    Get-Content -LiteralPath "$CasePath.state" -Raw | ConvertFrom-Json -AsHashtable
} else { @{compile=$false; tests=$false; polls=0} }
function Reply($value) {
    $state | ConvertTo-Json -Compress | Set-Content -LiteralPath "$CasePath.state"
    if ($case.rawPayload) { $value | ConvertTo-Json -Depth 12 -Compress; return }
    if ($case.scenario -eq 'StringResult' -and $null -ne $value) { $value = $value | ConvertTo-Json -Depth 8 -Compress }
    @{success=$true;data=@{result=$value};errors=@();warnings=@()} | ConvertTo-Json -Depth 12 -Compress
}
function ReplyNestedError($code, $message, [object[]]$prefixErrors = @()) {
    $state | ConvertTo-Json -Compress | Set-Content -LiteralPath "$CasePath.state"
    @{success=$true;data=@{success=$false;errors=@($prefixErrors)+@(@{code=$code;message=$message})};errors=@();warnings=@()} |
        ConvertTo-Json -Depth 6 -Compress
}
if ($case.scenario -eq 'RequestTimeout') { Start-Sleep -Seconds 3 }
if ($callArguments[0] -eq '--version') { '1.0.0-mock'; exit }
if ($callArguments[0] -eq 'status') {
    @{success=$true;data=@{instances=@(@{project=$case.project;state='ready'})};errors=@();warnings=@()} | ConvertTo-Json -Depth 6 -Compress
    exit
}
if ($call -match '--group-by') {
    $names = if ($case.scenario -eq 'LegacyCommands') {
        @('recompile','recompile_status','run_tests','test_status','editor_status','eval')
    } else { @('script recompile','script recompile_status','test run','test status','editor status','script eval') }
    if ($case.scenario -eq 'MissingCommand') { $names = @($names | Where-Object { $_ -ne 'test run' }) }
    if ($case.scenario -eq 'RawCatalogError') { '{"success":false,"commands":[],"error":"mock catalog failure"}'; exit }
    $catalog = @{commands=@($names | ForEach-Object { @{command=$_} })}
    if ($case.rawPayload) { $catalog | ConvertTo-Json -Depth 6 -Compress; exit }
    @{success=$true;data=$catalog;errors=@();warnings=@()} | ConvertTo-Json -Depth 6 -Compress
    exit
}
if ($call -match '^command (editor status|editor_status)') {
    if ($case.scenario -eq 'RawExplicitError') { '{"error":"mock command failure"}'; exit }
    if ($case.scenario -eq 'RawInvalidShape') { '{}'; exit }
    if ($case.scenario -eq 'RawArrayShape') { '[{"status":"ready","playMode":"stopped","compiling":false}]'; exit }
    if ($case.scenario -eq 'RawFailedStatus') { '{"success":false,"status":"ready","playMode":"stopped","compiling":false}'; exit }
    if ($case.scenario -in @('NestedPreflightConnection','NestedPermanentError','LateNestedNetworkError','SplitCodeMessageErrors')) {
        $state.editorReads = [int]$state.editorReads + 1
        if ($case.scenario -eq 'SplitCodeMessageErrors') {
            ReplyNestedError 'INVALID_PARAMETERS' 'Network error: invalid input text' @(@{code='COMMAND_FAILED';message='permanent command failure'})
            exit 0
        }
        if ($case.scenario -eq 'LateNestedNetworkError' -and $state.editorReads -eq 1) {
            $prefix=@(1..3|ForEach-Object {@{code='VALIDATION_ERROR';message="earlier diagnostic $_"}})
            ReplyNestedError 'COMMAND_FAILED' 'Network error: socket hang up' $prefix
            exit 0
        }
        if ($case.scenario -eq 'NestedPermanentError') {
            ReplyNestedError 'INVALID_PARAMETERS' 'nested permanent command error'
            exit 0
        }
        if ($state.editorReads -eq 1) {
            ReplyNestedError 'CONNECTION_RESET' 'nested temporary connection failure'
            exit 0
        }
    }
    if ($case.scenario -eq 'PreflightSocketError') {
        $state.editorReads = [int]$state.editorReads + 1
        if ($state.editorReads -eq 1) {
            $state | ConvertTo-Json -Compress | Set-Content -LiteralPath "$CasePath.state"
            @{success=$false;data=$null;errors=@(@{code='COMMAND_FAILED';message='Network error: socket hang up'});warnings=@()}|ConvertTo-Json -Depth 5 -Compress
            exit 1
        }
    }
    if ($case.scenario -eq 'LegacyPlaying') { Reply @{isPlaying=$true;isCompiling=$false};exit }
    Reply @{status= $(if ($case.scenario -eq 'Playing') {'playing'} else {'ready'});playMode= $(if ($case.scenario -eq 'Playing') {'playing'} else {'stopped'});compiling=$false}; exit
}
if ($call -match '^command (script recompile_status|recompile_status)') {
    if ($case.scenario -eq 'ExistingCompile') { Reply @{status='compiling'};exit }
    if ($state.compile) {
        $state.polls++
        if ($case.scenario -eq 'RawCompileErrors') { Reply @{status='completed';failed=$false;errors=@('mock compiler error')};exit }
        if ($case.scenario -eq 'CompileErrorState') { Reply @{status='failed';message='mock terminal compile failure'};exit }
        if ($case.scenario -eq 'NestedPollError' -and $state.polls -eq 1) {
            ReplyNestedError 'CONNECTION_RESET' 'nested temporary poll failure'
            exit 0
        }
        if ($case.scenario -eq 'PollBudget') { Start-Sleep -Seconds 20 }
        if ($case.scenario -eq 'MissingCompileFlag') { Reply @{status='completed';errors=@()};exit }
        if ($case.scenario -eq 'PermanentPollError') {
            @{success=$false;data=$null;errors=@(@{code='INVALID_PARAMETERS';message='permanent command error'});warnings=@()} | ConvertTo-Json -Depth 5 -Compress
            exit 1
        }
        if ($case.scenario -in @('TransientPollError','SocketPollError') -and $state.polls -eq 1) {
            $state | ConvertTo-Json -Compress | Set-Content -LiteralPath "$CasePath.state"
            $code=if($case.scenario -eq 'SocketPollError') {'COMMAND_FAILED'} else {'CONNECTION_RESET'}
            $message=if($case.scenario -eq 'SocketPollError') {'Network error: socket hang up'} else {'temporary connection failure'}
            @{success=$false;data=$null;errors=@(@{code=$code;message=$message});warnings=@()} | ConvertTo-Json -Depth 5 -Compress
            exit 1
        }
    }
    Reply @{status='completed';failed=($state.compile -and $case.scenario -eq 'CompileFailure');errors=@()}; exit
}
if ($call -match '^command (script recompile|recompile)( |$)') {
    $state.compile=$true
    Reply @{status='queued';operationId='compile-mock'}; exit
}
if ($call -match '^command (test status|test_status)') {
    if ($case.scenario -eq 'ExistingTest') { Reply @{status='running'};exit }
    if (-not $state.tests -and $case.scenario -ne 'RejectedReceipt') { Reply @{status='idle'};exit }
    if ($case.scenario -eq 'ExecutionError') { Reply @{status='error';message='mock scene setup failed'};exit }
    if ($case.scenario -eq 'ExecutionCancelled') { Reply @{status='cancelled';message='mock execution was cancelled'};exit }
    if ($case.scenario -eq 'MissingSummary') { Reply @{status='completed'};exit }
    $stats=@{total=2;passed=2;failed=0;skipped=0;inconclusive=0}
    $results=@()
    switch ($case.scenario) {
        'NoTests' { $stats.total=0;$stats.passed=0 }
        'Skipped' { $stats.passed=1;$stats.skipped=1 }
        'Inconclusive' { $stats.passed=1;$stats.inconclusive=1 }
        'TestFailure' {
            $stats.passed=1;$stats.failed=1
            $results=@(@{Status='Failed';FullName='Regression.Broken';Message='expected failure';StackTrace="one`ntwo`nthree"})
        }
    }
    Reply @{status='completed';summary=$stats;duration=0.1;results=$results}; exit
}
if ($call -match '^command (test run|run_tests)( |$)') {
    if ($case.scenario -eq 'MissingReceipt') { Reply $null;exit }
    if ($case.scenario -eq 'RejectedReceipt') {
        Reply @{success=$false;result='error';message='request setup failed; old completed status remains'};exit
    }
    $state.tests=$true
    if ($case.scenario -eq 'TestSubmitTimeout') {
        $state | ConvertTo-Json -Compress | Set-Content -LiteralPath "$CasePath.state"
        Start-Sleep -Seconds 3
    }
    $filterIndex=[Array]::IndexOf($callArguments,'--filter')
    $filter=if($filterIndex -ge 0) {$callArguments[$filterIndex+1]} else {''}
    if($case.scenario -eq 'WrongReceiptFilter') {$filter='Unrelated.Tests'}
    Reply @{success=$true;result='running';Mode='EditMode';FilterApplied=$(if($filter){"testname: $filter"}else{$null});runId='test-mock'}; exit
}
if ($call -match '^command (script eval|eval)( |$)') {
    if ($case.scenario -eq 'RawRefreshError') { Reply @{success=$true;diagnostics=@();error='mock refresh failure'};exit }
    if ($case.scenario -eq 'RawRefreshMissing') { Reply @{success=$true};exit }
    Reply @{success=$true;diagnostics=@();result=$null};exit
}
throw "Unexpected mock invocation: $call"
