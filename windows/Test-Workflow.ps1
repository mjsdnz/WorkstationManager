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
