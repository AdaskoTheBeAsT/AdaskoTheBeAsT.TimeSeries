param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]*$')][string]$Step,
    [Parameter(Mandatory)][string[]]$Filters,
    [Parameter(Mandatory)][int]$ExpectedCases,
    [switch]$Persistence,
    [switch]$SkipCrashValidation,
    [string]$PreviousSummary,
    [string]$BaselineSummary,
    [string]$AnalyzeRun
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'CheckpointSnapshot.psm1') -Force
$sourceRepo = Split-Path $PSScriptRoot
$run = if ($AnalyzeRun) { [IO.Path]::GetFullPath($AnalyzeRun) } else {
    Join-Path $sourceRepo ("BenchmarkDotNet.Artifacts/optimization/{0}/{1}" -f $Step, (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
}
$baseline = if ($BaselineSummary) { [IO.Path]::GetFullPath($BaselineSummary) } else {
    Join-Path $sourceRepo 'BenchmarkDotNet.Artifacts/optimization/01-baseline/20261004-161100/summary.json'
}
if (-not $AnalyzeRun) { New-Item -ItemType Directory -Path $run | Out-Null }
$previousLocation = Get-Location
$previousDiagnostics = $env:ATBT_BASELINE_DIAGNOSTICS
$snapshot = $null
$dependencies = $null
Write-Output "Checkpoint: $run"

function Set-Phase([string]$Phase) {
    [ordered]@{ phase = $Phase; updated = (Get-Date).ToString('o') } |
        ConvertTo-Json | Set-Content (Join-Path $run 'status.json')
    Write-Output "$((Get-Date).ToString('o')) $Phase"
}

function Invoke-Logged([string]$Name, [string[]]$Arguments) {
    Assert-CheckpointSnapshot $snapshot
    if ($null -ne $dependencies) { Assert-CheckpointDependencies $snapshot $dependencies }
    Set-Phase $Name
    Save-SystemSample "$Name-before"
    [ordered]@{ executable = 'dotnet'; arguments = $Arguments } |
        ConvertTo-Json -Compress | Add-Content (Join-Path $run 'commands.jsonl')
    & dotnet @Arguments *> (Join-Path $run "$Name.log")
    $code = $LASTEXITCODE
    Save-SystemSample "$Name-after"
    if ($code -ne 0) { throw "$Name failed with exit code $code. See $Name.log." }
    Assert-CheckpointSnapshot $snapshot
    if ($null -ne $dependencies) { Assert-CheckpointDependencies $snapshot $dependencies }
}

function Save-SystemSample([string]$Phase) {
    $sample = [ordered]@{
        phase = $Phase
        timestamp = (Get-Date).ToString('o')
        mode = 'phase-boundary cumulative counters, not continuous peak monitoring'
        processes = @(Get-Process | ForEach-Object {
            try {
                [ordered]@{ id = $_.Id; name = $_.ProcessName; cpuSeconds = $_.CPU; workingSetBytes = $_.WorkingSet64 }
            } catch { $null }
        })
    }
    try {
        $sample.ioCounters = @(Get-CimInstance Win32_PerfRawData_PerfProc_Process |
            Select-Object IDProcess, Name, IOReadBytesPersec, IOWriteBytesPersec, Timestamp_Sys100NS)
        $sample.cpu = @(Get-CimInstance Win32_Processor | Select-Object Name, LoadPercentage, CurrentClockSpeed, MaxClockSpeed)
    } catch {
        $sample.counterStatus = 'CIM CPU/I/O counters unavailable'
    }
    $sample | ConvertTo-Json -Depth 6 -Compress | Add-Content -LiteralPath (Join-Path $run 'system-samples.jsonl')
}

function Read-SummaryMap([string]$Path) {
    $map = @{}
    foreach ($row in (Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json)) {
        $map["$($row.Type)|$($row.Method)|$($row.Parameters)"] = $row
    }
    return $map
}

try {
    $baselineMap = Read-SummaryMap $baseline
    $previousMap = if ($PreviousSummary) { Read-SummaryMap $PreviousSummary } else { $baselineMap }
    if (-not $AnalyzeRun) {
        Set-Phase 'metadata'
        dotnet --info *> (Join-Path $run 'dotnet-info.txt')
        powercfg /getactivescheme *> (Join-Path $run 'power-plan.txt')
        $safeDirectory = $sourceRepo.Replace('\', '/')
        git -C $sourceRepo -c "safe.directory=$safeDirectory" rev-parse HEAD |
            Set-Content (Join-Path $run 'source-revision.txt')
        $workspace = Join-Path ([IO.Path]::GetTempPath()) ('AtbtCheckpoint-' + [Guid]::NewGuid().ToString('N'))
        $snapshot = New-CheckpointSnapshot $sourceRepo $workspace $run
        Set-Location $snapshot.Root
        $perf = Join-Path $snapshot.Root 'test/performance/AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests/AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests.csproj'
        $unit = Join-Path $snapshot.Root 'test/unit/AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests/AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.csproj'
        $integration = Join-Path $snapshot.Root 'test/integ/AdaskoTheBeAsT.TimeSeries.Serialization.IntegrationTests/AdaskoTheBeAsT.TimeSeries.Serialization.IntegrationTests.csproj'
        $solution = Join-Path $snapshot.Root 'AdaskoTheBeAsT.TimeSeries.sln'
        Invoke-Logged 'restore' @('restore', $solution, '-p:RestorePackagesWithLockFile=true', '--verbosity', 'minimal')
        $dependencies = @(Save-CheckpointDependencies $snapshot)
        Invoke-Logged 'unit' @('test', '--project', $unit, '-c', 'Release', '-p:RestoreLockedMode=true', '--verbosity', 'minimal')
        if ($Persistence) {
            Invoke-Logged 'integration' @('test', '--project', $integration, '-c', 'Release', '-p:RestoreLockedMode=true', '--verbosity', 'minimal')
        }
        Invoke-Logged 'build' @('build', $perf, '-c', 'Release', '-p:RestoreLockedMode=true', '--verbosity', 'minimal')
        Invoke-Logged 'lifecycle' @('run', '-c', 'Release', '--no-build', '--no-restore', '--project', $perf, '--', '--validate-baseline')
        if ($Persistence -and -not $SkipCrashValidation) {
            Invoke-Logged 'crashes' @('run', '-c', 'Release', '--no-build', '--no-restore', '--project', $perf, '--', '--validate-crashes')
        }
        $selection = @('--anyCategories', 'Baseline', '--filter') + $Filters
        Invoke-Logged 'discovery' (@('run', '-c', 'Release', '--no-build', '--no-restore', '--project', $perf, '--', '--list', 'flat') + $selection)
        foreach ($mode in @('quick', 'full')) {
            $env:ATBT_BASELINE_DIAGNOSTICS = Join-Path $run "$mode/worker-allocations"
            $job = if ($mode -eq 'quick') { '--quick' } else { '--baseline' }
            Invoke-Logged $mode (@('run', '-c', 'Release', '--no-build', '--no-restore', '--project', $perf, '--', $job) +
                $selection + @('--artifacts', (Join-Path $run $mode)))
            $log = [IO.File]::ReadAllText((Join-Path $run "$mode.log"))
            if ($log -notmatch "Global total time:.*executed benchmarks: $ExpectedCases\b" -or
                $log -match 'Benchmarks with issues:|has exited with code [1-9]|Generate Exception|Build Error') {
                throw "$mode report completeness check failed."
            }
        }
    } else {
        $saved = Get-Content -LiteralPath (Join-Path $run 'snapshot.json') -Raw | ConvertFrom-Json
        $snapshot = [pscustomobject]@{
            Root = $saved.workspace
            Manifest = @(Get-Content -LiteralPath (Join-Path $run 'source-manifest.json') -Raw | ConvertFrom-Json)
            RecordDirectory = $run
        }
        $dependencies = @(Get-Content -LiteralPath (Join-Path $run 'dependencies.json') -Raw | ConvertFrom-Json)
        Assert-CheckpointSnapshot $snapshot
        Assert-CheckpointDependencies $snapshot $dependencies
        foreach ($mode in @('quick', 'full')) {
            $log = [IO.File]::ReadAllText((Join-Path $run "$mode.log"))
            if ($log -notmatch "Global total time:.*executed benchmarks: $ExpectedCases\b" -or
                $log -match 'Benchmarks with issues:|has exited with code [1-9]|Generate Exception|Build Error') {
                throw "$mode report completeness check failed."
            }
        }
    }
    Set-Phase 'analysis'
    $rows = @(
        foreach ($report in Get-ChildItem -LiteralPath (Join-Path $run 'full/results') -Filter '*-report-full.json') {
            $data = Get-Content -LiteralPath $report.FullName -Raw | ConvertFrom-Json
            foreach ($benchmark in $data.Benchmarks) {
                $stats = $benchmark.Statistics
                $actual = @($benchmark.Measurements | Where-Object {
                    $_.IterationMode -eq 'Workload' -and $_.IterationStage -eq 'Actual'
                })
                if (-not $stats -or $stats.Mean -le 0 -or $actual.Count -ne 15 -or
                    $benchmark.DisplayInfo -notmatch 'DOTNET_TieredCompilation=0') {
                    throw "Invalid full measurements: $($benchmark.FullName)."
                }
                $key = "$($benchmark.Type)|$($benchmark.Method)|$($benchmark.Parameters)"
                $before = $baselineMap[$key]
                $previous = $previousMap[$key]
                [pscustomobject][ordered]@{
                    Type = $benchmark.Type
                    Method = $benchmark.Method
                    Parameters = $benchmark.Parameters
                    MeanNanoseconds = $stats.Mean
                    ErrorNanoseconds = $stats.ConfidenceInterval.Margin
                    ErrorPercent = 100 * $stats.ConfidenceInterval.Margin / $stats.Mean
                    AcceptedSamples = $stats.N
                    AllocatedBytesPerUnit = $benchmark.Memory.BytesAllocatedPerOperation
                    Gen0Per1000Units = 1000 * $benchmark.Memory.Gen0Collections / $benchmark.Memory.TotalOperations
                    Gen1Per1000Units = 1000 * $benchmark.Memory.Gen1Collections / $benchmark.Memory.TotalOperations
                    Gen2Per1000Units = 1000 * $benchmark.Memory.Gen2Collections / $benchmark.Memory.TotalOperations
                    UnitsPerSecond = 1e9 / $stats.Mean
                    BaselineMeanNanoseconds = $before.MeanNanoseconds
                    BaselineErrorNanoseconds = $before.ErrorNanoseconds
                    LatencyChangePercent = if ($before) { 100 * ($stats.Mean / $before.MeanNanoseconds - 1) } else { $null }
                    AllocationChangeBytes = if ($before) { $benchmark.Memory.BytesAllocatedPerOperation - $before.AllocatedBytesPerUnit } else { $null }
                    PreviousLatencyChangePercent = if ($previous) { 100 * ($stats.Mean / $previous.MeanNanoseconds - 1) } else { $null }
                }
            }
        }
    )
    if ($rows.Count -ne $ExpectedCases) { throw "Expected $ExpectedCases JSON cases, got $($rows.Count)." }
    $rows | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $run 'summary.json')
    $rows | Export-Csv -LiteralPath (Join-Path $run 'summary.csv') -NoTypeInformation
    $rows | Where-Object { $_.LatencyChangePercent -gt 5 -or $_.PreviousLatencyChangePercent -gt 5 } |
        Export-Csv -LiteralPath (Join-Path $run 'regression-candidates.csv') -NoTypeInformation
    Set-Phase 'measured'
    $rows | Select-Object Type, Method, Parameters, LatencyChangePercent, AllocationChangeBytes, ErrorPercent |
        Format-Table -AutoSize
    Write-Output 'Inspect uncertainty and repeat regression candidates before accepting this checkpoint.'
} catch {
    Set-Phase 'failed'
    $_ | Out-String | Set-Content (Join-Path $run 'failure.txt')
    throw
} finally {
    Set-Location $previousLocation
    $env:ATBT_BASELINE_DIAGNOSTICS = $previousDiagnostics
}
