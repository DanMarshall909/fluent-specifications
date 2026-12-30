# Wrapper for Pack-PackageSuite.sh, which holds the logic.
[CmdletBinding()]
param(
    [ValidateNotNullOrEmpty()]
    [string] $Configuration,

    [ValidateNotNullOrEmpty()]
    [string] $OutputPath,

    [switch] $NoRestore
)

$arguments = @()
if ($PSBoundParameters.ContainsKey('Configuration')) {
    $arguments += '--configuration', $Configuration
}
if ($PSBoundParameters.ContainsKey('OutputPath')) {
    $arguments += '--output-path', $OutputPath
}
if ($NoRestore) {
    $arguments += '--no-restore'
}

& (Join-Path $PSScriptRoot 'Invoke-BashScript.ps1') `
    -ScriptPath (Join-Path $PSScriptRoot 'Pack-PackageSuite.sh') `
    -ArgumentList $arguments
exit $LASTEXITCODE
