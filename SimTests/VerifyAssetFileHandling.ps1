#Requires -Version 7.3
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$checkout = Split-Path -Parent $PSScriptRoot
$directory = [IO.Directory]::CreateTempSubdirectory('skydwell-file-handling-').FullName
$destination = Join-Path $directory 'packs'
$sourceDirectory = Join-Path $checkout 'configs'
dotnet run --project (Join-Path $checkout 'SimCli') -c Release --no-build -- bake-configs $sourceDirectory ($destination + [IO.Path]::DirectorySeparatorChar)
Add-Type -Path (Join-Path $checkout 'SimCore/bin/Release/net8.0/SimCore.dll')
$pack = Join-Path $destination 'flat-grass.simdef'
[SimCore.SimDef]::LoadDirectory($destination, [string[]]@('flat-grass.simdef')) | Out-Null
if ($IsWindows) {
    New-Item -ItemType HardLink -Path (Join-Path $destination 'alias.simdef') -Target $pack | Out-Null
} else {
    & ln $pack (Join-Path $destination 'alias.simdef')
    & mkfifo (Join-Path $destination 'pipe.simdef')
}
$outside = Join-Path $directory 'outside'
New-Item -ItemType Directory -Path $outside | Out-Null
Copy-Item -LiteralPath $pack -Destination $outside
$linkType = $IsWindows ? 'Junction' : 'SymbolicLink'
New-Item -ItemType $linkType -Path (Join-Path $destination 'linked') -Target $outside | Out-Null

function Assert-InvalidPack([string[]] $Paths) {
    try {
        [SimCore.SimDef]::LoadDirectory($destination, $Paths) | Out-Null
    } catch {
        if ($_.Exception.InnerException -is [IO.InvalidDataException]) {
            return
        }

        throw
    }

    throw "File-backed loader unexpectedly accepted $($Paths -join ', ')."
}

$authoring = Join-Path $directory 'authoring'
try {
    Assert-InvalidPack @('flat-grass.simdef', 'alias.simdef')
    Assert-InvalidPack @('linked/flat-grass.simdef')

    # Exercise the opened-handle check independently of the earlier path screening.
    $native = [SimCore.SimDef].Assembly.GetType('SimCore.PackFileIdentity', $true)
    $flags = [Reflection.BindingFlags]'Static,NonPublic'
    $rootHandle = $native.GetMethod('OpenRoot', $flags).Invoke($null, @($destination.PSObject.BaseObject))
    try {
        try {
            $unexpected = $native.GetMethod('OpenPack', $flags).Invoke($null, @($rootHandle.PSObject.BaseObject, 'linked/flat-grass.simdef', $null))
            $unexpected.Dispose()
            throw 'The opened-handle check accepted a linked file outside the root.'
        } catch {
            $failure = $_.Exception
            while ($failure.InnerException) { $failure = $failure.InnerException }
            if ($failure -isnot [IO.InvalidDataException]) { throw }
        }
    } finally {
        $rootHandle.Dispose()
    }
    if (-not $IsWindows) {
        Assert-InvalidPack @('pipe.simdef')
    }

    New-Item -ItemType Directory -Path $authoring | Out-Null
    New-Item -ItemType $linkType -Path (Join-Path $authoring 'linked') -Target $sourceDirectory | Out-Null
    $PSNativeCommandUseErrorActionPreference = $false
    $output = dotnet run --project (Join-Path $checkout 'SimCli') -c Release --no-build -- verify-configs $authoring 2>&1
    if ($LASTEXITCODE -ne 1 -or ($output -join "`n") -notmatch 'Linked authoring input') {
        throw "Expected an explicit linked authoring input diagnostic: $output"
    }

    Write-Output 'Verified trailing slash publication, linked source rejection, and regular pack file policy.'
} finally {
    # Delete the known links before removing the temporary tree owned by this script.
    foreach ($link in @((Join-Path $destination 'linked'), (Join-Path $authoring 'linked'))) {
        if (Test-Path -LiteralPath $link) {
            Remove-Item -LiteralPath $link -Force
        }
    }

    $absoluteDirectory = (Resolve-Path -LiteralPath $directory).Path
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if ([IO.Path]::GetDirectoryName([IO.Path]::TrimEndingDirectorySeparator($absoluteDirectory)) -eq [IO.Path]::TrimEndingDirectorySeparator($tempRoot) -and
        [IO.Path]::GetFileName($absoluteDirectory).StartsWith('skydwell-file-handling-', [StringComparison]::Ordinal)) {
        Remove-Item -LiteralPath $absoluteDirectory -Recurse -Force
    }
}

# The invalid authoring fixture deliberately returns a native exit code of 1.
exit 0
