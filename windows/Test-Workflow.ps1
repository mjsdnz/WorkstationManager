$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$binary = Join-Path $root 'build\windows-manager\WorkstationManager.exe'
if (-not (Test-Path -LiteralPath $binary)) { throw 'Build the Windows manager first.' }
$assembly = [Reflection.Assembly]::LoadFrom($binary)
$static = [Reflection.BindingFlags]'Static, NonPublic'
$instance = [Reflection.BindingFlags]'Instance, NonPublic'
$type = $assembly.GetType('PackagePlan', $true)
$tools = [Collections.Generic.Dictionary[string,bool]]::new()
$tools.Add('make', $true)
$tools.Add('g++', $false)
$tools.Add('cmake', $false)
$tools.Add('ctest', $false)
$tools.Add('custom-tool', $false)

function New-TestPlan([string]$distro) {
    $type.GetMethod('From', $static).Invoke($null, [object[]]@($distro, $tools.PSObject.BaseObject))
}

$checks = @(
    @{ Distro = 'arch'; Commands = @('sudo pacman -Syu --needed cmake gcc') }
    @{ Distro = 'debian'; Commands = @('sudo apt-get update', 'sudo apt-get install cmake g++') }
    @{ Distro = 'ubuntu'; Commands = @('sudo apt-get update', 'sudo apt-get install cmake g++') }
    @{ Distro = 'fedora'; Commands = @('sudo dnf install cmake gcc-c++') }
)
foreach ($check in $checks) {
    $plan = New-TestPlan $check.Distro
    $actual = $type.GetProperty('Command', $instance).GetValue($plan)
    if ($actual -cne ($check.Commands -join [Environment]::NewLine)) { throw "Incorrect $($check.Distro) plan: $actual" }
    if ($type.GetField('Manual', $instance).GetValue($plan)[0] -ne 'custom-tool') { throw 'Unknown tool should require manual handling.' }
}

$shaderTools = [Collections.Generic.Dictionary[string,bool]]::new()
$shaderTools.Add('glslc', $false)
$shaderTools.Add('spirv-as', $false)
$shaderTools.Add('spirv-val', $false)
$shaderChecks = @(
    @{ Distro = 'arch'; Commands = @('sudo pacman -Syu --needed shaderc spirv-tools') }
    @{ Distro = 'debian'; Commands = @('sudo apt-get update', 'sudo apt-get install glslc spirv-tools') }
    @{ Distro = 'ubuntu'; Commands = @('sudo apt-get update', 'sudo apt-get install glslc spirv-tools') }
    @{ Distro = 'fedora'; Commands = @('sudo dnf install glslc spirv-tools') }
)
foreach ($check in $shaderChecks) {
    $plan = $type.GetMethod('From', $static).Invoke($null, [object[]]@($check.Distro, $shaderTools.PSObject.BaseObject))
    $actual = $type.GetProperty('Command', $instance).GetValue($plan)
    if ($actual -cne ($check.Commands -join [Environment]::NewLine)) { throw "Incorrect $($check.Distro) shader plan: $actual" }
}

$plan = New-TestPlan 'debian'
Add-Type -TypeDefinition @'
using System.Collections.Generic;
using System.Threading.Tasks;
public sealed class PackagePlanTestRunner
{
    public readonly List<string> Calls = new List<string>();
    public Task<int> Fail(string[] arguments)
    {
        Calls.Add(string.Join(" ", arguments));
        return Task.FromResult(23);
    }
}
'@
$runner = New-Object PackagePlanTestRunner
$execute = $type.GetMethod('Execute', $instance)
$run = [Delegate]::CreateDelegate($execute.GetParameters()[0].ParameterType, $runner, 'Fail')
$task = $execute.Invoke($plan, [object[]]@($run.PSObject.BaseObject))
$results = $task.GetAwaiter().GetResult()
if ($runner.Calls.Count -ne 1 -or $results[0].status -ne 'command_failed' -or $results[0].exit_code -ne 23 -or $results[1].status -ne 'skipped') {
    throw 'Plan failure did not stop subsequent steps.'
}
'Package plans and step failure receipts passed. No package commands were executed.'

$pluginType = $assembly.GetType('PluginCatalog', $true)
$catalog = $pluginType.GetMethod('Create', $static).Invoke($null, @())
$ids = @($catalog | ForEach-Object { $_.GetType().GetProperty('Id', $instance).GetValue($_) })
if (($ids -join ',') -ne 'ollama-windows,ollama-wsl,codex,vscode,shaderc,spirv-tools') { throw 'Plugin catalog is incomplete.' }
$shaderCommands = @($catalog | Select-Object -Last 2 | ForEach-Object { $_.GetType().GetProperty('Commands', $instance).GetValue($_) })
if (($shaderCommands -join ',') -ne 'glslc,spirv-as,spirv-val') { throw 'Shader plugins must use fixed commands for detection.' }
$preferencesType = $assembly.GetType('PluginPreferences', $true)
$tempDirectory = Join-Path $root ('build\plugin-test-' + [Guid]::NewGuid().ToString('N'))
$settings = Join-Path $tempDirectory 'plugins-v1.json'
$ctor = $preferencesType.GetConstructor($instance, $null, [type[]]@([string]), $null)
$enabled = $preferencesType.GetMethod('Enabled', $instance)
$setEnabled = $preferencesType.GetMethod('SetEnabled', $instance)
$preferences = $ctor.Invoke([string[]]@($settings))
if (-not $enabled.Invoke($preferences, [string[]]@('ollama-windows'))) { throw 'Plugin defaults should be enabled.' }
$setEnabled.Invoke($preferences, [object[]]@('ollama-windows', $false))
$reloaded = $ctor.Invoke([string[]]@($settings))
if ($enabled.Invoke($reloaded, [string[]]@('ollama-windows')) -or -not $enabled.Invoke($reloaded, [string[]]@('ollama-wsl'))) {
    throw 'Plugin preference was not persisted or affected the other Ollama backend.'
}
$modelNames = @('a:cloud','b-cloud','local')
$models = [Array]::CreateInstance([Collections.Generic.Dictionary[string,object]], $modelNames.Length)
$index = 0
foreach ($name in $modelNames) {
    $model = [Collections.Generic.Dictionary[string,object]]::new()
    $model.Add('name', $name)
    $model.Add('digest', 'fixture')
    $model.Add('size', 50)
    $models.SetValue($model.PSObject.BaseObject, $index)
    $index++
}
if ($pluginType.GetMethod('LoadedLocalModel', $static).Invoke($null, [object[]]@(,($models.PSObject.BaseObject))) -ne 'local') {
    throw 'Native Ollama selection must use a loaded local model.'
}
'Plugin catalog, persisted preferences, and loaded local model selection passed.'
