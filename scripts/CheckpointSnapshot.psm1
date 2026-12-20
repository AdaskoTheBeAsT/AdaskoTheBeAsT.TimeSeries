Set-StrictMode -Version Latest

function Get-CheckpointInputPaths {
    param([Parameter(Mandatory)][string]$RepositoryRoot)

    $safeDirectory = $RepositoryRoot.Replace('\', '/')
    $paths = @(& git -C $RepositoryRoot -c "safe.directory=$safeDirectory" ls-files --cached --others --exclude-standard -- . `
        ':(exclude)**/bin/**' ':(exclude)**/obj/**' ':(exclude)BenchmarkDotNet.Artifacts/**' `
        ':(exclude)**/TestResults/**' ':(exclude).vs/**')
    if ($LASTEXITCODE -ne 0) { throw 'Cannot enumerate repository inputs.' }
    $paths = @($paths | Where-Object {
        $_ -notmatch '(^|/)(bin|obj|BenchmarkDotNet.Artifacts|TestResults|\.vs)/' -and
        ($_ -match '^(src|test|scripts)/' -or $_ -notmatch '/') -and
        $_ -match '(\.(cs|csproj|props|targets|ruleset|editorconfig|globalconfig|sln|json|config|ya?ml|resx|ps1|psm1|runsettings)$|^\.editorconfig$)'
    })
    $content = Join-Path $RepositoryRoot 'Content'
    if (Test-Path -LiteralPath $content) {
        $paths += @(Get-ChildItem -LiteralPath $content -File |
            Where-Object { $_.Extension -in '.json', '.xls', '.csv' } |
            ForEach-Object { 'Content/' + $_.Name })
    }
    return @($paths | Where-Object { Test-Path -LiteralPath (Join-Path $RepositoryRoot $_) -PathType Leaf } | Sort-Object -Unique)
}

function Test-CheckpointInputPath {
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$RelativePath)

    if ([IO.Path]::IsPathRooted($RelativePath) -or $RelativePath -match '(^|[/\\])\.\.([/\\]|$)') {
        throw 'Snapshot input must be a repository-relative path.'
    }
    $file = Join-Path $Root $RelativePath
    $item = Get-Item -LiteralPath $file
    if ($item.PSIsContainer) { throw "Snapshot input is not a file: $RelativePath" }
    while ($item.FullName -ne $Root) {
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Snapshot input traverses a reparse point: $RelativePath"
        }
        $item = if ($item -is [IO.FileInfo]) { $item.Directory } else { $item.Parent }
        if ($null -eq $item) { throw 'Snapshot input escaped the repository.' }
    }
    if ($RelativePath -match '(^|/)nuget\.config$') {
        $text = [IO.File]::ReadAllText($file)
        if ($text -match '(?i)packageSourceCredentials|https?://[^/\s"]+@') {
            throw 'Do not snapshot NuGet configuration containing embedded credentials.'
        }
    }
}

function New-CheckpointSnapshot {
    param(
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [Parameter(Mandatory)][string]$WorkspaceRoot,
        [Parameter(Mandatory)][string]$RecordDirectory
    )

    $RepositoryRoot = [IO.Path]::GetFullPath($RepositoryRoot).TrimEnd([IO.Path]::DirectorySeparatorChar)
    $WorkspaceRoot = [IO.Path]::GetFullPath($WorkspaceRoot)
    if (Test-Path -LiteralPath $WorkspaceRoot) { throw 'Snapshot workspace already exists; refusing to overwrite.' }
    if ($WorkspaceRoot.StartsWith($RepositoryRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Build snapshots must be outside the live repository.'
    }
    New-Item -ItemType Directory -Path $WorkspaceRoot | Out-Null
    New-Item -ItemType Directory -Path $RecordDirectory -Force | Out-Null
    $paths = @(Get-CheckpointInputPaths $RepositoryRoot)
    $manifest = @(
        foreach ($relative in $paths) {
            Test-CheckpointInputPath $RepositoryRoot $relative
            $source = Join-Path $RepositoryRoot $relative
            $hash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
            $destination = Join-Path $WorkspaceRoot $relative
            $archive = Join-Path $RecordDirectory "source-snapshot/$relative.snapshot"
            New-Item -ItemType Directory -Path (Split-Path $destination) -Force | Out-Null
            New-Item -ItemType Directory -Path (Split-Path $archive) -Force | Out-Null
            Copy-Item -LiteralPath $source -Destination $destination
            Copy-Item -LiteralPath $destination -Destination $archive
            if ((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -ne $hash -or
                (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $hash) {
                throw "Input changed during snapshot: $relative"
            }
            (Get-Item -LiteralPath $destination).IsReadOnly = $true
            [pscustomobject][ordered]@{ path = $relative; sha256 = $hash }
        }
    )
    $after = @(Get-CheckpointInputPaths $RepositoryRoot)
    if (@(Compare-Object $paths $after).Count -ne 0) { throw 'Input set changed during snapshot.' }
    foreach ($entry in $manifest) {
        if ((Get-FileHash -LiteralPath (Join-Path $RepositoryRoot $entry.path) -Algorithm SHA256).Hash -ne $entry.sha256) {
            throw "Input changed before snapshot completed: $($entry.path)"
        }
    }
    $manifest | ConvertTo-Json -AsArray | Set-Content -LiteralPath (Join-Path $RecordDirectory 'source-manifest.json')
    [ordered]@{ repository = $RepositoryRoot; workspace = $WorkspaceRoot; created = (Get-Date).ToString('o') } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $RecordDirectory 'snapshot.json')
    return [pscustomobject]@{ Root = $WorkspaceRoot; Manifest = $manifest; RecordDirectory = $RecordDirectory }
}

function Assert-CheckpointSnapshot {
    param([Parameter(Mandatory)]$Snapshot)

    foreach ($entry in $Snapshot.Manifest) {
        $file = Join-Path $Snapshot.Root $entry.path
        if (-not (Test-Path -LiteralPath $file) -or
            (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $entry.sha256) {
            throw "Frozen input changed: $($entry.path)"
        }
    }
    # Do not allow an extra source or config file to enter the compiled snapshot.
    $expected = @{}
    foreach ($entry in $Snapshot.Manifest) { $expected[$entry.path.Replace('\', '/')] = $true }
    $extensions = '\.(cs|csproj|props|targets|ruleset|editorconfig|globalconfig|sln|json|config|ya?ml|resx|ps1|psm1|runsettings|xls|csv)$'
    foreach ($file in Get-ChildItem -LiteralPath $Snapshot.Root -File -Recurse) {
        $relative = [IO.Path]::GetRelativePath($Snapshot.Root, $file.FullName).Replace('\', '/')
        if ($relative -match '(^|/)(bin|obj|BenchmarkDotNet.Artifacts|TestResults)/' -or
            $relative -match '(^|/)packages\.lock\.json$') { continue }
        if ($relative -match $extensions -and -not $expected.ContainsKey($relative)) {
            throw "Unexpected frozen build input: $relative"
        }
    }
}

function Get-CheckpointDependencies {
    param([Parameter(Mandatory)]$Snapshot)

    return @(
        foreach ($entry in $Snapshot.Manifest | Where-Object { $_.path -like '*.csproj' }) {
            $directory = Split-Path (Join-Path $Snapshot.Root $entry.path)
            $lock = Join-Path $directory 'packages.lock.json'
            $assets = Join-Path $directory 'obj/project.assets.json'
            if (-not (Test-Path -LiteralPath $lock) -or -not (Test-Path -LiteralPath $assets)) {
                throw "Resolved dependencies missing for $($entry.path)."
            }
            $data = Get-Content -LiteralPath $assets -Raw | ConvertFrom-Json
            $packages = @(
                foreach ($property in $data.libraries.PSObject.Properties | Sort-Object Name) {
                    if ($property.Value.type -eq 'package') {
                        [ordered]@{ idVersion = $property.Name; sha512 = $property.Value.sha512 }
                    }
                }
            )
            [pscustomobject][ordered]@{
                project = $entry.path
                lockSha256 = (Get-FileHash -LiteralPath $lock -Algorithm SHA256).Hash
                packages = $packages
            }
        }
    )
}

function Save-CheckpointDependencies {
    param([Parameter(Mandatory)]$Snapshot)

    $dependencies = @(Get-CheckpointDependencies $Snapshot)
    $dependencies | ConvertTo-Json -Depth 8 -AsArray |
        Set-Content -LiteralPath (Join-Path $Snapshot.RecordDirectory 'dependencies.json')
    foreach ($entry in $dependencies) {
        $directory = Split-Path (Join-Path $Snapshot.Root $entry.project)
        $target = Join-Path $Snapshot.RecordDirectory "dependency-snapshot/$($entry.project).lock.snapshot"
        New-Item -ItemType Directory -Path (Split-Path $target) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $directory 'packages.lock.json') -Destination $target
        (Get-Item -LiteralPath (Join-Path $directory 'packages.lock.json')).IsReadOnly = $true
    }
    return $dependencies
}

function Assert-CheckpointDependencies {
    param([Parameter(Mandatory)]$Snapshot, [Parameter(Mandatory)][AllowEmptyCollection()][array]$Dependencies)

    $current = @(Get-CheckpointDependencies $Snapshot) | ConvertTo-Json -Depth 8 -Compress -AsArray
    $original = $Dependencies | ConvertTo-Json -Depth 8 -Compress -AsArray
    if ($current -ne $original) { throw 'Resolved package versions, hashes or lock files changed.' }
    $expected = @{}
    foreach ($entry in $Dependencies) {
        $expected[$entry.project.Replace('\', '/')] = $entry.packages | ConvertTo-Json -Depth 4 -Compress -AsArray
    }
    # BDN overrides ArtifactsPath. Check those restores too, not only root obj/.
    foreach ($file in Get-ChildItem -LiteralPath $Snapshot.Root -Filter 'project.assets.json' -File -Recurse) {
        $assets = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
        if (-not $assets.PSObject.Properties['project']) { continue }
        $project = [IO.Path]::GetRelativePath($Snapshot.Root, $assets.project.restore.projectPath).Replace('\', '/')
        if (-not $expected.ContainsKey($project)) { continue }
        $packages = @(
            foreach ($property in $assets.libraries.PSObject.Properties | Sort-Object Name) {
                if ($property.Value.type -eq 'package') {
                    [ordered]@{ idVersion = $property.Name; sha512 = $property.Value.sha512 }
                }
            }
        ) | ConvertTo-Json -Depth 4 -Compress -AsArray
        if ($packages -ne $expected[$project]) { throw "Benchmark child dependency drift: $project" }
    }
}

Export-ModuleMember -Function New-CheckpointSnapshot, Assert-CheckpointSnapshot, Save-CheckpointDependencies, Assert-CheckpointDependencies
