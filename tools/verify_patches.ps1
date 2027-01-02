#requires -Version 5.1
# Check attribute-based patches against the installed managed assemblies without running Unity.
[CmdletBinding()]
param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Cult of the Lamb",
    [ValidateSet("Release", "Debug")][string]$BuildConfig = "Release"
)
$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$managed = Join-Path $GameDir "Cult Of The Lamb_Data\Managed"
Add-Type -Path (Join-Path $GameDir 'BepInEx\core\Mono.Cecil.dll')
$plugin = [Mono.Cecil.AssemblyDefinition]::ReadAssembly(
    (Join-Path $root "src\COTL_MP_Steam\bin\$BuildConfig\netstandard2.1\COTL_MP_Steam.dll"))
$modules = @{}
$issues = @()
$checked = 0
try {
    foreach ($type in $plugin.MainModule.GetTypes()) {
        foreach ($method in $type.Methods) {
            $attributes = @($method.CustomAttributes)
            if (!$attributes.Count -or !($attributes.AttributeType.Name -match '^Harmony(Prefix|Postfix|Finalizer|Transpiler)$')) { continue }
            $target = $name = $signature = $null
            $kind = 0
            foreach ($attr in (@($type.CustomAttributes) + $attributes)) {
                if ($attr.AttributeType.Name -ne 'HarmonyPatch') { continue }
                foreach ($arg in $attr.ConstructorArguments) {
                    switch ($arg.Type.FullName) {
                        'System.Type' { $target = $arg.Value }
                        'System.String' { $name = $arg.Value }
                        'HarmonyLib.MethodType' { $kind = $arg.Value }
                        'System.Type[]' { $signature = @($arg.Value | ForEach-Object { $_.Value.FullName }) -join ',' }
                    }
                }
            }
            # TargetMethods / TargetMethod patches require a runtime check.
            if (!$target -or !$name) { continue }
            if ($kind -eq 1) { $name = "get_$name" }
            if ($kind -eq 2) { $name = "set_$name" }
            $scope = $target.Scope.Name
            if (!$modules.ContainsKey($scope)) {
                $path = if ($scope -eq 'COTL_API') {
                    Join-Path $GameDir 'BepInEx\plugins\io.github.xhayper.COTL_API\COTL_API.dll'
                } else { Join-Path $managed "$scope.dll" }
                $modules[$scope] = [Mono.Cecil.ModuleDefinition]::ReadModule($path)
            }
            $def = $modules[$scope].GetType($target.GetElementType().FullName)
            $candidates = @($def.Methods | Where-Object { $_.Name -ceq $name -and
                ($null -eq $signature -or (@($_.Parameters | ForEach-Object { $_.ParameterType.FullName }) -join ',') -ceq $signature) })
            $label = "$($type.Name).$($method.Name) -> $($target.FullName).$name"
            $checked++
            if ($candidates.Count -ne 1) {
                $issues += "$label matched $($candidates.Count) methods"
                continue
            }
            $original = $candidates[0]
            $transpiler = @($attributes | Where-Object { $_.AttributeType.Name -eq 'HarmonyTranspiler' }).Count -gt 0
            foreach ($parameter in $method.Parameters) {
                # Harmony injects the IL stream into a transpiler by type.
                if ($transpiler -and $parameter.ParameterType.FullName -ceq 'System.Collections.Generic.IEnumerable`1<HarmonyLib.CodeInstruction>') { continue }
                if ($parameter.Name -eq '__result' -and $kind -ne 5) {
                    $resultType = $parameter.ParameterType.FullName.TrimEnd('&')
                    if ($resultType -ne 'System.Object' -and $resultType -cne $original.ReturnType.FullName) {
                        $issues += "$label expects $resultType, game returns $($original.ReturnType.FullName)"
                    }
                }
                if ($parameter.Name -eq '__instance' -and $original.IsStatic) {
                    $issues += "$label is static but patch requests __instance"
                }
                if ($parameter.Name.StartsWith('__')) { continue }
                $names = @($original.Parameters | ForEach-Object { $_.Name })
                if ($names -cnotcontains $parameter.Name) {
                    $issues += "$label has no parameter '$($parameter.Name)' (found $($names -join ', '))"
                }
            }
        }
    }
    Write-Output "Checked $checked attribute-based Harmony patches, found $($issues.Count) issues."
    if (!$checked -or $issues.Count) { $issues; throw 'Patch verification failed.' }
} finally {
    foreach ($module in $modules.Values) { $module.Dispose() }
    $plugin.Dispose()
}
