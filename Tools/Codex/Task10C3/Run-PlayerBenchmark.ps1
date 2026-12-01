param(
    [Parameter(Mandatory)] [string] $EvidencePath,
    [ValidateSet('on', 'off', 'default')] [string[]] $Mode = @('on', 'off', 'default'),
    [ValidateSet(100, 250, 500)] [int[]] $Drones = @(100, 250, 500),
    [ValidateRange(1, 20)] [int] $Repetitions = 3,
    [ValidateRange(1, 5000)] [int] $Frames = 240,
    [ValidateRange(10, 3600)] [int] $SetupSeconds = 360,
    [switch] $Trace,
    [string] $RunPrefix = 'baseline'
)

$ErrorActionPreference = 'Stop'
$evidence = (Resolve-Path -LiteralPath $EvidencePath).Path
$treatments = @{ 100 = 3000; 250 = 7000; 500 = 10000 }
$destination = Join-Path $evidence 'Runs'
New-Item -ItemType Directory -Path $destination -Force | Out-Null

foreach ($tier in $Drones) {
    for ($repeat = 1; $repeat -le $Repetitions; $repeat++) {
        # Swap the ON/OFF order every other repetition to reduce order bias.
        $order = if ($repeat % 2 -eq 0) { @('off', 'on', 'default') } else { @('on', 'off', 'default') }
        foreach ($validation in $order) {
            if ($validation -notin $Mode) { continue }
            $build = if ($validation -eq 'default') { 'Release' } else { 'Development' }
            $name = "$RunPrefix-$tier-$validation-$repeat"
            $player = Join-Path $evidence "$build/PlanetMiner.exe"
            $resultPath = Join-Path $destination "$name.json"
            $logPath = Join-Path $destination "$name.log"
            if (Test-Path -LiteralPath $resultPath) {
                $prior = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
                if ($prior.status -eq 'completed') {
                    Write-Output "Already measured $name"
                    continue
                }
                throw "Failed evidence exists for $name. Set a new run prefix to preserve it."
            }
            $launchArguments = @(
                '-force-d3d11', '-screen-fullscreen', '0', '-screen-width', '1920', '-screen-height', '1080',
                '-logFile', $logPath, '-pm-benchmark-result', $resultPath,
                '-pm-benchmark-validation', $validation, '-pm-benchmark-drones', $tier,
                '-pm-benchmark-items', $treatments[$tier], '-pm-benchmark-frames', $Frames,
                '-pm-benchmark-setup-seconds', $SetupSeconds
            )
            if ($Trace -and $validation -ne 'default') {
                $launchArguments += @('-pm-benchmark-profile', (Join-Path $destination "$name.raw"))
            }
            Write-Output "Running $name"
            & $player @launchArguments | Out-Null
            if (!(Test-Path -LiteralPath $resultPath)) {
                throw "Player exited with $LASTEXITCODE without a result. Check $logPath."
            }
            $result = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
            if ($LASTEXITCODE -ne 0 -or $result.status -ne 'completed') {
                throw "$name failed in $($result.phase). $($result.error)"
            }
            Write-Output "$name completed, $($result.start.activeDrones)/$($result.end.activeDrones) active, $($result.elapsedSeconds)s."
        }
    }
}
