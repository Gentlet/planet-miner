#requires -Version 7.0

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$toolRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $toolRoot 'TableBuilder.csproj'
dotnet build $project --nologo --verbosity quiet
if ($LASTEXITCODE -ne 0) {
    throw 'TableBuilder compilation failed.'
}

$tool = Join-Path $toolRoot 'bin/Debug/net8.0/TableBuilder.dll'
$buildingSource = [IO.File]::ReadAllText((Join-Path $toolRoot 'Tables/BuildingDefinitions.xml'))
$materialSource = [IO.File]::ReadAllText((Join-Path $toolRoot 'Tables/BuildingConstructionMaterials.xml'))
$researchSource = [IO.File]::ReadAllText((Join-Path $toolRoot 'Tables/ResearchConfig.xml'))
$caseDirectory = Join-Path ([IO.Path]::GetTempPath()) ("planetminer-table-" + [guid]::NewGuid().ToString('N'))
$buildingPath = Join-Path $caseDirectory 'BuildingDefinitions.xml'
$materialPath = Join-Path $caseDirectory 'BuildingConstructionMaterials.xml'
$itemPath = Join-Path $caseDirectory 'ItemConfig.xml'
$researchPath = Join-Path $caseDirectory 'ResearchConfig.xml'
$fluidPath = Join-Path $caseDirectory 'FluidConfig.xml'
$generatedFluidPath = Join-Path $caseDirectory 'FluidConfig.json'
$otherRuntimeJson = @('ContentCatalog', 'ItemConfig', 'StartingItemConfig', 'CrafterRecipeConfig', 'ResearchConfig', 'DroneConfig', 'WorldGenerationConfig') |
    ForEach-Object { Join-Path $caseDirectory "$_.json" }
$outputPath = Join-Path $caseDirectory 'BuildingDefinitions.json'
$materialOutputPath = Join-Path $caseDirectory 'BuildingConstructionMaterials.json'
$previewPath = Join-Path $caseDirectory 'PreviewBuildings.json'
$previewMaterialPath = Join-Path $caseDirectory 'PreviewBuildings.BuildingConstructionMaterials.json'

$cases = [ordered]@{
    'duplicate building ID' = { $miner.SetAttribute('buildingId', $belt.GetAttribute('buildingId')) }
    'BeltRouting splitter with storage' = { [void]$splitter.Features.AppendChild($storage.Features.ItemStorage.CloneNode($true)) }
    'BeltRouting merger with storage' = { [void]$merger.Features.AppendChild($storage.Features.ItemStorage.CloneNode($true)) }
    'BeltRouting wide splitter' = { $splitter.SetAttribute('width', '2') }
    'BeltRouting tall merger' = { $merger.SetAttribute('height', '2') }
    'duplicate feature' = { [void]$belt.Features.AppendChild($belt.Features.BeltTransport.CloneNode($true)) }
    'undeclared feature' = { [void]$belt.Features.AppendChild($buildings.CreateElement('Unknown')) }
    'missing bootstrap facility' = { [void]$main.Features.RemoveChild($main.Features.Placement) }
    'missing display name' = { $belt.RemoveAttribute('displayName') }
    'blank display name' = { $belt.SetAttribute('displayName', '   ') }
    'missing footprint width' = { $belt.RemoveAttribute('width') }
    'zero footprint width' = { $belt.SetAttribute('width', '0') }
    'negative footprint width' = { $belt.SetAttribute('width', '-1') }
    'standalone export cannot rebind a building key' = { $belt.SetAttribute('key', 'base:building/other_belt') }
    'fractional footprint width' = { $belt.SetAttribute('width', '1.5') }
    'footprint overflow' = { $belt.SetAttribute('width', '2147483648') }
    'wrong building ID category' = { $belt.SetAttribute('buildingId', '12000001') }
    'zero building sequence' = { $belt.SetAttribute('buildingId', '11000000') }
    'unknown required research ID' = { $belt.SetAttribute('requiredResearchId', '14099999') }
    'wrong required research category' = { $belt.SetAttribute('requiredResearchId', '11000001') }
    'building requires a different existing research' = {
        $buildings.SelectSingleNode('//Building[@buildingId="11000006"]').SetAttribute('requiredResearchId', '14000002')
    }
    'research reward for a required building is missing' = {
        $reward = $research.SelectSingleNode('//BuildingUnlock[@buildingId="base:building/splitter"]')
        [void]$reward.ParentNode.RemoveChild($reward)
    }
    'duplicate building unlock reward' = {
        $reward = $research.SelectSingleNode('//BuildingUnlock[@buildingId="base:building/splitter"]')
        [void]$reward.ParentNode.AppendChild($reward.CloneNode($true))
    }
    'belt speed overflow' = { $belt.Features.BeltTransport.SetAttribute('speed', '7.51') }
    'legacy speed' = { $coal.SetAttribute('speed', '-1') }
    'combination: two workers' = { [void]$miner.Features.AppendChild($crafter.Features.Crafting.CloneNode($true)) }
    'BeltRouting with belt transport' = { [void]$belt.Features.AppendChild($buildings.SelectSingleNode('//BeltRouting').CloneNode($true)) }
    'mineral check needs world generation table' = { $miner.Features.Mining.InnerXml = '<Targets><Target itemId="12000001"/></Targets>' }
    'empty mining target set' = { $miner.Features.Mining.InnerXml = '<Targets/>' }
    'combination: belt and mining' = { [void]$miner.Features.AppendChild($belt.Features.BeltTransport.CloneNode($true)) }
    'combination: crafting and storage' = { [void]$crafter.Features.AppendChild($storage.Features.ItemStorage.CloneNode($true)) }
    'combination: crafting and station' = { [void]$crafter.Features.AppendChild($stationSettings.CloneNode($true)) }
    'combination: crafting and fuel' = { [void]$crafter.Features.AppendChild($coalPower.CloneNode($true)) }
    'combination: charging worker' = {
        [void]$miner.Features.AppendChild($stationSettings.CloneNode($true))
        [void]$miner.Features.AppendChild($buildings.CreateElement('DroneCharging'))
    }
    'combination: no features' = { $miner.Features.RemoveAll() }
    'missing power object' = { [void]$miner.Features.RemoveChild($minerPower) }
    'missing consumption' = { $minerPower.RemoveAttribute('maximumConsumption') }
    'zero consumption' = { $minerPower.SetAttribute('maximumConsumption', '0') }
    'nonfinite consumption' = { $minerPower.SetAttribute('maximumConsumption', 'INF') }
    'zero generation' = { $coalPower.SetAttribute('maximumGeneration', '0') }
    'negative fuel energy' = { $fuelStorage.Fuel.SetAttribute('energyPerItem', '-1') }
    'duplicate fuel item' = { [void]$fuelStorage.AppendChild($fuelStorage.Fuel.CloneNode($true)) }
    'unknown fuel item' = { $fuelStorage.Fuel.SetAttribute('itemId', '12099999') }
    'extra power field' = { $coalPower.SetAttribute('fuelStorageCapacity', '10') }
    'destructible bootstrap facility' = { $main.Features.Placement.SetAttribute('indestructible', 'false') }
    'negative pole range' = { $pole.Features.PowerGrid.SetAttribute('supplyRange', '-1') }
    'fractional pole range' = { $pole.Features.PowerGrid.SetAttribute('connectionRange', '1.5') }
    'pole range overflow' = { $pole.Features.PowerGrid.SetAttribute('connectionRange', '2147483648') }
    'unexpected power role' = { [void]$storage.Features.AppendChild($minerPower.CloneNode($true)) }
    'missing drone direction' = { $storage.Features.InnerXml += '<ItemIO><Input belt="true"/><Output belt="false" drone="true"/></ItemIO>' }
    'invalid belt switch' = { $storage.Features.InnerXml += '<ItemIO><Input belt="yes" drone="false"/><Output belt="false" drone="true"/></ItemIO>' }
    'duplicate transport policy' = { $storage.Features.InnerXml += ('<ItemIO><Input belt="true" drone="false"/><Output belt="false" drone="true"/></ItemIO>' * 2) }
    'miner without incoming slots' = { $miner.Features.InnerXml += '<ItemIO><Input belt="true" drone="false"/><Output belt="false" drone="true"/></ItemIO>' }
    'belt with inventory policy' = { $belt.Features.InnerXml += '<ItemIO><Input belt="false" drone="false"/><Output belt="false" drone="false"/></ItemIO>' }
    'zero storage capacity' = { $storage.Features.ItemStorage.SetAttribute('slots', '0') }
    'zero generator fuel slots' = { $fuelStorage.SetAttribute('slots', '0') }
    'fractional storage capacity' = { $storage.Features.ItemStorage.SetAttribute('slots', '20.5') }
    'storage capacity overflow' = { $storage.Features.ItemStorage.SetAttribute('slots', '121') }
    'missing station capacity' = { $stationSettings.RemoveAttribute('droneSlots') }
    'fractional station capacity' = { $stationSettings.SetAttribute('droneSlots', '1.5') }
    'combined station capacity overflow' = { $stationSettings.SetAttribute('droneSlots', '120') }
    'charging without station' = { [void]$belt.Features.AppendChild($buildings.CreateElement('DroneCharging')) }
    'missing station range' = { $stationSettings.RemoveAttribute('rangeInChunks') }
    'fractional station range' = { $stationSettings.SetAttribute('rangeInChunks', '1.5') }
    'station range overflow' = { $stationSettings.SetAttribute('rangeInChunks', '2147483648') }
    'unexpected station axis' = { $stationSettings.SetAttribute('rangeInChunksX', '1') }
    'duplicate construction material' = { [void]$materials.DocumentElement.AppendChild($material.CloneNode($true)) }
    'unknown material building' = { $material.SetAttribute('buildingId', '11099999') }
    'unknown material item' = { $material.SetAttribute('itemId', '12099999') }
    'nonpositive material quantity' = { $material.SetAttribute('quantity', '0') }
    'fractional material quantity' = { $material.SetAttribute('quantity', '1.5') }
}

try {
    [void][IO.Directory]::CreateDirectory($caseDirectory)
    [IO.File]::Copy((Join-Path $toolRoot 'Tables/ItemConfig.xml'), $itemPath)
    [IO.File]::Copy((Join-Path $toolRoot 'Tables/FluidConfig.xml'), $fluidPath)
    [IO.File]::WriteAllText($researchPath, $researchSource)
    [IO.File]::WriteAllText($buildingPath, $buildingSource)
    [IO.File]::WriteAllText($materialPath, $materialSource)
    $message = dotnet $tool $buildingPath $outputPath 2>&1
    if ($LASTEXITCODE -ne 0 -or [IO.File]::Exists($generatedFluidPath)) {
        throw "Building a standalone pair must not require or create fluid JSON. $message"
    }
    $generatedItemPath = Join-Path $caseDirectory 'ItemConfig.json'
    [IO.File]::WriteAllText($generatedItemPath, '{}')
    $message = dotnet $tool $buildingPath $outputPath --check 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "An item file alone must not turn a standalone output into a runtime configuration. $message"
    }
    dotnet $tool --all (Join-Path $toolRoot 'Tables') $caseDirectory
    if ($LASTEXITCODE -ne 0) {
        throw 'The original tables failed validation.'
    }
    $validOutput = [IO.File]::ReadAllText($outputPath)
    $validMaterialOutput = [IO.File]::ReadAllText($materialOutputPath)
    $validFluidOutput = [IO.File]::ReadAllText($generatedFluidPath)
    $buildingJson = $validOutput | ConvertFrom-Json -AsHashtable
    $materialJson = $validMaterialOutput | ConvertFrom-Json -AsHashtable
    if ($buildingJson.Count -ne 1 -or -not $buildingJson.Contains('buildingDefinitions') -or
        $materialJson.Count -ne 1 -or -not $materialJson.Contains('buildingConstructionMaterials')) {
        throw 'The generated files did not contain only their respective tables.'
    }

    foreach ($case in $cases.GetEnumerator()) {
        [xml]$buildings = $buildingSource
        [xml]$materials = $materialSource
        $belt = $buildings.SelectSingleNode('//Building[@buildingId="11000001"]')
        $miner = $buildings.SelectSingleNode('//Building[@buildingId="11000002"]')
        $coal = $buildings.SelectSingleNode('//Building[@buildingId="11000008"]')
        $main = $buildings.SelectSingleNode('//Building[@buildingId="11000011"]')
        $pole = $buildings.SelectSingleNode('//Building[@buildingId="11000005"]')
        $storage = $buildings.SelectSingleNode('//Building[@buildingId="11000004"]')
        $crafter = $buildings.SelectSingleNode('//Building[@buildingId="11000003"]')
        $splitter = $buildings.SelectSingleNode('//Building[Features/BeltRouting/@mode="Split"]')
        $merger = $buildings.SelectSingleNode('//Building[Features/BeltRouting/@mode="Merge"]')
        $minerPower = $miner.SelectSingleNode('Features/WorkPower')
        $coalPower = $coal.SelectSingleNode('Features/PowerGeneration')
        $fuelStorage = $coalPower.SelectSingleNode('FuelStorage')
        $stationSettings = $buildings.SelectSingleNode('//Building[@buildingId="11000009"]/Features/DroneStation')
        $material = $materials.SelectSingleNode('/BuildingConstructionMaterials/Material')
        [xml]$research = $researchSource

        & $case.Value
        $buildings.Save($buildingPath)
        $materials.Save($materialPath)
        $research.Save($researchPath)
        $message = dotnet $tool $buildingPath $outputPath 2>&1
        if ($case.Key -like 'combination:*' -and "$message" -notlike '*Invalid feature combination*') {
            throw "Case '$($case.Key)' did not reach the combination check. $message"
        }
        if ($case.Key -like 'BeltRouting *' -and "$message" -notmatch 'BeltRouting') {
            throw "Case '$($case.Key)' must identify the invalid routing feature. $message"
        }
        if ($LASTEXITCODE -ne 1 -or [IO.File]::ReadAllText($outputPath) -cne $validOutput -or
            [IO.File]::ReadAllText($materialOutputPath) -cne $validMaterialOutput) {
            throw "Case '$($case.Key)' failed to reject input and preserve both outputs. $message"
        }
    }

    [IO.File]::WriteAllText($buildingPath, $buildingSource)
    [IO.File]::WriteAllText($materialPath, $materialSource)
    [IO.File]::WriteAllText($researchPath, $researchSource)
    $message = dotnet $tool $buildingPath $outputPath --check 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "Checking the two generated files failed. $message"
    }
    $compactFluidOutput = $validFluidOutput | ConvertFrom-Json | ConvertTo-Json -Depth 5 -Compress
    $recipePath = Join-Path $caseDirectory 'CrafterRecipeConfig.json'
    $recipeJson = [IO.File]::ReadAllText($recipePath)
    $staleRecipes = $recipeJson | ConvertFrom-Json
    $staleRecipes.recipes[0].buildingId = 11000004
    [IO.File]::WriteAllText($recipePath, ($staleRecipes | ConvertTo-Json -Depth 8))
    $message = dotnet $tool $buildingPath $outputPath 2>&1
    if ($LASTEXITCODE -ne 1 -or "$message" -notlike '*to have Crafting*' -or
        [IO.File]::ReadAllText($outputPath) -cne $validOutput -or
        [IO.File]::ReadAllText($materialOutputPath) -cne $validMaterialOutput) {
        throw "A building-only export must preserve existing outputs on an invalid recipe building. $message"
    }
    [IO.File]::WriteAllText($recipePath, $recipeJson)
    [IO.File]::WriteAllText($generatedFluidPath, $compactFluidOutput)
    $message = dotnet $tool $buildingPath $outputPath --check 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "Equivalent fluid JSON formatting must not block the building-only check. $message"
    }
    [IO.File]::WriteAllText($generatedFluidPath, $validFluidOutput)

    $fluidSource = [IO.File]::ReadAllText($fluidPath)
    [IO.File]::WriteAllText($fluidPath, $fluidSource.Replace('16000001', '16000003'))
    [IO.File]::WriteAllText($buildingPath, $buildingSource.Replace('16000001', '16000003'))
    foreach ($dependencyStatus in @('stale', 'missing')) {
        $expectedError = 'Expected one liquid fluidId 16000003'
        if ($dependencyStatus -eq 'missing') {
            [IO.File]::Delete($generatedFluidPath)
            $expectedError = 'Generated JSON is missing'
        }
        foreach ($checkOnly in @($false, $true)) {
            $options = @()
            if ($checkOnly) {
                $options += '--check'
            }
            $message = dotnet $tool $buildingPath $outputPath @options 2>&1
            if ($LASTEXITCODE -ne 1 -or $message -notmatch "$expectedError.*FluidConfig\.json.*Run --all" -or
                [IO.File]::ReadAllText($outputPath) -cne $validOutput -or
                [IO.File]::ReadAllText($materialOutputPath) -cne $validMaterialOutput) {
                throw "The building-only command did not reject a $dependencyStatus fluid config before publishing. $message"
            }
        }
        if ($dependencyStatus -eq 'stale' -and [IO.File]::ReadAllText($generatedFluidPath) -cne $validFluidOutput -or
            $dependencyStatus -eq 'missing' -and [IO.File]::Exists($generatedFluidPath)) {
            throw "The building-only command changed a $dependencyStatus fluid config."
        }
    }
    [IO.File]::WriteAllText($fluidPath, $fluidSource)
    [IO.File]::WriteAllText($buildingPath, $buildingSource)
    $gasFluidOutput = $validFluidOutput.Replace('"phase": "Liquid"', '"phase": "Gas"')
    [IO.File]::WriteAllText($generatedFluidPath, $gasFluidOutput)
    $message = dotnet $tool $buildingPath $outputPath 2>&1
    if ($LASTEXITCODE -ne 1 -or $message -notmatch 'Expected one liquid fluidId 16000001.*Run --all' -or
        [IO.File]::ReadAllText($outputPath) -cne $validOutput -or
        [IO.File]::ReadAllText($materialOutputPath) -cne $validMaterialOutput) {
        throw "The building-only command accepted a gas intake reference. $message"
    }
    [IO.File]::Delete($generatedFluidPath)

    [xml]$hybridDefinitions = $buildingSource
    $hybrid = $hybridDefinitions.SelectSingleNode('//Building[@buildingId="11000008"]').CloneNode($true)
    $hybrid.SetAttribute('key', 'base:building/hybrid')
    $hybrid.SetAttribute('buildingId', '11009999')
    $hybrid.SetAttribute('requiredResearchId', '0')
    $hybrid.SetAttribute('isUnlockedByDefault', 'true')
    $generalStorage = $hybridDefinitions.CreateElement('ItemStorage')
    $generalStorage.SetAttribute('slots', '20')
    $generalStorage.SetAttribute('filterEditable', 'false')
    [void]$hybrid.Features.AppendChild($generalStorage)
    $hybridFuelStorage = $hybrid.SelectSingleNode('Features/PowerGeneration/FuelStorage')
    $hybridFuelStorage.SetAttribute('slots', '2')
    $otherFuel = $hybridDefinitions.CreateElement('Fuel')
    $otherFuel.SetAttribute('itemId', '12000004')
    $otherFuel.SetAttribute('energyPerItem', '20')
    [void]$hybridFuelStorage.AppendChild($otherFuel)
    [void]$hybridDefinitions.BuildingDefinitions.Buildings.AppendChild($hybrid)
    $hybridDefinitions.SelectSingleNode('//Building[@buildingId="11000009"]/Features/DroneStation').SetAttribute('rangeInChunks', '-1')
    $minerFeatures = $hybridDefinitions.SelectSingleNode('//Building[@buildingId="11000002"]/Features')
    $minerFeatures.InnerXml += '<ItemIO><Input belt="true" drone="false"/><Output belt="false" drone="true"/></ItemIO>'
    [void]$minerFeatures.AppendChild($generalStorage.CloneNode($true))
    $hybridDefinitions.Save($buildingPath)
    $message = dotnet $tool $buildingPath $previewPath 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Building a mixed-fuel fixture failed. $message" }
    $previewDefinitions = ([IO.File]::ReadAllText($previewPath) | ConvertFrom-Json -AsHashtable).buildingDefinitions
    $hybridResult = $previewDefinitions | Where-Object buildingId -eq 11009999
    $stationResult = $previewDefinitions | Where-Object buildingId -eq 11000009
    $minerResult = $previewDefinitions | Where-Object buildingId -eq 11000002
    $io = $minerResult.features.itemIO
    if ($io.input.belt -isnot [bool] -or !$io.input.belt -or $io.input.drone -ne $false -or
        $io.output.belt -ne $false -or !$io.output.drone -or $stationResult.features.Contains('itemIO')) {
        throw 'Transport settings must preserve both directions and absence.'
    }
    if (!$minerResult.features.Contains('mining') -or $minerResult.features.itemStorage.slots -ne 20) {
        throw 'Mining with auxiliary storage must preserve both features.'
    }
    if ($hybridResult.Contains('buildingType') -or $hybridResult.features.itemStorage.slots -ne 20 -or
        $hybridResult.features.powerGeneration.fuelStorage.fuels.Count -ne 2 -or
        $stationResult.features.droneStation.rangeInChunks -ne 0) {
        throw 'Mixed fuel, general storage, or range normalization was not generated correctly.'
    }
    [IO.File]::WriteAllText($buildingPath, $buildingSource)
    [IO.File]::WriteAllText($generatedFluidPath, $validFluidOutput)

    [xml]$materials = $materialSource
    $material = $materials.SelectSingleNode('/BuildingConstructionMaterials/Material')
    $material.SetAttribute('quantity', ([int]$material.GetAttribute('quantity') + 1).ToString())
    $materials.Save($materialPath)
    $message = dotnet $tool $buildingPath $previewPath 2>&1
    if ($LASTEXITCODE -ne 0 -or [IO.File]::ReadAllText($outputPath) -cne $validOutput -or
        [IO.File]::ReadAllText($materialOutputPath) -cne $validMaterialOutput) {
        throw "Building a custom-named pair failed to preserve the default pair. $message"
    }
    $previewMaterials = [IO.File]::ReadAllText($previewMaterialPath) | ConvertFrom-Json -AsHashtable
    if ([IO.File]::ReadAllText($previewPath) -cne $validOutput -or
        $previewMaterials.buildingConstructionMaterials[0].quantity -ne ($materialJson.buildingConstructionMaterials[0].quantity + 1)) {
        throw 'The custom-named pair did not contain the expected building and material rows.'
    }

    [IO.File]::WriteAllText($materialPath, $materialSource)
    [IO.File]::Delete($materialOutputPath)
    $message = dotnet $tool $buildingPath $outputPath --check 2>&1
    if ($LASTEXITCODE -ne 1 -or [IO.File]::Exists($materialOutputPath) -or
        [IO.File]::ReadAllText($outputPath) -cne $validOutput) {
        throw "Checking a missing material file failed to preserve outputs. $message"
    }

    # 자재 출력 경로를 디렉터리로 막아 두 번째 교체에서만 실패하도록 한다.
    [void][IO.Directory]::CreateDirectory($materialOutputPath)
    [xml]$buildings = $buildingSource
    $storage = $buildings.SelectSingleNode('//Building[@buildingId="11000004"]')
    $storage.Features.ItemStorage.SetAttribute('slots', ([int]$storage.Features.ItemStorage.GetAttribute('slots') + 1).ToString())
    $buildings.Save($buildingPath)
    $message = dotnet $tool $buildingPath $outputPath 2>&1
    if ($LASTEXITCODE -ne 1 -or [IO.File]::ReadAllText($outputPath) -cne $validOutput) {
        throw "The building output was not restored after the material output failed. $message"
    }
    Write-Output "Verified default and custom output pairs, $($cases.Count) invalid XML cases, fluid dependency validation, --check, and restore after a failed material output."
}
finally {
    if ([IO.Directory]::Exists($materialOutputPath)) {
        [IO.Directory]::Delete($materialOutputPath)
    }
    foreach ($file in @($buildingPath, $materialPath, $itemPath, $researchPath, $fluidPath, $generatedFluidPath,
        $outputPath, $materialOutputPath, $previewPath, $previewMaterialPath) + $otherRuntimeJson) {
        [IO.File]::Delete($file)
    }
    if ([IO.Directory]::Exists($caseDirectory)) {
        [IO.Directory]::Delete($caseDirectory)
    }
}
