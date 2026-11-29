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

public sealed class PackageWorkflowTestRunner<T>
{
    public readonly Queue<T> Observations = new Queue<T>();
    public readonly List<string> Calls = new List<string>();
    public T Reviewed;
    public T Executed;
    public bool Accepted;
    public int ExitCode;
    public int Inspections;
    public int Confirmations;

    public Task<T> Inspect()
    {
        Inspections++;
        if (Observations.Count == 0) throw new System.InvalidOperationException("fixture recheck failed");
        return Task.FromResult(Observations.Dequeue());
    }

    public bool Confirm(T plan) { Confirmations++; Reviewed = plan; return Accepted; }

    public Task<int> Run(T plan, string[] arguments)
    {
        Executed = plan;
        Calls.Add(string.Join(" ", arguments));
        return Task.FromResult(ExitCode);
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

$workflow = $assembly.GetType('PackageWorkflow', $true).GetMethod('Apply', $static)
$parameters = $workflow.GetParameters()
$fixture = $runner.GetType().Assembly.GetType('PackageWorkflowTestRunner`1', $true).MakeGenericType([type[]]@($type))
$pending = $type.GetMethod('ForWsl', $static).Invoke($null, [object[]]@('DebianTest', 'debian', $shaderTools.PSObject.BaseObject))
$readyTools = [Collections.Generic.Dictionary[string,bool]]::new()
foreach ($tool in $shaderTools.Keys) { $readyTools.Add($tool, $true) }
$ready = $type.GetMethod('ForWsl', $static).Invoke($null, [object[]]@('DebianTest', 'debian', $readyTools.PSObject.BaseObject))
$other = $type.GetMethod('ForWsl', $static).Invoke($null, [object[]]@('OtherDebian', 'debian', $shaderTools.PSObject.BaseObject))
$manual = $type.GetMethod('ForWsl', $static).Invoke($null, [object[]]@('UnknownTest', 'unknown', $shaderTools.PSObject.BaseObject))
$windowsPlan = $type.GetMethod('ForWindows', $static).Invoke($null, [object[]]@('WindowsTest', 'Ollama.Ollama', $false, 'winget.exe'))
if ($null -ne $type.GetProperty('Command', $instance).GetValue($manual) -or -not $type.GetProperty('HasMissing', $instance).GetValue($manual)) {
    throw 'Manual dependencies should be visible without executable commands.'
}
if ($type.GetProperty('Command', $instance).GetValue($windowsPlan) -ne 'winget install --id Ollama.Ollama --exact --source winget') {
    throw 'WinGet must use an exact package from the trusted catalog.'
}
function Check-Workflow([bool]$accepted, [int]$code, [object[]]$observations, [string]$status, [int]$calls, [int]$inspections, [bool]$recheckError = $false) {
    $runner = [Activator]::CreateInstance($fixture)
    $runner.Accepted = $accepted
    $runner.ExitCode = $code
    foreach ($observation in $observations) { $runner.Observations.Enqueue($observation) }
    $callbacks = for ($i = 1; $i -le 3; $i++) {
        [Delegate]::CreateDelegate($parameters[$i].ParameterType, $runner, @('Inspect','Confirm','Run')[$i-1])
    }
    $task = $workflow.Invoke($null, [object[]](@($pending) + $callbacks))
    $result = $task.GetAwaiter().GetResult()
    $get = $result.GetType()
    if ($get.GetProperty('Status', $instance).GetValue($result) -ne $status -or $runner.Calls.Count -ne $calls -or $runner.Inspections -ne $inspections) {
        throw "Incorrect package workflow: $status"
    }
    if ($runner.Confirmations -ne [int]($status -ne 'changed')) { throw 'Unexpected confirmation count.' }
    if ($calls -gt 0) {
        if (-not [object]::ReferenceEquals($runner.Reviewed, $runner.Executed)) { throw 'Executed plan differed from the one reviewed.' }
        $receipts = $get.GetProperty('Steps', $instance).GetValue($result)
        if ($receipts.Count -ne 2 -or $receipts[0].exit_code -ne $code -or $receipts[1].status -ne $(if ($code -eq 0) { 'ok' } else { 'skipped' })) {
            throw 'Incorrect step receipts.'
        }
        if (($null -ne $get.GetProperty('RecheckError', $instance).GetValue($result)) -ne $recheckError) { throw 'Incorrect recheck error.' }
        if (-not $recheckError -and -not [object]::ReferenceEquals($get.GetProperty('After', $instance).GetValue($result), $observations[1])) {
            throw 'Recheck result was lost.'
        }
    }
}
Check-Workflow $true 0 @($other) 'changed' 0 1
Check-Workflow $false 0 @($pending) 'cancelled' 0 1
Check-Workflow $true 0 @($pending, $ready) 'executed' 2 2
Check-Workflow $true 23 @($pending, $pending) 'executed' 1 2
Check-Workflow $true 23 @($pending) 'executed' 1 2 $true
'Plan changes, cancellation, successful execution, partial failure and failed recheck passed with a simulated runner.'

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
