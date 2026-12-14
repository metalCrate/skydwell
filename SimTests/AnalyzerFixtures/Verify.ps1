#Requires -Version 7.0

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

$expectedDiagnostics = [ordered]@{
    Clean = $null
    Linq = 'RS0030'
    Random = 'RS0030'
    Clock = 'RS0030'
    ExplicitConcat = 'RS0030'
    Interpolation = 'SKY001'
    Add = 'SKY002'
    AddAssign = 'SKY002'
}

foreach ($fixture in $expectedDiagnostics.Keys) {
    $project = Join-Path $PSScriptRoot "$fixture/$fixture.csproj"
    $output = dotnet build $project -c Release --nologo 2>&1
    $exitCode = $LASTEXITCODE
    $log = $output -join [Environment]::NewLine
    $errors = @($output | Where-Object { "$_" -match '\berror\b[^:\r\n]*:' })
    $expected = $expectedDiagnostics[$fixture]

    if ($null -eq $expected) {
        $passed = $exitCode -eq 0 -and $log -notmatch '\b(?:warning|error)\s+(?:RS|SKY)\d+\b'
    }
    else {
        $unexpected = @($errors | Where-Object { "$_" -notmatch "\berror\s+${expected}\s*:" })
        $passed = $exitCode -eq 1 -and $errors.Count -gt 0 -and $unexpected.Count -eq 0
    }

    if (-not $passed) {
        throw "$fixture did not produce the expected build result (exit $exitCode).`n$log"
    }

    if ($null -eq $expected) {
        Write-Output "$fixture passed without analyzer diagnostics."
    }
    else {
        Write-Output "$fixture failed as expected with $expected."
    }
}

# The last negative fixture leaves a nonzero native exit code in the CI shell.
exit 0
