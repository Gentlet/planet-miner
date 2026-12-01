param(
    [Parameter(Mandatory)] [string] $ProjectPath,
    [Parameter(Mandatory)] [string] $EvidencePath,
    [Parameter(Mandatory)] [string] $EditorPath,
    [ValidateSet('Development', 'Release')] [string[]] $Build = @('Development', 'Release')
)

$ErrorActionPreference = 'Stop'
$original = (Resolve-Path -LiteralPath $ProjectPath).Path
$editor = (Resolve-Path -LiteralPath $EditorPath).Path
$evidence = [IO.Path]::GetFullPath($EvidencePath)
$isolated = Join-Path $evidence 'Project'
if ($isolated -eq $original) { throw 'The benchmark project must be isolated from the product project.' }
if (!(Test-Path -LiteralPath "$isolated/ProjectSettings/ProjectVersion.txt")) {
    New-Item -ItemType Directory -Path $isolated -Force | Out-Null
    foreach ($folder in @('Assets', 'Packages', 'ProjectSettings')) {
        & robocopy (Join-Path $original $folder) (Join-Path $isolated $folder) /E /MT:12 /R:1 /W:1 /XD Logs SceneDependencyCache /NFL /NDL /NJH /NJS | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Copy failed for $folder." }
    }
}

$scriptDirectory = Join-Path $isolated 'Assets/Benchmark'
$editorDirectory = Join-Path $scriptDirectory 'Editor'
New-Item -ItemType Directory -Path $editorDirectory -Force | Out-Null
Copy-Item -LiteralPath "$PSScriptRoot/PlayerBenchmark.cs" -Destination $scriptDirectory
Copy-Item -LiteralPath "$PSScriptRoot/BuildPlayerBenchmark.cs" -Destination $editorDirectory
Copy-Item -LiteralPath "$PSScriptRoot/ExportProfilerTimeline.cs" -Destination $editorDirectory
$env:UNITY_PIPELINE_PORT = '0'

foreach ($configuration in $Build) {
    $output = Join-Path $evidence "$configuration/PlanetMiner.exe"
    $runTag = Get-Date -Format 'yyyyMMdd-HHmmss'
    $log = Join-Path $evidence "$runTag-$configuration-build.log"
    $json = Join-Path $evidence "$runTag-$configuration-build.json"
    $buildArguments = @('build', $isolated, '--editor-path', $editor, '--target', 'StandaloneWindows64',
        '--execute-method', "BuildPlayerBenchmark.$configuration", '--output', $output,
        '--log-file', $log, '--no-tail', '--timeout', '1800', '--format', 'json')
    & unity @buildArguments *> $json
    if ($LASTEXITCODE -ne 0) { throw "Build failed. See $log and $json." }
    Write-Output "$configuration build succeeded. See $log."
}
