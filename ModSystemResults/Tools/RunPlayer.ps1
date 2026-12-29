param(
    [Parameter(Mandatory=$true)][ValidatePattern('^Player[0-9]{1,2}$')][string]$Build,
    [Parameter(Mandatory=$true)][ValidatePattern('^Player[0-9]{1,2}(Final|Control)?$')][string]$Run
)
$ErrorActionPreference = 'Stop'
$ws = 'C:\Users\cyc07\orca\workspaces\planet miner\planetminer-content-mod'
if ($pwd.Path -cne $ws) { throw 'Wrong workspace' }
$evidence = Join-Path $ws 'ModSystemResults\Evidence'
$control = $Run.EndsWith('Control')
$base = Join-Path $ws 'Library\ModSystemValidation'
$root = Join-Path $base $(if ($control) {'ControlProfile'} else {'PlayerProfile'})
$buildDirectory = Join-Path $ws ('Builds\SessionB26b713c4\' + $Build)
$exe = Join-Path $buildDirectory 'Probe.exe'
$temp = Join-Path $ws ('Library\ModSystemValidation\' + $Run + 'Temp')
$receipt = Join-Path $evidence ($Run + '-Process.json')
$log = Join-Path $temp 'Player.log'

function Assert-OwnedDirectory([string]$Path, [switch]$Tree) {
    if (-not [IO.Path]::GetFullPath($Path).StartsWith($ws + '\')) { throw $Path }
    $node = Get-Item -Force -LiteralPath $Path
    if (-not $node.PSIsContainer) {throw $Path}
    while ($null -ne $node) {
        if ($node.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw $node}
        $node = $node.Parent
    }
    if ($Tree) {
        foreach ($item in Get-ChildItem -Force -LiteralPath $Path) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw $item}
            if ($item.PSIsContainer) {Assert-OwnedDirectory $item.FullName -Tree}
        }
    }
}

Assert-OwnedDirectory $base
Assert-OwnedDirectory $buildDirectory -Tree
Assert-OwnedDirectory $evidence
$source = Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $evidence ($Build + '-Build.json')) | ConvertFrom-Json
$data = Join-Path $buildDirectory 'Probe_Data'
$dll = Join-Path $data 'Managed\Assembly-CSharp.dll'
$id = [IO.File]::ReadAllLines((Join-Path $data 'app.info'), [Text.Encoding]::UTF8)
if ($source.status -cne 'Succeeded' -or $source.errors -ne 0 -or $source.target -cne $exe -or
    $id.Count -ne 2 -or $id[0] -cne 'SessionB26b713c4' -or $id[1] -cne 'ModProbe18e6af97' -or
    -not [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($dll)).Contains('SessionBSceneProbe') -or
    -not (Get-Content -Raw -LiteralPath (Join-Path $data 'RuntimeInitializeOnLoads.json')).Contains('SessionBSceneProbe')) {
    throw 'Unverified build or product identity'
}
$isolation = Join-Path $evidence ($Run + '-Isolation.json')
if ($control) {
    if (Test-Path -LiteralPath $isolation) { throw 'Existing record' }
    if (-not (Test-Path -LiteralPath $root)) { $null = New-Item -ItemType Directory -Path $root }
    Assert-OwnedDirectory $root
    if (@(Get-ChildItem -Force -LiteralPath $root).Count -ne 0) { throw 'Expected empty control profile' }
    $null = New-Item -ItemType Directory -Path (Join-Path $root 'Mods')
    [IO.File]::WriteAllText((Join-Path $root 'scene-probe.run'),'PlanetMiner.SessionB.24681357',[Text.UTF8Encoding]::new($false))
    $record = [ordered]@{root=$root; name=$Run; startFiles=@('Mods','scene-probe.run'); filesChecked=0; emptyMods=$true}
    [IO.File]::WriteAllText($isolation, ($record | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
}
Assert-OwnedDirectory $root -Tree
$copy = Get-Content -Raw -Encoding utf8 -LiteralPath $isolation | ConvertFrom-Json
if ($root -cne $copy.root -or $copy.name -cne $Run -or
    ($control -and @(Get-ChildItem -Force -LiteralPath (Join-Path $root 'Mods')).Count -ne 0) -or
    (-not $control -and (Get-FileHash -LiteralPath (Join-Path $root 'Mods\sounding\manifest.json')).Hash -ne $copy.manifest) -or
    (Get-Content -Raw -LiteralPath (Join-Path $root 'scene-probe.run')) -cne 'PlanetMiner.SessionB.24681357' -or
    @(Get-ChildItem -Force -LiteralPath $root).Count -ne 2 -or
    (Test-Path -LiteralPath $temp) -or (Test-Path -LiteralPath $receipt)) {
    throw 'A fresh isolated run is required'
}
$null = New-Item -ItemType Directory -Path $temp
Assert-OwnedDirectory $temp
$env:TEMP = $temp
$env:TMP = $temp
$env:PLANETMINER_PROFILE_ROOT = $root
$arguments = @('-batchmode', '-screen-width', '1280', '-screen-height', '720',
    '-logFile', ('"' + $log + '"'), '-crash-report-folder', ('"' + $temp + '"'))
$start = [DateTime]::UtcNow.ToString('o')
$p = Start-Process -FilePath $exe -WorkingDirectory $buildDirectory -ArgumentList $arguments -WindowStyle Hidden -PassThru `
    -RedirectStandardOutput (Join-Path $temp 'stdout.log') -RedirectStandardError (Join-Path $temp 'stderr.log')
# Windows PowerShell may lose the exit code if the process handle opens after exit.
# Keep a live handle across WaitForExit without dropping its cached state.
$null = $p.Handle
$exited = $p.WaitForExit(300000)
if ($exited) { $p.WaitForExit() }
$result = [ordered]@{
    run=$Run; build=$Build; startedUtc=$start; endedUtc=[DateTime]::UtcNow.ToString('o')
    path=$exe; sha256=(Get-FileHash -LiteralPath $exe).Hash; assemblySha256=(Get-FileHash -LiteralPath $dll).Hash
    pid=$p.Id; selfExited=$exited; exitCode=if ($exited) {$p.ExitCode} else {$null}
    company=$id[0]; product=$id[1]; profile=$root; log=$log; arguments=$arguments
}
$json = $result | ConvertTo-Json -Depth 4
[IO.File]::WriteAllText($receipt,$json,[Text.UTF8Encoding]::new($false))
$p.Dispose()
$json
if (-not $exited -or $result.exitCode -ne 0) {throw 'Probe did not exit successfully'}
