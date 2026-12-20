$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'CheckpointSnapshot.psm1') -Force
$root = Join-Path ([IO.Path]::GetTempPath()) ('AtbtSnapshotTests-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$repository = Join-Path $root 'repository'
New-Item -ItemType Directory -Path "$repository/src", "$repository/Content" | Out-Null
git init --quiet $repository
if ($LASTEXITCODE -ne 0) { throw 'Test repository initialization failed.' }
Set-Content -LiteralPath "$repository/.gitignore" -Value 'Content/'
Set-Content -LiteralPath "$repository/global.json" -Value '{"sdk":{"version":"10.0.401"}}'
Set-Content -LiteralPath "$repository/src/Test.cs" -Value 'class Test {}'
Set-Content -LiteralPath "$repository/src/Test.csproj" -Value '<Project Sdk="Microsoft.NET.Sdk" />'
Set-Content -LiteralPath "$repository/Content/fixture.json" -Value '{"data":1}'
Set-Content -LiteralPath "$repository/Content/private-note.md" -Value 'Do not copy this unrelated file.'
git -C $repository add -- global.json src/Test.cs
if ($LASTEXITCODE -ne 0) { throw 'Test input staging failed.' }
$snapshot = New-CheckpointSnapshot $repository (Join-Path $root 'frozen') (Join-Path $root 'records')
Assert-CheckpointSnapshot $snapshot
if (-not (Test-Path -LiteralPath "$($snapshot.Root)/Content/fixture.json") -or
    (Test-Path -LiteralPath "$($snapshot.Root)/Content/private-note.md")) {
    throw 'Fixture selection failed.'
}
if (@($snapshot.Manifest).Count -ne 4) { throw 'Snapshot did not capture all source/config/fixture inputs.' }
Write-Output 'PASS tracked/untracked source, ignored fixtures, input archive and hashes.'

Set-Content -LiteralPath "$repository/src/Test.cs" -Value 'class Changed {}'
Assert-CheckpointSnapshot $snapshot
if ([IO.File]::ReadAllText("$($snapshot.Root)/src/Test.cs").Contains('Changed')) {
    throw 'Live changes affected the frozen workspace.'
}
Write-Output 'PASS live edits do not change the frozen build.'

function Assert-Rejected([scriptblock]$Action, [string]$Expected) {
    try { & $Action }
    catch {
        if ($_.Exception.Message -notlike "*$Expected*") { throw }
        return
    }
    throw "Expected rejection: $Expected"
}

$frozen = "$($snapshot.Root)/src/Test.cs"
(Get-Item -LiteralPath $frozen).IsReadOnly = $false
Set-Content -LiteralPath $frozen -Value 'class Tampered {}'
Assert-Rejected { Assert-CheckpointSnapshot $snapshot } 'Frozen input changed'
Copy-Item -LiteralPath (Join-Path $snapshot.RecordDirectory 'source-snapshot/src/Test.cs.snapshot') -Destination $frozen
Set-Content -LiteralPath "$($snapshot.Root)/src/Extra.cs" -Value 'class Extra {}'
Assert-Rejected { Assert-CheckpointSnapshot $snapshot } 'Unexpected frozen build input'
Remove-Item -LiteralPath "$($snapshot.Root)/src/Extra.cs"
Set-Content -LiteralPath "$($snapshot.Root)/Content/extra.csv" -Value 'extra fixture'
Assert-Rejected { Assert-CheckpointSnapshot $snapshot } 'Unexpected frozen build input'
Remove-Item -LiteralPath "$($snapshot.Root)/Content/extra.csv"
Write-Output 'PASS tampered and unexpected frozen source/fixture inputs are rejected.'

New-Item -ItemType Directory -Path "$($snapshot.Root)/src/obj" | Out-Null
Set-Content -LiteralPath "$($snapshot.Root)/src/packages.lock.json" -Value '{"version":1}'
Set-Content -LiteralPath "$($snapshot.Root)/src/obj/project.assets.json" -Value '{"libraries":{"Example/1.0.0":{"type":"package","sha512":"example"}}}'
$dependencies = @(Save-CheckpointDependencies $snapshot)
Assert-CheckpointDependencies $snapshot $dependencies
Set-Content -LiteralPath "$($snapshot.Root)/src/obj/project.assets.json" -Value '{"libraries":{"Example/2.0.0":{"type":"package","sha512":"different"}}}'
Assert-Rejected { Assert-CheckpointDependencies $snapshot $dependencies } 'Resolved package versions'
Set-Content -LiteralPath "$($snapshot.Root)/src/obj/project.assets.json" -Value '{"libraries":{"Example/1.0.0":{"type":"package","sha512":"example"}}}'
New-Item -ItemType Directory -Path "$($snapshot.Root)/src/bin/child/obj" | Out-Null
$child = [ordered]@{
    project = @{ restore = @{ projectPath = "$($snapshot.Root)/src/Test.csproj" } }
    libraries = @{ 'Example/1.0.0' = @{ type = 'package'; sha512 = 'example' } }
}
$child | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$($snapshot.Root)/src/bin/child/obj/project.assets.json"
Assert-CheckpointDependencies $snapshot $dependencies
$child.libraries['Example/1.0.0'].sha512 = 'different'
$child | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$($snapshot.Root)/src/bin/child/obj/project.assets.json"
Assert-Rejected { Assert-CheckpointDependencies $snapshot $dependencies } 'Benchmark child dependency drift'
Write-Output 'PASS root and benchmark child resolved package drift is rejected.'

Remove-Item -LiteralPath "$repository/global.json"
$deleted = New-CheckpointSnapshot $repository (Join-Path $root 'deleted') (Join-Path $root 'deleted-record')
Assert-CheckpointSnapshot $deleted
if (Test-Path -LiteralPath "$($deleted.Root)/global.json") { throw 'Deleted tracked file entered the snapshot.' }
Write-Output 'PASS intentional tracked deletions are respected.'

Assert-Rejected { New-CheckpointSnapshot $repository $snapshot.Root (Join-Path $root 'duplicate') } 'already exists'
Assert-Rejected { New-CheckpointSnapshot $repository (Join-Path $repository 'nested') (Join-Path $root 'nested') } 'outside the live repository'
Set-Content -LiteralPath "$repository/NuGet.Config" -Value '<configuration><packageSourceCredentials /></configuration>'
Assert-Rejected { New-CheckpointSnapshot $repository (Join-Path $root 'credentials') (Join-Path $root 'credentials-record') } 'embedded credentials'
Write-Output 'PASS unsafe snapshot destinations and embedded credentials are rejected.'
Write-Output "Snapshot regression checks passed. Owned test data retained at $root"
