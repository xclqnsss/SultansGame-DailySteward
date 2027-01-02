# Copyright (C) 2026 xclqnsss
# SPDX-License-Identifier: GPL-3.0-only
# Windows PowerShell 7, Roslyn 4.12.0. This script builds locally and does not install anything.
param([Parameter(Mandatory)][string]$GameDir,
      [Parameter(Mandatory)][string]$Compiler,
      [string]$OutputDir = "$PSScriptRoot\build")
$ErrorActionPreference = 'Stop'
$GameDir = (Resolve-Path -LiteralPath $GameDir).Path
$Compiler = (Resolve-Path -LiteralPath $Compiler).Path
$core = "$GameDir\BepInEx\core"
$interop = "$GameDir\BepInEx\interop"
$runtime = "$GameDir\dotnet"
if (!(Test-Path -LiteralPath "$interop\Game.dll")) {throw 'Run the game once with BepInEx IL2CPP installed.'}
New-Item -Path $OutputDir -ItemType Directory -Force | Out-Null
$baseRefs = @(Get-ChildItem -LiteralPath $runtime -Filter '*.dll' | Where-Object {
    $_.Name -match '^(System\..*|mscorlib|netstandard)\.dll$' -and $_.Name -notlike '*.Native.dll'
} | Sort-Object -Property Name | ForEach-Object { "/r:$($_.FullName)" })
$baseRefs += "/r:$core\BepInEx.Core.dll"
$pluginRefs = @('BepInEx.Unity.Common','BepInEx.Unity.IL2CPP','Il2CppInterop.Runtime','Il2CppInterop.Common','0Harmony') |
    ForEach-Object { "/r:$core\$_.dll" }
$pluginRefs += @('Core','Common','Promise','MultiLanguageTranslate','Il2Cppmscorlib','Il2CppSystem','Il2CppSystem.Core','Unity.InputSystem','Unity.TextMeshPro',
    'UnityEngine.CoreModule','UnityEngine.InputLegacyModule','UnityEngine.UI','UnityEngine.UIModule','UnityEngine.IMGUIModule',
    'UnityEngine.TextRenderingModule','UnityEngine.TextCoreFontEngineModule','UnityEngine.TextCoreTextEngineModule') |
    ForEach-Object { "/r:$interop\$_.dll" }
$pluginRefs += "/r:gameplay=$interop\Game.dll"
foreach ($target in 'DailySteward','HandOrder','FateFilters','WorkshopUpdate') {
    $name = $target
    $extra = $pluginRefs
    if ($target -eq 'DailySteward') {
        $extra += "/r:$interop\UnityEngine.AnimationModule.dll"
    }
    if ($target -eq 'WorkshopUpdate') {
        $name = 'DailyStewardWorkshop'
        $extra = @("/r:$core\BepInEx.Preloader.Core.dll","/resource:$PSScriptRoot\publisher.der,publisher.der")
    }
    # Only the keyboard event reader in DailySteward needs pointer access.
    $mode = if ($target -eq 'DailySteward') { '/unsafe+' } else { '/unsafe-' }
    & $Compiler /nologo /noconfig /nostdlib /deterministic+ /optimize+ $mode /target:library /utf8output /codepage:65001 "/out:$OutputDir\$name.dll" @baseRefs @extra "$PSScriptRoot\$target.cs"
    if ($LASTEXITCODE -ne 0) {throw "Failed to build $target"}
}
