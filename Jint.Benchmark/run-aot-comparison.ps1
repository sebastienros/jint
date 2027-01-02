<#
.SYNOPSIS
    Publishes each engine of the comparison as a Native AOT program of its own, and measures its size, its start and its speed.

.DESCRIPTION
    BenchmarkDotNet is not used: the size and the start belong to a program that has one engine and nothing else. The
    program is Jint.Benchmark.NativeAot. Each result comes from several processes, and the engines take turns, so
    that a disturbance of the machine does not hit one engine only.

    Writes native-aot.json into the folder of run-engine-comparison.ps1, from where collect-engine-comparison.ps1 takes it. An engine that fails is left out there, with the reason in comparison-deviations.json.

.PARAMETER Jint4xRoot
    A checkout of the 4.x branch, which run-engine-comparison.ps1 has built.

.PARAMETER Framework
    The target framework, the one of the main comparison.

.PARAMETER Artifacts
    The folder of the results.

.PARAMETER Seconds
    How long a process warms up, and then how long it measures.

.PARAMETER Rounds
    Processes for each script and engine.

.PARAMETER Starts
    Starts of each program.

.EXAMPLE
    $env:JINT_BENCH_MODE = 'gate'; ./run-aot-comparison.ps1 -Jint4xRoot ../../jint-4.x

.EXAMPLE
    ./run-aot-comparison.ps1 -Jint4xRoot ../../jint-4.x -Seconds 1 -Rounds 1 -Starts 5    # does it work?
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Jint4xRoot,
    [string] $Framework = 'net11.0',
    [string] $Artifacts = (Join-Path $PSScriptRoot 'BenchmarkDotNet.Artifacts'),
    [int] $Seconds = 3,
    [int] $Rounds = 3,
    [int] $Starts = 30
)

$ErrorActionPreference = 'Stop'
$engines = 'Jint', 'Jint4x', 'NilJS', 'Okojo', 'YantraJS', 'ClearScript'
$scripts = 'evaluation-modern', 'modern-language', 'linq-queries', 'json-parse-modern', 'dromaeo-3d-cube-modern'
$startScript = 'evaluation-modern'

$jint4x = Join-Path (Resolve-Path $Jint4xRoot) 'artifacts/bin/Jint/release_net10.0/Jint4x.dll'
if (-not (Test-Path $jint4x)) { throw "$jint4x is missing. Run run-engine-comparison.ps1 first." }
$null = New-Item -ItemType Directory -Force $Artifacts
$work = Join-Path (Resolve-Path $Artifacts) 'native-aot'
$null = New-Item -ItemType Directory -Force $work
$project = Join-Path (Split-Path $PSScriptRoot) 'Jint.Benchmark.NativeAot/Jint.Benchmark.NativeAot.csproj'
$suffix = if ($IsWindows) { '.exe' } else { '' }

function Get-Program([string] $engine, [string] $kind) { Join-Path $work "$kind/$engine/${engine}Comparison$suffix" }

# ---- build

$previous = $env:Jint4xAssembly
$path = $env:PATH
$env:Jint4xAssembly = $jint4x
if ($IsWindows) { $env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer" } # vswhere, which finds the linker
Push-Location $PSScriptRoot
try {
    dotnet run -c Release -f $Framework -- --export-comparison (Join-Path $work 'sources') @scripts
    if ($LASTEXITCODE -ne 0) { throw 'The export of the scripts failed.' }

    # The engines have output folders of their own, so they build side by side.
    $engines | ForEach-Object -ThrottleLimit 3 -Parallel {
        foreach ($kind in 'aot', 'jit') {
            $log = Join-Path $using:work "$kind-$_.log"
            dotnet publish $using:project -c Release -f $using:Framework "-p:ComparisonEngine=$_" "-p:ComparisonAot=$($kind -eq 'aot')" -o (Join-Path $using:work "$kind/$_") *> $log
            Write-Host "// $_ $kind`: $(if ($LASTEXITCODE -eq 0) { 'published' } else { "failed, see $log" })"
        }
    }
}
finally {
    Pop-Location
    $env:Jint4xAssembly = $previous
    $env:PATH = $path
}

# ---- measure

$speed = [ordered]@{}
$failed = @{}
foreach ($round in 1..$Rounds) {
    foreach ($script in $scripts) {
        foreach ($engine in $engines) {
            $key = "$script|$engine"
            if ($failed[$key]) { continue }
            $output = & (Get-Program $engine 'aot') (Join-Path $work "sources/$engine/$script.js") $Seconds 2>&1 | Out-String
            if ($LASTEXITCODE -eq 0) { $speed[$key] = @($speed[$key]) + [double] $output.Trim() | Where-Object { $_ } }
            else { $failed[$key] = $true; $speed.Remove($key); Write-Host "// $engine cannot run $script`: $(($output.Trim() -split "`n")[0])" }
        }
    }
}

$start = [ordered]@{}
foreach ($round in 1..$Starts) {
    foreach ($kind in 'aot', 'jit') {
        foreach ($engine in $engines) {
            if ($failed["$startScript|$engine"]) { continue }
            $info = [Diagnostics.ProcessStartInfo]::new((Get-Program $engine $kind), [string[]] @(Join-Path $work "sources/$engine/$startScript.js"))
            $info.UseShellExecute = $false
            $watch = [Diagnostics.Stopwatch]::StartNew()
            $process = [Diagnostics.Process]::Start($info)
            $process.WaitForExit()
            $watch.Stop()
            if ($process.ExitCode -ne 0) { throw "$engine ($kind) failed to start." }
            $start["$kind|$engine"] = @($start["$kind|$engine"]) + $watch.Elapsed.TotalNanoseconds | Where-Object { $_ }
        }
    }
}

# ---- write

$results = @(
    foreach ($key in $speed.Keys) { $script, $engine = $key -split '\|'; [ordered]@{ group = 'aot-speed'; script = $script; engine = $engine; unit = 'ns'; values = @($speed[$key]) } }
    foreach ($key in $start.Keys) { $kind, $engine = $key -split '\|'; [ordered]@{ group = 'aot-start'; script = "start-$kind"; engine = $engine; unit = 'ns'; values = @($start[$key]) } }
    foreach ($engine in $engines) {
        # Everything that has to be shipped, a native library beside the program included, without the symbols.
        $files = Get-ChildItem (Split-Path (Get-Program $engine 'aot')) -Recurse -File | Where-Object { $_.Extension -notin '.pdb', '.dbg', '.xml' }
        if ($files -and -not $failed["$startScript|$engine"]) { [ordered]@{ group = 'aot-start'; script = 'size'; engine = $engine; unit = 'bytes'; values = @(($files | Measure-Object Length -Sum).Sum) } }
    }
)
$file = Join-Path $Artifacts 'native-aot.json'
[ordered]@{ date = Get-Date -Format 'yyyy-MM-dd'; mode = $env:JINT_BENCH_MODE; seconds = $Seconds; rounds = $Rounds; starts = $Starts; results = $results } | ConvertTo-Json -Depth 4 | Set-Content $file
Write-Host "// Wrote $file"
