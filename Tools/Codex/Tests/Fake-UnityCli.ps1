# 실제 Editor에 연결하지 않는 검증 래퍼의 실패 계약 재현용 CLI다.
param([string]$CasePath)
$ErrorActionPreference = 'Stop'
$case = Get-Content -LiteralPath $CasePath -Raw | ConvertFrom-Json
$callArguments = @($args)
$call = $callArguments -join ' '
if ($call -match '^command test run' -and
    ($callArguments -contains '--async_tests' -or $callArguments -notcontains '--async-tests')) {
    Write-Output 'test run requires --async-tests'
    exit 2
}
Add-Content -LiteralPath "$CasePath.calls" -Value ($callArguments | ConvertTo-Json -Compress -AsArray)
$state = if (Test-Path -LiteralPath "$CasePath.state") {
    Get-Content -LiteralPath "$CasePath.state" -Raw | ConvertFrom-Json -AsHashtable
} else { @{compile=$false; tests=$false; polls=0} }
function New-Operation([string]$command, [string]$id) {
    @{id=$id; generation=2; status=@{command=$command; args=@{id=$id}}}
}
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
function Get-CaseNames([string]$filter) {
    if ($case.scenario -eq 'NoTests') { return }
    if (-not $filter) { $filter = 'Related.Tests' }
    "$filter.A"
    if ($case.scenario -eq 'RepeatedCaseName') { "$filter.A" } else { "$filter.B" }
}
if ($case.scenario -eq 'RequestTimeout') { Start-Sleep -Seconds 3 }
if ($callArguments[0] -eq '--version') { '1.0.0-mock'; exit }
if ($callArguments[0] -eq 'status') {
    @{success=$true;data=@{instances=@(@{project=$case.project;state='ready'})};errors=@();warnings=@()} | ConvertTo-Json -Depth 6 -Compress
    exit
}
if ($call -match '^command pipeline list_commands --group-by flat') {
    $names = @('script recompile','script recompile_status','test run','test status','editor status','script eval')
    if ($case.scenario -eq 'MissingCommand') { $names = @($names | Where-Object { $_ -ne 'test run' }) }
    if ($case.scenario -eq 'RawCatalogError') { '{"success":false,"commands":[],"error":"mock catalog failure"}'; exit }
    $catalog = @{commands=@($names | ForEach-Object { @{command=$_} })}
    if ($case.rawPayload) { $catalog | ConvertTo-Json -Depth 6 -Compress; exit }
    @{success=$true;data=$catalog;errors=@();warnings=@()} | ConvertTo-Json -Depth 6 -Compress
    exit
}
if ($call -match '^command editor status') {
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
    if ($case.scenario -eq 'MissingPlayMode') { Reply @{status='ready';compiling=$false};exit }
    Reply @{status= $(if ($case.scenario -eq 'Playing') {'playing'} else {'ready'});playMode= $(if ($case.scenario -eq 'Playing') {'playing'} else {'stopped'});compiling=$false}; exit
}
if ($call -match '^command script recompile_status') {
    if ($case.scenario -eq 'ExistingCompile') { Reply @{status='compiling'};exit }
    if ($case.scenario -eq 'ExistingTrigger') { Reply @{status='triggered';id='existing'};exit }
    if ($case.scenario -eq 'ExistingReload') { Reply @{status='reloading';id='existing'};exit }
    if ($state.compile) {
        $state.polls++
        if ($case.scenario -eq 'OperationCompile') {
            if ($call -notmatch ' --id compile-id( |$)') { throw 'missing compile ID' }
            Reply @{status='completed';id='compile-id';failed=$false;errors=@()};exit
        }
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
if ($call -match '^command script recompile( |$)') {
    $state.compile=$true
    if ($case.scenario -eq 'OperationCompile') {
        Reply @{status='compiling';operation=(New-Operation 'script recompile_status' 'compile-id')};exit
    }
    Reply @{status='queued';operationId='compile-mock'}; exit
}
if ($call -match '^command test status') {
    if ($case.scenario -eq 'ExistingTest') { Reply @{status='running'};exit }
    if (-not $state.tests -and $case.scenario -eq 'PreviousNoTests') {
        Reply @{status='completed';summary=@{total=0;passed=0;failed=0;skipped=0;inconclusive=0};duration=0;results=@()}
        exit 2
    }
    if (-not $state.tests -and $case.scenario -eq 'PreviousTestError') {
        Reply @{status='error';message='mock previous discovery failure'}
        exit 6
    }
    if (-not $state.tests -and $case.scenario -ne 'RejectedReceipt') { Reply @{status='idle'};exit }
    if ($case.scenario -eq 'ExecutionError') {
        Reply @{status='error';message='mock scene setup failed'}
        if ($case.rawPayload) { exit 6 }
        exit
    }
    if ($case.scenario -eq 'ExecutionCancelled') { Reply @{status='cancelled';message='mock execution was cancelled'};exit }
    if ($case.scenario -eq 'MissingSummary') { Reply @{status='completed'};exit }
    $stats=@{total=2;passed=2;failed=0;skipped=0;inconclusive=0}
    $results=@(Get-CaseNames $state.submittedFilter | ForEach-Object { @{FullName=$_;Status='Passed'} })
    switch ($case.scenario) {
        'OtherJobResults' { $results=@(@{FullName='Unrelated.A';Status='Passed'},@{FullName='Unrelated.B';Status='Passed'}) }
        { $_ -in @('SubsetResults','StructuredSubset') } { $stats.total=1;$stats.passed=1;$results=@($results[0]) }
        'DuplicateResults' { $results=@($results[0],$results[0]) }
        'NoTests' { $stats.total=0;$stats.passed=0 }
        'Skipped' { $stats.passed=1;$stats.skipped=1;$results[1].Status='Skipped' }
        'Inconclusive' { $stats.passed=1;$stats.inconclusive=1;$results[1].Status='Inconclusive' }
        'TestFailure' {
            $stats.passed=1;$stats.failed=1
            $results[1].Status='Failed'
            $results[1].Message='expected failure'
            $results[1].StackTrace="one`ntwo`nthree"
        }
    }
    $response=@{status='completed';summary=$stats;duration=0.1;results=$results}
    if ($state.testId) {
        $index=[Array]::IndexOf($callArguments,'--id')
        if ($index -lt 0 -or $callArguments[$index+1] -cne $state.testId) { throw 'wrong test ID' }
        $response.id=$state.testId
        switch ($case.scenario) {
            'OperationReplaced' { Reply @{status='superseded';id=$state.testId};exit }
            'OperationWrongResult' { $response.id='another-run' }
            'OperationMissingResultId' { $response.Remove('id') }
            'OperationSubset' { $response.results=@($results[0]);$stats.total=1;$stats.passed=1 }
        }
    }
    Reply $response
    if ($case.rawPayload -and $stats.total -eq 0) { exit 2 }
    if ($case.rawPayload -and $stats.failed -gt 0) { exit 6 }
    exit
}
if ($call -match '^command test run( |$)') {
    if ($callArguments -notcontains '--detach') { 'missing --detach'; exit 2 }
    if ($case.scenario -eq 'MissingReceipt') { Reply $null; exit }
    $filterIndex=[Array]::IndexOf($callArguments,'--filter')
    $state.submittedFilter=if($filterIndex -ge 0) {$callArguments[$filterIndex+1]} else {''}
    if ($case.scenario -eq 'TestSubmitTimeout') { Start-Sleep -Seconds 3 }
    $state | ConvertTo-Json -Compress | Set-Content -LiteralPath "$CasePath.state"
    @{success=$true;data=@{command='test run';jobId='mock-job';state='queued';detached=$true};errors=@();warnings=@()} | ConvertTo-Json -Compress
    exit
}
if ($call -match '^job status mock-job( |$)') {
    if ($case.scenario -eq 'SlowJob') {
        if (-not $state.jobPolled) {
            $state.jobPolled=$true
            $state | ConvertTo-Json -Compress | Set-Content -LiteralPath "$CasePath.state"
            Start-Sleep -Milliseconds 1200
            @{success=$true;data=@{command='test run';jobId='mock-job';state='running';result=$null};errors=@();warnings=@()} | ConvertTo-Json -Depth 8 -Compress
            exit
        }
        Start-Sleep -Milliseconds 5200
    }
    if ($case.scenario -eq 'JobConnectionError' -and -not $state.jobPolled) {
        $state.jobPolled=$true
        ReplyNestedError 'CONNECTION_RESET' 'mock transient job status failure'
        exit 1
    }
    $filter=$state.submittedFilter
    if($case.scenario -eq 'WrongReceiptFilter') {$filter='Unrelated.Tests'}
    $value=if ($case.scenario -like 'Operation*') {
            $state.testId='test-'+$filter
            $operation=New-Operation 'test status' $state.testId
            switch ($case.scenario) {
                'OperationWrongCommand' { $operation.status.command='script recompile_status' }
                'OperationWrongArgs' { $operation.status.args.id='another-run' }
                'OperationMissingId' { $operation.Remove('id') }
            }
            @{operation=$operation}
        }
        elseif ($case.scenario -eq 'RejectedReceipt') { @{success=$false;result='error';message='request setup failed; old completed status remains'} }
        elseif ($case.scenario -notin @('NullJobResult','OtherJobResults','SubsetResults','DuplicateResults')) { @{success=$true;result='running';Mode='EditMode';FilterApplied=$(if($filter){"testname: $filter"}else{$null});runId='test-mock'} }
    if ($case.scenario -ne 'RejectedReceipt') { $state.tests=$true }
    $state | ConvertTo-Json -Compress | Set-Content -LiteralPath "$CasePath.state"
    @{success=$true;data=@{command='test run';jobId='mock-job';state='completed';result=$value};errors=@();warnings=@()} | ConvertTo-Json -Depth 8 -Compress
    exit
}
if ($call -match '^command script eval( |$)') {
    if ($callArguments -contains '--file') {
        $filters=@($case.parameters.TestFilter | Where-Object { $_ })
        if ($filters.Count -eq 0) { $filters=@('') }
        $names=@(foreach ($f in $filters) { Get-CaseNames $f })
        Reply @{testNames=$names}
        exit
    }
    if ($case.scenario -eq 'RawRefreshError') { Reply @{success=$true;diagnostics=@();error='mock refresh failure'};exit }
    if ($case.scenario -eq 'RawRefreshMissing') { Reply @{success=$true};exit }
    Reply @{refreshed=$true};exit
}
throw "Unexpected mock invocation: $call"
