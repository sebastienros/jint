<#
.SYNOPSIS
    Shows the results that collect-engine-comparison.ps1 collected: writes them into the site and into the two README files.

.DESCRIPTION
    Reads engine-comparison-results.json and writes
      docs/_data/comparison.json        everything the page of the site shows, its sentences included
      Jint.Benchmark/README.md          the tables between the comparison comments
      README.md                         the findings between the comparison comments

    It measures nothing, so run it again after each change of the texts, the groups or the layout.
    It fails when a row is missing that comparison-deviations.json does not explain.

.PARAMETER Results
    The file with the results. Name the one of a practice run for a look at the page.

.PARAMETER SiteOnly
    Leaves the README files alone. Needed for the results of a practice run.
#>
[CmdletBinding()]
param(
    [string] $Results = (Join-Path $PSScriptRoot 'engine-comparison-results.json'),
    [switch] $SiteOnly
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
[Threading.Thread]::CurrentThread.CurrentCulture = [Globalization.CultureInfo]::InvariantCulture
$root = Split-Path $PSScriptRoot

# Two processes that run the same code can differ by about 10% (measure-paired.ps1 has the measurement), so
# a smaller difference counts as none.
$same = 1.1

# `managed` engines report all their memory. That of V8 is native, and BenchmarkDotNet does not see it.
$engines = @(
    @{ id = 'Jint'; name = 'Jint 5'; kind = 'jint'; managed = $true }
    @{ id = 'Jint4x'; name = 'Jint 4.x'; kind = 'jint4x'; managed = $true }
    @{ id = 'NilJS'; name = 'NiL.JS'; kind = 'other'; managed = $true }
    @{ id = 'Okojo'; name = 'Okojo'; kind = 'other'; managed = $true }
    @{ id = 'YantraJS'; name = 'YantraJS'; kind = 'other'; managed = $true }
    @{ id = 'ClearScript'; name = 'V8'; kind = 'native'; managed = $false }
    @{ id = 'ClearScript_FastProxy'; name = 'V8 FastProxy'; kind = 'native'; managed = $false }
)

$groups = @(
    @{
        id = 'scripts'; title = 'Scripts'
        text = 'A new engine runs the script each time, from the form that the engine can keep between runs: a prepared script, bytecode or compiled code.'
        scripts = @(
            @{ id = 'minimal'; title = 'Minimal script'; text = 'One addition. What it costs to create an engine.' }
            @{ id = 'evaluation-modern'; title = 'Small script'; text = 'An object, a comparison and a recursive function. The size of a rule or a template expression.' }
            @{ id = 'dromaeo-core-eval-modern'; title = 'eval'; text = 'Code from strings with `eval` and `new Function`.' }
            @{ id = 'modern-language'; title = 'Modern JavaScript'; text = 'Classes, generators, destructuring, spread, `Map` and `Set`.' }
            @{ id = 'linq-queries'; title = 'Queries'; text = 'Loads linq.js and runs queries: many small functions that call each other.' }
            @{ id = 'json-parse-modern'; title = 'JSON'; text = 'Parses and writes 500 records, 32 times.' }
            @{ id = 'dromaeo-object-array-modern'; title = 'Arrays'; text = '`push`, `pop`, `shift`, `unshift` and `splice`.' }
            @{ id = 'dromaeo-object-string-modern'; title = 'Strings'; text = 'Concatenation, `split`, `slice`, `indexOf` and comparison.' }
            @{ id = 'dromaeo-object-regexp-modern'; title = 'Regular expressions'; text = '`match`, `test`, `replace` and `split` on long strings.' }
            @{ id = 'dromaeo-string-base64-modern'; title = 'Base64'; text = 'Encodes and decodes a string, character by character.' }
            @{ id = 'dromaeo-3d-cube-modern'; title = '3D cube'; text = 'Rotates a cube: arithmetic on small arrays.' }
            @{ id = 'stopwatch-modern'; title = 'Long loop'; text = '391,000 iterations with method calls and dates.' }
        )
    }
    @{
        id = 'first'; title = 'The first run'
        text = 'The same with nothing kept: the engine reads and compiles the source each time.'
        scripts = @(
            @{ id = 'minimal'; title = 'Minimal script'; text = 'One addition.' }
            @{ id = 'evaluation-modern'; title = 'Small script'; text = 'An object, a comparison and a recursive function.' }
            @{ id = 'linq-js'; title = 'Load a library'; text = 'The 34 KB of linq.js, which define functions and run few of them.' }
        )
    }
    @{
        id = 'interop'; title = 'Scripts that use .NET objects'
        text = 'A script works with an object of the host in a loop.'
        scripts = @(
            @{ id = 'interop-method-calls'; title = 'Method calls'; text = '10,000 calls of a method with two numbers.' }
            @{ id = 'interop-property-access'; title = 'Properties'; text = '10,000 writes and reads of a property.' }
            @{ id = 'interop-string-passing'; title = 'Strings'; text = '2,000 calls that pass two strings and return one.' }
            @{ id = 'interop-collection-traversal'; title = 'Array'; text = '10,000 reads from an `int[]` of the host.' }
        )
    }
    @{
        id = 'calls'; title = '.NET calls a function'
        text = 'One engine lives as long as the application, and .NET calls a JavaScript function on it. The time is for one call.'
        scripts = @(
            @{ id = 'call-rule'; title = 'A rule'; text = 'Three arguments and a number as the result.' }
            @{ id = 'call-json'; title = 'JSON in, JSON out'; text = 'Parses an order and returns its summary.' }
        )
    }
)

# Only when run-aot-comparison.ps1 ran.
$aotGroups = @(
    @{
        id = 'aot-start'; title = 'Native AOT: start and size'
        text = 'A program that has one engine and runs the small script once, as a command-line tool does. The time is from the start of the process to its end.'
        scripts = @(
            @{ id = 'start-aot'; title = 'Start as Native AOT'; text = 'The program is machine code.' }
            @{ id = 'start-jit'; title = 'Start on .NET'; text = 'The same program, compiled while it runs.' }
            @{ id = 'size'; title = 'Size of the Native AOT program'; text = 'With the native library of V8, and without symbols.' }
        )
    }
    @{
        id = 'aot-speed'; title = 'Native AOT: speed'
        text = 'The same scripts as above. Each runs in a Native AOT program.'
        scripts = @($groups[0].scripts | Where-Object { $_.id -in 'evaluation-modern', 'modern-language', 'linq-queries', 'json-parse-modern', 'dromaeo-3d-cube-modern' })
    }
)

function Format-Number([double] $value) {
    if ($value -ge 100) { $value.ToString('#,0') } elseif ($value -ge 10) { $value.ToString('0.#') } else { $value.ToString('0.##') }
}

function Format-Time([double] $ns) {
    if ($ns -ge 1e6) { "$(Format-Number ($ns / 1e6)) ms" } elseif ($ns -ge 1e3) { "$(Format-Number ($ns / 1e3)) µs" } else { "$(Format-Number $ns) ns" }
}

function Format-Size([double] $bytes) {
    if ($bytes -ge 1MB) { "$(Format-Number ($bytes / 1MB)) MB" } elseif ($bytes -ge 1KB) { "$(Format-Number ($bytes / 1KB)) KB" } else { "$(Format-Number $bytes) B" }
}

function Format-Ratio([double] $ratio) { $ratio.ToString($(if ($ratio -ge 10) { '#,0' } else { '0.0' })) }

# How another engine compares with Jint 5. The tone is the color of the cell; the text says the same.
function Compare-WithJint([double] $ratio, [string] $unit) {
    $more, $less = if ($unit -eq 'bytes') { 'larger', 'smaller' } else { 'slower', 'faster' }
    if ($ratio -ge $same) {
        $tone = if ($ratio -ge 10) { 'ahead-3' } elseif ($ratio -ge 2) { 'ahead-2' } else { 'ahead-1' }
        return @{ text = "$(Format-Ratio $ratio)× $more"; tone = $tone }
    }
    if ($ratio -le 1 / $same) {
        $tone = if ($ratio -le 0.1) { 'behind-3' } elseif ($ratio -le 0.5) { 'behind-2' } else { 'behind-1' }
        return @{ text = "$(Format-Ratio (1 / $ratio))× $less"; tone = $tone }
    }
    @{ text = 'about the same'; tone = 'same' }
}

function Get-Median([double[]] $values) {
    $sorted = @($values | Sort-Object)
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { $sorted[$middle] } else { ($sorted[$middle - 1] + $sorted[$middle]) / 2 }
}

# ---- read

$deviations = @(Get-Content (Join-Path $PSScriptRoot 'comparison-deviations.json') -Raw | ConvertFrom-Json)
$run = Get-Content $Results -Raw | ConvertFrom-Json
$measured = @{}
foreach ($result in $run.results) { $measured["$($result.group)|$($result.script)|$($result.engine)"] = $result }

$notAot = @($deviations | Where-Object { $_.script -eq 'native-aot' })
foreach ($entry in $notAot) {
    if (@($run.results | Where-Object { $_.engine -eq $entry.engine -and $_.group -eq 'aot-speed' }).Count -eq $aotGroups[1].scripts.Count) {
        throw "$($entry.engine) works as Native AOT now, so its entry in comparison-deviations.json is out of date."
    }
}

# ---- compare

$missing = @()
$outGroups = foreach ($group in $groups + $(if ($run.nativeAot) { $aotGroups } else { @() })) {
    $left = if ($group -in $aotGroups) { $notAot.engine } else { @() }
    $present = @($engines | Where-Object { $id = $_.id; $id -notin $left -and $measured.Keys -like "$($group.id)|*|$id" })
    $outScripts = foreach ($script in $group.scripts) {
        $jint = $measured["$($group.id)|$($script.id)|Jint"]
        if ($null -eq $jint) { throw "No result of Jint for $($script.id)." }

        $rows = @()
        $notes = @()
        foreach ($engine in $present) {
            $deviation = $deviations | Where-Object { $_.engine -eq $engine.id -and $_.script -eq $script.id }
            $result = $measured["$($group.id)|$($script.id)|$($engine.id)"]
            if ($null -eq $result) {
                if ($null -eq $deviation -or $null -ne $deviation.result) { $missing += "$($group.id) $($script.id) $($engine.id)"; continue }
                $notes += "$($engine.name) cannot run this script: $($deviation.reason)."
                $rows += [ordered]@{ engine = $engine.id; name = $engine.name; kind = $engine.kind; managed = $engine.managed; time = $null; comparison = 'cannot run'; tone = 'none'; wrong = $false }
                continue
            }

            $wrong = $null -ne $deviation
            $allocated = if ($result.PSObject.Properties['allocated']) { $result.allocated }
            if ($wrong) { $notes += "* $($engine.name) gets a wrong result: $($deviation.reason)." }
            $comparison = if ($engine.id -eq 'Jint') { @{ text = ''; tone = 'jint' } } else { Compare-WithJint ($result.median / $jint.median) $result.unit }
            $rows += [ordered]@{
                engine = $engine.id; name = $engine.name; kind = $engine.kind; managed = $engine.managed
                ns = $result.median; time = if ($result.unit -eq 'bytes') { Format-Size $result.median } else { Format-Time $result.median }
                deviation = if ($result.unit -eq 'bytes') { $null } else { Format-Time $result.deviation }
                bytes = $allocated; allocated = if ($engine.managed -and $null -ne $allocated) { Format-Size $allocated } else { $null }
                comparison = $comparison.text; tone = $comparison.tone; wrong = $wrong
            }
        }

        # The bars are linear and as long as the time. The slowest engine fills the row.
        $slowest = ($rows | Where-Object { $_.time } | ForEach-Object { $_.ns } | Measure-Object -Maximum).Maximum
        foreach ($row in $rows) { if ($row.time) { $row.width = [Math]::Round([Math]::Max(0.4, 100 * $row.ns / $slowest), 1) } }
        [ordered]@{
            id = $script.id; title = $script.title; text = $script.text; notes = $notes
            engines = $rows
            bars = @($rows | Where-Object { $_.time } | Sort-Object { $_.ns }) + @($rows | Where-Object { -not $_.time })
        }
    }
    [ordered]@{ id = $group.id; title = $group.title; text = $group.text; columns = @($present | ForEach-Object { $_.name }); scripts = @($outScripts) }
}
if ($missing) { throw "No result, and no reason in comparison-deviations.json:`n  $($missing -join "`n  ")" }

# ---- say it in words

# An engine with a wrong result is not the fastest at the task.
function Test-Leads($script, $engineId, [scriptblock] $among) {
    $valid = @($script.engines | Where-Object { $_.time -and -not $_.wrong } | Where-Object $among)
    $own = $valid | Where-Object { $_.engine -eq $engineId }
    $best = ($valid | ForEach-Object { $_.ns } | Measure-Object -Minimum).Minimum
    $null -ne $own -and $own.ns -lt $best * $same
}

function Get-Cell($script, $engineId) { $script.engines | Where-Object { $_.engine -eq $engineId } }

$scripts = @($outGroups[0].scripts)
$count = $scripts.Count
$others = { $_.engine -ne 'Jint4x' }
$leads = @($scripts | Where-Object { Test-Leads $_ 'Jint' $others })
$leadsManaged = @($scripts | Where-Object { Test-Leads $_ 'Jint' { $_.managed -and $_.engine -ne 'Jint4x' } })
$leadsV8 = @($scripts | Where-Object { Test-Leads $_ 'ClearScript' $others })
$memory = @($scripts | Where-Object {
        $least = ($_.engines | Where-Object { $_.time -and $_.managed -and -not $_.wrong -and $_.engine -ne 'Jint4x' } | ForEach-Object { $_.bytes } | Measure-Object -Minimum).Minimum
        (Get-Cell $_ 'Jint').bytes -le $least * 1.01 })
$toOld = @($scripts | ForEach-Object { (Get-Cell $_ 'Jint').ns / (Get-Cell $_ 'Jint4x').ns })
$faster = @($toOld | Where-Object { $_ -le 1 / $same }).Count
$slower = @($toOld | Where-Object { $_ -ge $same }).Count
$change = [Math]::Round(100 * ((Get-Median $toOld) - 1))
$interop = @($outGroups | Where-Object { $_.id -eq 'interop' })[0].scripts
$v8Interop = @($interop | ForEach-Object { (Get-Cell $_ 'ClearScript').ns / (Get-Cell $_ 'Jint').ns } | Sort-Object)
$rule = @($outGroups | Where-Object { $_.id -eq 'calls' })[0].scripts[0]
$minimal = $scripts | Where-Object { $_.id -eq 'minimal' }
$titles = { param($list) ($list | ForEach-Object { $_.title }) -join ', ' }

$findings = @(
    "**All engines:** Jint 5 is the fastest, or within 10% of it, in $($leads.Count) of $count scripts$(if ($leads) { ": $(& $titles $leads)" }). V8 is in $($leadsV8.Count)$(if ($leadsV8) { ": $(& $titles $leadsV8)" })."
    "**Engines without native code:** Jint 5 is the fastest, or within 10% of it, in $($leadsManaged.Count) of $count, and allocates the least memory in $($memory.Count)."
    "**Jint 5 and 4.x:** Jint 5 is faster in $faster of $count scripts, slower in $slower and about the same in $($count - $faster - $slower)."
    "**Scripts that use .NET objects:** V8 takes $(Format-Ratio $v8Interop[0]) to $(Format-Ratio $v8Interop[-1]) times as long as Jint 5, because each access crosses into native code."
)
$tiles = @(
    [ordered]@{ value = (Get-Cell $minimal 'Jint').time; label = 'to create an engine and run a minimal script'; detail = "V8: $((Get-Cell $minimal 'ClearScript').time)" }
    [ordered]@{ value = "$($leadsManaged.Count) of $count"; label = 'scripts where no engine without native code is clearly faster'; detail = "With V8: $($leads.Count) of $count" }
    [ordered]@{ value = "$(if ($change -gt 0) { '+' } elseif ($change -lt 0) { '−' })$([Math]::Abs($change))%"; label = 'time of Jint 5 against 4.x, median of the scripts'; detail = "Faster in $faster, slower in $slower" }
    [ordered]@{ value = (Get-Cell $rule 'Jint').time; label = 'for .NET to call a JavaScript rule'; detail = "V8: $((Get-Cell $rule 'ClearScript').time)" }
)

# ---- write

$data = [ordered]@{
    practice = $run.mode -ne 'gate' -or ($run.nativeAot -and $run.nativeAot.mode -ne 'gate')
    aot = if ($run.nativeAot) { [ordered]@{ missing = @($notAot | ForEach-Object { $entry = $_; "$(($engines | Where-Object { $_.id -eq $entry.engine }).name): $($entry.reason)." }) } } else { $null }
    date = ([datetime] $run.date).ToString('MMMM d, yyyy')
    machine = (($run.machine.processor, $run.machine.system, $run.runtime) -replace '\s*\(.*$', '') -join ', '
    tool = "BenchmarkDotNet $($run.benchmarkDotNet -replace '\+.*$', ''), $(if ($run.mode -eq 'gate') { 'three processes for each row' } else { 'practice run' })"
    jint = [ordered]@{ name = 'Jint 5'; commit = $run.jint.commit }
    jint4x = [ordered]@{ name = 'Jint 4.x'; commit = $run.jint4x.commit; version = $run.jint4x.version -replace '^v([\d.]+)-(\d+)-.*$', '$2 commits after $1' -replace '^v', '' }
    versions = [ordered]@{
        niljs = $run.packages.'NiL.JS'
        okojo = $run.packages.'Okojo'
        yantrajs = $run.packages.'YantraJS.Core'
        clearscript = $run.packages.'Microsoft.ClearScript.V8'
    }
    tiles = $tiles
    findings = $findings
    groups = @($outGroups)
}
$dataFile = Join-Path $root 'docs/_data/comparison.json'
[IO.File]::WriteAllText($dataFile, (($data | ConvertTo-Json -Depth 10) -replace "`r`n", "`n") + "`n")
Write-Host "Wrote $dataFile"
if ($SiteOnly) { return }
if ($data.practice) { throw 'These are the numbers of a practice run, which do not belong into the README files. Use -SiteOnly, or measure with JINT_BENCH_MODE=gate.' }

$lines = [Collections.Generic.List[string]]::new()
$findings | ForEach-Object { $lines.Add("* $_") }
foreach ($group in $outGroups) {
    $lines.AddRange([string[]] @('', "### $($group.title)", '', $group.text, '', "| | $($group.columns -join ' | ') |", "| --- |$(' ---: |' * $group.columns.Count)"))
    foreach ($script in $group.scripts) {
        $cells = $script.engines | ForEach-Object {
            if (-not $_.time) { '—' } else { "$($_.time)$(if ($_.wrong) { '\*' })$(if ($_.comparison) { "<br>$($_.comparison)" })" }
        }
        $lines.Add("| $($script.title) | $($cells -join ' | ') |")
    }
    $notes = @($group.scripts | ForEach-Object { $title = $_.title; $_.notes | ForEach-Object { "* $title`: $($_ -replace '^\* ', '')" } })
    if ($notes) { $lines.Add(''); $lines.AddRange([string[]] $notes) }
}
if ($run.nativeAot) { $lines.AddRange([string[]] @('', 'Not available as Native AOT:', '')); $data.aot.missing | ForEach-Object { $lines.Add("* $_") } }
$managed = @($engines | Where-Object { $_.managed })
$lines.AddRange([string[]] @('', '### Memory', '', 'What the engines without native code allocate for each script.', '', "| | $(($managed | ForEach-Object { $_.name }) -join ' | ') |", "| --- |$(' ---: |' * $managed.Count)"))
foreach ($script in $scripts) {
    $lines.Add("| $($script.title) | $((@($script.engines | Where-Object { $_.managed } | ForEach-Object { if ($_.time) { $_.allocated } else { '—' } })) -join ' | ') |")
}
$lines.AddRange([string[]] @('', '### Versions', '', "Measured on $($data.date): $($data.machine), $($data.tool).", '',
        "Jint 5 at ``$($run.jint.commit)``, Jint 4.x at ``$($run.jint4x.commit)`` ($($data.jint4x.version)), NiL.JS $($data.versions.niljs), Okojo $($data.versions.okojo), YantraJS.Core $($data.versions.yantrajs), Microsoft.ClearScript.V8 $($data.versions.clearscript).",
        '', '[`engine-comparison-results.json`](engine-comparison-results.json) has every measured value.'))

function Set-Comparison([string] $file, [string[]] $content) {
    $text = [IO.File]::ReadAllText($file)
    $newLine = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
    $pattern = '(?s)(?<=<!-- comparison -->\r?\n).*?(?=<!-- endComparison -->)'
    if ($text -notmatch $pattern) { throw "$file has no comparison comments." }
    $new = (($content -join "`n") + "`n") -replace "`n", $newLine
    [IO.File]::WriteAllText($file, [regex]::Replace($text, $pattern, [Text.RegularExpressions.MatchEvaluator] { $new }))
    Write-Host "Wrote $file"
}

Set-Comparison (Join-Path $PSScriptRoot 'README.md') $lines
Set-Comparison (Join-Path $root 'README.md') ($findings | ForEach-Object { "- $_" })
