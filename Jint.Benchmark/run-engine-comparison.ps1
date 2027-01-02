<#
.SYNOPSIS
    Runs the engine comparison with Jint from this checkout and Jint from the 4.x branch in one table.

.DESCRIPTION
    Both Jint lines make an assembly named Jint with the same strong name, so one process cannot hold
    both. This script builds the 4.x checkout as Jint4x.dll and passes its path to Jint.Benchmark,
    which then has the Jint4x lanes. Every engine is measured in the same session, which is what makes
    the rows comparable.

    The results go to BenchmarkDotNet.Artifacts, with the commits of both lines beside them.
    collect-engine-comparison.ps1 collects them in one file, and write-engine-comparison.ps1 turns that into the tables of
    README.md and the page of the site.

    Without this script, 'dotnet run' measures the same engines except 4.x.

.PARAMETER Jint4xRoot
    A checkout of the 4.x branch:
    git worktree add --detach <path> upstream/4.x

.PARAMETER Framework
    The target framework of the benchmark project. Default net11.0. An engine without a build for it,
    Jint 4.x among them, runs its newest one.

.PARAMETER Artifacts
    The folder of the results.

.PARAMETER Arguments
    What to pass to the benchmark project. Default: --allCategories EngineComparison.
    Unless they name a job, a limit of 20 iterations is added: BenchmarkDotNet repeats a noisy row up to 100 times in each
    process, which makes the run take about 7 hours and says nothing about the difference between processes.
    Every row once, without measuring: --smoke-comparison [part of a row's name]

.EXAMPLE
    $env:JINT_BENCH_MODE = 'gate'; ./run-engine-comparison.ps1 -Jint4xRoot ../../jint-4.x

.EXAMPLE
    ./run-engine-comparison.ps1 -Jint4xRoot ../../jint-4.x -Arguments '--smoke-comparison', 'minimal'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Jint4xRoot,
    [string] $Framework = 'net11.0',
    [string] $Artifacts = (Join-Path $PSScriptRoot 'BenchmarkDotNet.Artifacts'),
    [string[]] $Arguments = @('--allCategories', 'EngineComparison')
)

$ErrorActionPreference = 'Stop'

function Get-Commit([string] $root) {
    $changed = git -C $root status --porcelain --untracked-files=no -- (Join-Path $root 'Jint')
    [ordered]@{
        commit  = git -C $root log -1 --format=%h
        subject = git -C $root log -1 --format=%s
        version = git -C $root describe --tags --match 'v*'
        changed = [bool] $changed
    }
}

$Jint4xRoot = (Resolve-Path $Jint4xRoot).Path
$run = [ordered]@{
    date   = Get-Date -Format 'yyyy-MM-dd'
    mode   = $env:JINT_BENCH_MODE
    jint   = Get-Commit (Split-Path $PSScriptRoot)
    jint4x = Get-Commit $Jint4xRoot
}
Write-Host "// Jint     : $($run.jint.commit) $($run.jint.subject)"
Write-Host "// Jint 4.x : $($run.jint4x.commit) $($run.jint4x.subject)"

dotnet build (Join-Path $Jint4xRoot 'Jint/Jint.csproj') -c Release -f net10.0 -p:AssemblyName=Jint4x
if ($LASTEXITCODE -ne 0) { throw 'The build of Jint 4.x failed.' }

$previous = $env:Jint4xAssembly
$env:Jint4xAssembly = Join-Path $Jint4xRoot 'artifacts/bin/Jint/release_net10.0/Jint4x.dll'
Push-Location $PSScriptRoot
try {
    if ($Arguments[0] -notin '--smoke-comparison', '--list-cases') {
        $Arguments += '--artifacts', $Artifacts
        $null = New-Item -ItemType Directory -Force $Artifacts
        $run | ConvertTo-Json | Set-Content (Join-Path $Artifacts 'comparison-run.json')
    }

    if ($Arguments[0] -notin '--smoke-comparison', '--list-cases' -and $Arguments -notcontains '--job') {
        $Arguments += '--minIterationCount', '10', '--maxIterationCount', '20'
    }

    dotnet run -c Release -f $Framework -- @Arguments
    exit $LASTEXITCODE
}
finally {
    Pop-Location
    $env:Jint4xAssembly = $previous
}
