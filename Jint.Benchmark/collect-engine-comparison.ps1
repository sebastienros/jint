<#
.SYNOPSIS
    Collects the measurements of run-engine-comparison.ps1, and of run-aot-comparison.ps1 if it ran, in one file.

.DESCRIPTION
    The file holds what was measured and nothing about how it is shown: one line for each engine and script, with every
    measured value, and what it was measured on. write-engine-comparison.ps1 makes the tables and the page of the site from it,
    so a new layout needs no new run.

    The measurements of a gate run go to engine-comparison-results.json beside this script, which belongs into the
    repository. Those of a practice run stay in the folder of the run.

    Fields of a result:
      group, script, engine   what ran. The groups are in write-engine-comparison.ps1
      unit                    ns or bytes
      median ... max          over all values
      allocated, gc           managed bytes of one operation, and collections of generation 0, 1 and 2 in 1,000 operations
      values                  one list for each process, in the order of the measurements, without the outliers that
                              BenchmarkDotNet removes

.PARAMETER Artifacts
    The folder that run-engine-comparison.ps1 wrote.
#>
[CmdletBinding()]
param([string] $Artifacts = (Join-Path $PSScriptRoot 'BenchmarkDotNet.Artifacts'))

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$groups = [ordered]@{
    scripts = 'EngineComparisonBenchmark'
    first   = 'EngineComparisonFirstRunBenchmark'
    interop = 'EngineComparisonInteropBenchmark'
    calls   = 'EngineComparisonHostCallBenchmark'
}

# Five digits are far more than a measurement has, and keep the file small.
function Get-Rounded([double] $value) {
    if ($value -eq 0) { return 0 }
    $digits = 4 - [int][Math]::Floor([Math]::Log10([Math]::Abs($value)))
    if ($digits -ge 0) { [Math]::Round($value, [Math]::Min($digits, 15)) } else { $unit = [Math]::Pow(10, -$digits); [long]([Math]::Round($value / $unit) * $unit) }
}

function Get-Quantile([double[]] $sorted, [double] $part) {
    $position = ($sorted.Count - 1) * $part
    $low = [int][Math]::Floor($position)
    $high = [Math]::Min($low + 1, $sorted.Count - 1)
    $sorted[$low] + ($sorted[$high] - $sorted[$low]) * ($position - $low)
}

# $values holds one list for each process.
function New-Result([string] $group, [string] $script, [string] $engine, [string] $unit, [object[]] $values) {
    [double[]] $sorted = $values | ForEach-Object { $_ } | Sort-Object
    $mean = ($sorted | Measure-Object -Average).Average
    $squares = ($sorted | ForEach-Object { ($_ - $mean) * ($_ - $mean) } | Measure-Object -Sum).Sum
    [ordered]@{
        group = $group; script = $script; engine = $engine; unit = $unit
        median = Get-Rounded (Get-Quantile $sorted 0.5); mean = Get-Rounded $mean
        deviation = Get-Rounded ([Math]::Sqrt($squares / [Math]::Max(1, $sorted.Count - 1)))
        min = Get-Rounded $sorted[0]; q1 = Get-Rounded (Get-Quantile $sorted 0.25); q3 = Get-Rounded (Get-Quantile $sorted 0.75); max = Get-Rounded $sorted[-1]
        values = @($values | ForEach-Object { , @($_ | ForEach-Object { Get-Rounded $_ }) })
    }
}

$run = Get-Content (Join-Path $Artifacts 'comparison-run.json') -Raw | ConvertFrom-Json
$machine = $null
$results = @(
    foreach ($group in $groups.Keys) {
        $report = Get-Content (Join-Path $Artifacts "results/Jint.Benchmark.$($groups[$group])-report-full.json") -Raw | ConvertFrom-Json
        $machine = $report.HostEnvironmentInfo
        foreach ($benchmark in $report.Benchmarks) {
            if ($null -eq $benchmark.Statistics) { continue }
            $values = @($benchmark.Measurements | Where-Object { $_.IterationMode -eq 'Workload' -and $_.IterationStage -eq 'Result' } |
                    Group-Object LaunchIndex | Sort-Object { [int] $_.Name } | ForEach-Object { , @($_.Group | ForEach-Object { $_.Nanoseconds / $_.Operations }) })
            $result = New-Result $group ($benchmark.Parameters -replace '^FileName=', '') $benchmark.Method 'ns' $values
            if ([Math]::Abs($result.median / $benchmark.Statistics.Median - 1) -gt 0.001) { throw "The values of $($benchmark.FullName) do not give the median of BenchmarkDotNet." }

            $memory = $benchmark.Memory
            $result.Insert(11, 'allocated', $memory.BytesAllocatedPerOperation)
            $result.Insert(12, 'gc', @($memory.Gen0Collections, $memory.Gen1Collections, $memory.Gen2Collections | ForEach-Object { Get-Rounded (1000 * $_ / $memory.TotalOperations) }))
            $result
        }
    }
)

$aotFile = Join-Path $Artifacts 'native-aot.json'
$aot = if (Test-Path $aotFile) { Get-Content $aotFile -Raw | ConvertFrom-Json }
if ($aot) {
    $results += foreach ($result in $aot.results) {
        # Each start is a process of its own, and so is each round.
        New-Result $result.group $result.script $result.engine $result.unit @($result.values | ForEach-Object { , @($_) })
    }
}

# ---- write, one result on a line, so that a change of one row is a change of one line

[xml] $packages = Get-Content (Join-Path (Split-Path $PSScriptRoot) 'Directory.Packages.props')
$versions = [ordered]@{}
foreach ($package in 'NiL.JS', 'Okojo', 'YantraJS.Core', 'Microsoft.ClearScript.V8') {
    $versions[$package] = $packages.SelectSingleNode("//PackageVersion[@Include='$package']").Version
}

$head = [ordered]@{
    date = $run.date; mode = $run.mode; jint = $run.jint; jint4x = $run.jint4x; packages = $versions
    machine = [ordered]@{ processor = $machine.ProcessorName; cores = $machine.PhysicalCoreCount; threads = $machine.LogicalCoreCount; architecture = $machine.Architecture; system = $machine.OsVersion }
    runtime = $machine.RuntimeVersion; sdk = $machine.DotNetCliVersion; benchmarkDotNet = $machine.BenchmarkDotNetVersion
    nativeAot = if ($aot) { [ordered]@{ date = $aot.date; mode = $aot.mode; seconds = $aot.seconds; rounds = $aot.rounds; starts = $aot.starts } } else { $null }
}
$lines = @('{') + @($head.Keys | ForEach-Object { "  `"$_`": $(ConvertTo-Json $head[$_] -Compress -Depth 5)," }) + '  "results": ['
$lines += (@($results | ForEach-Object { "    $(ConvertTo-Json $_ -Compress -Depth 5)" }) -join ",`n")
$lines += '  ]', '}'

$practice = $run.mode -ne 'gate' -or ($aot -and $aot.mode -ne 'gate')
$file = Join-Path $(if ($practice) { (Resolve-Path $Artifacts).Path } else { $PSScriptRoot }) 'engine-comparison-results.json'
[IO.File]::WriteAllText($file, ($lines -join "`n") + "`n")
Write-Host "Wrote $($results.Count) results to $file$(if ($practice) { ', which are those of a practice run' })"
