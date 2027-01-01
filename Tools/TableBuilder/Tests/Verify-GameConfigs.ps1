#requires -Version 7.0

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$toolRoot = Split-Path -Parent $PSScriptRoot
dotnet build (Join-Path $toolRoot 'TableBuilder.csproj') --nologo --verbosity quiet
if ($LASTEXITCODE -ne 0) {
    throw 'TableBuilder compilation failed.'
}

$tool = Join-Path $toolRoot 'bin/Debug/net8.0/TableBuilder.dll'
$sourceDirectory = Join-Path $toolRoot 'Tables'
$temp = Join-Path ([IO.Path]::GetTempPath()) ("planetminer-game-configs-" + [guid]::NewGuid().ToString('N'))
$inputs = Join-Path $temp 'Tables'
$outputs = Join-Path $temp 'Config'
$names = @(
    'BuildingDefinitions', 'BuildingConstructionMaterials', 'ItemConfig', 'StartingItemConfig',
    'CrafterRecipeConfig', 'ResearchConfig', 'DroneConfig', 'WorldGenerationConfig', 'FluidConfig'
)
$baseline = @{}

function Assert-OutputsEqual {
    param([string]$Context, [string]$Excluded)
    foreach ($name in $names) {
        if ($name -eq $Excluded) { continue }
        $path = Join-Path $outputs "$name.json"
        if ([IO.File]::ReadAllText($path) -cne $baseline[$name]) {
            throw "$Context changed '$name.json'."
        }
    }
}

$cases = @(
    @{ Name = 'duplicate mineral'; Table = 'BuildingDefinitions'; Expected = 'duplicate mining target'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Mining').InnerXml = '<Targets><Target itemId="12000002"/><Target itemId="12000002"/></Targets>'
    } },
    @{ Name = 'processed item without deposit'; Table = 'BuildingDefinitions'; Expected = 'Missing mineral deposit'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Mining').InnerXml = '<Targets><Target itemId="12000005"/></Targets>'
    } },
    @{ Name = 'duplicate permanent key'; Table = 'ItemConfig'; Expected = 'first at'; Edit = {
        param($xml)
        $xml.SelectNodes('/ItemConfig/Item')[1].SetAttribute('key', 'base:item/iron_ore')
    } },
    @{ Name = 'invalid key'; Table = 'ResearchConfig'; Expected = 'Invalid key'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Research').SetAttribute('key', 'base:research/Upper')
    } },
    @{ Name = 'wrong namespace'; Table = 'FluidConfig'; Expected = 'Invalid key'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Fluid').SetAttribute('key', 'mod:fluid/water')
    } },
    @{ Name = 'wrong reference kind'; Table = 'ResearchConfig'; Expected = 'Expected Recipe'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//RecipeUnlock').SetAttribute('recipeId', 'base:item/iron')
    } },
    @{ Name = 'unresolved item key'; Table = 'CrafterRecipeConfig'; Expected = 'Ingredient.itemId'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Ingredient').SetAttribute('itemId', 'base:item/unknown')
    } },
    @{ Name = 'reserved biome number'; Table = 'WorldGenerationConfig'; Expected = '15000003'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Biome[@biomeId="15000004"]').SetAttribute('biomeId', '15000003')
    } },
    @{ Name = 'underground pair refund overflow'; Table = 'BuildingConstructionMaterials'; Expected = 'pair refund'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Material[@buildingId="11000016"]').SetAttribute('quantity', '1073741824')
    } },
    @{ Name = 'underground belt gap cannot be negative'; Table = 'BuildingDefinitions'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//UndergroundBelt').SetAttribute('maximumGap', '-1')
    } },
    @{ Name = 'underground pipe needs its own storage'; Table = 'BuildingDefinitions'; Expected = 'Underground end'; Edit = {
        param($xml)
        $features = $xml.SelectSingleNode('//UndergroundPipe/..')
        [void]$features.RemoveChild($features.SelectSingleNode('FluidStorage'))
    } },
    @{ Name = 'intake cycle below the representable configuration range'; Table = 'BuildingDefinitions'; Expected = 'finite single-precision range'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//WaterIntake').SetAttribute('cycleSeconds', '1e-320')
    } },
    @{ Name = 'recipe without a crafting building'; Table = 'CrafterRecipeConfig'; Expected = 'buildingId'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Recipe').RemoveAttribute('buildingId')
    } },
    @{ Name = 'recipe on a storage building'; Table = 'CrafterRecipeConfig'; Expected = 'to have Crafting'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Recipe').SetAttribute('buildingId', '11000004')
    } },
    @{ Name = 'fluid icon path with extension'; Table = 'FluidConfig'; Expected = 'textureResourcePath'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Fluid').SetAttribute('textureResourcePath', 'Sprites/Fluid/Water.png')
    } },
    @{ Name = 'unknown fluid ingredient'; Table = 'CrafterRecipeConfig'; Expected = 'Unknown Fluid reference'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//FluidIngredients/Fluid').SetAttribute('fluidId', '16099999')
    } },
    @{ Name = 'recipe fluid output exceeds MaxStack'; Table = 'CrafterRecipeConfig'; Expected = 'exceeds one MaxStack'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//FluidOutputs/Fluid').SetAttribute('amount', '101')
    } },
    @{ Name = 'pump footprint'; Table = 'BuildingDefinitions'; Expected = 'one-tile footprint'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Building[@buildingId="11000013"]').SetAttribute('width', '2')
    } },
    @{ Name = 'zero fluid MaxStack'; Table = 'FluidConfig'; Expected = 'maxStack'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Fluid').SetAttribute('maxStack', '0')
    } },
    @{ Name = 'zero crafter input rate'; Table = 'BuildingDefinitions'; Expected = 'finite single-precision range'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Crafting').SetAttribute('fluidInputPerSecond', '0')
    } },
    @{ Name = 'absolute building texture path'; Table = 'BuildingDefinitions'; Expected = 'textureResourcePath'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Buildings/Building').SetAttribute('textureResourcePath', 'C:/Sprites/Building/Belt')
    } },
    @{ Name = 'corner texture path with extension'; Table = 'BuildingDefinitions'; Expected = 'cornerTextureResourcePath'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Building[@buildingId="11000001"]').SetAttribute('cornerTextureResourcePath', 'Sprites/Building/belt_corner.png')
    } },
    @{ Name = 'item texture path with extension'; Table = 'ItemConfig'; Expected = 'textureResourcePath'; Edit = {
        param($xml)
        $xml.SelectSingleNode('/ItemConfig/Item').SetAttribute('textureResourcePath', 'Sprites/Item/Iron_Ore Item.png')
    } },
    @{ Name = 'wrong item category'; Table = 'ItemConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('/ItemConfig/Item').SetAttribute('itemId', '11000001')
    } },
    @{ Name = 'duplicate item ID'; Table = 'ItemConfig'; Edit = {
        param($xml)
        $xml.SelectNodes('/ItemConfig/Item')[1].SetAttribute('itemId', '12000001')
    } },
    @{ Name = 'wrong recipe category'; Table = 'CrafterRecipeConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('/CrafterRecipeConfig/Recipe').SetAttribute('id', '12000001')
    } },
    @{ Name = 'duplicate recipe ID'; Table = 'CrafterRecipeConfig'; Edit = {
        param($xml)
        $xml.SelectNodes('/CrafterRecipeConfig/Recipe')[1].SetAttribute('id', '13000001')
    } },
    @{ Name = 'wrong research category'; Table = 'ResearchConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('/ResearchConfig/Researches/Research').SetAttribute('researchId', '13000001')
    } },
    @{ Name = 'duplicate research ID'; Table = 'ResearchConfig'; Edit = {
        param($xml)
        $xml.SelectNodes('/ResearchConfig/Researches/Research')[1].SetAttribute('researchId', '14000001')
    } },
    @{ Name = 'wrong biome category'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Biome').SetAttribute('biomeId', '14000001')
    } },
    @{ Name = 'missing item definition'; Table = 'ItemConfig'; Edit = {
        param($xml)
        [void]$xml.DocumentElement.RemoveChild($xml.SelectSingleNode('/ItemConfig/Item[@itemType="Iron"]'))
    } },
    @{ Name = 'duplicate item definition'; Table = 'ItemConfig'; Edit = {
        param($xml)
        $row = $xml.SelectSingleNode('/ItemConfig/Item')
        [void]$xml.DocumentElement.AppendChild($row.CloneNode($true))
    } },
    @{ Name = 'duplicate starting item'; Table = 'StartingItemConfig'; Edit = {
        param($xml)
        $row = $xml.SelectSingleNode('/StartingItemConfig/Item')
        [void]$xml.DocumentElement.AppendChild($row.CloneNode($true))
    } },
    @{ Name = 'starting items exceed general slots'; Table = 'StartingItemConfig'; Expected = 'require 54 general slots'; Edit = {
        param($xml)
        $xml.SelectSingleNode('/StartingItemConfig/Item[@itemId="12000005"]').SetAttribute('quantity', '5001')
    } },
    @{ Name = 'starting drones exceed dedicated and free general slots'; Table = 'StartingItemConfig'; Expected = 'require 52 slots'; Edit = {
        param($xml)
        $xml.SelectSingleNode('/StartingItemConfig/Item[@itemId="12000009"]').SetAttribute('quantity', '2551')
    } },
    @{ Name = 'unknown recipe item'; Table = 'CrafterRecipeConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Ingredient').SetAttribute('itemId', '12099999')
    } },
    @{ Name = 'missing required recipe'; Table = 'CrafterRecipeConfig'; Edit = {
        param($xml)
        [void]$xml.DocumentElement.RemoveChild($xml.SelectSingleNode('/CrafterRecipeConfig/Recipe[@id="13000005"]'))
    } },
    @{ Name = 'primary output exceeds one stack'; Table = 'CrafterRecipeConfig'; Expected = 'exceeds output slot maximum'; Edit = {
        param($xml)
        $xml.SelectSingleNode('/CrafterRecipeConfig/Recipe').SetAttribute('outputAmount', '101')
    } },
    @{ Name = 'byproduct exceeds one stack'; Table = 'CrafterRecipeConfig'; Expected = 'exceeds output slot maximum'; Edit = {
        param($xml)
        $recipe = $xml.SelectSingleNode('/CrafterRecipeConfig/Recipe')
        $byproducts = $xml.CreateElement('Byproducts')
        $output = $xml.CreateElement('Output')
        $output.SetAttribute('itemId', '12000003')
        $output.SetAttribute('amount', '51')
        [void]$byproducts.AppendChild($output)
        [void]$recipe.AppendChild($byproducts)
    } },
    @{ Name = 'primary repeated as byproduct'; Table = 'CrafterRecipeConfig'; Expected = 'duplicate output item 12000005'; Edit = {
        param($xml)
        $recipe = $xml.SelectSingleNode('//Recipe[@id="13000001"]')
        $byproducts = $xml.CreateElement('Byproducts')
        $byproducts.InnerXml = '<Output itemId="12000005" amount="1"/>'
        [void]$recipe.AppendChild($byproducts)
    } },
    @{ Name = 'same byproduct key and numeric ID'; Table = 'CrafterRecipeConfig'; Expected = 'duplicate output item 12000004'; Edit = {
        param($xml)
        $recipe = $xml.SelectSingleNode('//Recipe[@id="13000001"]')
        $byproducts = $xml.CreateElement('Byproducts')
        $byproducts.InnerXml = '<Output itemId="base:item/stone" amount="1"/><Output itemId="12000004" amount="2"/>'
        [void]$recipe.AppendChild($byproducts)
    } },
    @{ Name = 'recipe exceeds crafter input slots'; Table = 'CrafterRecipeConfig'; Expected = 'requires 121 input slots'; Edit = {
        param($xml)
        $xml.SelectSingleNode('/CrafterRecipeConfig/Recipe[@id="13000001"]/Ingredients/Ingredient[@itemId="base:item/iron_ore"]').SetAttribute('amount', '6001')
    } },
    @{ Name = 'unknown research recipe'; Table = 'ResearchConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//RecipeUnlock').SetAttribute('recipeId', '13099999')
    } },
    @{ Name = 'mismatched building unlock'; Table = 'ResearchConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//BuildingUnlock').SetAttribute('buildingId', '11000004')
    } },
    @{ Name = 'research prerequisite cycle'; Table = 'ResearchConfig'; Edit = {
        param($xml)
        $row = $xml.CreateElement('Research')
        $row.SetAttribute('id', '14000003')
        [void]$xml.SelectSingleNode('//Research[@researchId="14000002"]/Prerequisites').AppendChild($row)
    } },
    @{ Name = 'research input slots'; Table = 'ResearchConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Ingredient').SetAttribute('amount', '10000')
    } },
    @{ Name = 'unsafe belt bonus'; Table = 'ResearchConfig'; Edit = {
        param($xml)
        $row = $xml.CreateElement('StatModifier')
        $row.SetAttribute('statKey', 'BeltSpeed')
        $row.SetAttribute('bonus', '1')
        [void]$xml.SelectSingleNode('//Rewards').AppendChild($row)
    } },
    @{ Name = 'nonfinite drone battery'; Table = 'DroneConfig'; Edit = {
        param($xml)
        $xml.DocumentElement.SetAttribute('maximumBattery', 'NaN')
    } },
    @{ Name = 'initial chunk upper bound'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $xml.DocumentElement.SetAttribute('initialChunkSize', '4')
    } },
    @{ Name = 'water source chance above one'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Resource[@fluidId]').SetAttribute('weight', '1.01')
    } },
    @{ Name = 'nonfinite water source chance'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Resource[@fluidId]').SetAttribute('cellFillChance', 'NaN')
    } },
    @{ Name = 'missing lake flag'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Resource[@fluidId]').RemoveAttribute('isLake')
    } },
    @{ Name = 'mineral lake'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Resource[@itemId]').SetAttribute('isLake', 'true')
    } },
    @{ Name = 'sparse lake'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Resource[@fluidId]').SetAttribute('cellFillChance', '0.9')
    } },
    @{ Name = 'small lake'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Resource[@fluidId]').SetAttribute('minPatchRadius', '2')
    } },
    @{ Name = 'water patch radius out of range'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Resource[@fluidId]').SetAttribute('maxPatchRadius', '6')
    } },
    @{ Name = 'resource row with two identities'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Resource[@fluidId]').SetAttribute('itemId', '12000003')
    } },
    @{ Name = 'gas as a fluid source'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Resource[@fluidId]').SetAttribute('fluidId', '16000002')
    } },
    @{ Name = 'resource atlas path with extension'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Resource').SetAttribute('atlasResourcePath', 'Sprites/Resource/Atlases/Stone.png')
    } },
    @{ Name = 'reversed resource amounts'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Resource').SetAttribute('minAmount', '999')
    } },
    @{ Name = 'unsafe floor noise coordinates'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('//Floor').SetAttribute('boundaryNoiseScaleInCells', '0.25')
    } },
    @{ Name = 'duplicate floor biome'; Table = 'WorldGenerationConfig'; Edit = {
        param($xml)
        $row = $xml.SelectSingleNode('//Biome')
        [void]$row.ParentNode.AppendChild($row.CloneNode($true))
    } }
)

$slotBoundaries = @(
    @{ Name = 'starting items and dedicated drone slots exactly full'; Table = 'StartingItemConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('/StartingItemConfig/Item[@itemId="12000005"]').SetAttribute('quantity', '4700')
        $xml.SelectSingleNode('/StartingItemConfig/Item[@itemId="12000009"]').SetAttribute('quantity', '250')
    } },
    @{ Name = 'starting drones fill dedicated and free general slots'; Table = 'StartingItemConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('/StartingItemConfig/Item[@itemId="12000009"]').SetAttribute('quantity', '2550')
    } },
    @{ Name = 'recipe exactly fills input slots'; Table = 'CrafterRecipeConfig'; Edit = {
        param($xml)
        $xml.SelectSingleNode('/CrafterRecipeConfig/Recipe[@id="13000001"]/Ingredients/Ingredient[@itemId="base:item/iron_ore"]').SetAttribute('amount', '6000')
    } }
)

try {
    [void][IO.Directory]::CreateDirectory($inputs)
    [void][IO.Directory]::CreateDirectory($outputs)
    foreach ($name in $names) {
        [IO.File]::Copy((Join-Path $sourceDirectory "$name.xml"), (Join-Path $inputs "$name.xml"))
    }

    $message = dotnet $tool --all $inputs $outputs 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Generating all configurations failed. $message" }
    $names += 'ContentCatalog'
    foreach ($name in $names) {
        $baseline[$name] = [IO.File]::ReadAllText((Join-Path $outputs "$name.json"))
    }
    $catalog = $baseline['ContentCatalog'] | ConvertFrom-Json
    if ($catalog.entries.Count -ne 42) { throw 'Expected all 42 base content definitions.' }
    $recipePath = Join-Path $inputs 'CrafterRecipeConfig.xml'
    $recipeSource = [IO.File]::ReadAllText($recipePath)
    [IO.File]::WriteAllText($recipePath, $recipeSource.Replace('base:item/iron_ore', '12000001'))
    $message = dotnet $tool --all $inputs $outputs --check 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Numeric item reference changed an output. $message" }
    [IO.File]::WriteAllText($recipePath, $recipeSource)
    $generatedBuildings = $baseline['BuildingDefinitions'] | ConvertFrom-Json
    $generatedItems = $baseline['ItemConfig'] | ConvertFrom-Json
    $belt = $generatedBuildings.buildingDefinitions | Where-Object buildingId -eq 11000001
    $storage = $generatedBuildings.buildingDefinitions | Where-Object buildingId -eq 11000004
    $ironOre = $generatedItems.Items | Where-Object ItemId -eq 12000001
    [xml]$buildingDefinitions = [IO.File]::ReadAllText((Join-Path $inputs 'BuildingDefinitions.xml'))
    [xml]$itemDefinitions = [IO.File]::ReadAllText((Join-Path $inputs 'ItemConfig.xml'))
    $expectedStorage = $buildingDefinitions.SelectSingleNode('//Building[@buildingId="11000004"]').GetAttribute('textureResourcePath')
    $expectedBeltCorner = $buildingDefinitions.SelectSingleNode('//Building[@buildingId="11000001"]').GetAttribute('cornerTextureResourcePath')
    $expectedOre = $itemDefinitions.SelectSingleNode('//Item[@itemId="12000001"]').GetAttribute('textureResourcePath')
    if ($storage.textureResourcePath -cne $expectedStorage -or $ironOre.TextureResourcePath -cne $expectedOre) {
        throw 'Generated building or item texture paths do not match the tables.'
    }
    if ($belt.cornerTextureResourcePath -cne $expectedBeltCorner -or $storage.PSObject.Properties['cornerTextureResourcePath']) {
        throw 'Generated building corner texture paths do not match the optional table values.'
    }

    $message = dotnet $tool --all $inputs $outputs --check 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Checking all configurations failed. $message" }

    $fluidPath = Join-Path $inputs 'FluidConfig.xml'
    $fluidSource = [IO.File]::ReadAllText($fluidPath)
    [xml]$optionalIcons = $fluidSource
    $optionalIcons.SelectSingleNode('//Fluid[@fluidId="16000001"]').RemoveAttribute('textureResourcePath')
    $optionalIcons.SelectSingleNode('//Fluid[@fluidId="16000002"]').SetAttribute('textureResourcePath', '')
    $optionalIcons.Save($fluidPath)
    $message = dotnet $tool --all $inputs $outputs 2>&1
    $fluidOutput = Get-Content -LiteralPath (Join-Path $outputs 'FluidConfig.json') -Raw | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or @($fluidOutput.fluids | Where-Object { $_.PSObject.Properties['textureResourcePath'] }).Count) {
        throw "Missing and empty fluid icon paths must remain optional. $message"
    }
    [IO.File]::WriteAllText($fluidPath, $fluidSource)
    $message = dotnet $tool --all $inputs $outputs 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Restoring the fluid icon configuration failed. $message" }

    foreach ($case in $cases) {
        $path = Join-Path $inputs "$($case.Table).xml"
        $original = [IO.File]::ReadAllText($path)
        [xml]$xml = $original
        & $case.Edit $xml
        $xml.Save($path)
        $message = dotnet $tool --all $inputs $outputs 2>&1
        if ($LASTEXITCODE -ne 1 -or "$message" -notlike "*$($case.Table).xml*") {
            throw "Case '$($case.Name)' did not reject the input in the expected table. $message"
        }
        if ($case.Expected -and "$message" -notlike "*$($case.Expected)*") {
            throw "Case '$($case.Name)' did not report the expected slot count. $message"
        }
        Assert-OutputsEqual -Context $case.Name
        [IO.File]::WriteAllText($path, $original)
    }

    $buildingPath = Join-Path $inputs 'BuildingDefinitions.xml'
    $original = [IO.File]::ReadAllText($buildingPath)
    [xml]$xml = $original
    $xml.SelectSingleNode('//Mining').InnerXml = '<Targets><Target itemId="12000003"/><Target itemId="12000001"/></Targets>'
    $xml.Save($buildingPath)
    $message = dotnet $tool --all $inputs $outputs 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Valid mining targets rejected. $message" }
    $definitions = Get-Content (Join-Path $outputs 'BuildingDefinitions.json') -Raw | ConvertFrom-Json
    $miner = $definitions.buildingDefinitions | Where-Object { $_.features.mining }
    if (($miner.features.mining.targets.itemId -join ',') -ne '12000003,12000001') {
        throw 'Mining targets did not retain the declared item IDs.'
    }
    $buildingOutput = Join-Path $outputs 'BuildingDefinitions.json'
    $worldOutput = Join-Path $outputs 'WorldGenerationConfig.json'
    $worldSource = [IO.File]::ReadAllText($worldOutput)
    $message = dotnet $tool $buildingPath $buildingOutput --check 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Building-only check rejected matching mineral tables. $message" }
    $savedBuildings = [IO.File]::ReadAllText($buildingOutput)
    [IO.File]::WriteAllText($worldOutput, '{}')
    $message = dotnet $tool $buildingPath $buildingOutput 2>&1
    if ($LASTEXITCODE -ne 1 -or "$message" -notlike '*WorldGenerationConfig.json*Run --all*' -or
        [IO.File]::ReadAllText($buildingOutput) -cne $savedBuildings) {
        throw "Building-only export with stale mineral configuration should fail without changes. $message"
    }
    [IO.File]::WriteAllText($worldOutput, $worldSource)
    [IO.File]::WriteAllText($buildingPath, $original)

    foreach ($case in $slotBoundaries) {
        $path = Join-Path $inputs "$($case.Table).xml"
        $original = [IO.File]::ReadAllText($path)
        [xml]$xml = $original
        & $case.Edit $xml
        $xml.Save($path)
        $message = dotnet $tool --all $inputs $outputs 2>&1
        if ($LASTEXITCODE -ne 0 -or
            [IO.File]::ReadAllText((Join-Path $outputs "$($case.Table).json")) -ceq $baseline[$case.Table]) {
            throw "Case '$($case.Name)' did not generate the expected changed configuration. $message"
        }
        [IO.File]::WriteAllText($path, $original)
    }
    $message = dotnet $tool --all $inputs $outputs 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Restoring the original outputs failed. $message" }
    Assert-OutputsEqual -Context 'restoring the original outputs'

    $worldOutput = Join-Path $outputs 'WorldGenerationConfig.json'
    [IO.File]::Delete($worldOutput)
    $message = dotnet $tool --all $inputs $outputs --check 2>&1
    if ($LASTEXITCODE -ne 1 -or [IO.File]::Exists($worldOutput) -or "$message" -notlike '*WorldGenerationConfig.json*') {
        throw "Checking the missing world generation output failed. $message"
    }
    Assert-OutputsEqual -Context '--check' -Excluded 'WorldGenerationConfig'

    # 앞선 두 파일의 교체 이후 마지막 파일 경로에서 실패를 유도한다.
    [void][IO.Directory]::CreateDirectory($worldOutput)
    $itemPath = Join-Path $inputs 'ItemConfig.xml'
    [xml]$items = [IO.File]::ReadAllText($itemPath)
    $item = $items.SelectSingleNode('/ItemConfig/Item[@itemType="Iron"]')
    $item.SetAttribute('maxStack', ([int]$item.GetAttribute('maxStack') + 1).ToString())
    $items.Save($itemPath)
    $dronePath = Join-Path $inputs 'DroneConfig.xml'
    [xml]$drone = [IO.File]::ReadAllText($dronePath)
    $drone.DocumentElement.SetAttribute('movementSpeed', '6')
    $drone.Save($dronePath)
    $message = dotnet $tool --all $inputs $outputs 2>&1
    if ($LASTEXITCODE -ne 1) { throw "Publishing to a blocked last output should fail. $message" }
    Assert-OutputsEqual -Context 'failed publication' -Excluded 'WorldGenerationConfig'

    Write-Output "Verified $($names.Count) config outputs, $($cases.Count) invalid XML cases, $($slotBoundaries.Count) valid slot boundaries, --check, and multi-file rollback."
}
finally {
    $worldOutput = Join-Path $outputs 'WorldGenerationConfig.json'
    if ([IO.Directory]::Exists($worldOutput)) {
        [IO.Directory]::Delete($worldOutput)
    }
    if ([IO.Directory]::Exists($inputs)) {
        foreach ($name in $names) { [IO.File]::Delete((Join-Path $inputs "$name.xml")) }
        [IO.Directory]::Delete($inputs)
    }
    if ([IO.Directory]::Exists($outputs)) {
        foreach ($name in $names) { [IO.File]::Delete((Join-Path $outputs "$name.json")) }
        [IO.Directory]::Delete($outputs)
    }
    if ([IO.Directory]::Exists($temp)) {
        [IO.Directory]::Delete($temp)
    }
}
