#requires -Version 7.0
param([string]$OutputDirectory = (Join-Path $PSScriptRoot '../../../Logs/Codex/VerificationMaintenance/WrapperTests'), [string[]]$CaseName = @())
$ErrorActionPreference = 'Stop'
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
$null = [System.IO.Directory]::CreateDirectory($OutputDirectory)
$wrapper = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../Verify-Unity.ps1'))
$fake = Join-Path $PSScriptRoot 'Fake-UnityCli.ps1'
$hostExe = (Get-Process -Id $PID).Path
$caseHost = Join-Path $OutputDirectory 'Invoke-Case.ps1'
@'
param([string]$CasePath,[string]$Wrapper)
$case=Get-Content -LiteralPath $CasePath -Raw | ConvertFrom-Json -AsHashtable
$caseParameters=$case.parameters
& $Wrapper @caseParameters
exit $LASTEXITCODE
'@ | Set-Content -LiteralPath $caseHost -Encoding utf8
$cases = @(
    @{name='operation-compile';scenario='OperationCompile';rawPayload=$true;mode=@{CompileOnly=$true};pass=$true;testSubmissions=0},
    @{name='operation-per-filter';scenario='OperationFilters';rawPayload=$true;mode=@{TestFilter=@('A.Tests','B.Tests')};pass=$true;testSubmissions=2},
    @{name='operation-wrong-command';scenario='OperationWrongCommand';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='MismatchedReceipt';testSubmissions=1},
    @{name='operation-wrong-args';scenario='OperationWrongArgs';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='MismatchedReceipt';testSubmissions=1},
    @{name='operation-missing-id';scenario='OperationMissingId';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='SchemaError';testSubmissions=1},
    @{name='operation-wrong-result';scenario='OperationWrongResult';rawPayload=$true;mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='MismatchedReceipt';testSubmissions=1},
    @{name='operation-missing-result-id';scenario='OperationMissingResultId';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='MismatchedReceipt';testSubmissions=1},
    @{name='operation-superseded';scenario='OperationReplaced';rawPayload=$true;mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='MismatchedReceipt';testSubmissions=1},
    @{name='operation-subset';scenario='OperationSubset';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='MismatchedReceipt';testSubmissions=1},
    @{name='compile-only';scenario='Normal';mode=@{CompileOnly=$true};pass=$true;testSubmissions=0},
    @{name='explicit-all-runs-once';scenario='Normal';mode=@{AllEditModeTests=$true};pass=$true;testSubmissions=1},
    @{name='named-filter';scenario='Normal';mode=@{TestFilter=@('Related.Tests')};pass=$true;testSubmissions=1},
    @{name='detached-null-result';scenario='NullJobResult';mode=@{TestFilter=@('Related.Tests')};pass=$true;testSubmissions=1},
    @{name='other-test-results-rejected';scenario='OtherJobResults';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='MismatchedReceipt';testSubmissions=1},
    @{name='filtered-subset-rejected';scenario='SubsetResults';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='MismatchedReceipt';testSubmissions=1},
    @{name='structured-receipt-subset-rejected';scenario='StructuredSubset';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='MismatchedReceipt';testSubmissions=1},
    @{name='all-tests-subset-rejected';scenario='SubsetResults';mode=@{AllEditModeTests=$true};pass=$false;kind='MismatchedReceipt';testSubmissions=1},
    @{name='duplicate-cannot-replace-missing-case';scenario='DuplicateResults';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='MismatchedReceipt';testSubmissions=1},
    @{name='matching-test-name-multiplicity';scenario='RepeatedCaseName';mode=@{TestFilter=@('Related.Tests')};pass=$true;testSubmissions=1},
    @{name='check-does-not-submit';scenario='Normal';mode=@{CheckOnly=$true};pass=$true;testSubmissions=0},
    @{name='multiple-filters';scenario='Normal';mode=@{TestFilter=@('A.Tests','B.Tests')};pass=$true;testSubmissions=2},
    @{name='nested-string-result';scenario='StringResult';mode=@{TestFilter=@('Related.Tests')};pass=$true;testSubmissions=1},
    @{name='empty-filter';scenario='Normal';mode=@{TestFilter=@(' ')};pass=$false;kind='InvalidArguments';testSubmissions=0},
    @{name='no-mode';scenario='Normal';mode=@{};pass=$false;kind='InvalidArguments';testSubmissions=0},
    @{name='conflicting-modes';scenario='Normal';mode=@{CompileOnly=$true;AllEditModeTests=$true};pass=$false;kind='InvalidArguments';testSubmissions=0},
    @{name='zero-tests';scenario='NoTests';mode=@{TestFilter=@('Missing')};pass=$false;kind='NoTests';testSubmissions=1},
    @{name='zero-tests-exit-2';scenario='NoTests';rawPayload=$true;mode=@{TestFilter=@('Missing')};pass=$false;kind='NoTests';testSubmissions=1},
    @{name='check-after-no-tests';scenario='PreviousNoTests';rawPayload=$true;mode=@{CheckOnly=$true};pass=$true;testSubmissions=0},
    @{name='new-run-after-no-tests';scenario='PreviousNoTests';rawPayload=$true;mode=@{TestFilter=@('Related.Tests')};pass=$true;testSubmissions=1},
    @{name='new-run-after-discovery-error';scenario='PreviousTestError';rawPayload=$true;mode=@{TestFilter=@('Related.Tests')};pass=$true;testSubmissions=1},
    @{name='active-discovery-error-exit-6';scenario='ExecutionError';rawPayload=$true;mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='TestExecutionError';testSubmissions=1},
    @{name='detached-receipt-shares-time-budget';scenario='SlowJob';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='TimedOut';testSubmissions=1},
    @{name='detached-poll-recovers-without-resubmission';scenario='JobConnectionError';mode=@{TestFilter=@('Related.Tests')};pass=$true;testSubmissions=1},
    @{name='missing-summary';scenario='MissingSummary';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='SchemaError';testSubmissions=1},
    @{name='failed-test';scenario='TestFailure';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='TestFailure';testSubmissions=1},
    @{name='failed-test-exit-6';rawPayload=$true;scenario='TestFailure';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='TestFailure';testSubmissions=1},
    @{name='skipped-is-incomplete';scenario='Skipped';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='IncompleteTests';testSubmissions=1},
    @{name='inconclusive-is-incomplete';scenario='Inconclusive';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='IncompleteTests';testSubmissions=1},
    @{name='compile-failure-stops-tests';scenario='CompileFailure';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='CompileFailure';testSubmissions=0;compileStatus='completed'},
    @{name='existing-test-not-resubmitted';scenario='ExistingTest';mode=@{CompileOnly=$true};pass=$false;kind='EditorBusy';testSubmissions=0},
    @{name='existing-compile-not-resubmitted';scenario='ExistingCompile';mode=@{CompileOnly=$true};pass=$false;kind='EditorBusy';testSubmissions=0},
    @{name='existing-trigger-not-resubmitted';scenario='ExistingTrigger';rawPayload=$true;mode=@{CompileOnly=$true};pass=$false;kind='EditorBusy';compileSubmissions=0;testSubmissions=0},
    @{name='existing-reload-not-resubmitted';scenario='ExistingReload';rawPayload=$true;mode=@{CompileOnly=$true};pass=$false;kind='EditorBusy';compileSubmissions=0;testSubmissions=0},
    @{name='play-state-preserved';scenario='Playing';mode=@{CompileOnly=$true};pass=$false;kind='EditorBusy';testSubmissions=0},
    @{name='missing-play-mode';scenario='MissingPlayMode';mode=@{CompileOnly=$true};pass=$false;kind='SchemaError';testSubmissions=0},
    @{name='missing-command-fails-before-submit';scenario='MissingCommand';mode=@{CompileOnly=$true};pass=$false;kind='SchemaError';testSubmissions=0},
    @{name='transient-poll-does-not-resubmit';scenario='TransientPollError';mode=@{CompileOnly=$true};pass=$true;testSubmissions=0},
    @{name='cli-response-bounded';scenario='RequestTimeout';mode=@{CompileOnly=$true};pass=$false;kind='ConnectionError';testSubmissions=0},
    @{name='submitted-timeout-remains-unconfirmed';scenario='TestSubmitTimeout';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='ConnectionError';testSubmissions=1},
    @{name='rejected-inner-receipt-cannot-use-old-success';scenario='RejectedReceipt';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='CommandRejected';testSubmissions=1},
    @{name='wrong-receipt-filter-is-unconfirmed';scenario='WrongReceiptFilter';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='MismatchedReceipt';testSubmissions=1},
    @{name='permanent-poll-error-not-retried';scenario='PermanentPollError';mode=@{CompileOnly=$true};pass=$false;kind='CommandError';testSubmissions=0},
    @{name='poll-request-respects-overall-budget';scenario='PollBudget';mode=@{CompileOnly=$true};pass=$false;kind='TimedOut';testSubmissions=0},
    @{name='missing-compile-flag-not-success';scenario='MissingCompileFlag';mode=@{CompileOnly=$true};pass=$false;kind='SchemaError';testSubmissions=0;compileStatus='completed'},
    @{name='stale-editor-assembly-not-success';scenario='StaleEditor';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='ValidationError';testSubmissions=0},
    @{name='missing-receipt-is-unconfirmed';scenario='MissingReceipt';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='SchemaError';testSubmissions=1},
    @{name='execution-error-is-not-timeout';scenario='ExecutionError';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='TestExecutionError';testSubmissions=1;compileStatus='completed'},
    @{name='execution-cancellation-is-not-timeout';scenario='ExecutionCancelled';mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='TestExecutionError';testSubmissions=1;compileStatus='completed'},
    @{name='socket-error-restores-read-only-poll';scenario='SocketPollError';mode=@{CompileOnly=$true};pass=$true;testSubmissions=0},
    @{name='preflight-socket-read-is-recovered';scenario='PreflightSocketError';mode=@{CompileOnly=$true};pass=$true;testSubmissions=0},
    @{name='nested-preflight-connection-read-recovers';scenario='NestedPreflightConnection';mode=@{CompileOnly=$true};pass=$true;testSubmissions=0},
    @{name='nested-connection-poll-recovers';scenario='NestedPollError';mode=@{CompileOnly=$true};pass=$true;testSubmissions=0},
    @{name='nested-permanent-error-not-retried';scenario='NestedPermanentError';mode=@{CompileOnly=$true};pass=$false;kind='CommandError';testSubmissions=0},
    @{name='terminal-compile-failure-keeps-status';scenario='CompileErrorState';mode=@{CompileOnly=$true};pass=$false;kind='CompileFailure';testSubmissions=0;compileStatus='failed'},
    @{name='fourth-network-error-still-recovers';scenario='LateNestedNetworkError';mode=@{CompileOnly=$true};pass=$true;testSubmissions=0},
    @{name='codes-and-messages-are-not-cross-paired';scenario='SplitCodeMessageErrors';mode=@{CompileOnly=$true};pass=$false;kind='CommandError';testSubmissions=0},
    @{name='raw-command-results';scenario='Normal';rawPayload=$true;mode=@{TestFilter=@('Related.Tests')};pass=$true;testSubmissions=1},
    @{name='raw-catalog-error';scenario='RawCatalogError';rawPayload=$true;mode=@{CheckOnly=$true};pass=$false;kind='CommandError';testSubmissions=0},
    @{name='raw-explicit-error';scenario='RawExplicitError';rawPayload=$true;mode=@{CheckOnly=$true};pass=$false;kind='CommandError';testSubmissions=0},
    @{name='raw-invalid-shape';scenario='RawInvalidShape';rawPayload=$true;mode=@{CheckOnly=$true};pass=$false;kind='CommandError';testSubmissions=0},
    @{name='raw-failed-status';scenario='RawFailedStatus';rawPayload=$true;mode=@{CheckOnly=$true};pass=$false;kind='CommandError';testSubmissions=0},
    @{name='raw-rejected-receipt';scenario='RejectedReceipt';rawPayload=$true;mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='CommandRejected';testSubmissions=1},
    @{name='raw-wrong-filter';scenario='WrongReceiptFilter';rawPayload=$true;mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='MismatchedReceipt';testSubmissions=1},
    @{name='raw-missing-receipt';scenario='MissingReceipt';rawPayload=$true;mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='SchemaError';testSubmissions=1},
    @{name='raw-missing-compile-flag';scenario='MissingCompileFlag';rawPayload=$true;mode=@{CompileOnly=$true};pass=$false;kind='SchemaError';testSubmissions=0;compileStatus='completed'},
    @{name='raw-poll-recovery-no-resubmit';scenario='TransientPollError';rawPayload=$true;mode=@{CompileOnly=$true};pass=$true;testSubmissions=0},
    @{name='raw-root-array-rejected';scenario='RawArrayShape';rawPayload=$true;mode=@{CheckOnly=$true};pass=$false;kind='SchemaError';testSubmissions=0},
    @{name='raw-refresh-error-stops-submission';scenario='RawRefreshError';rawPayload=$true;mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='CommandError';testSubmissions=0;compileSubmissions=0},
    @{name='raw-refresh-missing-shape-stops-submission';scenario='RawRefreshMissing';rawPayload=$true;mode=@{TestFilter=@('Related.Tests')};pass=$false;kind='CommandError';testSubmissions=0;compileSubmissions=0},
    @{name='raw-compiler-errors-not-success';scenario='RawCompileErrors';rawPayload=$true;mode=@{CompileOnly=$true};pass=$false;kind='CompileFailure';testSubmissions=0;compileStatus='completed'}
)
if ($CaseName.Count -gt 0) {
    $cases = @($cases | Where-Object { $CaseName -contains $_.name })
    if ($cases.Count -eq 0) { throw '선택한 모의 CLI 사례가 없습니다.' }
}
$report = foreach ($case in $cases) {
    $caseRoot=Join-Path $OutputDirectory ($case.name+'-'+[Guid]::NewGuid().ToString('N'))
    $null=[System.IO.Directory]::CreateDirectory((Join-Path $caseRoot 'Assets/Editor'))
    $null=[System.IO.Directory]::CreateDirectory((Join-Path $caseRoot 'Library/ScriptAssemblies'))
    foreach($source in @('Assets/Fixture.cs','Assets/Editor/FixtureTests.cs')) { Set-Content -LiteralPath (Join-Path $caseRoot $source) -Value '// mock source' }
    foreach($assembly in @('Assembly-CSharp.dll','Assembly-CSharp-Editor.dll')) {
        $assemblyPath=Join-Path $caseRoot "Library/ScriptAssemblies/$assembly"
        Set-Content -LiteralPath $assemblyPath -Value 'mock assembly'
        (Get-Item -LiteralPath $assemblyPath).LastWriteTimeUtc=[DateTime]::UtcNow.AddSeconds(1)
    }
    if ($case.scenario -in @('StaleEditor','RawRefreshError','RawRefreshMissing')) {
        (Get-Item -LiteralPath (Join-Path $caseRoot 'Library/ScriptAssemblies/Assembly-CSharp-Editor.dll')).LastWriteTimeUtc=[DateTime]::UtcNow.AddMinutes(-1)
    }
    $planPath=Join-Path $caseRoot 'case.json'
    $parameters=@{
        ProjectPath=$caseRoot;UnityCliPath=$hostExe;UnityCliPrefixArguments=@('-NoProfile','-File',$fake,'-CasePath',$planPath)
        ResultPath=(Join-Path $caseRoot 'result.json');OutputFormat='Json';InitialPollSeconds=1;MaximumPollSeconds=1
        CommandTimeoutSeconds=5;MaximumFailureStackLines=2
    }
    if($case.scenario -eq 'RequestTimeout') { $parameters.CommandTimeoutSeconds=1 }
    if($case.scenario -eq 'TestSubmitTimeout') { $parameters.CommandTimeoutSeconds=2 }
    if($case.scenario -eq 'SlowJob') { $parameters.CommandTimeoutSeconds=6 }
    if($case.scenario -eq 'PollBudget') { $parameters.CommandTimeoutSeconds=30;$parameters.TimeoutSeconds=10 }
    if($case.scenario -in @('ExecutionError','ExecutionCancelled')) { $parameters.TestWaitSeconds=10 }
    foreach($key in $case.mode.Keys) { $parameters[$key]=$case.mode[$key] }
    @{scenario=$case.scenario;rawPayload=[bool]$case.rawPayload;project=$caseRoot;parameters=$parameters}|ConvertTo-Json -Depth 8|Set-Content -LiteralPath $planPath -Encoding utf8
    $raw=& $hostExe -NoProfile -File $caseHost -CasePath $planPath -Wrapper $wrapper
    $caseExit=$LASTEXITCODE
    try {
        $result=($raw -join "`n")|ConvertFrom-Json -Depth 15
        if([bool]$result.success -ne [bool]$case.pass) { throw "success=$($result.success), expected=$($case.pass); $($result.error)" }
        if($case.ContainsKey('kind') -and $result.errorKind -ne $case.kind) { throw "kind=$($result.errorKind), expected=$($case.kind); $($result.error)" }
        if($case.ContainsKey('compileStatus') -and $result.compile.status -ne $case.compileStatus) { throw "compile status=$($result.compile.status), expected=$($case.compileStatus)" }
        if(($caseExit -eq 0) -ne [bool]$case.pass) { throw "unexpected exit code $caseExit" }
        $calls=if(Test-Path -LiteralPath "$planPath.calls") { @(Get-Content -LiteralPath "$planPath.calls" | ForEach-Object { ($_|ConvertFrom-Json) -join ' ' }) } else { @() }
        $testRuns=@($calls | Where-Object { $_ -match '^command test run( |$)' })
        $compiles=@($calls | Where-Object { $_ -match '^command script recompile( |$)' })
        if($testRuns.Count -ne $case.testSubmissions) { throw "test submissions=$($testRuns.Count), expected=$($case.testSubmissions)" }
        if($case.scenario -eq 'OperationCompile' -and $result.compile.operationId -ne 'compile-id') { throw 'compile ID not saved' }
        if($case.scenario -eq 'OperationFilters' -and
            (($result.tests.operationId -join ',') -ne 'test-A.Tests,test-B.Tests' -or
             $result.operation.jobId -ne 'mock-job' -or $result.operation.operationId -ne 'test-B.Tests')) { throw 'wrong operation evidence' }
        if($case.scenario -in @('OperationWrongCommand','OperationWrongArgs','OperationMissingId') -and
            @($calls | Where-Object { $_ -match '^command test status' }).Count -ne 1) { throw 'expected only the preflight status read' }
        if($case.ContainsKey('compileSubmissions') -and $compiles.Count -ne $case.compileSubmissions) { throw "compile submissions=$($compiles.Count), expected=$($case.compileSubmissions)" }
        if($case.mode.ContainsKey('CheckOnly') -and $compiles.Count -ne 0) { throw 'check-only submitted a compile' }
        if($case.scenario -in @('TransientPollError','SocketPollError','PreflightSocketError','NestedPreflightConnection','NestedPollError','LateNestedNetworkError') -and $compiles.Count -ne 1) { throw 'compile was resubmitted after a read error' }
        if($case.scenario -in @('NestedPermanentError','SplitCodeMessageErrors') -and @($calls|Where-Object { $_ -match '^command editor status' }).Count -ne 1) { throw 'permanent nested error was retried' }
        if($case.scenario -eq 'PermanentPollError' -and @($calls|Where-Object { $_ -match '^command script recompile_status' }).Count -ne 2) { throw 'permanent state-read error was retried' }
        if($case.scenario -eq 'TestFailure' -and $result.tests[0].failures[0].stack.Count -ne 2) { throw 'failure stack was not bounded' }
        if($case.scenario -eq 'TestSubmitTimeout' -and $result.operation.status -ne 'unconfirmed') { throw 'a timed-out submission was treated as confirmed' }
        if($case.scenario -eq 'SlowJob' -and $result.operation.status -ne 'unconfirmed') { throw 'late detached completion was accepted' }
        if($case.scenario -eq 'SlowJob' -and @($calls|Where-Object { $_ -match '^job status mock-job' }).Count -ne 2) { throw 'the timeout did not exercise the final status query' }
        if($case.scenario -eq 'JobConnectionError' -and @($calls|Where-Object { $_ -match '^job status mock-job' }).Count -ne 2) { throw 'the original job was not polled again' }
        if($case.scenario -eq 'MissingReceipt' -and $result.operation.status -ne 'unconfirmed') { throw 'a missing submission result was treated as confirmed' }
        if($case.scenario -in @('ExecutionError','ExecutionCancelled') -and $result.error -notmatch 'mock') { throw 'original execution error was discarded' }
        [pscustomobject]@{name=$case.name;passed=$true;message=''}
    }
    catch { [pscustomobject]@{name=$case.name;passed=$false;message=$_.Exception.Message} }
}
$report|ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $OutputDirectory 'results.json') -Encoding utf8
$failed=@($report|Where-Object {-not $_.passed})
[pscustomobject]@{Total=@($report).Count;Passed=@($report|Where-Object {$_.passed}).Count;Failed=$failed.Count;Failures=$failed}|ConvertTo-Json -Depth 5
if($failed.Count -gt 0) { exit 1 }
